using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.MaterialValuesV1;

namespace CP6.Core.Services.Mes;

public sealed partial class IpqcOwnerV1(CP6Context db, OperationsOwnerV1 owner, ScopeAuthorizationFenceV1 fence,
    QualitySpecificationRuntimeV1 runtime, ProductionExecutionOwnerV1 execution, QualityPolicyOwnerV1 quality,
    IpqcParticipantV1 participant, IEnumerable<IIpqcEligibilitySourceV1>? eligibilitySources = null)
{
    private IpqcStoreV1 Store => new(db, fence.EnvironmentId, runtime.EvidenceMode);
    private const string Resolve = "ipqc.resolve", Bind = "ipqc.bind";
    private static OrderPriceCorrectionException Missing() => Error("RESOURCE_NOT_FOUND", 404);

    private async Task<T> Run<T>(Guid root, string action, bool write,
        Func<OperationsAccessV1, CancellationToken, Task<T>> body, CancellationToken ct)
    {
        if (!owner.Owns(db) || !fence.Owns(db) || runtime.EvidenceMode is not ("REAL" or "DEMO")) throw Unavailable();
        try
        {
            return await EngineeringIterationService.RetrySerialization(() =>
                owner.ExecuteAsync(OperationsOwnerV1.Quality, "query", write, async (a, t) =>
                {
                    var lease = await fence.AcquireAsync(t);
                    a.AtCommit(last => fence.ValidateAsync(lease, last));
                    await EngineeringBaselineSourceFenceV1.Begin(db, t);
                    var planner = await a.ActionAsync(OperationsOwnerV1.Quality, action, t);
                    await a.RequireWorkOrderIdentity(root, t);
                    await planner.RequireWorkOrderIdentity(root, t);
                    a.AtCommit(last => a.RequireWorkOrderIdentity(root, last));
                    planner.AtCommit(last => planner.RequireWorkOrderIdentity(root, last));
                    await execution.CheckWorkOrderAccess(a, root, t);
                    return await body(a, t);
                }, ct), ct, retryDeadlock: true);
        }
        catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404) { throw Missing(); }
        catch (ScopeAuthorizationExceptionV1 e) when (e.Status is 403 or 404) { throw Missing(); }
        catch (ScopeAuthorizationExceptionV1 e) { throw Error(e.Message, e.Status); }
    }

    // 登记、解析和建单可能分三次提交。每次在来源持有的工单写门内复查，已提交的原件仍可查回。
    private async Task RequireNoLegacyInspection(OperationsAccessV1 access, Guid root, CancellationToken ct)
    {
        var work = await access.WorkOrders().SingleAsync(w => w.Id == root, ct);
        if (await db.QualityInspections.AsNoTracking().AnyAsync(q => q.WorkOrderNo == work.WorkOrderNo, ct))
            throw Error("FAMILY_PROOF_INCOMPLETE");
    }

    // F04 必须先独立提交。没有已登记来源时，先核实完整覆盖及历史写者，再签发首次目录。
    internal async Task Register(OperationsAccessV1 a, IpqcAdmissionV1 source, CancellationToken ct)
    {
        if (await Store.Registered(source, ct)) return;
        var family = source.Family;
        var population = source.Cut.Population;
        if (population.Membership != QualityPolicyOwnerV1.Membership(population.Members) ||
            population.UnitKind == "DISCRETE" && population.Members.LongLength != Number(population.PopulationQuantity) ||
            !Equal(QualityEffectCoordinatesV1.Image(source.Mapping, source.Local, n => n, population.UnitKind == "DISCRETE"),
                population.Ranges)) throw Error("INCOMPLETE_POPULATION");
        await RequireNoLegacyInspection(a, source.Source.Key.RootId, ct);
        if (await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_ipqc_v1.tasks WHERE tenant_id={db.CurrentTenantId}
                    AND environment_id={fence.EnvironmentId} AND mode={runtime.EvidenceMode}
                    AND source_id={source.Source.Head.Id} AND stage={family.Stage}) AS "Value"
                """).SingleAsync(ct)) throw Error("FAMILY_PROOF_INCOMPLETE");
        var previous = await Store.Predecessor(source, ct);
        var change = participant.AuthorizeRegistration(Guid.NewGuid(), previous);
        var cut = await quality.CommitFamilyControlAsync(db, a, IpqcParticipantV1.TaskOwner, change, ct);
        if (cut.Revision != change.ExpectedDirectory + 1 || cut.Key != family ||
            cut.Heads.Length != (previous?.Heads.Length ?? 0) + change.Replacements.Length ||
            cut.MembershipProof != population.MemberSet) throw Error("FAMILY_PROOF_INCOMPLETE");
        await Store.Register(a, source, cut, ct);
    }

    public async Task<IpqcResolutionV1> ResolveAsync(IpqcResolveV1 command, CancellationToken ct = default)
    {
        if (command?.Source == null || command.OperationId == Guid.Empty) throw Error("IPQC_COMMAND_INVALID", 400);
        command = OperationsOwnerV1.Freeze(command);
        var root = command.Source.RootId;
        var input = Bytes(command);
        var previous = await Run<IpqcResolutionV1?>(root, Resolve, true, async (a, t) =>
        {
            var old = await Store.Original<IpqcResolutionV1>(root, command.OperationId, a.ActorId, "I03", t);
            if (old != null)
            {
                await VerifyResolution(a, old, false, t);
                await Store.Match(command.OperationId, input, t);
                return old;
            }
            var source = await Source(a, command.Source, true, t);
            await Register(a, source, t);
            return null;
        }, ct);
        if (previous != null) return previous;
        return await Run(root, Resolve, true, async (a, t) =>
        {
            var source = await Source(a, command.Source, true, t);
            return await ResolveRegistered(a, command, source, t);
        }, ct);
    }

    internal async Task<IpqcResolutionV1> ResolveRegistered(OperationsAccessV1 a, IpqcResolveV1 command,
        IpqcAdmissionV1 source, CancellationToken t)
    {
        var root = command.Source.RootId;
        var input = Bytes(command);
        if (!await Store.Registered(source, t)) throw Error("FAMILY_CURRENT_UNAVAILABLE");
        var old = await Store.Original<IpqcResolutionV1>(root, command.OperationId, a.ActorId, "I03", t);
        if (old != null)
        {
            await Store.Match(command.OperationId, input, t);
            await VerifyOriginal(a, old, source, t);
            return old;
        }
        await RequireNoLegacyInspection(a, root, t);
        var selected = await quality.ResolveMappedSourceAsync(db, a, source.Source.Head, source.Source.Mapping,
            source.Mapping.PartKey, source.Local, null, true, t);
        if (selected.Context is not { } context || selected.OriginalDigest == null ||
            selected.Resolution.Policy != source.Policy || selected.Resolution.Plan != source.Plan)
            throw Error(selected.Resolution.Reason ?? "EXPECTED_MISMATCH");
        var instance = IpqcPlanBuilderV1.Freeze(command.OperationId, source, context, selected.Resolution, selected.OriginalDigest);
        var original = new IpqcResolutionV1(command.OperationId, source.Source, context, selected.Resolution,
            selected.OriginalDigest, instance, "");
        var result = original with { Digest = Digest(original) };
        await Store.Hold("command", command.OperationId.ToString("D"), t);
        await Store.Save(a, command.OperationId, input, result, null, t);
        return result;
    }

    private async Task VerifyOriginal(OperationsAccessV1 a, IpqcResolutionV1 original, IpqcAdmissionV1 source, CancellationToken ct)
    {
        if (!Equal(original.Source, source.Source) || original.Digest != Digest(original with { Digest = "" }) ||
            !await Store.Registered(source, ct)) throw Hidden();
        var read = await quality.ReadResolutionOriginalAsync(db, a, original.OriginalDigest, ct) ?? throw Hidden();
        if (!Equal(read.Context, original.Context) || !Equal(read.Resolution, original.Resolution)) throw Unavailable();
    }

    private async Task<IpqcAdmissionV1> VerifyResolution(OperationsAccessV1 a, IpqcResolutionV1 original, bool current, CancellationToken ct)
    {
        var source = await Source(a, original.Source.Key, current, ct);
        await VerifyOriginal(a, original, source, ct);
        return source;
    }

    internal static string Business(IpqcResolutionV1 resolution) =>
        Digest(new { resolution.Source.Head, resolution.Source.Mapping, resolution.OriginalDigest, cycle = 1 });

    private static QualityEffectIdentityV1 Effect(Guid id, QualityEffectMappingV1 mapping) =>
        new(IpqcParticipantV1.TaskOwner, id.ToString("D"), "TASK_CONTEXT_BIND", mapping.Source, mapping.PartKey);

    public Task<IpqcTaskV1> BindAsync(IpqcBindV1 command, CancellationToken ct = default)
    {
        if (command?.Source == null || command.OperationId == Guid.Empty || command.ResolutionId == Guid.Empty ||
            !Hex(command.ResolutionDigest)) throw Error("IPQC_COMMAND_INVALID", 400);
        command = OperationsOwnerV1.Freeze(command);
        var root = command.Source.RootId;
        var input = Bytes(command);
        return Run(root, Bind, true, async (a, t) =>
        {
            var old = await Store.Original<IpqcTaskV1>(root, command.OperationId, a.ActorId, "I05", t);
            if (old != null)
            {
                await VerifyTask(a, old, t);
                await Store.Match(command.OperationId, input, t);
                return old;
            }
            return await BindRegistered(a, command, () => Source(a, command.Source, true, t), t);
        }, ct);
    }

    internal async Task<IpqcTaskV1> BindRegistered(OperationsAccessV1 a, IpqcBindV1 command,
        Func<Task<IpqcAdmissionV1>> loadSource, CancellationToken t)
    {
        var root = command.Source.RootId;
        var input = Bytes(command);
        var resolution = await Store.Original<IpqcResolutionV1>(root, command.ResolutionId, a.ActorId, "I03", t)
            ?? throw Hidden();
        var source = await loadSource();
        await VerifyOriginal(a, resolution, source, t);
        if (resolution.Digest != command.ResolutionDigest) throw Error("EXPECTED_MISMATCH");
        if (resolution.Resolution.Mode != "REQUIRED" || resolution.PlanInstance is not { } instance ||
            resolution.Context.FamilyId is not { } family) throw Error("TASK_NOT_REQUIRED", 422);
        var existing = await Store.Existing(source, t);
        if (existing != null)
        {
            // 新运输别名仍须核全部当前门。复用既有任务，不另写策略使用事实。
            var checkedSource = await quality.ResolveMappedSourceAsync(db, a, source.Source.Head, source.Source.Mapping,
                source.Mapping.PartKey, source.Local, QualityPolicyRules.Digest(resolution.Context), false, t);
            if (!Equal(checkedSource.Context, resolution.Context) || !Equal(checkedSource.Resolution, resolution.Resolution))
                throw Error("EXPECTED_MISMATCH");
            await VerifyUse(a, existing, t);
            await Store.Hold("command", command.OperationId.ToString("D"), t);
            var replay = await Store.Original<IpqcTaskV1>(root, command.OperationId, a.ActorId, "I05", t);
            if (replay != null) await Store.Match(command.OperationId, input, t);
            else await Store.Save(a, command.OperationId, input, existing.Resolution, existing, t);
            return replay ?? existing;
        }
        await RequireNoLegacyInspection(a, root, t);
        var id = Guid.NewGuid();
        var effect = Effect(id, source.Mapping);
        var digest = Business(resolution);
        participant.AuthorizeEffect(effect, digest);
        var guard = await quality.PolicyFinalGuardAsync(db, a, source.Source.Head, source.Source.Mapping, effect,
            source.Local, QualityPolicyRules.Digest(resolution.Context), source.Policy, resolution.Resolution.Catalog, digest, t);
        if (guard.Decision.OriginalDigest != resolution.OriginalDigest || !Equal(guard.Decision.Resolution, resolution.Resolution))
            throw Error("EXPECTED_MISMATCH");
        await Store.Hold("task", family, t);
        var roster = resolution.Resolution.Sampling ?? throw Error("UNSUPPORTED_PLAN", 422);
        var slots = IpqcPlanBuilderV1.Slots(id, source.Cut.Population, resolution.Resolution);
        var task = new IpqcTaskV1(id, "1", "OPEN", 1, family, source.Source, resolution, instance,
            source.Cut.Population, source.Requirements, roster, slots, "");
        task = task with { Digest = Digest(task) };
        await Store.Append(a, command.OperationId, task, t);
        await Store.Hold("command", command.OperationId.ToString("D"), t);
        await Store.Save(a, command.OperationId, input, resolution, task, t);
        await quality.RecordUseAsync(db, a, guard, t);
        return task;
    }

    private async Task VerifyUse(OperationsAccessV1 a, IpqcTaskV1 task, CancellationToken ct)
    {
        var effect = Effect(task.Id, task.Resolution.Context.Mapping);
        var use = await quality.OriginalUseAsync(db, a, effect, ct) ?? throw Hidden();
        if (use.BusinessDigest != Business(task.Resolution) || use.Guard.ResolutionDigest != task.Resolution.OriginalDigest ||
            !Equal(use.TaskContext, task.Resolution.Context) || !Equal(use.Resolution, task.Resolution.Resolution))
            throw Unavailable();
    }

    private async Task<IpqcTaskV1> VerifyTask(OperationsAccessV1 a, IpqcTaskV1 task, CancellationToken ct)
    {
        await VerifyResolution(a, task.Resolution, false, ct);
        await VerifyUse(a, task, ct);
        return task;
    }

    public Task<IpqcTaskV1> ReadAsync(Guid root, Guid id, string revision, CancellationToken ct = default) =>
        Run(root, Bind, false, async (a, t) =>
        {
            if (!Version(revision)) throw Hidden();
            var first = await VerifyTask(a, await Store.Read(root, id, false, t), t);
            if (revision == "1") return first;
            var number = long.Parse(revision, System.Globalization.CultureInfo.InvariantCulture);
            var history = await Store.History(root, id, t);
            var row = history.SingleOrDefault(x => x.Revision == number) ?? throw Hidden();
            VerifyIdentity(first, row);
            var next = WithRetests(first, history.TakeWhile(r => r.Revision <= number)) with
                { State = row.State, Revision = revision, Digest = "" };
            return next with { Digest = Digest(next) };
        }, ct);

    public Task<IpqcTaskV1> OriginalAsync(Guid root, Guid operation, CancellationToken ct = default) =>
        Run(root, Bind, false, async (a, t) => await VerifyTask(a,
            await Store.Original<IpqcTaskV1>(root, operation, a.ActorId, "I05", t) ?? throw Hidden(), t), ct);

    public Task<IpqcResolutionV1> ResolutionAsync(Guid root, Guid operation, CancellationToken ct = default) =>
        Run(root, Resolve, false, async (a, t) =>
        {
            var original = await Store.Original<IpqcResolutionV1>(root, operation, a.ActorId, "I03", t) ?? throw Hidden();
            await VerifyResolution(a, original, false, t);
            return original;
        }, ct);
}
