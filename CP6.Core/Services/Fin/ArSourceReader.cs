using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Sys;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CP6.Core.Services.Fin;

/// <summary>保留原件的 Owner、标识、版本、用途及摘要。</summary>
public sealed record ArSourceRefV1(string Owner, Guid Id, long Version, string Purpose, string Digest);

public sealed record ArSourceFactV1(Guid Id, string Kind, ArSourceRefV1 Reference, Guid ResourceId,
    string CustomerKey, string Currency, string BaseCurrency, DateOnly EffectiveDate,
    decimal OriginalAmount, decimal CarryAmount, byte[] Original, ArSourceRefV1[] Predecessors,
    DateOnly? DueDate = null, ArSourceRefV1? CommercialBasis = null, ArSourceRefV1? ReversalOf = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? RecordedAt { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? CommitSequence { get; init; }
}

public sealed record ArSourceAbsorptionV1(Guid EffectId, ArSourceRefV1 Input, string Kind,
    decimal OriginalAmount, decimal CarryAmount);
/// <summary>历史读取传回同一次当前读取签发的时间、序列和证明。AsOf 独立选择会计有效日。</summary>
public sealed record ArSourceQueryV1(DateOnly AsOf, DateTimeOffset? KnowledgeCut = null, long? CommitSequence = null,
    string? FrontierProof = null);
public sealed record ArSourceCutV1(DateOnly AsOf, DateTimeOffset KnowledgeCut, long CommitSequence,
    string? FrontierProof = null);
public sealed record ArSourceFrontierV1(string Stream, long Sequence, string ProofDigest);
public sealed record ArSourceReadResultV1(string Kind, FinanceScopeV1 Scope, ArSourceCutV1 Cut, Guid? CertificateId,
    IReadOnlyList<ArSourceFactV1> Facts, IReadOnlyList<ArSourceAbsorptionV1> Absorptions,
    IReadOnlyList<ArSourceFrontierV1> Frontier, string? Reason);

/// <summary>调用方使用已认证主体及同一 Main 原生快照读取。结果不产生执行权限。</summary>
public interface IArSourceReader
{
    Task<ArSourceReadResultV1> ReadInUowAsync(FinanceScopeV1 scope, Guid actor, ArSourceQueryV1 query,
        CancellationToken ct = default);
}

internal sealed record ArGlSourceOriginalV1(GlSourceEnvelopeV1 Envelope, GlSourceOriginalV1 Original);
internal sealed record ArSourceBatchV1(ArSourceFactV1[] Facts, ArSourceAbsorptionV1[] Absorptions, ArGlSourceOriginalV1[] GlSources);
internal sealed record ArSourcePublicationReceiptV1(Guid Id, long Sequence, bool IsReplay);
internal sealed record ArSourceCoverageOriginalV1(FinanceScopeV1 Scope, string Stream, DateOnly EffectiveFrom,
    DateTimeOffset KnowledgeFrom, string InventoryVersion, bool Complete);

public sealed class ArSourceReader(CP6Context db, IPermissionAggregator permissions, IDataProtectionProvider protection)
    : IArSourceReader, IGlSourceOriginalOwnerV1
{
    private const string ArOwner = "Finance AR";
    private const int MaximumFacts = 100_000;
    private static readonly string[] Streams =
        ["D13", "D14", "D25", "D17", "Fin_ArInvoice", "Fin_ArInvoiceLine", "Fin_ArSettlement", "Fin_Receipt"];
    private static readonly string[] Menus = ["fin-ar-invoice", "fin-ar-receipt"];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly GlSourceStoreV1 ledgers = new(db, protection);

    public async Task<ArSourceReadResultV1> ReadInUowAsync(FinanceScopeV1 scope, Guid actor, ArSourceQueryV1 query,
        CancellationToken ct = default)
    {
        RequireTransaction(snapshot: true);
        await AuthenticationCompletionGateV1.AcquireAsync(db, ct);
        var ledger = await RequireReadableLedger(scope, actor, ct);
        if (query.AsOf == default || query.CommitSequence is < 0
            || query.KnowledgeCut is null && (query.CommitSequence is not null || query.FrontierProof is not null))
            throw GlSourceWireV1.Error("AR_SOURCE_CUT_INVALID");

        // 租户时钟行串行分配序列并持锁到提交。同一快照排除本事务的写集后，可见序列形成已提交前缀。
        var committed = await db.Database.SqlQuery<CommittedFrontierRow>($"""
            SELECT statement_timestamp() AS "ObservedAt", coalesce(max(sequence),0) AS "Sequence"
            FROM cp6_fin_ar_source_v1.commits
            WHERE tenant_id={scope.TenantId} AND transaction_id IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).SingleAsync(ct);
        var protector = protection.CreateProtector("CP6.FIN.AR.COMMITTED.FRONTIER.v1");
        var historical = query.KnowledgeCut is not null;
        var cut = historical
            ? new ArSourceCutV1(query.AsOf, query.KnowledgeCut!.Value.ToUniversalTime(), query.CommitSequence ?? 0, query.FrontierProof)
            : new ArSourceCutV1(query.AsOf, committed.ObservedAt, committed.Sequence);
        var material = JsonSerializer.Serialize(new { scope, LedgerId = ledger.Id, cut.KnowledgeCut, cut.CommitSequence }, Json);
        if (historical)
        {
            if (query.CommitSequence is null || cut.CommitSequence > committed.Sequence
                || !MatchesFrontierProof(protector, cut.FrontierProof, material))
                return Unknown(scope, cut with { FrontierProof = null }, "KNOWLEDGE_CUT_UNPROVEN");
        }
        else
        {
            cut = cut with { FrontierProof = protector.Protect(material) };
        }

        var certificate = await db.Database.SqlQuery<CertificateRow>($"""
            SELECT id AS "Id",sequence AS "Sequence",effective_from AS "EffectiveFrom",knowledge_from AS "KnowledgeFrom",
                legacy_through AS "LegacyThrough",legacy_tail_count AS "LegacyTailCount",
                legacy_complete AS "LegacyComplete",proofs::text AS "Proofs"
            FROM cp6_fin_ar_source_v1.certificates
            WHERE tenant_id={scope.TenantId} AND ledger_id={ledger.Id} AND sequence<={cut.CommitSequence}
            ORDER BY sequence DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);
        if (certificate is null || !certificate.LegacyComplete)
            return Unknown(scope, cut, "LEGACY_UNPROVEN");
        if (query.AsOf < certificate.EffectiveFrom || cut.KnowledgeCut < certificate.KnowledgeFrom)
            return Unknown(scope, cut, "HISTORY_UNPROVEN");
        var proof = VerifiedProofs(scope, certificate);
        if (proof is null)
            return Unknown(scope, cut, "WRITER_OR_SOURCE_UNPROVEN");

        var watermark = await db.Database.SqlQuery<StreamRow>($"""
            SELECT original_table AS "Stream",max(sequence) AS "Sequence"
            FROM cp6_fin_ar_source_v1.legacy_activity
            WHERE tenant_id={scope.TenantId} AND sequence<={cut.CommitSequence} GROUP BY original_table
            """).ToListAsync(ct);
        if (watermark.Any(row => row.Sequence > certificate.LegacyThrough) || certificate.LegacyTailCount !=
            await db.Database.SqlQuery<long>($"""
                SELECT count(*) AS "Value" FROM cp6_fin_ar_source_v1.legacy_activity
                WHERE tenant_id={scope.TenantId} AND sequence={certificate.LegacyThrough}
                """).SingleAsync(ct))
            return Unknown(scope, cut, "LEGACY_UNPROVEN");

        var facts = await db.Database.SqlQuery<FactRow>($"""
            SELECT f.payload::text AS "Payload",p.sequence AS "CommitSequence",c.recorded_at AS "RecordedAt"
            FROM cp6_fin_ar_source_v1.facts f JOIN cp6_fin_ar_source_v1.publications p
                ON (p.tenant_id,p.ledger_id,p.id)=(f.tenant_id,f.ledger_id,f.publication_id)
            JOIN cp6_fin_ar_source_v1.commits c ON (c.tenant_id,c.sequence)=(p.tenant_id,p.sequence)
            WHERE f.tenant_id={scope.TenantId} AND f.ledger_id={ledger.Id}
                AND p.sequence<={cut.CommitSequence} AND f.effective_date<={query.AsOf}
            ORDER BY p.sequence,f.effective_date,f.id LIMIT {MaximumFacts + 1}
            """).ToArrayAsync(ct);
        if (facts.Length > MaximumFacts) return Unknown(scope, cut, "REPORT_LIMIT");
        var originals = facts.Select(row => Read<ArSourceFactV1>(row.Payload) with
            { CommitSequence = row.CommitSequence, RecordedAt = row.RecordedAt }).ToArray();
        var edges = await db.Database.SqlQuery<string>($"""
            SELECT a.payload::text AS "Value" FROM cp6_fin_ar_source_v1.absorptions a
            WHERE a.tenant_id={scope.TenantId} AND a.ledger_id={ledger.Id}
                AND a.effect_id=ANY({originals.Select(fact => fact.Id).ToArray()})
            ORDER BY a.effect_id,a.input_id,a.kind LIMIT {2 * MaximumFacts + 1}
            """).ToArrayAsync(ct);
        if (edges.Length > 2 * MaximumFacts) return Unknown(scope, cut, "REPORT_LIMIT");
        var relations = edges.Select(Read<ArSourceAbsorptionV1>).ToArray();
        if (!HasCompleteRelations(originals, relations))
            return Unknown(scope, cut, "SOURCE_PREDECESSOR_UNPROVEN");

        var nativeWatermark = await db.Database.SqlQuery<StreamRow>($"""
            SELECT split_part(f.kind,'_',1) AS "Stream",max(p.sequence) AS "Sequence"
            FROM cp6_fin_ar_source_v1.facts f JOIN cp6_fin_ar_source_v1.publications p
                ON (p.tenant_id,p.ledger_id,p.id)=(f.tenant_id,f.ledger_id,f.publication_id)
            WHERE f.tenant_id={scope.TenantId} AND f.ledger_id={ledger.Id} AND p.sequence<={cut.CommitSequence}
            GROUP BY split_part(f.kind,'_',1)
            """).ToListAsync(ct);
        var sequences = watermark.Concat(nativeWatermark).ToDictionary(row => row.Stream, row => row.Sequence, StringComparer.Ordinal);
        var frontier = Streams.Select(stream => new ArSourceFrontierV1(stream,
            sequences.GetValueOrDefault(stream), proof[stream].Reference.Digest)).ToArray();
        return new(originals.Length == 0 ? "EMPTY" : "KNOWN", scope, cut, certificate.Id, originals, relations, frontier, null);
    }

    internal async Task<ArSourcePublicationReceiptV1> PublishInUowAsync(FinanceScopeV1 scope, Guid actor, Guid publicationId,
        ArSourceBatchV1 batch, CancellationToken ct = default)
    {
        RequireTransaction();
        await AuthenticationCompletionGateV1.AcquireAsync(db, ct);
        var ledger = await RequireReadableLedger(scope, actor, ct);
        if (publicationId == Guid.Empty || batch.Facts.Length > MaximumFacts || batch.Absorptions.Length > 2 * MaximumFacts
            || batch.Facts.Length == 0 && batch.GlSources.Length == 0
            || batch.Facts.Any(fact => fact.CommitSequence is not null || fact.RecordedAt is not null || !ValidFact(fact))
            || batch.Facts.Select(fact => fact.Id).Distinct().Count() != batch.Facts.Length)
            throw GlSourceWireV1.Error("AR_SOURCE_PUBLICATION_INVALID");
        var ids = batch.Facts.Select(fact => fact.Id).ToHashSet();
        if (batch.Absorptions.Any(link => !ids.Contains(link.EffectId) || !ValidAbsorption(link)))
            throw GlSourceWireV1.Error("AR_SOURCE_RELATION_INVALID");
        foreach (var original in batch.GlSources)
        {
            var (envelope, businessCore) = GlSourceWireV1.Envelope(GlSourceWireV1.Bytes(original.Envelope));
            if (envelope.Scope != scope || envelope.ProducerOwner != ArOwner
                || !GlPostingPlanV1.Verifies(envelope, businessCore, original.Original)
                || !GlPostingPlanV1.CompleteSourceEvidence(envelope, original.Original))
                throw GlSourceWireV1.Error("AR_GL_SOURCE_ORIGINAL_UNPROVEN");
        }

        var normalized = new ArSourceBatchV1(batch.Facts.OrderBy(fact => fact.Id)
            .Select(fact => fact with { Predecessors = fact.Predecessors.OrderBy(item => item.Id).ToArray() }).ToArray(),
            batch.Absorptions.OrderBy(link => link.EffectId).ThenBy(link => link.Input.Id)
                .ThenBy(link => link.Kind, StringComparer.Ordinal).ToArray(),
            batch.GlSources.OrderBy(item => item.Envelope.SourceFactId, StringComparer.Ordinal)
                .ThenBy(item => item.Envelope.SourceLineId, StringComparer.Ordinal)
                .ThenBy(item => item.Envelope.SourceVersion, StringComparer.Ordinal)
                .ThenBy(item => item.Envelope.EventType, StringComparer.Ordinal)
                .ThenBy(item => item.Envelope.PolicyRef.Digest, StringComparer.Ordinal).ToArray());
        var payload = JsonSerializer.Serialize(normalized, Json);
        var prior = await Publication(ledger.Id, publicationId, payload, ct);
        if (prior is not null) return Replay(prior);
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_ar_source_v1.publications(tenant_id,ledger_id,id,payload)
            VALUES ({scope.TenantId},{ledger.Id},{publicationId},{payload}::jsonb)
            ON CONFLICT (tenant_id,ledger_id,id) DO NOTHING
            """, ct);
        var stored = await Publication(ledger.Id, publicationId, payload, ct) ?? throw GlSourceWireV1.Hidden();
        return inserted == 1 ? new(publicationId, stored.Sequence, false) : Replay(stored);

        ArSourcePublicationReceiptV1 Replay(PublicationRow row) => row.SamePayload
            ? new(publicationId, row.Sequence, true)
            : throw GlSourceWireV1.Error("AR_SOURCE_PUBLICATION_CONFLICT", 409);
    }

    internal async Task<ArSourcePublicationReceiptV1> ReadPublicationInUowAsync(FinanceScopeV1 scope, Guid actor,
        Guid publicationId, CancellationToken ct = default)
    {
        RequireTransaction();
        await AuthenticationCompletionGateV1.AcquireAsync(db, ct);
        var ledger = await RequireReadableLedger(scope, actor, ct);
        var row = await Publication(ledger.Id, publicationId, null, ct) ?? throw GlSourceWireV1.Hidden();
        return new(publicationId, row.Sequence, true);
    }

    string IGlSourceOriginalOwnerV1.Owner => ArOwner;

    async Task<GlSourceOriginalV1?> IGlSourceOriginalOwnerV1.ResolveInUowAsync(
        CP6Context context, GlSourceEnvelopeV1 envelope, CancellationToken ct)
    {
        if (!ReferenceEquals(context, db)) return null;
        RequireTransaction();
        if (envelope.ProducerOwner != ArOwner) return null;
        var ledger = await FindGlLedger(envelope.Scope, ct);
        if (ledger is null) return null;
        var original = await db.Database.SqlQuery<string>($"""
            SELECT (payload->'original')::text AS "Value" FROM cp6_fin_ar_source_v1.gl_sources
            WHERE tenant_id={db.CurrentTenantId} AND ledger_id={ledger.Id} AND fact_key={envelope.SourceFactId}
                AND line_key={envelope.SourceLineId} AND source_version={envelope.SourceVersion}
                AND event_type={envelope.EventType} AND policy_digest={envelope.PolicyRef.Digest}
            """).SingleOrDefaultAsync(ct);
        return original is null ? null : Read<GlSourceOriginalV1>(original);
    }

    async Task<bool> IGlSourceOriginalOwnerV1.CanReadInUowAsync(
        CP6Context context, GlSourceEnvelopeV1 envelope, Guid actor, CancellationToken ct)
    {
        if (!ReferenceEquals(context, db) || actor == Guid.Empty || envelope.ProducerOwner != ArOwner) return false;
        RequireTransaction();
        var ledger = await FindGlLedger(envelope.Scope, ct);
        if (ledger is null) return false;
        if (await db.Database.SqlQuery<bool>($"""
            SELECT cp6_fin_ar_source_v1.can_gl_read({db.CurrentTenantId},{ledger.Id},{actor}) AS "Value"
            """).SingleAsync(ct)) return true;
        return await HasOrdinaryRead(ledger, actor, ct);
    }

    private async Task<GlLedgerV1> RequireReadableLedger(FinanceScopeV1 scope, Guid actor, CancellationToken ct)
    {
        var ledger = await FindLedger(scope, ct);
        return actor != Guid.Empty && ledger is not null && await HasOrdinaryRead(ledger, actor, ct)
            ? ledger : throw GlSourceWireV1.Hidden();
    }

    private Task<GlLedgerV1?> FindLedger(FinanceScopeV1 scope, CancellationToken ct)
        => scope.TenantId == db.CurrentTenantId ? ledgers.Ledger(scope, ct) : Task.FromResult<GlLedgerV1?>(null);

    // GL 调用方已在同一事务锁定账套。沿准确 Scope 重核身份，不再取同一账套行的锁。
    private Task<GlLedgerV1?> FindGlLedger(FinanceScopeV1 scope, CancellationToken ct)
        => scope.TenantId != db.CurrentTenantId ? Task.FromResult<GlLedgerV1?>(null)
        : db.Database.SqlQuery<GlLedgerV1>($"""
            SELECT id AS "Id",environment_id AS "EnvironmentId",legal_entity_key AS "LegalEntityKey",
                ledger_key AS "LedgerKey",mode AS "Mode",currency AS "Currency",business_date AS "BusinessDate"
            FROM cp6_fin_mfg_v1.ledgers WHERE tenant_id={scope.TenantId} AND environment_id={scope.EnvironmentId}
                AND legal_entity_key={scope.LegalEntityKey} AND ledger_key={scope.LedgerKey}
                AND mode={scope.Mode} AND enabled
            """).SingleOrDefaultAsync(ct);

    private async Task<bool> HasOrdinaryRead(GlLedgerV1 ledger, Guid actor, CancellationToken ct)
    {
        if (ledger.Mode != "REAL" || !(await db.Database.SqlQuery<Guid>($"""
            SELECT subject_id AS "Value" FROM cp6_fin_mfg_v1.members
            WHERE tenant_id={db.CurrentTenantId} AND ledger_id={ledger.Id} AND subject_id={actor} AND enabled
            FOR SHARE
            """).ToArrayAsync(ct)).Contains(actor)) return false;
        var account = await db.Sys_Users.AsNoTracking().SingleOrDefaultAsync(user => user.Id == actor, ct);
        var tenant = await db.Sys_Tenants.AsNoTracking().SingleOrDefaultAsync(row => row.Id == db.CurrentTenantId, ct);
        if (account is not { Enable: true } || account.LockedUntil > DateTime.Now
            || tenant is not { Enable: true } || tenant.ExpireDate <= DateTime.Now) return false;
        UserPermissionContext current;
        try { current = await permissions.BuildAsync(actor, ct); }
        catch (CurrentPermissionUnavailableException) { return false; }
        var enabled = await db.Sys_Menus.AsNoTracking().Where(menu => menu.Enable && Menus.Contains(menu.MenuKey!))
            .Select(menu => menu.MenuKey).ToArrayAsync(ct);
        return Menus.All(menu => enabled.Contains(menu) && current.MenuKeys.Contains(menu)
            && current.DataScopes.GetValueOrDefault(menu, 5) == 5
            && current.FieldPerms.GetValueOrDefault(menu)?.Values.Any(access => access >= 3) != true);
    }

    private Task<PublicationRow?> Publication(Guid ledger, Guid id, string? payload, CancellationToken ct)
        => db.Database.SqlQuery<PublicationRow>($"""
            SELECT sequence AS "Sequence", payload IS NOT DISTINCT FROM {payload}::jsonb AS "SamePayload"
            FROM cp6_fin_ar_source_v1.publications WHERE tenant_id={db.CurrentTenantId} AND ledger_id={ledger} AND id={id}
            """).SingleOrDefaultAsync(ct);

    private void RequireTransaction(bool snapshot = false)
    {
        if (!db.Database.IsNpgsql() || db.Database.CurrentTransaction is not { } transaction
            || db.CurrentTenantId == Guid.Empty || System.Transactions.Transaction.Current is not null
            || snapshot && transaction.GetDbTransaction().IsolationLevel is not (IsolationLevel.RepeatableRead or IsolationLevel.Serializable))
            throw GlSourceWireV1.Error("AR_SOURCE_NATIVE_SNAPSHOT_REQUIRED", 503);
    }

    private static ArSourceReadResultV1 Unknown(FinanceScopeV1 scope, ArSourceCutV1 cut, string reason)
        => new("UNKNOWN", scope, cut, null, [], [], [], reason);

    private static bool MatchesFrontierProof(IDataProtector protector, string? proof, string material)
    {
        if (string.IsNullOrEmpty(proof)) return false;
        try { return string.Equals(protector.Unprotect(proof), material, StringComparison.Ordinal); }
        catch (Exception error) when (error is CryptographicException or FormatException) { return false; }
    }

    private static Dictionary<string, SourceProof>? VerifiedProofs(FinanceScopeV1 scope, CertificateRow certificate)
    {
        try
        {
            var proofs = Read<Dictionary<string, SourceProof>>(certificate.Proofs);
            if (proofs.Count != Streams.Length) return null;
            foreach (var stream in Streams)
            {
                if (!proofs.TryGetValue(stream, out var proof) || proof?.Reference is not { } reference
                    || !ValidRef(reference) || reference.Owner != ArOwner || reference.Purpose != stream
                    || !HasOriginal(reference, proof.Original)) return null;
                var original = JsonSerializer.Deserialize<ArSourceCoverageOriginalV1>(proof.Original, Json);
                if (original is null || original.Scope != scope || original.Stream != stream || !original.Complete
                    || original.EffectiveFrom != certificate.EffectiveFrom || original.KnowledgeFrom != certificate.KnowledgeFrom
                    || !GlSourceWireV1.Key(original.InventoryVersion)) return null;
            }
            return proofs;
        }
        catch (JsonException) { return null; }
    }

    private static bool HasCompleteRelations(ArSourceFactV1[] facts, ArSourceAbsorptionV1[] edges)
    {
        var indexed = facts.ToDictionary(fact => fact.Id);
        var prerequisites = edges.ToLookup(edge => edge.EffectId);
        var absorbed = new Dictionary<Guid, (decimal Original, decimal Carry)>();
        var reversed = new HashSet<Guid>();
        var indegrees = new Dictionary<Guid, int>(facts.Length);
        var successors = new Dictionary<Guid, List<Guid>>();
        foreach (var fact in facts)
        {
            if (!ValidFact(fact)) return false;
            var effectEdges = prerequisites[fact.Id].ToArray();
            if (effectEdges.Any(edge => !ValidAbsorption(edge))) return false;
            var inputs = fact.Predecessors.Concat(effectEdges.Select(edge => edge.Input))
                .Concat(fact.ReversalOf is { } original ? [original] : []).Distinct().ToArray();
            foreach (var reference in inputs)
            {
                if (!indexed.TryGetValue(reference.Id, out var input) || input.Reference != reference
                    || input.EffectiveDate > fact.EffectiveDate || input.CustomerKey != fact.CustomerKey
                    || input.Currency != fact.Currency || input.BaseCurrency != fact.BaseCurrency || input.Id == fact.Id)
                    return false;
                if (!successors.TryGetValue(input.Id, out var dependents)) successors[input.Id] = dependents = [];
                dependents.Add(fact.Id);
            }
            if (fact.Kind == "D14" && (!inputs.Any(input => indexed[input.Id].Kind == "D13_OBLIGATION")
                    || !inputs.Any(input => indexed[input.Id].Kind == "D25"))
                || fact.Kind == "D17" && !inputs.Any(input => indexed[input.Id].Kind == "D13_OBLIGATION")
                || fact.Kind == "D13_BALANCE" && inputs.Length == 0) return false;
            if (fact.ReversalOf is { } reversal)
            {
                var prior = indexed[reversal.Id];
                if (!reversed.Add(prior.Id) || prior.ReversalOf is not null || prior.ResourceId != fact.ResourceId
                    || fact.OriginalAmount != -prior.OriginalAmount || fact.CarryAmount != -prior.CarryAmount
                    || prerequisites[prior.Id].Count(link => link.Kind == "ABSORBS")
                        != effectEdges.Count(link => link.Kind == "RELEASES")) return false;
            }
            foreach (var edge in effectEdges)
            {
                if (edge.Kind == "DEPENDS_ON") continue;
                if (edge.Kind == "RELEASES" && (fact.ReversalOf is not { } reversedRef
                    || !prerequisites[reversedRef.Id].Any(prior => prior.Kind == "ABSORBS" && prior.Input == edge.Input
                        && prior.OriginalAmount == -edge.OriginalAmount && prior.CarryAmount == -edge.CarryAmount))) return false;
                var total = absorbed.GetValueOrDefault(edge.Input.Id);
                absorbed[edge.Input.Id] = (total.Original + edge.OriginalAmount, total.Carry + edge.CarryAmount);
            }
            indegrees.Add(fact.Id, inputs.Length);
        }
        if (absorbed.Any(item => item.Value.Original < 0 || item.Value.Original > Math.Abs(indexed[item.Key].OriginalAmount)
            || item.Value.Carry < 0 || item.Value.Carry > Math.Abs(indexed[item.Key].CarryAmount))) return false;
        var ready = new Queue<Guid>(indegrees.Where(item => item.Value == 0).Select(item => item.Key));
        var visited = 0;
        while (ready.TryDequeue(out var id))
        {
            visited++;
            if (!successors.TryGetValue(id, out var dependents)) continue;
            foreach (var next in dependents)
                if (--indegrees[next] == 0) ready.Enqueue(next);
        }
        return visited == facts.Length;
    }

    private static T Read<T>(string json) where T : class
        => JsonSerializer.Deserialize<T>(json, Json) ?? throw new InvalidOperationException("应收持久原件无法读取。");

    private static bool ValidRef(ArSourceRefV1 reference) => reference.Id != Guid.Empty && reference.Version > 0
        && GlSourceWireV1.Key(reference.Owner) && GlSourceWireV1.Key(reference.Purpose)
        && reference.Digest is { Length: 64 } && reference.Digest.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');

    private static bool HasOriginal(ArSourceRefV1 reference, byte[] original)
        => original is { Length: > 0 } && GlSourceWireV1.Hash(original) == reference.Digest;

    private static bool ValidFact(ArSourceFactV1 fact)
        => fact.Id == fact.Reference.Id && fact.ResourceId != Guid.Empty && fact.Reference.Owner == ArOwner
        && fact.Reference.Purpose == fact.Kind && fact.Kind is "D13_OBLIGATION" or "D13_BALANCE" or "D14" or "D17" or "D25"
        && ValidRef(fact.Reference) && HasOriginal(fact.Reference, fact.Original)
        && fact.Predecessors.All(ValidRef) && fact.Predecessors.Select(item => item.Id).Distinct().Count() == fact.Predecessors.Length
        && (fact.Kind != "D13_OBLIGATION" || fact.DueDate is not null && fact.CommercialBasis is not null)
        && (fact.CommercialBasis is null || ValidRef(fact.CommercialBasis)) && (fact.ReversalOf is null || ValidRef(fact.ReversalOf))
        && GlSourceWireV1.Key(fact.CustomerKey) && GlSourceWireV1.Currency(fact.Currency) && GlSourceWireV1.Currency(fact.BaseCurrency)
        && fact.EffectiveDate != default && Exact(fact.OriginalAmount) && Exact(fact.CarryAmount);

    private static bool Exact(decimal amount)
        => Math.Abs(amount) < 100000000000000000000m && Math.Round(amount, 8) == amount;

    private static bool ValidAbsorption(ArSourceAbsorptionV1 edge) => ValidRef(edge.Input) && edge.EffectId != edge.Input.Id
        && Exact(edge.OriginalAmount) && Exact(edge.CarryAmount) && (edge.Kind switch
        {
            "DEPENDS_ON" => edge.OriginalAmount == 0 && edge.CarryAmount == 0,
            "ABSORBS" => edge.OriginalAmount >= 0 && edge.CarryAmount >= 0 && (edge.OriginalAmount > 0 || edge.CarryAmount > 0),
            "RELEASES" => edge.OriginalAmount <= 0 && edge.CarryAmount <= 0 && (edge.OriginalAmount < 0 || edge.CarryAmount < 0),
            _ => false,
        });

    private sealed record CommittedFrontierRow(DateTimeOffset ObservedAt, long Sequence);
    private sealed record CertificateRow(Guid Id, long Sequence, DateOnly EffectiveFrom, DateTimeOffset KnowledgeFrom,
        long LegacyThrough, long LegacyTailCount, bool LegacyComplete, string Proofs);
    private sealed record PublicationRow(long Sequence, bool SamePayload);
    private sealed record FactRow(string Payload, long CommitSequence, DateTimeOffset RecordedAt);
    private sealed record StreamRow(string Stream, long Sequence);
    private sealed record SourceProof(ArSourceRefV1 Reference, byte[] Original);
}
