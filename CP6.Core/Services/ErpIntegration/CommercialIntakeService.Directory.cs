using CP6.Core.Services.Plm;
using Npgsql;
using static CP6.Core.Services.ErpIntegration.CommercialCanonicalV1;
using static CP6.Core.Services.ErpIntegration.CommercialProtectionStoreV1;

namespace CP6.Core.Services.ErpIntegration;

public sealed partial class CommercialIntakeService
{
    private static string ResultKey(CommercialRouteV1 route, string eventId) =>
        Digest("IC-RESULT-ADDRESS-1", new { route.Producer, route.Contract, route.Epoch, eventId });

    private async Task RecordResult(NpgsqlConnection db, NpgsqlTransaction tx, CommercialOriginalV1 result, IcTrustV1 trust,
        CancellationToken ct)
    {
        var route = result.Route;
        var t = route.TenantId;
        var data = result.Coordinates;
        var key = ResultKey(route, data.EventId);
        var original = new Original(new(route, result.BodyHash, trust), result.OriginalBytes());
        await using var insert = Command(db, tx, """
            INSERT INTO erp_integration.ic_result_v1 VALUES(@t,@h,@v,@contract,@producer,@epoch,@key,@ordinal,@event,@hash,@digest,@cipher)
            """, ("t", t), ("h", data.Source.HandoffId), ("v", CommercialWireV1.Revision(data.Source.RequestVersion)),
            ("contract", route.Contract), ("producer", route.Producer), ("epoch", route.Epoch), ("key", data.BusinessKey),
            ("ordinal", CommercialWireV1.Revision(data.Ordinal)), ("event", data.EventId), ("hash", result.BodyHash),
            ("digest", data.BusinessDigest), ("cipher", store.Seal(t, "result", key, original)));
        await insert.ExecuteNonQueryAsync(ct);
        await Advance(db, tx, t, ct);
    }

    public Task<IcPageV1> OriginalsAsync(EngineeringIntakeCallerV1 caller, IcOriginalQueryV1 query, CancellationToken ct = default) =>
        store.RunAsync(async (db, tx) => (await PageWithin(db, tx, caller, query, null, ct)).Page, ct);

    private sealed record DirectoryRead(IcPageV1 Page, Access Access, long Generation, long Offset);

    private async Task<DirectoryRead> PageWithin(NpgsqlConnection db, NpgsqlTransaction tx, EngineeringIntakeCallerV1 caller,
        IcOriginalQueryV1 query, string? cutId, CancellationToken ct)
    {
        var t = caller.TenantId;
        var key = query.Request;
        if (query.SchemaVersion != "HO-ORIGINAL-QUERY/1" || query.TenantId != t || query.Authority != "MAIN_INTAKE" ||
            key.Kind != "COMMERCIAL" || key.HandoffId == Guid.Empty || !CommercialWireV1.IsDigest(key.IntentDigest) ||
            query.MaxResults != 100) throw Failure("CONTRACT_INVALID");
        var access = await HoldAsync(db, tx, t, "original", ct, service: caller);
        if (!access.Scope.LegalEntities.Contains(query.LegalEntityKey)) throw Failure("REQUEST_NOT_AVAILABLE");
        var h = key.HandoffId;
        var v = CommercialWireV1.Revision(key.RequestVersion);
        await LockRoot(db, tx, t, h, ct);
        var generation = await Generation(db, tx, t, ct);
        var binding = Digest("IC-ORIGINAL-1", new { query = query with { PageToken = null }, access.Stamp, generation, cutId });
        var owner = new IcOperatorV1(t, h);
        long offset = 0;
        if (query.PageToken != null)
        {
            if (!Guid.TryParseExact(query.PageToken, "D", out var token)) throw Failure("CURSOR_STALE");
            var cursor = await Load<Cursor>(db, tx, owner, token, "cursor", ct);
            if (cursor.Binding != binding) throw Failure("CURSOR_STALE");
            offset = cursor.V;
        }
        await using var root = Command(db, tx, """
            SELECT legal FROM erp_integration.ic_handoff_v1 WHERE tenant_id=@t AND h=@h
            """, ("t", t), ("h", h));
        if (await root.ExecuteScalarAsync(ct) is string legal && legal != query.LegalEntityKey)
            throw Failure("REQUEST_NOT_AVAILABLE");
        var row = await Find(db, tx, t, h, v, ct);
        if (row != null && row.Locator.IntentDigest != key.IntentDigest) throw Failure("REQUEST_NOT_AVAILABLE");
        var items = new List<IcResultItemV1>();
        await using var results = Command(db, tx, """
            SELECT producer,contract,epoch,event_id,original_cipher,body_hash,business_key,ordinal,business_digest
              FROM erp_integration.ic_result_v1 WHERE tenant_id=@t AND h=@h AND v=@v
             ORDER BY contract,business_key,producer,epoch,ordinal,body_hash LIMIT 101 OFFSET @offset
            """, ("t", t), ("h", h), ("v", v), ("offset", offset));
        await using (var reader = await results.ExecuteReaderAsync(ct))
            while (await reader.ReadAsync(ct))
            {
                var producer = reader.GetString(0);
                var contract = reader.GetString(1);
                var epoch = reader.GetString(2);
                var eventId = reader.GetString(3);
                var address = Digest("IC-RESULT-ADDRESS-1", new { producer, contract, epoch, eventId });
                var original = store.Open<Original>(t, "result", address, (byte[])reader[4]);
                var wire = original.Reopen();
                var data = wire.Coordinates;
                if (row == null || data.Source != row.Wire.Coordinates.Source || wire.Route.LegalEntityKey != query.LegalEntityKey ||
                    wire.Route.TenantId != t || wire.BodyHash != reader.GetString(5) || data.BusinessKey != reader.GetString(6) ||
                    data.Ordinal != Version(reader.GetInt64(7)) || data.BusinessDigest != reader.GetString(8) ||
                    ResultKey(wire.Route, data.EventId) != address) throw Failure("ORIGINAL_UNPROVEN");
                items.Add(new(contract, data.BusinessKey, data.Ordinal, Convert.ToBase64String(original.Body),
                    wire.BodyHash, original.Transport.Trust));
            }
        var now = await store.NowAsync(db, tx, ct);
        string? next = null;
        if (items.Count > 100)
        {
            items.RemoveAt(100);
            var token = Guid.NewGuid();
            await SaveRead(db, tx, owner, token, "cursor", new Cursor(binding, now, h, offset + 100),
                Minimum(now.AddMinutes(5), access.Scope.ValidUntil), ct);
            next = token.ToString("D");
        }
        await using var pending = Command(db, tx, """
            SELECT bool_or(state<>'DEAD') FROM erp_integration.ic_inbox_v1 WHERE tenant_id=@t AND h=@h AND v=@v AND legal=@legal
            AND intent_digest=@digest AND state IN ('RECEIVED','WAITING_PREDECESSOR','DEAD')
            """, ("t", t), ("h", h), ("v", v), ("legal", query.LegalEntityKey), ("digest", key.IntentDigest));
        // 主原件的前驱冲突或人工复核不能被尚在退避的别名改报为处理中。
        var knowledge = !access.Scope.DirectoryComplete || row?.State == "CONFLICT" ||
            row?.SafeCode == "PREDECESSOR_REVIEW_REQUIRED" ? "UNPROVEN" : items.Count > 0 ? "FOUND" :
            (await pending.ExecuteScalarAsync(ct)) switch
            {
                true => "IN_PROGRESS",
                false => "UNPROVEN",
                _ => row == null ? "NOT_OBSERVED" : "UNPROVEN"
            };
        if (generation != await Generation(db, tx, t, ct)) throw Failure("CURSOR_STALE");
        if (!await CompleteQuotes(db, tx, t, h, v, ct)) throw Failure("INCOMPLETE");
        var page = new IcPageV1(query, knowledge, [.. items], [], next,
            new(query.Authority, "original-query", Version(generation), ""), now, false);
        var signed = SignBound("HO-ORIGINAL-QUERY/1", page, page.QueryEvidence);
        await CheckDeadline(db, tx, access.Scope.ValidUntil, ct);
        return new(page with { QueryEvidence = signed }, access, generation, offset);
    }

    public string OwnerId => "Main.Commercial.Intake";
    public string RouteEpoch => "MAIN_INTAKE_V1";

    public async Task<bool> CanReadAsync(Guid tenant, Guid actor, CancellationToken ct)
    {
        if (authority == null) return false;
        try { return await AsUser(new(tenant, actor), "query", (_, _, _) => Task.FromResult(true), ct); }
        catch (CommercialProtocolException ex) when (ex.Code == "FORBIDDEN") { return false; }
    }

    public Task<IReadOnlyList<IntegrationFailureRecordV1>?> ReadAsync(Guid tenant, Guid actor, IntegrationFailureWindowV1 window,
        IntegrationFailureKeyV1? after, int take, CancellationToken ct) =>
        AsUser<IReadOnlyList<IntegrationFailureRecordV1>?>(new(tenant, actor), "query", async (db, tx, access) =>
        {
            await using var command = Command(db, tx, """
                WITH work(kind,id,stamp,status,legal,code,attempts) AS (
                    SELECT 'IntakeInbox',event_id::text,received_at,state,legal,safe_code,attempts FROM erp_integration.ic_inbox_v1
                     WHERE tenant_id=@t AND state IN ('WAITING_PREDECESSOR','CONFLICT','DEAD')
                    UNION ALL SELECT 'IntakeExecution',c.execution_id::text,c.started_at,COALESCE(e.state,c.state),r.legal,NULL,0
                    FROM erp_integration.ic_command_v1 c JOIN erp_integration.ic_request_v1 r USING(tenant_id,h,v)
                    LEFT JOIN erp_integration.ic_execution_v1 e ON c.tenant_id=e.tenant_id AND c.execution_id=e.operation_id
                        AND e.consumer='MAIN_INTAKE' AND e.operation_kind='intake.decide'
                     WHERE c.tenant_id=@t AND c.state='PREPARING' AND COALESCE(e.state,'PREPARING')<>'ABORTED'
                    UNION ALL SELECT 'IntakeOutbox',o.event_id,o.created_at,'PENDING',r.legal,NULL,0
                    FROM erp_integration.ic_outbox_v1 o JOIN erp_integration.ic_request_v1 r USING(tenant_id,h,v)
                     WHERE o.tenant_id=@t AND o.dispatched_at IS NULL)
                SELECT kind,id,stamp,status,COALESCE(code,status),attempts FROM work WHERE legal=ANY(@legal) AND stamp BETWEEN @start AND @end
                  AND (@first OR (stamp,@owner::text COLLATE "C",kind COLLATE "C",id COLLATE "C")
                      > (@at,@source,@kind,@id))
                ORDER BY stamp,kind COLLATE "C",id COLLATE "C" LIMIT @take
                """, ("t", tenant), ("legal", access.Scope.LegalEntities), ("start", window.FromUtc), ("end", window.UntilUtc),
                ("first", after == null), ("owner", OwnerId), ("at", after?.OccurredAtUtc ?? DateTimeOffset.MaxValue),
                ("source", after?.OwnerId ?? ""), ("kind", after?.NativeType ?? ""), ("id", after?.NativeId ?? ""), ("take", take));
            await using var read = await command.ExecuteReaderAsync(ct);
            var rows = new List<IntegrationFailureRecordV1>();
            while (await read.ReadAsync(ct))
            {
                var kind = read.GetString(0);
                var id = read.GetString(1);
                var code = read.GetString(3);
                rows.Add(new(new(0, read.GetDateTime(2), OwnerId, kind, id, Digest("IC-WORK-1", new { tenant, kind, id })),
                    code, null, read.GetString(4), read.GetInt32(5)));
            }
            return rows;
        }, ct);
}
