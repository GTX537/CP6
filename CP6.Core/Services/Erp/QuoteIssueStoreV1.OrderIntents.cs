using System.Security.Cryptography;
using System.Text.Json;
using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;
using Journal = CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Erp;

internal sealed partial class QuoteIssueStoreV1
{
    private const string IntentOwner = "Main.Erp.QuoteIntent.v1";
    private const string IntentContract = "QTN-INTENT/1";
    private sealed record IntentRequest(Guid Tenant, Guid Environment, Guid Actor, string Operation, string Method,
        string Route, QuoteIntentAttemptV1 Attempt, string? Fact);
    private sealed record IntentEnvelope(Guid Version, byte[] Material, IntentRequest Request,
        QuoteOfferHeadersV1 Headers, string ResultDigest, byte[] Mac);

    private IntentRequest IntentRequestFor(Guid actor, QuoteIntentAttemptV1 attempt, QuoteOfferHeadersV1 headers,
        QuoteIntentCommandV1 reply) =>
        new(Tenant, environment, actor, attempt.Action, "POST", attempt.Route, attempt,
            attempt.Order == null ? null : Digest(new { headers, actor, Tenant, environment, reply.Order }));

    private static byte[] IntentMac(Guid version, byte[] material, IntentRequest request) =>
        HMACSHA256.HashData(material, Journal.Encode(new { domain = IntentContract, version, request }));

    private static object IntentAudit(QuoteIntentCommandV1 reply, Protected payload) =>
        new { reply.Action, reply.CommandKey, reply.Intent.OrderIntentId,
            reply.Intent.Revision, reply.Intent.State, digest = Digest(payload) };

    internal async Task RecordIntent(Guid actor, QuoteIntentAttemptV1 attempt, QuoteOfferHeadersV1 headers,
        QuoteIntentCommandV1 reply, CancellationToken ct)
    {
        var address = Address(actor, attempt.CommandKey);
        var request = IntentRequestFor(actor, attempt, headers, reply);
        var version = Guid.NewGuid();
        var material = RandomNumberGenerator.GetBytes(32);
        try
        {
            var payload = new Protected(Seal($"intent-result/{address:D}", reply));
            var envelope = new IntentEnvelope(version, material, request, headers, Digest(payload),
                IntentMac(version, material, request));
            await new Journal(db).Store(IntentOwner, IntentContract, address, actor,
                Seal($"intent-command/{address:D}", envelope), payload, [attempt.QuoteId, environment, reply.Intent.OrderIntentId],
                IntentAudit(reply, payload), ct);
        }
        finally { CryptographicOperations.ZeroMemory(material); }
    }

    // 暂写只用于本次提交前复读。公开查回先排除本事务（包括已释放保存点）的任何暂写。
    internal async Task<(QuoteIntentAttemptV1 Attempt, QuoteIntentCommandV1 Result)?> OriginalIntent(
        Guid actor, Guid key, CancellationToken ct, bool own = false)
    {
        if (!own) await EngineeringQuoteStoreV1.RequireCommitted(db, ct);
        var address = Address(actor, key);
        var journal = new Journal(db);
        var row = own ? await journal.Read(IntentOwner, address, ct) : await journal.ReadCommitted(IntentOwner, address, ct);
        if (row == null) return null;
        if (row.Actor != actor || row.Objects.Length != 3 || row.Objects[1] != environment) throw Missing();
        if (row.State != "COMMITTED" || row.Contract != IntentContract || row.Input == null ||
            row.Digest != Journal.Digest(row.Input)) throw Corrupt();
        var envelope = Open<IntentEnvelope>($"intent-command/{address:D}", row.Input);
        try
        {
            var payload = JsonSerializer.Deserialize<Protected>(row.Result) ?? throw Corrupt();
            var reply = Open<QuoteIntentCommandV1>($"intent-result/{address:D}", payload.Bytes);
            var attempt = envelope.Request.Attempt;
            var received = FormalQuoteOwnerV1.IntentCommandHeaders(envelope.Headers, attempt.IntentId.HasValue || attempt.Order != null);
            var request = IntentRequestFor(actor, attempt, envelope.Headers, reply);
            if (received != (key, attempt.IfMatch, attempt.IntentIfMatch) || attempt.CommandKey != key ||
                envelope.Version == Guid.Empty || envelope.Material.Length != 32 ||
                !CryptographicOperations.FixedTimeEquals(envelope.Mac, IntentMac(envelope.Version, envelope.Material,
                    request)) || envelope.Request != request ||
                envelope.ResultDigest != Digest(payload) || reply.CommandKey != key || reply.Action != attempt.Action ||
                reply.Intent.QuoteId != attempt.QuoteId || reply.Intent.QuoteId != row.Objects[0] ||
                reply.Intent.OrderIntentId != row.Objects[2] || (attempt.Preview == null) != (reply.Preview == null) ||
                (attempt.Order == null) != (reply.Order == null) ||
                attempt.Order is { } input && (attempt.IfMatch == null || attempt.IntentIfMatch == null ||
                    attempt.Preview != null || attempt.Prepare != null || attempt.Cancel != null || attempt.IntentId != null ||
                    input.OrderIntentId != reply.Intent.OrderIntentId || input.PlanId != reply.Order!.PlanId ||
                    reply.Order.Source.OrderIntentId != input.OrderIntentId || attempt.VersionNo != reply.Intent.VersionNo ||
                    reply.Intent.State != "COMMITTED" || reply.Intent.Revision != 2) ||
                attempt.Preview is { } preview && (preview.OrderIntentId != reply.Intent.OrderIntentId ||
                    attempt.VersionNo != reply.Intent.VersionNo || reply.Preview!.SalesOrganization != preview.SalesOrganization) ||
                !await db.Database.SqlQuery<bool>($"""
                    SELECT EXISTS(SELECT FROM cp6_main_owner_v1.operations WHERE tenant_id={Tenant}
                      AND owner={IntentOwner} AND operation_id={address}
                      AND audit_json=CAST({JsonSerializer.Serialize(IntentAudit(reply, payload))} AS jsonb)) AS "Value"
                    """).SingleAsync(ct)) throw Corrupt();
            return (attempt, reply);
        }
        catch (JsonException) { throw Corrupt(); }
        catch (OrderPriceCorrectionException e) when (e.Status is 400 or 428) { throw Corrupt(); }
        finally { CryptographicOperations.ZeroMemory(envelope.Material); }
    }

    internal async Task<Guid> OrderActor(Guid root, Guid intent, CancellationToken ct)
    {
        await EngineeringQuoteStoreV1.RequireCommitted(db, ct);
        return await db.Database.SqlQuery<Guid?>($"""
            SELECT actor_id AS "Value" FROM cp6_main_owner_v1.operations
            WHERE tenant_id={Tenant} AND owner={IntentOwner} AND contract={IntentContract}
              AND object_ids=ARRAY[{root},{environment},{intent}]
              AND audit_json->>'Action'='ORDER_SOURCE_REQUEST' AND state='COMMITTED'
            """).SingleOrDefaultAsync(ct) ?? throw Corrupt();
    }

    internal async Task<(QuoteIntentAttemptV1 Attempt, QuoteIntentCommandV1 Result)> OrderForIntent(
        Guid actor, Guid root, Guid intent, CancellationToken ct)
    {
        await EngineeringQuoteStoreV1.RequireCommitted(db, ct);
        var command = await db.Database.SqlQuery<Guid?>($"""
            SELECT (audit_json->>'CommandKey')::uuid AS "Value" FROM cp6_main_owner_v1.operations
            WHERE tenant_id={Tenant} AND owner={IntentOwner} AND actor_id={actor} AND contract={IntentContract}
              AND object_ids[1]={root} AND object_ids[2]={environment} AND object_ids[3]={intent}
              AND audit_json->>'Action'='ORDER_SOURCE_REQUEST' AND state='COMMITTED'
            """).SingleOrDefaultAsync(ct) ?? throw Missing();
        return await OriginalIntent(actor, command, ct) ?? throw Corrupt();
    }
}
