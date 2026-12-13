using System.Text.Json;
using CP6.Core.Services.Plm;
using Npgsql;
using static CP6.Core.Services.ErpIntegration.CommercialProtectionStoreV1;

namespace CP6.Core.Services.ErpIntegration;

public sealed partial class CommercialIntakeService
{
    // 在内部用例提供完整在途信息，不扩充跨仓的 MainOriginalPage。
    public Task<IcDirectoryV1> InspectAsync(EngineeringIntakeCallerV1 caller, IcOriginalQueryV1 query,
        CancellationToken ct = default) =>
        store.RunAsync<IcDirectoryV1>(async (db, tx) =>
        {
            var read = await PageWithin(db, tx, caller, query, null, ct);
            var tenant = caller.TenantId;
            var access = await HoldAsync(db, tx, tenant, "inspect", ct, service: caller);
            if (!access.Scope.LegalEntities.Contains(query.LegalEntityKey)) throw Failure("REQUEST_NOT_AVAILABLE");
            var aliases = new List<IcAliasV1>();
            var quarantines = new List<IcQuarantineV1>();
            var workers = new List<IcWorkerV1>();
            var dispatches = new List<IcDispatchV1>();
            Guid? group = null;
            await using var command = Command(db, tx, """
                SELECT event_id,body_hash,state,received_at,original_cipher,
                       missing_from,missing_to,attempts,next_attempt,lease_until,safe_code,route_version,producer,contract,epoch
                  FROM erp_integration.ic_inbox_v1
                 WHERE tenant_id=@t AND h=@h AND v=@v AND legal=@l AND intent_digest=@hash ORDER BY received_at,event_id;
                SELECT event_id,body_hash,code,recorded_at,original_cipher,route_version,producer,contract,epoch
                  FROM erp_integration.ic_quarantine_v1
                 WHERE tenant_id=@t AND h=@h AND v=@v AND legal=@l AND intent_digest=@hash
                 ORDER BY recorded_at,event_id,route_version,epoch,body_hash;
                SELECT c.operation_id,COALESCE(e.state,c.state),c.started_at,c.execution_id
                  FROM erp_integration.ic_command_v1 c
                  LEFT JOIN erp_integration.ic_execution_v1 e
                    ON e.tenant_id=c.tenant_id AND e.consumer='MAIN_INTAKE' AND e.operation_kind='intake.decide'
                       AND e.operation_id=c.execution_id
                 WHERE c.tenant_id=@t AND c.h=@h AND c.v=@v ORDER BY c.started_at,c.execution_id;
                SELECT event_id,dispatched_at IS NULL,created_at FROM erp_integration.ic_outbox_v1
                 WHERE tenant_id=@t AND h=@h AND v=@v ORDER BY created_at,event_id;
                SELECT responsibility_group FROM erp_integration.ic_intake_v1 WHERE tenant_id=@t AND h=@h AND v=@v
                """, ("t", tenant), ("h", query.Request.HandoffId), ("v", CommercialWireV1.Revision(query.Request.RequestVersion)),
                ("l", query.LegalEntityKey), ("hash", query.Request.IntentDigest));
            await using (var r = await command.ExecuteReaderAsync(ct))
            {
                Original ReadOriginal(int routeIndex)
                {
                    var id = r.GetGuid(0);
                    var original = store.Open<Original>(tenant, "inbox", id.ToString("D"), (byte[])r[4]);
                    var wire = original.Reopen();
                    if (wire.BodyHash != r.GetString(1) || wire.Route.TenantId != tenant ||
                        wire.Coordinates.EventId != id.ToString("D") || wire.Route.LegalEntityKey != query.LegalEntityKey ||
                        wire.Coordinates.Source.IntentDigest != query.Request.IntentDigest || !MatchesRoute(wire.Route, r, routeIndex) ||
                        wire.Coordinates.Source.HandoffId != query.Request.HandoffId || wire.Coordinates.Ordinal != query.Request.RequestVersion)
                        throw Failure("ORIGINAL_UNPROVEN");
                    return original;
                }
                while (await r.ReadAsync(ct))
                {
                    var delivery = ReadOriginal(11).Transport;
                    var state = r.GetString(2);
                    IcWaitingV1? waiting = state is "WAITING_PREDECESSOR" or "DEAD"
                        ? new(OwnerId, Version(r.GetInt64(5)), Version(r.GetInt64(6)), r.GetInt32(7),
                            r.IsDBNull(8) ? null : r.GetDateTime(8), r.IsDBNull(9) ? null : r.GetDateTime(9),
                            r.IsDBNull(10) ? null : r.GetString(10), state == "DEAD" ? "CONTACT_OWNER" : "NONE")
                        : null;
                    aliases.Add(new(r.GetGuid(0), delivery.BodyHash, state, r.GetDateTime(3), delivery.Trust, waiting,
                        delivery.Route.RouteVersion));
                }
                await r.NextResultAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    var delivery = ReadOriginal(5).Transport;
                    quarantines.Add(new(r.GetGuid(0), delivery.Route.RouteVersion, delivery.BodyHash, delivery.Trust,
                        r.GetDateTime(3), r.GetString(2)));
                }
                await r.NextResultAsync(ct);
                while (await r.ReadAsync(ct)) workers.Add(new(r.GetGuid(0), r.GetString(1), r.GetDateTime(2), r.GetGuid(3)));
                await r.NextResultAsync(ct);
                while (await r.ReadAsync(ct))
                    dispatches.Add(new(r.GetString(0), r.GetBoolean(1) ? "PENDING" : "DISPATCHED", r.GetDateTime(2)));
                await r.NextResultAsync(ct);
                if (await r.ReadAsync(ct)) group = r.GetGuid(0);
            }
            await CheckDeadline(db, tx, Minimum(access.Scope.ValidUntil, read.Access.Scope.ValidUntil), ct);
            return new(read.Page, group, [.. aliases], [.. workers], [.. dispatches], [.. quarantines]);
        }, ct);

    // 下游 Owner 在原业务与原 Outbox 的实际事务中调用。登记失败时回退本次登记全部写入。
    public async Task RegisterWithinAsync(NpgsqlConnection db, NpgsqlTransaction tx, CommercialOriginalV1 result,
        IcSourcePublicationV1 publication, CancellationToken ct = default)
    {
        await store.RequireNativeAsync(db, tx, ct);
        var route = result.Route;
        var data = result.Coordinates;
        var t = route.TenantId;
        var h = data.Source.HandoffId;
        var version = CommercialWireV1.Revision(data.Source.RequestVersion);
        if (route.Contract is not (CommercialOriginalV1.Quote or CommercialOriginalV1.Commercial) ||
            route.Consumer != "CRM_OPP" || route.Authority != publication.ParticipantAuthority) throw Failure("CONTRACT_INVALID");
        using var document = JsonDocument.Parse(result.OriginalBytes());
        var body = document.RootElement;
        var now = await store.NowAsync(db, tx, ct);
        var timestamp = body.GetProperty("ownerRecordedAt").GetDateTimeOffset();
        if (timestamp > now) throw Failure("SOURCE_TIME_INVALID");
        await WithinSavepointAsync(tx, async () =>
        {
            await Execution.PublishWithinAsync(db, tx, result, publication, ct);
            await LockRoot(db, tx, t, h, ct);
            var row = await Find(db, tx, t, h, version, ct);
            if (row == null || row.Wire.Coordinates.Source != data.Source || route.LegalEntityKey != row.Locator.LegalEntityKey ||
                row.Current != version || row.State != "DECIDED") throw Failure("REQUEST_NOT_AVAILABLE");
            await using var intake = Command(db, tx, """
                SELECT true FROM erp_integration.ic_decision_v1 WHERE tenant_id=@t AND h=@h AND v=@v
                  AND outcome='ACCEPTED' AND recorded_at<=@at
                """, ("t", t), ("h", h), ("v", version), ("at", timestamp));
            if (await intake.ExecuteScalarAsync(ct) is not true) throw Failure("ORIGINAL_UNPROVEN");
            await using var previous = Command(db, tx, """
                SELECT ordinal,business_digest,event_id,body_hash FROM erp_integration.ic_result_v1
                 WHERE tenant_id=@t AND h=@h AND v=@v AND contract=@contract AND producer=@producer AND epoch=@epoch
                   AND business_key=@key ORDER BY ordinal DESC LIMIT 1
                """, ("t", t), ("h", h), ("v", version), ("contract", route.Contract), ("producer", route.Producer),
                ("epoch", route.Epoch), ("key", data.BusinessKey));
            await using (var reader = await previous.ExecuteReaderAsync(ct))
            {
                if (await reader.ReadAsync(ct))
                {
                    if (reader.GetString(2) == data.EventId && reader.GetString(3) == result.BodyHash) return false;
                    var sequence = body.GetProperty("sequence");
                    if (!sequence.GetProperty("previousOrdinal").ValueEquals(Version(reader.GetInt64(0))) ||
                        !sequence.GetProperty("previousBusinessDigest").ValueEquals(reader.GetString(1)))
                        throw Failure("PREDECESSOR_CONFLICT");
                }
                else if (data.Ordinal != "1") throw Failure("PREDECESSOR_CONFLICT");
            }
            var proof = new IcEvidenceRefV1(route.Authority, data.EventId, data.Ordinal, "");
            var trust = SignBound("IC-RESULT-TRUST-1", new { route, result.BodyHash, publication }, proof);
            await RecordResult(db, tx, result, new(route.Authority, t, route.Producer, route.Contract,
                route.Epoch, route.Producer, trust.ProofRef, now), ct);
            return true;
        }, ct);
    }
}
