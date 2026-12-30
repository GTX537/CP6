using System.Data;
using System.Data.Common;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Xunit.Abstractions;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [Collection("TenantManagementPostgres")]
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests(TenantManagementPostgresFixture server, ITestOutputHelper output)
    {
        private readonly OrderPriceCorrectionPostgreSqlTests fixtures = new(server, output);

        [TenantManagementPostgresTheory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Posted_purchase_leaf_matches_serializable_stock_and_qap_originals(bool foreign)
        {
            var counts = new AdmissionLockCounts();
            await using var purchase = await CreatePurchase(foreign, counts);
            var receipt = purchase.Receipt;
            Assert.Equal("READY", (await purchase.Inbound.PreparePurchaseAsync(receipt.Id, purchase.Permit, receipt.ScopeTag, default)).Status);
            var posted = await purchase.Inbound.PostPurchaseAsync(receipt.Id, purchase.Permit, default);
            Assert.Equal("POSTED", posted.Status);
            var h = purchase.H;
            var (access, _, _) = Owners(h, h.Db, purchase.Catalog, purchase.Professional);
            var part = Assert.Single(receipt.Parts);
            GoodsReceiptPolicyLeafV1 expected;
            await using (var old = await h.Db.Database.BeginTransactionAsync(IsolationLevel.Serializable))
            {
                await AuthenticationCompletionGateV1.AcquireAsync(h.Db);
                var originalReader = await Reader(access, h.Db);
                expected = (await purchase.Gr.HoldActualQualityBasisWithinOwnerAsync(originalReader, ScopeEnvironment, receipt.Id, part.Id, default))!;
                Assert.NotNull(expected);
                await old.CommitAsync();
            }
            await using var tx = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            var fence = ScopeFence(h);
            var lease = await fence.AcquireAsync();
            var reader = await Reader(access, h.Db);
            Assert.Null(await purchase.Gr.HoldActualQualityBasisWithinOwnerAsync(reader, ScopeEnvironment, receipt.Id, part.Id, default));
            counts.Active = true;
            await tx.CreateSavepointAsync("purchase_roots");
            var discarded = await purchase.Gr.HoldReceiptForAdmissionAsync(reader, fence, lease, receipt.Id, default);
            var rfqLocks = foreign ? 3 : 2;
            Assert.Equal((1, rfqLocks, 1, 1), counts.PurchaseLocks);
            await tx.RollbackToSavepointAsync("purchase_roots");
            var lost = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                purchase.Gr.HoldActualQualityBasisForAdmissionAsync(discarded, reader, part.Id, default));
            Assert.Equal((503, "LOCK_PLAN_UNPROVEN"), (lost.Status, lost.Message));
            var admission = await purchase.Gr.HoldReceiptForAdmissionAsync(reader, fence, lease, receipt.Id, default);
            Assert.Equal((2, 2 * rfqLocks, 2, 2), counts.PurchaseLocks);
            _ = await purchase.Gr.HoldReceiptForAdmissionAsync(reader, fence, lease, receipt.Id, default);
            Assert.Equal((2, 2 * rfqLocks, 2, 2), counts.PurchaseLocks);
            var inboundStore = new InboundReceiptStoreV1(h.Db);
            var request = await inboundStore.ByPurchase(receipt.Id, default);
            Assert.NotNull(request);
            var cut = await inboundStore.Capture(default);
            var plan = (await inboundStore.Committed(request.Id, cut, default)).Single(f => f.Stage == "STOCK_PLAN").Read<InboundFrozenPlanV1>();
            var locator = await purchase.Gr.LocateStockForAdmissionAsync(admission, reader, plan.StockPlanRef, default);
            Assert.NotNull(locator);
            Assert.Equal(purchase.StockCut.Canonical, locator.Canonical);
            Assert.Equal(purchase.StockCut.BusinessDigest, locator.BusinessDigest);
            await StockPostingSourceLedgerV1.Precollect(h.Db, [locator], default);
            await inboundStore.HoldSources(plan.Ranges.Select(range => InboundReceiptContractV1.SourceKey(request.EnvironmentId, "PURCHASE", range)).ToArray(), default);
            await inboundStore.HoldRequest(request.Id, default);
            var source = purchase.Gr.ReadSourceForAdmission(admission);
            var grant = await source.ReadCommittedGrantAsync(h.Db, reader, request, default);
            Assert.NotNull(grant);
            Assert.Equal(receipt.Grant, grant.OriginalGrant);
            var originalInbound = await purchase.Inbound.CommitWithinOwnerAsync(reader, request.Id, source, default);
            Assert.Equal("POSTED", originalInbound.Status);
            Assert.Equal(posted.ReceiptNo, originalInbound.ReceiptNo);
            Assert.Equal(posted.RequestRef, originalInbound.RequestRef);
            Assert.Equal(RmaFormalStoreV1.Digest(posted.StockResult), RmaFormalStoreV1.Digest(originalInbound.StockResult));
            var current = await purchase.Gr.HoldActualQualityBasisForAdmissionAsync(admission, reader, part.Id, default);
            Assert.NotNull(current);
            Assert.Equal(expected.Commercial.Original, current.Commercial.Original);
            Assert.Equal(GoodsReceiptStoreV1.Serialize(expected.Mapping), GoodsReceiptStoreV1.Serialize(current.Mapping));
            Assert.Equal(GoodsReceiptStoreV1.Serialize(expected.Population), GoodsReceiptStoreV1.Serialize(current.Population));

            var alias = part.Source with { DocumentId = part.Source.DocumentId.ToUpperInvariant(), LineId = part.Source.LineId.ToUpperInvariant() };
            var qap = await purchase.Gr.HoldPurchaseForAdmissionAsync(admission, reader, alias, part.Id.ToString("D").ToUpperInvariant(), default);
            Assert.Equal(current.Commercial.Original, qap?.Original);
            var mapped = await purchase.Gr.HoldMappingForAdmissionAsync(admission, reader, current.Population.Source, part.Id.ToString("D"), default);
            Assert.Equal(current.Mapping.Domain, mapped?.Mapping.Domain);
            Assert.NotNull(await purchase.Gr.ReadAuthorizedCurrentForAdmissionAsync(admission, reader, current.Population.Source, default));
            var sequence = new WmsSequenceService(h.Db);
            var stock = new StockMovementService(h.Db, sequence, owner: access);
            var original = await stock.ReadSourcePostingWithinOwnerAsync(reader, source, grant.Stock.Intent, default);
            Assert.Equal(RmaFormalStoreV1.Digest(posted.StockResult), RmaFormalStoreV1.Digest(original));
            Assert.Equal(40m, InboundReceiptContractV1.Quantity(Assert.Single(original.Result!.Roots).Quantity));
            await reader.ValidateFinalAsync(default);
            Assert.Equal((2, 2 * rfqLocks, 2, 2), counts.PurchaseLocks);
            Assert.Equal(foreign ? 1 : 0, counts.FxGates);
            await tx.CommitAsync();
        }

        private static async Task<OperationsAccessV1> Reader(OperationsOwnerV1 owner, CP6Context db) =>
            new(db, owner, await owner.AuthorityAsync(OperationsOwnerV1.Receipt, "query", default));

        [CurrentPermissionPostgresFact]
        public async Task Pr_shared_row_locks_follow_direct_original_acl_on_forward_migration()
        {
            var database = await server.CreateIsolatedDatabaseAsync("20261210050000_IdentityLegacySourceEnrollmentV1");
            await using var h = await fixtures.SeedForDatabase(database);
            var db = h.Db;
            var pr = await ConfigurePr(h, environment: "REAL");
            var id = (await pr.Owner.CreateManual(PrIntakeWire.Element(pr.Manual), default)).GetProperty("resource").GetProperty("id").GetGuid();
            var grant = (await db.Database.SqlQuery<Guid>($"""
                SELECT grant_id AS "Value" FROM cp6_main_owner_v1.pr_assignments WHERE tenant_id={h.Tenant} AND pr_id={id}
                ORDER BY grant_id LIMIT 1
                """).ToArrayAsync()).Single();
            var original = await Original();
            var suffix = Guid.NewGuid().ToString("N")[..12];
            var direct = "wp0716_read_" + suffix;
            var member = "wp0716_member_" + suffix;
            var versionOnly = "wp0716_version_" + suffix;
            var tableOnly = "wp0716_table_" + suffix;
            var connection = (NpgsqlConnection)db.Database.GetDbConnection();
            await Sql($"""
                CREATE ROLE {direct} NOLOGIN;
                CREATE ROLE {member} NOLOGIN;
                CREATE ROLE {versionOnly} NOLOGIN;
                CREATE ROLE {tableOnly} NOLOGIN;
                GRANT {direct} TO {member};
                GRANT USAGE ON SCHEMA cp6_main_owner_v1,cp6_pur_gr_v1 TO {direct},{versionOnly},{tableOnly};
                GRANT SELECT ON cp6_main_owner_v1.pr_heads,cp6_main_owner_v1.pr_revisions,cp6_main_owner_v1.pr_lines,
                    cp6_main_owner_v1.pr_assignments,cp6_main_owner_v1.pr_roots,cp6_main_owner_v1.pr_shares,cp6_main_owner_v1.pr_slots,
                    cp6_pur_gr_v1.receipts TO {direct},{tableOnly};
                GRANT EXECUTE ON FUNCTION cp6_main_owner_v1.pr_access_for(uuid,uuid) TO {direct};
                GRANT SELECT ON cp6_main_owner_v1.pr_revisions TO {versionOnly};
                ALTER DEFAULT PRIVILEGES IN SCHEMA cp6_main_owner_v1 GRANT EXECUTE ON FUNCTIONS TO {member};
                """);
            await Sql($"SET ROLE {member}");
            try
            {
                var denied = await Assert.ThrowsAsync<PostgresException>(() => Sql("SELECT FROM cp6_main_owner_v1.pr_heads FOR SHARE"));
                Assert.Equal("42501", denied.SqlState);
            }
            finally { await Sql("RESET ROLE"); }

            await db.GetService<IMigrator>().MigrateAsync();
            Assert.Equal(original, await Original());
            const string holdHead = "cp6_main_owner_v1.pr_hold_receipt_head(uuid,uuid)";
            const string holdGrant = "cp6_main_owner_v1.pr_hold_receipt_grant(uuid,uuid)";
            const string receiptSite = "cp6_main_owner_v1.pr_receipt_site_for(uuid,uuid,text,text,boolean)";
            var directGrantees = await db.Database.SqlQuery<string>($"""
                SELECT coalesce(r.rolname,'PUBLIC') AS "Value" FROM pg_proc p
                CROSS JOIN LATERAL aclexplode(p.proacl) a LEFT JOIN pg_roles r ON r.oid=a.grantee
                WHERE p.oid IN (to_regprocedure({holdHead}),to_regprocedure({holdGrant}),to_regprocedure({receiptSite}))
                  AND a.grantee<>p.proowner AND a.privilege_type='EXECUTE'
                """).ToArrayAsync();
            Assert.Equal(new[] { direct, direct, direct, tableOnly, tableOnly }.Order(), directGrantees.Order());

            var observerConnection = db.Database.GetConnectionString()!;
            await using var observer = new NpgsqlConnection(observerConnection);
            await using var writer = new NpgsqlConnection(observerConnection);
            await observer.OpenAsync();
            await writer.OpenAsync();
            await using (var locking = await db.Database.BeginTransactionAsync())
            {
                await Sql($"SET LOCAL ROLE {member}");
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT cp6_main_owner_v1.pr_hold_receipt_head({h.Tenant},{id})");
                Assert.True(await db.Database.SqlQuery<bool>($"""
                    SELECT can_read AS "Value" FROM cp6_main_owner_v1.pr_receipt_site_for({h.Tenant},{h.User},{UseLegal},'BPA',true)
                    """).SingleAsync());
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT cp6_main_owner_v1.pr_hold_receipt_grant({h.Tenant},{grant})");
                await using var change = new NpgsqlCommand("""
                    UPDATE cp6_main_owner_v1.pr_access SET can_read=false WHERE tenant_id=@tenant AND subject=@actor
                    """, writer);
                change.Parameters.AddWithValue("tenant", h.Tenant);
                change.Parameters.AddWithValue("actor", h.User);
                var revoke = change.ExecuteNonQueryAsync();
                var wait = await WaitForFence(observer, connection.ProcessID, "%UPDATE cp6_main_owner_v1.pr_access%", null, revoke);
                Assert.Equal(writer.ProcessID, wait.Backend);
                await locking.CommitAsync();
                Assert.Equal(1, await revoke);
            }
            await Sql($"SET ROLE {member}");
            try
            {
                Assert.False(await db.Database.SqlQuery<bool>($"""
                    SELECT can_read AS "Value" FROM cp6_main_owner_v1.pr_receipt_site_for({h.Tenant},{h.User},{UseLegal},'BPA',false)
                    """).SingleAsync());
            }
            finally { await Sql("RESET ROLE"); }
            await Sql($"REVOKE {direct} FROM {member}");
            Assert.False(await db.Database.SqlQuery<bool>($"""
                SELECT (has_function_privilege({member},{holdHead},'EXECUTE') OR has_function_privilege({versionOnly},{holdGrant},'EXECUTE')
                    OR has_function_privilege({tableOnly},{receiptSite},'EXECUTE')) AS "Value"
                """).SingleAsync());

            Task<byte[]> Original() => db.Database.SqlQuery<byte[]>($"""
                SELECT body AS "Value" FROM cp6_main_owner_v1.pr_revisions WHERE tenant_id={h.Tenant} AND pr_id={id} AND revision=1
                """).SingleAsync();

            async Task Sql(string statement)
            {
                await using var command = new NpgsqlCommand(statement, connection);
                await command.ExecuteNonQueryAsync();
            }
        }

        [TenantManagementPostgresTheory]
        [InlineData(false)]
        [InlineData(true)]
        public Task Purchase_history_uses_the_original_pr_leaf_after_the_share_is_executed(bool authorized) =>
            PurchaseHistory(authorized, null);

        [TenantManagementPostgresTheory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public Task WP1060B_purchase_prefix_and_single_reader_share_pr_locks(bool authorized, bool moveFirst) =>
            PurchaseHistory(authorized, moveFirst);

        private async Task PurchaseHistory(bool authorized, bool? moveFirst)
        {
            var counts = new AdmissionLockCounts();
            await using var h = await fixtures.Seed(counts);
            var db = h.Db;
            var protection = new EphemeralDataProtectionProvider();
            await ProvisionWorkspace(h);
            foreach (var field in new[] { "purchaseFractionDiv", "purchaseTaxFractionDiv", "supplyConsignDiv", "purchaseLotSplitDiv" })
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO main_bp.option_values VALUES({h.Tenant},{UseLegal},{field},'1','模拟采购值',
                      {BusinessPartnerWorkspaceV1.DirectoryOwner},{field},'1',{RfqCommercialWire.Hash(System.Text.Encoding.UTF8.GetBytes(field))},true)
                    """);
            var supplier = await CreateUsePartner(h, protection, ["Supplier", "AccountsPayable", "PaymentSchedule", "Payment"],
                ["SUPPLIER_AP", "AP_SCHEDULE", "SCHEDULE_PAYEE"], values: new()
                {
                    ["supplierPattern"] = "5", ["deliveryConfirmFlg"] = true, ["purchaseFractionDiv"] = "1", ["purchaseTaxFractionDiv"] = "1",
                    ["supplyConsignDiv"] = "1", ["purchaseLotSplitDiv"] = "1", ["paymentScheduleDeptCd"] = "DEP", ["paymentClosingDay1"] = 99
                });
            await GrantProductIdentity(h);
            var product = await ProductIdentity(h).ReadAsync(await SeedIdentityProduct(h));
            await GrantCurrencyPolicy(h);
            var currency = await MakeCurrency(Currencies(h), CurrencyInput("CNY"));
            var pr = await ConfigurePr(h, protector: protection, environment: "REAL", item: product.ProductCode);
            var id = (await pr.Owner.CreateManual(PrIntakeWire.Element(pr.Manual), default)).GetProperty("resource").GetProperty("id").GetGuid();
            var leaf = await db.Database.SqlQuery<RfqTestGrant>($"""
                SELECT grant_id AS "Grant",line_id AS "Line" FROM cp6_main_owner_v1.pr_assignments
                WHERE tenant_id={h.Tenant} AND pr_id={id} ORDER BY line_id LIMIT 1
                """).SingleAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cp6_main_owner_v1.pr_shares SET state='EXECUTED',version=2 WHERE tenant_id={h.Tenant} AND grant_id={leaf.Grant}
                """);
            var rfq = await RfqSetup(h, protection, "REAL");
            foreach (var action in new[] { "query", "source.read", "commercial.read" }) await EngineeringAction(h, "pur-po", action);
            await RegisterScope(h);
            var catalog = new AuthorizationCatalogStoreV1();
            catalog.RegisterScope("pur-po", "采购订单", [1, 2, 3, 4, 5], 1);
            catalog.RegisterFields("pur-po", PurchaseOrderCommercialOwner.PermissionFields);
            foreach (var resource in new[] { "product", "currency-policy" })
            {
                catalog.RegisterScope(resource, resource, [1, 2, 3, 4, 5], 5);
                catalog.RegisterFields(resource, []);
            }
            catalog.RegisterScope("erp-business-partner", "业务伙伴", [1, 2, 3, 4, 5], 5);
            catalog.RegisterFields("erp-business-partner", BusinessPartnerWorkspaceV1.PermissionFields);
            catalog.Seal();
            var http = new HttpContextAccessor { HttpContext = h.Http };
            var access = new OperationsOwnerV1(db, http, _ => Task.FromResult(h.User), catalog.Capture);
            var order = new PurchaseOrderCommercialOwner(db, access, http, rfq, pr.Owner, TimeProvider.System, UseWorkspace(h, db, protection), protection)
                { Catalog = catalog.Capture };
            var orderId = Guid.NewGuid();
            var revision = Guid.NewGuid();
            var creation = Guid.NewGuid();
            var number = "SIM-PR-" + orderId.ToString("N")[..12];
            var until = DateTimeOffset.UtcNow.AddHours(2);
            var manifest = new string('b', 64);
            const string site = "BPA";
            var origin = authorized ? "AUTHORIZED_PURCHASE" : "RFQ";
            var original = JsonSerializer.SerializeToElement(new { fixture = "隔离采购原件" });

            if (authorized)
            {
                var supplierHash = await db.Database.SqlQuery<string>($"""
                    SELECT content_hash AS "Value" FROM main_bp.profile_revisions WHERE tenant_id={h.Tenant} AND bp_id={supplier.Id} AND revision=1
                    """).SingleAsync();
                var bundleRef = new RfqRef("PO_AUTHORIZED_BUNDLE", creation.ToString("D"), "1");
                var controlRef = new RfqRef("PO_SOURCE_CONTROL", creation.ToString("D"), "1");
                var technicalRef = new RfqRef("TECHNICAL", "隔离适用性", "1");
                var policyRef = new RfqRef("EVIDENCE", "隔离政策", "1");
                var terms = new RfqTerms("KNOWN", "EXACT", "CNY", "EA", "EA", "1", [], null, null,
                    new("NONE", null, null), [], new(null, null, null, null, "ACK", null, null, "SUPPLIER"),
                    new("NO_END", null, null, null, null), null, null);
                var line = new PoAuthorizedLine(Guid.NewGuid(), product.ProductCode,
                    new(product.Reference.Owner, product.ProductId, product.Version, product.Digest), "3.000000", "EA", "3.0000", [], terms,
                    null, "PURCHASE", technicalRef, [new(id, leaf.Grant, 1, 1, "3.000000", "EA")]);
                var bundle = new PoAuthorizedBundle(creation, supplier.Code,
                    new(BusinessPartnerWorkspaceV1.DirectoryOwner, supplier.Id, "1", supplierHash), site, UseLegal, "REAL", "CNY",
                    new(currency.Reference.Owner, currency.Reference.Id, currency.Reference.Version, currency.Reference.Digest), "STANDARD",
                    h.User, null, until, controlRef, [line], [], "CNY");
                var control = new PoControlUse(creation, h.User, site, supplier.Code,
                    RfqCommercialWire.Hash(PurchaseOrderCommercialOwner.Canonical(bundle.Lines)), false, until.AddDays(-10));
                var technical = new RfqTechnicalProof(product.ProductCode, site, "PURCHASE", null, "APPLICABLE",
                    until.AddDays(-10), until.AddDays(-9), policyRef);
                foreach (var (reference, bytes) in new[] { (bundleRef, PurchaseOrderCommercialOwner.Canonical(bundle)),
                    (controlRef, PurchaseOrderCommercialOwner.Canonical(control)), (technicalRef, PurchaseOrderCommercialOwner.Canonical(technical)),
                    (policyRef, PurchaseOrderCommercialOwner.Canonical(new { fixture = "模拟专业政策" })) })
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO cp6_po_v1.evidence VALUES ({h.Tenant},{UseLegal},{site},'REAL',{reference.Owner},{reference.Id},'1',1,{bytes});
                        INSERT INTO cp6_po_v1.evidence_readers VALUES ({h.Tenant},{site},{reference.Owner},{reference.Id},{h.User},{until});
                        """);
                var preparation = new PurchaseOrderCommercialOwner.PreparationInput(supplier.Code, site, h.User.ToString("D"),
                    "STANDARD", GlBusinessDay, null, null, []);
                original = JsonSerializer.SerializeToElement(new { authorizedBundleRef = bundleRef, preparationInput = preparation }, RfqCommercialWire.Json);
            }
            else
            {
                var grant = new RfqRef(PrIntakeWire.Owner, leaf.Grant.ToString("B").ToUpperInvariant(), "1");
                var responsibility = new RfqResponsibility(PrIntakeWire.Owner, "PR", id.ToString("N").ToUpperInvariant(), leaf.Line.ToString("D"), "模拟范围");
                var observation = new RfqSourceObservation(id, leaf.Grant, 1, responsibility, grant, leaf.Line.ToString("D"), "E1", "REQUESTED");
                await RfqSource(h, "OBSERVATION", leaf.Grant.ToString("D"), "1", "PR_OBSERVATION", observation);
                var body = RfqCommercialWire.Canonical(new RfqContent<RfqProtectedBody>(new(creation, creation, manifest, []),
                    [new("OBSERVATION", leaf.Grant.ToString("D"), "1")]));
                var etag = new byte[8];
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_rfq_v1.rfqs VALUES ({h.Tenant},{creation},{number},{h.User},{UseLegal},{site},NULL,'PROCUREMENT');
                    INSERT INTO cp6_rfq_v1.records (tenant_id,id,rfq_id,kind,family,revision,token,creator,raw_body,content)
                    VALUES ({h.Tenant},{creation},{creation},'GROUP_CLAIM',{creation},1,{etag},{h.User},{body},{body});
                    """);
            }
            var contents = PurchaseOrderCommercialOwner.Canonical(new PoCommercialContent(supplier.Code, site, "CNY", original, [], [], []));
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_po_v1.site_access VALUES ({h.Tenant},{h.User},{UseLegal},{site},'REAL',{until},NULL);
                INSERT INTO cp6_po_v1.orders (tenant_id,id,po_no,creator,legal,site,mode,source_kind,creation_key,manifest_hash,initial_revision,supplier,currency)
                VALUES ({h.Tenant},{orderId},{number},{h.User},{UseLegal},{site},'REAL',{origin},{creation},{manifest},{revision},{supplier.Code},'CNY');
                INSERT INTO cp6_po_v1.revisions (tenant_id,po_id,id,business_revision,content) VALUES ({h.Tenant},{orderId},{revision},1,{contents});
                """);

            RfqShare expected;
            await using (var old = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable))
            {
                var native = old.GetDbTransaction();
                await order.RequireReceiptDisclosure(orderId, h.User, default);
                expected = (await pr.Owner.RfqLeaf(native, id, leaf.Grant, 1, false, null, default)).Share;
                await old.CommitAsync();
            }
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            await ScopeFence(h).AcquireAsync();
            var transaction = tx.GetDbTransaction();
            var legacy = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                pr.Owner.RfqLeaf(transaction, id, leaf.Grant, 1, false, null, default));
            Assert.Equal((503, "OWNER_PARTICIPANT_UNPROVEN"), (legacy.Status, legacy.Message));
            if (!authorized)
            {
                var rfqLegacy = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => rfq.ReadPoGroup(transaction, creation, default));
                Assert.Equal((503, "OWNER_PARTICIPANT_UNPROVEN"), (rfqLegacy.Status, rfqLegacy.Message));
            }
            counts.Active = true;
            if (moveFirst == true) await MovePrefix();
            var locks = await order.HoldReceiptOrderForAdmissionAsync(orderId, h.User, new(db), default);
            await order.HoldReceiptOrderForAdmissionAsync(orderId, h.User, new(db), default);
            if (moveFirst == false) await MovePrefix();
            Assert.Equal(1, counts.PurchaseLocks.Item1);
            Assert.Equal((1, 1, 1), counts.PrLocks);
            var originalGrant = Assert.Single(locks.PrGrants);
            var finals = new List<Func<CancellationToken, Task>>();
            await order.RequireReceiptDisclosureForAdmissionAsync(locks, h.User, finals.Add, default);
            Assert.Equal(expected, (await pr.Owner.RfqLeafForAdmissionAsync(transaction, originalGrant, default)).Share);
            Assert.Equal((1, 1, 1), counts.PrLocks);
            Assert.Equal(0, counts.LegacyPrSiteLocks);
            Assert.Equal("3.000000", expected.Quantity);
            Assert.Equal(2, expected.ExpectedVersion);
            await tx.CreateSavepointAsync("pr_staged_share");
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cp6_main_owner_v1.pr_shares SET state='RETURNED',version=3 WHERE tenant_id={h.Tenant} AND grant_id={leaf.Grant}
                """);
            var staged = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                pr.Owner.RfqLeafForAdmissionAsync(transaction, originalGrant, default));
            Assert.Equal((404, "NOT_FOUND"), (staged.Status, staged.Message));
            await tx.RollbackToSavepointAsync("pr_staged_share");
            Assert.Equal(expected, (await pr.Owner.RfqLeafForAdmissionAsync(transaction, originalGrant, default)).Share);
            foreach (var check in finals) await check(default);
            await tx.CommitAsync();

            async Task MovePrefix()
            {
                var held = await order.HoldMoveOrdersAsync([orderId, orderId], h.User, new(db), default);
                var current = Assert.Single(held).Value;
                Assert.Equal(leaf.Grant, Assert.Single(current.PrGrants).Grant);
                var checks = new List<Func<CancellationToken, Task>>();
                await order.DiscloseMoveOrdersAsync([current, current], h.User, checks.Add, default);
                foreach (var check in checks) await check(default);
                Assert.Equal((1, 1, 1), counts.PrLocks);
            }
        }

        [TenantManagementPostgresTheory]
        [InlineData("VOID")]
        [InlineData("GRANT")]
        [InlineData("PO_LIFECYCLE")]
        [InlineData("COVERAGE")]
        [InlineData("DISCLOSURE")]
        public async Task Posted_admission_stays_stable_while_the_actual_writer_waits_and_rereads_after_commit(string change)
        {
            var trace = new PurchaseWriterOrderTrace();
            var foreign = change is "VOID" or "GRANT" or "PO_LIFECYCLE";
            await using var purchase = await CreatePurchase(foreign, trace);
            var receipt = purchase.Receipt;
            var part = Assert.Single(receipt.Parts);
            Assert.Equal("READY", (await purchase.Inbound.PreparePurchaseAsync(receipt.Id, purchase.Permit, receipt.ScopeTag, default)).Status);
            var posted = await purchase.Inbound.PostPurchaseAsync(receipt.Id, purchase.Permit, default);
            Assert.Equal("POSTED", posted.Status);
            var view = await purchase.Gr.ReadReceiptAsync(receipt.Id, default);
            var h = purchase.H;
            var group = await h.Db.Database.SqlQuery<Guid>($"""
                SELECT creation_key AS "Value" FROM cp6_po_v1.orders WHERE tenant_id={h.Tenant} AND id={receipt.PoId}
                """).SingleAsync();
            var correction = GrTestRef("SIMULATED_STOCK_VOID_OWNER", Guid.NewGuid().ToString("D"));
            purchase.Professional.Correction = new(h.Tenant, ScopeEnvironment, "REAL", null!, receipt.Id, 1, view.StockOperation!.Value,
                correction, [new(part.Id, [new("0", "30")], [new("30", "40")])]);
            const string site = "SIM-GR-SITE";
            var legal = foreign ? UseLegal : "SIM-GR-LEGAL";
            var missingProof = new RfqRef(PrIntakeWire.Owner, Guid.NewGuid().ToString("D"), "1");
            var coverage = RfqCommercialWire.Canonical(new RfqCoverageCut(group, new string('a', 64), PrIntakeWire.Owner,
                "隔离测试覆盖", "E1", "2", true, missingProof, []));

            await using var db = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
            var (authority, _, gr) = Owners(h, db, purchase.Catalog, purchase.Professional);
            var fence = ScopeFence(h with { Db = db });
            await db.Database.OpenConnectionAsync();
            var blocker = ((NpgsqlConnection)db.Database.GetDbConnection()).ProcessID;
            var connection = h.Db.Database.GetConnectionString()!;
            await using var observer = new NpgsqlConnection(connection);
            await observer.OpenAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var ct = timeout.Token;
            await using (var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct))
            {
                var reader = await Reader(authority, db);
                var held = await gr.HoldReceiptForAdmissionAsync(reader, fence, await fence.AcquireAsync(ct), receipt.Id, ct);
                var before = await gr.HoldActualQualityBasisForAdmissionAsync(held, reader, part.Id, ct);
                Assert.NotNull(before);
                trace.Active = true;
                var changing = Write();
                var statement = change switch
                {
                    "VOID" or "GRANT" or "PO_LIFECYCLE" => "%cp6_authentication_v1.acquire()%",
                    "COVERAGE" => "%INSERT INTO cp6_rfq_v1.source_versions%",
                    _ => "%DELETE FROM cp6_po_v1.site_access%"
                };
                try
                {
                    var wait = await WaitForFence(observer, blocker, statement, null, changing);
                    output.WriteLine($"{change} 写者 {wait.Backend} 等待读者 {blocker}，等待类型 {wait.WaitEvent}");
                    var again = await gr.HoldActualQualityBasisForAdmissionAsync(held, reader, part.Id, ct);
                    Assert.Equal(before.Commercial.Original, again?.Commercial.Original);
                    await reader.ValidateFinalAsync(ct);
                    await tx.CommitAsync(ct);
                    await changing;
                }
                finally
                {
                    if (!changing.IsCompleted) await timeout.CancelAsync();
                }
            }
            if (foreign)
            {
                Assert.Contains("FX", trace.Locks);
                Assert.Contains("PO", trace.Locks);
                Assert.Equal(change == "PO_LIFECYCLE" ? "PO" : "FX", trace.Locks[0]);
                output.WriteLine($"{change} 通过 IAM 后首个采购／财务门为 {trace.Locks[0]}，另一门随后到达。");
            }
            if (change is "GRANT" or "PO_LIFECYCLE")
            {
                Assert.NotNull(await ReadNew());
                return;
            }
            Assert.Null(await ReadNew());
            if (change == "COVERAGE")
            {
                var proof = RfqCommercialWire.Canonical(new { original = "隔离补链依据" });
                await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_rfq_v1.source_versions VALUES
                      ({h.Tenant},{legal},{site},{missingProof.Owner},{missingProof.Id},'1',1,{proof},'EVIDENCE','REAL');
                    INSERT INTO cp6_rfq_v1.source_readers VALUES
                      ({h.Tenant},{legal},{site},{missingProof.Owner},{missingProof.Id},{h.User},clock_timestamp()+interval '1 hour');
                    """, ct);
                var recovered = await ReadNew();
                Assert.Equal(part.Source, recovered?.Mapping.Source);
                Assert.Equal(40m, InboundReceiptContractV1.Quantity(recovered!.Commercial.Original.ReceiptQuantity));
            }

            async Task<GoodsReceiptPolicyLeafV1?> ReadNew()
            {
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
                var reader = await Reader(authority, db);
                var held = await gr.HoldReceiptForAdmissionAsync(reader, fence, await fence.AcquireAsync(ct), receipt.Id, ct);
                return await gr.HoldActualQualityBasisForAdmissionAsync(held, reader, part.Id, ct);
            }

            async Task Write()
            {
                if (change == "VOID")
                {
                    await purchase.Gr.ApplyVoidAsync(Guid.NewGuid(), receipt.Id, view.ScopeTag, new(correction), ct);
                    return;
                }
                if (change == "GRANT")
                {
                    var same = await purchase.Gr.IssueGrantAsync(Guid.NewGuid(), receipt.Id, new(purchase.Proof), ct);
                    Assert.Equal(receipt.Id, same.ResourceId);
                    return;
                }
                if (change == "PO_LIFECYCLE")
                {
                    var input = new PurchaseOrderCommercialOwner.ApprovalInput("PO_RELEASE", receipt.PoRevisionId.ToString("D"),
                        "stale", new("PO_RELEASE_POLICY", "隔离测试", "1"), "已发布订单复核", null);
                    var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => purchase.Po.Write("approval.submit", receipt.PoId,
                        $"/api/pur/po/v1/orders/{receipt.PoId:D}/approvals", Guid.NewGuid(), PurchaseOrderCommercialOwner.Canonical(input), ct));
                    Assert.Equal((409, "PO_APPROVAL_SUBJECT_CONFLICT"), (denied.Status, denied.Message));
                    return;
                }
                if (change == "DISCLOSURE")
                {
                    await h.Db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM cp6_po_v1.site_access WHERE tenant_id={h.Tenant} AND subject={h.User}", ct);
                    return;
                }
                await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_rfq_v1.source_versions VALUES
                      ({h.Tenant},{legal},{site},'SOURCE_COVERAGE',{group.ToString("D")},'2',2,{coverage},'SOURCE_RECEIPT','REAL');
                    INSERT INTO cp6_rfq_v1.source_readers VALUES
                      ({h.Tenant},{legal},{site},'SOURCE_COVERAGE',{group.ToString("D")},{h.User},clock_timestamp()+interval '1 hour');
                    """, ct);
            }
        }

        private sealed class PurchaseWriterOrderTrace : DbCommandInterceptor
        {
            internal bool Active { get; set; }
            internal List<string> Locks { get; } = [];

            public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
                CommandEventData data, InterceptionResult<int> result, CancellationToken ct = default)
            {
                if (Active && command.CommandText.Contains("cp6_fin_fx_v1.gate(", StringComparison.Ordinal)) Locks.Add("FX");
                if (Active && command.Parameters.Cast<DbParameter>().Any(p => p.Value is string address &&
                    address.StartsWith("cp6-po/", StringComparison.Ordinal) && address.Contains("/order/", StringComparison.Ordinal))) Locks.Add("PO");
                return ValueTask.FromResult(result);
            }
        }

        [CurrentPermissionPostgresFact]
        public async Task Unreceived_staged_missing_part_and_revoked_disclosure_have_the_same_hidden_body()
        {
            await using var purchase = await CreatePurchase(false);
            var receipt = purchase.Receipt;
            var part = Assert.Single(receipt.Parts);
            var h = purchase.H;
            var (owner, _, _) = Owners(h, h.Db, purchase.Catalog, purchase.Professional);
            var fence = ScopeFence(h);
            await using (var tx = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
            {
                var reader = await Reader(owner, h.Db);
                var held = await purchase.Gr.HoldReceiptForAdmissionAsync(reader, fence, await fence.AcquireAsync(), receipt.Id, default);
                var missing = await purchase.Gr.HoldActualQualityBasisForAdmissionAsync(held, reader, Guid.NewGuid(), default);
                Assert.Null(missing);
                Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(missing), JsonSerializer.SerializeToUtf8Bytes(
                    await purchase.Gr.HoldActualQualityBasisForAdmissionAsync(held, reader, part.Id, default)));
                await tx.CreateSavepointAsync("staged_receipt");
                await new GoodsReceiptStoreV1(h.Db).AddFact(receipt.Id, "RECEIVED", 1, new { marker = "暂存原件不得解码" }, default);
                await tx.ReleaseSavepointAsync("staged_receipt");
                Assert.Null(await purchase.Gr.HoldActualQualityBasisForAdmissionAsync(held, reader, part.Id, default));
                await tx.RollbackAsync();
            }
            Assert.Equal("READY", (await purchase.Inbound.PreparePurchaseAsync(receipt.Id, purchase.Permit, receipt.ScopeTag, default)).Status);
            Assert.Equal("POSTED", (await purchase.Inbound.PostPurchaseAsync(receipt.Id, purchase.Permit, default)).Status);
            await using (var tx = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
            {
                var reader = await Reader(owner, h.Db);
                var held = await purchase.Gr.HoldReceiptForAdmissionAsync(reader, fence, await fence.AcquireAsync(), receipt.Id, default);
                var missing = await purchase.Gr.HoldActualQualityBasisForAdmissionAsync(held, reader, Guid.NewGuid(), default);
                Assert.Null(missing);
                var wrong = part.Source with { ExecutionKey = part.Source.ExecutionKey + "/WRONG" };
                Assert.Null(await purchase.Gr.HoldPurchaseForAdmissionAsync(held, reader, wrong, part.Id.ToString("D"), default));
                var menu = await h.Db.Sys_Menus.Where(m => m.MenuKey == "pur-gr").Select(m => m.MenuId).SingleAsync();
                await h.Db.Sys_RoleActions.Where(a => a.RoleId == 72 && a.MenuId == menu && a.ActionCode == "query").ExecuteDeleteAsync();
                var hidden = await purchase.Gr.HoldActualQualityBasisForAdmissionAsync(held, reader, part.Id, default);
                Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(missing), JsonSerializer.SerializeToUtf8Bytes(hidden));
                await tx.RollbackAsync();
            }
            await using var alien = await fixtures.Seed();
            await EngineeringAction(alien, "wms-inbound-receipt", "query");
            await RegisterScope(alien);
            var (alienOwner, _, alienGr) = Owners(alien, alien.Db, purchase.Catalog, purchase.Professional);
            await using var alienTransaction = await alien.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            var alienFence = ScopeFence(alien);
            var alienLease = await alienFence.AcquireAsync();
            var alienReader = await Reader(alienOwner, alien.Db);
            var absent = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                alienGr.HoldReceiptForAdmissionAsync(alienReader, alienFence, alienLease, Guid.NewGuid(), default));
            var crossTenant = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                alienGr.HoldReceiptForAdmissionAsync(alienReader, alienFence, alienLease, receipt.Id, default));
            Assert.Equal((404, "GR_ORIGINAL_NOT_FOUND"), (absent.Status, absent.Message));
            Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(new { absent.Status, absent.Message }),
                JsonSerializer.SerializeToUtf8Bytes(new { crossTenant.Status, crossTenant.Message }));
        }

        private sealed class AdmissionLockCounts : DbCommandInterceptor
        {
            internal bool Active { get; set; }
            private int po, rfq, arrival, gr;
            private int prHead, prGrant, prSite;
            internal int FxGates { get; private set; }
            internal int LegacyPrSiteLocks { get; private set; }
            internal (int, int, int, int) PurchaseLocks => (po, rfq, arrival, gr);
            internal (int, int, int) PrLocks => (prHead, prGrant, prSite);

            public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
                CommandEventData data, InterceptionResult<int> result, CancellationToken ct = default)
            {
                if (!Active) return ValueTask.FromResult(result);
                if (command.CommandText.Contains("cp6_pur_gr_v1.hold_arrival(", StringComparison.Ordinal)) arrival++;
                if (command.CommandText.Contains("cp6_pur_gr_v1.hold_receipt(", StringComparison.Ordinal)) gr++;
                if (command.CommandText.Contains("cp6_fin_fx_v1.gate(", StringComparison.Ordinal)) FxGates++;
                if (command.CommandText.Contains(".pr_hold_receipt_head(", StringComparison.Ordinal)) prHead++;
                if (command.CommandText.Contains(".pr_hold_receipt_grant(", StringComparison.Ordinal)) prGrant++;
                foreach (DbParameter parameter in command.Parameters)
                {
                    if (parameter.Value is string value && value.StartsWith("cp6-po/", StringComparison.Ordinal)) po++;
                    if (parameter.Value is string rfqKey && rfqKey.StartsWith("cp6-rfq/", StringComparison.Ordinal)) rfq++;
                }
                return ValueTask.FromResult(result);
            }

            public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
                CommandEventData data, InterceptionResult<DbDataReader> result, CancellationToken ct = default)
            {
                if (!Active) return ValueTask.FromResult(result);
                if (command.CommandText.Contains(".pr_receipt_site_for(", StringComparison.Ordinal) &&
                    command.CommandText.Contains(",true)", StringComparison.Ordinal)) prSite++;
                if (command.CommandText.Contains(".pr_access_for(", StringComparison.Ordinal)) LegacyPrSiteLocks++;
                return ValueTask.FromResult(result);
            }
        }

        [TenantManagementPostgresTheory]
        [InlineData(false, false, false)]
        [InlineData(false, true, false)]
        [InlineData(true, false, false)]
        [InlineData(true, true, false)]
        [InlineData(false, false, true)]
        [InlineData(false, true, true)]
        [InlineData(true, false, true)]
        [InlineData(true, true, true)]
        public async Task Public_purchase_writer_and_iqc_admission_wait_at_the_shared_iam_root(bool post, bool readerFirst, bool foreign)
        {
            var writerProbe = new PurchaseLockProbe();
            await using var writer = await CreatePurchase(foreign, writerProbe);
            var receipt = writer.Receipt;
            if (post)
                Assert.Equal("READY", (await writer.Inbound.PreparePurchaseAsync(receipt.Id, writer.Permit, receipt.ScopeTag, default)).Status);

            await using var readerDb = server.Context(new TenantContext { CurrentTenantId = writer.H.Tenant });
            var (_, readerPo, _) = Owners(writer.H, readerDb, writer.Catalog, writer.Professional);
            var readerStore = new GoodsReceiptStoreV1(readerDb);
            var readerFence = ScopeFence(writer.H with { Db = readerDb });
            await readerDb.Database.OpenConnectionAsync();
            await writer.H.Db.Database.OpenConnectionAsync();
            var readerPid = ((NpgsqlConnection)readerDb.Database.GetDbConnection()).ProcessID;
            var writerPid = ((NpgsqlConnection)writer.H.Db.Database.GetDbConnection()).ProcessID;
            var observerConnection = writer.H.Db.Database.GetConnectionString()!;
            await using var observer = new NpgsqlConnection(observerConnection);
            await observer.OpenAsync();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            var ct = deadline.Token;

            // 写者仍按主线执行。准备场景让第一个事务自然完成，并截停第二个事务。
            writerProbe.Arm($"cp6-po/{writer.H.Tenant:D}/order/{receipt.PoId:D}", readerFirst ? post ? 1 : 2 : null, post);
            var write = post
                ? writer.Inbound.PostPurchaseAsync(receipt.Id, writer.Permit, ct)
                : writer.Inbound.PreparePurchaseAsync(receipt.Id, writer.Permit, receipt.ScopeTag, ct);
            try
            {
                if (readerFirst)
                {
                    await AwaitStage(writerProbe.BeforeAuthority.Task, write, ct);
                    await AssertCommittedCall(observer, writer.H.Tenant, receipt.Id, ct);
                    await using var tx = await readerDb.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
                    var lease = await readerFence.AcquireAsync(ct);
                    await HoldPurchaseRoots(ct);
                    var purchaseLocks = await AdvisoryLocks(observer, readerPid, ct);
                    Assert.NotEmpty(purchaseLocks);
                    writerProbe.Resume.TrySetResult();
                    await ObserveAuthorityWait(writerPid, readerPid, write, ct);
                    await StockPostingSourceLedgerV1.Precollect(readerDb, [writer.StockCut], ct);
                    var stockLocks = (await AdvisoryLocks(observer, readerPid, ct)).Except(purchaseLocks).Order().ToArray();
                    Assert.NotEmpty(stockLocks);
                    await HoldFx(ct);
                    await readerFence.ValidateAsync(lease, ct);
                    await tx.CommitAsync(ct);
                    var observed = await AwaitStage(writerProbe.AfterStock.Task, write, ct);
                    Assert.Equal(stockLocks, observed.Order());
                    output.WriteLine($"PO/Arrival/GR={string.Join(',', purchaseLocks)}；同一 Stock Canonical/叶={string.Join(',', stockLocks)}");
                }
                else
                {
                    var stockLocks = await AwaitStage(writerProbe.AfterStock.Task, write, ct);
                    Assert.NotEmpty(stockLocks);
                    var additional = (await AdvisoryLocks(observer, writerPid, ct)).Except(stockLocks).ToArray();
                    Assert.Equal((foreign ? 1 : 0) + (post ? 0 : 1), additional.Length);
                    await AssertCommittedCall(observer, writer.H.Tenant, receipt.Id, ct);
                    await using var tx = await readerDb.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
                    var waiting = readerFence.AcquireAsync(ct);
                    await ObserveAuthorityWait(readerPid, writerPid, waiting, ct);
                    writerProbe.Resume.TrySetResult();
                    var lease = await waiting;
                    await HoldPurchaseRoots(ct);
                    var purchaseLocks = await AdvisoryLocks(observer, readerPid, ct);
                    if (!post) Assert.Contains(Assert.Single(purchaseLocks), additional);
                    await StockPostingSourceLedgerV1.Precollect(readerDb, [writer.StockCut], ct);
                    Assert.Equal(stockLocks.Order(), (await AdvisoryLocks(observer, readerPid, ct)).Except(purchaseLocks));
                    await HoldFx(ct);
                    Assert.Equal(additional.Except(purchaseLocks),
                        (await AdvisoryLocks(observer, readerPid, ct)).Except(purchaseLocks).Except(stockLocks));
                    await readerFence.ValidateAsync(lease, ct);
                    await tx.CommitAsync(ct);
                    output.WriteLine($"同一 Stock Canonical/叶={string.Join(',', stockLocks)}；PO/Arrival/GR={string.Join(',', purchaseLocks)}");
                }
                Assert.Equal(post ? "POSTED" : "READY", (await write).Status);
                Assert.Equal(foreign, writerProbe.FxBeforeCanonical);
                output.WriteLine($"入口={(post ? "PostPurchaseAsync" : "PreparePurchaseAsync 第二事务")}；RC 和公开写者均已提交；40001 重试={writerProbe.SerializationFailures}");
            }
            finally
            {
                writerProbe.Resume.TrySetResult();
                await deadline.CancelAsync();
                if (!write.IsCompleted) await Task.WhenAny(write, Task.Delay(TimeSpan.FromSeconds(3)));
            }

            async Task HoldPurchaseRoots(CancellationToken cancellation)
            {
                await readerPo.HoldReceiptOrder(receipt.PoId, readerStore, cancellation);
                await readerStore.HoldArrival(receipt.ArrivalId, cancellation);
                await readerStore.HoldReceipt(receipt.Id, cancellation);
            }

            async Task HoldFx(CancellationToken cancellation)
            {
                if (writer.Finance is not { Rate: { } rate, Context: { } context }) return;
                var finals = new List<Func<CancellationToken, Task>>();
                var fx = new FxPublicationOwnerV1(readerDb, null!, new ManufacturingFinanceScopeV1(readerDb, ScopeEnvironment.ToString("D")));
                output.WriteLine("FX 原汇率 " + await fx.ReadRateInConsumerForAdmissionAsync(readerDb, context, writer.H.User,
                    rate.SeriesId, rate.Version, UseLegal, "REAL", finals.Add, cancellation));
                foreach (var final in finals) await final(cancellation);
            }

            async Task ObserveAuthorityWait(int waiter, int blocker, Task operation, CancellationToken cancellation)
            {
                var wait = await WaitForFence(observer, blocker, "%cp6_authentication_v1.acquire()%", null, operation);
                Assert.Equal(waiter, wait.Backend);
                Assert.Empty(await AdvisoryLocks(observer, waiter, cancellation));
                await using var sql = new NpgsqlCommand("""
                    SELECT mode FROM pg_locks WHERE pid = @waiter AND NOT granted AND locktype = 'transactionid'
                    """, observer);
                sql.Parameters.AddWithValue("waiter", waiter);
                Assert.Equal("ShareLock", await sql.ExecuteScalarAsync(cancellation));
                output.WriteLine($"阻塞边 {waiter} → {blocker}；IAM transactionid ShareLock；等待方尚未持有业务 advisory 锁");
            }
        }

        [CurrentPermissionPostgresFact]
        public async Task Distinct_purchase_roots_still_queue_at_the_shared_iam_root()
        {
            var probe = new PurchaseLockProbe();
            await using var writer = await CreatePurchase(false, probe);
            await using var reader = await CreatePurchase(false);
            Assert.NotEqual(writer.Receipt.PoId, reader.Receipt.PoId);
            var receipt = writer.Receipt;
            var db = reader.H.Db;
            await db.Database.OpenConnectionAsync();
            var blocker = ((NpgsqlConnection)db.Database.GetDbConnection()).ProcessID;
            var connection = db.Database.GetConnectionString()!;
            await using var observer = new NpgsqlConnection(connection);
            await observer.OpenAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            var ct = timeout.Token;
            probe.Arm($"cp6-po/{writer.H.Tenant:D}/order/{receipt.PoId:D}", 2, post: false);
            var write = writer.Inbound.PreparePurchaseAsync(receipt.Id, writer.Permit, receipt.ScopeTag, ct);
            try
            {
                await AwaitStage(probe.BeforeAuthority.Task, write, ct);
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
                var (authority, _, _) = Owners(reader.H, db, reader.Catalog, reader.Professional);
                var access = await Reader(authority, db);
                var fence = ScopeFence(reader.H);
                var lease = await fence.AcquireAsync(ct);
                await reader.Gr.HoldReceiptForAdmissionAsync(access, fence, lease, reader.Receipt.Id, ct);
                await StockPostingSourceLedgerV1.Precollect(db, [reader.StockCut], ct);
                var readerLocks = await AdvisoryLocks(observer, blocker, ct);
                probe.Resume.TrySetResult();
                var wait = await WaitForFence(observer, blocker, "%cp6_authentication_v1.acquire()%", null, write);
                Assert.Empty(await AdvisoryLocks(observer, wait.Backend, ct));
                await tx.CommitAsync(ct);
                var writerStock = await AwaitStage(probe.AfterStock.Task, write, ct);
                Assert.Empty(writerStock.Intersect(readerLocks));
                Assert.Equal("READY", (await write).Status);
                output.WriteLine($"异采购根和异 Stock 来源地址，写者 {wait.Backend} 仍等待读者 {blocker} 的 IAM 根。");
            }
            finally
            {
                probe.Resume.TrySetResult();
                await timeout.CancelAsync();
                if (!write.IsCompleted) await Task.WhenAny(write, Task.Delay(TimeSpan.FromSeconds(3)));
            }
        }

        private static async Task<T> AwaitStage<T>(Task<T> stage, Task operation, CancellationToken ct)
        {
            if (await Task.WhenAny(stage, operation).WaitAsync(ct) == operation && !stage.IsCompleted)
            {
                await operation;
                Assert.Fail("公开采购入口在预期取锁阶段前已结束。");
            }
            return await stage.WaitAsync(ct);
        }

        private static async Task AssertCommittedCall(NpgsqlConnection observer, Guid tenant, Guid receipt, CancellationToken ct)
        {
            await using var sql = new NpgsqlCommand("""
                SELECT count(*) FROM cp6_inbound_receipt_v1.requests r
                JOIN cp6_inbound_receipt_v1.facts f ON (f.tenant_id,f.request_id)=(r.tenant_id,r.id)
                WHERE r.tenant_id=@tenant AND r.gr_operation_id=@receipt AND f.stage='OWNER_CALL'
                """, observer);
            sql.Parameters.AddWithValue("tenant", tenant);
            sql.Parameters.AddWithValue("receipt", receipt);
            Assert.Equal(1L, await sql.ExecuteScalarAsync(ct));
        }

        private static async Task<long[]> AdvisoryLocks(NpgsqlConnection observer, int pid, CancellationToken ct)
        {
            await using var sql = new NpgsqlCommand("""
                SELECT (classid::bigint << 32) | objid::bigint FROM pg_locks
                WHERE pid=@pid AND granted AND locktype='advisory' AND mode='ExclusiveLock' AND objsubid=1
                ORDER BY 1
                """, observer);
            sql.Parameters.AddWithValue("pid", pid);
            await using var rows = await sql.ExecuteReaderAsync(ct);
            var locks = new List<long>();
            while (await rows.ReadAsync(ct)) locks.Add(rows.GetInt64(0));
            return [.. locks];
        }

        private sealed class PurchaseLockProbe : DbCommandInterceptor
        {
            internal TaskCompletionSource<bool> BeforeAuthority { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            internal TaskCompletionSource<long[]> AfterStock { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            internal TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            internal int SerializationFailures { get; private set; }
            internal bool FxBeforeCanonical { get; private set; }
            private string? order;
            private int? pauseBeforeAuthority;
            private int authorities;
            private readonly HashSet<long> stockLocks = [];

            private bool posting;
            private DbTransaction? purchaseTransaction;
            private DbTransaction? observedTransaction;

            internal void Arm(string physicalOrder, int? authorityNumber, bool post) =>
                (order, pauseBeforeAuthority, posting) = (physicalOrder, authorityNumber, post);

            public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
                CommandEventData data, InterceptionResult<DbDataReader> result, CancellationToken ct = default)
            {
                if (order != null && command.CommandText.Contains("cp6_authentication_v1.acquire()", StringComparison.Ordinal) &&
                    ++authorities == pauseBeforeAuthority)
                {
                    BeforeAuthority.TrySetResult(true);
                    await Resume.Task.WaitAsync(ct);
                }
                return result;
            }

            public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
                CommandEventData data, InterceptionResult<int> result, CancellationToken ct = default)
            {
                // 只统计本次原生事务，不能把已确认回滚的尝试或登记事务算作当前持锁。
                if (!ReferenceEquals(observedTransaction, command.Transaction))
                {
                    observedTransaction = command.Transaction;
                    stockLocks.Clear();
                }
                if (order != null && stockLocks.Count == 0 && command.CommandText.Contains("cp6_fin_fx_v1.gate(", StringComparison.Ordinal))
                    FxBeforeCanonical = true;
                if (order == null) return result;
                // WP07-05 起准备的第二事务已在预算复核时持有 PO。过账仍在 Stock 后才首次持 PO。
                if (!posting && command.CommandText.Contains("cp6_inbound_receipt_v1.hold_source(", StringComparison.Ordinal))
                {
                    Assert.NotNull(purchaseTransaction);
                    Assert.Same(purchaseTransaction, command.Transaction);
                    Assert.NotEmpty(stockLocks);
                    if (AfterStock.TrySetResult([.. stockLocks]) && pauseBeforeAuthority == null)
                        await Resume.Task.WaitAsync(ct);
                }
                if (!command.CommandText.StartsWith("SELECT pg_advisory_xact_lock(", StringComparison.Ordinal)) return result;
                foreach (DbParameter parameter in command.Parameters)
                {
                    if (parameter.Value is long address) stockLocks.Add(address);
                    if (parameter.Value is not string value || value != order) continue;
                    if (!posting)
                    {
                        Assert.Empty(stockLocks);
                        purchaseTransaction = command.Transaction;
                    }
                    else if (stockLocks.Count != 0 && AfterStock.TrySetResult([.. stockLocks]) && pauseBeforeAuthority == null)
                        await Resume.Task.WaitAsync(ct);
                }
                return result;
            }

            public override Task CommandFailedAsync(DbCommand command, CommandErrorEventData data, CancellationToken ct = default)
            {
                if (order != null && data.Exception is PostgresException { SqlState: "40001" }) SerializationFailures++;
                return Task.CompletedTask;
            }
        }

        private sealed record Purchase(Harness H, AuthorizationCatalogStoreV1 Catalog, GrProfessionalFixture Professional,
            GoodsReceiptProviderV1 Gr, PurchaseOrderCommercialOwner Po, InboundReceiptProtocolV1 Inbound, GoodsReceiptViewV1 Receipt, Guid Permit, FulfilmentRefV1 Proof,
            StockPostingSourceCutV1 StockCut, RfqFinanceSetup? Finance) : IAsyncDisposable
        {
            public ValueTask DisposeAsync() => H.DisposeAsync();
        }

        private sealed record GrantLocator(Guid Permit, ReturnStockPlanRefV1 StockPlan);

        private Task<Purchase> CreatePurchase(bool foreign, params IInterceptor[] interceptors) =>
            CreatePurchaseWithProfessional(foreign, null, interceptors);

        private Task<Purchase> CreatePurchaseWithProfessional(bool foreign, Func<Harness, Task>? prepareProfessional,
            params IInterceptor[] interceptors) => CreatePurchaseWithFinance(foreign ? "FX" : null, prepareProfessional, interceptors);

        private Task<Purchase> CreatePurchaseWithFinance(string? financeKind, Func<Harness, Task>? prepareProfessional,
            params IInterceptor[] interceptors) => CreatePurchaseWithFinance(financeKind, prepareProfessional, null, interceptors);

        private Task<Purchase> CreatePurchaseWithFinance(string? financeKind, Func<Harness, Task>? prepareProfessional,
            Func<Harness, GoodsReceiptProviderV1, InboundReceiptProtocolV1, Task>? beforeReceipt,
            params IInterceptor[] interceptors) =>
            CreatePurchaseFixture(financeKind, prepareProfessional, beforeReceipt, false, false, interceptors);

        private Task<Purchase> CreateReceiptLeaf(string database, string receiptEnd, string? financeKind, Func<Harness, Task>? prepareProfessional,
            Func<Harness, GoodsReceiptProviderV1, InboundReceiptProtocolV1, Task>? beforeReceipt,
            params IInterceptor[] interceptors) =>
            CreatePurchaseFixture(database, receiptEnd, financeKind, prepareProfessional, beforeReceipt, false, false, interceptors);

        private Task<Purchase> CreatePurchaseFixture(string? financeKind, Func<Harness, Task>? prepareProfessional,
            Func<Harness, GoodsReceiptProviderV1, InboundReceiptProtocolV1, Task>? beforeReceipt,
            bool inventory, bool sameLot, params IInterceptor[] interceptors) =>
            CreatePurchaseFixture(TenantManagementPostgresFixture.Database, "40", financeKind, prepareProfessional, beforeReceipt,
                inventory, sameLot, interceptors);

        private async Task<Purchase> CreatePurchaseFixture(string database, string receiptEnd, string? financeKind, Func<Harness, Task>? prepareProfessional,
            Func<Harness, GoodsReceiptProviderV1, InboundReceiptProtocolV1, Task>? beforeReceipt,
            bool inventory, bool sameLot, IInterceptor[] interceptors, string? splitAt = null, int? unitsPerBox = null,
            int purchaseDenominator = 1)
        {
            var h = await fixtures.SeedForDatabase(database, interceptors);
            try
            {
                var physical = await fixtures.PhysicalReturnSetup(h, false);
                foreach (var (menu, action) in new[] { ("pur-gr", "query"), ("pur-gr", "add"), ("pur-gr", "scope.void"),
                    ("pur-po", "query"), ("pur-po", "source.read"), ("pur-po", "commercial.read"), ("pur-po", "command.read"), ("pur-po", "approval.submit"), ("pur-rfq", "query"),
                    ("pur-rfq", "conversion.read"), ("wms-stock", "query"), ("wms-stock", "edit"),
                    ("wms-inbound-receipt", "query"), ("wms-inbound-receipt", "post") })
                    await EngineeringAction(h, menu, action);
                if (prepareProfessional == null) await RegisterScope(h);
                else await prepareProfessional(h);
                var dim = physical.Case.Dimensions;
                var item = await h.Db.OutboundOrderDetails.AsNoTracking().Where(d => d.Id == Guid.Parse(physical.Case.ShipmentLineId))
                    .Select(d => d.ProductCd).SingleAsync();
                await using var finance = financeKind == null ? null : await fixtures.RfqFinance(h, financeKind);
                var purchaseUnit = unitsPerBox == null ? dim.BaseUomRef : new ReturnStockCodeV1("BOX", "1");
                var order = await SeedGrPurchaseOriginal(h, item, purchaseUnit.Id, finance);
                var warehouse = await h.Db.Warehouses.AsNoTracking().SingleAsync(w => w.WarehouseCd == "W01");
                var location = await h.Db.Locations.AsNoTracking().SingleAsync(l => l.WarehouseCd == "W01" && l.LocationCd == "RMA-Q");
                var eventRef = GrTestRef("SIMULATED_ARRIVAL_OWNER", Guid.NewGuid().ToString("D"));
                var proof = GrTestRef("SIMULATED_STOCK_AND_QA_OWNER", Guid.NewGuid().ToString("D"));
                var professional = new GrProfessionalFixture(new(Guid.Empty, eventRef, eventRef.Owner, "隔离库来货事件", order.Order,
                    order.Supplier, order.Site, DateTimeOffset.UnixEpoch, [new("1", item, "100", purchaseUnit)]),
                    proof, dim, new("LOCATION", warehouse.Id, location.Id))
                    { HasQuality = true, RequiresInspection = prepareProfessional != null, SameInventoryLot = sameLot,
                        UnitsPerBox = unitsPerBox, PurchaseDenominator = purchaseDenominator };
                var catalog = new AuthorizationCatalogStoreV1();
                catalog.RegisterScope("pur-po", "采购订单", [1, 2, 3, 4, 5], 1);
                catalog.RegisterFields("pur-po", PurchaseOrderCommercialOwner.PermissionFields);
                catalog.RegisterScope("pur-rfq", "询价来源", [1, 2, 3, 4, 5], 1);
                catalog.RegisterFields("pur-rfq", RfqRevisionOwner.PermissionFields);
                foreach (var menu in new[] { "wms-stock", "wms-inbound-receipt" })
                {
                    catalog.RegisterScope(menu, menu, [1, 2, 3, 4, 5], 5);
                    catalog.RegisterFields(menu, [new("UnitPrice", "单价")]);
                }
                if (inventory)
                {
                    catalog.RegisterScope("fin-cost", "财务成本单", [5], 5);
                    catalog.RegisterFields("fin-cost", []);
                }
                catalog.Seal();
                var (access, po, gr) = Owners(h, h.Db, catalog, professional);
                var sequence = new WmsSequenceService(h.Db);
                var inlet = new InboundService(h.Db, sequence, new StockMovementService(h.Db, sequence, owner: access),
                    owner: access, receiptSources: new([gr])).ReceiptProtocol;
                if (beforeReceipt != null) await beforeReceipt(h, gr, inlet);
                var arrival = await gr.RegisterArrivalAsync(Guid.NewGuid(), new(order.Order, eventRef), default);
                var registered = await gr.RegisterReceiptAsync(Guid.NewGuid(), new(arrival.ResourceId, order.Revision,
                    splitAt != null
                        ? [new("1", order.Line, order.Schedule, order.Portion, new("0", splitAt)),
                           new("1", order.Line, order.Schedule, order.Portion, new(splitAt, receiptEnd))]
                        : inventory
                        ? [new("1", order.Line, order.Schedule, order.Portion, new("0", "19")),
                           new("1", order.Line, order.Schedule, order.Portion, new("19", "79"))]
                        : [new("1", order.Line, order.Schedule, order.Portion, new("0", receiptEnd))]), default);
                await gr.IssueGrantAsync(Guid.NewGuid(), registered.ResourceId, new(proof), default);
                var view = await gr.ReadReceiptAsync(registered.ResourceId, default);

                await using var tx = await h.Db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
                var store = new GoodsReceiptStoreV1(h.Db);
                var original = (await store.Facts(view.Id, await store.Capture(default), default)).Single(f => f.Kind == "GRANT");
                var locator = GoodsReceiptStoreV1.Read<JsonElement>(original.Body);
                var grant = new GrantLocator(locator.GetProperty("permit").GetGuid(),
                    locator.GetProperty("stockPlan").Deserialize<ReturnStockPlanRefV1>(InboundReceiptContractV1.WireOptions)!);
                var reader = new OperationsAccessV1(h.Db, access, await access.AuthorityAsync(OperationsOwnerV1.Receipt, "query", default));
                var source = (IStockQuantitySourceV1)gr;
                var authority = await source.ReadPlanAsync(h.Db, reader, grant.StockPlan, default);
                Assert.NotNull(authority);
                var cut = StockPostingProviderV1.Validate(h.Db, reader, source, grant.StockPlan, authority);
                await tx.RollbackAsync();
                return new(h, catalog, professional, gr, po, inlet, view, grant.Permit, proof, cut, finance == null ? null : finance with { Host = null });
            }
            catch
            {
                await h.DisposeAsync();
                throw;
            }
        }

        private static (OperationsOwnerV1 Access, PurchaseOrderCommercialOwner Po, GoodsReceiptProviderV1 Gr) Owners(
            Harness h, CP6Context db, AuthorizationCatalogStoreV1 catalog, GrProfessionalFixture professional,
            GrResumeIdentityV1? worker = null)
        {
            var http = new OperationsHttp { HttpContext = h.Http };
            var access = worker?.Owner(db, catalog.Capture) ??
                new OperationsOwnerV1(db, http, _ => Task.FromResult(h.User), catalog.Capture);
            var financeScope = new ManufacturingFinanceScopeV1(db, ScopeEnvironment.ToString("D"));
            var fx = new FxPublicationOwnerV1(db, null!, financeScope);
            var financial = new GlAccountWorkflowOwnerV1(db, null!, financeScope, access);
            var rfq = new RfqRevisionOwner(db, access, http, null!, null!, new EphemeralDataProtectionProvider(),
                TimeProvider.System, null!, financial, fx) { Catalog = catalog.Capture };
            var po = new PurchaseOrderCommercialOwner(db, access, http, rfq, null!, TimeProvider.System, fx: fx) { Catalog = catalog.Capture };
            return (access, po, new(db, access, po, new IsolatedProfessionalOriginals(professional)));
        }

        // 隔离库专业原件来自固定测试目录。测试可以切换当前披露，并用真实采购、库存和 IN 存储验证准入。
        private sealed class IsolatedProfessionalOriginals(GrProfessionalFixture originals) : IGoodsReceiptAdmissionProfessionalSourceV1
        {
            public Task<GoodsReceiptArrivalOriginalV1?> HoldArrivalAsync(CP6Context db, Guid actor, FulfilmentRefV1 reference,
                CancellationToken ct) => originals.HoldArrivalAsync(db, actor, reference, ct);

            public Task<bool> CanReadArrivalAsync(CP6Context db, Guid actor, FulfilmentRefV1 reference, CancellationToken ct) =>
                originals.CanReadArrivalAsync(db, actor, reference, ct);

            public Task<bool> CanReadReceiptEvidenceAsync(CP6Context db, Guid actor, FulfilmentRefV1 reference, CancellationToken ct) =>
                originals.CanReadReceiptEvidenceAsync(db, actor, reference, ct);

            public Task<GoodsReceiptStockOriginalV1?> HoldStockAsync(CP6Context db, OperationsAccessV1 reader, GoodsReceiptFrozenV1 receipt,
                FulfilmentRefV1 reference, CancellationToken ct) => originals.HoldStockAsync(db, reader, receipt, reference, ct);

            public Task<GoodsReceiptPolicyLeafV1?> HoldQualitySourceAsync(CP6Context db, Guid actor, GoodsReceiptFrozenV1 receipt,
                GoodsReceiptLeafV1 leaf, CancellationToken ct) => originals.HoldQualitySourceAsync(db, actor, receipt, leaf, ct);

            public Task<GoodsReceiptVoidOriginalV1?> HoldVoidAsync(CP6Context db, Guid actor, FulfilmentRefV1 reference,
                CancellationToken ct) => originals.HoldVoidAsync(db, actor, reference, ct);

            public Task<bool> CanReadArrivalForAdmissionAsync(CP6Context db, Guid actor, FulfilmentRefV1 reference, CancellationToken ct) =>
                CanReadArrivalAsync(db, actor, reference, ct);

            public Task<bool> CanReadReceiptEvidenceForAdmissionAsync(CP6Context db, Guid actor, FulfilmentRefV1 reference, CancellationToken ct) =>
                CanReadReceiptEvidenceAsync(db, actor, reference, ct);

            public Task<GoodsReceiptPolicyLeafV1?> HoldQualitySourceForAdmissionAsync(CP6Context db, Guid actor, GoodsReceiptFrozenV1 receipt,
                GoodsReceiptLeafV1 leaf, CancellationToken ct) => HoldQualitySourceAsync(db, actor, receipt, leaf, ct);
        }
    }
}
