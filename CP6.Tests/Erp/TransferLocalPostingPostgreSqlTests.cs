using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.Reservations;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Core.Services.Wms.Transfer;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Formal = CP6.Core.Services.Wms.RmaFormalStoreV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        private static TransferEnvironmentOptionsV1 LocalDeployment => new() { Mode = "PRODUCTION" };

        // 隔离库先安装环境绑定，站点、单位和商品第一次写入时即由真实触发器登记。
        private async Task<string> LocalDatabase()
        {
            var database = await server.CreateIsolatedDatabaseAsync();
            await using (var db = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = Guid.NewGuid() }))
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_transfer_environment_v1.binding(singleton,environment_id,mode,sandbox_scope_id)
                    VALUES(true,{ScopeEnvironment},'PRODUCTION',NULL)
                    """);
            }
            return database;
        }

        private async Task<MoveFixture> LocalPurchase(bool two, params Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor[] probes) =>
            await MovePurchases("NONE", true, two ? null : "100", probes, await LocalDatabase());

        private static TransferProductSourcesV1 LocalProducts(Harness h) => new(h.Db, InventoryIdentityAuthority(h),
            ScopeFence(h), Options.Create(LocalDeployment), new("REAL"), LocalIdentities(h));

        private static InventoryIdentityOwnerV1 LocalIdentities(Harness h) => new(h.Db,
            InventoryIdentityAuthority(h), ScopeFence(h), new("REAL"), Baselines(h, new()));

        private static async Task<(Harness Approver, InventoryIdentityRefV1 Product, UomProfileRefV1 Unit)> LocalCatalogue(
            Harness h, StockPostingLineAuthorityV1 birth)
        {
            await GrantTransfer(h, false);
            await TransferEnvironment(h, LocalDeployment, "REAL").SaveAsync(RegisterTransfer());
            var approver = await GrantInventoryIdentity(h, false);
            foreach (var action in new[] { "query", "add", "submit", "approve", "managed-stage", "managed-stop",
                "managed-confirm", "managed-issue", "managed-prepare", "managed-execute" })
                await EngineeringAction(h, "wms-transfer-request", action);
            foreach (var (resource, action) in new[] { ("erp-product", "confirm-engineering"), ("erp-product", "confirm-inventory"),
                ("plm-engineering-product", "confirm-inventory"), ("plm-engineering-product", "confirm"),
                ("plm-engineering-product", "add"), ("plm-engineering-product", "edit") })
                await EngineeringAction(h, resource, action);
            h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = "wms-transfer-request", ScopeType = 5 });
            await h.Db.SaveChangesAsync();
            h.Db.ChangeTracker.Clear();
            var productId = await h.Db.ProductMasters.Where(p => p.ProductCd == birth.ProductCode).Select(p => p.Id).SingleAsync();
            var binding = await ProductUnits(h).ReadAsync(productId, null);
            var mapping = EngineeringMappings(h);
            var business = (await mapping.BusinessChoicesAsync(birth.ProductCode)).Single(x => x.Reference.Id == productId);
            var site = (await mapping.SiteChoicesAsync("SITE")).Single(x => x.Reference.Id == birth.Places.Single().Site);
            var draft = await MakeMapping(h, new()
            {
                EngineeringRef = (await MakeEngineering(h)).Reference, BusinessRef = business.Reference, SiteRef = site.Reference,
                Purpose = "调拨实物与已采购商品对应", Evidence = "已核对仓库和原采购行", ConflictsResolved = true
            });
            await mapping.CommandAsync(MappingAction(draft, "CONFIRM"));
            var confirmed = await mapping.ReadAsync(draft.Reference.Id, null);
            async Task<InventoryIdentityRefV1> Issue(InventoryIdentityDefinitionV1 definition)
            {
                var maker = LocalIdentities(h);
                var input = await IdentityCreate(maker, definition);
                await maker.CommandAsync(input);
                await LocalIdentities(approver).CommandAsync(IdentityAction(await maker.ReadAsync(input.Id), "APPROVE"));
                return (await maker.ReadAsync(input.Id)).Reference;
            }
            // 隔离采购的货主由专业来源签发，目录登记其外部编号和实际退回用途。
            Assert.Equal("SELF", birth.Dimensions.Owner.Kind);
            Assert.Equal("RETURN", birth.Dimensions.OriginPurposeRef.Id);
            var party = await Issue(SelfIdentity("GR-" + birth.Dimensions.Owner.Reference.Id));
            var purpose = await Issue(new("PURPOSE", "RETURN", "退回库存", "沿用采购入库原用途",
                null, new("OTHER", "退回库存移动时保留原用途"), null));
            var catalogue = await Issue(new("PRODUCT", "MOVE-B1", "本地调拨", "核实原收货", null, null,
                new(business.Reference, new("Main.Erp.ProductUnit.v1", productId, binding.Version, binding.Digest), confirmed.Reference,
                    "NOT_APPLICABLE", null, "无单独工程基线", party, purpose)));
            return (approver, catalogue, binding.ProfileRef);
        }

        private sealed class LocalIssuer : ITransferInstructionSourceV1
        {
            internal TransferMoveEvidenceV1? Current;
            public Task<TransferMoveEvidenceV1?> ReadAsync(CP6Context db, OperationsAccessV1 actor, Guid stage, CancellationToken ct)
            {
                Assert.True(actor.OwnsContext(db));
                Assert.NotNull(db.Database.CurrentTransaction);
                return Task.FromResult(Current);
            }
        }

        private sealed record LocalCase(MoveFixture Purchase, TransferRequestOptionsV1 Configuration,
            SimulatedTransferRules Rules, LocalIssuer Issuer, TransferManagedCreateV1 Create, TransferManagedViewV1 Draft)
        {
            internal Harness H => Purchase.H;
            internal TransferRequestOwnerV1 Service(Harness? user = null)
            {
                var h = user ?? H;
                var owner = IqcAuthority(h, transfer: true);
                return new(h.Db, owner, ScopeFence(h), Options.Create(LocalDeployment), Options.Create(Configuration),
                    new("REAL"), LocalProducts(h), new(h.Db, new WmsSequenceService(h.Db), owner: owner))
                    { ManagedRules = Rules, InstructionSource = Issuer };
            }
        }

        private static async Task<LocalCase> LocalRequest(MoveFixture f, StockPostingPlaceAuthorityV1 target,
            Func<LocalCase, Task>? beforeCreation = null)
        {
            var h = f.H;
            var first = await BirthAsync(f, f.Roots[0]);
            var source = first.Places.Single();
            var transit = await TargetAsync(f, "B1-T");
            var (reviewer, catalogue, unit) = await LocalCatalogue(h, first);
            var product = await LocalProducts(h).ReadAsync(catalogue);
            var rules = new SimulatedTransferRules();
            var inputs = new List<TransferManagedLineInputV1>();
            foreach (var root in f.Roots)
            {
                var birth = await BirthAsync(f, root);
                var row = await h.Db.Stocks.AsNoTracking().SingleAsync(x => x.LotNo == birth.LotCode && !x.IsDeleted);
                var input = new TransferRequestLineInputV1($"L{inputs.Count}", catalogue, unit, "30.00000000",
                    source.Warehouse, source.Location, target.Warehouse, target.Location);
                TransferCoordinateV1 Place(StockPostingPlaceAuthorityV1 p) =>
                    new(p.Site, p.Warehouse, p.Location, root, birth.LotCode, product.Product.BaseUomRef);
                var identity = new TransferStockIdentityV1(product.Product.Owner, product.Product.OriginPurposeRef,
                    first.Dimensions.Owner, first.Dimensions.OriginPurposeRef);
                var reference = new EngineeringSourceRefV1("WMS_TRANSFER", Guid.NewGuid(), "1",
                    Formal.Digest(new { input, root, identity }));
                var route = new TransferManagedRouteV1(reference, row.Id, "80.00000000", "0.00000000",
                    Place(source), Place(target), Place(transit));
                rules.Rules.Add(reference.Id, new(h.Tenant, new(ScopeEnvironment, "PRODUCTION", null),
                    "LOCAL", route, catalogue, input.InputQuantity, [row.Id], DateTimeOffset.UtcNow.AddHours(1), Identity: identity));
                inputs.Add(new(input, route));
            }
            var local = new LocalCase(f, new() { WarehouseSites = [new(source.Warehouse, source.Site)] },
                rules, new(), new(Guid.NewGuid(), "调拨乙一", null, [.. inputs], "本地正式移动"), null!);
            var service = local.Service();
            if (beforeCreation != null) await beforeCreation(local);
            var draft = (await service.CreateManagedAsync(local.Create)).Request;
            var submitted = (await service.DecideManagedAsync(draft.Id, "SUBMIT", ManagedCommand(draft))).Request;
            var approved = (await local.Service(reviewer).DecideManagedAsync(draft.Id, "APPROVE", ManagedCommand(submitted))).Request;
            return local with { Draft = approved };
        }

        private static async Task<(TransferManagedViewV1 Allocated, TransferManagedStageV1 Stage)> AllocateLocal(
            LocalCase c, params TransferStageSelectionV1[] lines)
        {
            var view = (await c.Service().DecideManagedAsync(c.Draft.Id, "ALLOCATE",
                ManagedCommand(c.Draft, null, lines))).Request;
            return (view, Assert.Single(view.Stages));
        }

        // 外部机构只提供指令依据和 WP10-60 的业务原件。现场指令由调拨入口实际签发。
        private static TransferMoveEvidenceV1 Evidence(LocalCase c, TransferManagedViewV1 request, TransferManagedStageV1 stage,
            ManagedSource source, StockPostingAuthorityV1 plan, RsvUseInput[] uses)
        {
            var instruction = new TransferMoveOrderV1(c.H.Tenant, request.Deployment, request.Id, request.Version,
                request.ContentDigest, request.Approval!.Id, stage.Id, c.H.User, "DEVICE-B1", "SCAN-B1",
                DateTimeOffset.UtcNow.AddHours(1), plan.Intent, stage.Lines.Select(p => p.SegmentId).ToArray());
            return new(instruction, plan.Authority, source, uses);
        }

        private static async Task<TransferManagedViewV1> IssueLocal(LocalCase local, TransferManagedViewV1 allocated,
            TransferManagedStageV1 stage)
        {
            var owner = local.Service();
            var issue = ManagedCommand(allocated, stage.Id);
            var first = await owner.DecideManagedAsync(allocated.Id, "ISSUE", issue);
            var alias = issue with { OperationId = Guid.NewGuid() };
            var copy = await owner.DecideManagedAsync(allocated.Id, "ISSUE", alias);
            Assert.Equal(TransferJson(first), TransferJson(copy));
            Assert.Equal(TransferJson(first), TransferJson(await owner.ManagedOperationAsync(alias.OperationId)));
            await ManagedFailure("ORIGINAL_OPERATION_INPUT_CONFLICT", () => owner.DecideManagedAsync(allocated.Id,
                "ISSUE", issue with { Reason = "不同内容" }));
            await ManagedFailure("TRANSFER_INSTRUCTION_CONFLICT", () => owner.DecideManagedAsync(allocated.Id,
                "ISSUE", alias with { OperationId = Guid.NewGuid(), Reason = "不同内容" }));
            return first.Request;
        }

        private static TransferManagedDecisionV1 PrepareCommand(TransferManagedViewV1 v) =>
            ManagedCommand(v, v.Stages.Single().Id) with { OperationId = v.Stages.Single().Move!.PrepareOperationId };
        private static TransferManagedDecisionV1 ExecuteCommand(TransferManagedViewV1 v) =>
            ManagedCommand(v, v.Stages.Single().Id) with { OperationId = v.Stages.Single().Move!.ExecuteOperationId };

        private static async Task<string> LocalFootprint(Harness h)
        {
            var shares = await h.Db.Database.SqlQuery<string>($"""
                SELECT to_jsonb(b)::text AS "Value" FROM cp6_transfer_local_v1.bindings b
                WHERE tenant_id={h.Tenant} ORDER BY 1
                """).ToArrayAsync();
            return Formal.Digest(new { stock = await FootprintAsync(h), shares });
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1010_B1_fixed_operations_exclude_aliases_other_requests_and_concurrent_reuse()
        {
            await using var f = await LocalPurchase(false);
            var target = await TargetAsync(f, "B1-FIXED");
            var local = await LocalRequest(f, target);
            var owner = local.Service();
            var line = local.Create.Lines.Single();
            var route = line.Route with { SourceRef = line.Route.SourceRef with { Id = Guid.NewGuid() } };
            local.Rules.Rules.Add(route.SourceRef.Id, local.Rules.Rules[line.Route.SourceRef.Id] with { Route = route });
            var other = (await owner.CreateManagedAsync(local.Create with { OperationId = Guid.NewGuid(),
                DraftKey = "另一申请", Lines = [line with { Route = route }] })).Request;
            var (allocated, stage) = await AllocateLocal(local, SelectRange(local.Draft, 0, 0, 20));
            var birth = await BirthAsync(f, f.Roots[0]);
            var plan = await MovePlanAsync(f, [new(birth, birth.Places.Single(), target, [new(f.Roots[0], "0", "20")])],
                instruction: TransferRequestOwnerV1.MoveApproval(allocated, stage));
            var move = await PrepareMoveAsync(f, plan);
            local.Issuer.Current = Evidence(local, allocated, stage, move.Source, move.Plan, []);
            var issue = ManagedCommand(allocated, stage.Id);
            var signed = (await owner.DecideManagedAsync(allocated.Id, "ISSUE", issue)).Request;
            var bound = signed.Stages.Single().Move!;
            Assert.Equal(3, new[] { issue.OperationId, bound.PrepareOperationId, bound.ExecuteOperationId }.Distinct().Count());
            // 直接让签发用的取锁入口碰撞，避免靠随机数偶然重复才能覆盖。
            foreach (var occupied in new[] { issue.OperationId, bound.ExecuteOperationId, bound.PrepareOperationId })
            {
                await using var tx = await f.H.Db.Database.BeginTransactionAsync();
                var store = new TransferManagedStoreV1(f.H.Db, signed.Deployment);
                await ManagedFailure("TRANSFER_OPERATION_RESERVED", () => store.LockCommand(Guid.NewGuid(), f.H.User,
                    null, default, [occupied, Guid.NewGuid()]));
                await tx.RollbackAsync();
            }
            var before = await LocalFootprint(f.H);
            foreach (var id in new[] { bound.ExecuteOperationId, bound.PrepareOperationId })
            {
                Task Rejected(Func<Task> call) => ManagedFailure("TRANSFER_OPERATION_RESERVED", call);
                await Rejected(() => owner.DecideManagedAsync(signed.Id, "ISSUE", issue with { OperationId = id }));
                await Rejected(() => owner.DecideManagedAsync(signed.Id, "STOP", ManagedCommand(signed) with { OperationId = id }));
                await Rejected(() => owner.DecideManagedAsync(other.Id, "SUBMIT", ManagedCommand(other) with { OperationId = id }));
                await Rejected(() => owner.CreateManagedAsync(local.Create with { OperationId = id }));
                await Rejected(() => owner.CreateManagedAsync(local.Create with { OperationId = id, DraftKey = "禁止新建" }));
                await ManagedFailure("TRANSFER_NOT_FOUND", () => owner.ManagedOperationAsync(id));
            }
            await ManagedFailure("TRANSFER_ORIGINAL_OPERATION_REQUIRED", () => owner.DecideManagedAsync(signed.Id,
                "PREPARE", PrepareCommand(signed) with { OperationId = bound.ExecuteOperationId }));
            Assert.Equal(before, await LocalFootprint(f.H));
            Assert.Equal(other.Etag, (await owner.ReadManagedAsync(other.Id)).Etag);
            await using var peer = server.ContextForDatabase(f.H.Db.Database.GetDbConnection().Database,
                new TenantContext { CurrentTenantId = f.H.Tenant });
            await peer.Database.OpenConnectionAsync();
            var second = local.Service(f.H with { Db = peer });
            f.Commit.Enabled = true;
            var preparing = owner.DecideManagedAsync(signed.Id, "PREPARE", PrepareCommand(signed));
            Task<TransferManagedResultV1> alias;
            try
            {
                if (await Task.WhenAny(preparing, f.Commit.Staged.Task) == preparing) await preparing;
                await f.Commit.Staged.Task.WaitAsync(TimeSpan.FromSeconds(20));
                alias = second.DecideManagedAsync(signed.Id, "ISSUE", issue with { OperationId = bound.PrepareOperationId });
                Assert.False(alias.IsCompleted);
            }
            finally { f.Commit.Release.TrySetResult(); }
            var prepared = (await preparing).Request;
            await ManagedFailure("ORIGINAL_OPERATION_INPUT_CONFLICT", () => alias);
            var execute = ExecuteCommand(prepared);
            var done = await owner.DecideManagedAsync(signed.Id, "EXECUTE", execute);
            var after = await LocalFootprint(f.H);
            Assert.Equal(TransferJson(done), TransferJson(await second.DecideManagedAsync(signed.Id, "EXECUTE", execute)));
            Assert.Equal(after, await LocalFootprint(f.H));
            Assert.Equal("20.00000000", done.Request.Completed);
            Assert.Equal(2, done.Request.Stages.Single().Move!.Movements.Length);
            Assert.Equal((80m, 0m), await TransferCostBalance(f.H, "RMA-Q", birth.LotCode));
            Assert.Equal((20m, 0m), await TransferCostBalance(f.H, "B1-FIXED", birth.LotCode));
        }

        [TenantManagementPostgresTheory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public async Task WP1010_B1_approved_identity_must_match_every_root_and_the_whole_plan(bool two, bool purpose)
        {
            await using var f = await LocalPurchase(two);
            var target = await TargetAsync(f, "B1-IDENTITY");
            var local = await LocalRequest(f, target);
            var v = local.Draft;
            var (allocated, stage) = await AllocateLocal(local, v.Lines.Select((_, i) => SelectRange(v, i, 0, 4)).ToArray());
            var wrong = Guid.NewGuid().ToString("D");
            var rows = new List<MoveRow>();
            foreach (var p in stage.Lines)
            {
                var birth = await BirthAsync(f, p.RootId);
                var d = birth.Dimensions;
                var changed = purpose ? d with { OriginPurposeRef = new("OTHER", "1") }
                    : d with { Owner = d.Owner with { Reference = d.Owner.Reference with { Id = wrong } } };
                rows.Add(new(birth with { Dimensions = changed }, birth.Places.Single(), target, [new(p.RootId, "0", "4")]));
            }
            // 用改过的完整维度重签移动、用途、容量与放行，不能靠计划内部自洽过关。
            var plan = await MovePlanAsync(f, [.. rows], instruction: TransferRequestOwnerV1.MoveApproval(allocated, stage));
            var move = await PrepareMoveAsync(f, plan);
            local.Issuer.Current = Evidence(local, allocated, stage, move.Source, move.Plan, []);
            var owner = local.Service();
            var issue = ManagedCommand(allocated, stage.Id);
            var before = await LocalFootprint(f.H);
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.DecideManagedAsync(v.Id, "ISSUE", issue));
            Assert.Equal(409, error.Status);
            Assert.StartsWith(purpose ? "TRANSFER_PURPOSE_MISMATCH" : "TRANSFER_OWNER_MISMATCH", error.Message);
            Assert.Matches(two ? "第 [12] 行货主" : purpose ? "第 1 行用途" : "第 1 行货主", error.Message);
            await ManagedFailure("TRANSFER_NOT_FOUND", () => owner.ManagedOperationAsync(issue.OperationId));
            Assert.Equal(before, await LocalFootprint(f.H));
            Assert.Equal(allocated.Etag, (await owner.ReadManagedAsync(v.Id)).Etag);
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1010_B1_identity_mapping_is_approved_and_checked_before_writes_and_at_commit()
        {
            var hook = new StartWriteHook();
            await using var f = await LocalPurchase(false, hook);
            var target = await TargetAsync(f, "B1-MAP");
            async Task BeforeCreation(LocalCase c)
            {
                var rule = c.Rules.Rules.Values.Single();
                var link = Assert.IsType<TransferStockIdentityV1>(rule.Identity);
                var stock = link.StockOwner;
                var before = await LocalFootprint(f.H);
                foreach (var wrong in new[] { null, link with { StockOwner = null! },
                    link with { CatalogueOwner = link.CatalogueOwner with { Reference = link.CatalogueOwner.Reference with { Id = Guid.NewGuid() } } },
                    link with { StockOwner = stock with { Reference = stock.Reference with { Owner = "OTHER" } } },
                    link with { StockOwner = stock with { Reference = stock.Reference with { Id = "" } } },
                    link with { StockOwner = stock with { Reference = stock.Reference with { Version = "" } } },
                    link with { StockOwner = stock with { Reference = stock.Reference with { Digest = "" } } } })
                {
                    c.Rules.Rules[rule.Route.SourceRef.Id] = rule with { Identity = wrong };
                    var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => c.Service().CreateManagedAsync(c.Create));
                    Assert.StartsWith("TRANSFER_OWNER_MISMATCH", error.Message);
                    Assert.Contains("第 1 行货主", error.Message);
                }
                c.Rules.Rules[rule.Route.SourceRef.Id] = rule with { Identity = link with { StockPurpose = new("OTHER", "1") } };
                var purpose = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => c.Service().CreateManagedAsync(c.Create));
                Assert.StartsWith("TRANSFER_PURPOSE_MISMATCH", purpose.Message);
                Assert.Equal(before, await LocalFootprint(f.H));
                await ManagedFailure("TRANSFER_NOT_FOUND", () => c.Service().ManagedOperationAsync(c.Create.OperationId));
                c.Rules.Rules[rule.Route.SourceRef.Id] = rule;
            }
            var local = await LocalRequest(f, target, BeforeCreation);
            var v = local.Draft;
            var rule = local.Rules.Rules.Values.Single();
            var link = Assert.IsType<TransferStockIdentityV1>(v.Lines.Single().Identity);
            Assert.Equal(rule.Identity, link);
            Assert.NotEqual(link.CatalogueOwner.Reference.Version, link.StockOwner.Reference.Version);
            Assert.NotEqual(link.CataloguePurpose.Version, link.StockPurpose.Version);
            Assert.Equal(v.ContentDigest, v.Approval!.ContentDigest);
            // 同编号体系直接核身份。用同一比较入口覆盖客户、不同版本和 UUID 文本差异。
            var product = v.Lines.Single().Request.Product;
            var customer = new InventoryOwnerIdentityV1("CUSTOMER", product.Owner.Reference with
                { Owner = "Main.Erp.BusinessPartnerIdentity.v1" });
            var direct = product with { Owner = customer };
            var reference = new FulfilmentRefV1(customer.Reference.Owner, customer.Reference.Id.ToString("D").ToUpperInvariant(),
                "1", customer.Reference.Digest);
            var dimensions = (await BirthAsync(f, f.Roots[0])).Dimensions with
            {
                Owner = new("CUSTOMER", reference), OriginPurposeRef = new(product.OriginPurposeRef.Id.ToUpperInvariant(), "1")
            };
            TransferRequestOwnerV1.RequireStockIdentity(direct, null, dimensions, 1);
            var different = dimensions with { Owner = new("CUSTOMER", reference with { Id = Guid.NewGuid().ToString("D") }) };
            Assert.Contains("第 1 行货主", Assert.Throws<OrderPriceCorrectionException>(() =>
                TransferRequestOwnerV1.RequireStockIdentity(direct, null, different, 1)).Message);
            var owner = local.Service();
            var allocate = ManagedCommand(v, null, SelectRange(v, 0, 0, 4));
            var other = rule with { Identity = link with { CataloguePurpose = new(Guid.NewGuid().ToString("D"), "1") } };
            var before = await LocalFootprint(f.H);
            local.Rules.Rules[rule.Route.SourceRef.Id] = other;
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.DecideManagedAsync(v.Id, "ALLOCATE", allocate));
            Assert.Contains("第 1 行用途", error.Message);
            local.Rules.Rules[rule.Route.SourceRef.Id] = rule;
            hook.Before = command =>
            {
                if (command.CommandText.Contains("INSERT INTO cp6_transfer_request_v1.managed_versions", StringComparison.Ordinal))
                    local.Rules.Rules[rule.Route.SourceRef.Id] = other;
                return Task.CompletedTask;
            };
            await ManagedFailure("TRANSFER_SOURCE_CHANGED", () => owner.DecideManagedAsync(v.Id, "ALLOCATE", allocate));
            hook.Before = null;
            local.Rules.Rules[rule.Route.SourceRef.Id] = rule;
            Assert.Equal(before, await LocalFootprint(f.H));
            await ManagedFailure("TRANSFER_NOT_FOUND", () => owner.ManagedOperationAsync(allocate.OperationId));
            Assert.Equal("4.00000000", (await owner.DecideManagedAsync(v.Id, "ALLOCATE", allocate)).Request.Allocated);
        }

        // 只给隔离库的组授予权限。成员在取公共锁以前切换，撤组后直接表权限为零。
        private static async Task<string> LocalRole(Harness h)
        {
            var db = h.Db;
            await db.Database.OpenConnectionAsync();
            var suffix = Guid.NewGuid().ToString("N");
            var writer = "b1_group_" + suffix;
            var member = "b1_member_" + suffix;
            var posting = string.Join(",", StockProfileRegistryV1.PostingTables);
            // 角色名仅由本夹具生成的 UUID 构成，过账关系取产品固定目录。
            var grants = $"""
                CREATE ROLE {writer} NOLOGIN;
                CREATE ROLE {member} LOGIN;
                GRANT {writer} TO {member};
                DO $setup$
                DECLARE s text;
                BEGIN
                  FOR s IN SELECT nspname FROM pg_namespace WHERE nspname LIKE 'cp6_%' OR nspname='public' LOOP
                    EXECUTE format('GRANT USAGE ON SCHEMA %I TO {writer}',s);
                    EXECUTE format('GRANT SELECT, MAINTAIN ON ALL TABLES IN SCHEMA %I TO {writer}',s);
                    EXECUTE format('GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA %I TO {writer}',s);
                  END LOOP;
                END $setup$;
                GRANT USAGE ON SEQUENCE cp6_storage_core.rowversion_v1 TO {writer};
                GRANT UPDATE ON cp6_platform_admin_guard_v1.root, cp6_scope_authorization_v1.fences,
                    cp6_transfer_local_v1.budgets, cp6_transfer_local_v1.bindings,
                    cp6_main_owner_v1.pr_heads, cp6_main_owner_v1.pr_claims, cp6_main_owner_v1.pr_shares,
                    cp6_authentication_v1.identity_admission_revisions, cp6_capacity_v1.domains,
                    public."T_Stock", public."T_WmsSequence", public.wp1060_move_proofs, public.wp1059_simulated_rules TO {writer};
                GRANT INSERT ON {posting},cp6_transfer_request_v1.managed_versions,cp6_main_owner_v1.operations,
                    cp6_stock_return_v1.movement_sequences,cp6_operations_owner_v1.department_mappings,
                    public."T_Stock",public."T_StockTransaction",public."T_WmsSequence",
                    cp6_capacity_v1.operations,cp6_capacity_v1.shares,cp6_capacity_v1.used_ranges,
                    cp6_reservation_v1.entries,cp6_reservation_v1.outbox,cp6_reservation_v1.commands,
                    cp6_transfer_local_v1.bindings,cp6_transfer_local_v1.evidence_ids,
                    cp6_authentication_v1.identity_admission_revisions TO {writer};
                SET track_functions='all';
                SET ROLE {member}
                """;
            await db.Database.ExecuteSqlRawAsync(grants);
            Assert.True(await db.Database.SqlQuery<bool>($"""
                SELECT current_user={member} AND NOT rolsuper AND NOT rolbypassrls AS "Value"
                  FROM pg_roles WHERE rolname=current_user
                """).SingleAsync());
            return suffix;
        }

        private static async Task RevokeLocalRole(Harness h, string suffix)
        {
            var db = h.Db;
            var member = "b1_member_" + suffix;
            Assert.True(Guid.TryParseExact(suffix, "N", out _));
            var revoke = $"RESET ROLE; REVOKE b1_group_{suffix} FROM {member}; SET ROLE {member}";
            await db.Database.ExecuteSqlRawAsync(revoke);
            try
            {
                // 撤组会同时失去模式 USAGE。按 OID 判表权，另用真实访问核对拒绝码。
                Assert.False(await db.Database.SqlQueryRaw<bool>("""
                    SELECT has_table_privilege(current_user,c.oid,'SELECT')
                        OR has_table_privilege(current_user,c.oid,'INSERT') AS "Value"
                    FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
                    WHERE n.nspname='cp6_transfer_request_v1' AND c.relname='managed_versions'
                    """).SingleAsync());
                var denied = await Assert.ThrowsAsync<Npgsql.PostgresException>(() =>
                    db.Database.ExecuteSqlRawAsync("SELECT 1 FROM cp6_transfer_request_v1.managed_versions"));
                Assert.Equal("42501", denied.SqlState);
            }
            finally
            {
                await db.Database.ExecuteSqlRawAsync("RESET ROLE");
                await db.Database.CloseConnectionAsync();
            }
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1010_B1_twenty_claims_capacity_recovery_and_release_only_the_unmoved_ten()
        {
            var commit = new CommitFault();
            await using var f = await LocalPurchase(false, commit);
            var target = await TargetAsync(f, "B1-B");
            var local = await LocalRequest(f, target);
            var h = f.H;
            var owner = local.Service();
            var (allocated, stage) = await AllocateLocal(local, SelectRange(local.Draft, 0, 0, 20));
            var birth = await BirthAsync(f, f.Roots[0]);
            var claims = await ClaimsAsync(f, two: true);
            var approval = TransferRequestOwnerV1.MoveApproval(allocated, stage);
            var uses = claims.Inputs.Select(input => (input.ClaimId == claims.A.Claim ? claims.A : claims.B).Source.Sign(input with
            {
                ExecutionIdentity = approval, SourceDecisionRef = approval
            })).ToArray();
            claims = claims with { Inputs = uses };
            var row = new MoveRow(birth, birth.Places.Single(), target, [new(f.Roots[0], "0", "20")], Retained(claims));
            var plan = await MovePlanAsync(f, [row], claims);
            TransferManagedViewV1 prepared = null!;
            async Task StageMove(ManagedSource source, StockPostingAuthorityV1 issued)
            {
                var evidence = Evidence(local, allocated, stage, source, issued, uses);
                var issuer = local.Issuer;
                foreach (var wrong in new[] { approval with { Owner = "MES_MAT" }, approval with { Id = "" },
                    approval with { Version = "" }, approval with { Digest = "" }, null })
                {
                    issuer.Current = evidence with { Approval = wrong! };
                    await ManagedFailure("TRANSFER_INSTRUCTION_MISMATCH", () => owner.DecideManagedAsync(allocated.Id,
                        "ISSUE", ManagedCommand(allocated, stage.Id)));
                }
                issuer.Current = evidence with { Uses = [uses[0]] };
                await ManagedFailure("USE_GROUP_INCOMPLETE", () => owner.DecideManagedAsync(allocated.Id,
                    "ISSUE", ManagedCommand(allocated, stage.Id)));
                issuer.Current = evidence;
                var signed = await IssueLocal(local, allocated, stage);
                var prepare = PrepareCommand(signed);
                var count = await Entries();
                var last = claims.B.Source.Facts[uses[1].UseRequestKey];
                claims.B.Source.Facts[uses[1].UseRequestKey] = last with { State = "EXECUTION_UNKNOWN" };
                await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.DecideManagedAsync(signed.Id, "PREPARE", prepare));
                Assert.Equal(count, await Entries());
                claims.B.Source.Facts[uses[1].UseRequestKey] = last;
                prepared = (await owner.DecideManagedAsync(signed.Id, "PREPARE", prepare)).Request;
                Assert.Equal("PREPARED", prepared.Stages.Single().State);
                Assert.Equal(2, prepared.Stages.Single().Move!.Uses.Length);
            }
            Task<int> Entries() => h.Db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_reservation_v1.entries WHERE tenant_id={h.Tenant}
                """).SingleAsync();
            var move = await PrepareMoveAsync(f, plan, claims, metered: true, transfer: StageMove);
            local.Issuer.Current = local.Issuer.Current! with { Source = move.Source };
            var execute = ExecuteCommand(prepared);
            await ManagedFailure("TRANSFER_ORIGINAL_OPERATION_REQUIRED", () => owner.DecideManagedAsync(allocated.Id,
                "EXECUTE", execute with { OperationId = Guid.NewGuid() }));
            await ManagedFailure("TRANSFER_STAGE_UNKNOWN", () => owner.DecideManagedAsync(allocated.Id,
                "STOP", ManagedCommand(prepared)));
            var before = await FootprintAsync(h);
            await using var peer = server.ContextForDatabase(h.Db.Database.GetDbConnection().Database,
                new TenantContext { CurrentTenantId = h.Tenant });
            await peer.Database.OpenConnectionAsync();
            var delayed = local.Service(h with { Db = peer });
            f.Commit.Enabled = true;
            commit.Armed = true;
            var posting = owner.DecideManagedAsync(allocated.Id, "EXECUTE", execute);
            Task<TransferManagedResultV1> racing;
            try
            {
                if (await Task.WhenAny(posting, f.Commit.Staged.Task) == posting) await posting;
                await f.Commit.Staged.Task.WaitAsync(TimeSpan.FromSeconds(30));
                Assert.False(await peer.Database.SqlQuery<bool>($"""
                    SELECT EXISTS(SELECT FROM cp6_transfer_request_v1.managed_versions
                        WHERE tenant_id={h.Tenant} AND operation_id={execute.OperationId}) AS "Value"
                    """).SingleAsync());
                racing = delayed.DecideManagedAsync(allocated.Id, "EXECUTE", execute with { OperationId = Guid.NewGuid() });
                Assert.False(racing.IsCompleted);
            }
            finally { f.Commit.Release.TrySetResult(); }
            await ManagedFailure("OPERATIONS_OUTCOME_UNKNOWN", () => posting);
            await ManagedFailure("TRANSFER_REQUEST_CHANGED", () => racing);
            await RevokeTransferAction(h, "wms-transfer-request", "managed-execute");
            await RevokeTransferAction(h, "wms-stock", "edit");
            var original = await owner.ManagedOperationAsync(execute.OperationId);
            Assert.Equal(TransferJson(original), TransferJson(await owner.DecideManagedAsync(allocated.Id, "EXECUTE", execute)));
            var current = original.Request;
            Assert.Equal("20.00000000", current.Completed);
            var completed = Assert.Single(current.Stages);
            Assert.Equal("COMPLETED", completed.State);
            Assert.Equal("POSTED", completed.Move!.Posting);
            Assert.Equal(2, completed.Move.Movements.Length);
            var terminal = Guid.Parse(completed.Move.Receipt!.Id);
            var message = await h.Db.Database.SqlQuery<Guid>($"""
                SELECT event_id AS "Value" FROM cp6_stock_posting_v1.outbox WHERE tenant_id={h.Tenant}
                  AND terminal_id={terminal} AND event_type='STOCK_QUANTITY_POSTED'
                """).SingleAsync();
            Assert.Null((await owner.ReadManagedAsync(current.Id)).Planning);
            var acknowledgement = new TransferPlanningReceiptV1(h.Tenant, current.Deployment, current.Id, completed.Id,
                message, completed.Move.Receipt, completed.Move.ReceiptDigest!, "RECEIVED");
            // 模拟下游签发已收原件，使用独立提交的主日志。没有伪造应用或触发重过账。
            await using (var receipt = await h.Db.Database.BeginTransactionAsync())
            {
                await new MainOwnerOperationJournalV1(h.Db).Store("Main.Plan.Transfer.v1", "Main.Plan.Transfer.received.v1",
                    message, h.User, MainOwnerOperationJournalV1.Encode(acknowledgement), acknowledgement,
                    [completed.Id, terminal], new { acknowledgement.State }, default);
                await receipt.CommitAsync();
            }
            var received = await owner.ReadManagedAsync(current.Id);
            Assert.Equal(acknowledgement, Assert.Single(received.Planning!));
            Assert.Equal("POSTED", received.Stages.Single().Move!.Posting);
            Assert.Equal(TransferJson(original), TransferJson(await owner.ManagedOperationAsync(execute.OperationId)));
            Assert.NotEqual(before, await FootprintAsync(h));
            Assert.Equal(2, await h.Db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_reservation_v1.entries WHERE tenant_id={h.Tenant} AND step='outcome'
                """).SingleAsync());
            Assert.Equal((80m, 0m), await TransferCostBalance(h, "RMA-Q", birth.LotCode));
            Assert.Equal((20m, 20m), await TransferCostBalance(h, "B1-B", birth.LotCode));
            // 先让同来源第二版扩至 40，首版已完成的 20 和未停的 10 仍占用，只有新增 10 可用。
            var firstLine = local.Create.Lines.Single();
            var route = firstLine.Route with { SourceRef = firstLine.Route.SourceRef with { Version = "2", Digest = new string('b', 64) } };
            var id = route.SourceRef.Id;
            local.Rules.Rules[id] = local.Rules.Rules[id] with { Route = route, PreviousVersion = "1", Quantity = "40.00000000" };
            var additional = firstLine with { Request = firstLine.Request with { InputQuantity = "10.00000000" },
                Route = route with { RootFrom = "30.00000000", DemandFrom = "110.00000000" } };
            await owner.CreateManagedAsync(local.Create with { OperationId = Guid.NewGuid(), DraftKey = "扩版新增", Lines = [additional] });
            var stopped = (await owner.DecideManagedAsync(current.Id, "STOP", ManagedCommand(current))).Request;
            Assert.Equal(("CLOSED", "20.00000000"), (stopped.State, stopped.Completed));
            Assert.Equal("2", stopped.Lines.Single().Request.DemandRef.Version);
            Assert.Equal(TransferJson(original), TransferJson(await owner.ManagedOperationAsync(execute.OperationId)));
            var fresh = local.Create with { OperationId = Guid.NewGuid(), DraftKey = "同源原范围" };
            fresh = fresh with { Lines = [firstLine with { Route = route }] };
            await ManagedFailure("SOURCE_BUDGET_CONFLICT", () => owner.CreateManagedAsync(fresh));
            var line = fresh.Lines.Single();
            var tail = line with { Request = line.Request with { InputQuantity = "10.00000000" },
                Route = line.Route with { RootFrom = "20.00000000", DemandFrom = "100.00000000" } };
            var next = await owner.CreateManagedAsync(fresh with { Lines = [tail] });
            Assert.Equal("10.00000000", next.Request.Lines.Single().Request.BaseQuantity);
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1010_B1_applied_quality_and_adjacent_pieces_roll_back_with_the_request_journal()
        {
            var hook = new StartWriteHook();
            var m = Assert.Single(await PrepareQualityMoves(false, false, [hook], expiredCommercial: true,
                database: await LocalDatabase()));
            await using var f = m.Fixture;
            var target = await TargetAsync(f, "B1-Q");
            var local = await LocalRequest(f, target);
            var v = local.Draft;
            var owner = local.Service();
            await ManagedFailure("TRANSFER_REQUEST_RANGE_UNAVAILABLE", () => owner.DecideManagedAsync(v.Id, "ALLOCATE",
                ManagedCommand(v, null, SelectRange(v, 0, 0, 8), SelectRange(v, 0, 7, 3))));
            var (allocated, stage) = await AllocateLocal(local, SelectRange(v, 0, 0, 4), SelectRange(v, 0, 4, 6));
            var plan = await MovePlanAsync(f, [m.Row(target, "0", "4"), m.Row(target, "4", "10")],
                instruction: TransferRequestOwnerV1.MoveApproval(allocated, stage));
            var move = await PrepareMoveAsync(f, plan, inspection: m.Leaf.Author);
            local.Issuer.Current = Evidence(local, allocated, stage, move.Source, move.Plan, []);
            var signed = await IssueLocal(local, allocated, stage);
            var prepared = (await owner.DecideManagedAsync(v.Id, "PREPARE", PrepareCommand(signed))).Request;
            var operation = ExecuteCommand(prepared);
            var before = await FootprintAsync(f.H);
            var store = new IqcDispositionStoreV1(f.H.Db, ScopeEnvironment);
            var uses = (await store.Uses(m.Leaf.Task.Id, default)).Length;
            hook.Before = sql =>
            {
                if (sql.CommandText.Contains("INSERT INTO cp6_transfer_request_v1.managed_versions", StringComparison.Ordinal))
                    throw new InvalidOperationException("模拟移动后的调拨写入失败");
                return Task.CompletedTask;
            };
            Assert.Equal("模拟移动后的调拨写入失败", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
                owner.DecideManagedAsync(v.Id, "EXECUTE", operation))).Message);
            hook.Before = null;
            Assert.Equal(before, await FootprintAsync(f.H));
            Assert.Equal(uses, (await store.Uses(m.Leaf.Task.Id, default)).Length);
            var done = await owner.DecideManagedAsync(v.Id, "EXECUTE", operation);
            Assert.Equal("10.00000000", done.Request.Completed);
            Assert.Equal(uses + 1, (await store.Uses(m.Leaf.Task.Id, default)).Length);
            Assert.Equal(4, done.Request.Stages.Single().Move!.Movements.Length);
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1010_B1_serial_half_is_rejected_before_signing()
        {
            await using var f = await MovePurchases("NONE", true, "1", database: await LocalDatabase());
            var target = await TargetAsync(f, "SERIAL-B1");
            var local = await LocalRequest(f, target);
            var selection = SelectRange(local.Draft, 0, 0, 1) with { Quantity = "0.50000000" };
            var (allocated, stage) = await AllocateLocal(local, selection);
            var birth = await BirthAsync(f, f.Roots[0]);
            Assert.NotNull(birth.Dimensions.SerialRef);
            var plan = await MovePlanAsync(f, [new(birth, birth.Places.Single(), target, [new(f.Roots[0], "0", "0.5")])],
                instruction: TransferRequestOwnerV1.MoveApproval(allocated, stage));
            var move = await PrepareMoveAsync(f, plan);
            local.Issuer.Current = Evidence(local, allocated, stage, move.Source, move.Plan, []);
            var before = await FootprintAsync(f.H);
            await ManagedFailure("SOURCE_BINDING_MISMATCH", () =>
                local.Service().DecideManagedAsync(allocated.Id, "ISSUE", ManagedCommand(allocated, stage.Id)));
            Assert.Equal(before, await FootprintAsync(f.H));
            Assert.Equal(allocated.Etag, (await local.Service().ReadManagedAsync(allocated.Id)).Etag);
        }

        [TenantManagementPostgresTheory]
        [InlineData("40001")]
        [InlineData("40P01")]
        [InlineData("OVER")]
        public async Task WP1010_B1_two_roots_are_one_stock_operation_and_one_allowance_budget(string fault)
        {
            var hook = new StartWriteHook();
            var probe = new ManagedAccessProbe();
            await using var f = await LocalPurchase(true, hook, probe);
            var target = await TargetAsync(f, "B1-C");
            var local = await LocalRequest(f, target);
            var owner = local.Service();
            var v = local.Draft;
            var (allocated, stage) = await AllocateLocal(local, SelectRange(v, 0, 0, 4), SelectRange(v, 1, 0, 7));
            var rows = new List<MoveRow>();
            foreach (var p in stage.Lines)
            {
                var birth = await BirthAsync(f, p.RootId);
                rows.Add(new(birth, birth.Places.Single(), target, [new(p.RootId, "0", p.RootTo)]));
            }
            var approval = TransferRequestOwnerV1.MoveApproval(allocated, stage);
            var plan = await MovePlanAsync(f, [.. rows], instruction: approval, sharedTen: fault == "OVER");
            var move = await PrepareMoveAsync(f, plan);
            var issuer = local.Issuer;
            var valid = Evidence(local, allocated, stage, move.Source, move.Plan, []);
            if (fault == "40001")
            {
                issuer.Current = valid;
                var first = move.Plan.Lines[0];
                foreach (var changed in new[] { first with { OwnerCode = "OTHER" },
                    first with { Dimensions = first.Dimensions with { Owner = first.Dimensions.Owner with { Kind = "CUSTOMER" } } },
                    first with { Dimensions = first.Dimensions with { OriginPurposeRef = new("OTHER", "1") } } })
                {
                    move.Source.Quantity.Plans[plan.Intent.Id] = move.Plan with { Lines = [changed, move.Plan.Lines[1]] };
                    await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                        owner.DecideManagedAsync(v.Id, "ISSUE", ManagedCommand(allocated, stage.Id)));
                    Assert.Equal(allocated.Etag, (await owner.ReadManagedAsync(v.Id)).Etag);
                }
                move.Source.Quantity.Plans[plan.Intent.Id] = move.Plan;
            }
            var role = fault == "40P01" ? await LocalRole(f.H) : null;
            if (role != null) probe.Path = "ISSUE";
            foreach (var foreign in new[] { valid.Order with { Tenant = Guid.NewGuid() },
                valid.Order with { Deployment = valid.Order.Deployment with { EnvironmentId = Guid.NewGuid() } } })
            {
                issuer.Current = valid with { Order = foreign };
                await ManagedFailure("TRANSFER_NOT_FOUND", () => owner.DecideManagedAsync(v.Id,
                    "ISSUE", ManagedCommand(allocated, stage.Id)));
            }
            foreach (var invalid in new[] { valid.Order with { Segments = [stage.Lines[0].SegmentId] }, valid.Order with { Version = "2" },
                valid.Order with { ContentDigest = new string('0', 64) }, valid.Order with { ApprovalId = Guid.NewGuid() } })
            {
                issuer.Current = valid with { Order = invalid };
                await ManagedFailure("TRANSFER_INSTRUCTION_MISMATCH", () => owner.DecideManagedAsync(v.Id,
                    "ISSUE", ManagedCommand(allocated, stage.Id)));
            }
            issuer.Current = valid;
            var authorized = move.Plan.Lines[0];
            var foreignOwner = authorized.Dimensions.Owner with
                { Reference = authorized.Dimensions.Owner.Reference with { Id = Guid.NewGuid().ToString("D") } };
            move.Source.Quantity.Plans[plan.Intent.Id] = move.Plan with { Lines = [
                authorized with { Dimensions = authorized.Dimensions with { Owner = foreignOwner } }, move.Plan.Lines[1]] };
            var mismatch = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.DecideManagedAsync(v.Id,
                "ISSUE", ManagedCommand(allocated, stage.Id)));
            var index = Array.FindIndex(v.Lines, l => l.Route.Origin.RootId == stage.Lines[0].RootId);
            Assert.StartsWith("TRANSFER_OWNER_MISMATCH", mismatch.Message);
            Assert.Contains($"第 {index + 1} 行货主", mismatch.Message);
            move.Source.Quantity.Plans[plan.Intent.Id] = move.Plan;
            var signed = await IssueLocal(local, allocated, stage);
            if (role != null) probe.Path = "PREPARE";
            if (role != null)
            {
                hook.Before = command =>
                {
                    if (command.CommandText.Contains("INSERT INTO cp6_transfer_request_v1.managed_versions", StringComparison.Ordinal))
                        move.Source.Quantity.Plans[plan.Intent.Id] = move.Plan with
                            { Lines = [authorized with { Ceiling = "20" }, move.Plan.Lines[1]] };
                    return Task.CompletedTask;
                };
                await ManagedFailure("TRANSFER_INSTRUCTION_CONFLICT",
                    () => owner.DecideManagedAsync(v.Id, "PREPARE", PrepareCommand(signed)));
                hook.Before = null;
                move.Source.Quantity.Plans[plan.Intent.Id] = move.Plan;
                Assert.Equal(signed.Etag, (await owner.ReadManagedAsync(v.Id)).Etag);
            }
            if (fault == "40001")
            {
                var place = f.H.Db.Locations.Where(l => l.Id == target.Location);
                await place.ExecuteUpdateAsync(set => set.SetProperty(l => l.CapacityQty, 1m));
                await ManagedFailure("STOCK_LOCATION_CAPACITY_EXCEEDED",
                    () => owner.DecideManagedAsync(v.Id, "PREPARE", PrepareCommand(signed)));
                Assert.Equal(signed.Etag, (await owner.ReadManagedAsync(v.Id)).Etag);
                await place.ExecuteUpdateAsync(set => set.SetProperty(l => l.CapacityQty, 0m));
            }
            var prepared = (await owner.DecideManagedAsync(v.Id, "PREPARE", PrepareCommand(signed))).Request;
            if (role != null) probe.Path = "EXECUTE";
            var execute = ExecuteCommand(prepared);
            var before = await FootprintAsync(f.H);
            Task<TransferManagedResultV1> Post() => owner.DecideManagedAsync(v.Id, "EXECUTE", execute);
            if (fault == "OVER")
            {
                await ManagedFailure("SOURCE_ALLOWANCE_EXHAUSTED", () => Post());
                Assert.Equal(before, await FootprintAsync(f.H));
                Assert.Equal(prepared.Etag, (await owner.ReadManagedAsync(v.Id)).Etag);
                return;
            }
            var writes = 0;
            hook.Before = command =>
            {
                if (command.CommandText.Contains(TransferCostPoolWrite, StringComparison.Ordinal) && ++writes == 4)
                    throw new InvalidOperationException("模拟第二根末腿失败");
                return Task.CompletedTask;
            };
            Assert.Equal("模拟第二根末腿失败", (await Assert.ThrowsAsync<InvalidOperationException>(Post)).Message);
            hook.Before = null;
            Assert.Equal(before, await FootprintAsync(f.H));
            Assert.Equal(prepared.Etag, (await owner.ReadManagedAsync(v.Id)).Etag);
            await ManagedFailure("TRANSFER_NOT_FOUND", () => owner.ManagedOperationAsync(execute.OperationId));
            var attempts = new HashSet<Guid>();
            move.Source.Release.Before = async (db, phase) =>
            {
                if (phase != StockMovePhaseV1.Final) return;
                attempts.Add(db.Database.CurrentTransaction!.TransactionId);
                if (attempts.Count == 1)
                    await db.Database.ExecuteSqlRawAsync(fault == "40001"
                        ? "DO $$ BEGIN RAISE serialization_failure; END $$"
                        : "DO $$ BEGIN RAISE deadlock_detected; END $$");
            };
            var posted = await Post();
            Assert.Equal(2, attempts.Count);
            Assert.Equal("11.00000000", posted.Request.Completed);
            Assert.Equal(4, posted.Request.Stages.Single().Move!.Movements.Distinct().Count());
            if (role != null) probe.Path = "RECOVER";
            Assert.Equal(TransferJson(posted), TransferJson(await Post()));
            if (role != null)
            {
                await owner.ManagedOperationAsync(execute.OperationId);
                probe.Path = "STOP";
                await owner.DecideManagedAsync(v.Id, "STOP", ManagedCommand(posted.Request));
                probe.Path = null;
                foreach (var row in probe.Observations.Distinct()) output.WriteLine(row);
                await RevokeLocalRole(f.H, role);
            }
        }
    }
}
