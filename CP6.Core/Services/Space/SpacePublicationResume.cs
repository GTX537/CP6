using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Space;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PublicationResumeRequest(Guid AttemptId,
    [property: JsonConverter(typeof(DeliveryRevisionConverter))] string ExpectedAttemptRevision, string Step,
    string ContextRef, string Reason);

// 兼容原交付 GET 的整数与页面无损保存的十进制文本，入账统一使用文本。
internal sealed class DeliveryRevisionConverter : JsonConverter<string>
{
    public override string Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        reader.TokenType switch
        {
            JsonTokenType.String => reader.GetString()!,
            JsonTokenType.Number when reader.TryGetInt64(out var value) => value.ToString(CultureInfo.InvariantCulture),
            _ => throw new JsonException("交付修订必须为正整数。")
        };

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(value);
}

public sealed record PublicationResumeResult(string OperationKind, string TargetKey, string OperationKey,
    string RequestDigest, Guid PublicationId, Guid TargetId, Guid DeliveryId, string RawSha, string IntentDigest,
    Guid AttemptId, string ExpectedAttemptRevision, string Step, string AttemptRevision, string TransportState,
    string WmsAdoption, bool OriginalResultAvailable, string? ErrorCode);

public sealed record PublicationRegistrationReferences(string ContextRef, string AdapterRef);
public sealed record PublicationDeliveryProgress(Guid PublicationId, Guid TargetId, Guid DeliveryId, string RawSha,
    DateTimeOffset CheckedAt, PublicationDeliveryResult? Current, bool CanRegister, string[] AllowedSteps)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PublicationRegistrationReferences? FirstRegistration { get; init; }
}

public sealed partial class SpacePublicationParticipant
{
    private const string ResumeOwner = "Main.Space.DeliveryResume.v1";
    private const string StepOwner = "Main.Space.DeliveryStep.v1";
    private const string ResumeContract = "SPACE-DELIVERY-RESUME/1";
    private const string ResumeKind = "SOURCE_DELIVERY_RESUME";
    private const string QueryStep = "QUERY_ORIGINAL";
    private sealed record ResumeInput(string Version, Guid DeliveryId, PublicationResumeRequest Request);
    private static string ResumeTarget(Guid delivery, string step) => $"source-resume:{delivery:D}:{step}";
    private static byte[] ResumeBytes(Guid delivery, PublicationResumeRequest request) =>
        Encode(new ResumeInput("space-delivery-resume-request-v1", delivery, request));

    // 两个域各有唯一主键。定位之后还需逐字节核实原请求和业务对象。
    private static Guid ResumeId(object locator) => new(SHA256.HashData(Encode(locator)).AsSpan(0, 16));
    private static Guid KeyId(Guid delivery, string step, string key) =>
        ResumeId(new { ResumeKind, TargetKey = ResumeTarget(delivery, step), OperationKey = key });
    private static Guid StepId(Guid delivery, PublicationResumeRequest request) =>
        ResumeId(new { delivery, request.AttemptId, request.ExpectedAttemptRevision, request.Step });

    private static PublicationResumeResult ResumeResult(PublicationDeliveryResult current, string key,
        PublicationResumeRequest request) => new(ResumeKind, ResumeTarget(current.DeliveryId, request.Step), key,
            Digest(ResumeBytes(current.DeliveryId, request)), current.PublicationId, current.TargetId, current.DeliveryId,
            current.RawSha, current.IntentDigest, current.AttemptId, request.ExpectedAttemptRevision, request.Step,
            current.AttemptRevision.ToString(CultureInfo.InvariantCulture), current.TransportState, current.WmsAdoption,
            current.OriginalResultAvailable, current.ErrorCode);

    // 只有可读且已核全封存、原槽和操作历史的目标才允许显示为空。
    public async Task<PublicationDeliveryProgress> DeliveryProgressAsync(Guid actor, Guid site, Guid model, Guid version,
        Guid delivery, bool siteWritable, CancellationToken ct)
    {
        var address = await DeliveryAddressFor(delivery).SingleOrDefaultAsync(ct);
        if (address == null || address.Version != version) throw Hidden();
        var source = await FrozenSourceAsync(site, model, version, address.Publication, address.Target, ct);
        if (source.DeliveryId != delivery) throw Hidden();
        var current = await ReadDeliveryHeadAsync(site, model, version, delivery, address, ct);
        var writable = siteWritable;
        if (writable)
        {
            try { await RequireAsync(actor, true, ct, seal: true); }
            catch (OrderPriceCorrectionException denied) when (denied.Status == 404) { writable = false; }
        }
        var register = current == null || DeliveryProvider != null && current.TransportState is "STOPPED" or "HOLD_OWNER_GATE";
        PublicationRegistrationReferences? references = null;
        if (current?.TransportState is "HOLD_OWNER_GATE" or "STOPPED")
        {
            // 接手人可能是最新一次的申请人。只按首次登记的提交人披露，且仍须通过上方的当前读门。
            var first = await Attempts().SingleOrDefaultAsync(a => a.Delivery == delivery && a.Revision == 1 &&
                a.Committed && a.Actor == actor, ct);
            if (first != null)
            {
                if (first.Attempt != current.AttemptId)
                    await VerifyAttemptAsync(site, model, version, source, await SlotAsync(delivery, ct) ?? throw Unavailable(), first, ct);
                var request = Decode<DeliveryInput>(first.Request).Request;
                references = new(request.ContextRef, request.AdapterRef);
            }
        }
        return new(address.Publication, address.Target, delivery, source.RawSha, await DeliveryClockAsync(ct),
            current, writable && register, writable && current != null ? current.AllowedSteps : []) { FirstRegistration = references };
    }

    public async Task<PublicationResumeResult?> LookupResumeAsync(Guid site, Guid model, Guid version,
        Guid delivery, string step, string key, PublicationResumeRequest? body, CancellationToken ct)
    {
        var id = KeyId(delivery, step, key);
        var row = await CommittedResumeAsync(ResumeOwner, id, ct);
        if (row == null) return null;
        // 站点与模型已在外层过门。命中后用普通 GET 复核仓库读域，再恢复该操作选择的原尝试。
        var head = await DeliveryAsync(site, model, version, delivery, ct);
        if (row.Objects is not [_, var originalAttempt]) throw Unavailable();
        var input = ReadResume(row, delivery, originalAttempt);
        if (input.Step != step || !row.Objects.SequenceEqual([delivery, input.AttemptId])) throw Unavailable();
        var attempt = await Attempts().SingleOrDefaultAsync(a => a.Attempt == input.AttemptId &&
            a.Delivery == delivery && a.Committed, ct) ?? throw Unavailable();
        var original = await RecoverDeliveryAsync(site, model, version, attempt, ct);
        if (original.AttemptId != head.AttemptId) await CurrentTransportAsync(original, ct);
        var effect = await ReadStepAsync(original, input, ct) ?? throw Unavailable();
        var result = ResumeResult(effect, key, input);
        if (!row.Result.AsSpan().SequenceEqual(Encode(result))) throw Unavailable();
        if (body != null && !Matches(row, ResumeBytes(delivery, body))) throw new OrderPriceCorrectionException("REQUEST_CONTENT_CONFLICT", 409);
        return result;
    }

    private Task<Original?> CommittedResumeAsync(string domain, Guid id, CancellationToken ct) =>
        db.Database.SqlQuery<Original>($"""
            SELECT actor_id AS "Actor",contract AS "Contract",state AS "State",input_bytes AS "Input",
                input_sha256 AS "Digest",result_bytes AS "Result",object_ids AS "Objects"
            FROM cp6_main_owner_v1.operations
            WHERE tenant_id={Tenant} AND owner={domain} AND operation_id={id}
                AND xmin IS DISTINCT FROM pg_current_xact_id_if_assigned()::xid
                AND audit_json->>'TransactionId' IS DISTINCT FROM pg_current_xact_id_if_assigned()::text
            """).SingleOrDefaultAsync(ct);

    private static PublicationResumeRequest ReadResume(Original row, Guid delivery, Guid attempt)
    {
        if (row is not { State: "COMMITTED", Contract: ResumeContract, Input: not null } ||
            row.Actor == Guid.Empty || !row.Objects.SequenceEqual([delivery, attempt])) throw Unavailable();
        var input = Decode<ResumeInput>(row.Input);
        if (input.DeliveryId != delivery || input.Request?.AttemptId != attempt || input.Request.Step != QueryStep ||
            !Matches(row, ResumeBytes(delivery, input.Request))) throw Unavailable();
        return input.Request;
    }

    private async Task<PublicationDeliveryResult?> ReadStepAsync(PublicationDeliveryResult queued,
        PublicationResumeRequest request, CancellationToken ct)
    {
        var row = await CommittedResumeAsync(StepOwner, StepId(queued.DeliveryId, request), ct);
        if (row == null) return null;
        var first = ReadResume(row, queued.DeliveryId, queued.AttemptId);
        if (first.Step != request.Step || first.ExpectedAttemptRevision != request.ExpectedAttemptRevision ||
            !long.TryParse(first.ExpectedAttemptRevision, NumberStyles.None, CultureInfo.InvariantCulture, out var revision) ||
            revision is < 1 or long.MaxValue) throw Unavailable();
        var effect = (await ProgressAsync(queued, ct, revision + 1)).Current;
        if (effect.AttemptRevision != revision + 1 ||
            !row.Result.AsSpan().SequenceEqual(Encode(ResumeResult(effect, "", first)))) throw Unavailable();
        if (first.ContextRef != request.ContextRef) throw new OrderPriceCorrectionException("SOURCE_INTENT_CONFLICT", 409);
        return effect;
    }

    public async Task<PublicationResumeResult> ResumeDeliveryAsync(Guid actor, Guid delivery, string key,
        PublicationResumeRequest request, SpaceTargetAdoptionService warehouse, CancellationToken ct)
    {
        var target = request.AttemptId;
        var keyId = KeyId(delivery, request.Step, key);
        var stepId = StepId(delivery, request);
        var bytes = ResumeBytes(delivery, request);
        var expected = long.Parse(request.ExpectedAttemptRevision, CultureInfo.InvariantCulture);

        async Task<(PublicationDeliveryResult Current, PublicationResumeResult? Done)> SelectOrRecord(
            OperationsAccessV1 access, bool recording, SpaceDeliveryProofV1? proof, string? failure, CancellationToken t)
        {
            if (access.ActorId != actor || !await Attempts().AnyAsync(a => a.Delivery == delivery &&
                a.Attempt == target && a.Committed, t)) throw Hidden();
            var (queued, reader) = await TransportOriginalAsync(access, target, t);
            if (queued.DeliveryId != delivery) throw Hidden();
            await HoldDeliveryHeadAsync(delivery, t);
            var prior = await CommittedResumeAsync(ResumeOwner, keyId, t);
            if (prior != null && !Matches(prior, bytes)) throw new OrderPriceCorrectionException("REQUEST_CONTENT_CONFLICT", 409);
            var alias = await ReadStepAsync(queued, request, t);
            if (prior != null && alias == null) throw Unavailable();
            PublicationDeliveryResult effect;
            if (alias == null)
            {
                var progress = await ProgressAsync(queued, t);
                var head = progress.Current;
                if (head.AttemptRevision != expected || request.Step != QueryStep ||
                    !head.AllowedSteps.Contains(request.Step)) throw StaleTransport();
                if (!recording) return (head, null);
                // 即使原件的业务阶段未变，本次核验也有自己的修订，供下一次显式查询选择。
                effect = (await AppendTransportAsync(access, progress, proof == null ? "UNAVAILABLE" : "OBSERVE",
                    null, proof, failure, t)).Current;
            }
            else effect = alias;
            // 已采用的原结果和别名均需当前完整库位读权，不能沿用另一位经办人的可见范围。
            if (effect.WmsResult is { Receipt: not null } view)
                await reader.Locations(view.Plan.Members.Select(m => m.LocationId).ToArray(), t);
            var result = ResumeResult(effect, key, request);
            if (prior != null)
            {
                ReadResume(prior, delivery, target);
                if (!prior.Result.AsSpan().SequenceEqual(Encode(result))) throw Unavailable();
                return (effect, result);
            }
            var journal = new MainOwnerOperationJournalV1(db);
            var tx = await db.Database.SqlQueryRaw<string>("""SELECT pg_current_xact_id()::text AS "Value" """).SingleAsync(t);
            var audit = new { TransactionId = tx, result.OperationKind, result.TargetKey, result.OperationKey,
                result.RequestDigest, result.Step, result.ExpectedAttemptRevision, result.AttemptRevision,
                queued.RequesterId, HandlerId = actor, result.TransportState, result.WmsAdoption, result.ErrorCode };
            var original = ResumeResult(effect, "", request);
            if (alias == null) await journal.Store(StepOwner, ResumeContract, stepId, actor, bytes, original, [delivery, target], audit, t);
            await journal.Store(ResumeOwner, ResumeContract, keyId, actor, bytes, result, [delivery, target], audit, t);
            access.AtCommit(async final =>
            {
                async Task Verify(string domain, Guid id, PublicationResumeResult stored)
                {
                    var row = await journal.Read(domain, id, final) ?? throw Unavailable();
                    ReadResume(row, delivery, target);
                    if (row.Actor != actor || !Matches(row, bytes) || !row.Result.AsSpan().SequenceEqual(Encode(stored)))
                        throw Unavailable();
                }
                if (alias == null) await Verify(StepOwner, stepId, original);
                await Verify(ResumeOwner, keyId, result);
                await RequireAsync(actor, true, final, seal: true);
            });
            return (effect, result);
        }

        var selection = await TransportTransaction((access, t) => SelectOrRecord(access, false, null, null, t), ct);
        if (selection.Done != null) return selection.Done;
        RequireOutsideTransaction();
        var selected = selection.Current;
        var (proof, failure) = await ReadTransportProofAsync(_ => warehouse, selected, null, false, null, ct);
        var final = await TransportTransaction((access, t) => SelectOrRecord(access, true, proof, failure, t), ct);
        return final.Done ?? throw Unavailable();
    }
}
