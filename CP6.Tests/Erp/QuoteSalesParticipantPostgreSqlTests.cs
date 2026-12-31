using System.Data.Common;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Tests.Platform;
using CP6.Core.Services.Sys;
using CP6.WebApi.Controllers.Erp;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static FormalQuoteOwnerV1 SalesQuote(Harness h, LedgerSample f)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => SalesDraftOwnerFor(h));
        services.AddQuoteSalesCreation();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var sales = scope.ServiceProvider.GetRequiredService<IQuoteSalesCreationV1>();
        Assert.Same(scope.ServiceProvider.GetRequiredService<SalesOrderDraftOwnerV1>(), sales);
        Assert.IsAssignableFrom<IQuoteOrderAbsenceV1>(sales);
        return DirectOwner(h, f.Offer.Fixture, evidence: f.Offer.Source, salesCreation: sales);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412C1_A1_Production_order_owner_proves_the_same_plan_without_consuming_it()
    {
        await using var h = await Seed();
        var f = await PreviewSample(h);
        var owner = SalesQuote(h, f);
        var body = await PreviewInput(owner, f);
        var first = await owner.PreviewOrderSource(f.Root, 1, body, IntentHeaders(Guid.NewGuid()), default);
        await owner.PreviewOrderSource(f.Root, 1, body with { ExpectedPlanId = first.Preview!.PlanId },
            IntentHeaders(Guid.NewGuid()), default);
        var book = await PreviewBook(h, f);
        Assert.Equal(2, book.Previews.Length);
        var proof = Assert.Single(book.Previews.Select(x => x.Sales).Distinct());
        Assert.True(proof!.Eligible);
        Assert.Equal(h.User, proof.Subject.Actor);
        Assert.True(proof.ValidUntil <= f.Seal.Content.Sources.ValidUntil);
        Assert.True(proof.ValidUntil <= f.Offer.Source.Expires);
        Assert.Empty(book.Claims);
        Assert.Empty(book.Set.Allocations);
        Assert.Equal(2, await UseReceiptCount(h));
        Assert.False(await h.Db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_sales_order_draft_v1.roots WHERE tenant_id={h.Tenant}) AS "Value"
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412C1_A2_Wrong_subject_is_unproven_and_an_unknown_command_blocks_both_paths()
    {
        await using var h = await Seed();
        var f = await PreviewSample(h);
        var sales = SalesDraftOwnerFor(h);
        var owner = DirectOwner(h, f.Offer.Fixture, evidence: f.Offer.Source, salesCreation: sales);
        var body = await PreviewInput(owner, f);
        var first = await owner.PreviewOrderSource(f.Root, 1, body, IntentHeaders(Guid.NewGuid()), default);
        var book = await PreviewBook(h, f);
        var subject = Assert.Single(book.Previews).Sales!.Subject;
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            var native = (NpgsqlTransaction)tx.GetDbTransaction();
            Assert.Null(await sales.ReadAsync(h.Db, native, subject with { Actor = Guid.NewGuid() }, true, default));
            Assert.Null(await sales.ReadAsync(h.Db, native, subject with { PlanDigest = Digest("异体") }, false, default));
            // 只有销售命令，缺少订单和采用原件，不得据此签发无单证明。
            await new MainOwnerOperationJournalV1(h.Db).Store(SalesOrderDraftOwnerV1.Owner, "ORD-QTN/1",
                SalesOrderDraftOwnerV1.QuoteCommand(body.OrderIntentId), h.User, null, new { }, [body.OrderIntentId],
                new { }, default);
            await tx.CommitAsync();
        }
        var next = IntentApi(owner, Guid.NewGuid(), first.Intent.ETag);
        Assert.Contains("QUOTE_ORDER_ABSENCE_UNPROVEN", AcceptanceRefusal(next,
            await next.CancelIntent(f.Root, body.OrderIntentId, new("暂缓"), default), 503));
        var request = IntentApi(owner, Guid.NewGuid());
        Assert.Contains("QUOTE_SALES_CREATION_UNPROVEN", AcceptanceRefusal(request,
            await request.PreviewOrderSource(f.Root, 1, body, default), 503));
        Assert.Equal("PREPARED", (await owner.ReadOrderIntent(f.Root, body.OrderIntentId, default)).State);
        Assert.Equal(2, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412C1_A3_Cancel_holds_the_sales_slot_until_commit_and_never_releases_quantity()
    {
        var probe = new IntentProbe();
        await using var h = await Seed(probe);
        var f = await PreviewSample(h);
        var owner = SalesQuote(h, f);
        var prepared = await owner.PrepareOrderIntent(f.Root, 1, IntentInput(f), IntentHeaders(Guid.NewGuid()), default);
        var id = prepared.Intent.OrderIntentId;
        var api = IntentApi(owner, Guid.NewGuid(), prepared.Intent.ETag);
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var tx = await other.Database.BeginTransactionAsync();
        probe.Hold = true;
        var cancel = api.CancelIntent(f.Root, id, new("取消本次转单"), default);
        async Task<bool> Available() => await other.Database.SqlQuery<bool>($"""
            SELECT pg_try_advisory_xact_lock(hashtextextended({SalesOrderDraftOwnerV1.QuoteSlot(h.Tenant, id)},0)) AS "Value"
            """).SingleAsync();
        try
        {
            if (await Task.WhenAny(cancel, probe.Held.Task) == cancel) await cancel;
            Assert.False(await Available());
        }
        finally { probe.Release.TrySetResult(); }
        var result = AcceptanceData<QuoteIntentCommandV1>(api, await cancel);
        Assert.Equal("CANCELLED", result.Intent.State);
        Assert.True(await Available());
        await tx.RollbackAsync();
        var book = await PreviewBook(h, f);
        Assert.Empty(book.Claims);
        Assert.Empty(book.Releases);
        Assert.Equal(1, book.Set.AllocationSetRevision);
        Assert.Equal(2, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412C1_A4_Replay_needs_current_read_but_no_new_write_and_hides_missing_subkeys()
    {
        await using var h = await Seed();
        var f = await PreviewSample(h);
        var owner = SalesQuote(h, f);
        var body = await PreviewInput(owner, f);
        var key = Guid.NewGuid();
        var first = await owner.PreviewOrderSource(f.Root, 1, body, IntentHeaders(key), default);
        var menu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == "erp-order");
        Assert.Equal(1, await h.Db.Sys_RoleActions.Where(a => a.RoleId == 72 && a.MenuId == menu.MenuId && a.ActionCode == "add")
            .ExecuteDeleteAsync());
        Assert.Equal(Digest(first), Digest(await owner.RecoverCommand(key, default)));
        Assert.Equal(Digest(first), Digest(await owner.PreviewOrderSource(f.Root, 1, body, IntentHeaders(key), default)));
        var api = IntentApi(owner, Guid.NewGuid());
        var missing = AcceptanceRefusal(api, await api.PreviewOrderSource(f.Root, 1,
            body with { ExpectedPlanId = Guid.NewGuid() }, default), 404);
        Assert.Equal(missing, AcceptanceRefusal(api, await api.PreviewOrderSource(f.Root, 1, body, default), 404));
        h.Db.Sys_RoleFieldPerms.Add(new() { RoleId = 72, ResourceKey = "order", FieldName = "Amount", Access = 3 });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        api = IntentApi(owner, key);
        Assert.Equal(missing, AcceptanceRefusal(api, await api.PreviewOrderSource(f.Root, 1, body, default), 404));
        Assert.Equal(missing, AcceptanceRefusal(api, await api.PreviewOrderSource(f.Root, 1,
            body with { OrderIntentId = Guid.NewGuid() }, default), 404));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412C1_D1_Only_the_approvers_own_missing_department_is_ineligible()
    {
        await using var h = await Seed();
        var f = await PreviewSample(h);
        var owner = SalesQuote(h, f);
        var body = await PreviewInput(owner, f);
        var reviewer = f.Offer.Fixture.Quote.Reviewer;
        var menu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == FormalQuoteOwnerV1.Resource);
        foreach (var action in new[] { "query", "confirm" })
            h.Db.Sys_RoleActions.Add(new() { RoleId = 73, MenuId = menu.MenuId, ActionCode = action });
        h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 73, ResourceKey = FormalQuoteOwnerV1.Resource, ScopeType = 2 });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        await h.Db.Sys_Users.Where(u => u.Id == reviewer).ExecuteUpdateAsync(s => s.SetProperty(u => u.DeptId, (Guid?)null));
        await h.Db.Sys_UserRoles.Where(r => r.UserId == reviewer && r.RoleId == 72).ExecuteUpdateAsync(s => s.SetProperty(r => r.RoleId, 73));
        foreach (var type in new[] { 2, 3 })
        {
            await h.Db.Sys_RoleDataScopes.Where(r => r.RoleId == 73).ExecuteUpdateAsync(s => s.SetProperty(r => r.ScopeType, type));
            var api = IntentApi(owner, Guid.NewGuid());
            Assert.Contains("QUOTE_APPROVER_INELIGIBLE", AcceptanceRefusal(api,
                await api.PreviewOrderSource(f.Root, 1, body, default), 409));
        }
        Assert.Empty((await PreviewBook(h, f)).Previews);
    }

    private sealed class PlanReads : DbCommandInterceptor
    {
        internal int Count;
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData data, InterceptionResult<DbDataReader> result, CancellationToken ct = default)
        {
            if (command.CommandText.Contains("cp6_main_owner_v1.operations")) Count++;
            return ValueTask.FromResult(result);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412C1_D2_Other_actors_plan_and_absent_plan_are_identical_even_when_expired()
    {
        var clock = new QuoteWriteProbe();
        var reads = new PlanReads();
        await using var h = await Seed(clock, reads);
        var f = await PreviewSample(h);
        var owner = SalesQuote(h, f);
        var body = await PreviewInput(owner, f);
        var first = await owner.PreviewOrderSource(f.Root, 1, body, IntentHeaders(Guid.NewGuid()), default);
        var previous = Assert.Single((await PreviewBook(h, f)).Previews);
        var other = f.Offer.Fixture.Quote.Reviewer;
        var foreign = previous with { PlanId = Guid.NewGuid(), Sales = previous.Sales! with
            { Subject = previous.Sales.Subject with { Actor = other } } };
        await LedgerTransaction(h.Db, () => f.Store(h.Db).SavePreview(other, f.Root, foreign, default));
        clock.FinalClock = PreviewDeadline(f.Seal.Content.Body.ValidUntilUtc!.Value);
        var api = IntentApi(owner, Guid.NewGuid());
        async Task<string> Call(Guid id, int status) => AcceptanceRefusal(api,
            await api.PreviewOrderSource(f.Root, 1, body with { ExpectedPlanId = id }, default), status);
        Assert.Contains("QUOTE_EXPIRED", await Call(first.Preview!.PlanId, 409));
        async Task<(string Body, int Reads)> Hidden(Guid id)
        {
            reads.Count = 0;
            var response = await Call(id, 404);
            return (response, reads.Count);
        }
        Assert.Equal(await Hidden(Guid.NewGuid()), await Hidden(foreign.PlanId));
        clock.FinalClock = null;
        Assert.Equal(await Hidden(Guid.NewGuid()), await Hidden(foreign.PlanId));
    }

    private const string SalesQuoteMigration = "20270123100000_QuoteSalesOrderSourceV1";

    private async Task<string> BeforeSalesQuote()
    {
        await using var installed = server.Context(new TenantContext());
        Assert.Contains(SalesQuoteMigration, installed.Database.GetMigrations());
        return await server.CreateIsolatedDatabaseAsync(installed.Database.GetMigrations().TakeWhile(x => x != SalesQuoteMigration).Last());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412C1_B1_Forward_migration_keeps_originals_and_prevents_legacy_rewrites()
    {
        await using var h = await SeedForDatabase(await BeforeSalesQuote());
        await GrantOrderWrites(h);
        var drafts = SalesDraftOwnerFor(h);
        var first = await drafts.CreateAsync("直接", DraftInput());
        var second = await drafts.CreateAsync("外部", DraftInput("受理") with { SourceKind = "EXTERNAL_AUTHORIZED" });
        await drafts.DiscardAsync(second.TargetId, "不办理", (await drafts.ReadAsync(second.TargetId)).Etag, new("客户取消"));
        Task<string[]> Originals() => h.Db.Database.SqlQuery<string>($"""
            SELECT kind || '/' || encode(sha256(convert_to(body,'UTF8')),'hex') AS "Value" FROM (
              SELECT 'root' kind,to_jsonb(r)::text body FROM cp6_sales_order_draft_v1.roots r WHERE tenant_id={h.Tenant}
              UNION ALL SELECT 'version',to_jsonb(v)::text FROM cp6_sales_order_draft_v1.revisions v WHERE tenant_id={h.Tenant}
              UNION ALL SELECT 'operation',to_jsonb(o)::text FROM cp6_main_owner_v1.operations o WHERE tenant_id={h.Tenant}
              UNION ALL SELECT 'order',to_jsonb(t)::text FROM public."T_Order" t WHERE "TenantId"={h.Tenant}
            ) originals ORDER BY 1
            """).ToArrayAsync();
        var before = await Originals();
        Assert.True(before.Length >= 11);
        await h.Db.GetService<IMigrator>().MigrateAsync();
        Assert.Equal(before, await Originals());
        Assert.Equal("DIRECT_EVIDENCED", (await drafts.ReadAsync(first.TargetId)).SourceKind);
        await Assert.ThrowsAsync<PostgresException>(() => h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_sales_order_draft_v1.roots SET source_kind='QTN',source_intent_key={Guid.NewGuid().ToString("D")}
            WHERE tenant_id={h.Tenant} AND order_id={first.TargetId}
            """));
        Assert.Equal(before, await Originals());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412C1_B2_Only_direct_original_grantees_receive_rights_and_revocation_takes_effect()
    {
        var database = await BeforeSalesQuote();
        await using var h = await SeedForDatabase(database);
        var suffix = Guid.NewGuid().ToString("N");
        var group = "sales_owner_" + suffix;
        var member = "sales_member_" + suffix;
        var viewer = "sales_reader_" + suffix;
        var grants = QuoteGroupGrants(group, member) + $"""
            CREATE ROLE {viewer};
            GRANT USAGE ON SCHEMA cp6_sales_order_draft_v1 TO {viewer};
            GRANT SELECT (tenant_id,order_id,head_version) ON cp6_sales_order_draft_v1.roots TO {viewer};
            GRANT SELECT (tenant_id,order_id,version_no) ON cp6_sales_order_draft_v1.revisions TO {viewer};
            """;
        await h.Db.Database.ExecuteSqlRawAsync(grants);
        await h.Db.GetService<IMigrator>().MigrateAsync();
        Assert.True(await h.Db.Database.SqlQuery<bool>($"""
            SELECT bool_and(has_table_privilege({member}, c.oid,'SELECT') AND has_table_privilege({member}, c.oid,'INSERT')
              AND NOT has_table_privilege({member}, c.oid,'UPDATE') AND NOT has_table_privilege({viewer}, c.oid,'SELECT')
              AND NOT EXISTS(SELECT FROM aclexplode(c.relacl) a WHERE a.grantee IN (0,to_regrole({member})::oid))) AS "Value"
            FROM pg_class c WHERE c.oid IN ('cp6_sales_order_draft_v1.quote_sources'::regclass,
                'cp6_sales_order_draft_v1.quote_lines'::regclass)
            """).SingleAsync());
        var f = await PreviewSample(h);
        var owner = SalesQuote(h, f);
        var input = await PreviewInput(owner, f);
        await h.Db.Database.OpenConnectionAsync();
        var set = $"SET ROLE {member}";
        await h.Db.Database.ExecuteSqlRawAsync(set);
        try
        {
            await owner.PreviewOrderSource(f.Root, 1, input, IntentHeaders(Guid.NewGuid()), default);
            await using var admin = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = h.Tenant });
            var revoke = $"REVOKE {group} FROM {member}";
            await admin.Database.ExecuteSqlRawAsync(revoke);
            var error = await Assert.ThrowsAsync<PostgresException>(() =>
                h.Db.Database.ExecuteSqlRawAsync("SELECT 1 FROM cp6_sales_order_draft_v1.quote_sources"));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
        }
        finally { await h.Db.Database.ExecuteSqlRawAsync("RESET ROLE"); }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412C1_B3_Slot_is_tenant_scoped_and_only_accepts_canonical_uuid_text()
    {
        await using var h = await Seed();
        await using var other = await Seed();
        await using var tx = await h.Db.Database.BeginTransactionAsync();
        var id = Guid.Parse("c7ab9d51-16b6-46b8-bb01-777beb90214f");
        Task Insert(Guid tenant, string raw) => h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_sales_order_draft_v1.roots
                (tenant_id,order_id,source_kind,source_intent_key,original_operation,source_input,head_version,editing_version)
            VALUES ({tenant},{Guid.NewGuid()},'QTN',{raw},{Guid.NewGuid()},convert_to('null','UTF8'),1,1)
            """);
        await Insert(h.Tenant, id.ToString("D"));
        await Insert(other.Tenant, id.ToString("D"));
        foreach (var raw in new[] { id.ToString("D"), id.ToString("D").ToUpperInvariant(), id.ToString("N"), id.ToString("B") })
        {
            await tx.CreateSavepointAsync("alias");
            var error = await Assert.ThrowsAsync<PostgresException>(() => Insert(h.Tenant, raw));
            Assert.Equal(raw == id.ToString("D") ? PostgresErrorCodes.UniqueViolation : PostgresErrorCodes.CheckViolation, error.SqlState);
            await tx.RollbackToSavepointAsync("alias");
        }
        await tx.RollbackAsync();
    }

    private static Task<T> AdoptForTest<T>(FormalQuoteOwnerV1 owner, LedgerSample f, QuoteIntentCommandV1 preview,
        Func<FormalQuoteOwnerV1.SalesAdmission, CancellationToken, Task<T>> callback) =>
        owner.WithSalesAdmission(f.Root, 1, new(preview.Intent.OrderIntentId, "SALES", preview.Preview!.PlanId),
            Guid.NewGuid(), callback, default);

    [CurrentPermissionPostgresFact]
    public async Task WP0412C1_C1_Participant_writes_real_lines_and_cannot_commit_alone()
    {
        await using var h = await Seed();
        var f = await PreviewSample(h);
        var sales = SalesDraftOwnerFor(h);
        var owner = DirectOwner(h, f.Offer.Fixture, evidence: f.Offer.Source, salesCreation: sales);
        var body = await PreviewInput(owner, f);
        var plan = await owner.PreviewOrderSource(f.Root, 1, body, IntentHeaders(Guid.NewGuid()), default);
        var before = await h.Db.Orders.CountAsync();
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var exercised = false;
        var failure = await Assert.ThrowsAsync<FormalQuoteOwnerV1.OfferRolledBack>(() =>
            AdoptForTest(owner, f, plan, async (gate, ct) =>
            {
                var receipt = await sales.EnlistQuote(h.Db, gate.Transaction, gate, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), ct);
                Assert.Equal("DRAFT", await h.Db.Orders.AsNoTracking().Where(o => o.Id == receipt.OrderId)
                    .Select(o => o.OrderStatus).SingleAsync(ct));
                Assert.False(await other.Orders.AnyAsync(o => o.Id == receipt.OrderId, ct));
                var line = Assert.Single(plan.Preview!.Lines);
                var stored = Assert.Single(receipt.Source.Lines);
                Assert.Equal(line.LineId, stored.Allocation.LineId);
                Assert.NotEqual(Guid.Empty, stored.OrderLineId);
                Assert.Equal(Digest(line), Digest(stored.Allocation));
                Assert.Equal(Digest(receipt.Source), receipt.SourceDigest);
                Assert.Equal(Digest(new { domain = "QTN-ACCEPTANCE-FACT-SNAPSHOT-1", snapshot = receipt.Source.AcceptanceFact }),
                    receipt.FactSnapshotDigest);
                Assert.Equal(f.Decision.Fact, receipt.Source.AcceptanceFact.Current);
                Assert.Equal(f.Decision.Request.Evidence, receipt.Source.CustomerEvidence);
                Assert.Equal(f.Seal.Digest, receipt.Source.Quote.Digest);
                Assert.True(await h.Db.Database.SqlQuery<bool>($"""
                    SELECT EXISTS (SELECT FROM cp6_sales_order_draft_v1.revisions v
                      JOIN cp6_sales_order_draft_v1.quote_lines l USING(tenant_id,order_id)
                      WHERE v.tenant_id={h.Tenant} AND v.order_id={receipt.OrderId} AND v.version_no=1
                        AND l.order_line_id={stored.OrderLineId} AND l.quote_line_id={line.LineId}
                        AND convert_from(v.snapshot,'UTF8')::jsonb->'Content'->'Lines'->0->'Quantity'->>'Value'={line.RequestedQuantity}
                        AND convert_from(v.snapshot,'UTF8')::jsonb->'Content'->'Lines'->0->'PriceTerms'->>'UnitPrice'={line.UnitPrice}
                      ) AS "Value"
                    """).SingleAsync(ct));
                Assert.Null(await sales.ReadQuoteSource(h.Db, gate.Transaction, receipt.OrderId, ct));
                exercised = true;
                return receipt.OrderId;
            }));
        Assert.True(exercised);
        Assert.Equal("QUOTE_ORDER_ADMISSION_REQUIRED", failure.Refusal.Message);
        Assert.Equal(before, await h.Db.Orders.AsNoTracking().CountAsync());
        Assert.Empty((await PreviewBook(h, f)).Claims);
        Assert.Equal(2, await UseReceiptCount(h));
        Assert.False(await h.Db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_sales_order_draft_v1.roots WHERE tenant_id={h.Tenant})
                OR EXISTS(SELECT FROM cp6_main_owner_v1.operations WHERE tenant_id={h.Tenant} AND owner={SalesOrderDraftOwnerV1.Owner})
                AS "Value"
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412C1_C2_Missing_gate_wrong_connection_and_stale_gate_cannot_create_an_order()
    {
        await using var h = await Seed();
        var f = await PreviewSample(h);
        var sales = SalesDraftOwnerFor(h);
        var owner = DirectOwner(h, f.Offer.Fixture, evidence: f.Offer.Source, salesCreation: sales);
        var plan = await owner.PreviewOrderSource(f.Root, 1, await PreviewInput(owner, f), IntentHeaders(Guid.NewGuid()), default);
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var tx = await other.Database.BeginTransactionAsync();
        var foreign = (NpgsqlTransaction)tx.GetDbTransaction();
        var stale = await AdoptForTest(owner, f, plan, async (gate, ct) =>
        {
            Task Call(CP6Context context, NpgsqlTransaction transaction, FormalQuoteOwnerV1.SalesAdmission? admission) =>
                sales.EnlistQuote(context, transaction, admission, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), ct);
            await DraftFailure(() => Call(h.Db, gate.Transaction, null), "QUOTE_ORDER_ADMISSION_REQUIRED", 409);
            await DraftFailure(() => Call(other, foreign, gate), "QUOTE_ORDER_ADMISSION_REQUIRED", 409);
            await DraftFailure(() => Call(h.Db, foreign, gate), "QUOTE_ORDER_ADMISSION_REQUIRED", 409);
            return gate;
        });
        await DraftFailure(() => sales.EnlistQuote(h.Db, stale.Transaction, stale,
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), default), "QUOTE_ORDER_ADMISSION_REQUIRED", 409);
        await tx.RollbackAsync();
        Assert.Empty((await PreviewBook(h, f)).Claims);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412C1_C3_Both_sales_lock_orders_reuse_the_native_root_and_rollback_reacquires_it()
    {
        var locks = new DraftRootLockCounter();
        await using var h = await Seed(locks);
        var id = await h.Db.Orders.Select(o => o.Id).SingleAsync();
        var sales = SalesDraftOwnerFor(h);
        foreach (var reverse in new[] { false, true })
        {
            var before = locks.Count;
            await using var tx = await h.Db.Database.BeginTransactionAsync();
            var native = (NpgsqlTransaction)tx.GetDbTransaction();
            async Task Take()
            {
                if (!reverse) await OrderSourceFacts.LockNative(h.Db, id, default);
                await sales.LockQuoteOrder(native, id, default);
                if (reverse) await OrderSourceFacts.LockNative(h.Db, id, default);
            }
            await tx.CreateSavepointAsync("before");
            await Take();
            Assert.Equal(1, locks.Count - before);
            await tx.RollbackToSavepointAsync("before");
            await Take();
            Assert.Equal(2, locks.Count - before);
            await tx.RollbackAsync();
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412C1_C4_Public_create_and_old_writers_cannot_invent_or_change_quote_sources()
    {
        await using var h = await Seed();
        var f = await PreviewSample(h);
        var sales = SalesDraftOwnerFor(h);
        var owner = DirectOwner(h, f.Offer.Fixture, evidence: f.Offer.Source, salesCreation: sales);
        var body = await PreviewInput(owner, f);
        var input = DraftInput(body.OrderIntentId.ToString("D")) with { SourceKind = "QTN", SalesOrganization = "SALES" };
        await DraftFailure(() => sales.CreateAsync("伪造来源", input), "ORDER_DRAFT_SOURCE_INVALID", 422);
        var plan = await owner.PreviewOrderSource(f.Root, 1, body, IntentHeaders(Guid.NewGuid()), default);
        var checkedRows = false;
        await Assert.ThrowsAsync<FormalQuoteOwnerV1.OfferRolledBack>(() => AdoptForTest(owner, f, plan, async (gate, ct) =>
        {
            var receipt = await sales.EnlistQuote(h.Db, gate.Transaction, gate, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), ct);
            async Task Refused(FormattableString sql)
            {
                await gate.Transaction.SaveAsync("writer", ct);
                var error = await Assert.ThrowsAsync<PostgresException>(() => h.Db.Database.ExecuteSqlInterpolatedAsync(sql, ct));
                Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
                await gate.Transaction.RollbackAsync("writer", ct);
            }
            await Refused($"UPDATE cp6_sales_order_draft_v1.roots SET discarded=true,editing_version=NULL WHERE order_id={receipt.OrderId}");
            await Refused($"UPDATE cp6_sales_order_draft_v1.roots SET source_kind='DIRECT_EVIDENCED' WHERE order_id={receipt.OrderId}");
            await Refused($"""
                INSERT INTO cp6_sales_order_draft_v1.revisions(tenant_id,order_id,version_no,actor_id,snapshot)
                SELECT tenant_id,order_id,2,actor_id,convert_to('null','UTF8') FROM cp6_sales_order_draft_v1.revisions
                WHERE order_id={receipt.OrderId}
                """);
            await Refused($"SET CONSTRAINTS cp6_sales_order_draft_v1.quote_complete IMMEDIATE");
            checkedRows = true;
            return receipt.OrderId;
        }));
        Assert.True(checkedRows);
        Assert.Empty((await PreviewBook(h, f)).Claims);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412C1_D3_Production_sales_uses_selected_renewal_without_replacing_the_acceptance()
    {
        await using var h = await Seed();
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal, new Uri(OwnedHttpPort.Url()).Port);
        using var http = new HttpClient();
        var source = new QuoteIntake(bridge, http);
        var fixture = await DirectSeal(h, intake: source, saveOffer: SaveOffer, sealOffer: SealOffer);
        var offer = await PublishOffer(h, fixture, new());
        var c = AcceptanceApi(DirectOwner(h, fixture, source: source, evidence: offer.Source), Guid.NewGuid(), offer.Issued.IssuedTag);
        var accepted = AcceptanceData<QuoteAcceptanceReceiptV1>(c,
            await c.Accept(offer.Root, 1, (await AcceptancePlan(offer, c)).Request, default));
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "order-source.prepare");
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "order-source.read");
        var f = await GrantPreview(h, new(offer, accepted));
        var owner = DirectOwner(h, f.Offer.Fixture, source: source, evidence: offer.Source, salesCreation: SalesDraftOwnerFor(h));
        var input = await PreviewInput(owner, f);
        var workspace = MappingService(h, h.Db, fixture.Quote.Protection, source.Mapping);
        var renewal = await workspace.RenewMappingAsync(RenewalFor(fixture, source));
        var selected = WithRenewal(input, renewal.ProofId);
        var plan = await owner.PreviewOrderSource(f.Root, 1, selected, IntentHeaders(Guid.NewGuid()), default);
        var stored = Assert.Single((await PreviewBook(h, f)).Previews);
        Assert.True(stored.Sales!.ValidUntil <= renewal.ExpiresAt);
        Assert.Contains(stored.Expected.Sources, x => x.Scope == "MAPPING_RENEWAL" && x.Proof == renewal.Reference.Digest);
        await owner.PreviewOrderSource(f.Root, 1, selected with { ExpectedPlanId = plan.Preview!.PlanId },
            IntentHeaders(Guid.NewGuid()), default);
        Assert.Equal(Digest(accepted), Digest(await owner.RecoverCommand(accepted.CommandKey, default)));
        Assert.Equal(2, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412C1_H1_Corrected_evidence_and_released_savepoint_cannot_publish_a_staged_order()
    {
        await using var h = await SeedForDatabase(await BeforeSalesQuote());
        var group = "quote_sales_" + Guid.NewGuid().ToString("N");
        var member = "quote_clerk_" + Guid.NewGuid().ToString("N");
        await h.Db.Database.ExecuteSqlRawAsync(QuoteGroupGrants(group, member));
        await h.Db.GetService<IMigrator>().MigrateAsync();
        var f = await PreviewSample(h);
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "acceptance-fact.correct");
        var assessments = new AssessmentFixture();
        var sales = SalesDraftOwnerFor(h);
        var owner = DirectOwner(h, f.Offer.Fixture, evidence: f.Offer.Source, assessments: assessments, salesCreation: sales);
        var query = assessments.Prepare(f.Offer, f.Decision, f.Decision.Fact, true);
        var replacement = await Correct(owner, await CorrectionPlan(owner, f.Decision, query));
        var input = await PreviewInput(owner, f, "客户更正后");
        await h.Db.Database.OpenConnectionAsync();
        var change = $"SET ROLE {member}";
        await h.Db.Database.ExecuteSqlRawAsync(change);
        var checkedRollback = false;
        try
        {
            var plan = await owner.PreviewOrderSource(f.Root, 1, input, IntentHeaders(Guid.NewGuid()), default);
            var error = await Assert.ThrowsAsync<FormalQuoteOwnerV1.OfferRolledBack>(() =>
                AdoptForTest(owner, f, plan, async (gate, ct) =>
                {
                    var tx = gate.Transaction;
                    Assert.Null(await sales.ReadAsync(h.Db, tx, gate.Subject with { Actor = Guid.NewGuid() }, true, ct));
                    Assert.Null(await sales.ReadAsync(h.Db, tx, gate.Subject with { DepartmentId = Guid.NewGuid() }, false, ct));
                    Assert.Equal(gate.Proof, await sales.ReadAsync(h.Db, tx, gate.Subject, false, ct));
                    await tx.SaveAsync("before_order", ct);
                    await tx.SaveAsync("staged_order", ct);
                    var receipt = await sales.EnlistQuote(h.Db, tx, gate, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), ct);
                    var fact = receipt.Source.AcceptanceFact;
                    Assert.Equal(replacement.Fact, fact.Current);
                    Assert.Equal(replacement.Digest, Assert.Single(fact.Corrections).Digest);
                    Assert.Equal(replacement.Request.Read.Assessment.Evidence, fact.EffectiveEvidence);
                    Assert.NotEqual(f.Decision.Request.Evidence, receipt.Source.CustomerEvidence);
                    var raw = await h.Db.Database.SqlQuery<string>($"""
                        SELECT (convert_from(snapshot,'UTF8')::jsonb->'Content')::text AS "Value"
                        FROM cp6_sales_order_draft_v1.revisions WHERE tenant_id={h.Tenant}
                          AND order_id={receipt.OrderId} AND version_no=1
                        """).SingleAsync(ct);
                    var draft = System.Text.Json.JsonSerializer.Deserialize<SalesDraftSaveV1>(raw)!;
                    var line = Assert.Single(draft.Lines);
                    var reference = line.SourceLine!;
                    Assert.Equal("已核原行", SalesOrderDraftOwnerV1.ValidateQuoteEdit(draft with { Notes = "已核原行" }, draft).Notes);
                    foreach (var wrong in new[] { line with { SourceLine = null },
                        line with { SourceLine = reference with { Owner = "Main.BP" } },
                        line with { SourceLine = reference with { EvidenceId = "" } },
                        line with { SourceLine = reference with { EvidenceVersion = null! } },
                        line with { SourceLine = reference with { ContentDigest = Digest("另一行") } },
                        line with { Quantity = line.Quantity! with { Value = "0" } },
                        line with { PriceTerms = line.PriceTerms! with { UnitPrice = "0.000001" } } })
                        Assert.Equal("ORDER_DRAFT_SOURCE_LINE_IMMUTABLE", Assert.Throws<OrderPriceCorrectionException>(() =>
                            SalesOrderDraftOwnerV1.ValidateQuoteEdit(draft with { Lines = [wrong] }, draft)).Message);
                    Assert.Null(await sales.ReadQuoteSource(h.Db, tx, receipt.OrderId, ct));
                    await tx.ReleaseAsync("staged_order", ct);
                    Assert.Null(await sales.ReadQuoteSource(h.Db, tx, receipt.OrderId, ct));
                    await tx.RollbackAsync("before_order", ct);
                    Assert.Null(await sales.ReadQuoteSource(h.Db, tx, receipt.OrderId, ct));
                    checkedRollback = true;
                    return receipt.OrderId;
                }));
            Assert.True(checkedRollback);
            Assert.Equal("QUOTE_SALES_CREATION_CHANGED", error.Refusal.Message);
        }
        finally { await h.Db.Database.ExecuteSqlRawAsync("RESET ROLE"); }
        Assert.Empty((await PreviewBook(h, f)).Claims);
        Assert.Equal(2, await UseReceiptCount(h));
    }

    [Theory]
    [InlineData("BP_RETIRED", "客户档案负责人")]
    [InlineData("BP_NOT_REGISTERED", "客户档案负责人")]
    [InlineData("BP_ROLE_MISSING", "客户档案负责人")]
    [InlineData("BP_VERSION_STALE", "客户档案负责人")]
    [InlineData("QUOTE_POLICY_CHANGED", "审批负责人")]
    [InlineData("QUOTE_MAPPING_EXPIRED", "customer.decide")]
    public void WP0412C1_D4_Preview_advice_names_the_action_or_owner(string code, string advice)
    {
        Assert.Contains(advice, QuoteAcceptanceController.PreviewReason(code));
    }
}
