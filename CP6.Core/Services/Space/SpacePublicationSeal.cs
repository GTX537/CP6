using System.Globalization;
using System.Text.Json.Serialization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Space;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PublicationSealRequest(Guid VersionId, string PreviewId, string PreviewDigest, string ContextRef,
    [property: JsonRequired] long ExpectedContentRevision, string ExpectedWriteGateRevision,
    PublicationDecisionRef SourceDecisionRef, string Reason);

public sealed record PublicationSealResult(Guid PublicationId, string PublicationRef, string PublicationVersion,
    Guid BindingId, Guid VersionId, long ContentRevision, string ContentHash, long FreezeRevision, long SourceRevision,
    Guid? PreviousCurrent, string ExpectedModelRevision, string SealedModelRevision, Guid ValidationRunId,
    string ManifestDigest, string MemberManifestDigest, string IntentDigest)
{
    public string State => "FROZEN";
    public string Transport => "AWAITING_DELIVERY_AUTHORIZATION";
    public string WmsAdoption => "UNKNOWN";
    public string Runtime => "UNKNOWN";
    public string Promotion => "WAITING_OWNER_FACTS";
}

public sealed record PublicationSealResponse(bool Created, PublicationSealResult Result);
public sealed record PublicationSealMaterial(PublicationEvidence Evidence, PublicationFrontier Frontier,
    string PreviewDigest, string ModelRevision, Guid ValidationRunId);
public sealed record PublicationTargetOriginal(Guid TargetId, byte[] Raw, string RawSha, Guid DeliveryId);
public sealed record PublicationOriginalView(PublicationSealResult Result, PublicationApproval Approval,
    PublicationTargetOriginal[] Targets, PublicationFrontier CurrentFrontier)
{
    public string CurrentEffect => CurrentFrontier.PublicationId == Result.PublicationId ? "FROZEN" : "SUPERSEDED";
}

public sealed partial class SpacePublicationParticipant
{
    private const string SealOwner = "Main.Space.SourceFreeze.v1";
    private const string SealContract = "SPACE-SOURCE-FREEZE/1";
    private const string Canonical = "space-source-freeze-request-v1";
    public static string TargetKey(Guid version) => $"source-version:{version:D}";
    private static OrderPriceCorrectionException StaleSeal() => new("SPACE_PREVIEW_STALE", 412);
    private static byte[] RequestBytes(PublicationSealRequest request) => Encode(new { version = Canonical, request });

    // 原请求精确包含票据和说明。跨键比较以已锁定的业务原件为准，票据和说明不改变源意图。
    private static byte[] Intent(PublicationSealRequest request, PublicationApprovalBinding binding) =>
        Encode(new { version = "space-source-freeze-intent-v1", request.VersionId, request.PreviewDigest,
            request.ContextRef, request.ExpectedContentRevision, request.ExpectedWriteGateRevision,
            request.SourceDecisionRef, binding });

    public Task<PublicationSealResponse> SealAsync(Guid actor, Guid site, Guid model, string key,
        PublicationSealRequest request,
        Func<CancellationToken, Task<PublicationSealMaterial>> material, CancellationToken ct) =>
        owner.ExecuteAsync(OperationsOwnerV1.PhysicalSite, "query", true, async (access, t) =>
        {
            access.RequirePhysicalSiteSourceAccess(db);
            if (actor != access.ActorId) throw Hidden();
            await RequireAsync(actor, false, t);
            var version = request.VersionId;
            var gate = new SpaceFrozenWriteGateService(db, owner);
            await gate.HoldRootsAsync(site, model, version, t);
            if (!await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM public."Space_Model" m JOIN public."Space_ModelVersion" v
                    ON v."TenantId"=m."TenantId" AND v."ModelId"=m."Id"
                    WHERE m."TenantId"={Tenant} AND m."SiteId"={site} AND m."Id"={model}
                        AND v."Id"={version} AND NOT m."IsDeleted" AND NOT v."IsDeleted") AS "Value"
                """).SingleAsync(t)) throw Hidden();
            var prior = await LookupAsync(site, model, version, key, request, t);
            if (prior != null) return new PublicationSealResponse(false, prior);
            await RequireAsync(actor, true, t, seal: true);
            var existing = await ReadSealAsync(site, model, version, t);
            if (existing != null)
            {
                var original = await VerifyOriginalAsync(existing, t);
                var binding = Decode<PublicationApproval>(existing.Approval).Binding;
                if (!existing.Intent.AsSpan().SequenceEqual(Intent(request, binding)))
                    throw new OrderPriceCorrectionException("SOURCE_INTENT_CONFLICT", 409);
                await StoreCommandAsync(access, site, model, key, Guid.NewGuid(), request, original, t);
                return new PublicationSealResponse(false, original);
            }

            var snapshot = await material(t);
            var evidence = snapshot.Evidence;
            if (evidence.Unresolved) throw new OrderPriceCorrectionException("CONTENT_MUTATION_UNRESOLVED", 409);
            if (evidence.Frozen) throw new OrderPriceCorrectionException("SOURCE_VERSION_FROZEN", 409);
            if (snapshot.PreviewDigest != request.PreviewDigest ||
                evidence.GateRevision.ToString(CultureInfo.InvariantCulture) != request.ExpectedWriteGateRevision ||
                snapshot.Frontier != await FrontierAsync(model, t)) throw StaleSeal();
            if (evidence.TargetState != "CURRENT" || evidence.Candidate is not { } manifest)
                throw new OrderPriceCorrectionException("SOURCE_MANIFEST_INCOMPLETE", 422);
            var design = manifest.Design;
            if (design.TenantId != Tenant || design.SiteId != site || design.ModelId != model ||
                design.VersionId != version || design.ContentRevision != request.ExpectedContentRevision ||
                snapshot.ValidationRunId == Guid.Empty) throw StaleSeal();
            var identity = await ReadAsync(site, model, version, t) ?? throw Hidden();
            if (identity.Abandoned || ContextRef(Tenant, identity, request.PreviewDigest) != request.ContextRef)
                throw StaleSeal();
            var basis = ApprovalBinding(evidence, identity, request.PreviewDigest, snapshot.Frontier)!;
            var approval = await RequireApprovalAsync(approvals, request.SourceDecisionRef, basis, null, t);
            var approvalBytes = Encode(approval);
            var intent = Intent(request, basis);
            var revision = checked(snapshot.Frontier.Revision + 1);
            var decision = approval.Decision;
            var image = manifest.Render(new(identity, new(decision.Owner, decision.Id, decision.Version, decision.Digest),
                revision.ToString(CultureInfo.InvariantCulture), request.ContextRef, request.PreviewDigest, request.Reason));
            var operation = Guid.NewGuid();
            var frozen = await gate.FreezeOwnedAsync(access, new(Tenant, site, model, version, design.ContentRevision,
                design.ContentHash, design.RuleSetVersion, design.CapabilityHash, evidence.GateRevision, operation,
                identity.PublicationId, long.Parse(identity.PublicationVersion, CultureInfo.InvariantCulture),
                [manifest.Definition.TargetId], manifest.ManifestDigest), t);
            var sealedRevision = await ModelRevisionAsync(site, model, t);
            var result = new PublicationSealResult(identity.PublicationId, identity.PublicationRef, identity.PublicationVersion,
                frozen.BindingId, version, design.ContentRevision, design.ContentHash, frozen.WriteGateRevision, revision,
                design.CurrentVersionId, snapshot.ModelRevision, sealedRevision, snapshot.ValidationRunId,
                manifest.ManifestDigest, manifest.MemberManifestDigest, Digest(intent));
            await StoreSealAsync(result, operation, approvalBytes, intent, snapshot.Frontier, manifest, image, t);
            await StoreCommandAsync(access, site, model, key, operation, request, result, t);
            access.AtCommit(async token =>
            {
                if (await ModelRevisionAsync(site, model, token) != sealedRevision ||
                    await ReadAsync(site, model, version, token) != identity ||
                    !await CompleteAsync(result, token) ||
                    !await db.Database.SqlQuery<bool>($"""
                        SELECT EXISTS(SELECT FROM public."Space_ValidationRun" WHERE "TenantId"={Tenant}
                            AND "ModelVersionId"={version} AND "Id"={result.ValidationRunId}
                            AND "ContentRevision"={design.ContentRevision} AND "Status"=2 AND "BlockingCount"=0
                            AND "ContentHash"={design.ContentHash} AND "RuleSetVersion"={design.RuleSetVersion}
                            AND "CapabilityHash"={design.CapabilityHash} AND "AdapterId"={design.AdapterId}
                            AND NOT "IsDeleted" AND xmin IS DISTINCT FROM pg_current_xact_id()::xid) AS "Value"
                        """).SingleAsync(token)) throw Unknown();
                // 冻结使写门修订前进。只比较未被本次决定改变的目标、来源与前驱。
                var cut = manifest.Cut;
                var final = await EvidenceAsync(actor, design, new(cut.WarehouseId, cut.TargetId,
                    cut.Definition.Version, cut.Definition.Digest) { PrecheckId = cut.OperationId, CutDigest = cut.CutDigest }, token);
                if (final.TargetState == "UNKNOWN") throw Hidden();
                if (!final.Frozen || final.Unresolved || final.GateRevision != result.FreezeRevision ||
                    final.TargetState != "CURRENT" || final.EvidenceDigest != evidence.EvidenceDigest ||
                    !Encode(final.Sources).AsSpan().SequenceEqual(Encode(evidence.Sources))) throw StaleSeal();
                await RequireAsync(actor, true, token, seal: true);
                await RequireApprovalAsync(approvals, decision, basis, approvalBytes, token);
            });
            return new PublicationSealResponse(true, result);
        }, ct);

    private Task<string> ModelRevisionAsync(Guid site, Guid model, CancellationToken ct) =>
        db.Database.SqlQuery<string>($"""
            SELECT encode("RowVersion",'base64') AS "Value" FROM public."Space_Model"
            WHERE "TenantId"={Tenant} AND "SiteId"={site} AND "Id"={model} AND NOT "IsDeleted"
            """).SingleAsync(ct);

    private async Task StoreSealAsync(PublicationSealResult result, Guid operation, byte[] approval, byte[] intent,
        PublicationFrontier frontier, PublicationManifest manifest, PublicationWireImage image, CancellationToken ct)
    {
        var d = manifest.Design;
        var publication = result.PublicationId;
        var target = manifest.Definition.TargetId;
        // 在模型锁内对准确前驱追加一行。唯一序号和复合外键共同阻止跳号与分叉。
        if (await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_space_publication_v1.seals(tenant_id,site_id,model_id,version_id,publication_id,
                binding_id,operation_id,source_revision,previous_publication_id,approval,result,intent,intent_digest)
            SELECT {Tenant},{d.SiteId},{d.ModelId},{d.VersionId},{publication},{result.BindingId},{operation},
                {result.SourceRevision},{frontier.PublicationId},{approval},{Encode(result)},{intent},{result.IntentDigest}
            WHERE NOT EXISTS(SELECT FROM cp6_space_publication_v1.seals WHERE tenant_id={Tenant}
                AND model_id={d.ModelId} AND source_revision>{frontier.Revision})
            ON CONFLICT DO NOTHING
            """, ct) != 1) throw StaleSeal();
        var metadata = Encode(new { image.WireVersion, image.RawAlgorithm, image.ContentVersion,
            image.ManifestVersion, image.MemberVersion, image.ProducerRequestVersion, image.ProducerIntentVersion,
            manifest.SnapshotDigest, d.PlanVersion, d.PlanHash, image.Envelope.ContentDigest, manifest.ManifestDigest,
            manifest.MemberManifestDigest, image.Envelope.Publication.ProducerRequestDigest,
            image.Envelope.Publication.ProducerIntentDigest });
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_space_publication_v1.targets(tenant_id,publication_id,target_id,snapshot,raw,raw_sha,metadata)
            VALUES({Tenant},{publication},{target},{manifest.SourceSnapshot},{image.Raw},{image.RawSha},{metadata})
            """, ct);
        var ids = manifest.Bindings.Select(x => x.LogicalId).ToArray();
        var originals = manifest.Bindings.Select(x => Convert.ToBase64String(Encode(x))).ToArray();
        if (await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_space_publication_v1.source_refs(tenant_id,publication_id,logical_id,version_id,content_revision,original)
            SELECT {Tenant},{publication},s.id,{d.VersionId},{d.ContentRevision},decode(s.data,'base64')
            FROM unnest({ids},{originals}) s(id,data)
            """, ct) != manifest.Definition.MemberIds.Length) throw Unknown();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_space_publication_v1.outbox(tenant_id,publication_id,target_id,delivery_id)
            VALUES({Tenant},{publication},{target},{Guid.NewGuid()})
            """, ct);
    }

    private async Task StoreCommandAsync(OperationsAccessV1 access, Guid site, Guid model, string key, Guid operation,
        PublicationSealRequest request, PublicationSealResult result, CancellationToken ct)
    {
        var actor = access.ActorId;
        var bytes = RequestBytes(request);
        var digest = Digest(bytes);
        var journal = new MainOwnerOperationJournalV1(db);
        await journal.Store(SealOwner, SealContract, operation, actor, bytes, result,
            [site, model, request.VersionId, result.PublicationId, result.BindingId],
            new { operationKind = "SOURCE_FREEZE", targetKey = TargetKey(request.VersionId), operationKey = key,
                actor, site, model, digest, result.IntentDigest, result.PublicationId, result.BindingId,
                request.SourceDecisionRef, request.ContextRef, result.SourceRevision }, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_space_publication_v1.commands(tenant_id,version_id,publication_id,operation_key,
                operation_id,actor_id,canonicalization_version,request,request_digest,intent_digest)
            VALUES({Tenant},{request.VersionId},{result.PublicationId},{key},{operation},{actor},{Canonical},
                {bytes},{digest},{result.IntentDigest})
            """, ct);
        access.AtCommit(async token =>
        {
            await RequireAsync(actor, true, token, seal: true);
            var stored = await journal.Read(SealOwner, operation, token);
            if (stored is not { State: "COMMITTED", Contract: SealContract } || stored.Actor != actor ||
                !Matches(stored, bytes) || !stored.Result.AsSpan().SequenceEqual(Encode(result)) ||
                !await db.Database.SqlQuery<bool>($"""
                    SELECT EXISTS(SELECT FROM cp6_space_publication_v1.commands WHERE tenant_id={Tenant}
                        AND version_id={request.VersionId} AND operation_key={key} AND operation_id={operation}
                        AND publication_id={result.PublicationId} AND request_digest={digest}
                        AND intent_digest={result.IntentDigest} AND recorded_xact=pg_current_xact_id()) AS "Value"
                    """).SingleAsync(token)) throw Unknown();
        });
    }
}
