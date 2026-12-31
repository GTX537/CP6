using System.Globalization;
using System.Numerics;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseRequestSourceOwner
{
    private sealed record InputHead(string PrId,string ExpectedBusinessRevision,string ExpectedRowVersion);
    private sealed record NewHeader(string LegalEntityKey,string SiteKey,PrNativeRef? RequesterRef,PrNativeRef? DepartmentRef,
        string RequestDate,string? Remarks);
    private sealed record NewHead(string Kind,string TargetHeadKey,string ClientTargetHeadKey,NewHeader Header);
    private sealed record ExistingHead(string Kind,string TargetHeadKey,string PrId,string ExpectedBusinessRevision,string ExpectedRowVersion);
    private sealed record Allocation(PrNativeRef GrantRef,string Quantity,string UomCode);
    private sealed record Destination(string TargetLineKey,string TargetHeadKey,Allocation[] Allocations);
    private sealed record MoveLine(string SourcePrLineId,Destination[] Targets);
    private sealed record MoveRequest(string Kind,string CommandDraftId,InputHead[] SourceHeads,JsonElement[] TargetHeads,
        MoveLine[] Lines,string Reason);
    private sealed record MoveConfirm(string Schema,string CommandId,string PreviewToken,PrNativeDigest IntentDigest,InputHead[] SourceHeads);
    private sealed record Piece(LedgerLeaf Leaf,decimal Quantity,string Original);
    private sealed record OutputLine(string Key,Guid Origin,PrDraftLine Draft,List<Piece> Parts);
    private sealed record OutputHead(string Key,Frame? Retained,NewHeader Header,List<OutputLine> Lines);
    private sealed record Projection(Frame[] Frames,OutputHead[] Outputs,Book Book,string Authority,bool Invalidates);
    private sealed record Snapshot(Guid Subject,Guid Pr,string Authorization,byte[] Input,byte[] Output,string Digest,
        DateTimeOffset Expires,Guid? Consumed);

    private static NewHeader HeaderOf(Frame f)=>new(f.Head.Legal,f.Head.Site,
        f.Content.GetProperty("requesterRef").Deserialize<PrNativeRef>(WireJson),
        f.Content.GetProperty("departmentRef").Deserialize<PrNativeRef>(WireJson),
        f.Content.GetProperty("requestDate").GetString()!,f.Content.GetProperty("remarks").GetString());

    private static void Compatible(NewHeader a,NewHeader b,string path,List<string> errors)
    {
        if (a.LegalEntityKey!=b.LegalEntityKey) errors.Add(path+"legalEntityKey");
        if (a.SiteKey!=b.SiteKey) errors.Add(path+"siteKey");
        if (a.RequesterRef!=b.RequesterRef) errors.Add(path+"requesterRef");
        if (a.DepartmentRef!=b.DepartmentRef) errors.Add(path+"departmentRef");
    }
    private static void Compatible(PrDraftLine a,PrDraftLine b,string path,List<string> errors)
    {
        if (a.ItemKey!=b.ItemKey) errors.Add(path+"itemKey");
        if (a.UomCode!=b.UomCode) errors.Add(path+"uomCode");
        if (a.Purpose!=b.Purpose) errors.Add(path+"purpose");
        if (a.TechnicalBasis!=b.TechnicalBasis) errors.Add(path+"technicalBasis");
        if (a.RequiredDateConstraint!=b.RequiredDateConstraint) errors.Add(path+"requiredDateConstraint");
        if (a.RequiredDate!=b.RequiredDate) errors.Add(path+"requiredDate");
        if (!JsonElement.DeepEquals(a.Estimate,b.Estimate)) errors.Add(path+"estimate");
        if (a.SuggestedSupplierRef!=b.SuggestedSupplierRef) errors.Add(path+"suggestedSupplierRef");
    }

    private static void CheckIssues(List<string> issues)
    {
        if (issues.Count!=0) throw new OrderPriceCorrectionException("FIELD_INVALID",422,new PrFieldConflicts(issues.Distinct().ToArray()));
    }

    // 先约分再做整数除法。商须恰为原单位的亿分之一的整数倍。
    private static string OriginalQuantity(LedgerLeaf leaf,decimal quantity)
    {
        var share=leaf.Share;
        static BigInteger Ratio(JsonElement x)
        {
            var s=x.GetString();
            Need(s is { Length: >0 and <=19 } && long.TryParse(s,NumberStyles.None,CultureInfo.InvariantCulture,out var v) && v>0);
            return BigInteger.Parse(s!,CultureInfo.InvariantCulture);
        }
        var n=Ratio(share.GetProperty("conversionNumerator"));
        var d=Ratio(share.GetProperty("conversionDenominator"));
        var divisor=BigInteger.GreatestCommonDivisor(n,d);
        n/=divisor; d/=divisor;
        Need(n<=1000000000000 && d<=1000000000000 && share.GetProperty("conversionAlgorithm").GetString()=="EXACT_RATIONAL_V1");
        BigInteger Ticks(decimal v)=>new(v*100000000m);
        var original=Quantity(share.GetProperty("quantity").GetString()!);
        var provenance=JsonSerializer.Deserialize<JsonElement>(leaf.Row.Provenance);
        Need(Ticks(original)*n==Ticks(leaf.Row.Quantity)*d && Quantity(provenance.GetProperty("quantity").GetString()!)==original &&
            provenance.GetProperty("uomCode").GetString()==share.GetProperty("sourceUom").GetString(),"SOURCE_VERSION_CHANGED");
        var units=BigInteger.DivRem(Ticks(quantity)*d,n,out var rest);
        Need(rest.IsZero && units>0 && units<=Ticks(original),"QUANTITY_NOT_EXACT");
        return Qty((decimal)units/100000000m);
    }

    private static void CheckVersions(Frame[] frames,InputHead[] sources)
    {
        foreach (var h in sources)
        {
            Need(h!=null);
            Id(h!.PrId);
            Need(!string.IsNullOrEmpty(h.ExpectedBusinessRevision) && !string.IsNullOrEmpty(h.ExpectedRowVersion),"PRECONDITION_REQUIRED",428);
        }
        Need(frames.Length==sources.Length && sources.Select(x=>x.PrId).Distinct().Count()==frames.Length);
    }

    private static void RequireVersions(JsonElement raw)
    {
        if (raw.ValueKind!=JsonValueKind.Object) throw Error("FIELD_INVALID",400);
        Need(raw.TryGetProperty("sourceHeads",out var heads),"PRECONDITION_REQUIRED",428);
        if (heads.ValueKind!=JsonValueKind.Array) throw Error("FIELD_INVALID",400);
        foreach (var head in heads.EnumerateArray())
            Need(head.ValueKind==JsonValueKind.Object && head.TryGetProperty("expectedBusinessRevision",out _) &&
                head.TryGetProperty("expectedRowVersion",out _),"PRECONDITION_REQUIRED",428);
    }

    private static bool Movable(Frame f)=>f.Head.State switch
    {
        "DRAFT"=>f.Head.Approval is "NOT_SUBMITTED" or "STALE" or "WITHDRAWN",
        "REJECTED"=>f.Head.Approval=="REJECTED",
        "APPROVED"=>f.Head.Approval=="APPLIED",
        _=>false
    };

    private async Task<Projection> Project(Access a,Guid pr,MoveRequest request,bool locked,CancellationToken ct)
    {
        var sources=request.SourceHeads;
        Need(sources.Length is >0 and <=500 && sources.All(x=>x!=null) && request.TargetHeads.Length is >0 and <=500 &&
            request.Lines.Length is >0 and <=500 && request.Lines.All(l=>l!=null) &&
            !string.IsNullOrWhiteSpace(request.Reason) && request.Reason.Length<=500);
        Id(request.CommandDraftId);
        var ids=sources.Select(s=>Id(s.PrId)).ToArray();
        Need(ids.Contains(pr),"NOT_FOUND",404);
        var frames=await MovementFrames(a,ids,"restructure",ct);
        CheckVersions(frames,sources);
        var first=frames.Single(f=>f.Pr==pr);
        var split=request.Kind=="SPLIT";
        Need(split ? sources.Length==1 && request.TargetHeads.Length>=2 :
            request.Kind=="MERGE" && sources.Length>=2 && request.TargetHeads.Length==1);
        var issues=new List<string>();
        var inputLines=new Dictionary<Guid,PrDraftLine>();
        var grants=new List<object>();
        var approvals=new List<(PrApprovalRequest Request,byte[] Evidence)>();
        foreach (var f in frames)
        {
            var index=Array.IndexOf(ids,f.Pr);
            var input=sources[index];
            Need(input.ExpectedBusinessRevision==Sequence(f.Head.Revision) &&
                input.ExpectedRowVersion==RowVersion(f.Pr,f.Control.Version),"VERSION_CHANGED",412);
            Compatible(HeaderOf(first),HeaderOf(f),$"sourceHeads[{index}].",issues);
            Need(Movable(f),"SHARE_NOT_MOVABLE",409);
            var check=await Review(a,f,ct);
            Need(!check.Blockers.Any(x=>x.StartsWith("SHARE_",StringComparison.Ordinal)),"SHARE_NOT_MOVABLE",409);
            if (check.Blockers.FirstOrDefault(x=>x.StartsWith("SOURCE_",StringComparison.Ordinal)
                || x is "ESTIMATE_STALE" or "SUPPLIER_STALE" or "DATE_UNKNOWN" or "TECHNICAL_BASIS_BLOCKED") is { } error)
                throw Error(error);
            if (check.Proof!=null)
            {
                Need(!check.Blockers.Contains("TECHNICAL_BASIS_UNRESOLVED"),"TECHNICAL_BASIS_UNRESOLVED");
                a.RequireUntil(check.Proof.Until);
                approvals.Add((check.Request,Canonical(Element(check.Proof))));
            }
            Need(check.Request.Lines.All(l=>l.Line.TechnicalBasis.Result is "APPLICABLE" or "NOT_APPLICABLE_WITH_BASIS"),
                "TECHNICAL_BASIS_UNRESOLVED");
            foreach (var line in check.Request.Lines) Need(inputLines.TryAdd(line.Id,line.Line));
            grants.Add(new { f.Pr,f.Grant,check.Ledger,technical=check.Proof?.Lines.Select(l=>new { l.Id,l.CurrentBasis,l.Impact }) });
        }
        var targets=new List<OutputHead>();
        var targetKeys=new HashSet<string>(StringComparer.Ordinal);
        var clientKeys=new HashSet<string>(StringComparer.Ordinal);
        for (var i=0;i<request.TargetHeads.Length;i++)
        {
            var target=request.TargetHeads[i];
            Need(target.ValueKind==JsonValueKind.Object && target.TryGetProperty("kind",out _) &&
                target.GetProperty("kind").ValueKind==JsonValueKind.String);
            if (target.GetProperty("kind").GetString()=="NEW_PR")
            {
                var h=Parse<NewHead>(target);
                Need(targetKeys.Add(Key(h.TargetHeadKey)) && clientKeys.Add(Key(h.ClientTargetHeadKey)) && h.Header.Remarks?.Length is not >500);
                Compatible(HeaderOf(first),h.Header,$"targetHeads[{i}].header.",issues);
                if (h.Header.RequestDate!=HeaderOf(first).RequestDate) issues.Add($"targetHeads[{i}].header.requestDate");
                targets.Add(new(h.TargetHeadKey,null,h.Header,[]));
            }
            else
            {
                var h=Parse<ExistingHead>(target);
                Need(split && h.Kind=="EXISTING_PR" && targetKeys.Add(Key(h.TargetHeadKey)) && Id(h.PrId)==pr &&
                    targets.All(x=>x.Retained==null));
                Need(h.ExpectedBusinessRevision==sources[0].ExpectedBusinessRevision &&
                    h.ExpectedRowVersion==sources[0].ExpectedRowVersion,"VERSION_CHANGED",412);
                targets.Add(new(h.TargetHeadKey,first,HeaderOf(first),[]));
            }
        }
        CheckIssues(issues);
        if (locked) await LockMovement(frames,ct);
        var book=await Ledger(a,frames,false,ct);
        Need(book.Complete,"SOURCE_UNPROVEN",409);
        var leaves=book.Roots.SelectMany(r=>r.Leaves).Where(x=>ids.Contains(x.Row.Pr!.Value) &&
            x.Row.State!="RETURNED").ToDictionary(l=>l.Row.Grant);
        Need(leaves.Count!=0 && leaves.Values.All(x=>x.Row.State=="FREE"),"SHARE_NOT_MOVABLE",409);
        var used=new Dictionary<Guid,decimal>();
        var unique=new HashSet<Guid>();
        var byHead=targets.ToDictionary(t=>t.Key);
        for (var i=0;i<request.Lines.Length;i++)
        {
            var input=request.Lines[i];
            var line=Id(input.SourcePrLineId);
            Need(unique.Add(line) && inputLines.ContainsKey(line) && input.Targets.Length is >0 and <=500);
            var draft=inputLines[line];
            foreach (var dest in input.Targets)
            {
                Need(dest!=null && byHead.ContainsKey(Key(dest.TargetHeadKey)) && dest.Allocations.Length is >0 and <=1000);
                var output=byHead[dest!.TargetHeadKey];
                var lineKey=Key(dest.TargetLineKey);
                var row=output.Lines.SingleOrDefault(l=>l.Key==lineKey);
                if (row==null)
                {
                    row=new(lineKey,line,draft,[]);
                    output.Lines.Add(row);
                }
                else Compatible(row.Draft,draft,$"lines[{i}].",issues);
                foreach (var slice in dest.Allocations)
                {
                    Need(slice!=null);
                    var id=Id(slice!.GrantRef.Id);
                    Need(leaves.ContainsKey(id));
                    var leaf=leaves[id];
                    Need(leaf.Row.Line==line && leaf.Row.Uom==slice.UomCode && slice.GrantRef==Local(id)
                        && row.Parts.All(p=>p.Leaf.Row.Grant!=id));
                    var qty=Quantity(slice.Quantity);
                    used[id]=used.GetValueOrDefault(id)+qty;
                    Need(used[id]<=leaf.Row.Quantity);
                    row.Parts.Add(new(leaf,qty,OriginalQuantity(leaf,qty)));
                }
            }
        }
        CheckIssues(issues);
        Need(unique.SetEquals(inputLines.Keys) && targets.All(t=>t.Lines.Count is >0 and <=500)
            && leaves.Values.All(l=>used.GetValueOrDefault(l.Row.Grant)==l.Row.Quantity));
        // 预览不分号。用同长度的 UUID 占位，按确认时的规范字节精确检查每张申请。
        if (!locked)
            foreach(var target in targets)
                OutputSnapshot(a,Guid.Empty,target,target.Retained?.Pr??Guid.Empty,(target.Retained?.Head.Revision??0)+1,
                    target.Lines.Select(l=>new WrittenLine(l,l.Origin,l.Parts.Select(x=>x.Leaf.Row.Grant).ToArray())).ToArray());
        var authorityRevision=Digest(Canonical(Element(new { tenant=Tenant,a.Environment,a.Actor.UserId,a.Actor.DeptId,
            roles=a.Actor.RoleIds.Order(),scope=a.Actor.DataScopes.GetValueOrDefault(Resource,1),
            departments=a.Actor.CustomDeptIds.GetValueOrDefault(Resource,[]).Order(),grants,
            leaves=leaves.Values.OrderBy(l=>l.Row.Grant).Select(l=>new { l.Row.Grant,l.Row.Version }) }))).Value;
        a.FinalCheck=now=>
        {
            foreach (var (subject,evidence) in approvals)
            {
                var latest=ApprovalSource?.Resolve(subject);
                Need(latest!=null && latest.Until>now && evidence.AsSpan().SequenceEqual(Canonical(Element(latest))),
                    "APPROVAL_AUTHORITY_CHANGED",409);
            }
        };
        return new(frames,targets.ToArray(),book,authorityRevision,frames.Any(f=>f.Head.Approval=="APPLIED"));
    }

    private static JsonElement ChildShare(Piece part,Guid grant)
    {
        var data=part.Leaf.Share.Deserialize<Dictionary<string,JsonElement>>()!;
        data["grantRef"]=Element(Local(grant));
        data["quantity"]=Element(part.Original);
        data["canonicalQuantity"]=Element(Qty(part.Quantity));
        return Element(data);
    }

    private static PrDraftLine OutputDraft(OutputLine line)
    {
        var value=line.Draft with { ClientLineKey=line.Key,Quantity=Qty(line.Parts.Sum(p=>p.Quantity)) };
        Quantity(value.Quantity);
        return value;
    }

    private static JsonElement OutputBody(OutputLine line,Guid id,int number,Guid? operation,Guid[] grants)
    {
        var draft=OutputDraft(line);
        var fields=Element(draft).Deserialize<Dictionary<string,JsonElement>>()!;
        fields.Remove("clientLineKey");
        fields["prLineId"]=Element(id);
        fields["lineNo"]=Element(number);
        fields["lineState"]=Element("ACTIVE");
        fields["lineageRefs"]=Element(operation==null ? Array.Empty<PrNativeRef>() : [Local(operation.Value)]);
        fields["sourceShares"]=Element(line.Parts.Select((p,i)=>ChildShare(p,grants[i])));
        return Element(fields);
    }

    private static JsonElement PreviewBody(Projection plan,Guid preview,PrNativeDigest digest,DateTimeOffset expires)=>
        Element(new { previewToken=preview,intentDigest=digest,expiresAt=Now(expires),eligible=true,
            compatibilityIssues=Array.Empty<object>(),conservation=plan.Book.Roots.Select(r=>new { r.RootOwner,r.RootKey,
                r.Generation,r.Authorized,before=r.Amounts,after=r.Amounts,balanced=true }),
            headProjections=plan.Outputs.Select(h=>new { targetHeadKey=h.Key,resultPrId=h.Retained?.Pr,resultPrNo=h.Retained?.Head.Number,
                projectedHeader=h.Header,projectedLines=h.Lines.Select((l,i)=>OutputBody(l,l.Origin,i+1,null,
                    l.Parts.Select(p=>p.Leaf.Row.Grant).ToArray())),newRevisionProjection=(object?)null }),
            invalidatesApproval=plan.Invalidates,isExecutionPermit=false });

    internal Task<JsonElement> Preview(Guid pr,JsonElement raw,CancellationToken ct)=>Run(null,true,async (a,t)=>
    {
        MovementGate(a,"restructure");
        RequireVersions(raw);
        var request=Parse<MoveRequest>(raw);
        var plan=await Project(a,pr,request,false,t);
        var created=clock.GetUtcNow();
        var expires=created.AddMinutes(10);
        var preview=Guid.NewGuid();
        var input=Canonical(raw);
        var digest=Digest(input);
        var result=PreviewBody(plan,preview,digest,expires);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_main_owner_v1.pr_previews VALUES({Tenant},{a.Environment},{preview},{a.Actor.UserId},{pr},
                {plan.Authority},{input},{Canonical(result)},CAST({Text(digest)} AS jsonb),{created},{expires});
            INSERT INTO cp6_main_owner_v1.pr_preview_control VALUES({Tenant},{preview},NULL)
            """,t);
        var authorityCheck=a.FinalCheck;
        a.FinalCheck=now=>{ authorityCheck?.Invoke(now); Need(now<expires,"PREVIEW_EXPIRED",410); };
        return result;
    },ct);
}
