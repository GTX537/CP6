using System.Globalization;
using CP6.Core.EFDbContext;
using static CP6.Core.Services.Fin.CreditIdentityWireV1;

namespace CP6.Core.Services.Fin;

/// <summary>Credit 到 GL 的身份登记参加者。写入随调用方的 Main PostgreSQL 事务提交。</summary>
public sealed class CreditGlRegistryV1(CP6Context db, TimeProvider clock)
{
    private readonly CreditRegistryStoreV1 store = new(db);

    internal Task<CreditScopeBindingV1> FindCurrentInUowAsync(Guid actor, CreditScopeV1 source, CancellationToken ct)
        => Scope(source) ? FindCurrent(actor, Bytes(source), null, ct) : throw GlSourceWireV1.Hidden();

    internal Task<CreditScopeBindingV1> FindCurrentInUowAsync(Guid actor, FinanceScopeV1 target, CancellationToken ct)
        => target.TenantId == db.CurrentTenantId ? FindCurrent(actor, null, Bytes(target), ct) : throw GlSourceWireV1.Hidden();

    private async Task<CreditScopeBindingV1> FindCurrent(Guid actor, byte[]? source, byte[]? target, CancellationToken ct)
    {
        await store.RequireReader(actor, ct);
        var ledger = await store.FindReadableRoot(actor, source, target, ct) ?? throw GlSourceWireV1.Hidden();
        var readable = await store.LockReadableLedger(ledger, actor, ct);
        await store.Hold(ledger, false, ct);
        return await CurrentScope(ledger, readable, null, ct);
    }

    internal async Task<CreditScopeBindingV1> RegisterScopeInUowAsync(Guid ledger, Guid actor,
        CreditScopeBindingV1 binding, CancellationToken ct)
    {
        var target = await store.ReadableLedger(ledger, actor, ct);
        await store.Hold(ledger, true, ct);
        await store.RequireRegistrar(ledger, actor, "SCOPE", ct);
        Validate(binding);
        var body = binding.Body;
        Require(body.Target == target.Scope(db.CurrentTenantId), "SCOPE_BINDING_MISMATCH");
        var revision = Revision(body.Revision);
        var existing = await store.ReadBinding(ledger, revision, ct);
        if (existing is not null)
        {
            if (!existing.Original.AsSpan().SequenceEqual(Bytes(binding))) throw Error("SCOPE_BINDING_CONFLICT", 409);
            return Read<CreditScopeBindingV1>(existing.Original);
        }

        Utc(body.ValidFrom, out var validFrom);
        Require(validFrom <= clock.GetUtcNow(), "SCOPE_BINDING_NOT_EFFECTIVE");
        await RequireScopeAuthority(ledger, binding, ct);
        var root = await store.ReadRoot(ledger, ct);
        if (root is null)
        {
            Require(revision == 1 && body.Predecessor is null && body.State == "ACTIVE", "SCOPE_BINDING_PREDECESSOR_MISMATCH");
            if (await store.CreateRoot(ledger, body, ct) == 0) throw Error("SCOPE_BINDING_AMBIGUOUS", 409);
        }
        else
        {
            Require(root.BindingId == body.BindingId && root.Source.AsSpan().SequenceEqual(Bytes(body.Source))
                && root.Target.AsSpan().SequenceEqual(Bytes(body.Target)), "SCOPE_BINDING_MISMATCH");
            var head = await store.ReadBinding(ledger, null, ct);
            if (head is null) throw Error("SCOPE_BINDING_PREDECESSOR_MISMATCH");
            var predecessor = Read<CreditScopeBindingV1>(head.Original);
            Utc(predecessor.Body.ValidFrom, out var previousFrom);
            Require(revision - 1 == Revision(predecessor.Body.Revision) && body.Predecessor == ProofFor(predecessor)
                && validFrom >= previousFrom, "SCOPE_BINDING_PREDECESSOR_MISMATCH");
        }

        await store.InsertBinding(ledger, actor, binding, validFrom, ct);
        return binding;
    }

    internal async Task<CreditRefBindingV1> RegisterReferenceInUowAsync(Guid ledger, Guid actor,
        CreditRefBindingV1 binding, CancellationToken ct)
    {
        var targetLedger = await store.ReadableLedger(ledger, actor, ct);
        await store.Hold(ledger, true, ct);
        await store.RequireRegistrar(ledger, actor, "REFERENCE", ct);
        var body = binding.Body;
        Require(body is not null && Seq(body.Revision));
        var revision = Revision(body.Revision);
        var existing = await store.ReadReference(ledger, body.BindingId, revision, ct);
        if (existing is not null)
        {
            if (!existing.AsSpan().SequenceEqual(Bytes(binding))) throw Error("REFERENCE_BINDING_CONFLICT", 409);
            return Read<CreditRefBindingV1>(existing);
        }

        var scope = await CurrentScope(ledger, targetLedger, body.ScopeBinding, ct);
        var raw = Validate(binding, scope);
        if (!await store.ConsumerRegistered(ledger, body, ct)) throw Error("REFERENCE_TYPE_UNREGISTERED");
        await RequireReferenceAuthority(ledger, scope, body, ct);
        if (await store.InsertReference(ledger, actor, binding, Revision(scope.Body.Revision), raw, ct) == 0)
            throw Error("REFERENCE_BINDING_CONFLICT", 409);
        return binding;
    }

    internal async Task<CreditRefBindingV1> ResolveHistoricalInUowAsync(Guid ledger, Guid actor, CreditGlRefV1 reference,
        CancellationToken ct)
    {
        await store.ReadableLedger(ledger, actor, ct);
        await store.Hold(ledger, false, ct);
        var stored = reference.Owner == AdapterOwner ? await store.ReadReference(ledger, reference, ct) : null;
        return await RequireReadableReference(ledger, actor, stored, ct);
    }

    internal async Task<CreditBindingUseV1> UseInUowAsync(Guid ledger, Guid actor, string operationKey,
        CreditIdentityProofV1 scopePin, CreditGlRefV1 reference, string consumer, string requestDigest, CancellationToken ct)
    {
        var targetLedger = await store.ReadableLedger(ledger, actor, ct);
        await store.Hold(ledger, false, ct);
        Require(Key(operationKey) && Proof(scopePin) && GlKey(consumer) && HashText(requestDigest), "BINDING_USE_INVALID");
        var request = Bytes(new { scopePin, reference, consumer, requestDigest });
        var original = await store.ReadUse(ledger, actor, operationKey, ct);
        if (original is not null) return Replay(original, request);

        var stored = reference.Owner == AdapterOwner ? await store.ReadReference(ledger, reference, ct) : null;
        var binding = await RequireReadableReference(ledger, actor, stored, ct);
        Require(binding.Body.ConsumerContract == consumer, "REFERENCE_TYPE_UNREGISTERED");
        var scope = await CurrentScope(ledger, targetLedger, scopePin, ct);
        _ = Validate(binding, scope);
        await RequireReferenceAuthority(ledger, scope, binding.Body, ct);

        var refPin = ProofFor(binding);
        var purpose = "IDENTITY_ADAPTATION_ONLY";
        var material = new { contract = UseContract, scopeBinding = scopePin, refBinding = refPin, operationKey, requestDigest,
            sourceScope = scope.Body.Source, targetScope = scope.Body.Target, sourceRef = binding.Body.Original, targetRef = reference, purpose };
        var proof = new CreditIdentityProofV1(AdapterOwner, Guid.NewGuid().ToString("D"), "1", Digest(UseContract, material), UseContract);
        var receipt = new CreditBindingUseV1(scopePin, refPin, operationKey, requestDigest, scope.Body.Source,
            scope.Body.Target, binding.Body.Original, reference, proof);
        return await store.InsertUse(ledger, actor, receipt, binding.Body, request, ct) == 1 ? receipt
            : Replay(await store.ReadUse(ledger, actor, operationKey, ct), request);
    }

    internal async Task<CreditBindingUseV1> ReadUseInUowAsync(Guid ledger, Guid actor, string operationKey, CancellationToken ct)
    {
        await store.ReadableLedger(ledger, actor, ct);
        await store.Hold(ledger, false, ct);
        if (!Key(operationKey)) throw GlSourceWireV1.Hidden();
        return Replay(await store.ReadUse(ledger, actor, operationKey, ct), null);
    }

    private static CreditBindingUseV1 Replay(CreditRegistryStoreV1.UseRow? row, byte[]? request)
    {
        if (row is not { Request: not null, Original: not null }) throw GlSourceWireV1.Hidden();
        if (request is not null && !row.Request.AsSpan().SequenceEqual(request)) throw Error("BINDING_USE_CONFLICT", 409);
        return Read<CreditBindingUseV1>(row.Original);
    }

    private async Task<CreditRefBindingV1> RequireReadableReference(Guid ledger, Guid actor, byte[]? original, CancellationToken ct)
    {
        if (original is null) throw GlSourceWireV1.Hidden();
        var binding = Read<CreditRefBindingV1>(original);
        if (!await store.CanUse(ledger, actor, binding.Body, ct)) throw GlSourceWireV1.Hidden();
        return binding;
    }

    private async Task<CreditScopeBindingV1> CurrentScope(Guid ledger, GlLedgerV1 target, CreditIdentityProofV1? pin,
        CancellationToken ct)
    {
        var current = await store.ReadBinding(ledger, null, ct);
        if (current is not { Committed: true }) throw Error("SCOPE_BINDING_MISSING");
        var scope = Read<CreditScopeBindingV1>(current.Original);
        if (scope.Body.State != "ACTIVE" || pin is not null && ProofFor(scope) != pin) throw Error("BINDING_RETIRED", 409);
        Require(scope.Body.Target == target.Scope(db.CurrentTenantId), "SCOPE_BINDING_MISMATCH");
        await RequireScopeAuthority(ledger, scope, ct);
        return scope;
    }

    private async Task RequireScopeAuthority(Guid ledger, CreditScopeBindingV1 binding, CancellationToken ct)
    {
        var body = binding.Body;
        var scope = new { body.Source, body.Target };
        Require(await store.HasEvidence(ledger, "CREDIT_SCOPE_AUTHORITY", body.SourceAuthority, scope, ct)
            && await store.HasEvidence(ledger, "GL_SCOPE_AUTHORITY", body.TargetAuthority, scope, ct), "SCOPE_AUTHORITY_UNPROVEN");
        foreach (var alias in body.Aliases)
            Require(await store.HasEvidence(ledger, "SCOPE_ALIAS_ASSIGNMENT", alias.Assignment,
                new { scope, alias.Axis, alias.Source, alias.Target }, ct), "SCOPE_AUTHORITY_UNPROVEN");
    }

    private async Task RequireReferenceAuthority(Guid ledger, CreditScopeBindingV1 scope, CreditRefBindingBodyV1 body,
        CancellationToken ct)
    {
        Require(await store.HasEvidence(ledger, "CREDIT_REF_CONTENT", body.OriginalContentProof,
            new { scope = scope.Body.Source, body.Original }, ct));
        foreach (var alias in body.Aliases)
            Require(await store.HasEvidence(ledger, "REF_ALIAS_ASSIGNMENT", alias.Assignment,
                new { scope = scope.Body.Source, body.Original, body.ConsumerContract, alias.Axis, alias.Source, alias.Target }, ct));
    }

    private static long Revision(string value) => long.Parse(value, CultureInfo.InvariantCulture);
}
