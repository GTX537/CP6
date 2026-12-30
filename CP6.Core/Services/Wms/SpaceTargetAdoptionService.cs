using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using EI = CP6.Core.Services.Wms.ExecutionIntentStoreV1;
using Reader = CP6.Core.Services.Wms.SpaceTargetDefinitionService.AdoptionReader;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;
using static CP6.Core.Services.Wms.SpaceAdoptionWireV1;
using static CP6.Core.Services.Wms.SpaceTargetDefinitionService;

namespace CP6.Core.Services.Wms;

public sealed partial class SpaceTargetAdoptionService(CP6Context db, OperationsOwnerV1 owner,
    SpaceTargetDefinitionService targets, LocationDraftOwnerV1 initializer, ScopeAuthorizationFenceV1 scope)
{
    private const string CommandOwner = "Main.Wms.SpaceAdoption.Command.v1";
    private const string Contract = "SPACE-ADOPTION/1";
    private readonly ISpaceAdoptionSourceV1? source;
    internal SpaceTargetAdoptionService(CP6Context db, OperationsOwnerV1 owner, SpaceTargetDefinitionService targets,
        LocationDraftOwnerV1 initializer, ScopeAuthorizationFenceV1 scope, ISpaceAdoptionSourceV1? source)
        : this(db, owner, targets, initializer, scope) => this.source = source;

    private Guid Tenant => db.CurrentTenantId;
    private SpaceAdoptionStoreV1 Store => new(db);
    private MainOwnerOperationJournalV1 Journal => new(db);
    private SpaceBinAdoptionParticipantV1 Writer => new(db, targets, initializer);
    private ISpaceAdoptionSourceV1 Source => source ?? throw Unproven();

    private async Task<T> Run<T>(Guid warehouse, bool write, Func<OperationsAccessV1, Reader, CancellationToken, Task<T>> body,
        CancellationToken ct)
    {
        if (!owner.Owns(db) || !scope.Owns(db)) throw Unproven();
        try
        {
            return await EngineeringIterationService.RetrySerialization(() =>
                owner.ExecuteAsync(OperationsOwnerV1.Location, "query", write, async (access, t) =>
                {
                    access.RequireLocationTransaction(db, write);
                    var reader = await targets.OpenAdoptionReader(access, warehouse, t);
                    if (write)
                    {
                        var lease = await scope.AcquireAsync(t);
                        access.AtCommit(c => scope.ValidateAsync(lease, c));
                    }
                    return await body(access, reader, t);
                }, ct), ct, retryDeadlock: true);
        }
        catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404 || e.Message == "PHYSICAL_SITE_UNAVAILABLE")
        { throw Hidden(); }
        catch (ScopeAuthorizationExceptionV1) { throw Unproven(); }
    }

    private static async Task Authorize(OperationsAccessV1 access, Guid warehouse, string action, CancellationToken ct)
    {
        var grant = await access.ActionAsync(OperationsOwnerV1.Warehouse, action, ct);
        var row = (CP6.Entity.DomainModels.Wms.Warehouse)await grant.RequireMaster("warehouses", warehouse, ct);
        grant.RequireWarehouseHierarchyControl(row);
    }

    private static EI.Authority Authority(Guid id) => new("ADOPTION", id);
    private static EI.Evidence Evidence(EngineeringSourceRefV1 r) => new(r.Owner, r.Id, r.Version, r.Digest);
    private static EngineeringSourceRefV1 Reference(EI.Evidence r) => new(r.Owner, r.Id, r.Version, r.Digest);
    private static EI.Plan ProtectionPlan(SpaceAdoptionOriginalV1 item) =>
        new("MASTER_CHANGE", item.Plan.SemanticDigest, item.ScopeDigest,
            [new(SourceOwner, item.Plan.Definition.Id.ToString("D"), "MASTER_CHANGE", item.ScopeDigest,
                [Evidence(item.Plan.Definition), Evidence(item.Envelope.Publication.Approval)])]);

    private async Task<SpaceAdoptionOriginalV1> Disclose(Reader reader, Guid warehouse, Guid canonical, CancellationToken ct)
    {
        var item = await Store.Load(warehouse, canonical, ct);
        if (item.Envelope.Publication.TenantId != Tenant || item.Space.EnvironmentId != scope.EnvironmentId
            || item.Plan.WarehouseId != warehouse || item.WarehouseCode != reader.WarehouseCode) throw Hidden();
        await reader.Definition(item.Plan.Definition, ct);
        return item;
    }

    private async Task CurrentSource(OperationsAccessV1 access, SpaceAdoptionOriginalV1 item, CancellationToken ct,
        EngineeringSourceRefV1? guard = null)
    {
        var p = item.Envelope.Publication;
        if (Source.SandboxId != item.Space.SandboxScopeId) throw Unproven();
        async Task Check(CancellationToken t)
        {
            access.RequireLocationTransaction(db, write: true);
            var proof = await Source.CurrentOwnedAsync(access, Tenant, access.ActorId, item.Plan.RawDigest, t);
            if (proof == null || proof.TenantId != Tenant || proof.ActorId != access.ActorId || proof.Audience != Owner
                || proof.Site != p.Site || proof.Definition != p.Definition || proof.Approval != p.Approval
                || proof.Partition != p.Partition || proof.RawDigest != item.Plan.RawDigest
                || proof.ExpiresAt <= await Now(t)) throw Unproven();
            if (guard != null && !await Source.GuardCurrentOwnedAsync(access, Tenant, item.ExecutionId,
                item.Plan.SemanticDigest, item.ScopeDigest, guard, t)) throw Unproven();
            // 保护原件也可能等待撤销围栏。最后一次等待后再核整份交付的最早到期时刻。
            if (guard != null && Source is IBoundSpaceAdoptionSourceV1 && proof.ExpiresAt <= await Now(t))
                throw Unproven();
        }
        await Check(ct);
        access.AtCommit(Check);
    }

    private Task<DateTimeOffset> Now(CancellationToken ct) =>
        db.Database.SqlQueryRaw<DateTimeOffset>("""SELECT clock_timestamp() AS "Value" """).SingleAsync(ct);

    public Task<Guid[]> ListAsync(Guid warehouse, int page = 1, CancellationToken ct = default)
    {
        if (page < 1 || page > int.MaxValue / 50) throw Invalid();
        return Run(warehouse, false, async (_, reader, t) =>
        {
            var ids = await Store.Page(warehouse, (page - 1) * 50, t);
            foreach (var id in ids) await Disclose(reader, warehouse, id, t);
            return ids;
        }, ct);
    }

    public Task<SpaceAdoptionViewV1> PrecheckAsync(Guid warehouse, Guid canonical, CancellationToken ct = default) =>
        Run(warehouse, false, async (_, reader, t) =>
            await View(reader, await Disclose(reader, warehouse, canonical, t), null, t, verify: true), ct);

    public Task<SpaceAdoptionViewV1> OperationAsync(Guid warehouse, Guid operation, CancellationToken ct = default) =>
        Run(warehouse, false, async (access, reader, t) =>
        {
            var command = await CommandOriginal(access, warehouse, operation, t) ?? throw Hidden();
            return await View(reader, await Disclose(reader, warehouse, command.CanonicalId, t), command, t);
        }, ct);

    internal Task<SpaceAdoptionViewV1> DeliveryAsync(Guid warehouse, Guid operation, CancellationToken ct = default) =>
        Run(warehouse, false, async (_, reader, t) =>
        {
            var delivered = await Store.Delivery(operation, t) ?? throw Hidden();
            return await View(reader, await Disclose(reader, warehouse, delivered.Id, t), null, t);
        }, ct);

    private async Task<SpaceAdoptionCommandV1?> CommandOriginal(OperationsAccessV1 access, Guid warehouse, Guid operation, CancellationToken ct)
    {
        var saved = await Journal.ReadCommitted(CommandOwner, operation, ct);
        if (saved == null) return null;
        if (saved.Actor != access.ActorId || saved.Contract != Contract || saved.State != "COMMITTED"
            || saved.Input == null || saved.Objects.Length != 2 || saved.Objects[0] != warehouse) throw Hidden();
        var c = JsonSerializer.Deserialize<SpaceAdoptionCommandV1>(saved.Input) ?? throw Unproven();
        if (c.OperationId != operation || c.CanonicalId != saved.Objects[1] || !Matches(saved, Encode(c))) throw Unproven();
        return c;
    }

    private sealed record Frame(SpaceAdoptionOriginalV1 Item, EI Store, EI.Intent Intent,
        EI.Binding Binding, EI.ActionView Action, SpaceAdoptionDecisionV1? Decision)
    {
        internal string Tag => $"\"WMSA1:{Item.Plan.CanonicalId:D}:{Intent.Revision}:{Action.Id:D}:{Action.AttemptRevision}\"";
        internal SpaceAdoptionStepV1 Step(string kind) => new(kind, Action.Id, Rev(Action.AttemptRevision), Rev(Intent.Revision));
        internal SpaceAdoptionStepV1? Next => Intent.State switch
        {
            "OPEN" when Item.Check == "READY" => Step("ADOPT"),
            "PREPARING" => Step("LOOKUP_PROTECTION"),
            "READY" => Step("CONTINUE_BUSINESS"),
            "APPLIED" or "SEALED_NO_EFFECT" when Action.State != "SUCCEEDED" => Step(Action.Kind),
            _ => null
        };
        internal SpaceAdoptionStepV1? Abandon => Decision == null ? Step("ABANDON") : null;
    }

    private async Task<Frame> Open(SpaceAdoptionOriginalV1 item, CancellationToken ct)
    {
        var ei = await EI.Open(db, item.Space, Authority(item.Plan.CanonicalId), ct);
        var intent = await ei.Read(ct) ?? throw Unproven();
        if (intent.Id != item.ExecutionId || intent.Plan.CandidateDigest != item.Plan.SemanticDigest
            || intent.Plan.ScopeDigest != item.ScopeDigest) throw Unproven();
        var decision = await Store.Decision(item.Plan.CanonicalId, ct);
        if ((intent.State == "APPLIED") != (decision?.Receipt != null)
            || (intent.State == "SEALED_NO_EFFECT") != (decision?.Closure != null)) throw Unproven();
        var kind = intent.State switch
        {
            "APPLIED" => "CONFIRM_COMMITTED", "SEALED_NO_EFFECT" => "RELEASE_SEALED", _ => "PREPARE"
        };
        var binding = (await ei.Bindings(ct)).Single();
        var action = (await ei.Actions(ct)).Single(a => a.Kind == kind && a.BindingId == binding.Id);
        return new(item, ei, intent, binding, action, decision);
    }

    private async Task<SpaceAdoptionViewV1> View(Reader reader, SpaceAdoptionOriginalV1 item,
        SpaceAdoptionCommandV1? command, CancellationToken ct, bool verify = false) =>
        await View(reader, await Open(item, ct), command, ct, verify);

    // 同一事务只允许打开一次执行会话。原结果核验与普通视图共用该次读取。
    private static async Task<SpaceAdoptionViewV1> View(Reader reader, Frame f,
        SpaceAdoptionCommandV1? command, CancellationToken ct, bool verify)
    {
        var item = f.Item;
        if (f.Decision?.Receipt != null) await reader.Locations(item.Plan.Members.Select(m => m.LocationId).ToArray(), ct);
        var check = item.Check;
        if (verify && f.Decision == null && check == "READY" && !await reader.Current(item.Cut, ct)) check = "STALE";
        var post = f.Intent.State switch
        {
            "APPLIED" => f.Action.State == "SUCCEEDED" ? "CONFIRMED" : "CONFIRM_PENDING",
            "SEALED_NO_EFFECT" => f.Action.State == "SUCCEEDED" ? "RELEASED" : "RELEASE_PENDING",
            _ => "NONE"
        };
        return new(item.Plan, "RECEIVED", check, f.Intent.State, post, f.Tag,
            check == "STALE" ? null : f.Next, f.Abandon, f.Decision?.Receipt, f.Decision?.Closure, command);
    }
}
