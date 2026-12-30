using System.Globalization;
using System.Text.Json;
using CP6.Core.Services.Erp;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseRequestSourceOwner
{
    private sealed record KeepLine(string Kind,string PrLineId);
    private sealed record AddLine(string Kind,PrDraftLine Line);
    private sealed record EditLine(string Kind,string PrLineId,string? RequiredDate,string RequiredDateConstraint,
        JsonElement Estimate,PrNativeRef? SuggestedSupplierRef);

    private async Task<PrNativeDigest> AppendRevision(Access a,Frame f,PrReviseCommand cmd,Appraisal check,Option[] options,
        bool inspect,CancellationToken ct)
    {
        var input=cmd.Content;
        var h=f.Head;
        var original=f.Content;
        var prior=original.GetProperty("lines").EnumerateArray().ToArray();
        Need(input.Remarks?.Length is not >500 && input.Lines.Length>=prior.Length && input.Lines.Length<=500);
        Need(input.RequestDate==original.GetProperty("requestDate").GetString() && input.RequesterRef==check.Request.Requester
            && input.DepartmentRef==check.Request.Department,"HEADER_AUTHORITY_UNRESOLVED");

        var changes=new Dictionary<Guid,EditLine?>();
        var additions=new List<PrDraftLine>();
        var unique=check.Request.Lines.Select(x=>x.Line.ClientLineKey).ToHashSet(StringComparer.Ordinal);
        for (var i=0;i<input.Lines.Length;i++)
        {
            var mutation=input.Lines[i];
            Need(mutation.ValueKind==JsonValueKind.Object && mutation.TryGetProperty("kind",out _) &&
                mutation.GetProperty("kind").ValueKind==JsonValueKind.String);
            var path=$"content.lines[{i}].";
            switch (mutation.GetProperty("kind").GetString())
            {
                case "KEEP":
                    Need(changes.TryAdd(Id(Parse<KeepLine>(mutation).PrLineId),null));
                    break;
                case "EDIT_METADATA":
                    foreach (var name in new[]{"purpose","itemKey","siteKey"})
                        if (mutation.TryGetProperty(name,out _))
                            throw new OrderPriceCorrectionException("FIELD_INVALID",422,
                                new PrFieldConflicts([path+name,path+"technicalBasis."+name]));
                    var edit=Parse<EditLine>(mutation);
                    Need(changes.TryAdd(Id(edit.PrLineId),edit));
                    break;
                case "ADD_MANUAL":
                    var add=Parse<AddLine>(mutation).Line;
                    Need(unique.Add(Key(add.ClientLineKey)));
                    ValidateLine(add,h.Site,path+"line.");
                    if (inspect)
                        Need(options.Count(o=>o.Disclosed && o.Availability=="AVAILABLE" && MatchesBasis(o,add)
                            && Equal(o.Estimate,add.Estimate) && Equal(o.Supplier,add.SuggestedSupplierRef))==1,
                            "MANUAL_SOURCE_AUTHORITY_UNRESOLVED");
                    additions.Add(add);
                    break;
                default: throw Error("FIELD_INVALID");
            }
        }
        Need(changes.Count==prior.Length && check.Request.Lines.All(x=>changes.ContainsKey(x.Id)));
        var lines=new List<JsonElement>();
        var bodies=new List<PrDraftLine>();
        var changed=input.Remarks!=original.GetProperty("remarks").GetString() || additions.Count>0;
        for (var i=0;i<prior.Length;i++)
        {
            var row=check.Request.Lines[i];
            var frozen=prior[i];
            var value=row.Line;
            var shares=frozen.GetProperty("sourceShares").EnumerateArray().ToArray();
            var manual=shares.All(s=>s.GetProperty("rootOwner").GetString()==Owner);
            if (changes[row.Id] is { } edit)
            {
                var updated=value with { RequiredDate=edit.RequiredDate,RequiredDateConstraint=edit.RequiredDateConstraint,
                    Estimate=edit.Estimate,SuggestedSupplierRef=edit.SuggestedSupplierRef };
                ValidateLine(updated,h.Site,$"content.lines[{i}].");
                if (!manual)
                {
                    var rank=static (string s)=>s switch { "NONE"=>0,"REQUESTED"=>1,"HARD"=>2,_=>-1 };
                    Need(rank(value.RequiredDateConstraint)>=0 && rank(updated.RequiredDateConstraint)>=rank(value.RequiredDateConstraint)
                        && (value.RequiredDate==null || string.CompareOrdinal(updated.RequiredDate,value.RequiredDate)<=0),
                        "PLAN_HEADER_AUTHORITY_UNRESOLVED");
                }
                if (!JsonElement.DeepEquals(updated.Estimate,value.Estimate) || updated.SuggestedSupplierRef!=value.SuggestedSupplierRef)
                {
                    var permitted=options.Where(o=>o.Disclosed && o.Availability=="AVAILABLE" && MatchesBasis(o,updated)
                        && Equal(o.Estimate,updated.Estimate) && Equal(o.Supplier,updated.SuggestedSupplierRef)).ToArray();
                    if (permitted.Length!=1)
                        throw Error(SelectionIssue(updated,manual,check.Sources) ?? "MANUAL_SOURCE_AUTHORITY_UNRESOLVED");
                    if (!inspect && updated.SuggestedSupplierRef is { } supplier)
                        await Supplier(f.Grant,supplier,a.Actor.UserId,Guid.NewGuid(),Canonical(Element(updated)),permitted[0].FinanceContext,ct);
                }
                var fields=frozen.Deserialize<Dictionary<string,JsonElement>>()!;
                fields["requiredDate"]=Element(updated.RequiredDate);
                fields["requiredDateConstraint"]=Element(updated.RequiredDateConstraint);
                fields["estimate"]=updated.Estimate;
                fields["suggestedSupplierRef"]=Element(updated.SuggestedSupplierRef);
                frozen=Element(fields);
                changed |= !JsonElement.DeepEquals(frozen,prior[i]);
                value=updated;
            }
            // 只有未动的旧估价可以暂留。同一政策换版时整行按现行条件复核，原份额不换版。
            if (SelectionIssue(value,manual,check.Sources) is { } issue)
            {
                var upgraded=manual && shares.Any(s=>s.GetProperty("conversionEvidenceRef").GetProperty("version").GetString()!=f.Grant.Revision);
                Need(issue=="ESTIMATE_STALE" && changes[row.Id]==null && !upgraded,issue);
            }
            lines.Add(frozen);
            bodies.Add(value);
        }
        Need(changed,"REVISION_UNCHANGED");
        if (inspect) return Digest(h.Body);
        var sources=new List<SourceLine>();
        foreach (var line in additions)
        {
            var source=await NewSource(line,options,f.Grant,a.Actor.UserId,cmd.CommandId,
                f.Grant.Date.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),ct);
            sources.Add(source);
            lines.Add(Element(FrozenLine(source,lines.Count+1,null)));
        }
        var next=h.Revision+1;
        var document=original.Deserialize<Dictionary<string,JsonElement>>()!;
        document["businessRevision"]=Element(Sequence(next));
        document["remarks"]=Element(input.Remarks);
        document["lines"]=Element(lines);
        var bytes=Canonical(Element(document));
        var digest=Digest(bytes);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_main_owner_v1.pr_revisions VALUES({Tenant},{f.Pr},{next},{bytes},CAST({Text(digest)} AS jsonb))
            """,ct);
        for (var i=0;i<bodies.Count;i++)
        {
            var line=check.Request.Lines[i];
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_main_owner_v1.pr_lines VALUES({Tenant},{f.Pr},{next},{line.Id},{i+1},{line.Line.ItemKey},
                    {line.Line.UomCode},{Quantity(line.Line.Quantity)},CAST({Text(bodies[i])} AS jsonb))
                """,ct);
        }
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_main_owner_v1.pr_assignments SELECT tenant_id,pr_id,{next},line_id,grant_id
            FROM cp6_main_owner_v1.pr_assignments WHERE tenant_id={Tenant} AND pr_id={f.Pr} AND revision={h.Revision}
            """,ct);
        var index=bodies.Count;
        foreach (var source in sources) await InsertSource(f.Pr,next,++index,source,ct);
        return digest;
    }
}
