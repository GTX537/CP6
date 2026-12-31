using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseRequestSourceOwner
{
    // 新占用必须基于已提交批准和当前有效叶。仅检查这次申请使用的根，历史返还不影响其他行。
    private async Task VerifyClaimSources(Access a,Grant scope,Head h,Guid pr,Guid[] grants,CancellationToken ct,
        IReadOnlyDictionary<Guid,Guid>? protectedBy=null,bool releasing=false)
    {
        Need(!releasing || protectedBy!=null && protectedBy.Count==grants.Length,"SOURCE_VERSION_CONFLICT",409);
        var content=JsonSerializer.Deserialize<JsonElement>(h.Body);
        var control=await Control(pr,ct);
        if (control.Last is { } submission)
        {
            var sent=await FrozenSubmission(a.Environment,pr,submission,ct);
            var history=await History(pr,submission,null,ct);
            Need(history!=null && !history.Gap && sent.Subject==Binding(pr,h.Revision,h.Body).Subject &&
                sent.RoundId==Sequence(control.Round) && history.First.Decision=="APPROVED" &&
                (await Chain(history,ct)).LastOrDefault() is { Application:"APPLIED",OutcomeCode:"APPROVED" },
                "PR_APPROVAL_REQUIRED",409);
        }
        else Need(h.Kind!="RESTRUCTURE" && !content.GetProperty("lines").EnumerateArray()
            .Any(l=>l.GetProperty("lineageRefs").GetArrayLength()!=0),"PR_APPROVAL_REQUIRED",409);
        var selected=grants.ToHashSet();
        var leaves=(await CurrentLeaves(pr,h.Revision,ct)).Where(x=>selected.Contains(x.Grant)).ToArray();
        var executions=await ReadExecutions(pr,ct);
        Need(selected.Count==grants.Length && leaves.Length==grants.Length && selected.SetEquals(leaves.Select(x=>x.Grant)) &&
            leaves.All(x=>x.Balanced && x.UniqueAssignment && !executions.Contains(x.Grant) &&
                (protectedBy==null ? x.State=="FREE" && x.Claim==null :
                    x.State=="PROTECTED" && protectedBy.TryGetValue(x.Grant,out var claim) && x.Claim==claim)),
            "SOURCE_VERSION_CONFLICT",409);
        var frozen=content.GetProperty("lines").EnumerateArray().ToDictionary(l=>l.GetProperty("prLineId").GetGuid());
        var lineIds=leaves.Select(l=>l.Line).Distinct().ToArray();
        var rows=await db.Database.SqlQuery<CurrentLine>($"""
            SELECT line_id AS "Id",line_no AS "Number",item AS "Item",quantity AS "Quantity",uom AS "Uom",body::text AS "Body"
            FROM cp6_main_owner_v1.pr_lines WHERE tenant_id={Tenant} AND pr_id={pr} AND line_id=ANY({lineIds}) AND revision={h.Revision}
            """).ToDictionaryAsync(x=>x.Id,ct);
        var plan=leaves.All(x=>x.RootOwner==Owner) ? null : await CheckPlanRegistry(a,scope,pr,ct,grants,releasing);
        var review=await ReviewSources(scope,await Options(scope,ct),leaves,plan,ct);
        foreach (var group in leaves.GroupBy(l=>l.Line))
        {
            var row=rows[group.Key];
            var original=frozen[group.Key];
            var line=Parse<PrDraftLine>(JsonSerializer.Deserialize<JsonElement>(row.Body));
            Need(original.GetProperty("lineState").GetString()=="ACTIVE" && line.ItemKey==row.Item &&
                line.UomCode==row.Uom && Quantity(line.Quantity)==row.Quantity &&
                original.GetProperty("technicalBasis").Deserialize<PrTechnicalBasis>(WireJson)==line.TechnicalBasis &&
                line.TechnicalBasis.Result is "APPLICABLE" or "NOT_APPLICABLE_WITH_BASIS","SOURCE_VERSION_CONFLICT",409);
            var shares=original.GetProperty("sourceShares").EnumerateArray()
                .ToDictionary(x=>x.GetProperty("grantRef").GetProperty("id").GetGuid());
            foreach(var leaf in group)
            {
                Need(shares.TryGetValue(leaf.Grant,out var share) && MatchesLeaf(leaf,share,row,[],Sequence(h.Revision)),
                    "SOURCE_VERSION_CONFLICT",409);
                if (leaf.RootOwner==Owner)
                {
                    // 终止只核原版本和披露权。停用或已过有效期的选项不能授权新占用。
                    if(releasing)
                    {
                        var policy=ReadRef(leaf.Authorization);
                        var reference=Parse<PrNativeRef>(share.GetProperty("conversionEvidenceRef"));
                        Need(SamePolicy(policy,scope) && policy!.Owner==reference.Owner && reference.Version==policy.Version &&
                            Guid.TryParse(reference.Id,out var option) && review.Originals.TryGetValue(policy.Version,out var version) &&
                            version.TryGetValue(option,out var originalOption) && originalOption.Disclosed &&
                            MatchesBasis(originalOption,line),"SOURCE_VERSION_CONFLICT",409);
                        continue;
                    }
                    if (CheckManualSource(scope,new() { [leaf.Grant]=leaf },[share],review) is { } issue) throw Error(issue);
                    Need(review.Current.Any(o=>o.Disclosed && o.Availability is "AVAILABLE" or "STALE" && MatchesBasis(o,line)),
                        "SOURCE_POLICY_MISMATCH");
                }
                else Need(plan is { Issue:null } && plan.Requests.TryGetValue(ReadRef(leaf.Source)!,out var request) &&
                    request.SourceAuthorizationRef==ReadRef(leaf.Authorization) && request.TechnicalBasis==line.TechnicalBasis &&
                    request.PlannedOrderBusinessVersion==share.GetProperty("sourceBusinessVersion").GetString(),"SOURCE_VERSION_CHANGED",409);
            }
        }
    }
}
