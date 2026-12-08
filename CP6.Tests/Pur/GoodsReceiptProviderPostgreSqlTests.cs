using System.Data.Common;
using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Wms;
using CP6.Entity.DomainModels.Pur;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace CP6.Tests.Pur;

[Collection("TenantManagementPostgres")]
public sealed class GoodsReceiptProviderPostgreSqlTests(TenantManagementPostgresFixture server)
{
    [Fact]
    public void GoodsReceipt_request_wire_rejects_noncanonical_uuid()
    {
        const string value = "c61d67ce-0eca-4a9e-b3d0-32ede23b3071";
        var original = new GoodsReceiptRegistrationV1(Guid.Parse(value), Guid.NewGuid(), []);
        var json = JsonSerializer.Serialize(original);
        Assert.Equal(original.ArrivalId, JsonSerializer.Deserialize<GoodsReceiptRegistrationV1>(json)!.ArrivalId);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<GoodsReceiptRegistrationV1>(json.Replace(value, value.ToUpperInvariant())));
    }
    [CurrentPermissionPostgresFact]
    public async Task GoodsReceipt_forward_retains_legacy_originals_and_grants_only_direct_roles()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261208030000_InboundReceiptProtocolV1");
        var tenant = Guid.NewGuid();
        await using var db = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = tenant });
        var old = new GoodsReceipt
        {
            GrNo = "SIM-GR-LEGACY", PoNo = "SIM-PO-LEGACY", SupplierId = "SIM-SUPPLIER", ReceiptDate = DateTime.UnixEpoch,
            Lines = [new() { GrNo = "SIM-GR-LEGACY", LineNo = 1, PoLineNo = 1, ItemId = "SIM-ITEM", ReceivedQty = 1.12345678m }]
        };
        db.GoodsReceipts.Add(old);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await using var connection = await server.LocalCluster.OpenOwnerAsync(database);
        async Task Execute(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
        async Task<T> Scalar<T>(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            return Assert.IsType<T>(await command.ExecuteScalarAsync());
        }
        const string receiptHash = """SELECT encode(sha256(convert_to(to_jsonb(r)::text,'UTF8')),'hex') FROM public."Pur_GoodsReceipt" r WHERE r."GrNo"='SIM-GR-LEGACY'""";
        const string lineHash = """SELECT encode(sha256(convert_to(to_jsonb(l)::text,'UTF8')),'hex') FROM public."Pur_GoodsReceiptLine" l WHERE l."GrNo"='SIM-GR-LEGACY'""";
        var before = new[] { await Scalar<string>(receiptHash), await Scalar<string>(lineHash) };
        var suffix = Guid.NewGuid().ToString("N")[..10];
        var business = $"gr_business_{suffix}";
        var member = $"gr_member_{suffix}";
        var partial = $"gr_partial_{suffix}";
        var noUsage = $"gr_without_usage_{suffix}";
        await Execute($"""
            CREATE ROLE {business}; CREATE ROLE {member} LOGIN; CREATE ROLE {partial}; CREATE ROLE {noUsage};
            GRANT {business} TO {member};
            GRANT USAGE ON SCHEMA public TO {business},{partial},{noUsage};
            GRANT USAGE ON SCHEMA cp6_main_owner_v1 TO {business};
            GRANT SELECT,INSERT ON public."Pur_GoodsReceipt",public."Pur_GoodsReceiptLine",
                cp6_main_owner_v1.operations TO {business},{noUsage};
            GRANT SELECT ON public."Pur_GoodsReceipt" TO {partial};
            ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS TO {member};
            ALTER DEFAULT PRIVILEGES GRANT SELECT,INSERT ON TABLES TO {member};
            ALTER DEFAULT PRIVILEGES GRANT EXECUTE ON FUNCTIONS TO {member};
            """);
        await db.Database.MigrateAsync();
        Assert.Equal(before, new[] { await Scalar<string>(receiptHash), await Scalar<string>(lineHash) });
        Assert.True(await Scalar<bool>($"""
            SELECT NOT EXISTS (
              SELECT FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
              WHERE n.nspname='cp6_pur_gr_v1' AND a.grantee IN (0,'{member}'::regrole)
              UNION ALL
              SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
              WHERE c.relnamespace='cp6_pur_gr_v1'::regnamespace AND a.grantee IN (0,'{member}'::regrole)
              UNION ALL
              SELECT FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) a
              WHERE p.pronamespace='cp6_pur_gr_v1'::regnamespace AND a.grantee IN (0,'{member}'::regrole))
              AND NOT has_table_privilege('{partial}','cp6_pur_gr_v1.commands','SELECT')
              AND NOT has_table_privilege('{noUsage}','cp6_pur_gr_v1.facts','INSERT')
            """));
        await Execute($"SET ROLE {member}");
        Assert.True(await Scalar<bool>("""
            SELECT has_schema_privilege(current_user,'cp6_pur_gr_v1','USAGE')
              AND has_table_privilege(current_user,'cp6_pur_gr_v1.facts','INSERT')
              AND has_function_privilege(current_user,'cp6_pur_gr_v1.hold_receipt(uuid,uuid)','EXECUTE')
            """));
        await Execute($"RESET ROLE; REVOKE {business} FROM {member}");
        Assert.False(await Scalar<bool>($"SELECT has_schema_privilege('{member}','cp6_pur_gr_v1','USAGE')"));
    }

    [CurrentPermissionPostgresFact]
    public async Task GoodsReceipt_G1_cut_excludes_own_grant_and_late_commit()
    {
        var database = await server.CreateIsolatedDatabaseAsync();
        var tenant = Guid.NewGuid();
        await using var writer = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = tenant });
        await using var reader = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = tenant });
        var receipt = Guid.NewGuid();
        var original = "{}"u8.ToArray();
        await using var writeTransaction = await writer.Database.BeginTransactionAsync();
        await writeTransaction.CreateSavepointAsync("before_grant");
        await writer.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_pur_gr_v1.facts (tenant_id, root_id, kind, revision, original)
            VALUES ({tenant},{receipt},'GRANT',1,{original})
            """);
        await writeTransaction.ReleaseSavepointAsync("before_grant");
        Assert.Equal(0, await CountAt(writer, await Capture(writer)));
        Assert.False(await writer.Database.SqlQueryRaw<bool>("""
            SELECT cp6_pur_gr_v1.committed_tuple(xmin) AS "Value" FROM cp6_pur_gr_v1.facts
            """).SingleAsync());
        var earlier = await Capture(reader);
        Assert.Equal(0, await CountAt(reader, earlier));
        await writeTransaction.CommitAsync();
        Assert.Equal(0, await CountAt(reader, earlier));
        Assert.Equal(1, await CountAt(reader, await Capture(reader)));
        Assert.True(await reader.Database.SqlQueryRaw<bool>("""
            SELECT cp6_pur_gr_v1.committed_tuple(xmin) AS "Value" FROM cp6_pur_gr_v1.facts
            """).SingleAsync());

        static Task<string> Capture(CP6.Core.EFDbContext.CP6Context db) => db.Database
            .SqlQueryRaw<string>("""SELECT pg_catalog.pg_current_snapshot()::text AS "Value" """).SingleAsync();

        Task<int> CountAt(CP6.Core.EFDbContext.CP6Context db, string cut) => db.Database.SqlQuery<int>($"""
            SELECT count(*)::integer AS "Value" FROM cp6_pur_gr_v1.committed_facts({tenant}, {receipt}, cast({cut} AS pg_snapshot))
            """).SingleAsync();
    }

    [CurrentPermissionPostgresFact]
    public async Task GoodsReceipt_H3_same_root_once_and_savepoint_restores_lock()
    {
        var trace = new ReceiptLockTrace();
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var db = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = Guid.NewGuid() },
            interceptors: [trace]);
        var store = new GoodsReceiptStoreV1(db);
        var purchase = new PurchaseOrderCommercialOwner(db, null!, null!, null!, null!, TimeProvider.System);
        var id = Guid.NewGuid();
        var arrival = new GoodsReceiptArrivalV1(Guid.NewGuid(), Reference(Guid.NewGuid()), "SIMULATED_ARRIVAL", "现场模拟到货",
            Guid.NewGuid(), "供应商", "地点", DateTimeOffset.UnixEpoch, [
                new("1", "物料", "100", new("EA", "1"))
            ]);
        var environment = Guid.NewGuid();
        var receipt = new GoodsReceiptFrozenV1(id, arrival.Id, arrival.PoId, Guid.NewGuid(), environment, "供应商", "地点",
            arrival.OccurredAt, new string('a', 64), []);
        await using (var seed = await db.Database.BeginTransactionAsync())
        {
            await store.AddArrival(arrival, environment, default);
            await store.AddReceipt(receipt, default);
            await seed.CommitAsync();
        }
        await using var transaction = await db.Database.BeginTransactionAsync();
        await transaction.CreateSavepointAsync("before_root");
        await purchase.HoldReceiptOrder(arrival.PoId, store, default);
        await store.HoldArrival(arrival.Id, default);
        await store.HoldReceipt(receipt.Id, default);
        var participant = new GoodsReceiptStoreV1(db);
        await purchase.HoldReceiptOrder(arrival.PoId, participant, default);
        await participant.HoldArrival(arrival.Id, default);
        await participant.HoldReceipt(receipt.Id, default);
        Assert.Equal((1, 1, 1), (trace.Purchase, trace.Arrival, trace.Receipt));
        await transaction.RollbackToSavepointAsync("before_root");
        await purchase.HoldReceiptOrder(arrival.PoId, store, default);
        await store.HoldArrival(arrival.Id, default);
        await store.HoldReceipt(receipt.Id, default);
        Assert.Equal((2, 2, 2), (trace.Purchase, trace.Arrival, trace.Receipt));
    }

    [CurrentPermissionPostgresFact]
    public async Task GoodsReceipt_H5_H6_exact_split_aggregate_budget_and_nonprefix_void()
    {
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var db = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = Guid.NewGuid() });
        var store = new GoodsReceiptStoreV1(db);
        var arrival = new GoodsReceiptArrivalV1(Guid.NewGuid(), Reference(Guid.NewGuid()), "SIMULATED_ARRIVAL", "原始来货100",
            Guid.NewGuid(), "供应商", "地点", DateTimeOffset.UnixEpoch,
            [new("1", "物料", "100", new("EA", "1")), new("2", "物料", "100", new("EA", "1"))]);
        var line = Guid.NewGuid();
        var schedule = Guid.NewGuid();
        var portion = Guid.NewGuid();
        var environment = Guid.NewGuid();
        var revision = Guid.NewGuid();
        var budget = new PurchaseReceiptBudgetV1(arrival.PoId, revision, arrival.Supplier, arrival.Site, "REAL",
            Guid.NewGuid(), [new(schedule, line, "物料", "EA", 100, [new(portion, 100, "EA")])]);
        var forty = Make("1", "0", "40");
        var sixty = Make("1", "40", "100");
        var receipt = Frozen(Guid.Parse(forty.Source.DocumentId), forty);
        await using (var seed = await db.Database.BeginTransactionAsync())
        {
            await store.AddArrival(arrival, environment, default);
            await store.AddReceipt(receipt, default);
            await seed.CommitAsync();
        }
        await using var transaction = await db.Database.BeginTransactionAsync();
        var occupied = await store.OccupiedRanges(arrival.PoId, arrival.Id, await store.Capture(default), default);
        GoodsReceiptProviderV1.CheckBudgets([sixty], occupied, budget, arrival.Id);
        Assert.Equal(forty.Occurrence.OccurrenceKey, sixty.Occurrence.OccurrenceKey);
        Assert.NotEqual(forty.Occurrence.EffectKey, sixty.Occurrence.EffectKey);
        Assert.Equal(forty.Source.LineId, forty.Id.ToString("D"));
        Assert.Equal("40.00000000", sixty.ArrivalRange.From);
        Assert.Equal("100.00000000", sixty.ArrivalRange.To);
        var surplus = Make("2", "0", "1");
        var aggregate = Assert.Throws<OrderPriceCorrectionException>(() =>
            GoodsReceiptProviderV1.CheckBudgets([sixty, surplus], occupied, budget, arrival.Id));
        Assert.Equal("GR_PO_OVER_RECEIPT", aggregate.Message);
        var sameArrival = Assert.Throws<OrderPriceCorrectionException>(() =>
            GoodsReceiptProviderV1.CheckBudgets([Make("1", "30", "60")], occupied, budget, arrival.Id));
        Assert.Equal("GR_ARRIVAL_RANGE_OCCUPIED", sameArrival.Message);

        var staged = Make("2", "0", "30");
        await store.AddReceipt(Frozen(Guid.Parse(staged.Source.DocumentId), staged), default);
        var withStaged = await store.OccupiedRanges(arrival.PoId, arrival.Id, await store.Capture(default), default);
        Assert.Equal(30m, Assert.Single(withStaged, r => r.Staged).PoQuantity);
        var pending = Assert.Throws<OrderPriceCorrectionException>(() =>
            GoodsReceiptProviderV1.CheckBudgets([sixty], withStaged, budget, arrival.Id));
        Assert.Equal("GR_BUDGET_PENDING", pending.Message);

        var hundred = Make("2", "0", "100");
        var original = Frozen(Guid.Parse(hundred.Source.DocumentId), hundred);
        GoodsReceiptLineScopeV1[] before = [new(hundred.Id, [new("0", "100")], [])];
        var successor = Assert.Single(GoodsReceiptProviderV1.ValidateVoid(original, before,
            [new(hundred.Id, [new("0", "20"), new("40", "100")], [new("20", "40")])]));
        Assert.Equal(new FulfilmentRangeV1("40.00000000", "100.00000000"), successor.Effective[1]);
        Assert.Equal(new FulfilmentRangeV1("0", "100"), Assert.Single(before[0].Effective));
        Assert.Throws<OrderPriceCorrectionException>(() => GoodsReceiptProviderV1.ValidateVoid(original, [successor],
            [new(hundred.Id, [new("0", "80")], [new("80", "100")])]));

        GoodsReceiptLeafV1 Make(string arrivalLine, string from, string to) =>
            Assert.Single(GoodsReceiptProviderV1.MakeParts(Guid.NewGuid(), environment, arrival, budget,
                [new(arrivalLine, line, schedule, portion, new(from, to))]));

        GoodsReceiptFrozenV1 Frozen(Guid id, GoodsReceiptLeafV1 part) => new(id, arrival.Id, arrival.PoId, revision,
            environment, arrival.Supplier, arrival.Site, arrival.OccurredAt, new string('a', 64), [part]);
    }

    private static FulfilmentRefV1 Reference(Guid id) => new("SIMULATED_ARRIVAL", id.ToString("D"), "1", new string('a', 64));

    private sealed class ReceiptLockTrace : DbCommandInterceptor
    {
        internal int Purchase { get; private set; }
        internal int Arrival { get; private set; }
        internal int Receipt { get; private set; }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("pg_advisory_xact_lock", StringComparison.Ordinal)) Purchase++;
            if (command.CommandText.Contains("cp6_pur_gr_v1.hold_arrival", StringComparison.Ordinal)) Arrival++;
            if (command.CommandText.Contains("cp6_pur_gr_v1.hold_receipt", StringComparison.Ordinal)) Receipt++;
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
