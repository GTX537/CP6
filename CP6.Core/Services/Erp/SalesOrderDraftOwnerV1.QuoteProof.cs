using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;
using Admission = CP6.Core.Services.Erp.FormalQuoteOwnerV1.SalesAdmission;

namespace CP6.Core.Services.Erp;

internal static class QuoteSalesRegistrationV1
{
    internal static IServiceCollection AddQuoteSalesCreation(this IServiceCollection services) =>
        services.AddScoped<IQuoteSalesCreationV1>(sp => sp.GetRequiredService<SalesOrderDraftOwnerV1>());
}

public sealed partial class SalesOrderDraftOwnerV1 : IQuoteSalesCreationV1, IQuoteOrderAbsenceV1
{
    private const string QuoteContract = "ORD-QTN/1";
    private const string QuoteKind = "QTN";
    private Admission? admission;
    private (Guid Transaction, QuoteIntentSubjectV1 Subject)? absence;
    private QuoteDraftReceipt? staged;

    internal static Guid QuoteCommand(Guid intent) => StorageKey(new("ORD_DRAFT_CREATE_QTN", intent.ToString("D")));
    internal static string QuoteSlot(Guid tenant, Guid intent) =>
        $"cp6:sales-draft:{tenant:D}:source:" + JsonSerializer.Serialize(new[] { QuoteKind, intent.ToString("D") });

    private static Guid ProofId(string digest) => new(Convert.FromHexString(digest)[..16]);
    private static OrderPriceCorrectionException AdmissionRequired() => new("QUOTE_ORDER_ADMISSION_REQUIRED", 409);

    internal void BindQuote(Admission gate)
    {
        if (!gate.Matches(db, gate.Transaction) || !read.Owns(db) || !write.Owns(db)) throw AdmissionRequired();
        admission = gate;
        staged = null;
    }

    internal void BindAbsence(CP6Context context, QuoteIntentSubjectV1 subject, OperationsAccessV1 access)
    {
        if (!ReferenceEquals(db, context) || !access.OwnsContext(db) || !access.HoldsWriteFence ||
            db.Database.CurrentTransaction is not { } current) throw AdmissionRequired();
        absence = (current.TransactionId, subject);
    }

    private async Task HoldQuoteSlot(Guid intent, bool command, CancellationToken ct)
    {
        if (command)
        {
            var key = "command:" + QuoteCommand(intent).ToString("D");
            await OwnerAdmissionLocksV1.Hold(db, $"cp6:sales-draft:{Tenant:D}:{key}", () => Lock(key, ct), ct);
        }
        var slot = QuoteSlot(Tenant, intent);
        await OwnerAdmissionLocksV1.Hold(db, slot, () => db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended({slot},0))", ct), ct);
    }

    private Task<bool> HoldsSlot(Guid intent, CancellationToken ct) => db.Database.SqlQuery<bool>($"""
        SELECT EXISTS(SELECT FROM pg_catalog.pg_locks l,
          LATERAL (SELECT pg_catalog.hashtextextended({QuoteSlot(Tenant, intent)},0) AS k) s
          WHERE l.pid=pg_catalog.pg_backend_pid() AND l.locktype='advisory' AND l.granted
            AND l.mode='ExclusiveLock' AND l.objsubid=1 AND l.classid=(s.k >> 32)::integer::oid
            AND l.objid=(s.k & 4294967295)::oid) AS "Value"
        """).SingleAsync(ct);

    // 单号不构成无单证明。按规范槽同时查命令、历史根、独立来源、用途和分配。
    // 已废弃仍算已建，单边命中、未知结果或原件错位一律不签发。
    private enum SlotState { Vacant, Occupied, Unknown }
    private async Task<SlotState> Slot(Guid intent, CancellationToken ct)
    {
        var command = QuoteCommand(intent);
        var key = intent.ToString("D");
        var order = await db.Database.SqlQuery<Guid?>($"""
            SELECT order_id AS "Value" FROM cp6_sales_order_draft_v1.roots
            WHERE tenant_id={Tenant} AND source_kind='QTN' AND source_intent_key={key}
            """).SingleOrDefaultAsync(ct);
        if (order is Guid id)
        {
            var found = await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS (SELECT FROM cp6_sales_order_draft_v1.quote_sources q
                  JOIN public."T_Order" t ON t."TenantId"=q.tenant_id AND t."Id"=q.order_id
                  JOIN cp6_sales_order_draft_v1.roots r USING (tenant_id,order_id)
                  JOIN cp6_main_owner_v1.operations o ON o.tenant_id=q.tenant_id AND o.owner={Owner}
                    AND o.operation_id=q.command_id AND o.contract={QuoteContract} AND o.state='COMMITTED'
                  WHERE q.tenant_id={Tenant} AND q.intent_id={intent} AND q.order_id={id}
                    AND q.command_id={command} AND r.original_operation=q.command_id) AS "Value"
                """).SingleAsync(ct);
            return found ? SlotState.Occupied : SlotState.Unknown;
        }
        var effect = await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_main_owner_v1.operations WHERE tenant_id={Tenant} AND owner={Owner}
                AND (operation_id={command} OR (contract={QuoteContract} AND object_ids[2]={intent})))
              OR EXISTS(SELECT FROM cp6_sales_order_draft_v1.quote_sources WHERE tenant_id={Tenant}
                AND (intent_id={intent} OR command_id={command}))
              OR EXISTS(SELECT FROM cp6_quote_v1.allocations WHERE tenant_id={Tenant} AND intent_id={intent})
              OR EXISTS(SELECT FROM main_bp.use_receipts WHERE tenant_id={Tenant} AND consumer_owner='Main.Sales'
                AND consumer_id={key} AND purpose='SALES_NEW_SOURCE') AS "Value"
            """).SingleAsync(ct);
        return effect ? SlotState.Unknown : SlotState.Vacant;
    }

    async Task<QuoteOrderAbsenceV1?> IQuoteOrderAbsenceV1.Hold(CP6Context context, QuoteIntentSubjectV1 subject,
        CancellationToken ct)
    {
        if (absence is not { } bound || !ReferenceEquals(db, context) || Tenant != subject.Tenant ||
            bound.Subject != subject || bound.Transaction != db.Database.CurrentTransaction?.TransactionId) return null;
        OrderSourceFacts.RequireTransaction(db);
        await HoldQuoteSlot(subject.IntentId, false, ct);
        if (!await HoldsSlot(subject.IntentId, ct) || await Slot(subject.IntentId, ct) != SlotState.Vacant) return null;
        var digest = Digest(new { Owner, QuoteContract, subject, State = "ABSENT" });
        return new(subject, Owner, ProofId(digest), QuoteContract, digest, "ABSENT");
    }

    private async Task<OrderWriteOwnerV1.DraftAccess> CreationAccess(Admission gate, CancellationToken ct)
    {
        var s = gate.Subject;
        var department = await db.Database.SqlQuery<Guid?>($"""
            SELECT department_id AS "Value" FROM cp6_order_owner_v1.department_mappings
            WHERE tenant_id={Tenant} AND enabled AND code={s.SalesOrganization}
            """).SingleOrDefaultAsync(ct);
        if (department != s.DepartmentId || !await PostgreSqlOrganizationV1.Healthy(db).AnyAsync(x => x.Id == department, ct))
            throw Missing();
        foreach (var action in new[] { "query", "add" })
        {
            var grant = await gate.Access.ActionAsync("order", action, ct);
            if (grant.ActorId != s.Actor || !await grant.CanAccessEstimateDraft(s.Actor, department, ct)) throw Missing();
            grant.RequireAmountRead();
            grant.RequirePriceRead();
            if (action == "add")
            {
                grant.RequireAmountWrite();
                grant.RequirePriceWrite();
            }
        }
        return await read.ParticipateOrderReadAsync(async (disclosure, token) =>
        {
            OrderReadOwnerV1.RequireFullFields(disclosure);
            var draft = new OrderWriteOwnerV1.DraftAccess(write, read, disclosure);
            if (draft.Actor != s.Actor) throw Missing();
            await draft.RequireWrite("add", null, token);
            if (draft.UserName != gate.Access.Actor) throw Missing();
            return draft;
        }, ct);
    }

    private async Task<DateTimeOffset?> SalesDeadline(Admission gate, CancellationToken ct)
    {
        var validation = gate.Validation;
        if (validation.SalesUntil is not { } until || validation.CustomerObservation == null) return null;
        foreach (var grant in gate.Access.Authorities)
            if (grant.Source.TenantExpiresAt is DateTime expires && expires.ToUniversalTime() < until)
                until = new DateTimeOffset(expires.ToUniversalTime());
        if (gate.Binding.Origin.IsIntake)
        {
            if (validation.Mapping is not { } mapping || validation.Intake is not { } intake ||
                !ReferenceEquals(mapping.Proof.Transaction, gate.Transaction)) return null;
            var p = mapping.Proof;
            var deadline = mapping.RenewalId is Guid selected
                ? await db.Database.SqlQuery<DateTimeOffset?>($"""
                    SELECT expires_at AS "Value" FROM main_bp.mapping_renewals
                    WHERE tenant_id={Tenant} AND proof_id={selected} AND bp_id={p.Partner}
                      AND account_id={p.Current.AccountId} AND revision={p.ExpectedRevision}
                      AND legal_entity_key={p.Current.LegalEntityKey} AND proof_hash={mapping.References[^1].Digest}
                    """).SingleOrDefaultAsync(ct)
                : await db.Database.SqlQuery<DateTimeOffset?>($"""
                    SELECT o.expires_at AS "Value" FROM main_bp.mapping_revisions r
                    JOIN main_bp.mapping_account_observations o ON o.tenant_id=r.tenant_id
                      AND o.observation_id=r.identity_observation_id AND o.account_id=r.account_id
                    WHERE r.tenant_id={Tenant} AND r.account_id={p.Current.AccountId} AND r.revision={p.ExpectedRevision}
                      AND r.legal_entity_key={p.Current.LegalEntityKey} AND r.bp_id={p.Partner}
                    """).SingleOrDefaultAsync(ct);
            if (deadline == null) return null;
            until = new[] { until, deadline.Value, intake.ValidUntil }.Min();
        }
        return until.ToUniversalTime();
    }

    public async Task<QuoteSalesProofV1?> ReadAsync(CP6Context context, NpgsqlTransaction transaction,
        QuoteSalesSubjectV1 subject, bool hold, CancellationToken ct)
    {
        if (!ReferenceEquals(db, context) || admission is not { } gate || gate.Subject != subject ||
            !gate.Matches(context, transaction) || gate.Intent.State != "PREPARED" ||
            gate.Intent.Revision != subject.IntentRevision || gate.Intent.Intent.IntentId != subject.IntentId ||
            Digest(gate.Intent.Intent) != subject.IntentDigest || gate.Seal.Version?.Digest != subject.SealDigest ||
            gate.Seal.VersionNo != subject.VersionNo || gate.Seal.EnvironmentId != subject.Environment ||
            gate.Seal.QuoteId != subject.QuoteId || Digest(gate.Plan) != subject.PlanDigest) return null;
        OrderSourceFacts.RequireTransaction(db, transaction);
        if (hold)
        {
            await EngineeringQuoteStoreV1.RequireCommitted(db, ct);
            await HoldQuoteSlot(subject.IntentId, gate.Adopting, ct);
        }
        if (!await HoldsSlot(subject.IntentId, ct)) return null;
        var access = await CreationAccess(gate, ct);
        if (await SalesDeadline(gate, ct) is not { } until) return null;
        var state = await Slot(subject.IntentId, ct);
        if (!hold && staged is { } own && gate.Adopting)
        {
            if (state != SlotState.Occupied || !await MatchesStaged(gate, own, ct)) return null;
            state = SlotState.Vacant;
        }
        if (state == SlotState.Unknown) return null;
        var eligible = state == SlotState.Vacant;
        var digest = Digest(new { Owner, QuoteContract, subject, gate.Expected, access.CreationAuthority, until, eligible });
        return new(subject, Owner, ProofId(digest), QuoteContract, digest, until, eligible, true);
    }
}
