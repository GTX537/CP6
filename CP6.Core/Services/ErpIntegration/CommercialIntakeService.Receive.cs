using System.Text.Json;
using CP6.Core.Services.Plm;
using Npgsql;
using static CP6.Core.Services.ErpIntegration.CommercialProtectionStoreV1;
using static CP6.Core.Services.ErpIntegration.CommercialCanonicalV1;

namespace CP6.Core.Services.ErpIntegration;

public sealed partial class CommercialIntakeService
{
    // 恢复按收件事件寻址，重新核对当前服务范围、原字节和可信路由，再进入相同的幂等路径。
    public async Task<string> ResumeWaitingAsync(EngineeringIntakeCallerV1 caller, Guid eventId, CancellationToken ct = default)
    {
        var claim = await store.RunAsync<(byte[]? Body, string State)>(async (db, tx) =>
        {
            var t = caller.TenantId;
            var access = await HoldAsync(db, tx, t, "receive", ct, service: caller);
            var now = await store.NowAsync(db, tx, ct);
            await using var sql = Command(db, tx, """
                UPDATE erp_integration.ic_inbox_v1 SET attempts=attempts+1,lease_until=@lease,next_attempt=@next
                 WHERE tenant_id=@t AND event_id=@event AND legal=ANY(@legal) AND state='WAITING_PREDECESSOR'
                   AND next_attempt<=@now AND (lease_until IS NULL OR lease_until<=@now) RETURNING original_cipher
                """, ("t", t), ("event", eventId), ("legal", access.Scope.LegalEntities),
                ("now", now), ("lease", now.AddSeconds(15)), ("next", now.AddSeconds(30)));
            if (await sql.ExecuteScalarAsync(ct) is byte[] cipher)
            {
                var original = store.Open<Original>(t, "inbox", eventId.ToString("D"), cipher);
                return (original.Reopen().OriginalBytes(), "WAITING_PREDECESSOR");
            }
            await using var prior = Command(db, tx, """
                SELECT state FROM erp_integration.ic_inbox_v1
                WHERE tenant_id=@t AND event_id=@event AND legal=ANY(@legal)
                """, ("t", t), ("event", eventId), ("legal", access.Scope.LegalEntities));
            return (null, (string?)await prior.ExecuteScalarAsync(ct) ?? throw Failure("REQUEST_NOT_AVAILABLE"));
        }, ct);
        return claim.Body == null ? claim.State : await ReceiveAsync(caller, claim.Body, ct);
    }

    public Task<string> ReceiveAsync(EngineeringIntakeCallerV1 caller, byte[] body, CancellationToken ct = default)
    {
        var bytes = body.ToArray();
        return store.RunAsync(async (db, tx) =>
        {
            var t = caller.TenantId;
            var access = await HoldAsync(db, tx, t, "receive", ct, service: caller);
            var delivery = await Authority.VerifyAsync(db, tx, caller, bytes, ct);
            var route = delivery.Route;
            var trust = delivery.Trust;
            var now = await store.NowAsync(db, tx, ct);
            if (route.Contract != CommercialOriginalV1.Handoff || route.TenantId != t ||
                route.Authority != "MAIN_INTAKE" || route.Consumer != route.Authority ||
                !access.Scope.LegalEntities.Contains(route.LegalEntityKey) || trust.Authority != "CRM_HO" ||
                trust.TenantId != t || trust.Producer != route.Producer || trust.ContractVersion != route.Contract ||
                trust.Epoch != route.Epoch || trust.CredentialSubject != caller.ClientId ||
                string.IsNullOrWhiteSpace(trust.VerificationRef) || trust.VerifiedAt > now) throw Failure("FORBIDDEN");
            var wire = CommercialOriginalV1.Capture(route, delivery.BodyHash, bytes);
            var source = wire.Coordinates.Source;
            var h = source.HandoffId;
            var v = CommercialWireV1.Revision(source.RequestVersion);
            var id = Guid.Parse(wire.Coordinates.EventId);
            var cipher = store.Seal(t, "inbox", wire.Coordinates.EventId, new Original(delivery, bytes));
            using var document = JsonDocument.Parse(bytes);
            var submitted = document.RootElement.GetProperty("createdAt").GetDateTimeOffset();
            if (submitted > trust.VerifiedAt) throw Failure("SOURCE_TIME_INVALID");
            await LockRoot(db, tx, t, h, ct);
            await LockKeyAsync(db, tx, "ic-event", t, wire.Coordinates.EventId, ct);
            await LockKeyAsync(db, tx, "ic-intent", t, source.IntentId.ToString("D"), ct);
            var status = await BindAsync(db, tx, wire, id, v, cipher, now, ct);
            if (status.EndsWith("CONFLICT", StringComparison.Ordinal))
            {
                await using var quarantine = Command(db, tx, """
                    INSERT INTO erp_integration.ic_quarantine_v1 VALUES(@t,@id,@hash,@cipher,@code,@now)
                    ON CONFLICT DO NOTHING;
                    UPDATE erp_integration.ic_inbox_v1 SET state='CONFLICT',safe_code=@code,
                        missing_from=NULL,missing_to=NULL,lease_until=NULL,next_attempt=NULL
                    WHERE tenant_id=@t AND event_id=@id AND body_hash=@hash AND state='WAITING_PREDECESSOR'
                      AND @code<>'EVENT_BODY_CONFLICT'
                    """, ("t", t), ("id", id), ("hash", wire.BodyHash), ("cipher", cipher), ("code", status), ("now", now));
                if (await quarantine.ExecuteNonQueryAsync(ct) > 0) await Advance(db, tx, t, ct);
            }
            await CheckDeadline(db, tx, access.Scope.ValidUntil, ct);
            return status;
        }, ct);
    }

    private async Task<string> BindAsync(NpgsqlConnection db, NpgsqlTransaction tx, CommercialOriginalV1 wire,
        Guid id, long v, byte[] cipher, DateTimeOffset now, CancellationToken ct)
    {
        var route = wire.Route;
        var t = route.TenantId;
        var source = wire.Coordinates.Source;
        var h = source.HandoffId;
        var legal = route.LegalEntityKey;
        var binding = Digest("IC-HANDOFF-BINDING-1", new
        {
            tenantId = t,
            sourceSystem = "CRM_HO",
            handoffId = h,
            route.Authority,
            route.LegalEntityKey,
            source.AccountId,
            source.OpportunityId,
            processingType = "ESTIMATE_AND_QUOTE"
        });
        using var doc = JsonDocument.Parse(wire.OriginalBytes());
        var semantic = Digest("IC-HANDOFF-ALIAS-1", doc.RootElement, omitRoot: ["eventId"]);
        string? prior = null;
        await using (var original = Command(db, tx, """
            SELECT body_hash,state,original_cipher FROM erp_integration.ic_inbox_v1 WHERE tenant_id=@t AND event_id=@id
            """, ("t", t), ("id", id)))
        await using (var reader = await original.ExecuteReaderAsync(ct))
        {
            if (await reader.ReadAsync(ct))
            {
                if (reader.GetString(0) != wire.BodyHash ||
                    store.Open<Original>(t, "inbox", id.ToString("D"), (byte[])reader[2]).Transport.Route != route)
                    return "EVENT_BODY_CONFLICT";
                prior = reader.GetString(1);
                if (prior != "WAITING_PREDECESSOR") return prior;
            }
        }

        await using var root = Command(db, tx, """
            SELECT binding_digest FROM erp_integration.ic_handoff_v1 WHERE tenant_id=@t AND h=@h
            """, ("t", t), ("h", h));
        var frozen = (string?)await root.ExecuteScalarAsync(ct);
        if (frozen != null && frozen != binding) return "HANDOFF_IDENTITY_BINDING_CONFLICT";
        await using var intent = Command(db, tx, """
            SELECT true FROM erp_integration.ic_request_v1 WHERE tenant_id=@t AND intent_id=@intent AND (h<>@h OR v<>@v)
            """, ("t", t), ("h", h), ("v", v), ("intent", source.IntentId));
        if (await intent.ExecuteScalarAsync(ct) is true) return "INTENT_BINDING_CONFLICT";
        var existing = await Find(db, tx, t, h, v, ct);
        if (existing != null)
        {
            using var old = JsonDocument.Parse(existing.Wire.OriginalBytes());
            if (semantic != Digest("IC-HANDOFF-ALIAS-1", old.RootElement, omitRoot: ["eventId"]))
                return "REQUEST_CONTENT_CONFLICT";
        }
        var state = existing?.State ?? "RECEIVED";
        if (v > 1 && existing == null)
        {
            var predecessor = await Predecessor(db, tx, t, h, v, doc.RootElement.GetProperty("supersession"), now, ct);
            if (predecessor == "PREDECESSOR_CONFLICT") return predecessor;
            state = predecessor;
        }
        if (prior == state) return state;
        await using var inbox = Command(db, tx, """
            INSERT INTO erp_integration.ic_inbox_v1(tenant_id,event_id,h,v,legal,body_hash,intent_digest,received_at,original_cipher,state,
                missing_from,missing_to,next_attempt)
            VALUES(@t,@id,@h,@v,@legal,@hash,@digest,@now,@cipher,@state,
                CASE WHEN @state='WAITING_PREDECESSOR' THEN @v-1 END,
                CASE WHEN @state='WAITING_PREDECESSOR' THEN @v-1 END,
                CASE WHEN @state='WAITING_PREDECESSOR' THEN @now+interval '1 second' END)
            ON CONFLICT(tenant_id,event_id) DO UPDATE SET state=excluded.state,missing_from=NULL,missing_to=NULL,
                lease_until=NULL,next_attempt=NULL RETURNING received_at
            """, ("t", t), ("h", h), ("v", v), ("id", id), ("legal", legal), ("hash", wire.BodyHash),
            ("digest", source.IntentDigest), ("now", now), ("cipher", cipher), ("state", state));
        var received = (DateTime)(await inbox.ExecuteScalarAsync(ct))!;
        if (existing == null && state == "RECEIVED")
        {
            if (frozen == null)
            {
                if (v != 1) throw Failure("ORIGINAL_UNPROVEN");
                await using var create = Command(db, tx, """
                    INSERT INTO erp_integration.ic_handoff_v1 VALUES
                        (@t,@h,@authority,@legal,@account,@opportunity,'ESTIMATE_AND_QUOTE',@digest,@binding,@now)
                    """, ("t", t), ("h", h), ("authority", route.Authority), ("legal", legal), ("account", source.AccountId),
                    ("opportunity", source.OpportunityId), ("digest", source.IntentDigest), ("binding", binding), ("now", now));
                await create.ExecuteNonQueryAsync(ct);
            }
            await using var promote = Command(db, tx, """
                INSERT INTO erp_integration.ic_request_v1 VALUES(@t,@h,@v,@legal,@id,@intent,@digest,@semantic,@received,@v);
                INSERT INTO erp_integration.ic_slot_v1 AS s VALUES(@t,@h,@v,@v)
                ON CONFLICT(tenant_id,h) DO UPDATE SET current_v=@v,slot_version=s.slot_version+1 WHERE s.current_v=@v-1
                """, ("t", t), ("h", h), ("v", v), ("legal", legal), ("id", id), ("intent", source.IntentId),
                ("digest", source.IntentDigest), ("semantic", semantic), ("received", received));
            if (await promote.ExecuteNonQueryAsync(ct) != 2) throw Failure("STALE");
        }
        await Advance(db, tx, t, ct);
        return state;
    }

    private async Task<string> Predecessor(NpgsqlConnection db, NpgsqlTransaction tx, Guid t, Guid h, long v,
        JsonElement next, DateTimeOffset now, CancellationToken ct)
    {
        await using var command = Command(db, tx, """
            SELECT d.outcome,d.receipt_id,d.business_digest,r.intent_digest,d.evidence_cipher,d.recorded_at,s.current_v,s.slot_version
            FROM erp_integration.ic_decision_v1 d JOIN erp_integration.ic_request_v1 r USING(tenant_id,h,v)
            JOIN erp_integration.ic_slot_v1 s USING(tenant_id,h) WHERE d.tenant_id=@t AND d.h=@h AND d.v=@v-1
            """, ("t", t), ("h", h), ("v", v));
        await using var read = await command.ExecuteReaderAsync(ct);
        if (!await read.ReadAsync(ct)) return "WAITING_PREDECESSOR";
        var audit = store.Open<Audit>(t, "decision", read.GetString(1), (byte[])read[4]);
        var at = next.GetProperty("recordedAt").GetDateTimeOffset();
        return read.GetString(0) == "NEEDS_INFO" && read.GetInt64(6) == v - 1 && at >= read.GetDateTime(5) && at <= now &&
            next.GetProperty("priorMainReceiptId").ValueEquals(read.GetString(1)) &&
            next.GetProperty("priorIntakeBusinessDigest").ValueEquals(read.GetString(2)) &&
            next.GetProperty("priorIntakeOrdinal").ValueEquals("1") &&
            next.GetProperty("priorIntentDigest").ValueEquals(read.GetString(3)) &&
            next.GetProperty("expectedHandoffSlotVersion").ValueEquals(Version(read.GetInt64(7))) &&
            next.GetProperty("committedHandoffSlotVersion").ValueEquals(Version(v)) &&
            next.GetProperty("needsInfoEvidence").Deserialize<IcEvidenceRefV1>(CommercialCanonicalV1.Json) == audit.OwnerEvidence
            ? "RECEIVED" : "PREDECESSOR_CONFLICT";
    }
}
