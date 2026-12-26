using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using static CP6.Core.Services.Mes.MaterialValuesV1;

namespace CP6.Core.Services.Mes;

// 下达质量上下文的 Origin 是已提交制造快照。按当前读者重核对象，不借用原提交者的权限。
public sealed class IpqcSnapshotReaderV1(CP6Context db, OperationsOwnerV1 owner, ScopeAuthorizationFenceV1 fence,
    QualitySpecificationRuntimeV1 runtime) : IQualityPolicyEvidenceSourceV1
{
    public string SourceOwner => WorkOrderService.SnapshotJournal;

    public async Task<bool> CanReadOriginalAsync(CP6Context transaction, Guid actor, Guid environment, string mode,
        EngineeringSourceRefV1 reference, CancellationToken ct)
    {
        if (!ReferenceEquals(db, transaction) || !owner.Owns(db) || !fence.Owns(db) || db.Database.CurrentTransaction == null ||
            environment != fence.EnvironmentId || mode != runtime.EvidenceMode || !Exact(reference, SourceOwner) ||
            reference.Version != "1") return false;
        var access = new OperationsAccessV1(db, owner, await owner.AuthorityAsync(OperationsOwnerV1.Mes, "query", ct));
        if (access.ActorId != actor) return false;
        var journal = new MainOwnerOperationJournalV1(db);
        var row = await journal.ReadCommitted(SourceOwner, reference.Id, ct);
        if (row?.Objects is not [var root] || Hash(row.Result) != reference.Digest) return false;
        await access.RequireWorkOrderIdentity(root, ct);
        var entry = await journal.ReadCommitted(WorkOrderService.IntakeJournal, root, ct);
        if (entry == null) return false;
        var receipt = WorkOrderService.DecodeIntake(entry, root, entry.Actor);
        if (receipt.SnapshotId != reference.Id || receipt.SnapshotDigest != reference.Digest) return false;
        var snapshot = await WorkOrderService.ReadIntakeSnapshot(journal, receipt, entry.Actor, ct, committedOnly: true);
        await owner.ValidateFinalAuthorityAsync(access, actor, ct);
        return snapshot.Source.ExpectedScope == new ExecutionIntentScope(db.CurrentTenantId, entry.Actor, environment, mode);
    }
}

// 唯一制造来源适配器。只接受本次原生事务内经来源 Owner 持门的投影。
// 事务之外不保留准入，F02 和查回均从业务表复读，不以进程内标志证明业务写入。
public sealed class IpqcParticipantV1(CP6Context db) : IQualityMappedSourceV1, IQualityPolicyEvidenceSourceV1,
    IQualityFamilyChangeSourceV1, IQualityConsumerResultSourceV1
{
    internal const string Issuer = "Main.Mes.IpqcSource.v1";
    internal const string TaskOwner = "QA-IPQC";
    public string SourceOwner => Issuer;
    public string Owner => TaskOwner;
    public string Consumer => TaskOwner;
    public string EffectContract => "QA-POL-01/R1";

    private sealed record Held(IDbContextTransaction Transaction, Guid Actor, IpqcAdmissionV1 Admission, bool Current);
    private Held? held;
    private QualityFamilyChangeV1? change;
    private QualityEffectIdentityV1? effect;
    private string? business;

    internal void Admit(OperationsAccessV1 caller, IpqcAdmissionV1 source, bool current)
    {
        if (!caller.OwnsContext(db) || db.Database.CurrentTransaction is not { } tx ||
            current && !caller.HoldsWriteFence || source.Cut.TenantId != db.CurrentTenantId) throw Unavailable();
        held = new(tx, caller.ActorId, source, current);
        change = null;
        effect = null;
        business = null;
    }

    private IpqcAdmissionV1? Grant(CP6Context transaction, Guid actor, Guid environment, string mode, bool current)
    {
        if (held is not { } h || !ReferenceEquals(db, transaction) || !ReferenceEquals(h.Transaction, db.Database.CurrentTransaction)
            || h.Actor != actor || current && !h.Current || h.Admission.Cut.TenantId != db.CurrentTenantId ||
            h.Admission.Cut.EnvironmentId != environment || h.Admission.Cut.Mode != mode) return null;
        return h.Admission;
    }

    internal QualityFamilyChangeV1 AuthorizeRegistration(Guid request, QualityFamilyCutV1? previous)
    {
        var a = held is { Current: true } h ? h.Admission : throw Hidden();
        // 续登只记录本次来源覆盖。QAP 在下一笔事务独立追加待检义务，旧成员不做替换。
        QualityFamilyHeadV1[] additions = previous == null ? [] :
            [new(Digest(new { registration = a.Source.Head, a.Source.Mapping }), 1, null, "REGISTERED_NO_TASK",
                a.Cut.Population.Ranges, a.Source.Head, null, [])];
        return change = new(request, a.Family, a.Mapping.CanonicalUnit, previous?.Revision ?? 0, "REGISTER", a.Source.Head,
            a.Cut.Population.MemberSet, additions, previous?.LegacyBackfill ?? "NOT_REQUIRED_PROVEN");
    }

    public Task<QualityAuthorizedFamilyChangeV1?> HoldAuthorizedChangeAsync(CP6Context transaction, Guid actor,
        Guid environment, string mode, Guid requestKey, CancellationToken ct) =>
        Task.FromResult(Grant(transaction, actor, environment, mode, true) != null && change?.RequestKey == requestKey
            ? new QualityAuthorizedFamilyChangeV1(change, db.Database.CurrentTransaction!, db.CurrentTenantId, environment, mode) : null);

    public Task<QualityPolicySourceCutV1?> ReadAuthorizedCurrentAsync(CP6Context transaction, Guid reader, Guid environmentId,
        string mode, EngineeringSourceRefV1 source, CancellationToken ct)
    {
        var a = Grant(transaction, reader, environmentId, mode, true);
        return Task.FromResult(a?.Source.Head == source ? a?.Cut : null);
    }

    public Task<QualityMappedSourceCutV1?> HoldMappingAsync(CP6Context transaction, Guid actor, Guid environment,
        string mode, EngineeringSourceRefV1 source, string partKey, CancellationToken ct)
    {
        var a = Grant(transaction, actor, environment, mode, true);
        return Task.FromResult(a != null && a.Source.Head == source && a.Mapping.PartKey == partKey
            ? new QualityMappedSourceCutV1(a.Cut, a.Mapping, db.Database.CurrentTransaction!) : null);
    }

    public Task<bool> CanReadOriginalAsync(CP6Context transaction, Guid actor, Guid environment, string mode,
        EngineeringSourceRefV1 reference, CancellationToken ct)
    {
        var a = Grant(transaction, actor, environment, mode, false);
        if (a == null || !Exact(reference, Issuer)) return Task.FromResult(false);
        if (reference == a.Source.Head || reference == a.Source.Mapping || reference == a.Mapping.Domain ||
            reference == a.Cut.Population.MemberSet) return Task.FromResult(true);
        return new IpqcStoreV1(db, environment, mode).EarlierEvidence(a, reference, ct);
    }

    internal void AuthorizeEffect(QualityEffectIdentityV1 identity, string digest)
    {
        if (held is not { Current: true } h || identity.Consumer != TaskOwner || identity.Kind != "TASK_CONTEXT_BIND" ||
            identity.Source != h.Admission.Mapping.Source || identity.PartKey != h.Admission.Mapping.PartKey || !Hex(digest))
            throw Hidden();
        effect = identity;
        business = digest;
    }

    public Task<bool> HoldEffectWriterAsync(CP6Context transaction, Guid actor, Guid environment, string mode,
        QualityEffectIdentityV1 identity, CancellationToken ct) =>
        Task.FromResult(Grant(transaction, actor, environment, mode, true) != null && effect != null && identity == effect);

    public async Task<QualityConsumerResultCutV1?> ReadAuthorizedResultAsync(CP6Context transaction, Guid actor,
        Guid environment, string mode, QualityEffectIdentityV1 identity, CancellationToken ct)
    {
        var a = Grant(transaction, actor, environment, mode, false);
        if (a == null || identity.Consumer != TaskOwner || identity.Kind != "TASK_CONTEXT_BIND" ||
            identity.Source != a.Mapping.Source || identity.PartKey != a.Mapping.PartKey ||
            !Guid.TryParseExact(identity.OwnerIntentKey, "D", out var id)) return null;
        var staged = effect == identity;
        var store = new IpqcStoreV1(db, environment, mode);
        var task = await store.Read(a.Source.Key.RootId, id, staged, ct);
        var digest = IpqcOwnerV1.Business(task.Resolution);
        if (staged && digest != business || !Equal(task.Source, a.Source) || !Equal(task.Population, a.Cut.Population))
            return null;
        var context = task.Resolution.Context;
        var proof = new QualityConsumerProofV1(identity, digest, context.Mapping.LocalUnit, context.LocalRanges,
            context.CanonicalRanges, [new(TaskOwner, task.Id, task.Revision, task.Digest)]);
        return new(proof, db.Database.CurrentTransaction!, db.CurrentTenantId, environment, mode);
    }
}
