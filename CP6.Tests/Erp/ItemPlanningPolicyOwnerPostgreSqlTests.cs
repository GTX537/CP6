using System.Data.Common;
using System.Net;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Plan;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using CP6.Tests.Platform;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private const string PolicyPath = "api/plan/item-policy/owner-v1";
    private static readonly DateTimeOffset PolicyStart = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static ItemPlanningPolicyOwnerV1 PolicyOwner(Harness h, CP6Context? db = null)
    {
        db ??= h.Db;
        var authority = BomAuthority(h, db);
        var http = new HttpContextAccessor { HttpContext = h.Http };
        var permissions = new CurrentPermissionContext(http, new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())),
            db, new PermissionAggregator(db));
        return new(db, new IamAdministrationV1(db, permissions, new EphemeralDataProtectionProvider()), authority,
            new OperationalCatalogueEvidenceAdapter(db, authority, OperationalCatalogueEvidenceAdapter.NativeSource));
    }

    private static async Task GrantPlanningPolicy(Harness h)
    {
        await EngineeringAction(h, "plan-item-policy", "add");
        await EngineeringAction(h, "plan-item-policy", "freeze");
        await EngineeringAction(h, "plan-mrp", "run");
        var menuId = await h.Db.Sys_Menus.Where(menu => menu.MenuKey == "plan-item-policy").Select(menu => menu.MenuId).SingleAsync();
        if (!await h.Db.Sys_RoleMenus.AnyAsync(grant => grant.MenuId == menuId && grant.RoleId == 72))
        {
            h.Db.Sys_RoleMenus.Add(new() { MenuId = menuId, RoleId = 72 });
            await h.Db.SaveChangesAsync();
            h.Db.ChangeTracker.Clear();
        }
    }

    private static async Task<ItemPlanningPolicyScopeV1> SimulatedPolicyScope(Harness h)
    {
        await GrantPlanningPolicy(h);
        var parent = await ChangeScopeRevision(h, await BomParent(h), "SIMULATED WP06-01 技术配置");
        await GrantProductUnitEdit(h);
        await GrantUomProfile(h);
        await EngineeringAction(h, "erp-product", "confirm-engineering");
        await EngineeringAction(h, "space-site", "query");
        const string legal = "SIM-POL";
        await SeedMappingLegalScope(h, legal);
        var unit = await MakeUnit(Units(h), BaseUnit("PC", "COUNT", 8));
        var engineering = await Engineering(h).ReadAsync(parent.Draft.ProductRef!.Id, null);
        var candidate = await MappingCandidate(h, engineering, "SIMPOL");
        var productId = candidate.BusinessRef!.Id;
        await h.Db.ProductMasters.Where(row => row.Id == productId)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.QtyUnit, unit.Profile.Code));
        var product = await ProductIdentity(h).ReadAsync(productId);
        var savedUnit = await ProductUnits(h).BindAsync(new()
        {
            OperationId = Guid.NewGuid(), ProductId = productId, ExpectedBindingVersion = "absent",
            ProductVersion = product.Version, ProfileRef = unit.Reference,
        });
        var mappingOwner = new EngineeringProductMappingService(h.Db, BomAuthority(h));
        var mappingDraft = await mappingOwner.CommandAsync(MappingDraft(candidate with
        {
            BusinessRef = product.Reference, LegalEntity = ProductMappingLegal(legal),
            TechnicalScope = new(parent.Reference, parent.Draft.Configuration!.Reference),
        }));
        var mapping = await ConfirmReviewedMapping(mappingOwner, await mappingOwner.ReadAsync(mappingDraft.ObjectId, mappingDraft.Version));
        Assert.True(mapping.CanAdoptIdentitySite);
        return new(product.Reference, mapping.Candidate.SiteRef!, mapping.Reference, parent.Reference,
            parent.Draft.Configuration!.Reference, unit.Reference, savedUnit.Version, savedUnit.Digest,
            mapping.Candidate.Purpose, "SIMULATED-R1-CALCULATION", "SIMULATED-SOURCE-A");
    }

    private static ItemPlanningPolicyDraftV1 PolicyDraft(ItemPlanningPolicyScopeV1 scope) =>
        new(scope, PolicyStart, null, 2, 7.12500001m, 20.00300001m, 1, null, null);

    [CurrentPermissionPostgresFact]
    public async Task ItemPlanningPolicy_uses_exact_scope_preserves_original_run_and_reports_unproven_input()
    {
        await using var h = await Seed();
        var scope = await SimulatedPolicyScope(h);
        var owner = PolicyOwner(h);
        var choices = await owner.Choices(scope.Product.Id, scope.Product.Version, default);
        Assert.Equal(scope.Mapping, Assert.Single(choices).Scope.Mapping);
        var point = new ItemPlanningPolicyPointV1(scope, PolicyStart);
        Assert.Equal("MISSING", (await owner.Preview(point, default)).Status);
        Assert.Equal("PLAN_POLICY_MISSING", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => owner.Capture(new(Guid.NewGuid(), point, Guid.NewGuid(), Guid.NewGuid()), default))).Message);

        var firstDraft = await owner.Save(new(Guid.NewGuid(), null, PolicyDraft(scope) with { LeadDays = null }), default);
        Assert.Equal("PLAN_POLICY_LEAD_REQUIRED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => owner.Freeze(new(Guid.NewGuid(), firstDraft.VersionId, firstDraft.Control!.Value, null), default))).Message);
        var draft = await owner.Save(new(Guid.NewGuid(), firstDraft.Control, PolicyDraft(scope)), default);
        Assert.Equal("MISSING", (await owner.Preview(point, default)).Status);
        var frozen = await owner.Freeze(new(Guid.NewGuid(), draft.VersionId, draft.Control!.Value, null), default);
        var match = await owner.Preview(point, default);
        Assert.Equal(frozen.VersionId, match.Version!.Id);
        Assert.Equal(20.00300001m, match.Version.Content.SafetyStock);
        Assert.Equal(7.12500001m, match.Version.Content.LeadDays);
        var runRequest = new ItemPlanningPolicyRunV1(Guid.NewGuid(), point with { At = PolicyStart.AddDays(3) },
            frozen.VersionId, frozen.Control!.Value);
        var run = await owner.Capture(runRequest, default);
        Assert.Equal(frozen.VersionId, run.VersionId);

        var other = await owner.Save(new(Guid.NewGuid(), frozen.Control, PolicyDraft(scope) with
            { From = PolicyStart.AddDays(2), Until = PolicyStart.AddDays(5), SafetyStock = 5m }), default);
        Assert.Equal("PLAN_POLICY_CONFLICT", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => owner.Freeze(new(Guid.NewGuid(), other.VersionId, other.Control!.Value, null), default))).Message);
        var successor = await owner.Freeze(new(Guid.NewGuid(), other.VersionId, other.Control!.Value, frozen.VersionId), default);
        Assert.Equal(frozen.VersionId, (await owner.Preview(point with { At = PolicyStart.AddDays(2).AddTicks(-10) }, default)).Version!.Id);
        Assert.Equal(successor.VersionId, (await owner.Preview(point with { At = PolicyStart.AddDays(2) }, default)).Version!.Id);
        Assert.Equal(frozen.VersionId, (await owner.Preview(point with { At = PolicyStart.AddDays(5) }, default)).Version!.Id);
        Assert.Equal(run, await owner.Capture(runRequest, default));
        Assert.Equal("PLAN_POLICY_CONTROL_CHANGED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => owner.Capture(runRequest with { OperationId = Guid.NewGuid() }, default))).Message);
        Assert.Equal(run, await owner.Original(run.OperationId, default));
        Assert.Equal(frozen.VersionId, await h.Db.Database.SqlQuery<Guid>($"""
            SELECT version_id AS "Value" FROM cp6_plan_policy_v1.runs WHERE tenant_id={h.Tenant} AND id={run.OperationId}
            """).SingleAsync());
        var wrongActivity = point with { Scope = scope with { Activity = "SIMULATED-OTHER" } };
        Assert.Equal("MISSING", (await owner.Preview(wrongActivity, default)).Status);
        var wrongUnit = point with { Scope = scope with { UnitBindingDigest = new string('0', 64) } };
        Assert.Equal("PLAN_POLICY_UNIT_UNKNOWN", (await owner.Preview(wrongUnit, default)).Reason);
        Assert.Equal("PLAN_POLICY_UNIT_UNKNOWN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => owner.Capture(runRequest with { OperationId = Guid.NewGuid(), Point = wrongUnit }, default))).Message);

        // 模拟隔离库中已存在的重叠原件，验证读取侧也拒绝拼接或挑选首行。
        var competing = match.Version with { Id = Guid.NewGuid(), PreviousControl = successor.VersionId };
        var scopeKey = ItemPlanningPolicyRulesV1.ScopeKey(scope);
        var store = new ItemPlanningPolicyStoreV1(h.Db);
        await store.Append(scopeKey, 99, competing,
            [new(frozen.VersionId, PolicyStart, null), new(competing.Id, PolicyStart, null)], default);
        Assert.Equal("CONFLICT", (await owner.Preview(point, default)).Status);
        Assert.Equal("PLAN_POLICY_CONFLICT", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => owner.Capture(runRequest with { OperationId = Guid.NewGuid() }, default))).Message);
    }

    private sealed class LostPolicyCommitResponse : DbTransactionInterceptor
    {
        internal bool Armed { get; set; }
        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            if (!Armed) return Task.CompletedTask;
            Armed = false;
            throw new IOException("SIMULATED WP06-01 COMMIT 已完成但响应丢失");
        }
    }

    private sealed class AbortPolicyCommitOnce : DbTransactionInterceptor
    {
        internal bool Aborted { get; private set; }

        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
            TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (Aborted) return result;
            Aborted = true;
            await using var command = transaction.Connection!.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DO $$ BEGIN RAISE EXCEPTION 'SIMULATED WP06-01' USING ERRCODE='40001'; END $$";
            await command.ExecuteNonQueryAsync(cancellationToken);
            return result;
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task ItemPlanningPolicy_two_connections_freeze_once_and_recover_the_original_after_lost_commit()
    {
        await using var h = await Seed();
        var scope = await SimulatedPolicyScope(h);
        var draft = await PolicyOwner(h).Save(new(Guid.NewGuid(), null, PolicyDraft(scope)), default);
        var request = new ItemPlanningPolicyFreezeV1(Guid.NewGuid(), draft.VersionId, draft.Control!.Value, null);
        var lost = new LostPolicyCommitResponse { Armed = true };
        await using var first = server.Context(new TenantContext { CurrentTenantId = h.Tenant }, null, lost);
        var firstOwner = PolicyOwner(h, first);
        var outcome = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => firstOwner.Freeze(request, default));
        Assert.Equal("IAM_OPERATION_UNKNOWN", outcome.Message);

        await using var second = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var secondOwner = PolicyOwner(h, second);
        var original = await secondOwner.Original(request.OperationId, default);
        Assert.Equal(original, await secondOwner.Freeze(request, default));
        Assert.Equal("PLAN_POLICY_CONTROL_CHANGED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            secondOwner.Freeze(request with { OperationId = Guid.NewGuid() }, default))).Message);
        var newerDraft = await secondOwner.Save(new(Guid.NewGuid(), original.Control,
            PolicyDraft(scope) with { From = PolicyStart.AddDays(10) }), default);
        var race = new ItemPlanningPolicyFreezeV1(Guid.NewGuid(), newerDraft.VersionId, newerDraft.Control!.Value, original.VersionId);
        var other = race with { OperationId = Guid.NewGuid() };
        var attempts = await Task.WhenAll(Record.ExceptionAsync(() => firstOwner.Freeze(race, default)),
            Record.ExceptionAsync(() => secondOwner.Freeze(other, default)));
        Assert.Single(attempts, result => result == null);
        Assert.Equal("PLAN_POLICY_CONTROL_CHANGED", Assert.IsType<OrderPriceCorrectionException>(Assert.Single(attempts.OfType<Exception>())).Message);
        var history = await PolicyOwner(h).History(scope, null, default);
        Assert.Equal(2, history.Versions.Count(version => version.State == "FROZEN"));
        Assert.Equal(original, await PolicyOwner(h).Original(request.OperationId, default));
        var abort = new AbortPolicyCommitOnce();
        await using var retryDb = server.Context(new TenantContext { CurrentTenantId = h.Tenant }, null, abort);
        var retryRequest = new ItemPlanningPolicySaveV1(Guid.NewGuid(), history.Control, PolicyDraft(scope));
        var retried = await PolicyOwner(h, retryDb).Save(retryRequest, default);
        Assert.True(abort.Aborted);
        Assert.Equal(retried, await PolicyOwner(h).Original(retryRequest.OperationId, default));
        Assert.Equal(history.Versions.Length + 1, (await PolicyOwner(h).History(scope, null, default)).Versions.Length);
    }

    [CurrentPermissionPostgresFact]
    public async Task ItemPlanningPolicy_http_read_revocation_and_cross_tenant_match_the_missing_key_body()
    {
        await using var h = await Seed();
        var scope = await SimulatedPolicyScope(h);
        var request = new ItemPlanningPolicySaveV1(Guid.NewGuid(), null, PolicyDraft(scope));
        await using var host = await StartCatalogue(h);
        var cookies = await Login(host, h);
        using var saved = await host.Send(OperationsRequest(cookies, HttpMethod.Post, $"{PolicyPath}/drafts", request));
        Assert.True(saved.IsSuccessStatusCode, await OperationsFailure(saved));
        var json = await saved.Content.ReadAsStringAsync();
        using var body = JsonDocument.Parse(json);
        var id = body.RootElement.GetProperty("data").GetProperty("versionId").GetGuid();

        async Task<string> Missing(Dictionary<string, string> session, HttpMethod method, string path, object? input = null)
        {
            using var reply = await host.Send(OperationsRequest(session, method, path, input));
            Assert.Equal(HttpStatusCode.NotFound, reply.StatusCode);
            return await reply.Content.ReadAsStringAsync();
        }

        var key = request.OperationId;
        var originalPath = $"{PolicyPath}/operations/{key:D}";
        var missing = await Missing(cookies, HttpMethod.Get, $"{PolicyPath}/operations/{Guid.NewGuid():D}");
        using (var replay = await host.Send(OperationsRequest(cookies, HttpMethod.Get, originalPath)))
            Assert.Equal(json, await replay.Content.ReadAsStringAsync());
        using (var uppercase = await host.Send(OperationsRequest(cookies, HttpMethod.Get, $"{PolicyPath}/operations/{key.ToString("D").ToUpperInvariant()}")))
            Assert.Equal(json, await uppercase.Content.ReadAsStringAsync());

        var planMenu = await h.Db.Sys_Menus.Where(menu => menu.MenuKey == "plan-item-policy").Select(menu => menu.MenuId).SingleAsync();
        await h.Db.Sys_RoleActions.Where(action => action.MenuId == planMenu && action.ActionCode == "add").ExecuteDeleteAsync();
        using (var replay = await host.Send(OperationsRequest(cookies, HttpMethod.Post, $"{PolicyPath}/drafts", request)))
            Assert.Equal(json, await replay.Content.ReadAsStringAsync());
        using (var denied = await host.Send(OperationsRequest(cookies, HttpMethod.Post, $"{PolicyPath}/drafts", request with { OperationId = Guid.NewGuid() })))
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        await using var foreign = await Seed();
        await GrantPlanningPolicy(foreign);
        await GrantProductIdentity(foreign);
        var foreignCookies = await Login(host, foreign);
        Assert.Equal(missing, await Missing(foreignCookies, HttpMethod.Get, originalPath));
        Assert.Equal(missing, await Missing(foreignCookies, HttpMethod.Post, $"{PolicyPath}/drafts",
            request with { OperationId = Guid.NewGuid() }));

        var menuId = await h.Db.Sys_Menus.Where(menu => menu.MenuKey == "erp-uom-profile").Select(menu => menu.MenuId).SingleAsync();
        await h.Db.Sys_Menus.Where(menu => menu.MenuId == menuId).ExecuteUpdateAsync(change => change.SetProperty(menu => menu.Enable, false));
        Assert.Equal(missing, await Missing(cookies, HttpMethod.Get, originalPath));
        Assert.Equal(missing, await Missing(cookies, HttpMethod.Get, $"{PolicyPath}/versions/{id:D}"));
        Assert.Equal(missing, await Missing(cookies, HttpMethod.Post, $"{PolicyPath}/drafts", request));
        Assert.Equal(missing, await Missing(cookies, HttpMethod.Post, $"{PolicyPath}/drafts",
            request with { Draft = request.Draft with { LeadDays = 87m } }));
        await h.Db.Sys_Menus.Where(menu => menu.MenuId == menuId).ExecuteUpdateAsync(change => change.SetProperty(menu => menu.Enable, true));
        using var recovered = await host.Send(OperationsRequest(cookies, HttpMethod.Get, originalPath));
        Assert.Equal(json, await recovered.Content.ReadAsStringAsync());
    }
}
