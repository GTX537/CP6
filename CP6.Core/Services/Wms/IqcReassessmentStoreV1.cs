using System.Text.Json.Serialization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Pur;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CP6.Core.Services.Wms;

// 旧清单的非空复核号已代表 VERIFIED。仅未核或退回的历史失败另写状态。
public sealed record IqcPriorFailureV1(EngineeringSourceRefV1 Measurement, Guid? Review,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ReviewDisposition = null);
// Evaluation 始终对应最新测量。只有沿用行才有 ReuseEvaluation，旧版缺项仍可按原摘要查回。
public sealed record IqcOldSlotChoiceV1(Guid OldSlot, Guid Sample, EngineeringSourceRefV1 Measurement,
    Guid? Review, string Evaluation, string Action, Guid? NewSlot, string Reason,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ReuseEvaluation = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IqcPriorFailureV1[]? PriorFailures = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IqcRetestFailureV1[]? RetestFailures = null);
public sealed record IqcNewSlotChoiceV1(Guid Slot, string Action, Guid? OldSlot);
// 未测的复测槽没有测量行，仍按组列出全部槽号。完整观察、复核和裁决留在同一清单的依据快照。
public sealed record IqcExcludedRetestV1(Guid EpisodeId, Guid BaseSlotId, EngineeringSourceRefV1 OriginalHead,
    EngineeringSourceRefV1 Approval, Guid[] SlotIds, string Reason,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] EngineeringSourceRefV1[]? RulingApprovals = null);
public sealed record IqcReassessmentLinesV1(IqcOldSlotChoiceV1[] Old, IqcNewSlotChoiceV1[] New,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IqcExcludedRetestV1[]? ExcludedRetests = null)
{
    // 与冻结内容使用同一规范编码，按值比较有序的逐槽行及其嵌套历史引用。
    internal bool Matches(IqcReassessmentLinesV1? submitted) =>
        submitted?.Old != null && submitted.New != null &&
        IqcEvidenceV1.Encode(this).AsSpan().SequenceEqual(IqcEvidenceV1.Encode(submitted));
}
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IqcReassessmentInputV1(long ExpectedRevision, string BasisDigest, IqcReassessmentLinesV1 Lines, string Reason);

// 只有当前任务尚未签发就被更正时，才另存实际签发任务的头。历史清单缺少新增字段时仍按原字节验摘要。
public sealed record IqcIssuedTaskHeadV1(Guid TaskId, long TaskRevision, long ResultRevision, long ResultSetHead,
    Guid ReopenId, string SnapshotDigest);
public sealed record IqcReassessmentBasisV1(Guid TaskId, Guid Environment, long TaskRevision, long ResultRevision,
    Guid ReopenId, GoodsReceiptRangeResolutionV1 Range, FulfilmentRefV1 InboundRequest, IqcDecisionV1 PreviousDecision,
    string GrDigest, string StockDigest, string SourceDigest, string HeadDigest, QualityMembershipV1 OriginalMembership,
    QualityPopulationV1 Population, QualityTaskContextV1 Context, QualityPolicyResolutionV1 Policy,
    IqcObservationProgramV1 Program, IqcObservationSnapshotV1 Snapshot, IqcSlotV1[] Slots,
    EngineeringSourceRefV1 ReuseRule, Guid[] RequireNew,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? ResultSetHead = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IqcIssuedTaskHeadV1? IssuedTask = null);
public sealed record IqcReassessmentOptionsV1(long Revision, string Etag, string BasisDigest,
    IqcReassessmentBasisV1 Basis, IqcReassessmentLinesV1 Lines);
public sealed record IqcReassessmentReceiptV1(Guid RequestKey, Guid TaskId, long Revision, string State,
    string ContentDigest, string Etag);
public sealed record IqcReassessmentVersionV1(IqcReassessmentReceiptV1 Receipt, IqcReassessmentInputV1 Input,
    IqcReassessmentBasisV1 Basis, Guid Author, Guid? Approver, EngineeringSourceRefV1 Authority,
    string AuthorityDigest, string PermissionVersion, string? PreviousTag);
public sealed record IqcReassessmentCheckV1(string State, string? Reason, IqcReassessmentReceiptV1? Receipt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IqcRetestIssueV1? Issue = null);

public sealed record IqcRetestIssueV1(string? MemberId, string Message)
{
    public static IqcRetestIssueV1? From(OrderPriceCorrectionException error) =>
        error.Data[nameof(IqcRetestIssueV1)] as IqcRetestIssueV1;

    internal OrderPriceCorrectionException Reject(string code) =>
        new(code, 422) { Data = { [nameof(IqcRetestIssueV1)] = this } };
}

// 专业来源只证明本次复用规则和需重测的选择。批准决定和逐槽清单始终由 IQC 维护。
internal sealed record IqcReuseRequestV1(Guid Task, GoodsReceiptRangeResolutionV1 Range,
    IqcObservationSnapshotV1 Snapshot, IqcObservationProgramV1 Original, IqcObservationProgramV1 Program,
    QualityPolicyResolutionV1 Policy, IqcSlotV1[] Selection, string InputDigest);
internal sealed record IqcReuseCutV1(Guid Tenant, Guid Environment, string Mode, Guid Actor, IDbContextTransaction Transaction,
    string InputDigest, EngineeringSourceRefV1 Rule, Guid[] RequireNew);
internal interface IIqcReassessmentSourceV1
{
    string RuleOwner { get; }
    Task<IqcReuseCutV1?> HoldReuseAsync(CP6Context db, Guid actor, Guid environment, IqcReuseRequestV1 request,
        CancellationToken ct);
}

internal sealed class IqcReassessmentStoreV1(CP6Context db, Guid environment)
{
    internal const string Contract = "Main.Wms.Iqc.Reassessment.v1";
    internal string JournalOwner(Guid actor) => $"{Contract}/{environment:D}/{actor:D}";

    // 用当前连接的有效权限做准入，不向组成员补授。按 OID 查询，撤组后不必先解析已不可见的表。
    internal Task<bool> CanRead(CancellationToken ct) => db.Database.SqlQueryRaw<bool>("""
        SELECT EXISTS (SELECT FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid=c.relnamespace
            WHERE n.nspname='cp6_wms_iqc_v1' AND c.relname='reassessments'
              AND pg_catalog.has_schema_privilege(n.oid,'USAGE') AND pg_catalog.has_table_privilege(c.oid,'SELECT')) AS "Value"
        """).SingleAsync(ct);

    internal Task<bool> CanHold(bool verify, CancellationToken ct) => db.Database.SqlQuery<bool>($"""
        SELECT ({verify} OR pg_catalog.has_table_privilege('cp6_wms_iqc_v1.reassessments','INSERT'))
           AND pg_catalog.has_function_privilege('cp6_pur_gr_v1.hold_arrival(uuid,uuid)','EXECUTE')
           AND pg_catalog.has_function_privilege('cp6_pur_gr_v1.hold_receipt(uuid,uuid)','EXECUTE')
           AND pg_catalog.has_function_privilege('cp6_inbound_receipt_v1.hold_source(uuid,text)','EXECUTE')
           AND pg_catalog.has_function_privilege('cp6_inbound_receipt_v1.hold_request(uuid,uuid)','EXECUTE')
           AND pg_catalog.has_table_privilege('cp6_inbound_receipt_v1.source_roots','INSERT') AS "Value"
        """).SingleAsync(ct);

    internal async Task<IqcReassessmentVersionV1?> Read(Guid task, long? revision, CancellationToken ct)
    {
        var rows = db.Database.SqlQuery<IqcInspectionStoreV1.Original>($"""
            SELECT body AS "Body", digest AS "Digest" FROM cp6_wms_iqc_v1.reassessments
            WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment} AND task_id={task}
              AND ({revision ?? 0L}=0 OR revision={revision ?? 0L})
              AND writer_xid IS DISTINCT FROM pg_catalog.pg_current_xact_id_if_assigned()
            ORDER BY revision DESC LIMIT 1
            """);
        if (revision is <= 0) return null;
        var row = await rows.SingleOrDefaultAsync(ct);
        if (row == null) return null;
        var version = IqcInspectionStoreV1.Decode<IqcReassessmentVersionV1>(row);
        if (version.Receipt.TaskId != task || version.Basis.TaskId != task || version.Basis.Environment != environment ||
            revision != null && version.Receipt.Revision != revision || version.Input.ExpectedRevision + 1 != version.Receipt.Revision ||
            version.Input.BasisDigest != IqcEvidenceV1.Digest(version.Basis) ||
            version.Receipt.ContentDigest != Content(version.Author, version.Input) ||
            version.Receipt.Etag != Tag(task, version.Receipt.Revision, version.Receipt.ContentDigest))
            throw new OrderPriceCorrectionException("IQC_ORIGINAL_UNPROVEN", 503);
        return version;
    }

    internal static string Content(Guid author, IqcReassessmentInputV1 input) =>
        IqcEvidenceV1.Digest(new { author, input.BasisDigest, input.Lines, input.Reason });

    internal static string Tag(Guid task, long revision, string digest) => $"\"IQCR1:{task:D}:{revision}:{digest}\"";

    internal Task<bool> Staged(Guid task, CancellationToken ct) => db.Database.SqlQuery<bool>($"""
        SELECT EXISTS(
            SELECT FROM cp6_wms_iqc_v1.reassessments WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment}
              AND task_id={task} AND writer_xid=pg_catalog.pg_current_xact_id_if_assigned()
            UNION ALL SELECT FROM cp6_wms_iqc_v1.observation_events WHERE tenant_id={db.CurrentTenantId}
              AND environment_id={environment} AND task_id={task} AND writer_xid=pg_catalog.pg_current_xact_id_if_assigned()
            UNION ALL SELECT FROM cp6_wms_iqc_v1.dispositions WHERE tenant_id={db.CurrentTenantId}
              AND environment_id={environment} AND task_id={task} AND writer_xid=pg_catalog.pg_current_xact_id_if_assigned()
        ) AS "Value"
        """).SingleAsync(ct);

    internal async Task Append(IqcReassessmentVersionV1 version, Guid actor, byte[] input, CancellationToken ct)
    {
        var receipt = version.Receipt;
        var body = IqcEvidenceV1.Encode(version);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_wms_iqc_v1.reassessments
              (tenant_id,environment_id,task_id,revision,scope_version,actor_id,operation_id,author_id,state,body,digest)
            VALUES ({db.CurrentTenantId},{environment},{receipt.TaskId},{receipt.Revision},{version.Basis.Range.ScopeVersion},
              {actor},{receipt.RequestKey},{version.Author},{receipt.State},{body},{MainOwnerOperationJournalV1.Digest(body)})
            """, ct);
        await new MainOwnerOperationJournalV1(db).Store(JournalOwner(actor), Contract, receipt.RequestKey, actor, input, receipt,
            [receipt.TaskId], new { receipt.TaskId, receipt.State, receipt.Revision, receipt.ContentDigest, version.Author,
                version.Approver, version.Authority, version.AuthorityDigest, version.PermissionVersion, version.Basis.ReopenId }, ct);
    }
}
