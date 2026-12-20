using System.Globalization;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Oa;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Oa.ApprovalBusinessProfileV2;

namespace CP6.Core.Services.Fin;

public sealed record AssetApprovalPolicyV1(int HumanApprovals, int CurrencyScale, string Rounding, DateOnly From, DateOnly Until, Guid PolicyId, string Currency, Guid? CalendarId, Guid? StartPeriodId, DateTimeOffset ExpiresAt);

internal sealed class AssetApprovalStoreV1(CP6Context db, Guid environment)
{
    internal sealed record Frozen(Guid Id, Guid Ledger, Guid Root, Guid VersionId, long Revision,
        string Mode, byte[] Payload, string Digest)
    {
        internal ApprovalSubmissionWireV2.Parsed Original()
        {
            var value = ApprovalSubmissionWireV2.Parse(Payload);
            var subject = value.Value.Subject;
            if (value.Full != Digest || !value.Canonical.AsSpan().SequenceEqual(Payload) || value.Value.SubmissionId != Id
                || !For(AssetOwner).Accepts(subject) || subject.SubjectId != VersionId.ToString("D")
                || subject.BusinessRevision != Revision.ToString(CultureInfo.InvariantCulture)
                || value.Value.Snapshot.Schema != AssetSnapshotSchema || value.Value.Snapshot.Digest != subject.ContentDigest)
                throw Unavailable();
            return value;
        }
    }

    internal sealed record PolicyRow(string Id, string Version, string Owner, byte[] Payload, string Digest)
    {
        internal ApprovalPolicyV2 Reference => new(new(Owner, Id, Version), Version,
            new("sha256", "CANONICAL-JSON-1", Digest));

        internal AssetApprovalPolicyV1 Value()
        {
            var value = JsonSerializer.Deserialize<AssetApprovalPolicyV1>(Payload, ApprovalBindingOwnerV2.Json);
            if (value is null || value.HumanApprovals is < 1 or > 100 || value.CurrencyScale is < 0 or > 8
                || value.Rounding is not ("HALF_UP" or "HALF_EVEN")
                || value.From >= value.Until || value.PolicyId == Guid.Empty || value.Currency is not { Length: 3 }
                || !ApprovalCanonicalV2.Bytes(value).AsSpan().SequenceEqual(Payload) || ApprovalCanonicalV2.Hash(Payload) != Digest)
                throw Unavailable();
            return value;
        }
    }

    internal sealed record Fact(Guid Stream, Guid Decision, Guid Instance, Guid Submission, string Core,
        byte[] Payload, string Digest, string Disposition)
    {
        internal ApprovalDecisionWireV2.Parsed Original()
        {
            var parsed = ApprovalDecisionWireV2.Parse(Payload);
            if (parsed.Full != Digest || parsed.Core != Core || parsed.Value.DecisionId != Decision
                || parsed.Value.InstanceId != Instance || parsed.Value.SubmissionId != Submission)
                throw Unavailable();
            return parsed;
        }
    }

    private Guid Tenant => db.CurrentTenantId;
    internal static ScopeAuthorizationExceptionV1 Unavailable() => new("ASSET_APPROVAL_EVIDENCE_UNAVAILABLE", 503);

    internal Task<DateTimeOffset> Now(CancellationToken ct) => db.Database.SqlQueryRaw<DateTimeOffset>(
        "SELECT date_trunc('milliseconds',clock_timestamp()) AS \"Value\"").SingleAsync(ct);

    internal Task<PolicyRow?> CurrentPolicy(Guid ledger, string kind, CancellationToken ct) => db.Database.SqlQuery<PolicyRow>($"""
        SELECT p.id AS "Id",p.version AS "Version",p.owner AS "Owner",p.payload AS "Payload",p.digest AS "Digest"
        FROM cp6_asset_approval_v1.policy_heads h JOIN cp6_asset_approval_v1.policies p
        USING (environment_id,tenant_id,ledger_id,subject_kind,id,version)
        WHERE (h.environment_id,h.tenant_id,h.ledger_id,h.subject_kind)=({environment},{Tenant},{ledger},{kind})
        AND p.owner='FinancePolicy' AND cp6_asset_approval_v1.is_committed(p.xmin) AND cp6_asset_approval_v1.is_committed(h.xmin)
        FOR SHARE OF h
        """).SingleOrDefaultAsync(ct);

    internal Task<PolicyRow?> Policy(Guid ledger, string kind, ApprovalPolicyV2 policy, CancellationToken ct) => db.Database.SqlQuery<PolicyRow>($"""
        SELECT id AS "Id",version AS "Version",owner AS "Owner",payload AS "Payload",digest AS "Digest"
        FROM cp6_asset_approval_v1.policies WHERE (environment_id,tenant_id,ledger_id,subject_kind,id,version,owner,digest)
          =({environment},{Tenant},{ledger},{kind},{policy.Ref.Id},{policy.Version},{policy.Ref.Owner},{policy.Digest.Value})
        """).SingleOrDefaultAsync(ct);

    private IQueryable<Frozen> FrozenRows() => db.Database.SqlQuery<Frozen>($"""
        SELECT id AS "Id",ledger_id AS "Ledger",root_id AS "Root",version_id AS "VersionId",revision AS "Revision",
               mode AS "Mode",payload AS "Payload",payload_digest AS "Digest"
        FROM cp6_asset_approval_v1.submissions WHERE environment_id={environment} AND tenant_id={Tenant}
          AND cp6_asset_approval_v1.is_committed(xmin)
        """);

    internal Task<Frozen?> Submission(Guid id, CancellationToken ct) => FrozenRows().SingleOrDefaultAsync(x => x.Id == id, ct);

    internal Task<Frozen?> Version(Guid ledger, Guid versionId, long? revision, CancellationToken ct) => FrozenRows()
        .Where(x => x.Ledger == ledger && x.VersionId == versionId && (revision == null || x.Revision == revision))
        .OrderByDescending(x => x.Revision).FirstOrDefaultAsync(ct);

    internal Task<string?> BindingHead(string kind, CancellationToken ct) => db.Database.SqlQuery<string>($"""
        SELECT encode(sha256(convert_to(jsonb_build_array(r.revision,r.service_principal,r.evidence_mode,h.id,
                h.row_version,h.timeline_id,h.revision_id)::text,'UTF8')),'hex') AS "Value"
        FROM cp6_approval_binding_v2.registrations r JOIN cp6_approval_binding_v2.heads h
          USING (environment_id,tenant_id,biz_type,subject_kind,owner)
        WHERE r.environment_id={environment} AND r.tenant_id={Tenant} AND r.biz_type={AssetBizType}
          AND r.subject_kind={kind} AND r.owner={AssetOwner} AND r.snapshot_schema={AssetSnapshotSchema}
          AND r.fixed_route={AssetDecisionRoute} AND r.enabled
          AND cp6_asset_approval_v1.is_committed(r.xmin) AND cp6_asset_approval_v1.is_committed(h.xmin)
        FOR SHARE OF r,h
        """).SingleOrDefaultAsync(ct);

    internal Task<string?> BindingMode(string kind, CancellationToken ct) => db.Database.SqlQuery<string>($"""
        SELECT r.evidence_mode AS "Value" FROM cp6_approval_binding_v2.registrations r
        JOIN cp6_approval_binding_v2.heads h USING (environment_id,tenant_id,biz_type,subject_kind,owner)
        WHERE r.environment_id={environment} AND r.tenant_id={Tenant} AND r.biz_type={AssetBizType}
          AND r.subject_kind={kind} AND r.owner={AssetOwner} AND r.snapshot_schema={AssetSnapshotSchema}
          AND r.fixed_route={AssetDecisionRoute} AND r.enabled
        FOR SHARE OF r
        """).SingleOrDefaultAsync(ct);

    internal Task Add(Guid ledger, Guid root, Guid versionId, long revision, string mode, ApprovalSubmitCommandV2 value, CancellationToken ct)
    {
        var payload = ApprovalCanonicalV2.Bytes(value);
        var digest = ApprovalSubmissionWireV2.Parse(payload).Full;
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_asset_approval_v1.submissions(environment_id,tenant_id,id,ledger_id,root_id,version_id,revision,subject_kind,policy_id,policy_version,mode,payload,payload_digest)
            VALUES ({environment},{Tenant},{value.SubmissionId},{ledger},{root},{versionId},{revision},{value.Subject.SubjectKind},{value.Policy.Ref.Id},{value.Policy.Version},{mode},{payload},{digest});
            INSERT INTO cp6_asset_approval_v1.outbox(environment_id,tenant_id,id,submission_id,subject_kind,payload,payload_digest)
            VALUES ({environment},{Tenant},{value.OwnerOutboxId},{value.SubmissionId},{value.Subject.SubjectKind},{payload},{digest});
            """, ct);
    }

    internal async Task<ApprovalWithdrawalWireV2.Parsed?> Withdrawal(Guid submission, CancellationToken ct)
    {
        var bytes = await db.Database.SqlQuery<byte[]>($"""
            SELECT payload AS "Value" FROM cp6_asset_approval_v1.withdrawals
            WHERE (environment_id,tenant_id,submission_id)=({environment},{Tenant},{submission}) AND cp6_asset_approval_v1.is_committed(xmin)
            """).SingleOrDefaultAsync(ct);
        return bytes is null ? null : ApprovalWithdrawalWireV2.Parse(bytes);
    }

    internal Task AddWithdrawal(ApprovalWithdrawCommandV2 command, Guid actor, CancellationToken ct)
    {
        var original = ApprovalWithdrawalWireV2.Parse(ApprovalCanonicalV2.Bytes(command));
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_asset_approval_v1.withdrawals(environment_id,tenant_id,submission_id,command_id,actor_id,payload,digest)
            VALUES ({environment},{Tenant},{command.SubmissionId},{command.CommandId},{actor},{original.Canonical},{original.Hash});
            INSERT INTO cp6_asset_approval_v1.withdraw_outbox(environment_id,tenant_id,id,command_id,submission_id,payload,digest)
            VALUES ({environment},{Tenant},{command.OwnerOutboxId},{command.CommandId},{command.SubmissionId},{original.Canonical},{original.Hash});
            """, ct);
    }

    private IQueryable<Fact> Facts() => db.Database.SqlQuery<Fact>($"""
        SELECT stream_id AS "Stream",decision_id AS "Decision",instance_id AS "Instance",submission_id AS "Submission",
               core_hash AS "Core",payload AS "Payload",payload_hash AS "Digest",disposition AS "Disposition"
        FROM cp6_asset_approval_fact_v1.facts WHERE environment_id={environment} AND tenant_id={Tenant}
        """);

    internal Task<Fact?> Decision(Guid submission, CancellationToken ct) => Facts().SingleOrDefaultAsync(x => x.Submission == submission, ct);

    internal Task<Fact?> CommittedDecision(Guid submission, CancellationToken ct) => db.Database.SqlQuery<Fact>($"""
        SELECT stream_id AS "Stream",decision_id AS "Decision",instance_id AS "Instance",submission_id AS "Submission",
               core_hash AS "Core",payload AS "Payload",payload_hash AS "Digest",disposition AS "Disposition"
        FROM cp6_asset_approval_fact_v1.facts
        WHERE (environment_id,tenant_id,submission_id)=({environment},{Tenant},{submission})
          AND cp6_asset_approval_v1.is_committed(xmin)
        """).SingleOrDefaultAsync(ct);

    internal Task<Fact?> Stream(Guid stream, CancellationToken ct) => Facts().SingleOrDefaultAsync(x => x.Stream == stream, ct);

    internal Task<Fact[]> ConflictingFacts(ApprovalDecisionEnvelopeV2 e, CancellationToken ct) => Facts()
        .Where(x => x.Submission == e.SubmissionId || x.Instance == e.InstanceId || x.Decision == e.DecisionId).ToArrayAsync(ct);

    internal Task Record(ApprovalDecisionWireV2.Parsed parsed, Guid stream, string disposition, string evidenceHash, CancellationToken ct)
    {
        var e = parsed.Value;
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_asset_approval_fact_v1.facts(environment_id,tenant_id,decision_id,instance_id,submission_id,source_event_id,stream_id,
                payload,payload_hash,core_hash,disposition,source_evidence_hash)
            VALUES ({environment},{Tenant},{e.DecisionId},{e.InstanceId},{e.SubmissionId},{e.EventId},{stream},{parsed.Canonical},{parsed.Full},
                {parsed.Core},{disposition},{evidenceHash})
            """, ct);
    }

    private sealed record ReceiptRow(byte[] Payload, string Digest)
    {
        internal ApprovalApplicationReceiptV2 Original() => ApprovalCanonicalV2.Hash(Payload) == Digest
            ? ApprovalApplicationReceiptWireV2.Parse(Payload) : throw Unavailable();
    }

    internal async Task<ApprovalApplicationReceiptV2?> Latest(Guid stream, CancellationToken ct) =>
        (await db.Database.SqlQuery<ReceiptRow>($"""
            SELECT payload AS "Payload",payload_hash AS "Digest" FROM cp6_asset_approval_application_v1.receipts
            WHERE (environment_id,tenant_id,stream_id)=({environment},{Tenant},{stream}) AND cp6_asset_approval_v1.is_committed(xmin)
            ORDER BY revision DESC LIMIT 1
            """).SingleOrDefaultAsync(ct))?.Original();

    internal async Task<ApprovalApplicationReceiptV2[]> Receipts(Guid stream, long after, int limit, CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<ReceiptRow>($"""
            SELECT payload AS "Payload",payload_hash AS "Digest" FROM cp6_asset_approval_application_v1.receipts
            WHERE (environment_id,tenant_id,stream_id)=({environment},{Tenant},{stream}) AND revision>{after}
            ORDER BY revision LIMIT {limit}
            """).ToArrayAsync(ct);
        return rows.Select(row => row.Original()).ToArray();
    }

    internal async Task Append(ApprovalApplicationReceiptV2 receipt, CancellationToken ct)
    {
        var payload = ApprovalCanonicalV2.Bytes(receipt);
        var revision = long.Parse(receipt.ReceiptRevision, CultureInfo.InvariantCulture);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_asset_approval_application_v1.receipts(environment_id,tenant_id,id,event_id,submission_id,stream_id,revision,previous_id,payload,payload_hash)
            VALUES ({environment},{Tenant},{receipt.ReceiptId},{receipt.ReceiptEventId},{receipt.SubmissionId},{receipt.ReceiptStreamId},{revision},{receipt.PreviousReceiptId},{payload},{ApprovalCanonicalV2.Hash(payload)});
            INSERT INTO cp6_asset_approval_application_v1.outbox(environment_id,tenant_id,event_id,receipt_id,payload,payload_hash)
            VALUES ({environment},{Tenant},{receipt.ReceiptEventId},{receipt.ReceiptId},{payload},{ApprovalCanonicalV2.Hash(payload)});
            """, ct);
    }
}
