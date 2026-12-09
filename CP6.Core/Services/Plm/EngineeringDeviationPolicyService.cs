using System.Data;
using System.Data.Common;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Plm;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Plm.EngineeringDeviationRules;

namespace CP6.Core.Services.Plm;

public sealed class EngineeringDeviationPolicyService(CP6Context db, OperationsOwnerV1 owner, ScopeAuthorizationFenceV1 fence)
{
    private const string Journal = "Main.Plm.Deviation.v1", Contract = "Main.Plm.Deviation.commands.v1";
    internal bool Owns(CP6Context context) => ReferenceEquals(db, context) && owner.Owns(db) && fence.Owns(db);

    public static void RegisterPermissions()
    {
        DataScopeRegistry.Register(Resource, "临时工程偏离", [1, 5], 1);
        FieldRegistry.Register(Resource, new("Decision", "专业意见与决定"), new("Exposure", "计量与暴露"), new("Scope", "原差异与范围"));
    }

    internal static void FieldsFor(OperationsOwnerV1.Authority a, bool write)
    {
        foreach (var name in Fields)
            if (!a.Fields.Fields.TryGetValue(name, out var f) || !f.CanRead || write && !f.CanWrite)
                throw Fail(write ? "FIELD_WRITE_FORBIDDEN" : "FIELD_READ_FORBIDDEN", 403);
    }

    private async Task<T> Transaction<T>(bool write, Func<OperationsOwnerV1.Authority, OperationsAccessV1, CancellationToken, Task<T>> run,
        CancellationToken ct)
    {
        if (!owner.Owns(db) || !fence.Owns(db) || !db.Database.IsNpgsql() || db.CurrentTenantId == Guid.Empty
            || db.Database.CurrentTransaction != null || System.Transactions.Transaction.Current != null || db.ChangeTracker.HasChanges())
            throw Fail("AUTHORITY_FENCE_UNAVAILABLE", 503);
        var committing = false;
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '10s'", ct);
            ScopeAuthorizationLeaseV1? lease = null;
            if (write) lease = await fence.AcquireAsync(ct);
            else await fence.Root(ct);
            var query = await owner.AuthorityAsync(Resource, "query", ct);
            FieldsFor(query, false);
            var access = new OperationsAccessV1(db, owner, query);
            await access.SourceAsync(OperationsOwnerV1.EngineeringRevision, ct);
            var result = await run(query, access, ct);
            await owner.ValidateFinalAuthorityAsync(access, query.Actor.UserId, ct);
            if (lease != null) await fence.ValidateAsync(lease, ct);
            ct.ThrowIfCancellationRequested();
            committing = true;
            await tx.CommitAsync(ct);
            return result;
        }
        catch (Exception e) when (e is DbException or DbUpdateException or TimeoutException or CurrentPermissionUnavailableException
            || committing && e is OperationCanceledException)
        {
            throw new OrderPriceCorrectionException(committing && write ? "OPERATIONS_OUTCOME_UNKNOWN" : "AUTHORITY_FENCE_UNAVAILABLE", 503, e);
        }
    }

    internal sealed record ScopeRow(Guid Id, Guid Creator, Guid Source, string Position);
    internal IQueryable<ScopeRow> Scopes() => db.Database.SqlQuery<ScopeRow>($"""
        SELECT scope_id AS "Id", creator_id AS "Creator", source_id AS "Source", position_key AS "Position"
        FROM cp6_main_owner_v1.deviation_scopes WHERE tenant_id={db.CurrentTenantId}
        """);
    internal static void RequireObject(OperationsOwnerV1.Authority a, ScopeRow? row)
    {
        if (row == null || a.Scope != 5 && (a.Scope != 1 || row.Creator != a.Actor.UserId))
            throw Fail("OBJECT_FORBIDDEN", 403);
    }

    internal static async Task RequireSource(OperationsAccessV1 access, Guid sourceId, CancellationToken ct)
    {
        var source = await access.SourceAsync(OperationsOwnerV1.EngineeringRevision, ct);
        await source.RequireEngineeringRevision(sourceId, ct);
        source.AtCommit(token => source.RequireEngineeringRevision(sourceId, token));
    }

    private async Task RequireVersion(DeviationScope scope, CancellationToken ct)
    {
        var version = long.Parse(scope.SourceVersion, System.Globalization.CultureInfo.InvariantCulture);
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_engineering_revision_v1.working_versions
              WHERE tenant_id={db.CurrentTenantId} AND revision_id={scope.SourceId} AND revision={version}
                AND body_digest={scope.SourceDigest}) AS "Value"
            """).SingleAsync(ct)) throw Fail("DEV_SOURCE_VERSION_CHANGED", 412);
    }

    private async Task<DeviationPolicyState> State(Guid id, int? version, CancellationToken ct)
    {
        var rows = db.Database.SqlQuery<byte[]>($"""
            SELECT snapshot AS "Value" FROM cp6_main_owner_v1.deviation_versions
            WHERE tenant_id={db.CurrentTenantId} AND scope_id={id} AND (CAST({version} AS integer) IS NULL OR version={version})
            ORDER BY version DESC LIMIT 1
            """);
        var bytes = await rows.SingleOrDefaultAsync(ct) ?? throw Fail("DEV_VERSION_NOT_FOUND", 404);
        return JsonSerializer.Deserialize<DeviationPolicyState>(bytes) ?? throw Fail("DEV_ORIGINAL_UNAVAILABLE", 503);
    }

    public Task<DeviationSession> Session(CancellationToken ct) => Transaction(false,
        (q, a, _) => Task.FromResult(new DeviationSession(fence.EnvironmentId, db.CurrentTenantId, a.ActorId, a.ReadScopeVersion,
            Fields.All(name => q.Fields.Fields[name].CanWrite))), ct);

    public Task<Guid[]> List(int page, CancellationToken ct) => Transaction(false, async (q, a, t) =>
    {
        if (page is < 1 or > 100000) throw Fail("DEV_PAGE_INVALID", 400);
        var source = await a.SourceAsync(OperationsOwnerV1.EngineeringRevision, t);
        var visible = source.EngineeringRevisions().Select(r => r.Id);
        return await Scopes().Where(s => (q.Scope == 5 || q.Scope == 1 && s.Creator == a.ActorId) && visible.Contains(s.Source))
            .OrderBy(s => s.Id).Skip((page - 1) * 40).Take(40).Select(s => s.Id).ToArrayAsync(t);
    }, ct);

    public Task<DeviationPolicyState> Read(Guid id, int? version, CancellationToken ct) => Transaction(false, async (q, a, t) =>
    {
        var row = await Scopes().SingleOrDefaultAsync(s => s.Id == id, t);
        RequireObject(q, row);
        await RequireSource(a, row!.Source, t);
        return await State(id, version, t);
    }, ct);

    public Task<DeviationApplicability> Applicability(Guid id, DeviationScope scope, CancellationToken ct) =>
        Transaction(false, async (q, a, t) =>
        {
            var row = await Scopes().SingleOrDefaultAsync(s => s.Id == id, t);
            RequireObject(q, row);
            await RequireSource(a, row!.Source, t);
            var now = DateTimeOffset.UtcNow;
            var latest = await EffectiveState(id, now, t);
            var assessment = Assess(latest, scope, now);
            if (assessment.EffectiveBalance is not { } balance) return assessment;
            // 按前滚部署：原政策可在尚未安装 Claim 的旧架构上读取。
            if (await db.Database.SqlQueryRaw<bool>("""
                SELECT to_regclass('cp6_main_owner_v1.deviation_claim_shares') IS NULL AS "Value"
                """).SingleAsync(t))
            {
                if (await db.Sys_MenuActions.AnyAsync(m => m.ActionCode == "claim" &&
                    db.Sys_Menus.Any(menu => menu.MenuId == m.MenuId && menu.MenuKey == Resource), t))
                    throw Fail("DEV_CLAIM_ORIGINAL_UNAVAILABLE",503);
                return assessment;
            }
            var remaining = decimal.Parse(balance, System.Globalization.CultureInfo.InvariantCulture)
                - await DeviationClaimStore.Held(db, fence.EnvironmentId, id, t);
            return assessment with { EffectiveBalance = remaining.ToString(System.Globalization.CultureInfo.InvariantCulture),
                DevScopeMatches = assessment.DevScopeMatches && remaining > 0 };
        }, ct);

    internal async Task<DeviationPolicyState> EffectiveState(Guid id, DateTimeOffset now, CancellationToken t,
        Action<DateTimeOffset>? limitWindow = null)
    {
        var latest = await State(id, null, t);
        if (!latest.Stopped && latest.Accepted?.EffectiveFrom is { } future && future > now)
        {
            limitWindow?.Invoke(future);
            // 后继获批但尚未生效。沿原谱系取最近已生效的决定，遇到停止即止。
            var previous = await db.Database.SqlQuery<byte[]>($"""
                SELECT v.snapshot AS "Value" FROM cp6_main_owner_v1.deviation_versions v
                CROSS JOIN LATERAL (SELECT convert_from(v.snapshot,'UTF8')::jsonb AS body) event
                WHERE v.tenant_id={db.CurrentTenantId} AND v.scope_id={id} AND v.version<{latest.Version}
                  AND (body->>'LastEvent'='STOP' OR (body->>'LastEvent'='ACCEPT'
                    AND (body->'Accepted'->>'EffectiveFrom')::timestamptz<={now}))
                ORDER BY v.version DESC LIMIT 1
                """).SingleOrDefaultAsync(t);
            if (previous is not null)
                latest = JsonSerializer.Deserialize<DeviationPolicyState>(previous) ?? throw Fail("DEV_ORIGINAL_UNAVAILABLE", 503);
        }
        return latest;
    }

    private Task Hold(string key, CancellationToken ct)
    {
        var identity = $"{Journal}/{db.CurrentTenantId:D}/{key}";
        return OwnerAdmissionLocksV1.Hold(db, identity, () => db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_advisory_xact_lock(hashtextextended({identity},0))
            """, ct), ct);
    }

    internal Task HoldClaimSource(Guid id, CancellationToken ct) => Hold("claim-source/" + id, ct);
    internal Task HoldScope(Guid id, CancellationToken ct) => Hold("scope/" + id, ct);

    private async Task<DeviationReceipt> Original(OperationsOwnerV1.Authority q, OperationsAccessV1 access, MainOwnerOperationJournalV1.Original o,
        Guid operationId, byte[]? input, CancellationToken ct)
    {
        if (o.Actor != q.Actor.UserId || o.Contract != Contract) throw Fail("ORIGINAL_OPERATION_FORBIDDEN", 403);
        if (o.State == "CLOSED") throw Fail("ORIGINAL_OPERATION_CLOSED", 409);
        if (o.Objects.Length != 1) throw Fail("DEV_ORIGINAL_UNAVAILABLE", 503);
        var id = o.Objects[0];
        var row = await Scopes().SingleOrDefaultAsync(s => s.Id == id, ct);
        RequireObject(q, row);
        await RequireSource(access, row!.Source, ct);
        if (input != null && !MainOwnerOperationJournalV1.Matches(o, input)) throw Fail("REQUEST_KEY_CONFLICT", 409);
        var result = JsonSerializer.Deserialize<DeviationReceipt>(o.Result);
        if (o.State != "COMMITTED" || result is null || result.OperationId != operationId || result.ScopeId != id
            || !await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_main_owner_v1.deviation_versions
                    WHERE tenant_id={db.CurrentTenantId} AND scope_id={id} AND operation_id={operationId} AND version={result.Version}) AS "Value"
                """).SingleAsync(ct)) throw Fail("DEV_ORIGINAL_UNAVAILABLE", 503);
        return result;
    }

    public Task<DeviationReceipt> Command(DeviationCommand command, CancellationToken ct)
    {
        Validate(command);
        var input = MainOwnerOperationJournalV1.Encode(command);
        return EngineeringIterationService.RetrySerialization(() => Transaction(true, async (q, access, t) =>
        {
            await Hold("operation/" + command.OperationId, t);
            var journal = new MainOwnerOperationJournalV1(db);
            var original = await journal.Read(Journal, command.OperationId, t);
            if (original != null) return await Original(q, access, original, command.OperationId, input, t);
            var writer = await owner.AuthorityAsync(Resource, Permission(command.Action), t);
            FieldsFor(writer, true);
            access.Authorities.Add(writer);
            var id = command.ScopeId;
            if (command is { ExpectedVersion: 0, Proposal: { } first }) await HoldClaimSource(first.Scope.SourceId, t);
            await HoldScope(id, t);
            var row = await Scopes().SingleOrDefaultAsync(s => s.Id == id, t);
            var proposed = command.Proposal?.Scope;
            DeviationPolicyState? previous = null;
            if (row == null)
            {
                if (proposed == null || command.ExpectedVersion != 0) throw Fail("OBJECT_FORBIDDEN", 403);
                await RequireSource(access, proposed.SourceId, t);
                await Hold("position/" + JsonSerializer.Serialize(new { proposed.SourceId, proposed.Position }), t);
                var existing = await Scopes().SingleOrDefaultAsync(s => s.Source == proposed.SourceId && s.Position == proposed.Position, t);
                if (existing != null)
                {
                    RequireObject(q, existing);
                    throw Fail("DEV_EXISTING_LIMIT_SCOPE_REQUIRED", 409);
                }
                row = new(id, access.ActorId, proposed.SourceId, proposed.Position);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_main_owner_v1.deviation_scopes(tenant_id,scope_id,creator_id,source_id,position_key)
                    VALUES({db.CurrentTenantId},{id},{row.Creator},{row.Source},{row.Position})
                    """, t);
            }
            else
            {
                RequireObject(q, row);
                RequireObject(writer, row);
                await RequireSource(access, row!.Source, t);
                if (proposed != null && (proposed.SourceId != row.Source || proposed.Position != row.Position))
                    throw Fail("DEV_LIMIT_SCOPE_CHANGED", 409);
                previous = await State(id, null, t);
            }
            if (proposed != null) await RequireVersion(proposed, t);
            var state = Apply(previous, command, access.ActorId, DateTimeOffset.UtcNow);
            var result = new DeviationReceipt(command.OperationId, id, state.Version, state.LastEvent);
            await journal.Store(Journal, Contract, command.OperationId, access.ActorId, input, result, [id],
                new { command.Action, command.ExpectedVersion, command.Reason, result, access.ReadScopeVersion }, t);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_main_owner_v1.deviation_versions(tenant_id,scope_id,version,operation_id,snapshot)
                VALUES({db.CurrentTenantId},{id},{state.Version},{command.OperationId},{JsonSerializer.SerializeToUtf8Bytes(state)})
                """, t);
            if (command.Action == "ACCEPT") access.AtCommit(_ => state.Accepted!.Policy.Proposal.Until > DateTimeOffset.UtcNow
                ? Task.CompletedTask : throw Fail("DEV_POLICY_EXPIRED"));
            return result;
        }, ct), ct);
    }

    public Task<DeviationOperation> Operation(Guid id, DeviationClose? close, CancellationToken ct)
    {
        if (id == Guid.Empty) throw Fail("ORIGINAL_OPERATION_REQUIRED", 400);
        Task<DeviationOperation> Run() => Transaction(close != null, async (q, a, t) =>
        {
            await Hold("operation/" + id, t);
            var journal = new MainOwnerOperationJournalV1(db);
            var o = await journal.Read(Journal, id, t);
            if (o is not null)
            {
                if (o.Actor != a.ActorId || o.Contract != Contract) throw Fail("ORIGINAL_OPERATION_FORBIDDEN", 403);
                if (o.State != "CLOSED") return new DeviationOperation("COMMITTED", await Original(q, a, o, id, null, t));
                if (o.Objects.Length != 2) throw Fail("DEV_ORIGINAL_UNAVAILABLE", 503);
                var target = o.Objects[0];
                var existing = await Scopes().SingleOrDefaultAsync(s => s.Id == target, t);
                if (existing != null) RequireObject(q, existing);
                await RequireSource(a, o.Objects[1], t);
                return new("CLOSED");
            }
            if (close == null) return new DeviationOperation("UNKNOWN");
            if (close.ScopeId == Guid.Empty || close.SourceId == Guid.Empty) throw Fail("DEV_COMMAND_INVALID", 400);
            var writer = await owner.AuthorityAsync(Resource, Permission(close.Action), t);
            FieldsFor(writer, true);
            a.Authorities.Add(writer);
            var row = await Scopes().SingleOrDefaultAsync(s => s.Id == close.ScopeId, t);
            if (row != null)
            {
                RequireObject(q, row);
                RequireObject(writer, row);
                if (row.Source != close.SourceId) throw Fail("OBJECT_FORBIDDEN", 403);
            }
            else if (close.Action != "PROPOSE") throw Fail("OBJECT_FORBIDDEN", 403);
            await RequireSource(a, close.SourceId, t);
            var result = new DeviationOperation("CLOSED");
            await journal.Store(Journal, Contract, id, a.ActorId, null, result, [close.ScopeId, close.SourceId], new { action = "close-uncommitted-deviation", originalAction = close.Action }, t);
            return result;
        }, ct);
        return close != null ? EngineeringIterationService.RetrySerialization(Run, ct) : Run();
    }
}
