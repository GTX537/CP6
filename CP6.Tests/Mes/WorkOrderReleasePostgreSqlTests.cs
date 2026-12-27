using System.Data;
using System.Data.Common;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Entity.DomainModels.Mes;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Mes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Wp0804_created_root_holds_original_reservation_and_rechecks_withdrawal()
    {
        var database = await server.CreateIsolatedDatabaseAsync();
        var trace = new WorkOrderAdmissionTrace();
        await using var h = await SeedForDatabase(database, [trace]);
        var fixture = await SignedReservationSource(h);
        var intent = await RegisterIntake(h, fixture);
        var reservation = await ReserveIntake(h, fixture, intent);
        var workOrders = IntakeOwner(h, fixture);
        var context = await workOrders.CreationContextAsync();
        var workOrder = await workOrders.CreateFromIntentAsync(
            new(intent, reservation.Reservation!, context.AuthorityVersion, null), default);
        var reservations = Reservations(h, fixture);
        await using var otherDb = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = h.Tenant });
        var peer = h with { Db = otherDb };

        await using (var transaction = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            var lease = await ScopeFence(h).AcquireAsync();
            await transaction.CreateSavepointAsync("before_local_decision");
            var local = Guid.NewGuid();
            await new MainOwnerOperationJournalV1(h.Db).Store("SIMULATED-WP08-04-LOCAL", "SIMULATED-WP08-04-LOCAL", local,
                h.User, MainOwnerOperationJournalV1.Encode(intent), reservation, [intent.ReservedRoot], new { action = "test-local-decision" }, default);
            Assert.Equal("RESOURCE_COMMITTED_SOURCE_REQUIRED", await Denied(
                () => reservations.HoldCreatedForAdmissionAsync(h.Db, lease, reservation, default), 412));
            await transaction.RollbackToSavepointAsync("before_local_decision");

            await transaction.CreateSavepointAsync("before_release_admission");
            var before = trace.IntentLocks;
            var held = await reservations.HoldCreatedForAdmissionAsync(h.Db, lease, reservation, default);
            Assert.Equal(reservation.Reservation, (await held.ConfirmAsync(default)).Reference);
            Assert.Equal(before + 1, trace.IntentLocks);
            await transaction.RollbackToSavepointAsync("before_release_admission");
            held = await reservations.HoldCreatedForAdmissionAsync(h.Db, lease, reservation, default);
            Assert.Equal(reservation.Reservation, (await held.ConfirmAsync(default)).Reference);
            Assert.Equal(before + 2, trace.IntentLocks);
            Assert.Equal("EXECUTION_INTENT_NOT_PENDING", await Denied(
                () => reservations.HoldForAdmissionAsync(h.Db, lease, reservation, default), 409));
            await transaction.CommitAsync();
        }

        Task withdrawal;
        await using (var transaction = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            var lease = await ScopeFence(h).AcquireAsync();
            var held = await reservations.HoldCreatedForAdmissionAsync(h.Db, lease, reservation, default);
            withdrawal = PermitOwner(peer, fixture.Files, fixture.Clock).Command(
                new(Guid.NewGuid(), fixture.Scope.DispatchId, 3, "SUSPEND", "验证下达不能采用已暂停许可"), default);
            try
            {
                await WaitForWorkOrderSourceBlock(h.Db, withdrawal);
                Assert.Equal(reservation.Reservation, (await held.ConfirmAsync(default)).Reference);
            }
            finally { await transaction.CommitAsync(); }
        }
        await withdrawal;
        await using (var transaction = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            var lease = await ScopeFence(h).AcquireAsync();
            Assert.Equal("REL_SUSPENDED", await Denied(
                () => reservations.HoldCreatedForAdmissionAsync(h.Db, lease, reservation, default), 409));
        }

        Assert.Equal(workOrder, (await workOrders.FindByIntentAsync(intent, default)).Receipt);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0804b_bom_and_routing_matches_do_not_authorize_intake_without_signed_rel()
    {
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync(), [new ReleasePlans()]);
        await h.Db.Database.OpenConnectionAsync();
        var (source, revision) = await InternalFreezeSource(h, true, singleOutput: true);
        var operation = Assert.Single(source.Command.Operations!);
        var route = await Routings(h).ReadAsync(operation.Routing.Id);
        var site = route.Body.SiteRef!;
        Assert.Equal(operation.Routing, route.Reference);
        Assert.Equal(operation.OccurrenceId, Assert.Single(route.Body.Operations).OccurrenceId);
        var (bom, rules) = await PrepareReleaseMatches(h, revision, route);
        // 材料批准和配置目录绑定编制时的修订。送审版只改目标，沿用准确组成、配置和工序。
        var revisions = new EngineeringRevisionOwnerV1(h.Db, OutputAuthority(h), Documents(h, source.Files), Specifications(h, source.Files));
        await revisions.CommandAsync(PatchRevision(revision, new EngineeringDraftPatchV1 { Op = "SET_GOAL", Goal = "试制许可核对" }));
        var candidate = await revisions.ReadAsync(revision.Reference.Id, null);
        Assert.Equal(revision.Draft.Configuration!.Reference, candidate.Draft.Configuration!.Reference);
        Assert.Equal(revision.Draft.Components, candidate.Draft.Components);
        var check = source.Command with { Revision = candidate.Reference, Candidate = candidate.CandidateRef, ExpectedEtag = candidate.Etag };
        var prepared = await BaselineSetup(h, source: source with
        {
            Command = check,
            ConfirmAfterGrants = async () => { await source.ConfirmAfterGrants!(); return check; }
        }, beforeCheck: async () =>
        {
            await EngineeringAction(h, "plm-engineering-baseline", "release-request");
            foreach (var resource in new[] { ReleaseUsePolicy.Resource, OperationsOwnerV1.Mes })
            {
                await EngineeringAction(h, resource, "query");
                await EngineeringAction(h, resource, resource == OperationsOwnerV1.Mes ? "add" : "reserve");
                h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = resource, ScopeType = 5 });
                await h.Db.SaveChangesAsync();
                h.Db.ChangeTracker.Clear();
            }
        });
        var baselines = Baselines(h, source.Files);
        var frozen = await baselines.FreezeAsync(prepared.Command);
        var current = await baselines.ReadAsync(frozen.Baseline.Id, requireOutputs: true);
        Assert.Equal(("CURRENT", "PASS"), (current.SourceStatus, current.Original.Check.State));
        Assert.Equal(frozen.TechnicalManifestDigest, current.Original.Manifest.Digest);
        Assert.Equal(bom.Body.ProductRef, current.Original.Revision.Draft.ProductRef);
        Assert.Equal(bom.Body.MaterialScope!.Rule, current.Original.Revision.Draft.Configuration!.Input.RuleRef);
        Assert.Equal(bom.Body.MaterialScope.Options, current.Original.Revision.Draft.Configuration.Input.Options);
        Assert.Equal(site, bom.Body.SiteRef);
        Assert.Equal(revision.Reference, bom.Body.RevisionOrigin);
        Assert.Equal(operation.Routing, bom.Body.RoutingRef);
        var pinned = Assert.Single(current.Original.Check.Command.Operations!);
        Assert.Equal((operation.Routing, operation.OccurrenceId), (pinned.Routing, pinned.OccurrenceId));
        var technicalBom = Assert.Single(revision.Draft.Components, c => c.Kind == "MBOM").SourceRef!;
        Assert.Contains(current.Original.Check.Sources, p => p.Reference == technicalBom && p.NativeSchema == "cp6_engineering_bom_v1");
        Assert.Contains(current.Original.Check.Sources, p => p.Reference == route.Reference && p.NativeSchema == "cp6_engineering_routing_v1");

        var cfg = Substitutions(h, out var cfgAuthority);
        var permits = PermitOwner(h, source.Files, TimeProvider.System);
        var workOrders = new WorkOrderService(h.Db, new MesSequenceService(h.Db), new NoOpWmsBridgeHook(),
            ReleaseAuthority(h, includeWorkOrder: true), ScopeFence(h), new("DEMO"),
            new(h.Db, ReleaseAuthority(h), ScopeFence(h), ExecutionOwner(h), permits),
            intakeBaselines: baselines, intakeConfigurations: cfg);
        var creation = await workOrders.CreationContextAsync();
        foreach (var rule in rules)
        {
            var row = Assert.Single(bom.Body.Occurrences, r => r.OccurrenceId == rule.Required.OccurrenceId);
            var component = row.RoutingOccurrenceId.HasValue ? "ROU" : "BOM";
            if (component == "ROU") Assert.Equal(pinned.OccurrenceId, row.RoutingOccurrenceId);
            var dispatch = await baselines.RequestReleaseAsync(new(Guid.NewGuid(), frozen.Baseline,
                frozen.TechnicalManifestDigest, "TRIAL", [site]));
            var intent = (await workOrders.ExecutionIntents.RegisterAsync(ExecutionBytes(new("B3-" + component,
                new(h.Tenant, h.User, ScopeEnvironment, "DEMO"), dispatch.OperationId, dispatch.DispatchDigest,
                frozen.Baseline, frozen.TechnicalManifestDigest, site, "TRIAL", "0", "2", "件")), default)).Original!.Identity;
            var query = new SubstitutionResolveV1(Guid.NewGuid(), bom.Body.MaterialScope.Rule, rule.Required, site,
                rule.Scope.Customer, rule.Scope.Options, "MANUFACTURE", DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),
                row.Quantity!, [new(rule.Provided[0], "1")]);
            var match = await cfg.ResolveAsync(query);
            var result = Assert.IsType<SubstitutionResolutionV1>(match.Resolution);
            Assert.Equal("MATCH", result.Status);
            Assert.Equal(rule.Id, result.SelectedRuleId);
            Assert.Contains("REL", result.FurtherChecks);
            Assert.Equal(bom.Reference, Assert.Single(result.Candidates).BasisBom);
            Assert.Equal(rule.BasisApproval, Assert.Single(result.Candidates).BasisApproval);
            // 用 WO 采用配置原件的同一个入口，按冻结选项、现场和本行数量复核当前 MATCH。
            var adopted = await cfgAuthority.ExecuteAsync(OperationsOwnerV1.Mes, "query", false, async (access, token) =>
            {
                var cut = new EngineeringSourceCutV1(h.Db, await new ConfigurationSubstitutionStoreV1(h.Db).Snapshot(token));
                var options = current.Original.Revision.Draft.Configuration.Input;
                return await cfg.AdoptResolution(access, cut, match.OperationId, options.RuleRef!,
                    new(bom.Reference, row.OccurrenceId, new(row.ItemRef!, row.UnitRef!)), site, options.Options, row.Quantity!, token);
            }, default);
            Assert.Equal("MATCH", adopted.Status);
            Assert.Equal(rule.Id, adopted.SelectedRuleId);
            var unsigned = await permits.Read(dispatch.OperationId, null, default);
            Assert.Null(unsigned.Snapshot);
            Assert.Null(unsigned.Authorization);
            Assert.Equal(0, await h.Db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_main_owner_v1.release_use_versions
                WHERE tenant_id={h.Tenant} AND dispatch_id={dispatch.OperationId}
                """).SingleAsync());
            // 未签的委托没有可取得的预约。用格式合法的未签发引用，必须命中许可门。
            var input = new WorkOrderIntakeCommandV1(intent, new(Guid.NewGuid(), 1, intent.RequestDigest),
                creation.AuthorityVersion, null);
            var withMatch = input with { Substitutions = [new(row.OccurrenceId, match.OperationId)] };
            Assert.Equal("REL_USE_AUTHORIZATION_REQUIRED", await Denied(() => workOrders.CreateFromIntentAsync(withMatch, default), 409));
            Assert.Equal("REL_USE_AUTHORIZATION_REQUIRED", await Denied(() => workOrders.CreateFromIntentAsync(input, default), 409));
            Assert.Equal("PENDING", (await workOrders.FindByIntentAsync(intent, default)).State);
            var counts = await h.Db.Database.SqlQueryRaw<string>("""
                SELECT concat_ws('/', (SELECT count(*) FROM public."T_WorkOrder"),
                    (SELECT count(*) FROM cp6_main_owner_v1.operations WHERE owner='Main.Mes.WorkOrderSnapshot.v1'),
                    (SELECT count(*) FROM cp6_main_owner_v1.operations WHERE owner IN
                        ('Main.Mes.WorkOrderIntake.v1','Main.Mes.ExecutionIntent.Created.v1')),
                    (SELECT count(*) FROM cp6_main_owner_v1.operations WHERE owner LIKE 'Main.Mes.WorkOrderRelease.%'),
                    (SELECT count(*) FROM cp6_mes_work_order_release_v1.handoffs),
                    (SELECT count(*) FROM public."T_ProductionResult")) AS "Value"
                """).SingleAsync();
            Assert.Equal("0/0/0/0/0/0", counts);
            output.WriteLine($"{component} 解析={match.OperationId:D} 规则={rule.Id:D} 发生项={row.OccurrenceId:D} 状态={adopted.Status} " +
                $"材料清单={bom.Reference.Id:D} 制造清单={technicalBom.Id:D} 工艺={route.Reference.Id:D} 工序={operation.OccurrenceId:D} " +
                $"委托={dispatch.OperationId:D} REL版本数=0 根={intent.ReservedRoot:D} REL_USE_AUTHORIZATION_REQUIRED " +
                $"工单/快照/建单回执与绑定/下达与控制/通知/实绩={counts}");
        }
    }

    private static async Task<(EngineeringBomSnapshotV1 Bom, SubstitutionRuleV1[] Rules)>
        PrepareReleaseMatches(Harness h, EngineeringRevisionSnapshotV1 revision, EngineeringRoutingSnapshotV1 route)
    {
        await EngineeringAction(h, "erp-product", "query");
        await EngineeringAction(h, "erp-product", "edit");
        await EngineeringAction(h, "erp-product", "confirm-engineering");
        if (!await h.Db.Sys_RoleDataScopes.AnyAsync(r => r.RoleId == 72 && r.ResourceKey == "product"))
        {
            h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = "product", ScopeType = 5 });
            await h.Db.SaveChangesAsync();
            h.Db.ChangeTracker.Clear();
        }
        await GrantBusinessPartnerIdentity(h);
        var customer = await Partners(h).ReadAsync(await SeedIdentityPartner(h));
        var site = route.Body.SiteRef!;
        var product = await Engineering(h).ReadAsync(revision.Draft.ProductRef!.Id, null);
        var mapping = await MappingCandidate(h, product, "B3");
        var draft = await MakeMapping(h, mapping with { SiteRef = site });
        var confirmed = await EngineeringMappings(h).CommandAsync(MappingAction(draft, "CONFIRM"));
        var map = await EngineeringMappings(h).ReadAsync(confirmed.ObjectId, confirmed.Version);
        var unit = await MakeUnit(Units(h), BaseUnit("克", "MASS", 0));
        var required = await BoundMaterial(h, unit, "B3REQ");
        var supplied = await BoundMaterial(h, unit, "B3SUB");
        var config = revision.Draft.Configuration!.Input;
        var scope = new BomMaterialScopeV1(config.RuleRef!, map.Reference, mapping.BusinessRef!, "B1",
            customer.Source.GetProperty("bpCd").GetString()!, "2020-01-01T00:00:00Z", "2099-01-01T00:00:00Z", config.Options);
        var create = BomCreate(revision);
        var row = Assert.Single(create.Body.Occurrences) with
        {
            ItemRef = required, UnitRef = unit.Reference, RequiredOptions = config.Options,
            SubstitutionRequirement = "试制物料替代", Provided = [new(supplied, "1", unit.Reference, null, "", "试制工序用料")]
        };
        var routed = row with { OccurrenceId = Guid.NewGuid(), SemanticOrder = 20, Path = "step",
            RoutingOccurrenceId = Assert.Single(route.Body.Operations).OccurrenceId };
        var authority = BomAuthority(h);
        var boms = new EngineeringBomOwnerV1(h.Db, authority, catalogue: new(h.Db, authority, "MAIN_NATIVE_V1"));
        await boms.CommandAsync(create with { Body = create.Body with
            { Kind = "MBOM", SiteRef = site, RoutingRef = route.Reference, MaterialScope = scope, Occurrences = [row, routed] } });
        var bom = await boms.ReadAsync(create.BomId);
        Assert.True(bom.MaterialConfigurationQualified);
        var approval = await boms.DecideMaterialsAsync(MaterialDecision(bom));
        var rules = bom.Body.Occurrences.Select(r => new SubstitutionRuleV1(Guid.NewGuid(),
            new(bom.Reference, r.OccurrenceId, new(required, unit.Reference)), [new(supplied, unit.Reference)],
            new(site, customer.Reference, scope.Options, "MANUFACTURE", scope.ValidFrom, scope.ValidTo, false),
            "ALTERNATIVE", "EXACT", bom.Reference, approval.OperationId)).ToArray();
        await Substitutions(h).PublishAsync(new(Guid.NewGuid(), scope.Rule, "ABSENT", rules, "试制清单与工序的技术匹配"));
        Assert.Single(rules, r => r.Required.OccurrenceId == row.OccurrenceId);
        Assert.Single(rules, r => r.Required.OccurrenceId == routed.OccurrenceId);
        return (bom, rules);
    }

    private static async Task WaitForWorkOrderSourceBlock(CP6Context db, Task writer)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        while (!await db.Database.SqlQueryRaw<bool>("""
            SELECT EXISTS(SELECT FROM pg_catalog.pg_locks waiter WHERE NOT waiter.granted
                AND pg_backend_pid()=ANY(pg_catalog.pg_blocking_pids(waiter.pid))) AS "Value"
            """).SingleAsync(timeout.Token))
        {
            Assert.False(writer.IsCompleted);
            await Task.Delay(25, timeout.Token);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0804_missing_quality_obligation_leaves_no_release_binding_or_handoff()
    {
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var h = await SeedForDatabase(database, [new ReleasePlans()]);
        await h.Db.Database.OpenConnectionAsync();
        var fixture = await SignedReservationSource(h, beforeFreeze: async () =>
        {
            await EngineeringAction(h, "mes-work-order", "release");
            await EngineeringAction(h, "mes-quality-inspection", "query");
        });
        var intent = await RegisterIntake(h, fixture);
        var reservation = await ReserveIntake(h, fixture, intent);
        var workOrders = IntakeOwner(h, fixture);
        var context = await workOrders.CreationContextAsync();
        var intake = new WorkOrderIntakeCommandV1(intent, reservation.Reservation!, context.AuthorityVersion, null);
        var original = await workOrders.CreateFromIntentAsync(intake, default);
        var snapshot = await workOrders.ReadManufacturingSnapshotAsync(original.WorkOrderId, original.SnapshotId, default);
        var authority = PolicyAuthority(h);
        var release = new WorkOrderReleaseOwnerV1(h.Db, authority, workOrders, ScopeFence(h), Policies(h, fixture.Files),
            new ResourceWriteGateV1(h.Db, authority, TestResourceSigning(), TimeProvider.System), Documents(h, fixture.Files), []);
        var operation = Assert.Single(snapshot.Operations);
        var missing = new WorkOrderReleaseCommandV1(Guid.NewGuid(), [new(original.WorkOrderId, original.SnapshotId, original.SnapshotDigest,
            [new(operation.Operation.OccurrenceId, new string('a', 64), operation.Operation.Resources.Length > 0 ? Guid.NewGuid() : null)])]);

        Assert.Equal("WORK_ORDER_QUALITY_OBLIGATION_REQUIRED", await Denied(() => release.ReleaseAsync(missing, default), 409));
        Assert.Equal("RESOURCE_NOT_FOUND", await Denied(() => release.OriginalAsync(original.WorkOrderId, missing.OperationId, default), 404));
        var draft = await release.ContextAsync(original.WorkOrderId, original.SnapshotId, default);
        Assert.Equal("DRAFT", draft.Lifecycle);
        Assert.Equal("NOT_RELEASED", draft.ExecutionAdmission);

        // 工程后继沿用修订根，但生成新候选。旧批准再次到达只能查回父基线。
        var prior = JsonSerializer.Deserialize<EngineeringBaselineOriginalV1>(snapshot.BaselineOriginal, EngineeringProductStoreV1.Json)!;
        var baselines = Baselines(h, fixture.Files);
        var approved = prior.Command;
        Assert.Equal("APPLIED", prior.Review.Receipt.Application);
        Assert.Equal(approved.ApplicationReceiptId, prior.Review.Receipt.ReceiptId);
        var successor = await baselines.SuccessorAsync(new(Guid.NewGuid(), snapshot.Source.Baseline,
            approved.Revision, approved.ExpectedEtag, "原工单建成后启动工程后继"));
        Assert.Equal(approved.Revision.Id, successor.Revision.Id);
        Assert.NotEqual(approved.Revision, successor.Revision);
        Assert.NotEqual(approved.EngineeringCandidate, successor.Candidate);
        Assert.Equal(snapshot.Source.Baseline, (await baselines.FreezeAsync(approved)).Baseline);
        var late = approved with { OperationId = Guid.NewGuid(), Revision = successor.Revision,
            EngineeringCandidate = successor.Candidate, ExpectedEtag = successor.Etag };
        Assert.Equal("ITERATION_REVIEW_CANDIDATE_NOT_READY", await Denied(() => baselines.FreezeAsync(late), 422));
        Assert.Equal("UNKNOWN", (await baselines.OperationAsync(late.OperationId)).State);
        Assert.Equal(1, await BaselineCount(h, "baselines"));
        var revisions = new EngineeringRevisionOwnerV1(h.Db, CandidateAuthority(h), Documents(h, fixture.Files), Specifications(h, fixture.Files));
        var current = await revisions.ReadAsync(successor.Revision.Id, null);
        Assert.Equal((successor.Revision, "DRAFT", "NOT_REQUESTED"), (current.Reference, current.State, current.Freeze));
        var history = await baselines.ReadAsync(snapshot.Source.Baseline.Id);
        Assert.Equal("CHANGED", history.SourceStatus);
        Assert.Equal(snapshot.BaselineOriginal, history.OriginalJson);
        Assert.Equal(original, await workOrders.CreateFromIntentAsync(intake, default));
        Assert.Equal("ORIGINAL_OPERATION_INPUT_CONFLICT", await Denied(() => workOrders.CreateFromIntentAsync(
            intake with { Reservation = intake.Reservation with { Id = Guid.NewGuid() } }, default), 409));
        Assert.Equal("ENGINEERING_BASELINE_SOURCES_CHANGED", await Denied(() => release.ReleaseAsync(missing, default), 412));
        Assert.Equal("NOT_RELEASED", (await release.ContextAsync(original.WorkOrderId, original.SnapshotId, default)).ExecutionAdmission);
        Assert.Equal(1, await h.Db.Database.SqlQueryRaw<int>("""
            SELECT count(*)::int AS "Value" FROM cp6_main_owner_v1.operations WHERE owner='Main.Mes.WorkOrderSnapshot.v1'
            """).SingleAsync());
        output.WriteLine($"B4 根={original.WorkOrderId:D} 快照={snapshot.Id:D} 前代批准={approved.ApplicationReceiptId:D} " +
            $"工程版本={approved.Revision.Version}→{successor.Revision.Version} 后继={current.State}/{current.Freeze} 工单未下达");

        await using var other = await SeedForDatabase(database);
        await RegisterScope(other);
        await EngineeringAction(other, "mes-work-order", "query");
        await EngineeringAction(other, "mes-work-order", "release");
        var outsideWorkOrders = new WorkOrderService(other.Db, new MesSequenceService(other.Db), new NoOpWmsBridgeHook());
        var outsideAuthority = PolicyAuthority(other);
        var outsideRelease = new WorkOrderReleaseOwnerV1(other.Db, outsideAuthority, outsideWorkOrders, ScopeFence(other),
            Policies(other, fixture.Files), new(other.Db, outsideAuthority, TestResourceSigning(), TimeProvider.System),
            Documents(other, fixture.Files), []);
        var outsideController = new WorkOrderController(outsideWorkOrders);
        var foreign = await IntakeHttpDenied(outsideController, () => outsideController.Release(missing, outsideRelease, default));
        Assert.Equal(foreign, await IntakeHttpDenied(outsideController,
            () => outsideController.ReleaseOriginal(Guid.NewGuid(), missing.OperationId, outsideRelease, default)));

        var menu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == "mes-work-order");
        await h.Db.Sys_RoleActions.Where(a => a.MenuId == menu.MenuId && a.ActionCode == "release").ExecuteDeleteAsync();
        Assert.Equal("RESOURCE_NOT_FOUND", await Denied(() => release.ReleaseAsync(missing, default), 404));
        Assert.Equal(0, await h.Db.Database.SqlQueryRaw<int>("""
            SELECT count(*)::int AS "Value" FROM cp6_mes_work_order_release_v1.handoffs
            """).SingleAsync());
        Assert.Equal(original, (await workOrders.FindByIntentAsync(intent, default)).Receipt);
    }

    private sealed class SimulatedWorkOrderResourceEvidence(Harness h, EngineeringSourceRefV1 original)
        : IWorkOrderResourceEvidenceSourceV1
    {
        public Task<WorkOrderResourceEvidenceCutV1?> HoldCurrentAsync(CP6Context transaction, Guid actor, Guid root,
            ResourceAdoptionCandidateV1 candidate, CancellationToken ct) => Task.FromResult<WorkOrderResourceEvidenceCutV1?>(
                ReferenceEquals(transaction, h.Db) && actor == h.User && transaction.Database.CurrentTransaction is { } tx
                    ? new(tx, h.Tenant, ScopeEnvironment, "DEMO", root, candidate, original, original, original,
                        new(original, "EMPTY_REQUIREMENTS", [])) : null);
    }

    private sealed record SimulatedShopFloorPackage(Guid Root, Guid Slot, EngineeringSourceRefV1 Site,
        EngineeringSourceRefV1 Baseline, EngineeringSourceRefV1[] Members);

    [CurrentPermissionPostgresFact]
    public async Task Wp0804_release_reuses_query_plans_and_rechecks_permissions_after_revocation()
    {
        var trace = new EngineeringAuthorityTrace();
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync(), [trace, new ReleasePlans()]);
        await EngineeringAction(h, OperationsOwnerV1.Mes, "query");
        await h.Db.Database.OpenConnectionAsync();
        var owner = PolicyAuthority(h);
        async Task Read()
        {
            await using var transaction = await h.Db.Database.BeginTransactionAsync();
            var authority = await owner.AuthorityAsync(OperationsOwnerV1.Mes, "query", default);
            Assert.Equal(h.User, authority.Source.SubjectId);
            await transaction.CommitAsync();
        }

        await Read();
        trace.Begin();
        for (var i = 0; i < 64; i++) await Read();
        Assert.Equal(64, trace.Report(output, "独立事务逐次授权"));
        var uses = await h.Db.Database.SqlQueryRaw<long>("""
            SELECT coalesce(sum(generic_plans + custom_plans), 0)::bigint AS "Value"
            FROM pg_catalog.pg_prepared_statements
            WHERE NOT from_sql AND statement LIKE '%WITH field_subject AS MATERIALIZED%'
            """).SingleAsync();
        output.WriteLine($"授权预编译执行次数 {uses}");
        await h.Db.Sys_Menus.Where(m => m.MenuKey == "mes-work-order")
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.Enable, false));
        Assert.Equal("ACTION_FORBIDDEN", await Denied(Read, 403));
        Assert.True(uses > 1);
    }

    // 仅在本卡的隔离连接复用 SQL 执行计划。授权、原件和逐对象回调仍逐次访问 PostgreSQL。
    private sealed class ReleasePlans : DbConnectionInterceptor
    {
        public override DbConnection ConnectionCreated(ConnectionCreatedEventData eventData, DbConnection connection)
        {
            connection.ConnectionString += ";Max Auto Prepare=512;Auto Prepare Min Usages=2";
            return connection;
        }
    }

    private sealed class WorkOrderReleaseAbort : DbCommandInterceptor
    {
        public bool Armed { get; set; }
        public int Attempts { get; private set; }
        public int SuspensionWrites { get; private set; }
        public int SuspensionLocks { get; private set; }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("pg_advisory_xact_lock", StringComparison.Ordinal) &&
                command.Parameters.Cast<DbParameter>().Any(p => p.Value is string key &&
                    key.Contains("/suspend-command/", StringComparison.Ordinal)))
                SuspensionLocks++;
            if (command.CommandText.Contains("INSERT INTO cp6_main_owner_v1.operations", StringComparison.Ordinal) &&
                command.Parameters.Cast<DbParameter>().Any(p => p.Value is
                    "Main.Mes.WorkOrderRelease.Suspend.v1" or "Main.Mes.WorkOrderRelease.SuspendRoot.v1"))
                SuspensionWrites++;
            if (!Armed || !command.CommandText.Contains("INSERT INTO cp6_mes_work_order_release_v1.handoffs", StringComparison.Ordinal) ||
                ++Attempts != 1) return result;

            await using var abort = command.Connection!.CreateCommand();
            abort.Transaction = command.Transaction;
            abort.CommandText = "DO $$ BEGIN RAISE SQLSTATE '40001' USING MESSAGE = '模拟下达整笔中止'; END $$";
            await abort.ExecuteNonQueryAsync(cancellationToken);
            return result;
        }
    }

    private sealed class SimulatedWorkOrderPackages(Harness h) : IWorkOrderTechnicalPackageSourceV1
    {
        public string Owner => "SIMULATED-WP08-04-PLM-PACKAGE";

        public Task<EngineeringSourceRefV1> RegisterAsync(SimulatedShopFloorPackage original) => QualityNative(h, async (access, ct) =>
        {
            var id = Guid.NewGuid();
            var body = MainOwnerOperationJournalV1.Encode(original);
            await new MainOwnerOperationJournalV1(h.Db).Store(Owner, Owner, id, access.ActorId, body, original, [original.Root],
                new { action = "test-only-package-source" }, ct);
            return new EngineeringSourceRefV1(Owner, id, "1", MainOwnerOperationJournalV1.Digest(body));
        });

        public async Task<WorkOrderTechnicalPackageCutV1?> HoldAuthorizedCopyAsync(CP6Context db, Guid actor,
            EngineeringSourceRefV1 package, Guid rootId, Guid copySlot, bool current, CancellationToken ct)
        {
            if (!ReferenceEquals(h.Db, db) || db.CurrentTenantId != h.Tenant || actor != h.User ||
                db.Database.CurrentTransaction is not { } transaction) return null;
            var saved = await new MainOwnerOperationJournalV1(db).ReadCommitted(Owner, package.Id, ct);
            if (saved is null || saved.Digest != package.Digest || saved.State != "COMMITTED") return null;
            var original = JsonSerializer.Deserialize<SimulatedShopFloorPackage>(saved.Result)!;
            return original.Root == rootId && original.Slot == copySlot
                ? new(transaction, h.Tenant, ScopeEnvironment, "DEMO", rootId, copySlot, original.Site, original.Baseline, package, original.Members)
                : null;
        }
    }

    [CurrentPermissionPostgresFact(Timeout = 4_500_000)]
    public async Task Wp0804_release_recovers_committed_original_and_keeps_execution_separate()
    {
        var fault = new WorkOrderIntakeLostCommit();
        var retry = new WorkOrderReleaseAbort();
        var database = await server.CreateIsolatedDatabaseAsync();
        var trace = new EngineeringAuthorityTrace();
        await using var h = await SeedForDatabase(database, [fault, retry, new ReleasePlans(), trace]);
        await h.Db.Database.OpenConnectionAsync();
        trace.Begin();
        async Task Stage(string title)
        {
            trace.Report(output, title);
            await ReleaseCheckpoint(title);
            trace.Begin();
        }
        var (fixture, workOrders, original, next) = await CreateReleasePair(h, Stage);
        var snapshot = await workOrders.ReadManufacturingSnapshotAsync(original.WorkOrderId, original.SnapshotId, default);
        var occurrence = Assert.Single(snapshot.Operations);
        var root = new WorkOrderReleaseRootV1(snapshot.RootId, snapshot.Id, original.SnapshotDigest, []);
        var (quality, qualityControl, _) = await RegisterWorkOrderQuality(h, fixture, root, snapshot, occurrence);
        await Stage("原生质量政策及目录已登记");
        var (gate, scope) = await ActivateReleaseResources(h, fixture, snapshot, occurrence);

        var authority = PolicyAuthority(h);
        var evidence = new SimulatedWorkOrderResourceEvidence(h,
            new("SIMULATED-WP08-04-RESOURCE", Guid.NewGuid(), "1", new string('a', 64)));
        var packages = new SimulatedWorkOrderPackages(h);
        var release = new WorkOrderReleaseOwnerV1(h.Db, authority, workOrders, ScopeFence(h), quality, gate, Documents(h, fixture.Files),
            [packages], [evidence]);
        var qualityDigest = await release.PrepareQualityAsync(new(root.RootId, root.SnapshotId, root.SnapshotDigest,
            occurrence.Operation.OccurrenceId, qualityControl), default);
        Assert.True(await h.Db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT FROM cp6_quality_policy_v1.task_contexts
                WHERE tenant_id={h.Tenant} AND environment_id={ScopeEnvironment} AND digest={qualityDigest}
                  AND digest=encode(sha256(body),'hex')) AS "Value"
            """).SingleAsync());
        var now = DateTimeOffset.FromUnixTimeSeconds(fixture.Clock.GetUtcNow().ToUnixTimeSeconds());
        var candidate = new WorkOrderResourceCandidateV1(root.RootId, root.SnapshotId, root.SnapshotDigest,
            occurrence.Operation.OccurrenceId, scope.Id, scope.Version, now.AddMinutes(10), now.AddMinutes(20), now.AddMinutes(8));
        await Stage("质量义务已登记");
        var preflight = await release.PrepareResourceAsync(candidate, default);
        // 同一工序、质量原件和资源预检，尚未取得必要 Claim。
        var requirement = new WorkOrderReleaseOccurrenceV1(occurrence.Operation.OccurrenceId, qualityDigest, null);
        var withoutClaim = new WorkOrderReleaseCommandV1(Guid.NewGuid(), [root with { Occurrences = [requirement] }]);
        Assert.Equal("WORK_ORDER_RESOURCE_CLAIM_REQUIRED", await Denied(() => release.ReleaseAsync(withoutClaim, default), 409));
        Assert.Equal(0, await h.Db.Database.SqlQueryRaw<int>("""
            SELECT count(*)::int AS "Value" FROM cp6_main_owner_v1.operations
            WHERE owner IN ('Main.Mes.WorkOrderRelease.v1','Main.Mes.WorkOrderRelease.Root.v1')
            """).SingleAsync());
        Assert.Equal(0, await h.Db.Database.SqlQueryRaw<int>("""
            SELECT count(*)::int AS "Value" FROM cp6_mes_work_order_release_v1.handoffs
            """).SingleAsync());
        await Stage("B5 资源预检匹配但缺 Claim，零下达决定、根绑定及三路通知");
        var claim = await release.ClaimResourceAsync(new(Guid.NewGuid(), preflight.Id, candidate), default);
        var request = withoutClaim with
        {
            Roots = [root with { Occurrences = [requirement with { ResourceClaimId = claim.CommandId }] }]
        };
        await Stage("资源预检和 Claim 已完成");
        var second = await workOrders.ReadManufacturingSnapshotAsync(next.WorkOrderId, next.SnapshotId, default);
        var secondOccurrence = Assert.Single(second.Operations).Operation;
        var partial = request with { Roots = [request.Roots[0], new(next.WorkOrderId, next.SnapshotId, next.SnapshotDigest,
            [new(secondOccurrence.OccurrenceId, new string('a', 64), Guid.NewGuid())])] };
        Assert.Equal("WORK_ORDER_QUALITY_OBLIGATION_REQUIRED", await Denied(() => release.ReleaseAsync(partial, default), 409));
        Assert.Equal("DRAFT", (await release.ContextAsync(root.RootId, root.SnapshotId, default)).Lifecycle);
        Assert.Equal("DRAFT", (await release.ContextAsync(next.WorkOrderId, next.SnapshotId, default)).Lifecycle);
        Assert.Equal("QAP_SOURCE_MISMATCH", await Denied(() => release.ReleaseAsync(request with
        {
            Roots = [partial.Roots[1] with { Occurrences = [new(secondOccurrence.OccurrenceId, qualityDigest, claim.CommandId)] }]
        }, default), 409));
        Assert.Equal("RESOURCE_NOT_FOUND", await Denied(() => release.ReleaseAsync(request with
        {
            Roots = [request.Roots[0] with { SnapshotId = Guid.NewGuid() }]
        }, default), 404));

        var sameId = JsonSerializer.Deserialize<WorkOrderReleaseSuspendV1>(JsonSerializer.Serialize(new
        {
            OperationId = request.OperationId.ToString("D").ToUpperInvariant(), root.RootId, ReleaseOperationId = request.OperationId
        }))!;
        Assert.Equal(request.OperationId, sameId.OperationId);
        Assert.Equal("RESOURCE_NOT_FOUND", await Denied(() => release.SuspendAsync(sameId, default), 404));
        await Stage("开始注入序列化冲突及提交回包丢失");
        retry.Armed = true;
        fault.Armed = true;
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN", await Denied(() => release.ReleaseAsync(request, default), 503));
        retry.Armed = false;
        Assert.Equal(2, retry.Attempts);
        await Stage("两次下达尝试及提交回包丢失已验证");
        var recovered = await release.OriginalAsync(root.RootId, request.OperationId, default);
        await Stage("同键恢复已读取提交原件");
        var decision = Assert.Single(recovered.Receipt!.Roots);
        Assert.Equal("RELEASED", decision.Lifecycle);
        Assert.Equal("REQUIRES_CURRENT_ADMISSION", decision.ExecutionAdmission);
        Assert.Equal(new[] { "EXEC", "MAT", "SUP" }, decision.Handoffs.Select(o => o.Owner));
        Assert.Equal(WorkOrderStatus.Draft, await h.Db.WorkOrders.Where(w => w.Id == root.RootId).Select(w => w.Status).SingleAsync());
        Assert.Empty(await h.Db.ProductionResults.ToArrayAsync());
        Assert.Equal(request.OperationId, (await release.ReleaseAsync(request, default)).OperationId);
        await Stage("原键原体重放已验证");
        var altered = request.Roots[0].Occurrences[0] with { ResourceClaimId = Guid.NewGuid() };
        Assert.Equal("ORIGINAL_OPERATION_INPUT_CONFLICT", await Denied(() => release.ReleaseAsync(request with
        {
            Roots = [request.Roots[0] with { Occurrences = [altered] }]
        }, default), 409));
        await Stage("原键改载荷拒绝已验证");
        Assert.Equal("WORK_ORDER_RELEASE_STATE_CHANGED", await Denied(
            () => release.ReleaseAsync(request with { OperationId = Guid.NewGuid() }, default), 409));
        await Stage("换键拒绝已验证");
        Assert.Equal(3, await h.Db.Database.SqlQueryRaw<int>("""
            SELECT count(*)::int AS "Value" FROM cp6_mes_work_order_release_v1.handoffs
            """).SingleAsync());
        for (var attempt = 0; attempt < 2; attempt++)
            Assert.Equal("WORK_ORDER_SUSPEND_OPERATION_CONFLICT", await Denied(() => release.SuspendAsync(sameId, default), 409));
        Assert.Equal(0, retry.SuspensionWrites);
        Assert.Equal("RESOURCE_NOT_FOUND", await Denied(
            () => release.OriginalSuspensionAsync(root.RootId, sameId.OperationId, default), 404));
        Assert.Equal(0, await h.Db.Database.SqlQueryRaw<int>("""
            SELECT count(*)::int AS "Value" FROM cp6_main_owner_v1.operations
            WHERE owner IN ('Main.Mes.WorkOrderRelease.Suspend.v1','Main.Mes.WorkOrderRelease.SuspendRoot.v1')
            """).SingleAsync());
        Assert.Equal(new[] { "EXEC", "MAT", "SUP" }, await h.Db.Database.SqlQuery<string>($"""
            SELECT target AS "Value" FROM cp6_mes_work_order_release_v1.handoffs
            WHERE operation_id={request.OperationId} AND root_id={root.RootId} AND kind='RELEASED'
            """).OrderBy(x => x).ToArrayAsync());
        Assert.Equal(0, await h.Db.Database.SqlQueryRaw<int>("""
            SELECT count(*)::int AS "Value" FROM cp6_mes_work_order_release_v1.handoffs WHERE kind='SUSPENDED'
            """).SingleAsync());
        await Stage("B2 同号暂停乱序及重放均无暂停效果");
        Assert.Equal(decision.SnapshotId, (await authority.ExecuteAsync(OperationsOwnerV1.Mes, "start", true,
            (a, token) => release.HoldCurrentExecutionAsync(h.Db, a, root.RootId, request.OperationId, token))).SnapshotId);

        await Stage("独立执行准入已验证");
        var suspend = sameId with { OperationId = Guid.NewGuid() };
        var suspended = await release.SuspendAsync(suspend, default);
        Assert.Equal(2, retry.SuspensionWrites);
        Assert.Equal(MainOwnerOperationJournalV1.Encode(suspended),
            MainOwnerOperationJournalV1.Encode(await release.SuspendAsync(suspend, default)));
        Assert.Equal(2, retry.SuspensionWrites);
        Assert.Equal(new[] { "EXEC", "MAT", "SUP" }, await h.Db.Database.SqlQuery<string>($"""
            SELECT target AS "Value" FROM cp6_mes_work_order_release_v1.handoffs
            WHERE operation_id={suspend.OperationId} AND root_id={root.RootId} AND kind='SUSPENDED'
            """).OrderBy(x => x).ToArrayAsync());
        Assert.Equal("WORK_ORDER_SUSPEND_OPERATION_CONFLICT", await Denied(() => release.SuspendAsync(sameId, default), 409));
        Assert.Equal(2, retry.SuspensionWrites);
        await Stage("暂停已提交");
        var suspendedContext = await release.ContextAsync(root.RootId, root.SnapshotId, default);
        Assert.Equal("SUSPENDED", suspendedContext.ExecutionAdmission);
        Assert.Equal(suspended.Handoffs, suspendedContext.Handoffs);
        Assert.Equal("SUSPENDED", (await release.OriginalSuspensionAsync(root.RootId, suspended.OperationId, default)).ExecutionAdmission);
        await Stage("暂停上下文与原件已核");
        Assert.Equal("WORK_ORDER_EXECUTION_SUSPENDED", await Denied(() => authority.ExecuteAsync(OperationsOwnerV1.Mes, "start", true,
            (a, token) => release.HoldCurrentExecutionAsync(h.Db, a, root.RootId, request.OperationId, token)), 409));
        Assert.Equal("RELEASED", Assert.Single((await release.OriginalAsync(root.RootId, request.OperationId, default)).Receipt!.Roots).Lifecycle);

        await Stage("暂停后拒执行且原下达仍可读");
        var copySlot = Guid.NewGuid();
        var shopFloor = new SimulatedShopFloorPackage(root.RootId, copySlot, snapshot.Source.Site,
            snapshot.Source.Baseline, [occurrence.FrozenUse.Document]);
        var firstCopy = new WorkOrderTechnicalCopyCommandV1(Guid.NewGuid(), root.RootId, root.SnapshotId, root.SnapshotDigest,
            copySlot, null, await packages.RegisterAsync(shopFloor));
        var applied = await release.ApplyTechnicalCopyAsync(firstCopy, default);
        Assert.Equal("APPLIED", applied.Application);
        var anotherSlot = Guid.NewGuid();
        var anotherCopy = firstCopy with { OperationId = Guid.NewGuid(), CopySlot = anotherSlot,
            Package = await packages.RegisterAsync(shopFloor with { Slot = anotherSlot }) };
        Assert.Equal(applied.Revision, (await release.ApplyTechnicalCopyAsync(anotherCopy, default)).Revision);
        Assert.Equal("WORK_ORDER_TECHNICAL_COPY_CHANGED", await Denied(() => release.ApplyTechnicalCopyAsync(anotherCopy with
        {
            OperationId = Guid.NewGuid(), ExpectedPrevious = firstCopy.OperationId
        }, default), 412));
        var replacement = firstCopy with { OperationId = Guid.NewGuid(), ExpectedPrevious = firstCopy.OperationId,
            Package = await packages.RegisterAsync(shopFloor) };
        var replaced = await release.ApplyTechnicalCopyAsync(replacement, default);
        Assert.Equal(firstCopy.OperationId, replaced.SealedPrevious);
        Assert.Equal(2, replaced.Revision);
        // 后继先到，重放前代应用和带原 QAP 的下达，副本头和当前暂停围栏均不得倒退。
        Assert.Equal(applied, await release.ApplyTechnicalCopyAsync(firstCopy, default));
        Assert.Equal(replaced, await release.OriginalTechnicalCopyAsync(root.RootId, replacement.OperationId, default));
        Assert.Equal(new[] { firstCopy.OperationId, replacement.OperationId }, await h.Db.Database.SqlQuery<Guid>($"""
            SELECT operation_id AS "Value" FROM cp6_mes_work_order_release_v1.copy_applications
            WHERE tenant_id={h.Tenant} AND root_id={root.RootId} AND copy_slot={copySlot} ORDER BY revision
            """).ToArrayAsync());
        Assert.Equal(root.SnapshotId, Assert.Single((await release.ReleaseAsync(request, default)).Roots).SnapshotId);
        Assert.Equal("SUSPENDED", (await release.ContextAsync(root.RootId, root.SnapshotId, default)).ExecutionAdmission);
        Assert.Equal("WORK_ORDER_TECHNICAL_COPY_ALREADY_APPLIED", await Denied(() => release.ApplyTechnicalCopyAsync(firstCopy with
        {
            OperationId = Guid.NewGuid(), ExpectedPrevious = replacement.OperationId
        }, default), 409));
        Assert.Equal(applied, await release.OriginalTechnicalCopyAsync(root.RootId, firstCopy.OperationId, default));

        await Stage("现场副本应用及封止已验证");
        // 下达事务还持有平台授权锁。用撤回触发器的同一物理锁验证工程围栏，
        // 避免把正常命令先到达的平台授权锁误判为工程文档锁。
        var readyDocument = await Documents(h, fixture.Files).ReadAsync(occurrence.FrozenUse.Document.Id);
        await using var peerDb = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = h.Tenant });
        var peerDocuments = Documents(h with { Db = peerDb }, fixture.Files);
        using var withdrawalDeadline = new CancellationTokenSource(TimeSpan.FromMinutes(6));
        var withdrawalToken = withdrawalDeadline.Token;
        await using (var transaction = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, withdrawalToken))
        {
            var lease = await ScopeFence(h).AcquireAsync(withdrawalToken);
            var access = new OperationsAccessV1(h.Db, authority,
                await authority.AuthorityAsync(OperationsOwnerV1.Mes, "release", withdrawalToken));
            await workOrders.HoldReleasedIntakeWithinOwner(access, lease, original, snapshot, withdrawalToken);
            Assert.True(await h.Db.Database.SqlQueryRaw<bool>("""
                SELECT EXISTS(SELECT FROM pg_catalog.pg_locks
                    WHERE pid=pg_backend_pid() AND relation='cp6_engineering_baseline_v1.source_guard_document'::regclass
                      AND locktype='relation' AND mode='ShareLock' AND granted) AS "Value"
                """).SingleAsync(withdrawalToken));
            await using var peer = await peerDb.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, withdrawalToken);
            var peerPid = await peerDb.Database.SqlQueryRaw<int>("SELECT pg_backend_pid() AS \"Value\"")
                .SingleAsync(withdrawalToken);
            var physicalWriter = peerDb.Database.ExecuteSqlRawAsync("""
                LOCK TABLE cp6_engineering_baseline_v1.source_guard_document IN ROW EXCLUSIVE MODE
                """, withdrawalToken);
            try
            {
                await OwnedTestTimeout.WaitForDatabaseAsync(t => h.Db.Database.SqlQuery<bool>($"""
                    SELECT EXISTS(SELECT FROM pg_catalog.pg_locks
                        WHERE pid={peerPid} AND relation='cp6_engineering_baseline_v1.source_guard_document'::regclass
                          AND locktype='relation' AND mode='RowExclusiveLock' AND NOT granted
                          AND pg_backend_pid()=ANY(pg_catalog.pg_blocking_pids({peerPid}))) AS "Value"
                    """).SingleAsync(t), "撤回的工程文档源锁等待", physicalWriter);
                await authority.ValidateFinalAuthorityAsync(access, h.User, withdrawalToken);
            }
            finally
            {
                // 无论探针结果如何，先释放持有方，再收敛等待方和连接。
                try { await transaction.CommitAsync(withdrawalToken); }
                finally { await physicalWriter; }
            }
            await peer.CommitAsync(withdrawalToken);
        }
        await peerDocuments.AvailabilityAsync(AvailabilityCommand(readyDocument, "WITHDRAW"), withdrawalToken);
        await Stage("工程文档物理锁及撤回已验证");
        Assert.Equal("ENGINEERING_BASELINE_SOURCES_CHANGED", await Denied(
            () => release.ReleaseAsync(request with { OperationId = Guid.NewGuid() }, default), 412));

        var controller = new WorkOrderController(workOrders);
        var absent = await IntakeHttpDenied(controller, () => controller.ReleaseOriginal(root.RootId, Guid.NewGuid(), release, default));
        Assert.Equal(absent, await IntakeHttpDenied(controller, () => controller.ReleaseContext(root.RootId, Guid.NewGuid(), release, default)));
        Assert.Equal(absent, await IntakeHttpDenied(controller,
            () => controller.ReleaseResourceOriginal(root.RootId, root.SnapshotId, Guid.NewGuid(), release, default)));
        Assert.Equal(absent, await IntakeHttpDenied(controller, () => controller.TechnicalCopyOriginal(root.RootId, Guid.NewGuid(), release, default)));
        Assert.Equal(absent, await IntakeHttpDenied(controller, () => controller.SuspensionOriginal(root.RootId, sameId.OperationId, release, default)));
        var workOrderMenu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == "mes-work-order");
        await h.Db.Sys_RoleActions.Where(a => a.MenuId == workOrderMenu.MenuId && a.ActionCode == "query").ExecuteDeleteAsync();
        Assert.Equal(absent, await IntakeHttpDenied(controller, () => controller.ReleaseOriginal(root.RootId, request.OperationId, release, default)));
        Assert.Equal(absent, await IntakeHttpDenied(controller, () => controller.ReleaseContext(root.RootId, root.SnapshotId, release, default)));
        Assert.Equal(absent, await IntakeHttpDenied(controller,
            () => controller.ReleaseResourceOriginal(root.RootId, root.SnapshotId, occurrence.Operation.OccurrenceId, release, default)));
        Assert.Equal(absent, await IntakeHttpDenied(controller, () => controller.TechnicalCopyOriginal(root.RootId, firstCopy.OperationId, release, default)));
        Assert.Equal(absent, await IntakeHttpDenied(controller, () => controller.TechnicalCopyOriginal(root.RootId, replacement.OperationId, release, default)));
        Assert.Equal(absent, await IntakeHttpDenied(controller, () => controller.SuspensionOriginal(root.RootId, suspend.OperationId, release, default)));
        Assert.Equal(absent, await IntakeHttpDenied(controller, () => controller.SuspendRelease(sameId, release, default)));
        await Stage("工程撤回与子键撤权同体已验证");
    }

    private static Task ReleaseCheckpoint(string milestone)
    {
        var root = Environment.GetEnvironmentVariable(CurrentPermissionPostgresFactAttribute.RootVariable)!;
        return File.AppendAllTextAsync(Path.Combine(root, "wp0804-release-checkpoints.log"),
            $"{DateTimeOffset.UtcNow:O} {milestone}{Environment.NewLine}");
    }

    // 两份快照共用同一签发方。按准确来源转交原夹具，保留租户、主体、事务及部件键检查。
    private sealed class WorkOrderQualitySources(FinalSources first, FinalSources second)
        : IQualityMappedSourceV1, IQualityPolicyEvidenceSourceV1
    {
        public string SourceOwner => first.SourceOwner;
        private FinalSources For(EngineeringSourceRefV1 source) =>
            source == first.Source!.SourceCut.Source ? first : second;

        public Task<bool> CanReadOriginalAsync(CP6Context db, Guid actor, Guid env, string mode,
            EngineeringSourceRefV1 reference, CancellationToken ct) =>
            For(reference).CanReadOriginalAsync(db, actor, env, mode, reference, ct);

        public Task<QualityPolicySourceCutV1?> ReadAuthorizedCurrentAsync(CP6Context db, Guid actor, Guid env,
            string mode, EngineeringSourceRefV1 source, CancellationToken ct) =>
            For(source).ReadAuthorizedCurrentAsync(db, actor, env, mode, source, ct);

        public Task<QualityMappedSourceCutV1?> HoldMappingAsync(CP6Context db, Guid actor, Guid env, string mode,
            EngineeringSourceRefV1 source, string partKey, CancellationToken ct) =>
            For(source).HoldMappingAsync(db, actor, env, mode, source, partKey, ct);
    }

    [CurrentPermissionPostgresFact(Timeout = 4_500_000)]
    public async Task Wp0804b_same_number_suspension_is_independent_of_another_roots_suspension()
    {
        var trace = new WorkOrderReleaseAbort();
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync(), [trace, new ReleasePlans()]);
        await h.Db.Database.OpenConnectionAsync();
        var (fixture, workOrders, a, b) = await CreateReleasePair(h, ReleaseCheckpoint);
        var first = await workOrders.ReadManufacturingSnapshotAsync(a.WorkOrderId, a.SnapshotId, default);
        var second = await workOrders.ReadManufacturingSnapshotAsync(b.WorkOrderId, b.SnapshotId, default);
        var occurrence = Assert.Single(first.Operations);
        var op = occurrence.Operation.OccurrenceId;
        Assert.Equal(op, Assert.Single(second.Operations).Operation.OccurrenceId);
        var rootA = new WorkOrderReleaseRootV1(a.WorkOrderId, a.SnapshotId, a.SnapshotDigest, []);
        var rootB = new WorkOrderReleaseRootV1(b.WorkOrderId, b.SnapshotId, b.SnapshotDigest, []);
        var (_, control, sourceA) = await RegisterWorkOrderQuality(h, fixture, rootA, first, occurrence);

        // 共用已批准的工序政策，第二根按自己的快照、工序键、成员和目录登记质量义务。
        var origin = WorkOrderReleaseIdentityV1.Snapshot(rootB);
        var part = WorkOrderReleaseIdentityV1.Occurrence(rootB.RootId, rootB.SnapshotId, op);
        var members = new[] { new QualityMemberV1("模拟件三", new("0", "1"), control),
            new QualityMemberV1("模拟件四", new("1", "2"), control) };
        var population = sourceA.Source!.SourceCut.Population with
        {
            Domain = origin, MemberSet = origin, Members = members, Membership = QualityPolicyOwnerV1.Membership(members)
        };
        var map = Leaf(population.Binding, origin, control, part, "0", "2");
        var sourceB = new FinalSources(h, "IPQC", origin.Owner)
        {
            Source = new(new(h.Tenant, ScopeEnvironment, "DEMO", origin, control, population), map, null!),
            Change = RegisterEmpty(map, control)
        };
        var quality = Policies(h, fixture.Files, mappedSource: new WorkOrderQualitySources(sourceA, sourceB), familySource: sourceB);
        await QualityNative(h, (access, ct) => quality.CommitFamilyControlAsync(h.Db, access, sourceB.Owner, sourceB.Change, ct));
        await ReleaseCheckpoint("双根质量目录已登记");
        var (gate, scope) = await ActivateReleaseResources(h, fixture, first, occurrence);
        var evidence = new SimulatedWorkOrderResourceEvidence(h,
            new("SIMULATED-WP08-04-RESOURCE", Guid.NewGuid(), "1", new string('a', 64)));
        var release = new WorkOrderReleaseOwnerV1(h.Db, PolicyAuthority(h), workOrders, ScopeFence(h), quality, gate,
            Documents(h, fixture.Files), [], [evidence]);
        var now = DateTimeOffset.FromUnixTimeSeconds(fixture.Clock.GetUtcNow().ToUnixTimeSeconds());
        async Task<Guid> ReleaseRoot(WorkOrderReleaseRootV1 root, int minutes)
        {
            var digest = await release.PrepareQualityAsync(new(root.RootId, root.SnapshotId, root.SnapshotDigest, op, control), default);
            var candidate = new WorkOrderResourceCandidateV1(root.RootId, root.SnapshotId, root.SnapshotDigest, op,
                scope.Id, scope.Version, now.AddMinutes(minutes), now.AddMinutes(minutes + 10), now.AddMinutes(8));
            var preflight = await release.PrepareResourceAsync(candidate, default);
            var claim = await release.ClaimResourceAsync(new(Guid.NewGuid(), preflight.Id, candidate), default);
            var input = root with { Occurrences = [new(op, digest, claim.CommandId)] };
            var receipt = await release.ReleaseAsync(new(Guid.NewGuid(), [input]), default);
            Assert.Equal(root.RootId, Assert.Single(receipt.Roots).RootId);
            return receipt.OperationId;
        }

        var x = await ReleaseRoot(rootA, 10);
        await ReleaseCheckpoint("A 已按 X 下达");
        var y = await ReleaseRoot(rootB, 30);
        Assert.NotEqual(x, y);
        await ReleaseCheckpoint("B 已按 Y 下达");
        var same = new WorkOrderReleaseSuspendV1(x, rootA.RootId, x);
        var other = new WorkOrderReleaseSuspendV1(x, rootB.RootId, y);
        async Task AssertHandoffs(WorkOrderReleaseRootV1 root, Guid id, string kind)
        {
            var targets = await h.Db.Database.SqlQuery<string>($"""
                SELECT target AS "Value" FROM cp6_mes_work_order_release_v1.handoffs
                WHERE tenant_id={h.Tenant} AND root_id={root.RootId} AND snapshot_id={root.SnapshotId}
                    AND operation_id={id} AND kind={kind} AND state='PENDING'
                """).OrderBy(t => t).ToArrayAsync();
            Assert.Equal(new[] { "EXEC", "MAT", "SUP" }, targets);
        }

        async Task AssertUnchanged(int writes)
        {
            Assert.Equal(writes, trace.SuspensionWrites);
            Assert.Equal(0, await h.Db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_main_owner_v1.operations
                WHERE tenant_id={h.Tenant} AND {rootA.RootId}=ANY(object_ids)
                    AND owner IN ('Main.Mes.WorkOrderRelease.Suspend.v1','Main.Mes.WorkOrderRelease.SuspendRoot.v1')
                """).SingleAsync());
            await AssertHandoffs(rootA, x, "RELEASED");
            await AssertHandoffs(rootB, y, "RELEASED");
            if (writes > 0) await AssertHandoffs(rootB, x, "SUSPENDED");
            Assert.Equal(writes == 0 ? 6 : 9, await h.Db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_mes_work_order_release_v1.handoffs WHERE tenant_id={h.Tenant}
                """).SingleAsync());
        }

        async Task RejectSameNumber(string stage, int writes)
        {
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => release.SuspendAsync(same, default));
            output.WriteLine($"{stage} A 同号暂停返回 {error.Status} {error.Message}，累计暂停写尝试 {trace.SuspensionWrites}");
            await AssertUnchanged(writes);
            Assert.Equal((409, "WORK_ORDER_SUSPEND_OPERATION_CONFLICT"), (error.Status, error.Message));
        }

        await RejectSameNumber("B 预占前", 0);
        var suspended = await release.SuspendAsync(other, default);
        Assert.Equal((rootB.RootId, x, y, "SUSPENDED"),
            (suspended.RootId, suspended.OperationId, suspended.ReleaseOperationId, suspended.ExecutionAdmission));
        await AssertUnchanged(2);
        await RejectSameNumber("B 预占后", 2);
        Assert.Equal(1, trace.SuspensionLocks);
        var saved = MainOwnerOperationJournalV1.Encode(suspended);
        Assert.Equal(saved, MainOwnerOperationJournalV1.Encode(await release.OriginalSuspensionAsync(rootB.RootId, x, default)));
        await ReleaseCheckpoint("B 预占前后 A 同号均为 409，只有 B 取得暂停命令锁并写入");

        var controller = new WorkOrderController(workOrders);
        var wrong = new WorkOrderReleaseSuspendV1(y, rootA.RootId, y);
        var absent = await IntakeHttpDenied(controller, () => controller.SuspensionOriginal(rootA.RootId, Guid.NewGuid(), release, default));
        Assert.Equal(absent, await IntakeHttpDenied(controller, () => controller.SuspendRelease(wrong, release, default)));
        var menu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == "mes-work-order");
        Assert.True(await h.Db.Sys_RoleActions.Where(a => a.MenuId == menu.MenuId && a.ActionCode == "release.suspend").ExecuteDeleteAsync() > 0);
        Assert.Equal(absent, await IntakeHttpDenied(controller, () => controller.SuspendRelease(same, release, default)));
        Assert.Equal(saved, MainOwnerOperationJournalV1.Encode(await release.SuspendAsync(other, default)));
        Assert.Equal(2, trace.SuspensionLocks);
        await ReleaseCheckpoint("错下达号和仅撤暂停动作均隐藏，B 异号成功原件仍可重放");
        Assert.True(await h.Db.Sys_RoleActions.Where(a => a.MenuId == menu.MenuId && a.ActionCode == "query").ExecuteDeleteAsync() > 0);
        Assert.Equal(absent, await IntakeHttpDenied(controller, () => controller.SuspendRelease(same, release, default)));
        Assert.Equal(absent, await IntakeHttpDenied(controller, () => controller.SuspendRelease(other, release, default)));
        Assert.Equal(absent, await IntakeHttpDenied(controller, () => controller.SuspensionOriginal(rootB.RootId, x, release, default)));
        await AssertUnchanged(2);
    }

    private async Task<(ReservationFixture Fixture, WorkOrderService WorkOrders, WorkOrderIntakeReceiptV1 First,
        string AuthorityVersion)> CreateFirstReleaseOrder(Harness h, Func<string, Task> stage, TimeSpan? validity = null,
            TimeSpan? engineeringPolicyValidity = null)
    {
        var fixture = await SignedReservationSource(h, beforeFreeze: async () =>
        {
            foreach (var action in new[] { "release", "start", "release.suspend", "technical-copy.apply" })
                await EngineeringAction(h, "mes-work-order", action);
            foreach (var action in new[] { "query", "add", "edit", "policy-draft", "plan-approve", "policy-approve", "policy-control" })
                await EngineeringAction(h, "mes-quality-inspection", action);
            await EngineeringAction(h, "mes-planning-board", "arrange");
            await EngineeringAction(h, "plm-controlled-document", "availability");
            foreach (var action in new[] { "effect-manage", "effect-activate" })
                await EngineeringAction(h, "mes-work-center", action);
        }, validity: validity ?? TimeSpan.FromHours(4), engineeringPolicyValidity: engineeringPolicyValidity);
        await stage("冻结基线和独立许可已签署");
        var intent = await RegisterIntake(h, fixture);
        var reservation = await ReserveIntake(h, fixture, intent);
        var workOrders = IntakeOwner(h, fixture);
        var creation = await workOrders.CreationContextAsync();
        var original = await workOrders.CreateFromIntentAsync(new(intent, reservation.Reservation!, creation.AuthorityVersion, null), default);
        return (fixture, workOrders, original, creation.AuthorityVersion);
    }

    private async Task<(ReservationFixture Fixture, WorkOrderService WorkOrders, WorkOrderIntakeReceiptV1 First,
        WorkOrderIntakeReceiptV1 Second)> CreateReleasePair(Harness h, Func<string, Task> stage)
    {
        var (fixture, workOrders, original, authorityVersion) = await CreateFirstReleaseOrder(h, stage);
        // 第二根使用同一真实许可的剩余份额与相邻坐标，完整组的第二个缺口必须撤掉整笔下达。
        var nextIntent = await RegisterIntake(h, fixture with
        {
            Request = fixture.Request with { ExecutionRequestKey = "EXEC-002", ScopeFrom = "2", ScopeTo = "4" }
        });
        var reservationOwner = Reservations(h, fixture);
        var nextCommand = ReservationCommand(fixture, nextIntent);
        nextCommand.Measures[2] = nextCommand.Measures[2] with { Maximum = "1" };
        var nextBytes = ReservationBytes(nextCommand);
        await reservationOwner.BindAsync(nextBytes, default);
        var nextReservation = (await reservationOwner.ReserveAsync(nextBytes, default)).Receipt!.Reference;
        var next = await workOrders.CreateFromIntentAsync(new(nextIntent, nextReservation, authorityVersion, null), default);
        if (original.WorkOrderId.CompareTo(next.WorkOrderId) > 0) (original, next) = (next, original);
        await stage("两根原生工单均已建单");
        return (fixture, workOrders, original, next);
    }

    private async Task<(ResourceWriteGateV1 Gate, ResourceAdmissionScopeV1 Scope)> ActivateReleaseResources(Harness h,
        ReservationFixture fixture, WorkOrderManufacturingSnapshotV1 snapshot, WorkOrderOperationOccurrenceV1 occurrence)
    {
        var resourceAuthority = ResourceTestAuthority(h);
        // 固定本场景资源时钟，隔离长时间装载专业原件与真实准入的时间条件。
        var gate = new ResourceWriteGateV1(h.Db, resourceAuthority, TestResourceSigning(), fixture.Clock);
        var scope = await ResourceTestScope(h, resourceAuthority, gate, snapshot.Source.Site,
            DateTimeOffset.FromUnixTimeSeconds(fixture.Scope.From.ToUnixTimeSeconds()));
        var center = Assert.Single(occurrence.Operation.Resources);
        var source = await gate.ReadAsync(center.Kind, center.Id);
        await gate.RegisterDraftAsync(center.Kind, center.Id, Guid.NewGuid(), new(snapshot.Source.Site, "模拟现场设备归属"), source.WriteToken);
        var draft = await gate.ReadAsync(center.Kind, center.Id);
        var activation = new ResourceLifecycleCandidateV1("ACTIVATE", null, scope.Id, "模拟现场启用");
        var activate = await gate.PrepareLifecycleAsync(center.Kind, center.Id, activation, draft.WriteToken);
        await gate.ChangeLifecycleAsync(center.Kind, center.Id, Guid.NewGuid(), new(activation, activate.Id), draft.WriteToken);
        return (gate, scope);
    }

    private async Task<(QualityPolicyOwnerV1 Owner, EngineeringSourceRefV1 Control, FinalSources Source)> RegisterWorkOrderQuality(Harness h,
        ReservationFixture fixture, WorkOrderReleaseRootV1 root, WorkOrderManufacturingSnapshotV1 snapshot,
        WorkOrderOperationOccurrenceV1 occurrence, bool verifyCreateReplay = true, bool usePermitWindow = false)
    {
        var b = System.Text.Json.JsonSerializer.Deserialize<EngineeringBaselineOriginalV1>(snapshot.BaselineOriginal, EngineeringProductStoreV1.Json)!;
        var pin = Assert.Single(b.Check.Sources.Where(p => p.NativeSchema == "cp6_quality_specification_v1").DistinctBy(p => p.Reference));
        var documents = Documents(h, fixture.Files);
        var document = await documents.ReadAsync(occurrence.FrozenUse.Document.Id);
        var specifications = Specifications(h, fixture.Files);
        var template = await specifications.ReadAsync(pin.Reference.Id);
        var reviewers = template.Votes.Where(vote => vote.Body.Approved).Select(vote => vote.Body.ActorId).Distinct().ToArray();
        Assert.Equal(2, reviewers.Length);
        var create = new QualitySpecificationCommandV1(Guid.NewGuid(), Guid.NewGuid(), "CREATE", null, "登记模拟工序质检规格",
            template.Version.Body with { Name = "试制工序质量规格", Stage = "IPQC", Purposes = [snapshot.Source.Purpose] });
        var professional = new QualityFixture(fixture.Files, reviewers[0], reviewers[1], document, create);
        var spec = await QualityApprove(h, professional);
        var unit = await MakeUnit(Units(h), BaseUnit("WP0804-COUNT", "COUNT", 0));
        var now = DateTimeOffset.UtcNow;
        var scope = new QualityPolicyScopeV1(spec.Version.Body.Product, snapshot.Source.Site, "IPQC", "OPERATION",
            snapshot.Source.Purpose, unit.Reference, "1", "2", usePermitWindow ? fixture.Scope.From : now.AddHours(-1),
            usePermitWindow ? fixture.Scope.Until : now.AddHours(3), null, document.Reference,
            snapshot.Configuration, occurrence.Operation.OccurrenceId, null);
        var binding = new QualityTechnicalBindingV1(scope, spec.Version.Reference, spec.ControlReference, snapshot.Source.Baseline,
            null, snapshot.Source.DispatchId, snapshot.Reservation.Authorization);
        var term = new QualityCharacteristicV1(spec.Version.Body.Requirements.Single().Id, "FULL_COUNT", document.Reference, "ALL", [], null);
        var original = new QualitySourceOriginalV1(scope.Product, scope.Site, scope.Stage, scope.SourceKind, scope.Purpose,
            usePermitWindow ? scope.From : now.AddDays(-1), usePermitWindow ? scope.Until : now.AddDays(1),
            [document.Reference], document.Reference, document.Reference, "NONCONSUMPTIVE", [term], null, scope);
        var terms = await PublishedQualitySource(h, "QUALITY", "QAP-STANDARD-1", original);
        var planInput = new QualityPolicyInputV1("试制工序待检义务", "REQUIRED", [binding], terms, [term], null, null, null);
        // 质量审批方也必须能读取基线所属项目，采用隔离夹具已有的独立项目成员。
        var policyReviewer = fixture.Signed.Snapshot!.PolicyActor!.Value;
        var fixturePolicy = new PolicyFixture(professional, planInput, original, Policies(h, fixture.Files),
            Policies(DecisionActor(h, policyReviewer), fixture.Files));
        var plan = await PolicyStep(fixturePolicy.Author, await PolicyApproved(fixturePolicy, "PLAN", planInput,
            verifyCreateReplay: verifyCreateReplay), "FREEZE");
        await PolicyStep(fixturePolicy.Author, await PolicyApproved(fixturePolicy, "POLICY",
            planInput with { ProfessionalTerms = null, Characteristics = null, Plan = plan.Reference },
            verifyCreateReplay: verifyCreateReplay), "ACTIVATE");

        var source = WorkOrderReleaseIdentityV1.Snapshot(root);
        var part = WorkOrderReleaseIdentityV1.Occurrence(root.RootId, root.SnapshotId, occurrence.Operation.OccurrenceId);
        var map = Leaf(binding, document.Reference, document.Reference, part, "0", "2");
        var members = new[] { new QualityMemberV1("模拟件一", new("0", "1"), document.Reference),
            new QualityMemberV1("模拟件二", new("1", "2"), document.Reference) };
        var population = new QualityPopulationV1(binding, now, "2", document.Reference, [new("0", "2")], "DISCRETE",
            document.Reference, members, document.Reference, true, QualityPolicyOwnerV1.Membership(members));
        var provider = new FinalSources(h, "IPQC", source.Owner)
        {
            Source = new(new(h.Tenant, ScopeEnvironment, "DEMO", source, document.Reference, population), map, null!)
        };
        var quality = Policies(h, fixture.Files, mappedSource: provider, familySource: provider);
        provider.Change = RegisterEmpty(map, document.Reference);
        await QualityNative(h, (access, token) => quality.CommitFamilyControlAsync(h.Db, access, provider.Owner, provider.Change, token));
        return (quality, document.Reference, provider);
    }
}
