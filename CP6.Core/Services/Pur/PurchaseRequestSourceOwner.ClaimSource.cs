using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseRequestSourceOwner
{
    // 新占用必须基于已提交批准和当前有效叶。仅检查这次申请使用的根，历史返还不影响其他行。
    private async Task VerifyClaimSource(Access a,Grant scope,Head h,Guid pr,Guid grant,CancellationToken ct)
    {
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
        var leaf=(await CurrentLeaves(pr,h.Revision,ct)).SingleOrDefault(x=>x.Grant==grant)
            ?? throw Error("SOURCE_VERSION_CONFLICT",409);
        Need(leaf.Balanced && leaf.UniqueAssignment && leaf.State=="FREE" && leaf.Claim==null &&
            !(await ReadExecutions(pr,ct)).Contains(grant),"SOURCE_VERSION_CONFLICT",409);
        var frozen=content.GetProperty("lines").EnumerateArray().Single(x=>x.GetProperty("prLineId").GetGuid()==leaf.Line);
        var share=frozen.GetProperty("sourceShares").EnumerateArray().Single(x=>x.GetProperty("grantRef").GetProperty("id").GetGuid()==grant);
        var row=await db.Database.SqlQuery<CurrentLine>($"""
            SELECT line_id AS "Id",line_no AS "Number",item AS "Item",quantity AS "Quantity",uom AS "Uom",body::text AS "Body"
            FROM cp6_main_owner_v1.pr_lines WHERE tenant_id={Tenant} AND pr_id={pr} AND line_id={leaf.Line} AND revision={h.Revision}
            """).SingleAsync(ct);
        Need(MatchesLeaf(leaf,share,row,[],Sequence(h.Revision)) && frozen.GetProperty("lineState").GetString()=="ACTIVE",
            "SOURCE_VERSION_CONFLICT",409);
        var line=Parse<PrDraftLine>(JsonSerializer.Deserialize<JsonElement>(row.Body));
        var manual=leaf.RootOwner==Owner;
        var plan=manual ? null : await CheckPlanRegistry(a,scope,pr,ct,grant);
        var review=await ReviewSources(scope,await Options(scope,ct),[leaf],plan,ct);
        if (manual)
        {
            if (CheckManualSource(scope,new() { [grant]=leaf },[share],review) is { } issue) throw Error(issue);
        }
        else Need(plan is { Issue:null } && plan.Requests.TryGetValue(ReadRef(leaf.Source)!,out var request) &&
            request.SourceAuthorizationRef==ReadRef(leaf.Authorization) && request.TechnicalBasis==line.TechnicalBasis &&
            request.PlannedOrderBusinessVersion==share.GetProperty("sourceBusinessVersion").GetString(),"SOURCE_VERSION_CHANGED",409);
        if (SelectionIssue(line,manual,review) is { } error) throw Error(error);
    }
}
