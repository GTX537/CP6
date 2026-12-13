using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.WebUtilities;
using Npgsql;
using static CP6.Core.Services.ErpIntegration.CommercialCanonicalV1;
using static CP6.Core.Services.ErpIntegration.CommercialProtectionStoreV1;

namespace CP6.Core.Services.ErpIntegration;

public sealed partial class CommercialIntakeService
{
    private sealed record Cursor(string Binding, DateTimeOffset At, Guid H, long V);
    private sealed record Preparation(IcContextV1 Context, IcQualificationV1 Qualification);
    private static readonly string[] Mandatory = ["requirement", "forecast", "stakeholders", "evidenceRefs"];

    private async Task SaveRead<T>(NpgsqlConnection db, NpgsqlTransaction tx, IcOperatorV1 actor, Guid id, string kind,
        T value, DateTimeOffset expires, CancellationToken ct)
    {
        await using var command = Command(db, tx, """
            INSERT INTO erp_integration.ic_read_v1 VALUES(@t,@id,@actor,@kind,@expires,@cipher)
            """, ("t", actor.TenantId), ("id", id), ("actor", actor.Actor), ("kind", kind), ("expires", expires),
            ("cipher", store.Seal(actor.TenantId, kind, id.ToString("D"), value)));
        await command.ExecuteNonQueryAsync(ct);
    }

    private async Task<T> Load<T>(NpgsqlConnection db, NpgsqlTransaction tx, IcOperatorV1 actor, Guid id, string kind,
        CancellationToken ct) where T : class
    {
        await using var command = Command(db, tx, """
            SELECT full_cipher FROM erp_integration.ic_read_v1 WHERE tenant_id=@t AND read_id=@id
                AND actor=@actor AND kind=@kind AND expires_at>@now
            """, ("t", actor.TenantId), ("id", id), ("actor", actor.Actor), ("kind", kind), ("now", await store.NowAsync(db, tx, ct)));
        if (await command.ExecuteScalarAsync(ct) is not byte[] cipher) throw Failure(kind == "cursor" ? "CURSOR_STALE" : "STALE");
        return store.Open<T>(actor.TenantId, kind, id.ToString("D"), cipher);
    }

    public Task<IcCandidatePageV1> QueryAsync(IcOperatorV1 actor, IcCandidateQueryV1 query, CancellationToken ct = default) =>
        AsUser(actor, "query", async (db, tx, access) =>
        {
            var legal = query.LegalEntityKeys;
            var states = query.States;
            if (legal.Length > 50 || legal.Distinct().Count() != legal.Length || states.Distinct().Count() != states.Length ||
                states.Any(s => s is not ("RECEIVED" or "WAITING" or "DECIDED" or "CONFLICT")) ||
                query.PageSize is not (30 or 60 or 100) || query.ReceivedFrom > query.ReceivedTo ||
                query.ReceivedTo - query.ReceivedFrom > TimeSpan.FromDays(366)) throw Failure("CONTRACT_INVALID");
            if (legal.Except(access.Scope.LegalEntities).Any()) throw Failure("FORBIDDEN");
            if (legal.Length == 0) legal = access.Scope.LegalEntities;
            var t = actor.TenantId;
            var generation = await Generation(db, tx, t, ct);
            var now = await store.NowAsync(db, tx, ct);
            var binding = Digest("IC-CANDIDATE-1", new { actor, access.Stamp, generation, query = query with { Cursor = null } });
            Cursor? after = null;
            if (query.Cursor != null)
            {
                if (!Guid.TryParseExact(query.Cursor, "D", out var key)) throw Failure("CURSOR_STALE");
                after = await Load<Cursor>(db, tx, actor, key, "cursor", ct);
                if (after.Binding != binding) throw Failure("CURSOR_STALE");
            }
            var items = new List<IcCandidateItemV1>();
            await using var sql = Command(db, tx, """
                SELECT i.legal,i.h,i.v,i.intent_digest,i.candidate_state,i.received_at,i.body_hash,s.slot_version,
                       COALESCE(i.safe_code,CASE WHEN i.state='WAITING_PREDECESSOR' THEN i.state END)
                  FROM erp_integration.ic_inbox_v1 i JOIN erp_integration.ic_slot_v1 s USING(tenant_id,h)
                 WHERE i.tenant_id=@t AND i.bound_digest IS NOT NULL AND i.legal=ANY(@legal)
                   AND (cardinality(@states)=0 OR i.candidate_state=ANY(@states))
                   AND i.received_at BETWEEN @start AND @end
                   AND (@first OR i.received_at<@at OR (i.received_at=@at AND (i.h>@h OR (i.h=@h AND i.v<@v))))
                 ORDER BY i.received_at DESC,i.h,i.v DESC LIMIT @take
                """, ("t", t), ("legal", legal), ("states", states), ("start", query.ReceivedFrom ?? DateTimeOffset.MinValue),
                ("end", query.ReceivedTo ?? DateTimeOffset.MaxValue), ("first", after == null), ("at", after?.At ?? now),
                ("h", after?.H ?? Guid.Empty), ("v", after?.V ?? 0L), ("take", query.PageSize + 1));
            await using (var read = await sql.ExecuteReaderAsync(ct))
                while (await read.ReadAsync(ct))
                    items.Add(new(new(t, "MAIN_INTAKE", read.GetString(0), read.GetGuid(1), Version(read.GetInt64(2)), read.GetString(3)),
                        read.GetString(4), read.GetDateTime(5), read.GetString(6), Version(read.GetInt64(7)), true,
                        read.IsDBNull(8) ? null : read.GetString(8)));
            if (generation != await Generation(db, tx, t, ct)) throw Failure("CURSOR_STALE");
            string? next = null;
            if (items.Count > query.PageSize)
            {
                items.RemoveAt(query.PageSize);
                var last = items[^1];
                var key = Guid.NewGuid();
                await SaveRead(db, tx, actor, key, "cursor", new Cursor(binding, last.ReceivedAt, last.Locator.HandoffId,
                    CommercialWireV1.Revision(last.Locator.RequestVersion)), Minimum(now.AddMinutes(5), access.Scope.ValidUntil), ct);
                next = key.ToString("D");
            }
            return new IcCandidatePageV1([.. items], next, Version(generation), access.Stamp, now, "AUTHORIZED_SCOPE");
        }, ct);

    private async Task<Request> Visible(NpgsqlConnection db, NpgsqlTransaction tx, IcOperatorV1 actor, Access access,
        Guid h, string version, CancellationToken ct)
    {
        var v = CommercialWireV1.Revision(version);
        await LockRoot(db, tx, actor.TenantId, h, ct);
        var row = await Find(db, tx, actor.TenantId, h, v, ct);
        if (row == null || !access.Scope.LegalEntities.Contains(row.Locator.LegalEntityKey))
            throw Failure("REQUEST_NOT_AVAILABLE");
        return row;
    }

    // 当前只有 CRM_HO 原件和用途控制能取得完整保护。源许可的等价签发方必须显式登记。
    // 附件即使与源同名也没有独立用途控制已覆盖的证据。补件的 Main 原证据另在前驱账逐项比对。
    private static bool CoveredByHandoff(JsonElement body, Access access)
    {
        var issuer = body.GetProperty("sourcePermissionEvidence").GetProperty("authority").GetString()!;
        var predecessor = body.GetProperty("supersession");
        return (issuer == "CRM_HO" || access.Scope.HandoffPermissionIssuers?.Contains(issuer, StringComparer.Ordinal) == true)
            && body.GetProperty("intent").GetProperty("evidenceRefs").GetArrayLength() == 0
            && (predecessor.ValueKind == JsonValueKind.Null ||
                predecessor.GetProperty("hoAuthorizationEvidence").GetProperty("authority").ValueEquals("CRM_HO"));
    }

    public Task<IcRequestDetailV1> DetailAsync(IcOperatorV1 actor, IcDetailQueryV1 query, CancellationToken ct = default) =>
        AsUser(actor, "query", async (db, tx, access) =>
        {
            var row = await Visible(db, tx, actor, access, query.HandoffId, query.RequestVersion, ct);
            if (query.ExpectedRequestBodyHash != row.Wire.BodyHash) throw Failure("ORIGINAL_REQUEST_CHANGED");
            var now = await store.NowAsync(db, tx, ct);
            using var document = JsonDocument.Parse(row.Wire.OriginalBytes());
            var intent = document.RootElement.GetProperty("intent");
            var policy = !string.IsNullOrWhiteSpace(access.Scope.FieldVersion);
            IcVisibleV1 Section(string name) => !policy ? new("UNPROVEN", null) : access.Visible.Contains(name)
                ? new("VISIBLE", intent.GetProperty(name).Clone()) : new("REDACTED", null);
            var complete = policy && Mandatory.All(access.Visible.Contains);
            var covered = CoveredByHandoff(document.RootElement, access);
            var allowed = complete && covered && access.CanDecide && row.State == "RECEIVED" && row.Current == row.Generation;
            var blocks = new List<string>();
            if (!complete) blocks.Add("DECISION_CONTENT_INCOMPLETE");
            else if (!covered) blocks.Add("PARTICIPANTS_INCOMPLETE");
            if (row.SafeCode != null) blocks.Add(row.SafeCode);
            var reference = new IcDetailRefV1(Guid.NewGuid(), "", row.Wire.BodyHash, Version(row.Generation), access.Stamp,
                access.Scope.FieldVersion, Minimum(now.AddMinutes(5), access.Scope.ValidUntil));
            var detail = new IcRequestDetailV1(row.Locator, reference, row.Received, document.RootElement.GetProperty("createdAt").GetDateTimeOffset(),
                row.State, row.Wire.Coordinates.Source, "ESTIMATE_AND_QUOTE", Section("requirement"), Section("forecast"),
                Section("stakeholders"), Section("evidenceRefs"), Section("requestReason"), Section("requestedBy"), [.. Mandatory],
                complete, allowed ? ["PREPARE_DECISION", "VIEW_HISTORY"] : ["VIEW_HISTORY"],
                [.. blocks], now);
            var payload = JsonSerializer.SerializeToNode(detail, CommercialCanonicalV1.Json)!;
            payload["reference"]!.AsObject().Remove("detailDigest");
            detail = detail with { Reference = reference with { DetailDigest = Digest("IC-DETAIL-1", payload) } };
            await SaveRead(db, tx, actor, reference.DetailReadId, "detail", detail, reference.ExpiresAt, ct);
            return detail;
        }, ct);

    private async Task<Request> Recheck(NpgsqlConnection db, NpgsqlTransaction tx, IcOperatorV1 actor, Access access,
        IcContextQueryV1 input, CancellationToken ct)
    {
        var reference = input.Detail;
        var detail = await Load<IcRequestDetailV1>(db, tx, actor, reference.DetailReadId, "detail", ct);
        var row = await Visible(db, tx, actor, access, input.HandoffId, input.RequestVersion, ct);
        if (detail.Reference != reference || detail.RequestState != "RECEIVED" || !detail.DecisionContentComplete || !Mandatory.All(access.Visible.Contains) ||
            detail.Locator != row.Locator || reference.RequestBodyHash != row.Wire.BodyHash ||
            reference.RequestGeneration != Version(row.Generation) || reference.ScopeStamp != access.Stamp ||
            reference.FieldPolicyVersion != access.Scope.FieldVersion || row.State != "RECEIVED" || row.Current != row.Generation)
            throw Failure("STALE");
        await CheckDeadline(db, tx, reference.ExpiresAt, ct);
        using var document = JsonDocument.Parse(row.Wire.OriginalBytes());
        if (!CoveredByHandoff(document.RootElement, access)) throw Failure("PARTICIPANTS_INCOMPLETE");
        return row;
    }

    public async Task<IcContextV1> ContextAsync(IcOperatorV1 actor, IcContextQueryV1 query, CancellationToken ct = default)
    {
        var original = await AsUser(actor, "decide", (db, tx, access) => Recheck(db, tx, actor, access, query, ct), ct);
        var facts = await Authority.ObserveAsync(original.Wire, ct);
        return await AsUser(actor, "decide", async (db, tx, access) =>
        {
            var row = await Recheck(db, tx, actor, access, query, ct);
            var now = await store.NowAsync(db, tx, ct);
            var observation = facts.Observation;
            var expires = Minimum(query.Detail.ExpiresAt, Minimum(facts.ValidUntil, access.Scope.ValidUntil));
            if (observation.Locator != row.Locator || observation.Source != row.Wire.Coordinates.Source ||
                observation.Purpose != "COMMERCIAL_HANDOFF" || observation.Proof.Authority != "CRM_HO" ||
                observation.Knowledge != "KNOWN_ALLOW" || observation.Revoked || !observation.Complete ||
                observation.ObservedAt < row.Received || observation.ObservedAt > now || expires <= now)
                throw Failure("ORIGINAL_UNPROVEN");
            CommercialProtectionV1.CheckEvidence(observation.Proof);
            var id = Guid.NewGuid();
            var allowed = new List<string> { facts.MissingCodes.Length == 0 ? "ACCEPTED" : "NEEDS_INFO" };
            if (facts.RejectionCodes.Length > 0) allowed.Add("REJECTED_FINAL");
            var context = new IcContextV1(query.Detail, row.Locator, id, "", expires, "", Version(row.Slot), observation,
                null, [.. allowed], []);
            var hash = Digest("IC-INTAKE-CONTEXT-1", JsonSerializer.SerializeToElement(context, CommercialCanonicalV1.Json),
                omitRoot: ["contextHash", "editEtag"]);
            var tag = WebEncoders.Base64UrlEncode(store.Seal(actor.TenantId, "etag", id.ToString("D"), new { actor, hash }));
            context = context with { ContextHash = hash, EditEtag = "\"" + tag + "\"" };
            await SaveRead(db, tx, actor, id, "context", new Preparation(context, facts), expires, ct);
            return context;
        }, ct);
    }
}
