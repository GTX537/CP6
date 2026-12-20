using System.Globalization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.ErpIntegration;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using static CP6.Core.Services.Fin.CreditIdentityWireV1;

namespace CP6.Core.Services.Fin;

public sealed partial class CreditExposureOwnerV1
{
    private async Task<Session> LockBooking(Guid context, OperationsAccessV1 access, ReadScope scope, Guid operation,
        CreditCommandQueryRefV1 query, byte[] body, Intent intent, string action, CancellationToken ct)
    {
        var tx = db.Database.CurrentTransaction?.GetDbTransaction() ?? throw BpUseScopeGate.Unproven();
        BpUseScopeGate.RequireTransaction(db, tx, serializable: true);
        var ledger = scope.Ledger;
        var tenant = db.CurrentTenantId;
        var legal = ledger.LegalEntityKey;
        var bp = intent.Partner;
        var final = action == FinalAction;
        var invoice = query.CanonicalRoute == ArRoute;
        var reduce = query.CanonicalRoute == ReductionRoute;
        var plan = new List<string>();
        var uow = await db.Database.SqlQueryRaw<string>("""SELECT pg_current_xact_id()::text AS "Value" """).SingleAsync(ct);
        void Step(string name, string mode, object coordinate) =>
            plan.Add(name + "/" + mode + "/" + Digest("FIN-CREDIT/1/LOCK", new { tenant, uow, name, mode, coordinate }));

        await BpUseScopeGate.RequireBeforeEstimateAndQuoteAsync(db, ct);
        await AuthenticationCompletionGateV1.AcquireAsync(db, ct);
        await BpUseScopeGate.HoldIamAsync(db, ct);
        Step("IAM", "S", access.ActorId);
        await BpUseScopeGate.LockAsync(db, legal, false, ct);
        Step("BpScopeGuard", "S", legal);
        await BpUseScopeGate.LockCommandAsync(db, operation, ct);
        Step("BpCommand", "X", operation);
        var readable = await access.SourceAsync(OperationsOwnerV1.BusinessPartner, ct);
        var current = await readable.BusinessPartners().Where(p => p.Id == bp)
            .Select(p => new { p.CrmAccountId, p.BpCd }).SingleOrDefaultAsync(ct) ?? throw GlSourceWireV1.Hidden();
        BpUseMappingProof? mapping = null;
        if (current.CrmAccountId is { } mappingAccount)
            await Resource("MappingScope", new { legal, account = mappingAccount }, false);
        else Step("MappingScope", "EMPTY", legal);
        await Resource("ReverseClaim", new { legal, bp }, false);
        if (current.CrmAccountId is { } account)
        {
            mapping = await new ErpOrderAuthoritativePartnerUseSource(mappingAuthority ?? throw BpUseScopeGate.Unproven(), clock)
                .ReadMappingAsync(db, tx, tenant, account, current.BpCd, bp, legal, ct) ?? throw BpUseScopeGate.Unproven();
        }
        if (mapping is null && await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM main_bp.mapping_reverse_claims
                WHERE tenant_id={tenant} AND legal_entity_key={legal} AND bp_id={bp}) AS "Value"
            """).SingleAsync(ct)) throw BpUseScopeGate.Unproven();
        var revision = await db.Database.SqlQuery<long>($"""
            SELECT revision AS "Value" FROM main_bp.heads
            WHERE tenant_id={tenant} AND legal_entity_key={legal} AND bp_id={bp} FOR SHARE
            """).SingleOrDefaultAsync(ct);
        if (revision <= 0 || protection is null || !await BpUseScopeGate.PrimaryWriterAsync(db, legal, ct)
            || !await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM main_bp.scopes WHERE tenant_id={tenant} AND legal_entity_key={legal}
                    AND enabled AND coverage_complete FOR SHARE) AS "Value"
                """).SingleAsync(ct))
            throw BpUseScopeGate.Unproven();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT "Id" FROM public."T_WebBusinessPartner" WHERE "TenantId"={tenant} AND "Id"={bp} FOR SHARE
            """, ct);
        Step("BpRoot", "S", new { legal, bp });
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT slot FROM main_bp.relations WHERE tenant_id={tenant} AND legal_entity_key={legal} AND bp_id={bp} ORDER BY slot FOR SHARE
            """, ct);
        Step("BpRoleStatus", "S", new { legal, bp });
        BpUseReceipt? use = null;
        if (final && !invoice)
        {
            var purpose = intent.Action == "ORDER_CREATE" && !reduce ? "SALES_NEW_SOURCE" : "SALES_CONFIRM";
            var consumer = new BpUseSourceRef(BpUseParticipant.SalesOwner, operation.ToString("D"), "1", Hash(body), purpose);
            var enlisted = await new BpUseParticipant(db, protection, clock).EnlistAsync(tx,
                new(tenant, legal, bp, current.CrmAccountId, purpose, consumer, revision, mapping?.ExpectedRevision,
                    operation, access.ActorId.ToString("D"), operation.ToString("D"), mapping, new(access, partnerFinance, context)), ct);
            if (enlisted.Replayed || enlisted.Receipt.IsReusablePermit) throw BpUseScopeGate.Unproven();
            use = enlisted.Receipt;
        }
        else
        {
            await BpUseScopeGate.RequireGuardsAsync(db, ct);
            var profile = await BusinessPartnerWorkspaceV1.ReadUsePartnerAsync(db, protection, bp, legal, "Customer", revision, ct);
            if (profile.Code != current.BpCd) throw Error("PARTNER_CHANGED", 412);
        }
        var partner = await ReadPartner(context, access, scope, bp, null, ct);
        if (partner.Source.Availability == "NOT_AUTHORIZED") throw GlSourceWireV1.Hidden();
        if (PartnerReference(partner)?.Version != revision.ToString(CultureInfo.InvariantCulture)) throw Error("PARTNER_CHANGED", 412);

        var exclusive = final && !invoice ? intent.Order : null;
        var inventory = await sales.Inventory(partner.Key, access.ActorId, ct, shared: true, exclusiveOrder: exclusive);
        var disclosed = intent.Disclosed ?? intent.Prior?.DisclosedOrders ?? [];
        if (intent.Order.HasValue && !inventory.Orders.Any(x => x.OrderId == intent.Order)
            || disclosed.Except(inventory.Orders.Select(x => x.OrderId)).Any()) throw GlSourceWireV1.Hidden();
        Step("SalesOrder", exclusive is null ? "S" : "X", new { orders = inventory.Orders.Select(x => x.OrderId), exclusive });
        var now = clock.GetUtcNow();
        var policy = await policies.EffectiveInUowAsync(ledger.Id, access.ActorId, intent.Action, now, ct)
            ?? throw Error("POLICY_UNAVAILABLE");
        var binding = await new CreditGlRegistryV1(db, clock).FindCurrentInUowAsync(access.ActorId, policy.Scope, ct);
        if (binding.Body.Target != ledger.Scope(tenant)) throw GlSourceWireV1.Hidden();
        Step("FinancePolicy", "S", new { ledger.Id, policy.Digest, binding = ProofFor(binding) });
        await HoldPartner(ledger.Id, bp, ct);
        Step("CreditScope", "X", new { ledger.Id, bp });
        if (action != AdminAction && !await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_fin_credit_v1.writer_epochs
            WHERE tenant_id={tenant} AND partner_id={bp} AND ledger_id={ledger.Id} AND customer_key={partner.Key}
                AND state IN ('ACTIVE','SEALED') FOR SHARE) AS "Value"
            """).SingleAsync(ct)) throw Error("CREDIT_WRITER_INACTIVE", 409);
        if (invoice)
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT sequence FROM cp6_fin_ar_source_v1.clocks WHERE tenant_id={tenant} FOR UPDATE", ct);
        else
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT sequence FROM cp6_fin_ar_source_v1.clocks WHERE tenant_id={tenant} FOR SHARE", ct);
        await Resource("ArFrontier", tenant, invoice);
        await Resource("Lineage", new { ledger.Id, bp }, query.CanonicalRoute != ReservationRoute);
        await Resource("ReservationSet", new { ledger.Id, bp }, !reduce && !invoice);
        await Resource("Exception", new { ledger.Id, bp }, action is DecideAction or RequestAction);
        await Resource("CommandResult", operation, true);
        var cut = await ReadCut(ledger, partner, inventory, policy, access.ActorId, clock.GetUtcNow(), ct, held: true);
        var next = checked(await bookings.Revision(ledger.Id, bp, ct) + 1);
        return new(context, access, scope, operation, query, body, intent, partner, inventory, policy, cut, next, plan.ToArray(), use);

        async Task Resource(string name, object coordinate, bool write)
        {
            var key = Digest("FIN-CREDIT/1/RESOURCE", new { tenant, name, coordinate });
            if (write) await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key},0))", ct);
            else await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock_shared(hashtextextended({key},0))", ct);
            Step(name, write ? "X" : "S", coordinate);
        }
    }
}
