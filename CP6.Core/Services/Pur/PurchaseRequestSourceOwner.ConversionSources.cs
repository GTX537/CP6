using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseRequestSourceOwner
{
    private sealed record ResolutionQuery(string PrLineId,PrNativeRef GrantRef,string Quantity,string UomCode,
        string? Search,string? Cursor,int PageSize);
    private sealed record CommercialSelection(string CommercialResolutionId,PrNativeRef SelectionRef);
    private sealed record ConversionAllocation(string PrLineId,PrNativeRef GrantRef,string Quantity,string UomCode,
        CommercialSelection CommercialSelection);
    private sealed record ConversionInput(string CommandDraftId,string ExpectedBusinessRevision,string ExpectedRowVersion,
        ConversionAllocation[] Allocations);
    private sealed record ConversionLeaf(LedgerLeaf Leaf,JsonElement Line);
    private sealed record ConversionSource(Frame Frame,Guid Submission,Guid Receipt,Dictionary<Guid,ConversionLeaf> Leaves,
        PrNativeDigest LedgerDigest,byte[] Authorization);

    private async Task<Frame> ConversionFrame(Access a,Guid pr,CancellationToken ct)
    {
        MovementGate(a,"convert.prepare");
        Need(Can(a,"commercial.read") && Can(a,"approval.read"),"NOT_FOUND",404);
        var f=await FrameFor(a,pr,ct);
        a.RequireUntil(await PurchaseOrderCommercialOwner.RequireCommercialReader(db,authority,http,FieldCatalog,
            a.Actor.UserId,f.Head.Legal,f.Head.Site,a.Environment,ct));
        a.FinalCheck=_=>{ }; // 把读请求的范围和原件期限也归并到最后一个数据库时点。
        return f;
    }

    private static void CheckAllocation(string line,PrNativeRef grant,string quantity,string uom)
    {
        Id(line);
        Need(grant==Local(Id(grant.Id)),"WHOLE_GRANT_REQUIRED");
        Quantity(quantity);
        Key(uom);
    }

    private static ConversionInput ConversionRequest(JsonElement raw)
    {
        var input=Parse<ConversionInput>(raw);
        Id(input.CommandDraftId);
        Need(input.Allocations.Length is >0 and <=200 && input.Allocations.All(x=>x!=null));
        Need(long.TryParse(input.ExpectedBusinessRevision,NumberStyles.None,CultureInfo.InvariantCulture,out var rev)
            && rev>0 && Sequence(rev)==input.ExpectedBusinessRevision);
        Span<byte> version=stackalloc byte[8];
        Need(Convert.TryFromBase64String(input.ExpectedRowVersion,version,out var length) && length==8
            && Convert.ToBase64String(version)==input.ExpectedRowVersion);
        var used=new HashSet<Guid>();
        foreach (var row in input.Allocations)
        {
            CheckAllocation(row.PrLineId,row.GrantRef,row.Quantity,row.UomCode);
            Need(used.Add(Id(row.GrantRef.Id)),"WHOLE_GRANT_REQUIRED");
            var choice=row.CommercialSelection;
            Id(choice.CommercialResolutionId);
            Key(choice.SelectionRef.Owner); Key(choice.SelectionRef.Id); Key(choice.SelectionRef.Version);
        }
        return input;
    }

    // 批准流锁在来源锁之前。只读查询使用同一份串行化快照，绝不在已持有申请头时回取流锁。
    private async Task<ConversionSource> ConversionSources(Access a,Frame f,Guid[] grants,bool hold,CancellationToken ct,
        IReadOnlyDictionary<Guid,Guid>? protectedBy=null,bool releasing=false)
    {
        var h=f.Head;
        var pr=f.Pr;
        Need(h.State=="APPROVED" && h.Approval=="APPLIED" && f.Control.Last.HasValue,"PR_APPROVAL_REQUIRED",409);
        var submission=f.Control.Last!.Value;
        var history=await History(pr,submission,null,ct) ?? throw Error("PR_APPROVAL_REQUIRED",409);
        if (hold)
        {
            await LockApplication(history.Stream.Id,ct);
            await LockRevision(f,ct,participant:protectedBy!=null);
        }
        var sent=await FrozenSubmission(a.Environment,pr,submission,ct);
        var binding=Binding(pr,h.Revision,h.Body);
        var decision=history.First;
        var receipt=(await Chain(history,ct)).LastOrDefault();
        Need(!history.Gap && history.Stream.Revision==h.Revision && history.Stream.Unit==binding.Unit
            && sent.Subject==binding.Subject && sent.RoundId==Sequence(f.Control.Round)
            && decision.Subject==sent.Subject && decision.Scope==sent.Scope && decision.RoundId==sent.RoundId
            && decision.SubmissionId==submission && decision.Policy==sent.Policy && decision.Decision=="APPROVED"
            && history.Stream.Decision==decision.DecisionId && history.Stream.Instance==decision.InstanceId
            && receipt is { Application:"APPLIED",OutcomeCode:"APPROVED" } && receipt.Action==binding.Action,
            "PR_APPROVAL_REQUIRED",409);
        var receiptId=receipt!.ReceiptId;
        Need(await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_main_owner_v1.pr_application_receipts r
              JOIN cp6_main_owner_v1.pr_heads h USING(tenant_id,pr_id)
              JOIN cp6_main_owner_v1.pr_revisions v USING(tenant_id,pr_id,revision)
              WHERE r.tenant_id={Tenant} AND r.pr_id={pr} AND r.revision={h.Revision} AND r.receipt_id={receiptId}
                AND h.last_submission={submission} AND h.business_revision=r.revision
                AND cp6_pur_gr_v1.committed_tuple(r.xmin) AND cp6_pur_gr_v1.committed_tuple(h.xmin)
                AND cp6_pur_gr_v1.committed_tuple(v.xmin)
                AND NOT EXISTS(SELECT FROM cp6_main_owner_v1.pr_cancel_work w
                  WHERE w.tenant_id=h.tenant_id AND w.pr_id=h.pr_id AND NOT EXISTS (
                    SELECT FROM cp6_main_owner_v1.pr_cancel_results z WHERE z.tenant_id=w.tenant_id AND z.command_id=w.command_id)))
              AS "Value"
            """).SingleAsync(ct),"PR_APPROVAL_REQUIRED",409);

        var book=await Ledger(a,[f],false,ct);
        Need(book.Complete,"SOURCE_VERSION_CONFLICT",409);
        var rows=book.Roots.SelectMany(x=>x.Leaves).Where(x=>x.Row.Pr==pr && x.Row.Revision==h.Revision)
            .ToDictionary(x=>x.Row.Grant);
        var lines=f.Content.GetProperty("lines").EnumerateArray().ToDictionary(x=>x.GetProperty("prLineId").GetGuid());
        var leaves=new Dictionary<Guid,ConversionLeaf>();
        foreach (var grant in grants.Order())
        {
            var leaf=rows.GetValueOrDefault(grant) ?? throw Error("WHOLE_GRANT_REQUIRED");
            var held=protectedBy==null ? leaf.Row.State=="FREE" && leaf.Row.Claim==null :
                leaf.Row.State=="PROTECTED" && protectedBy.TryGetValue(grant,out var claim) && leaf.Row.Claim==claim;
            Need(held && leaf.Row.Effect==null && leaf.Row.Returned==null,
                "SOURCE_VERSION_CONFLICT",409);
            OriginalQuantity(leaf,leaf.Row.Quantity);
            leaves.Add(grant,new(leaf,lines[leaf.Row.Line!.Value]));
        }
        await VerifyClaimSources(a,f.Grant,h,pr,grants,ct,protectedBy,releasing);
        var ledger=Digest(Canonical(Element(new { pr,revision=Sequence(h.Revision),submission,receiptId,
            grants=leaves.Values.Select(x=>x.Leaf),edges=book.Edges })));
        var auth=Canonical(Element(new { tenantId=Tenant,a.Environment,a.Actor.UserId,pr,h.Legal,h.Site,
            a.Actor.DeptId,roles=a.Actor.RoleIds.Order(),scope=a.Actor.DataScopes.GetValueOrDefault(Resource,1),
            departments=a.Actor.CustomDeptIds.GetValueOrDefault(Resource,[]).Order(),policy=PolicyRef(f.Grant),
            submission,receiptId,unit=binding.Unit,binding.Subject,version=RowVersion(pr,f.Control.Version) }));
        return new(f,submission,receiptId,leaves,ledger,auth);
    }

    private static ConversionLeaf WholeLeaf(ConversionSource source,string line,PrNativeRef grant,string quantity,string uom)
    {
        var found=source.Leaves[Id(grant.Id)];
        var row=found.Leaf.Row;
        Need(row.Line==Id(line) && row.Quantity==Quantity(quantity) && row.Uom==uom &&
            Parse<PrNativeRef>(found.Leaf.Share.GetProperty("grantRef"))==grant,"WHOLE_GRANT_REQUIRED");
        return found;
    }

    internal static bool ExactPoQuantity(decimal value) =>
        value is >0 and <10000000000000m && decimal.Truncate(value*1000000m)==value*1000000m;
}
