using System.Data;
using System.Data.Common;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.ErpIntegration;
using CP6.Core.Services.Integration;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private sealed class RenewalProbe : DbCommandInterceptor
    {
        internal int MappingLocks;
        internal int Audits;
        internal bool Abort;
        internal bool Omit;
        internal Action? AfterProof;
        internal DateTimeOffset? FinalClock;
        internal int ClockReads;

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FOR SHARE OF s,c,g")) MappingLocks++;
            if (Audits > 0 && FinalClock is { } at && command.CommandText.Contains("SELECT pg_catalog.clock_timestamp()"))
            {
                ClockReads++;
                var p = command.CreateParameter();
                p.ParameterName = "expiry";
                p.Value = at;
                command.Parameters.Add(p);
                command.CommandText = command.CommandText.Replace("pg_catalog.clock_timestamp()", "@expiry::timestamptz");
            }
            return ValueTask.FromResult(result);
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!command.CommandText.Contains("INSERT INTO main_bp.mapping_renewal_audit")) return result;
            Audits++;
            AfterProof?.Invoke();
            if (Omit) return InterceptionResult<int>.SuppressWithResult(1);
            if (Abort)
            {
                Abort = false;
                await using var fail = command.Connection!.CreateCommand();
                fail.Transaction = command.Transaction;
                fail.CommandText = "DO $$ BEGIN RAISE EXCEPTION '模拟整笔中止' USING ERRCODE='40001'; END $$;";
                await fail.ExecuteNonQueryAsync(cancellationToken);
            }
            return result;
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0442_Audit_rollback_40001_restarts_fetch_lost_commit_recovers_by_key()
    {
        var probe = new RenewalProbe();
        var lost = new CommitFault();
        await using var h = await Seed(probe, lost);
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
        using var http = new HttpClient();
        var source = new QuoteIntake(bridge, http);
        var f = await DirectSeal(h, intake: source);
        var capture = new RenewalSource(h.Db, source.Mapping);
        var ws = MappingService(h, h.Db, f.Quote.Protection, capture);
        var req = RenewalFor(f, source);
        probe.Omit = true;
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => ws.RenewMappingAsync(req));
        Assert.Equal(new[] { 0, 0, 0 }, await RenewalCounts(h.Db));
        probe.Omit = false;
        probe.Audits = 0;
        probe.FinalClock = DateTimeOffset.UtcNow.AddMinutes(15);
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => ws.RenewMappingAsync(req));
        Assert.Equal(1, probe.ClockReads);
        Assert.Equal(new[] { 0, 0, 0 }, await RenewalCounts(h.Db));
        probe.FinalClock = null;
        probe.Audits = 0;
        probe.Abort = true;
        var before = capture.Reads;
        probe.AfterProof = () => { if (!probe.Abort) lost.Armed = true; };
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => ws.RenewMappingAsync(req));
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN", error.Message);
        Assert.Equal(2, probe.Audits);
        Assert.Equal(before + 2, capture.Reads);
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var other = MappingService(h with { Db = observer }, observer, f.Quote.Protection, source.Mapping);
        var original = await other.RecoverMappingRenewalAsync(DirectLegal, req.CommandId);
        Assert.Equal(original, await other.RenewMappingAsync(req));
        Assert.Equal(new[] { 1, 1, 1 }, await RenewalCounts(observer));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0442_Concurrent_key_precommit_invisible_then_same_result()
    {
        var probe = new RenewalProbe();
        var hold = new HoldUseCommit();
        await using var h = await Seed(probe, hold);
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
        using var http = new HttpClient();
        var source = new QuoteIntake(bridge, http);
        var f = await DirectSeal(h, intake: source);
        var req = RenewalFor(f, source);
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var first = MappingService(h, h.Db, f.Quote.Protection, source.Mapping);
        var second = MappingService(h with { Db = other }, other, f.Quote.Protection, source.Mapping);
        await h.Db.Database.OpenConnectionAsync();
        await other.Database.OpenConnectionAsync();
        probe.AfterProof = () => hold.Enabled = true;
        var write = first.RenewMappingAsync(req);
        if (await Task.WhenAny(write, hold.Staged.Task) == write) await write;
        var late = second.RenewMappingAsync(req);
        try
        {
            await WaitForQuoteWriter(observer, ((NpgsqlConnection)h.Db.Database.GetDbConnection()).ProcessID,
                ((NpgsqlConnection)other.Database.GetDbConnection()).ProcessID, "advisory");
            Assert.Equal(new[] { 0, 0, 0 }, await RenewalCounts(observer));
        }
        finally { hold.Release.TrySetResult(); }
        Assert.Equal(await write, await late);
        Assert.Equal(new[] { 1, 1, 1 }, await RenewalCounts(observer));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0442_Replacement_and_selected_use_both_orders()
    {
        foreach (var changeFirst in new[] { true, false })
        {
            var hold = new HoldUseCommit();
            await using var h = await Seed(hold);
            await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
            using var http = new HttpClient();
            var source = new QuoteIntake(bridge, http) { NeedReplacement = true };
            var f = await DirectSeal(h, intake: source);
            await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
            await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
            await h.Db.Database.OpenConnectionAsync();
            await other.Database.OpenConnectionAsync();
            var writer = changeFirst ? h : h with { Db = other };
            var ws = MappingService(writer, writer.Db, f.Quote.Protection, source.Mapping);
            var req = RenewalFor(f, source);
            var proof = await ws.RenewMappingAsync(req);
            var cmd = DirectCommand(f, "ACCEPT") with { MappingRenewalId = proof.ProofId };
            var owner = changeFirst ? DirectOwner(h with { Db = other }, f, source: source) : f.Quote.Owner;
            var preview = await source.Preview(writer, ws, "REPLACE", source.Replacement.Id, source.Replacement.Code);
            hold.Enabled = true;
            Task first = changeFirst ? QuoteIntake.Apply(ws, preview) : Consume(owner, cmd);
            if (await Task.WhenAny(hold.Staged.Task, first) == first) await first;
            Task late = changeFirst ? Consume(owner, cmd) : QuoteIntake.Apply(ws, preview);
            try
            {
                await WaitForQuoteWriter(observer, ((NpgsqlConnection)h.Db.Database.GetDbConnection()).ProcessID,
                    ((NpgsqlConnection)other.Database.GetDbConnection()).ProcessID, "transactionid");
                Assert.Empty(await QuoteEffects(observer, cmd.UseKey));
            }
            finally { hold.Release.TrySetResult(); }
            await first;
            if (changeFirst)
            {
                await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => late);
                Assert.Empty(await QuoteEffects(observer, cmd.UseKey));
            }
            else
            {
                await late;
                Assert.Contains(proof.Reference, (await owner.RecoverPartnerAsync(cmd.CommandKey)).Receipt.DependencyRefs);
                Assert.Equal(2, (await QuoteEffects(observer, cmd.UseKey)).Length);
            }
            Assert.Equal(proof, await ws.RecoverMappingRenewalAsync(DirectLegal, req.CommandId));
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => ws.RenewMappingAsync(RenewalFor(f, source)));
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0442_Selection_expiry_after_writes_and_confirmed_abort_leave_no_orphans()
    {
        var probe = new QuoteWriteProbe();
        await using var h = await Seed(probe);
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
        using var http = new HttpClient();
        var source = new QuoteIntake(bridge, http);
        var f = await DirectSeal(h, intake: source);
        var ws = MappingService(h, h.Db, f.Quote.Protection, source.Mapping);
        var proof = await ws.RenewMappingAsync(RenewalFor(f, source));
        var accept = DirectCommand(f, "ACCEPT") with { MappingRenewalId = proof.ProofId };
        probe.FinalClock = proof.ExpiresAt;
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(f.Quote.Owner, accept));
        Assert.Equal(1, probe.ClockReads);
        Assert.Empty(await QuoteEffects(h.Db, accept.UseKey));
        probe.FinalClock = null;
        probe.AbortCount = 1;
        var result = await Consume(f.Quote.Owner, accept);
        Assert.Equal(3, probe.Inserts);
        Assert.Contains(proof.Reference, result.Receipt.DependencyRefs);
        Assert.Equal(2, (await QuoteEffects(h.Db, accept.UseKey)).Length);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0442_Same_root_both_orders_savepoint_reacquires_and_foreign_connection_rejected()
    {
        var counter = new RenewalProbe();
        await using var h = await Seed(counter);
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
        using var http = new HttpClient();
        var source = new QuoteIntake(bridge, http);
        var f = await DirectSeal(h, intake: source);
        var q = f.Quote;
        var ws = MappingService(h, h.Db, q.Protection, source.Mapping);
        var proof = await ws.RenewMappingAsync(RenewalFor(f, source));
        foreach (var participantFirst in new[] { false, true })
        {
            counter.MappingLocks = 0;
            var store = new FormalQuoteStoreV1(h.Db, ScopeEnvironment, "REAL", q.Protection);
            await using var tx = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            var native = (NpgsqlTransaction)tx.GetDbTransaction();
            await BpUseScopeGate.HoldIamAsync(h.Db, default);
            var access = new OperationsAccessV1(h.Db, q.Authority,
                await q.Authority.AuthorityAsync(FormalQuoteOwnerV1.Resource, "customer.decide", default)) { HoldsWriteFence = true };
            var creation = (await store.Operation(q.Created.OperationId, default))!;
            var seal = (await store.Version(q.Root, 1, default))!;
            var validation = new FormalQuoteOwnerV1.PartnerValidation(h.Db);
            var held = (await source.Service.HoldQuoteAsync(h.Db, native, access, creation.Origin!, creation, validation, default))!;
            var cmd = DirectCommand(f, "ACCEPT") with { MappingRenewalId = proof.ProofId };
            var participant = new BpUseParticipant(h.Db, q.Protection, TimeProvider.System);
            Task<BpUseParticipant.QuotePreparation> Prepare() => participant.PrepareQuote(native, access, ws,
                seal, cmd, null, validation, default, held);
            Task<BusinessPartnerWorkspaceV1.QuoteMapping> Map(NpgsqlTransaction use, Guid? id) =>
                ws.HoldQuoteMapping(access, use, held, f.Estimate.SourceFixture.Customer, validation, default, id);
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Map(native, proof.ProofId));
            await BpUseScopeGate.LockAsync(h.Db, DirectLegal, false, default);
            await tx.CreateSavepointAsync("prior");
            if (participantFirst) await Prepare();
            var initial = await Map(native, proof.ProofId);
            if (!participantFirst) await Prepare();
            Assert.Equal(1, counter.MappingLocks);
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Map(native, null));
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Map(native, Guid.NewGuid()));
            await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
            await using var foreign = await other.Database.BeginTransactionAsync();
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Map((NpgsqlTransaction)foreign.GetDbTransaction(), proof.ProofId));
            await foreign.RollbackAsync();
            await tx.RollbackToSavepointAsync("prior");
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => initial.Verify(default));
            var refreshed = await Map(native, proof.ProofId);
            Assert.NotEqual(initial.Generation, refreshed.Generation);
            Assert.Equal(2, counter.MappingLocks);
            await refreshed.Verify(default);
            Assert.Throws<OrderPriceCorrectionException>(() => refreshed.CheckTerms(proof.SourceAsOf.AddTicks(-10)));
            Assert.Throws<OrderPriceCorrectionException>(() => refreshed.CheckTerms(proof.ExpiresAt));
            await tx.RollbackAsync();
            Assert.Empty(await QuoteEffects(h.Db, cmd.UseKey));
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0442_Self_written_proof_before_and_after_savepoint_release_is_not_committed()
    {
        await using var h = await Seed();
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
        using var http = new HttpClient();
        var source = new QuoteIntake(bridge, http);
        var f = await DirectSeal(h, intake: source);
        var ws = MappingService(h, h.Db, f.Quote.Protection, source.Mapping);
        var proof = await ws.RenewMappingAsync(RenewalFor(f, source));
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var planted = Guid.NewGuid();
        await using var tx = await h.Db.Database.BeginTransactionAsync();
        await BpUseScopeGate.LockAsync(h.Db, DirectLegal, true, default);
        await tx.CreateSavepointAsync("prior");
        await tx.CreateSavepointAsync("nested");
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO main_bp.mapping_renewals(tenant_id,proof_id,legal_entity_key,account_id,bp_id,revision,
                scope_identity,decision_position,body_hash,source_as_of,expires_at,proof_hash,protected_proof)
            SELECT tenant_id,{planted},legal_entity_key,account_id,bp_id,revision,scope_identity,decision_position,
                repeat('b',64),source_as_of,expires_at,proof_hash,protected_proof
            FROM main_bp.mapping_renewals WHERE tenant_id={h.Tenant} AND proof_id={proof.ProofId}
            """);
        async Task Reject()
        {
            Assert.Equal("ENGINEERING_QUOTE_UNCOMMITTED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                () => CP6.Core.Services.Plm.EngineeringQuoteStoreV1.RequireCommitted(h.Db, default))).Message);
            Assert.Equal(new[] { 1, 1, 1 }, await RenewalCounts(observer));
        }
        await Reject();
        await tx.ReleaseSavepointAsync("nested");
        await Reject();
        await tx.RollbackToSavepointAsync("prior");
        Assert.Equal(new[] { 1, 1, 1 }, await RenewalCounts(h.Db));
        await tx.RollbackAsync();
        var cmd = DirectCommand(f, "ACCEPT") with { MappingRenewalId = planted };
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(f.Quote.Owner, cmd));
        Assert.Empty(await QuoteEffects(observer, cmd.UseKey));
        await using var tamper = await h.Db.Database.BeginTransactionAsync();
        await BpUseScopeGate.LockAsync(h.Db, DirectLegal, true, default);
        await Assert.ThrowsAsync<PostgresException>(() => h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE main_bp.mapping_renewals SET expires_at=expires_at+interval '1 hour' WHERE tenant_id={h.Tenant}
            """));
        await tamper.RollbackAsync();
    }
}
