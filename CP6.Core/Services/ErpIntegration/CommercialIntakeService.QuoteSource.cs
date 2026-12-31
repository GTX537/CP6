using System.Data;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static CP6.Core.Services.ErpIntegration.CommercialCanonicalV1;
using static CP6.Core.Services.ErpIntegration.CommercialProtectionStoreV1;

namespace CP6.Core.Services.ErpIntegration;

public sealed partial class CommercialIntakeService
{
    private sealed class QuotePermission(Access initial, Func<CancellationToken, Task<Access>> readScope)
    {
        internal Access Initial { get; } = initial;
        private DateTimeOffset until = initial.Scope.ValidUntil;
        internal DateTimeOffset ValidUntil => until;

        internal void Include(Access current)
        {
            if (current.Stamp != Initial.Stamp) throw Failure("FORBIDDEN");
            until = Minimum(until, current.Scope.ValidUntil);
        }

        internal async Task Recheck(CancellationToken ct) => Include(await readScope(ct));

        internal void CheckTerms(DateTimeOffset at)
        {
            if (at >= until) throw FormalQuoteRulesV1.Missing();
        }
    }

    internal sealed class QuoteSource
    {
        private readonly CP6Context context;
        private readonly NpgsqlTransaction transaction;
        private readonly OperationsAccessV1 access;
        private readonly Guid actor;
        private readonly QuotePermission permission;
        private readonly string generation;
        private readonly Func<CancellationToken, Task> readOriginal;
        internal DateTimeOffset ValidUntil => permission.ValidUntil;
        internal QuotePartnerOriginV1 Origin { get; }
        internal BpUseSourceRef Request { get; }
        internal BpUseSourceRef Result { get; }

        private QuoteSource(CP6Context context, NpgsqlTransaction transaction, OperationsAccessV1 access,
            QuotePermission permission, string generation,
            QuotePartnerOriginV1 origin, BpUseSourceRef request, BpUseSourceRef result, Func<CancellationToken, Task> readOriginal)
        {
            this.context = context;
            this.transaction = transaction;
            this.access = access;
            actor = access.ActorId;
            this.permission = permission;
            this.generation = generation;
            this.readOriginal = readOriginal;
            Origin = origin;
            Request = request;
            Result = result;
        }

        // 一笔报价命令只对应一个交接根。锁登记和代次均随保存点回滚，重取同根不能复活旧证明。
        internal static async Task<QuoteSource?> Hold(CommercialIntakeService owner, CP6Context context, NpgsqlTransaction tx,
            OperationsAccessV1 access, QuotePartnerOriginV1 origin, FormalQuoteStoreV1.Original? creation,
            FormalQuoteOwnerV1.PartnerValidation validation, CancellationToken ct)
        {
            var permission = await owner.QuoteAccess(context, tx, access, origin, creation, ct);
            if (creation == null)
            {
                access.AtCommit(permission.Recheck);
                validation.SourceTerms += permission.CheckTerms;
                return null;
            }
            var previous = validation.Intake;
            if (previous != null && (!ReferenceEquals(previous.access, access) || !ReferenceEquals(previous.transaction, tx) ||
                previous.actor != access.ActorId ||
                previous.Origin.Tenant != origin.Tenant || previous.Origin.Id != origin.Id))
                throw BpUseScopeGate.LockUnproven();
            await EngineeringQuoteStoreV1.RequireCommitted(context, ct);
            await BpUseScopeGate.RequireBeforeEstimateAndQuoteAsync(context, ct);
            var db = tx.Connection!;
            var address = $"ic-handoff/{origin.Tenant:D}/CRM_HO/{origin.Id:D}";
            await OwnerAdmissionLocksV1.Hold(context, address, async () =>
            {
                if (await GenerationOf(context, ct) != "") throw BpUseScopeGate.LockUnproven();
                await LockRoot(db, tx, origin.Tenant, origin.Id, ct);
                var mark = Guid.NewGuid().ToString("D");
                await context.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_catalog.set_config('cp6.quote_ic_generation',{mark},true)", ct);
            }, ct);
            var generation = await GenerationOf(context, ct);
            if (!Guid.TryParseExact(generation, "D", out _)) throw BpUseScopeGate.LockUnproven();
            var initial = await owner.AcceptedQuote(db, tx, permission.Initial, origin, creation, ct);
            async Task ReadOriginal(CancellationToken token)
            {
                if (await owner.AcceptedQuote(db, tx, permission.Initial, origin, creation, token) != initial)
                    throw Failure("ORIGINAL_UNPROVEN");
            }
            var proof = new QuoteSource(context, tx, access, permission, generation, origin, initial.Request, initial.Result, ReadOriginal);
            if (previous == null)
            {
                access.AtCommit(last => validation.Intake!.CheckAccess(last));
                validation.SourceTerms += at => validation.Intake!.permission.CheckTerms(at);
            }
            else
            {
                if (previous.Origin != origin) throw BpUseScopeGate.LockUnproven();
                // 同代重读仅可收紧期限。新代次只能由回退后重新取得交接锁产生。
                if (previous.generation == generation)
                {
                    previous.permission.Include(permission.Initial);
                    return previous;
                }
                await proof.Recheck(ct);
                await proof.CheckAccess(ct);
            }
            return validation.Intake = proof;
        }

        private static Task<string> GenerationOf(CP6Context db, CancellationToken ct) =>
            db.Database.SqlQueryRaw<string>("""
                SELECT coalesce(pg_catalog.current_setting('cp6.quote_ic_generation',true),'') AS "Value"
                """).SingleAsync(ct);

        internal async Task RequireHeld(CP6Context db, NpgsqlTransaction tx, Guid subject, CancellationToken ct)
        {
            BpUseScopeGate.RequireTransaction(db, tx);
            if (!ReferenceEquals(db, context) || !ReferenceEquals(transaction, tx) || subject != actor ||
                db.CurrentTenantId != Origin.Tenant || await GenerationOf(db, ct) != generation)
                throw BpUseScopeGate.LockUnproven();
        }

        private async Task CheckAccess(CancellationToken ct)
        {
            await RequireHeld(context, transaction, access.ActorId, ct);
            await permission.Recheck(ct);
        }

        internal async Task Recheck(CancellationToken ct)
        {
            await RequireHeld(context, transaction, actor, ct);
            await readOriginal(ct);
        }
    }

    internal Task<QuoteSource?> HoldQuoteAsync(CP6Context context, NpgsqlTransaction tx, OperationsAccessV1 access,
        QuotePartnerOriginV1 origin, FormalQuoteStoreV1.Original? creation, FormalQuoteOwnerV1.PartnerValidation validation,
        CancellationToken ct) => QuoteSource.Hold(this, context, tx, access, origin, creation, validation, ct);

    // 运营外层已持 IAM 根。只借原连接和原事务，历史查回只检查当前披露范围，不再判断交易资格。
    private async Task<QuotePermission> QuoteAccess(CP6Context context, NpgsqlTransaction tx, OperationsAccessV1 access,
        QuotePartnerOriginV1 origin, FormalQuoteStoreV1.Original? creation, CancellationToken ct)
    {
        BpUseScopeGate.RequireTransaction(context, tx);
        if (tx.IsolationLevel != IsolationLevel.ReadCommitted || !access.OwnsContext(context) ||
            creation != null && (!access.HoldsWriteFence || creation.Origin != origin) ||
            context.CurrentTenantId != origin.Tenant || !origin.IsIntake) throw FormalQuoteRulesV1.Missing();
        var db = tx.Connection!;
        var actor = access.ActorId;
        var tenant = origin.Tenant;
        async Task<Access> ReadScope(CancellationToken token)
        {
            var query = await HoldAsync(db, tx, tenant, "query", token, actor, iamHeld: true);
            var result = await HoldAsync(db, tx, tenant, "result", token, actor, iamHeld: true);
            foreach (var item in new[] { query, result })
                if (!item.Scope.LegalEntities.Contains(origin.Legal, StringComparer.Ordinal) ||
                    string.IsNullOrWhiteSpace(item.Scope.FieldVersion) || !Mandatory.All(item.Visible.Contains) ||
                    !item.Visible.Contains("requestReason")) throw Failure("FORBIDDEN");
            return query with { Scope = query.Scope with { ValidUntil = Minimum(query.Scope.ValidUntil, result.Scope.ValidUntil) },
                Stamp = Digest("IC-QUOTE-ACCESS-1", new { query = query.Stamp, result = result.Stamp }) };
        }

        await store.RequireNativeAsync(db, tx, ct);
        return new(await ReadScope(ct), ReadScope);
    }

    // 在已持交接根下读出唯一已决版本。单有投影、回执或当前槽均不足以证明受理。
    private async Task<(BpUseSourceRef Request, BpUseSourceRef Result)> AcceptedQuote(NpgsqlConnection db,
        NpgsqlTransaction tx, Access read, QuotePartnerOriginV1 origin, FormalQuoteStoreV1.Original creation, CancellationToken ct)
    {
        var t = origin.Tenant;
        var h = origin.Id;
        var v = origin.Version;
        var row = await Find(db, tx, t, h, v, ct);
        if (row is not { State: "DECIDED", SafeCode: null } || row.Current != v || row.Generation != v ||
            row.Slot != v || row.Locator.LegalEntityKey != origin.Legal || row.Locator.Authority != origin.Owner ||
            row.Wire.Coordinates.Source.AccountId != origin.AccountId || row.Wire.Route.Contract != CommercialOriginalV1.Handoff)
            throw Failure("ORIGINAL_UNPROVEN");
        var route = row.Wire.Route;
        var source = row.Wire.Coordinates.Source;
        using var document = JsonDocument.Parse(row.Wire.OriginalBytes());
        var intent = document.RootElement.GetProperty("intent");
        if (!CoveredByHandoff(document.RootElement, read) ||
            FormalQuoteRulesV1.Digest(intent.GetProperty("requestReason").GetString()) != origin.ReasonDigest)
            throw Failure("ORIGINAL_UNPROVEN");
        var semantic = Digest("IC-HANDOFF-ALIAS-1", document.RootElement, omitRoot: ["eventId"]);
        var binding = Digest("IC-HANDOFF-BINDING-1", new
        {
            tenantId = t, sourceSystem = "CRM_HO", handoffId = h, route.Authority, route.LegalEntityKey,
            source.AccountId, source.OpportunityId, processingType = "ESTIMATE_AND_QUOTE"
        });
        await using var cmd = Command(db, tx, """
            SELECT first.route_version,first.producer,first.contract,first.epoch,
                   d.actor,d.operation_id,d.receipt_id,d.recorded_at,d.evidence_cipher,a.requirement_cipher,
                   r.producer,r.contract,r.epoch,r.event_id,r.body_hash,r.business_digest,r.original_cipher,
                   r.business_key,r.ordinal,c.execution_id,d.business_digest
              FROM erp_integration.ic_handoff_v1 root
              JOIN erp_integration.ic_inbox_v1 first ON first.tenant_id=root.tenant_id AND first.h=root.h
                AND first.v=1 AND first.bound_digest=root.binding_digest AND first.intent_digest=root.first_digest
              JOIN erp_integration.ic_request_v1 q ON q.tenant_id=root.tenant_id AND q.h=root.h AND q.legal=root.legal
              JOIN erp_integration.ic_decision_v1 d ON (d.tenant_id,d.h,d.v)=(q.tenant_id,q.h,q.v)
              JOIN erp_integration.ic_command_v1 c ON (c.tenant_id,c.h,c.v,c.actor,c.operation_id)=
                (d.tenant_id,d.h,d.v,d.actor,d.operation_id) AND c.state='COMMITTED'
              JOIN erp_integration.ic_intake_v1 a ON (a.tenant_id,a.h,a.v,a.outcome)=(d.tenant_id,d.h,d.v,d.outcome)
              JOIN erp_integration.ic_result_v1 r ON (r.tenant_id,r.h,r.v)=(d.tenant_id,d.h,d.v)
             WHERE root.tenant_id=@t AND root.h=@h AND root.legal=@legal AND root.authority=@owner
               AND root.account_id=@account AND root.opportunity_id=@opp AND root.binding_digest=@binding
               AND q.v=@v AND q.generation=@v AND q.event_id=@event AND q.intent_id=@intent
               AND q.intent_digest=@digest AND q.semantic_digest=@semantic
               AND d.outcome='ACCEPTED' AND a.intake_id=@intake AND r.contract='OPP-INTAKE/1'
            """, ("t", t), ("h", h), ("v", v), ("legal", origin.Legal), ("owner", origin.Owner),
            ("account", source.AccountId), ("opp", source.OpportunityId), ("binding", binding),
            ("event", Guid.Parse(row.Wire.Coordinates.EventId)), ("intent", source.IntentId),
            ("digest", source.IntentDigest), ("semantic", semantic), ("intake", origin.IntakeId!));
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct) || !MatchesRoute(route, reader, 0) || reader.GetInt64(18) != 1)
            throw Failure("ORIGINAL_UNPROVEN");
        var decider = new IcOperatorV1(t, reader.GetGuid(4));
        var operation = reader.GetGuid(5);
        var receipt = reader.GetString(6);
        var recorded = new DateTimeOffset(reader.GetDateTime(7));
        var audit = store.Open<Audit>(t, "decision", receipt, (byte[])reader[8]);
        using var requirement = store.Open<JsonDocument>(t, "requirement", origin.IntakeId!, (byte[])reader[9]);
        var producer = reader.GetString(10);
        var contract = reader.GetString(11);
        var epoch = reader.GetString(12);
        var eventId = reader.GetString(13);
        var address = Digest("IC-RESULT-ADDRESS-1", new { producer, contract, epoch, eventId });
        var original = store.Open<Original>(t, "result", address, (byte[])reader[16]);
        var result = original.Reopen();
        var data = result.Coordinates;
        using var answer = JsonDocument.Parse(result.OriginalBytes());
        var body = answer.RootElement;
        if (result.Route.TenantId != t || result.Route.LegalEntityKey != origin.Legal || result.Route.Authority != origin.Owner ||
            producer != origin.Owner || result.Route.Consumer != "CRM_OPP" || ResultKey(result.Route, data.EventId) != address ||
            result.BodyHash != reader.GetString(14) || data.BusinessDigest != reader.GetString(15) || data.BusinessDigest != reader.GetString(20) ||
            data.Source != source || data.Ordinal != "1" || data.BusinessKey != receipt || receipt != reader.GetString(17) ||
            audit.Actor != decider || audit.Input.Outcome != "ACCEPTED" || audit.Execution.OperationId != reader.GetGuid(19) ||
            audit.Context.Locator != row.Locator || audit.Context.SourceObservation.Source != source ||
            audit.Context.Detail.RequestBodyHash != row.Wire.BodyHash || recorded > creation.At ||
            !Same(requirement.RootElement, intent.GetProperty("requirement")) ||
            !body.GetProperty("outcome").ValueEquals("ACCEPTED") || !body.GetProperty("intakeId").ValueEquals(origin.IntakeId) ||
            body.GetProperty("ownerRecordedAt").GetDateTimeOffset() != recorded ||
            body.GetProperty("ownerEvidence").Deserialize<IcEvidenceRefV1>(CommercialCanonicalV1.Json) != audit.OwnerEvidence ||
            original.Transport.Trust != new IcTrustV1(origin.Owner, t, producer, contract, epoch, producer,
                audit.OwnerEvidence.ProofRef, recorded) ||
            origin.Digest != QuotePartnerOriginV1.IntakeDigest(FormalQuoteRulesV1.Digest(creation.Receipt.State.Body),
                row.Wire.BodyHash, result.BodyHash) || await reader.ReadAsync(ct)) throw Failure("ORIGINAL_UNPROVEN");
        await reader.DisposeAsync();
        var command = await Lookup(db, tx, decider, read, operation, null, ct);
        if (command?.Receipt != new IcReceiptV1(operation, "COMMITTED", origin.Owner, row.Locator, receipt,
            origin.IntakeId, eventId, recorded, null, false)) throw Failure("ORIGINAL_UNPROVEN");
        return (new(route.Producer, h.ToString("D"), source.RequestVersion, row.Wire.BodyHash, route.Contract),
            new(producer, origin.IntakeId!, source.RequestVersion, result.BodyHash, contract));
    }
}
