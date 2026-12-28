using System.Text.Json;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Erp;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Space;

public sealed partial class SpacePublicationParticipant
{
    private sealed record SealRow(Guid Site, Guid Model, Guid Version, Guid Publication, Guid Binding,
        Guid Operation, byte[] Approval, byte[] Result, byte[] Intent, string Digest, bool Committed);
    private sealed record CommandRow(Guid Operation, Guid Actor, Guid Publication, byte[] Request, string Digest,
        string Intent, string Canonicalization, bool Committed);

    private static T Decode<T>(byte[] bytes) where T : class => JsonSerializer.Deserialize<T>(bytes) ?? throw Unknown();

    public Task<Guid> VersionForPublicationAsync(Guid publication, CancellationToken ct) =>
        db.Database.SqlQuery<Guid>($"""
            SELECT version_id AS "Value" FROM cp6_space_publication_v1.seals
            WHERE tenant_id={Tenant} AND publication_id={publication}
                AND recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).SingleOrDefaultAsync(ct);

    private Task<SealRow?> ReadSealAsync(Guid site, Guid model, Guid version, CancellationToken ct) =>
        db.Database.SqlQuery<SealRow>($"""
            SELECT site_id AS "Site",model_id AS "Model",version_id AS "Version",publication_id AS "Publication",
                binding_id AS "Binding",operation_id AS "Operation",approval AS "Approval",result AS "Result",
                intent AS "Intent",intent_digest AS "Digest",
                recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned() AS "Committed"
            FROM cp6_space_publication_v1.seals WHERE tenant_id={Tenant}
                AND version_id={version} AND model_id={model} AND site_id={site}
            """).SingleOrDefaultAsync(ct);

    private IQueryable<CommandRow> Commands(Guid version) =>
        db.Database.SqlQuery<CommandRow>($"""
            SELECT operation_id AS "Operation",actor_id AS "Actor",publication_id AS "Publication",
                request AS "Request",request_digest AS "Digest",intent_digest AS "Intent",
                canonicalization_version AS "Canonicalization",
                recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned() AS "Committed"
            FROM cp6_space_publication_v1.commands WHERE tenant_id={Tenant} AND version_id={version}
                AND operation_kind='SOURCE_FREEZE' AND target_key={TargetKey(version)}
            """);

    public async Task<PublicationSealResult?> LookupAsync(Guid site, Guid model, Guid version, string key,
        PublicationSealRequest? request, CancellationToken ct)
    {
        var operation = await db.Database.SqlQuery<Guid>($"""
            SELECT operation_id AS "Value" FROM cp6_space_publication_v1.commands
            WHERE tenant_id={Tenant} AND operation_kind='SOURCE_FREEZE' AND target_key={TargetKey(version)}
                AND operation_key={key}
            """).SingleOrDefaultAsync(ct);
        if (operation == Guid.Empty) return null;
        var command = await Commands(version).SingleOrDefaultAsync(x => x.Operation == operation, ct) ?? throw Unknown();
        var seal = await ReadSealAsync(site, model, version, ct) ?? throw Unknown();
        var original = await VerifyOriginalAsync(seal, ct);
        if (operation != seal.Operation) await VerifyCommandAsync(seal, command, ct);
        if (request != null && !command.Request.AsSpan().SequenceEqual(RequestBytes(request)))
            throw new OrderPriceCorrectionException("REQUEST_CONTENT_CONFLICT", 409);
        return original;
    }

    private async Task VerifyCommandAsync(SealRow seal, CommandRow command, CancellationToken ct)
    {
        var entry = await new MainOwnerOperationJournalV1(db).ReadCommitted(SealOwner, command.Operation, ct);
        if (!command.Committed || command.Publication != seal.Publication || command.Intent != seal.Digest ||
            command.Canonicalization != Canonical || entry is not { State: "COMMITTED", Contract: SealContract } ||
            entry.Actor != command.Actor || entry.Digest != command.Digest || !Matches(entry, command.Request) ||
            !entry.Objects.SequenceEqual([seal.Site, seal.Model, seal.Version, seal.Publication, seal.Binding]) ||
            !entry.Result.AsSpan().SequenceEqual(seal.Result)) throw Unknown();
    }

    private async Task<PublicationSealResult> VerifyOriginalAsync(SealRow seal, CancellationToken ct)
    {
        var result = Decode<PublicationSealResult>(seal.Result);
        if (!seal.Committed || seal.Version != result.VersionId || seal.Publication != result.PublicationId ||
            seal.Binding != result.BindingId || seal.Digest != result.IntentDigest || Digest(seal.Intent) != seal.Digest ||
            !await CompleteAsync(result, ct)) throw Unknown();
        var first = await Commands(seal.Version).SingleOrDefaultAsync(x => x.Operation == seal.Operation, ct) ?? throw Unknown();
        await VerifyCommandAsync(seal, first, ct);
        return result;
    }

    // 用封存时的同一顶层事务核实永久写集。原件缺口不降级成可重新签发的新键。
    private Task<bool> CompleteAsync(PublicationSealResult result, CancellationToken ct) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(
                SELECT FROM cp6_space_publication_v1.seals s
                JOIN cp6_space_gate_v1.bindings b USING(tenant_id,version_id,binding_id,publication_id,operation_id,recorded_xact)
                JOIN cp6_space_publication_v1.targets t USING(tenant_id,publication_id,recorded_xact)
                JOIN cp6_space_publication_v1.outbox o USING(tenant_id,publication_id,target_id,recorded_xact)
                WHERE s.tenant_id={Tenant} AND s.version_id={result.VersionId} AND s.publication_id={result.PublicationId}
                    AND s.binding_id={result.BindingId} AND s.result={Encode(result)}
                    AND b.gate_revision={result.FreezeRevision} AND b.manifest_digest={result.ManifestDigest}
                    AND b.target_ids=ARRAY[t.target_id] AND NOT o.sendable
                    AND (SELECT count(*) FROM cp6_space_publication_v1.source_refs r
                        WHERE r.tenant_id=s.tenant_id AND r.publication_id=s.publication_id AND r.version_id=s.version_id
                            AND r.content_revision=b.content_revision AND r.recorded_xact=s.recorded_xact)
                        =jsonb_array_length(convert_from(t.raw,'UTF8')::jsonb->'publication'->'members')
            ) AS "Value"
            """).SingleAsync(ct);

    public async Task<PublicationOriginalView> OriginalAsync(Guid site, Guid model, Guid version, Guid publication,
        CancellationToken ct)
    {
        var seal = await ReadSealAsync(site, model, version, ct) ?? throw Hidden();
        if (seal.Publication != publication) throw Hidden();
        var result = await VerifyOriginalAsync(seal, ct);
        var originals = await db.Database.SqlQuery<PublicationTargetOriginal>($"""
            SELECT t.target_id AS "TargetId",t.raw AS "Raw",t.raw_sha AS "RawSha",o.delivery_id AS "DeliveryId"
            FROM cp6_space_publication_v1.targets t JOIN cp6_space_publication_v1.outbox o
                USING(tenant_id,publication_id,target_id,recorded_xact)
            WHERE t.tenant_id={Tenant} AND t.publication_id={publication} ORDER BY t.target_id
            """).ToArrayAsync(ct);
        var approval = Decode<PublicationApproval>(seal.Approval);
        if (!originals.Select(x => x.TargetId).SequenceEqual(approval.Binding.Targets.Select(x => x.TargetId)) ||
            originals.Any(x => Digest(x.Raw) != x.RawSha)) throw Unknown();
        return new(result, approval, originals, await FrontierAsync(model, ct));
    }
}
