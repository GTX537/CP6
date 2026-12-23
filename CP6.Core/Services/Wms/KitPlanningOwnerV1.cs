using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms.Transfer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Text.Json;
using static CP6.Core.Services.Wms.KitCompositionV1;

namespace CP6.Core.Services.Wms;

public sealed partial class KitPlanningOwnerV1
{
    private readonly CP6Context db;
    private readonly OperationsOwnerV1 owner;
    private readonly ScopeAuthorizationFenceV1 scope;
    private readonly QualitySpecificationRuntimeV1 runtime;
    private readonly StockOperationsService stock;
    private readonly TransferRequestOptionsV1 sites;
    private readonly IKitEngineeringV1 engineering;
    private KitCompositionHistoryV1 History => new(db, scope.EnvironmentId, runtime.EvidenceMode);
    private KitPlanningStoreV1 Store => new(db, scope.EnvironmentId);

    public KitPlanningOwnerV1(CP6Context db, OperationsOwnerV1 owner, ScopeAuthorizationFenceV1 scope,
        QualitySpecificationRuntimeV1 runtime, StockOperationsService stock, IOptions<TransferRequestOptionsV1> sites,
        EngineeringBaselineOwnerV1 baselines, InventoryIdentityOwnerV1 inventory, ConfigurationSubstitutionService substitutions)
        : this(db, owner, scope, runtime, stock, sites.Value, new KitEngineeringV1(db, baselines, inventory, substitutions)) { }

    internal KitPlanningOwnerV1(CP6Context db, OperationsOwnerV1 owner, ScopeAuthorizationFenceV1 scope,
        QualitySpecificationRuntimeV1 runtime, StockOperationsService stock, TransferRequestOptionsV1 sites,
        IKitEngineeringV1 engineering)
    {
        this.db = db; this.owner = owner; this.scope = scope; this.runtime = runtime;
        this.stock = stock; this.sites = sites; this.engineering = engineering;
    }

    private async Task<T> Run<T>(bool write, Func<OperationsAccessV1, CancellationToken, Task<T>> body, CancellationToken ct)
    {
        if (!owner.Owns(db) || !scope.Owns(db) || runtime.EvidenceMode is not ("REAL" or "DEMO"))
            throw Fail("KIT_SCOPE_UNAVAILABLE", 503);
        try
        {
            // 复用 Main 对驱动包装异常和提交阶段明确中止的判定。回包丢失不进入重试。
            return await EngineeringIterationService.RetrySerialization(() =>
                owner.ExecuteAsync(OperationsOwnerV1.Kitting, "query", write, async (a, t) =>
                {
                    var lease = await scope.AcquireAsync(t);
                    a.AtCommit(last => scope.ValidateAsync(lease, last));
                    await a.RequireKitPlan(null, null, false, t);
                    return await body(a, t);
                }, ct), ct, retryDeadlock: true);
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404) { throw Hidden(); }
        catch (ScopeAuthorizationExceptionV1 error) { throw Fail(error.Message, error.Status); }
    }

    private async Task Disclose(OperationsAccessV1 a, KitRecordV1 record, CancellationToken ct)
    {
        var v = record.Snapshot;
        await a.RequireKitPlan(v.Creator, v.DepartmentId, false, ct);
        if (v.Recipe.EvidenceMode != runtime.EvidenceMode) throw Hidden();
        var places = await Places(a, false, ct);
        if (!places.Any(p => p.SiteId == v.Recipe.Site.Id)) throw Hidden();
        if (v.Plan is { } plan)
        {
            if (await KitEngineeringV1.ReadUnit(db, a, plan.Conversion.Reference, false, ct) != plan.Conversion)
                throw Hidden();
            if (plan.Inputs.Select(x => x.Place).Concat(plan.Outputs.Select(x => x.Place)).Except(places).Any()) throw Hidden();
            var inventory = await a.SourceAsync(OperationsOwnerV1.Stock, ct);
            await stock.DiscloseKitCut(inventory, plan, ct);
            var definition = await Find(v.Order!.Definition.Id, v.Order.Definition.Version, ct);
            if (definition.Reference != v.Order.Definition) throw Hidden();
            await a.RequireKitPlan(definition.Snapshot.Creator, definition.Snapshot.DepartmentId, false, ct);
        }
        // 解析原件仅对原调用者开放。历史读取不重做当前替代选择。
        foreach (var choice in v.Definition.Substitutions)
        {
            var resolution = v.Recipe.Inputs.SingleOrDefault(x => x.OccurrenceId == choice.OccurrenceId)?.Resolution;
            var saved = await new MainOwnerOperationJournalV1(db).ReadCommitted(ConfigurationSubstitutionStoreV1.Owner,
                choice.OperationId, ct);
            if (saved?.Actor != a.ActorId || saved.Contract != ConfigurationSubstitutionStoreV1.Owner + ".commands" ||
                saved.State != "COMMITTED" || saved.Input == null || !MainOwnerOperationJournalV1.Matches(saved, saved.Input) ||
                JsonSerializer.Deserialize<SubstitutionReceiptV1>(saved.Result) is not { Kind: "RESOLUTION", Resolution.Status: "MATCH" } accepted ||
                accepted.OperationId != choice.OperationId || resolution == null || accepted.Catalogue != resolution.Catalogue ||
                accepted.Resolution.SelectedRuleId != resolution.SelectedRuleId)
                throw Hidden();
        }
        await engineering.Disclose(a, v.Recipe, ct);
    }

    private async Task<KitRecordV1> Find(Guid id, string? version, CancellationToken ct)
    {
        var rows = Store.Rows.Where(x => x.Id == id);
        if (version != null)
        {
            if (!long.TryParse(version, out var n) || n <= 0 || n.ToString(System.Globalization.CultureInfo.InvariantCulture) != version)
                throw Hidden();
            rows = rows.Where(x => x.Revision == n);
        }
        return Store.Open(await rows.OrderByDescending(x => x.Revision).FirstOrDefaultAsync(ct) ?? throw Hidden());
    }

    public Task<KitRecordV1> ReadAsync(Guid id, string? version = null, CancellationToken ct = default) =>
        Run(false, async (a, t) =>
        {
            var value = await Find(id, version, t);
            await Disclose(a, value, t);
            return value with { Composition = (await History.Read(a, value, t))?.Composition };
        }, ct);

    public Task<KitOriginalV1> OriginalAsync(Guid operation, CancellationToken ct = default) =>
        Run(false, async (a, t) => await Store.Recover(operation, a.ActorId, record => Disclose(a, record, t), t) ?? throw Hidden(), ct);

    private static string Permission(string action) => action switch
    {
        "DEFINE" or "CREATE" => "add", "REVISE" or "EDIT" => "edit",
        "ACTIVATE" or "RETIRE" or "APPROVE" => "approve", "PREPARE" => "prepare", "CANCEL" => "cancel",
        _ => throw Fail("KIT_COMMAND_INVALID", 400)
    };

    private static string[] Next(KitSnapshotV1 v) => (v.Kind, v.State) switch
    {
        ("DEFINITION", "DRAFT") => ["REVISE", "ACTIVATE"],
        ("DEFINITION", "ACTIVE") => ["REVISE", "RETIRE"],
        ("DEFINITION", "RETIRED") => ["REVISE"],
        ("ORDER", "DRAFT") => ["EDIT", "PREPARE", "CANCEL"],
        ("ORDER", "PREPARED") => ["APPROVE", "CANCEL"],
        ("ORDER", "APPROVED") => ["CANCEL"],
        _ => []
    };

    public Task<KitSummaryV1[]> ListAsync(string? sku = null, int page = 1, CancellationToken ct = default) =>
        Run(false, async (a, t) =>
        {
            if (page is < 1 or > 100000 || sku?.Length > 100) throw Fail("KIT_QUERY_INVALID", 400);
            var rows = Store.Rows;
            if (!string.IsNullOrEmpty(sku)) rows = rows.Where(x => x.Sku.Contains(sku));
            var heads = rows.GroupBy(x => x.Id).Select(g => new { Id = g.Key, Revision = g.Max(x => x.Revision) });
            var query = from row in rows join head in heads on new { row.Id, row.Revision } equals new { head.Id, head.Revision }
                        orderby row.Sku, row.Id select row;
            var visible = new List<KitSummaryV1>();
            var skip = (page - 1) * 50;
            foreach (var row in await query.ToArrayAsync(t))
            {
                var record = Store.Open(row);
                var v = record.Snapshot;
                try
                {
                    await a.EngineeringObservation(async (observer, token) =>
                    {
                        await Disclose(observer, record, token);
                        return true;
                    }, t);
                }
                catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404) { continue; }
                if (skip-- > 0) continue;
                var actions = new List<string>();
                foreach (var action in Next(v))
                {
                    try
                    {
                        var grant = await a.ActionAsync(OperationsOwnerV1.Kitting, Permission(action), t);
                        await grant.RequireKitPlan(v.Creator, v.DepartmentId, true, t);
                        actions.Add(action);
                    }
                    catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404) { }
                }
                visible.Add(new(record.Reference, v.Kind, row.Sku, v.Definition.Name, v.State,
                    v.Order?.Direction, v.Order?.Quantity, actions.ToArray()));
                if (visible.Count == 50) break;
            }
            return visible.ToArray();
        }, ct);

    public Task<KitOptionsV1> OptionsAsync(int page = 1, CancellationToken ct = default) => Run(false, async (a, t) =>
    {
        if (page is < 1 or > 100000) throw Fail("KIT_QUERY_INVALID", 400);
        var skip = (page - 1) * 200;
        var identities = await a.SourceAsync(OperationsOwnerV1.InventoryIdentity, t);
        var catalogue = new InventoryIdentityStoreV1(db, scope.EnvironmentId);
        await catalogue.Fence(false, t);
        var products = new List<KitOptionV1>();
        foreach (var id in await identities.InventoryIdentities(scope.EnvironmentId).Where(x => x.Kind == "PRODUCT")
            .OrderBy(x => x.Code).ThenBy(x => x.Id).Skip(skip).Take(200).Select(x => x.Id).ToArrayAsync(t))
        {
            var source = await catalogue.Read(id, null, t);
            if (source.Original.State != "APPROVED" || source.Original.EvidenceMode != runtime.EvidenceMode) continue;
            try
            {
                await a.EngineeringObservation(async (observer, token) =>
                {
                    await engineering.DiscloseOption(observer, source.Reference, token);
                    return true;
                }, t);
                products.Add(new(source.Reference, source.Original.Definition.Name, source.Original.Definition.Product!.Baseline));
            }
            catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404 or 412 or 422) { }
        }
        var uom = await a.SourceAsync(OperationsOwnerV1.UomProfile, t);
        var store = new UomProfileStoreV1(db);
        await store.Fence(false, t);
        var units = new List<KitUnitV1>();
        foreach (var id in await uom.UomProfiles().OrderBy(x => x.Code).ThenBy(x => x.Id).Skip(skip).Take(200).Select(x => x.Id).ToArrayAsync(t))
        {
            var unit = await store.Read(id, null, t);
            if (unit.Profile.Enabled == true) units.Add(new(unit.Reference, unit.Profile));
        }
        var stockReader = await a.SourceAsync(OperationsOwnerV1.Stock, t);
        var locations = await Places(a, true, t);
        var pools = await stockReader.InventoryStocks().OrderBy(x => x.Id).Skip(skip).Take(200)
            .Select(x => new KitPoolV1(x.Id, x.ProductCd, x.WarehouseCd, x.LocationCd, x.LotNo)).ToArrayAsync(t);
        var departments = await a.TransferDepartments(t);
        var more = await identities.InventoryIdentities(scope.EnvironmentId).Where(x => x.Kind == "PRODUCT").CountAsync(t) > skip + 200
            || await uom.UomProfiles().CountAsync(t) > skip + 200 || await stockReader.InventoryStocks().CountAsync(t) > skip + 200;
        return new KitOptionsV1(products.ToArray(), units.ToArray(), locations,
            pools.Where(x => locations.Any(l => l.Warehouse == x.Warehouse && l.Location == x.Location)).ToArray(),
            departments.Departments, departments.AllowsUnbound, await ResolutionOptions(a, skip, t), more);
    }, ct);

    private async Task<KitResolutionV1[]> ResolutionOptions(OperationsAccessV1 a, int skip, CancellationToken ct)
    {
        if (engineering is not KitEngineeringV1 native) return [];
        var ids = await db.Database.SqlQuery<Guid>($"""
            SELECT operation_id AS "Value" FROM cp6_main_owner_v1.operations
            WHERE tenant_id={db.CurrentTenantId} AND owner={ConfigurationSubstitutionStoreV1.Owner}
              AND actor_id={a.ActorId} AND state='COMMITTED'
              AND convert_from(result_bytes,'UTF8')::jsonb->>'Kind'='RESOLUTION'
            """).OrderBy(id => id).Skip(skip).Take(200).ToArrayAsync(ct);
        var choices = new List<KitResolutionV1>();
        var journal = new MainOwnerOperationJournalV1(db);
        foreach (var id in ids)
        {
            var saved = await journal.ReadCommitted(ConfigurationSubstitutionStoreV1.Owner, id, ct);
            if (saved?.Input == null || saved.Actor != a.ActorId) continue;
            var query = JsonSerializer.Deserialize<SubstitutionResolveV1>(saved.Input) ?? throw Hidden();
            try
            {
                var choice = await a.EngineeringObservation((reader, token) => native.Choice(reader, query, token), ct);
                choices.Add(choice);
            }
            catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404 or 409 or 412 or 422) { }
        }
        return choices.ToArray();
    }
}
