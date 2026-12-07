using System.Data;
using System.Data.Common;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Persistence;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Fin;
using CP6.Entity.DomainModels.Sys;
using CP6.Tests.Platform;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CP6.Tests.Fin;

[Collection("TenantManagementPostgres")]
public sealed class ArSourcePostgreSqlTests(TenantManagementPostgresFixture server)
{
    private const string Owner = "Finance AR";
    private const int RoleId = 32621;
    private static readonly DateOnly Day = new(2026, 11, 1);
    private static readonly DateTimeOffset KnownFrom = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly string[] Streams =
        ["D13", "D14", "D25", "D17", "Fin_ArInvoice", "Fin_ArInvoiceLine", "Fin_ArSettlement", "Fin_Receipt"];
    private readonly EphemeralDataProtectionProvider protection = new();

    [CurrentPermissionPostgresFact]
    public async Task WP1162_complete_cut_preserves_obligation_independent_effects_and_absorption()
    {
        var setup = await Seed();
        await Certify(setup);
        var invoice = Fact("D13_OBLIGATION", Day, 100.12345678m);
        var receipt = Fact("D25", Day, 60);
        var allocation = Fact("D14", Day.AddDays(1), -50, invoice.Reference, receipt.Reference);
        var balance = Fact("D13_BALANCE", Day.AddDays(1), -50, allocation.Reference);
        var credit = Fact("D17", Day, -20, invoice.Reference);
        var absorption = new ArSourceAbsorptionV1(balance.Id, allocation.Reference, "ABSORBS", 50, 50);
        var source = new ArSourceBatchV1([balance, invoice, allocation, receipt, credit], [absorption], []);
        var key = Guid.NewGuid();
        var result = await Publish(setup, key, source);
        Assert.False(result.IsReplay);
        Assert.Equal(result.Sequence, (await Publish(setup, key, source with { Facts = [.. source.Facts.Reverse()] })).Sequence);

        var cut = await Read(setup, new(Day.AddDays(1)));
        Assert.Equal("KNOWN", cut.Kind);
        Assert.Equal(setup.Scope, cut.Scope);
        Assert.Equal(5, cut.Facts.Count);
        Assert.All(cut.Facts, fact =>
        {
            Assert.Equal(result.Sequence, fact.CommitSequence);
            Assert.NotNull(fact.RecordedAt);
            Assert.True(fact.RecordedAt <= cut.Cut.KnowledgeCut);
        });
        Assert.Equal(100.12345678m, cut.Facts.Single(fact => fact.Id == invoice.Id).OriginalAmount);
        Assert.Equal(receipt.Original, cut.Facts.Single(fact => fact.Id == receipt.Id).Original);
        Assert.Equal(absorption, Assert.Single(cut.Absorptions));
        Assert.Equal(8, cut.Frontier.Count);
        Assert.Equal(result.Sequence, cut.Frontier.Single(stream => stream.Stream == "D17").Sequence);
        var earlier = await Read(setup, new(Day, cut.Cut.KnowledgeCut, cut.Cut.CommitSequence, cut.Cut.FrontierProof));
        Assert.Equal("KNOWN", earlier.Kind);
        Assert.Equal(3, earlier.Facts.Count);
        Assert.Equal(result.Sequence, earlier.Frontier.Single(stream => stream.Stream == "D14").Sequence);
        Assert.Empty(earlier.Absorptions);

        var reverse = Fact("D13_BALANCE", Day.AddDays(2), 50, balance.Reference) with
            { ReversalOf = balance.Reference, ResourceId = balance.ResourceId };
        var release = new ArSourceAbsorptionV1(reverse.Id, allocation.Reference, "RELEASES", -50, -50);
        await Publish(setup, Guid.NewGuid(), new([reverse], [release], []));
        var reversed = await Read(setup, new(Day.AddDays(2)));
        Assert.Equal("KNOWN", reversed.Kind);
        Assert.Contains(reversed.Facts, fact => fact.Id == balance.Id);
        Assert.Contains(release, reversed.Absorptions);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1106_credit_counts_receipt_once_before_absorption_after_absorption_and_after_reversal()
    {
        var setup = await Seed();
        await Certify(setup);
        var invoice = Fact("D13_OBLIGATION", Day, 100);
        var receipt = Fact("D25", Day, 30);
        var allocation = Fact("D14", Day, -30, invoice.Reference, receipt.Reference);
        await Publish(setup, Guid.NewGuid(), new([invoice, receipt, allocation], [], []));
        var first = await Read(setup, new(Day));
        Assert.Equal("70", CreditExposureArV1.Measure(first, invoice.CustomerKey, invoice.Currency).Booked);

        var balance = Fact("D13_BALANCE", Day.AddDays(1), -30, allocation.Reference);
        await Publish(setup, Guid.NewGuid(), new([balance],
            [new(balance.Id, allocation.Reference, "ABSORBS", 30, 30)], []));
        var second = await Read(setup, new(Day.AddDays(1)));
        Assert.Equal("70", CreditExposureArV1.Measure(second, invoice.CustomerKey, invoice.Currency).Booked);

        var reversal = Fact("D13_BALANCE", Day.AddDays(2), 30, balance.Reference) with
            { ResourceId = balance.ResourceId, ReversalOf = balance.Reference };
        await Publish(setup, Guid.NewGuid(), new([reversal],
            [new(reversal.Id, allocation.Reference, "RELEASES", -30, -30)], []));
        var third = await Read(setup, new(Day.AddDays(2)));
        Assert.Equal("100", CreditExposureArV1.Measure(third, invoice.CustomerKey, invoice.Currency).Booked);
        Assert.Contains(third.Facts, fact => fact.Id == allocation.Id);
        Assert.Contains(third.Facts, fact => fact.Id == reversal.Id);

        var historical = await Read(setup, new(second.Cut.AsOf, second.Cut.KnowledgeCut,
            second.Cut.CommitSequence, second.Cut.FrontierProof));
        Assert.Equal("70", CreditExposureArV1.Measure(historical, invoice.CustomerKey, invoice.Currency).Booked);
        Assert.DoesNotContain(historical.Facts, fact => fact.Id == reversal.Id);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1106_credit_uses_certified_cut_and_refuses_duplicate_obligations_and_missing_predecessors()
    {
        var setup = await Seed();
        var invoice = Fact("D13_OBLIGATION", Day, 100);
        var first = await Read(setup, new(Day));
        Assert.Null(CreditExposureArV1.Measure(first, invoice.CustomerKey, invoice.Currency).Booked);
        await Certify(setup);
        Assert.Equal("0", CreditExposureArV1.Measure(await Read(setup, new(Day)), invoice.CustomerKey, invoice.Currency).Booked);

        var credit = Fact("D17", Day, -20, invoice.Reference);
        await Publish(setup, Guid.NewGuid(), new([credit], [], []));
        var gap = CreditExposureArV1.Measure(await Read(setup, new(Day)), invoice.CustomerKey, invoice.Currency);
        Assert.Equal((null, "SOURCE_PREDECESSOR_UNPROVEN"), (gap.Booked, gap.Reason));
        await Publish(setup, Guid.NewGuid(), new([invoice], [], []));
        var acceptable = await Read(setup, new(Day));
        Assert.Equal("80", CreditExposureArV1.Measure(acceptable, invoice.CustomerKey, invoice.Currency).Booked);
        Assert.Equal("FX_EVIDENCE_MISSING", CreditExposureArV1.Measure(acceptable, invoice.CustomerKey, "JPY").Reason);

        var duplicate = Fact("D13_OBLIGATION", Day, 100) with { ResourceId = invoice.ResourceId };
        await Publish(setup, Guid.NewGuid(), new([duplicate], [], []));
        var conflict = CreditExposureArV1.Measure(await Read(setup, new(Day)), invoice.CustomerKey, invoice.Currency);
        Assert.Equal((null, "DUPLICATE_CURRENT_HEAD"), (conflict.Booked, conflict.Reason));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1106_credit_cut_refuses_cycles_and_does_not_count_its_own_uncommitted_facts()
    {
        var setup = await Seed();
        await Certify(setup);
        var invoice = Fact("D13_OBLIGATION", Day, 100.12345678m);
        await using (var db = Open(setup))
        await using (var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead))
        {
            var reader = Reader(db);
            await reader.PublishInUowAsync(setup.Scope, setup.Actor, Guid.NewGuid(), new([invoice], [], []));
            var cut = await reader.ReadInUowAsync(setup.Scope, setup.Actor, new(Day));
            Assert.Equal("0", CreditExposureArV1.Measure(cut, invoice.CustomerKey, invoice.Currency).Booked);
            await transaction.CommitAsync();
        }
        Assert.Equal("100.12345678", CreditExposureArV1.Measure(await Read(setup, new(Day)), invoice.CustomerKey, invoice.Currency).Booked);

        var left = Fact("D17", Day, -10, invoice.Reference);
        var right = Fact("D17", Day, -20, invoice.Reference, left.Reference);
        left = left with { Predecessors = [invoice.Reference, right.Reference] };
        await Publish(setup, Guid.NewGuid(), new([left, right], [], []));
        var circular = CreditExposureArV1.Measure(await Read(setup, new(Day)), invoice.CustomerKey, invoice.Currency);
        Assert.Equal((null, "SOURCE_PREDECESSOR_UNPROVEN"), (circular.Booked, circular.Reason));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1106_credit_memo_stays_at_eighty_when_the_balance_absorbs_it()
    {
        var setup = await Seed();
        await Certify(setup);
        var invoice = Fact("D13_OBLIGATION", Day, 100);
        var credit = Fact("D17", Day, -20, invoice.Reference);
        await Publish(setup, Guid.NewGuid(), new([invoice, credit], [], []));
        var lag = await Read(setup, new(Day));
        Assert.Equal("80", CreditExposureArV1.Measure(lag, invoice.CustomerKey, invoice.Currency).Booked);

        var adjustment = Fact("D13_BALANCE", Day.AddDays(1), -20, credit.Reference);
        await Publish(setup, Guid.NewGuid(), new([adjustment],
            [new(adjustment.Id, credit.Reference, "ABSORBS", 20, 20)], []));
        var absorbed = await Read(setup, new(Day.AddDays(1)));
        Assert.Equal("80", CreditExposureArV1.Measure(absorbed, invoice.CustomerKey, invoice.Currency).Booked);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1162_empty_requires_all_owner_members_and_exact_legacy_mapping()
    {
        var setup = await Seed();
        var noCertificate = await Read(setup, new(Day));
        Assert.Equal(("UNKNOWN", "LEGACY_UNPROVEN"), (noCertificate.Kind, noCertificate.Reason));
        await Certify(setup, omit: "Fin_Receipt");
        var missingWriter = await Read(setup, new(Day));
        Assert.Equal(("UNKNOWN", "WRITER_OR_SOURCE_UNPROVEN"), (missingWriter.Kind, missingWriter.Reason));
        await Certify(setup);
        var certified = await Read(setup, new(Day));
        Assert.Equal("EMPTY", certified.Kind);
        Assert.NotNull(certified.CertificateId);
        Assert.Equal(8, certified.Frontier.Count);

        await using var old = Open(setup);
        var invoice = new ArInvoice
        {
            Id = Guid.NewGuid(), No = "SIM-OLD-POSTED", CustomerId = "SIMULATED-PARTNER",
            InvoiceDate = Day.ToDateTime(TimeOnly.MinValue), DueDate = Day.AddDays(30).ToDateTime(TimeOnly.MinValue),
            CurrencyCd = "CNY", GrossAmount = 100, Status = ArInvoiceStatus.Posted, Creator = "隔离模拟",
        };
        old.ArInvoices.Add(invoice);
        await old.SaveChangesAsync();
        Assert.Equal("UNKNOWN", (await Read(setup, new(Day))).Kind);
        await Certify(setup);
        Assert.Equal("UNKNOWN", (await Read(setup, new(Day))).Kind);
        Assert.Equal("EMPTY", (await Read(setup, new(Day, certified.Cut.KnowledgeCut, certified.Cut.CommitSequence,
            certified.Cut.FrontierProof))).Kind);
        Assert.Equal(0L, await old.Database.SqlQuery<long>($"""
            SELECT count(*) AS "Value" FROM cp6_fin_ar_source_v1.facts WHERE tenant_id={setup.Scope.TenantId}
            """).SingleAsync());

        // 只有原 Owner 另行核验后，才可将准确旧行版本登记为同一原义务。
        var obligation = Fact("D13_OBLIGATION", Day, 100);
        await Publish(setup, Guid.NewGuid(), new([obligation], [], []));
        var evidence = "SIMULATED: exact legacy source mapping"u8.ToArray();
        await old.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_ar_source_v1.legacy_mappings
                (tenant_id,ledger_id,original_table,original_id,original_digest,disposition,fact_id,evidence)
            SELECT {setup.Scope.TenantId},{setup.Ledger},'Fin_ArInvoice',i."Id",
                   encode(sha256(convert_to(to_jsonb(i)::text,'UTF8')),'hex'),'MAPPED',{obligation.Id},{evidence}
            FROM public."Fin_ArInvoice" i WHERE i."Id"={invoice.Id}
            """);
        await Certify(setup);
        Assert.Equal(obligation.Id, Assert.Single((await Read(setup, new(Day))).Facts).Id);
        invoice.Status = ArInvoiceStatus.Reversed;
        await old.SaveChangesAsync();
        Assert.Equal("UNKNOWN", (await Read(setup, new(Day))).Kind);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1162_missing_predecessor_and_late_source_do_not_rewrite_fixed_knowledge_cut()
    {
        var setup = await Seed();
        await Certify(setup);
        var first = Fact("D13_OBLIGATION", Day, 100);
        await Publish(setup, Guid.NewGuid(), new([first], [], []));
        var firstCut = await Read(setup, new(Day));
        var predecessor = Fact("D13_OBLIGATION", Day, 40);
        var late = Fact("D17", Day, -7, predecessor.Reference);
        await Publish(setup, Guid.NewGuid(), new([late], [], []));
        var missing = await Read(setup, new(Day));
        Assert.Equal(("UNKNOWN", "SOURCE_PREDECESSOR_UNPROVEN"), (missing.Kind, missing.Reason));
        Assert.Empty(missing.Facts);
        await Publish(setup, Guid.NewGuid(), new([predecessor], [], []));
        var restated = await Read(setup, new(Day));
        var original = await Read(setup, new(Day, firstCut.Cut.KnowledgeCut, firstCut.Cut.CommitSequence, firstCut.Cut.FrontierProof));
        Assert.Equal(133, restated.Facts.Sum(fact => fact.OriginalAmount));
        Assert.Equal(first.Id, Assert.Single(original.Facts).Id);
        Assert.Equal(firstCut.Cut, original.Cut);
        Assert.Equal("UNKNOWN", (await Read(setup, new(Day, missing.Cut.KnowledgeCut, missing.Cut.CommitSequence,
            missing.Cut.FrontierProof))).Kind);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1162R1_historical_cut_requires_committed_frontier()
    {
        var setup = await Seed();
        await Certify(setup);
        var before = await Read(setup, new(Day));
        Assert.Equal("EMPTY", before.Kind);
        var fact = Fact("D25", Day, 30);

        await using var writer = Open(setup);
        await using var observer = Open(setup);
        await observer.Database.OpenConnectionAsync();
        await using var transaction = await writer.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead);
        var publication = await Reader(writer).PublishInUowAsync(setup.Scope, setup.Actor,
            Guid.NewGuid(), new([fact], [], []));

        // 只观察已提交的目录水位和数据库时钟，发布提交前不进入会等待认证锁的读取端口。
        var observed = await observer.Database.SqlQuery<CutObservation>($"""
            SELECT statement_timestamp() AS "Time", coalesce(max(sequence),0) AS "Sequence"
            FROM cp6_fin_ar_source_v1.commits WHERE tenant_id={setup.Scope.TenantId}
            """).SingleAsync();
        Assert.Equal(before.Cut.CommitSequence, observed.Sequence);
        Assert.True(observed.Sequence < publication.Sequence);
        var writerCut = await Reader(writer).ReadInUowAsync(setup.Scope, setup.Actor, new(Day));
        Assert.Equal("EMPTY", writerCut.Kind);
        Assert.Equal(observed.Sequence, writerCut.Cut.CommitSequence);
        Assert.NotNull(writerCut.Cut.FrontierProof);
        await transaction.CommitAsync();

        var historical = new ArSourceQueryV1(Day, observed.Time);
        var first = await Read(setup, historical);
        var second = await Read(setup, historical);
        Assert.Equal(("UNKNOWN", "KNOWLEDGE_CUT_UNPROVEN"), (first.Kind, first.Reason));
        Assert.Empty(first.Facts);
        Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(first, Json), JsonSerializer.SerializeToUtf8Bytes(second, Json));
        var earlier = await Read(setup, new(Day, writerCut.Cut.KnowledgeCut, writerCut.Cut.CommitSequence,
            writerCut.Cut.FrontierProof));
        Assert.Equal("EMPTY", earlier.Kind);
        Assert.Equal(writerCut.Cut, earlier.Cut);

        var after = await Read(setup, new(Day));
        Assert.Equal("KNOWN", after.Kind);
        Assert.Equal(fact.Id, Assert.Single(after.Facts).Id);
        Assert.Equal(publication.Sequence, after.Cut.CommitSequence);
        Assert.NotNull(after.Cut.FrontierProof);
        var signed = new ArSourceQueryV1(Day, after.Cut.KnowledgeCut, after.Cut.CommitSequence, after.Cut.FrontierProof);
        var replay = await Read(setup, signed);
        Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(after, Json), JsonSerializer.SerializeToUtf8Bytes(replay, Json));
        foreach (var unproven in new[]
        {
            signed with { FrontierProof = null },
            signed with { FrontierProof = "%" },
            signed with { KnowledgeCut = observed.Time },
            signed with { CommitSequence = observed.Sequence },
        })
        {
            var denied = await Read(setup, unproven);
            Assert.Equal(("UNKNOWN", "KNOWLEDGE_CUT_UNPROVEN"), (denied.Kind, denied.Reason));
            Assert.Null(denied.Cut.FrontierProof);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1162_current_read_gate_hides_empty_unknown_and_original_after_revocation()
    {
        var setup = await Seed();
        await Certify(setup);
        Assert.Equal("EMPTY", (await Read(setup, new(Day))).Kind);
        var key = Guid.NewGuid();
        var batch = new ArSourceBatchV1([Fact("D25", Day, 1)], [], []);
        await Publish(setup, key, batch);
        await using var authority = Open(setup);
        var invoiceMenu = await authority.Sys_Menus.SingleAsync(menu => menu.MenuKey == "fin-ar-invoice");
        invoiceMenu.Enable = false;
        await authority.SaveChangesAsync();
        var absent = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            Read(setup with { Scope = setup.Scope with { LedgerKey = "SIMULATED-MISSING" } }, new(Day)));
        var hidden = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Read(setup, new(Day)));
        Assert.Equal(ErrorBody(absent), ErrorBody(hidden));
        var unprovenCut = new ArSourceQueryV1(Day, KnownFrom);
        var absentCut = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            Read(setup with { Scope = setup.Scope with { LedgerKey = "MISSING-AR" } }, unprovenCut));
        var hiddenCut = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Read(setup, unprovenCut));
        Assert.Equal(ErrorBody(absentCut), ErrorBody(hiddenCut));
        var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Recover(setup, key));
        var missing = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Recover(setup, Guid.NewGuid()));
        Assert.Equal(ErrorBody(absent), ErrorBody(denied));
        Assert.Equal(ErrorBody(denied), ErrorBody(missing));
        var conflict = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            Publish(setup, key, new([Fact("D25", Day, 2)], [], [])));
        Assert.Equal(ErrorBody(denied), ErrorBody(conflict));

        invoiceMenu.Enable = true;
        authority.Sys_RoleFieldPerms.Add(new Sys_RoleFieldPerm
            { RoleId = RoleId, ResourceKey = "fin-ar-invoice", FieldName = "GrossAmount", Access = 3 });
        await authority.SaveChangesAsync();
        Assert.Equal(ErrorBody(absent), ErrorBody(await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Read(setup, new(Day)))));
        await authority.Sys_RoleFieldPerms.Where(row => row.RoleId == RoleId).ExecuteDeleteAsync();
        Assert.Equal("KNOWN", (await Read(setup, new(Day))).Kind);
        Assert.Equal(key, (await Recover(setup, key)).Id);
        var wrongTenant = setup with { Scope = setup.Scope with { TenantId = Guid.NewGuid() } };
        Assert.Equal(ErrorBody(absent), ErrorBody(await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Read(wrongTenant, new(Day)))));

        static byte[] ErrorBody(OrderPriceCorrectionException error)
            => JsonSerializer.SerializeToUtf8Bytes(new { code = error.Status, message = error.Message });
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1162_publication_is_atomic_under_duplicate_connections_and_lost_reply()
    {
        var setup = await Seed();
        await Certify(setup);
        var key = Guid.NewGuid();
        var row = Fact("D25", Day, 11);
        var batch = new ArSourceBatchV1([row], [], []);
        await using (var db = Open(setup))
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            await Reader(db).PublishInUowAsync(setup.Scope, setup.Actor, key, batch);
            await transaction.RollbackAsync();
        }
        Assert.Equal("EMPTY", (await Read(setup, new(Day))).Kind);
        var contenders = await Task.WhenAll(Publish(setup, key, batch), Publish(setup, key, batch));
        Assert.Single(contenders.Where(receipt => !receipt.IsReplay));
        Assert.Equal(contenders[0].Sequence, contenders[1].Sequence);

        var unknownKey = Guid.NewGuid();
        var later = Fact("D25", Day, 3);
        await using (var db = Open(setup, new LostReply()))
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            await Reader(db).PublishInUowAsync(setup.Scope, setup.Actor, unknownKey, new([later], [], []));
            await Assert.ThrowsAsync<TimeoutException>(() => transaction.CommitAsync());
        }
        var recovered = await Recover(setup, unknownKey);
        Assert.Equal(unknownKey, recovered.Id);
        Assert.True((await Publish(setup, unknownKey, new([later], [], []))).IsReplay);
        Assert.Equal(14, (await Read(setup, new(Day))).Facts.Sum(fact => fact.OriginalAmount));

        var failureKey = Guid.NewGuid();
        await using (var db = Open(setup))
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            await Assert.ThrowsAsync<Npgsql.PostgresException>(() => Reader(db).PublishInUowAsync(setup.Scope, setup.Actor,
                failureKey, new([Fact("D25", Day, 1), row], [], [])));
            await transaction.RollbackAsync();
        }
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Recover(setup, failureKey));
        Assert.Equal(2, (await Read(setup, new(Day))).Facts.Count);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1162_serialization_abort_retries_whole_publication_with_original_key()
    {
        var setup = await Seed();
        await Certify(setup);
        var key = Guid.NewGuid();
        var batch = new ArSourceBatchV1([Fact("D25", Day, 4)], [], []);
        await using (var stale = Open(setup))
        await using (var transaction = await stale.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead))
        {
            await stale.Database.SqlQueryRaw<int>("SELECT 1 AS \"Value\"").SingleAsync();
            await Publish(setup, Guid.NewGuid(), new([Fact("D25", Day, 6)], [], []));
            var abort = await Record.ExceptionAsync(() =>
                Reader(stale).PublishInUowAsync(setup.Scope, setup.Actor, key, batch));
            Assert.NotNull(abort);
            Assert.Equal("40001", DatabaseFailureClassifier.Classify(abort).SqlState);
            await transaction.RollbackAsync();
        }
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Recover(setup, key));
        var committed = await Publish(setup, key, batch);
        Assert.Equal(committed.Sequence, (await Recover(setup, key)).Sequence);
        Assert.Equal(10, (await Read(setup, new(Day))).Facts.Sum(fact => fact.OriginalAmount));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1162_gl_intake_consumes_real_ar_original_and_hides_unreadable_pending()
    {
        var setup = await Seed();
        await using var db = Open(setup);
        await SimulatedFiscalCalendar.PrepareAsync(db, Day.ToDateTime(TimeOnly.MinValue));
        var root = new CostPolicyRefV1(Owner, Guid.NewGuid().ToString("D"), "1", new('a', 64), "SOURCE_FACT");
        var policy = new CostPolicyRefV1("FinancePolicy", "SIMULATED-AR-POLICY", "2", new('b', 64), "ACCOUNTING_POLICY");
        var contract = new CostPolicyRefV1("FinancePolicy", "SIMULATED-AR-CONTRACT", "3", new('c', 64), "SOURCE_CONTRACT");
        var rule = new CostPolicyRefV1("FinancePolicy", "SIMULATED-AR-LEG", "1", new('d', 64), "LEG_RULE");
        var amount = new GlSourceAmountV1("KNOWN", "CNY", "10.00000000", [root]);
        var draft = new GlSourceEnvelopeV1("gl.source/1.0", setup.Scope, Guid.NewGuid(), Owner, root.Id, "LINE-1",
            root.Version, "模拟应收原始来源", "INVOICE", root,
            [new("LINE-1", "1", root, "1.00000000", amount, amount, "ENTERPRISE_OWNED", [root])],
            "COMPLETE", Day, "CNY", policy, contract, [new("SOURCE_FACT", root)], [], null, null, "");
        var (envelope, core) = GlSourceWireV1.Envelope(Wire(draft));
        var interval = new FinancePolicyIntervalV1(Day, null);
        var proof = new GlSourceOriginalV1(core, policy, contract, new(["INVOICE"], interval, "SIMULATED", "SIMULATED",
            8, "CNY", 8, 12, "HALF_UP", "LINE", "NO_EFFECT", "OA_DECISION",
            new(new("模拟 OA", "模拟审批政策", "1"), "1", new("sha256", "oa.app.canonical/2.0", new('e',64))),
            [new("INVOICE", [], rule, [], ["SOURCE_FACT"])], [], contract, rule),
            new(Owner, "SIMULATED-AR-GL", ["INVOICE"], interval, ["SOURCE_FACT"]), []);
        var service = Guid.NewGuid();
        var producer = new GlSourceProducerV1(service, setup.Scope, Owner);
        var unpublished = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Receive(Wire(envelope)));
        Assert.Equal(404, unpublished.Status);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_ar_source_v1.gl_readers VALUES ({setup.Scope.TenantId},{setup.Ledger},{service})
            """);
        Assert.Equal("PENDING_VALIDATION", (await Receive(Wire(envelope))).Kind);
        await Publish(setup, Guid.NewGuid(), new([], [], [new(envelope, proof)]));
        var recorded = await Receive(Wire(envelope));
        Assert.Equal("RECORDED", recorded.Kind);
        var alias = await Receive(Wire(envelope with { TransportEventId = Guid.NewGuid() }));
        Assert.Equal(recorded.EventId, alias.EventId);
        Assert.NotNull(alias.AliasReceiptRef);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM cp6_fin_ar_source_v1.gl_readers WHERE tenant_id={setup.Scope.TenantId} AND ledger_id={setup.Ledger}
            """);
        Assert.Equal(unpublished.Message,
            (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Receive(Wire(envelope)))).Message);

        async Task<GlSourceReceiveResultV1> Receive(byte[] wire)
        {
            await using var connection = Open(setup);
            await using var transaction = await connection.Database.BeginTransactionAsync();
            await AuthenticationCompletionGateV1.AcquireAsync(connection);
            var gl = new GlSourceApplication(connection, protection, [Reader(connection)], policyOwner: new SimulatedPolicy());
            var result = await gl.ReceiveInUowAsync(producer, wire, default);
            await transaction.CommitAsync();
            return result;
        }

        static byte[] Wire(GlSourceEnvelopeV1 source)
        {
            var body = JsonSerializer.SerializeToElement(source, GlSourceWireV1.Json).EnumerateObject()
                .Where(item => item.Name != "payloadDigest").ToDictionary(item => item.Name, item => item.Value);
            return GlSourceWireV1.Bytes(source with { PayloadDigest = GlSourceWireV1.Hash(GlSourceWireV1.Bytes(body)) });
        }
    }

    private async Task<Fixture> Seed()
    {
        var tenant = Guid.NewGuid();
        var setup = new Fixture(new(Guid.NewGuid().ToString("D"), tenant, "SIMULATED-LE", "SIMULATED-AR", "REAL"),
            Guid.NewGuid(), Guid.NewGuid());
        await using var db = Open(setup);
        db.Sys_Tenants.Add(new Sys_Tenant { Id = tenant, TenantCode = tenant.ToString("N"), TenantName = "隔离模拟租户" });
        db.Sys_Roles.Add(new Sys_Role { RoleId = RoleId, RoleName = "模拟应收读取" });
        await db.SaveChangesAsync();
        db.Sys_Users.Add(new Sys_User { Id = setup.Actor, UserName = "模拟应收-" + tenant.ToString("N"), RoleId = RoleId });
        var menuId = 32630;
        foreach (var key in new[] { "fin-ar-invoice", "fin-ar-receipt" })
        {
            var menu = await db.Sys_Menus.SingleOrDefaultAsync(item => item.MenuKey == key);
            if (menu is null)
            {
                menu = new Sys_Menu { MenuId = menuId++, MenuKey = key, MenuName = "模拟应收菜单", Enable = true };
                db.Sys_Menus.Add(menu);
                await db.SaveChangesAsync();
            }
            db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = RoleId, MenuId = menu.MenuId });
        }
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_mfg_v1.ledgers(tenant_id,id,environment_id,mode,legal_entity_key,ledger_key,currency,business_date)
            VALUES ({tenant},{setup.Ledger},{setup.Scope.EnvironmentId},'REAL',{setup.Scope.LegalEntityKey},{setup.Scope.LedgerKey},'CNY',{Day});
            INSERT INTO cp6_fin_mfg_v1.members(tenant_id,ledger_id,subject_id) VALUES ({tenant},{setup.Ledger},{setup.Actor});
            """);
        return setup;
    }

    private async Task Certify(Fixture setup, string? omit = null)
    {
        await using var db = Open(setup);
        var proof = Streams.Where(stream => stream != omit).ToDictionary(stream => stream, stream =>
        {
            var original = JsonSerializer.SerializeToUtf8Bytes(
                new ArSourceCoverageOriginalV1(setup.Scope, stream, Day, KnownFrom, "SIMULATED-WRITERS-1", true), Json);
            return new { reference = Ref(Owner, Guid.NewGuid(), stream, original), original };
        });
        var json = JsonSerializer.Serialize(proof, Json);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_ar_source_v1.certificates(tenant_id,ledger_id,id,effective_from,knowledge_from,proofs)
            VALUES ({setup.Scope.TenantId},{setup.Ledger},{Guid.NewGuid()},{Day},{KnownFrom},{json}::jsonb)
            """);
    }

    private async Task<ArSourceReadResultV1> Read(Fixture setup, ArSourceQueryV1 query)
    {
        await using var db = Open(setup);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead);
        return await Reader(db).ReadInUowAsync(setup.Scope, setup.Actor, query);
    }

    private async Task<ArSourcePublicationReceiptV1> Publish(Fixture setup, Guid key, ArSourceBatchV1 batch)
    {
        await using var db = Open(setup);
        await using var transaction = await db.Database.BeginTransactionAsync();
        var receipt = await Reader(db).PublishInUowAsync(setup.Scope, setup.Actor, key, batch);
        await transaction.CommitAsync();
        return receipt;
    }

    private async Task<ArSourcePublicationReceiptV1> Recover(Fixture setup, Guid key)
    {
        await using var db = Open(setup);
        await using var transaction = await db.Database.BeginTransactionAsync();
        return await Reader(db).ReadPublicationInUowAsync(setup.Scope, setup.Actor, key);
    }

    private CP6Context Open(Fixture setup, params IInterceptor[] interceptors)
        => server.Context(new TenantContext { CurrentTenantId = setup.Scope.TenantId }, null, interceptors);

    private ArSourceReader Reader(CP6Context db) => new(db, new PermissionAggregator(db), protection);

    private static ArSourceFactV1 Fact(string kind, DateOnly date, decimal amount, params ArSourceRefV1[] predecessors)
    {
        var original = JsonSerializer.SerializeToUtf8Bytes(new { marker = "SIMULATED", kind, date, amount }, Json);
        var id = Guid.NewGuid();
        var basis = kind == "D13_OBLIGATION" ? Ref("模拟商业 Owner", Guid.NewGuid(), "BILLING_SLICE", original) : null;
        return new(id, kind, Ref(Owner, id, kind, original), Guid.NewGuid(), "SIMULATED-PARTNER",
            "CNY", "CNY", date, amount, amount, original, predecessors, date.AddDays(30), basis);
    }

    private static ArSourceRefV1 Ref(string owner, Guid key, string purpose, byte[] original)
        => new(owner, key, 1, purpose, GlSourceWireV1.Hash(original));

    private sealed record Fixture(FinanceScopeV1 Scope, Guid Ledger, Guid Actor);
    private sealed record CutObservation(DateTimeOffset Time, long Sequence);

    private sealed class LostReply : DbTransactionInterceptor
    {
        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default) => throw new TimeoutException("模拟提交成功后丢失回包。");
    }

    private sealed class SimulatedPolicy : IGlAccountingPolicyOwnerV1
    {
        public Task<GlPolicyAdoptionV1?> PinInUowAsync(CP6Context context, Guid ledger, GlSourceEnvelopeV1 envelope,
            GlSourceOriginalV1 original, CancellationToken ct) =>
            Task.FromResult<GlPolicyAdoptionV1?>(new(_ => Task.FromResult(true)));
    }
}
