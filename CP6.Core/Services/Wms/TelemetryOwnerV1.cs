using System.Data;
using System.Data.Common;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Core.Services.Wms;

public sealed partial class TelemetryOwnerV1(CP6Context db, ScopeAuthorizationFenceV1 scope,
    Func<CancellationToken, Task<Guid>> currentActor, Func<CancellationToken, Task<TelemetryAdapterV1>> currentAdapter)
{
    private const string Owner = "Main.WMS.Telemetry.v1", BatchContract = "auto.v1/ingest", DecisionContract = "auto.v1/alarm";
    internal static OrderPriceCorrectionException Hidden() => new("TELEMETRY_NOT_FOUND", 404);
    internal static OrderPriceCorrectionException Unavailable() => new("TELEMETRY_UNAVAILABLE", 503);
    private static OrderPriceCorrectionException Shape() => new("TELEMETRY_SHAPE", 400);
    private static OrderPriceCorrectionException Conflict() => new("TELEMETRY_INPUT_CONFLICT", 409);

    // 只有这一层拥有事务。禁止从外层事务、保存点或跟踪中的草稿读取“已提交”回执。
    private async Task<T> Execute<T>(bool write, Func<TelemetryStoreV1, CancellationToken, Task<T>> body, CancellationToken ct)
    {
        if (!db.Database.IsNpgsql() || !scope.Owns(db) || db.CurrentTenantId == Guid.Empty ||
            db.Database.CurrentTransaction != null || System.Transactions.Transaction.Current != null || db.ChangeTracker.HasChanges())
            throw Unavailable();
        for (var attempt = 1; ; attempt++)
        {
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var committing = false;
            try
            {
                var lease = await scope.AcquireAsync(ct);
                var snapshot = lease.Snapshot;
                var result = await body(new(db, snapshot.EnvironmentId), ct);
                // 已由 AcquireAsync 持有范围行锁。终检只核本连接、本租户及原行版本，不重复申请根锁。
                if (db.Database.CurrentTransaction != tx || db.CurrentTenantId != snapshot.TenantId ||
                    !await db.Database.SqlQuery<bool>($"""
                        SELECT EXISTS(SELECT 1 FROM cp6_scope_authorization_v1.fences
                        WHERE tenant_id={snapshot.TenantId} AND environment_id={snapshot.EnvironmentId}
                        AND logical_domain={snapshot.LogicalDomain} AND permission_domain={snapshot.PermissionDomain}
                        AND enabled AND row_version={snapshot.RowVersion} AND epoch={snapshot.Epoch}
                        AND writer_profile={snapshot.WriterProfile}) AS "Value"
                        """).SingleAsync(ct)) throw Hidden();
                ct.ThrowIfCancellationRequested();
                committing = true;
                await tx.CommitAsync(ct);
                return result;
            }
            catch (Exception error)
            {
                var abort = error.GetBaseException() is PostgresException { SqlState: "40001" or "40P01" };
                try { await tx.RollbackAsync(CancellationToken.None); }
                catch (Exception rollback) when (rollback is InvalidOperationException or DbException or IOException)
                {
                    if (!abort) throw new OrderPriceCorrectionException(write ? "TELEMETRY_UNKNOWN" : "TELEMETRY_UNAVAILABLE", 503, rollback);
                }
                if (abort)
                {
                    if (attempt < 3) continue;
                    throw new OrderPriceCorrectionException("TECHNICAL_RETRY", 503);
                }
                if (committing && write) throw new OrderPriceCorrectionException("TELEMETRY_UNKNOWN", 503, error);
                if (error is ScopeAuthorizationExceptionV1 { Status: 401 or 403 or 404 } or IamAdministrationExceptionV1 { Status: 401 or 403 })
                    throw Hidden();
                if (error is DbException or DbUpdateException or TimeoutException or JsonException or ScopeAuthorizationExceptionV1
                    or IamAdministrationExceptionV1 or CurrentPermissionUnavailableException)
                    throw Unavailable();
                throw;
            }
        }
    }

    private sealed record Access(Guid Subject, string Version, string[] Actions, WmsAccessScope Warehouses, bool Writable)
    {
        internal bool Can(string action) => Actions.Contains(action, StringComparer.Ordinal);
        internal bool Write(string action) => Writable && Can("recover") && Can(action);
    }

    private async Task<Access> Authorize(CancellationToken ct)
    {
        var actor = await currentActor(ct);
        var user = await PostgreSqlPermissionReader.ReadAsync(db, actor, ct);
        if (actor == Guid.Empty || user.UserId != actor ||
            !await db.Sys_Users.AsNoTracking().AnyAsync(x => x.Id == actor && x.Enable &&
                (x.LockedUntil == null || x.LockedUntil <= DateTime.Now), ct) ||
            !await TenantEnabled(ct)) throw Hidden();
        var defined = await (from a in db.Sys_MenuActions.AsNoTracking()
                             join m in db.Sys_Menus.AsNoTracking() on a.MenuId equals m.MenuId
                             where m.Enable && m.MenuKey == "wms-iot"
                             select a.ActionCode).ToArrayAsync(ct);
        var actions = defined.Where(x => user.ActionKeys.Contains("wms-iot:" + x)).Order(StringComparer.Ordinal).ToArray();
        var fields = user.FieldPerms.GetValueOrDefault("wms-iot");
        if (!actions.Contains("read") || !actions.Contains("history") || fields?.Values.Any(v => v is not (1 or 2)) == true ||
            user.DataScopes.GetValueOrDefault("wms-iot", 5) != 5) throw Hidden();
        var grants = await db.WmsRoleScopes.AsNoTracking().Where(g => user.RoleIds.Contains(g.RoleId))
            .Select(g => new WmsScopeGrant(g.WarehouseCd, g.AreaCd)).ToArrayAsync(ct);
        var warehouses = user.RoleIds.Contains(1) ? WmsAccessScope.All : new WmsAccessScope(false, grants);
        if (!warehouses.AllowsAll && !grants.Any(g => warehouses.AllowsWarehouse(g.WarehouseCd))) throw Hidden();
        return new(actor, AuditEvidenceV1.PermissionDecisionVersion(db.CurrentTenantId, user), actions,
            warehouses, fields == null || fields.Values.All(v => v == 1));
    }

    private Task<bool> TenantEnabled(CancellationToken ct) => db.Sys_Tenants.AsNoTracking().AnyAsync(x =>
        x.Id == db.CurrentTenantId && x.Enable && (x.ExpireDate == null || x.ExpireDate > DateTime.Now), ct);

    private Task<T> Human<T>(Guid? stream, bool recovery, bool write,
        Func<TelemetryStoreV1, Access, TelemetrySourceV1[], CancellationToken, Task<T>> body, CancellationToken ct) =>
        Execute(write, async (store, t) =>
        {
            var access = await Authorize(t);
            if (recovery && !access.Can("recover")) throw Hidden();
            var sources = (await store.Sources(t)).Where(s => (stream == null || stream == s.Stream)
                && access.Warehouses.AllowsWarehouse(s.Warehouse)).ToArray();
            if (stream.HasValue && sources.Length != 1) throw Hidden();
            var result = await body(store, access, sources, t);
            var final = await Authorize(t);
            if (access.Subject != final.Subject || access.Version != final.Version ||
                !access.Actions.SequenceEqual(final.Actions) || sources.Any(s => !final.Warehouses.AllowsWarehouse(s.Warehouse)))
                throw Hidden();
            return result;
        }, ct);

    public Task<TelemetrySensorV1[]> SensorsAsync(string mode, CancellationToken ct = default) =>
        Human<TelemetrySensorV1[]>(null, false, false, async (store, access, sources, t) =>
        {
            if (mode is not ("REAL" or "SIMULATION")) throw Shape();
            var views = new List<TelemetrySensorV1>();
            foreach (var s in sources.Where(x => x.Mode == mode))
            {
                var profile = (await Profiles(store, s, t))[0];
                var head = await store.Current(s.Stream, t);
                var now = await store.Now(t);
                var connected = Live(profile, now) && await store.DeviceCurrent(s, profile, t);
                var quality = head == null ? "MISSING" : !connected || !Fresh(head, now) ? "STALE" :
                    head.Quality != "VALID" || head.Policy != profile.Policy || head.Session != profile.Session
                    || head.BindingRevision != profile.Revision || await store.SuspectAfterHead(s.Stream, t)
                    ? "UNTRUSTED" : "VALID";
                var alarms = await store.Alarms(s.Stream, t);
                var knowledge = quality != "VALID" || profile.Policy.NoThreshold ? "UNKNOWN" :
                    alarms.Any(x => x.Signal == "ACTIVE" && x.Policy == profile.Policy) ? "ACTIVE" : "IN_RANGE";
                views.Add(new(s.Stream, s.Site, s.Warehouse, s.Location, s.Sensor, s.Kind, s.Mode, s.Origin, s.Unit,
                    profile.Enabled, profile.Revision, profile.Policy, await store.Count(s.Stream, t), head, quality, knowledge,
                    alarms, access.Write("ack"), access.Write("close"), access.Can("recover")));
            }
            return views.ToArray();
        }, ct);

    public Task<TelemetryHistoryV1> HistoryAsync(Guid stream, Guid? cut = null, int offset = 0, int limit = 200,
        DateTimeOffset? from = null, DateTimeOffset? to = null, string? quality = null, string? policy = null,
        CancellationToken ct = default) =>
        Human(stream, false, false, (store, _, sources, t) =>
        {
            if (offset < 0 || limit is < 1 or > 1000 || offset > 0 && cut == null || from >= to ||
                quality is not (null or "VALID" or "SUSPECT" or "UNTRUSTED" or "MISSING" or "INVALID") ||
                policy != null && !Counter(policy)) throw Shape();
            return store.History(sources[0], cut, offset, limit, from?.ToUniversalTime(), to?.ToUniversalTime(), quality, policy, t);
        }, ct);

    public Task<TelemetryReceiptV1> DecideAsync(TelemetryDecisionV1 input, CancellationToken ct = default) =>
        Decision(input.Stream, input.OperationId, input, ct);
    public Task<TelemetryReceiptV1> ResultAsync(Guid stream, Guid operation, CancellationToken ct = default) =>
        Decision(stream, operation, null, ct);

    private Task<TelemetryReceiptV1> Decision(Guid stream, Guid operation, TelemetryDecisionV1? input, CancellationToken ct) =>
        Human(stream, true, input != null, async (store, access, sources, t) =>
        {
            var source = sources[0];
            var bytes = MainOwnerOperationJournalV1.Encode(new { scope.EnvironmentId, source.Mode, Input = input });
            var original = await store.Journal.ReadCommitted(Owner, operation, t);
            if (original != null)
            {
                VerifyOriginal(original, access.Subject, DecisionContract, stream, input == null ? null : bytes);
                var saved = TelemetryStoreV1.Decode<TelemetryReceiptV1>(original.Result);
                if (saved.OperationId != operation || saved.Stream != stream || saved.Actor != access.Subject ||
                    saved.Mode != source.Mode || saved.State != "COMMITTED" || !original.Objects.SequenceEqual([stream, saved.AlarmId]))
                    throw Unavailable();
                return saved;
            }
            if (input == null) throw Hidden();
            if (input.Action is not ("ACK" or "CLOSE") || operation == Guid.Empty || !Text(input.Reason, 500)) throw Shape();
            if (!access.Write(input.Action.ToLowerInvariant())) throw Hidden();
            var a = (await store.Alarms(stream, t)).SingleOrDefault(x => x.AlarmId == input.AlarmId) ?? throw Hidden();
            if (input.Tag != a.Tag) throw new OrderPriceCorrectionException("TELEMETRY_STALE", 412);
            var now = await store.Now(t);
            var updated = input.Action switch
            {
                "ACK" when a.Workflow == "NEW" => a with { Workflow = "ACKNOWLEDGED", AckAt = now,
                    AckBy = access.Subject, AckReason = input.Reason, Revision = a.Revision + 1 },
                "CLOSE" when a.Workflow != "CLOSED" && a.Signal == "CLEARED" && a.ClearReading != null =>
                    a with { Workflow = "CLOSED", ClosedAt = now, ClosedBy = access.Subject, CloseReason = input.Reason, Revision = a.Revision + 1 },
                _ => throw new OrderPriceCorrectionException("TELEMETRY_ACTION_UNAVAILABLE", 409)
            };
            await store.Append(updated, t);
            var receipt = new TelemetryReceiptV1(operation, stream, a.AlarmId, source.Mode, input.Action, input.Tag,
                input.Reason, "COMMITTED", updated.Signal, updated.Workflow, updated.Tag, a.TriggerReading,
                a.Policy.PolicyId, a.Policy.Revision, access.Subject, now);
            await store.Journal.Store(Owner, DecisionContract, operation, access.Subject, bytes, receipt,
                [stream, a.AlarmId], new { source.Mode, source.Site, scope.EnvironmentId, input.Action,
                    access.Version, Before = a.Tag, After = updated.Tag, a.TriggerReading, a.Policy, RecordedAtUtc = now }, t);
            return receipt;
        }, ct);

    private static void VerifyOriginal(MainOwnerOperationJournalV1.Original original, Guid actor, string contract,
        Guid stream, byte[]? bytes)
    {
        if (original.Actor != actor || original.Contract != contract || original.Objects.FirstOrDefault() != stream) throw Hidden();
        if (original.State != "COMMITTED" || original.Input == null ||
            original.Digest != MainOwnerOperationJournalV1.Digest(original.Input)) throw Unavailable();
        if (bytes != null && !MainOwnerOperationJournalV1.Matches(original, bytes)) throw Conflict();
    }
}
