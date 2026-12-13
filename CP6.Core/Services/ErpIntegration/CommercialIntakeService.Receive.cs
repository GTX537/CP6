using System.Text.Json;
using CP6.Core.Services.Plm;
using Npgsql;
using static CP6.Core.Services.ErpIntegration.CommercialProtectionStoreV1;
using static CP6.Core.Services.ErpIntegration.CommercialCanonicalV1;

namespace CP6.Core.Services.ErpIntegration;

public sealed partial class CommercialIntakeService
{
    private sealed record Lease(Guid EventId, Guid Token, int Attempt, DateTimeOffset Until, CommercialOriginalV1 Original);

    // 领取与业务分开提交。attempts 单调递增作为租约修订，过期重领不复用旧令牌。
    public async Task<string> ResumeWaitingAsync(EngineeringIntakeCallerV1 caller, Guid eventId, CancellationToken ct = default)
    {
        var claim = await store.RunAsync<(Lease? Lease, string State)>(async (db, tx) =>
        {
            var t = caller.TenantId;
            var access = await HoldAsync(db, tx, t, "receive", ct, service: caller);
            var now = await store.NowAsync(db, tx, ct);
            var token = Guid.NewGuid();
            var until = now.AddSeconds(30);
            // 第 20 次领取后若处理进程退出，下次过期扫描只交给受理 Owner，不再自动执行。
            await using var sql = Command(db, tx, """
                UPDATE erp_integration.ic_inbox_v1 SET
                    state=CASE WHEN attempts=20 THEN 'DEAD' ELSE state END,
                    safe_code=CASE WHEN attempts=20 THEN 'PREDECESSOR_REVIEW_REQUIRED' END,
                    lease_token=CASE WHEN attempts<20 THEN @token END,
                    lease_until=CASE WHEN attempts<20 THEN @until END,
                    next_attempt=CASE WHEN attempts<20 THEN @now + CASE
                        WHEN attempts=0 THEN interval '5 seconds' WHEN attempts=1 OR attempts=19 THEN interval '30 seconds'
                        WHEN attempts=2 THEN interval '120 seconds' ELSE interval '600 seconds' END END,
                    attempts=LEAST(attempts+1,20)
                 WHERE tenant_id=@t AND event_id=@event AND legal=ANY(@legal) AND state='WAITING_PREDECESSOR'
                   AND next_attempt<=@now AND (lease_until IS NULL OR lease_until<=@now)
                 RETURNING state,attempts,original_cipher,route_version,producer,contract,epoch
                """, ("t", t), ("event", eventId), ("legal", access.Scope.LegalEntities),
                ("now", now), ("token", token), ("until", until));
            await using (var read = await sql.ExecuteReaderAsync(ct))
            {
                if (await read.ReadAsync(ct))
                {
                    var state = read.GetString(0);
                    var attempt = read.GetInt32(1);
                    var original = store.Open<Original>(t, "inbox", eventId.ToString("D"), (byte[])read[2]).Reopen();
                    if (!MatchesRoute(original.Route, read, 3) || original.Coordinates.EventId != eventId.ToString("D"))
                        throw Failure("ORIGINAL_UNPROVEN");
                    await read.DisposeAsync();
                    await CheckDeadline(db, tx, access.Scope.ValidUntil, ct);
                    if (state == "DEAD")
                    {
                        await Advance(db, tx, t, ct);
                        return (null, state);
                    }
                    return (new(eventId, token, attempt, until, original), state);
                }
            }
            return (null, await CurrentState(db, tx, access));
        }, ct);
        if (claim.Lease == null) return claim.State;
        try { return await ReceiveCore(caller, claim.Lease.Original.OriginalBytes(), claim.Lease, ct); }
        catch (CommercialProtocolException ex) when (ex.Code == "LEASE_EXPIRED")
        {
            // 迟到事务已完整回滚，只读实际接管后的状态。
            return await store.RunAsync(async (db, tx) =>
            {
                var access = await HoldAsync(db, tx, caller.TenantId, "receive", ct, service: caller);
                return await CurrentState(db, tx, access);
            }, ct);
        }

        async Task<string> CurrentState(NpgsqlConnection db, NpgsqlTransaction tx, Access access)
        {
            await using var prior = Command(db, tx, """
                SELECT state FROM erp_integration.ic_inbox_v1
                WHERE tenant_id=@t AND event_id=@event AND legal=ANY(@legal)
                """, ("t", caller.TenantId), ("event", eventId), ("legal", access.Scope.LegalEntities));
            var state = (string?)await prior.ExecuteScalarAsync(ct) ?? throw Failure("REQUEST_NOT_AVAILABLE");
            await CheckDeadline(db, tx, access.Scope.ValidUntil, ct);
            return state;
        }
    }

    public Task<string> ReceiveAsync(EngineeringIntakeCallerV1 caller, byte[] body, CancellationToken ct = default) =>
        ReceiveCore(caller, body.ToArray(), null, ct);

    private Task<string> ReceiveCore(EngineeringIntakeCallerV1 caller, byte[] bytes, Lease? lease, CancellationToken ct)
    {
        return store.RunAsync(async (db, tx) =>
        {
            var t = caller.TenantId;
            var access = await HoldAsync(db, tx, t, "receive", ct, service: caller);
            if (bytes.Length > CommercialOriginalV1.MaximumBodyBytes) throw Failure("CONTRACT_BODY_SIZE");
            using var document = JsonDocument.Parse(bytes);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("schemaVersion", out var schema) || schema.ValueKind != JsonValueKind.String)
                throw Failure("CONTRACT_INVALID");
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
            // 内部续办没有新投递。当前核验若已指向别的冻结路由，不把它作为原租约的证据。
            if (lease != null && lease.Original.Route != route) throw Failure("LEASE_EXPIRED");
            var source = wire.Coordinates.Source;
            var h = source.HandoffId;
            var v = CommercialWireV1.Revision(source.RequestVersion);
            var id = Guid.Parse(wire.Coordinates.EventId);
            var cipher = store.Seal(t, "inbox", wire.Coordinates.EventId, new Original(delivery, bytes));
            var submitted = document.RootElement.GetProperty("createdAt").GetDateTimeOffset();
            if (submitted > trust.VerifiedAt) throw Failure("SOURCE_TIME_INVALID");
            await LockRoot(db, tx, t, h, ct);
            await LockKeyAsync(db, tx, "ic-event", t, wire.Coordinates.EventId, ct);
            await LockKeyAsync(db, tx, "ic-intent", t, source.IntentId.ToString("D"), ct);
            now = await store.NowAsync(db, tx, ct);
            if (lease != null)
            {
                // 在任何原件、冲突或升版写入前锁住同一租约，直到整个事务结束。
                await using var guard = Command(db, tx, """
                    SELECT true FROM erp_integration.ic_inbox_v1
                     WHERE tenant_id=@t AND event_id=@id AND state='WAITING_PREDECESSOR' AND body_hash=@hash
                       AND route_version=@route AND producer=@producer AND contract=@contract AND epoch=@epoch
                       AND attempts=@attempt AND lease_token=@token AND lease_until=@until AND lease_until>@now FOR UPDATE
                    """, ("t", t), ("id", id), ("hash", wire.BodyHash), ("attempt", lease.Attempt),
                    ("route", route.RouteVersion), ("producer", route.Producer), ("contract", route.Contract), ("epoch", route.Epoch),
                    ("token", lease.Token), ("until", lease.Until), ("now", now));
                if (lease.EventId != id || await guard.ExecuteScalarAsync(ct) is not true) throw Failure("LEASE_EXPIRED");
            }
            var status = await BindAsync(db, tx, wire, id, v, cipher, now, lease, ct);
            if (status.EndsWith("_CONFLICT", StringComparison.Ordinal))
            {
                await using var quarantine = Command(db, tx, """
                    INSERT INTO erp_integration.ic_quarantine_v1
                        (tenant_id,event_id,body_hash,original_cipher,code,recorded_at,route_version,producer,contract,epoch,h,v,legal,intent_digest)
                    VALUES(@t,@id,@hash,@cipher,@code,@now,@route,@producer,@contract,@epoch,@h,@v,@legal,@intent)
                    ON CONFLICT DO NOTHING;
                    UPDATE erp_integration.ic_inbox_v1 SET state='CONFLICT',safe_code=@code,
                        missing_from=NULL,missing_to=NULL,lease_token=NULL,lease_until=NULL,next_attempt=NULL
                    WHERE tenant_id=@t AND event_id=@id AND body_hash=@hash AND state='WAITING_PREDECESSOR'
                      AND route_version=@route AND producer=@producer AND contract=@contract AND epoch=@epoch
                      AND @code<>'EVENT_BODY_CONFLICT'
                    """, ("t", t), ("id", id), ("hash", wire.BodyHash), ("cipher", cipher), ("code", status), ("now", now),
                    ("route", route.RouteVersion), ("producer", route.Producer), ("contract", route.Contract), ("epoch", route.Epoch),
                    ("h", h), ("v", v), ("legal", route.LegalEntityKey), ("intent", source.IntentDigest));
                if (await quarantine.ExecuteNonQueryAsync(ct) > 0) await Advance(db, tx, t, ct);
            }
            await CheckDeadline(db, tx, access.Scope.ValidUntil, ct);
            if (lease != null && await store.NowAsync(db, tx, ct) >= lease.Until) throw Failure("LEASE_EXPIRED");
            return status;
        }, ct);
    }

    private async Task<string> BindAsync(NpgsqlConnection db, NpgsqlTransaction tx, CommercialOriginalV1 wire,
        Guid id, long v, byte[] cipher, DateTimeOffset now, Lease? lease, CancellationToken ct)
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
                // 运输重投只确认仍有持久原件。排队中的裁决必须先取得本轮租约。
                if (prior != "WAITING_PREDECESSOR" || lease == null) return prior;
            }
        }

        // V1 原收件保存 HO 冻结路由。后继和运输别名都要复核，不能凭新事件切换代次。
        bool hasRoot;
        await using (var root = Command(db, tx, """
            SELECT r.binding_digest,i.route_version,i.producer,i.contract,i.epoch
              FROM erp_integration.ic_handoff_v1 r LEFT JOIN erp_integration.ic_inbox_v1 i
                ON i.tenant_id=r.tenant_id AND i.h=r.h AND i.v=1 AND i.bound_digest IS NOT NULL
             WHERE r.tenant_id=@t AND r.h=@h
            """, ("t", t), ("h", h)))
        await using (var reader = await root.ExecuteReaderAsync(ct))
        {
            hasRoot = await reader.ReadAsync(ct);
            if (hasRoot)
            {
                if (reader.GetString(0) != binding) return "HANDOFF_IDENTITY_BINDING_CONFLICT";
                if (reader.IsDBNull(1)) throw Failure("ORIGINAL_UNPROVEN");
                if (!MatchesRoute(route, reader, 1)) return "HANDOFF_ROUTE_CONFLICT";
            }
        }
        await using var intent = Command(db, tx, """
            SELECT true FROM erp_integration.ic_inbox_v1 WHERE tenant_id=@t AND bound_digest IS NOT NULL
                AND intent_id=@intent AND (h<>@h OR v<>@v)
            """, ("t", t), ("h", h), ("v", v), ("intent", source.IntentId));
        if (await intent.ExecuteScalarAsync(ct) is true) return "INTENT_BINDING_CONFLICT";
        if (prior == null)
        {
            // 只有隔离证据的事件也不得改换原件。相同投递继续返回自己的冲突原因。
            await using var issue = Command(db, tx, """
                SELECT COALESCE(max(code) FILTER (WHERE route_version=@route AND producer=@producer
                    AND contract=@contract AND epoch=@epoch AND body_hash=@hash),'EVENT_BODY_CONFLICT')
                  FROM erp_integration.ic_quarantine_v1
                 WHERE tenant_id=@t AND event_id=@id GROUP BY tenant_id,event_id
                """, ("t", t), ("id", id), ("route", route.RouteVersion), ("producer", route.Producer),
                ("contract", route.Contract), ("epoch", route.Epoch), ("hash", wire.BodyHash));
            if (await issue.ExecuteScalarAsync(ct) is string conflict) return conflict;
        }

        var existing = await Find(db, tx, t, h, v, ct);
        if (existing != null)
        {
            using var old = JsonDocument.Parse(existing.Wire.OriginalBytes());
            if (semantic != Digest("IC-HANDOFF-ALIAS-1", old.RootElement, omitRoot: ["eventId"]))
                return "REQUEST_CONTENT_CONFLICT";
        }
        // 只有同根首份核实的原件能成为候选。别名不替换摘要，也不能抢在原件的租约之前升版。
        var primary = existing == null || existing.Wire.Coordinates.EventId == wire.Coordinates.EventId;
        var bind = primary && (v == 1 || hasRoot);
        var state = existing?.State ?? "RECEIVED";
        if (v > 1 && primary)
        {
            state = await Predecessor(db, tx, t, h, v, doc.RootElement.GetProperty("supersession"), now, ct);
            if (state == "PREDECESSOR_CONFLICT") state = "CONFLICT";
        }
        else if (state == "WAITING") state = "WAITING_PREDECESSOR";
        long missing = 0;
        if (state == "WAITING_PREDECESSOR")
        {
            // 已有请求不代表已有决定。H 根保证已决定的版本连续。
            await using var gap = Command(db, tx, """
                SELECT COALESCE(max(v),0)+1 FROM erp_integration.ic_decision_v1
                 WHERE tenant_id=@t AND h=@h AND v<@v
                """, ("t", t), ("h", h), ("v", v));
            missing = Math.Min(v - 1, (long)(await gap.ExecuteScalarAsync(ct))!);
            if (lease != null)
            {
                await using var defer = Command(db, tx, """
                    UPDATE erp_integration.ic_inbox_v1 SET missing_from=@missing,lease_token=NULL,lease_until=NULL,
                        bound_digest=CASE WHEN @bind THEN @binding END,
                        state=CASE WHEN attempts=20 THEN 'DEAD' ELSE state END,
                        safe_code=CASE WHEN attempts=20 THEN 'PREDECESSOR_REVIEW_REQUIRED' END,
                        next_attempt=CASE WHEN attempts<20 THEN next_attempt END
                     WHERE tenant_id=@t AND event_id=@id AND lease_token=@token AND attempts=@attempt
                       AND state='WAITING_PREDECESSOR' AND lease_until>@now RETURNING state
                    """, ("t", t), ("id", id), ("token", lease.Token), ("attempt", lease.Attempt),
                    ("missing", missing), ("now", now), ("bind", bind), ("binding", binding));
                var result = (string?)await defer.ExecuteScalarAsync(ct) ?? throw Failure("LEASE_EXPIRED");
                if (result == "DEAD" || (bind && existing == null)) await Advance(db, tx, t, ct);
                return result;
            }
        }
        await using var inbox = Command(db, tx, """
            INSERT INTO erp_integration.ic_inbox_v1(tenant_id,event_id,h,v,legal,body_hash,intent_digest,received_at,original_cipher,state,
                route_version,producer,contract,epoch,intent_id,bound_digest,safe_code,missing_from,missing_to,next_attempt)
            VALUES(@t,@id,@h,@v,@legal,@hash,@digest,@now,@cipher,@state,
                @route,@producer,@contract,@epoch,@intent,CASE WHEN @bind THEN @binding END,
                CASE WHEN @state='CONFLICT' THEN 'PREDECESSOR_CONFLICT' END,
                CASE WHEN @state='WAITING_PREDECESSOR' THEN @missing END,
                CASE WHEN @state='WAITING_PREDECESSOR' THEN @v-1 END,
                CASE WHEN @state='WAITING_PREDECESSOR' THEN @now+interval '1 second' END)
            ON CONFLICT(tenant_id,route_version,producer,contract,epoch,event_id) DO UPDATE SET
                state=excluded.state,safe_code=excluded.safe_code,bound_digest=excluded.bound_digest,missing_from=NULL,missing_to=NULL,
                lease_token=NULL,lease_until=NULL,next_attempt=NULL RETURNING received_at
            """, ("t", t), ("h", h), ("v", v), ("id", id), ("legal", legal), ("hash", wire.BodyHash),
            ("digest", source.IntentDigest), ("missing", missing), ("now", now), ("cipher", cipher), ("state", state),
            ("route", route.RouteVersion), ("producer", route.Producer), ("contract", route.Contract), ("epoch", route.Epoch),
            ("intent", source.IntentId), ("bind", bind), ("binding", binding));
        var received = (DateTime)(await inbox.ExecuteScalarAsync(ct))!;
        if (state == "CONFLICT") return "PREDECESSOR_CONFLICT";
        if (primary && state == "RECEIVED")
        {
            if (!hasRoot)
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
