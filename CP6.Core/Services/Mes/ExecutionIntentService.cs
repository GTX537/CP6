using System.Data;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Mes;

public sealed record ExecutionIntentRequest(string ExecutionRequestKey, ExecutionIntentScope ExpectedScope, Guid DispatchId, string DispatchDigest,
    EngineeringSourceRefV1 Baseline, string TechnicalManifestDigest, EngineeringSourceRefV1 Site, string Purpose,
    string ScopeFrom, string ScopeTo, string Unit);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ExecutionIntentIdentity(string ExecutionRequestKey, Guid ReservedRoot, string RequestDigest);
public sealed record ExecutionIntentOriginal(ExecutionIntentIdentity Identity, Guid ActorId, DateTime RegisteredAt,
    ExecutionIntentRequest Request, byte[] RequestBytes);
public sealed record ExecutionIntentView(string State, ExecutionIntentOriginal? Original, DateTime? ClosedAt,
    WorkOrderCreationResultV1? CreationReceipt, string[] ReadActions);
public sealed record ExecutionIntentScope(Guid TenantId, Guid ActorId, Guid EnvironmentId, string EvidenceMode);
public sealed record ExecutionIntentCheck(string ExecutionRequestKey, string RequestDigest);

public interface IMesExecutionIntentOwner
{
    ExecutionIntentService ExecutionIntents { get; }
}

public sealed class ExecutionIntentService(CP6Context db, OperationsOwnerV1 owner, ScopeAuthorizationFenceV1 fence,
    QualitySpecificationRuntimeV1 runtime)
{
    internal const int MaxBytes = 16384;
    private const string SourceOwner = "Main.Plm.EngineeringReleaseDispatch/1";
    private const string Registration = "Main.Mes.ExecutionIntent.Register.v1", Closure = "Main.Mes.ExecutionIntent.Close.v1";
    // WP08-03 在真实创建的同一事务以预留根为操作号、原请求字节为输入保存此回执。
    public const string CreationJournal = "Main.Mes.ExecutionIntent.Created.v1";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, RespectRequiredConstructorParameters = true
    };

    private sealed record Row(Guid Actor, Guid Root, string EvidenceMode, byte[] Input, string Digest, DateTime RegisteredAt, DateTime? ClosedAt);
    private sealed record Source(byte[] Payload, string Digest, Guid BaselineId, string BaselineDigest);

    private static OrderPriceCorrectionException Error(string code, int status) => new(code, status);

    private static void ValidateKey(string? key)
    {
        if (!EngineeringProductValuesV1.ValidText(key, 128) || key != key!.Trim())
            throw Error("EXECUTION_REQUEST_KEY_INVALID", 400);
    }

    private static decimal Coordinate(string? text)
    {
        if (text is null || !System.Text.RegularExpressions.Regex.IsMatch(text, @"\A(0|[1-9][0-9]{0,12})(\.[0-9]{1,8})?\z")
            || !decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value))
            throw Error("EXECUTION_SCOPE_INVALID", 400);
        return value;
    }

    private static ExecutionIntentRequest Decode(byte[] bytes)
    {
        if (bytes.Length is 0 or > MaxBytes) throw Error("EXECUTION_INTENT_SIZE_INVALID", 400);
        try
        {
            var c = JsonSerializer.Deserialize<ExecutionIntentRequest>(bytes, Json) ?? throw Error("EXECUTION_REQUEST_INVALID", 400);
            ValidateKey(c.ExecutionRequestKey);
            if (c.ExpectedScope == null || c.DispatchId == Guid.Empty || !EngineeringProductValuesV1.ValidDigest(c.DispatchDigest)
                || c.Baseline?.Owner != EngineeringBaselineValuesV1.Owner || c.Baseline.Id == Guid.Empty || c.Baseline.Version != "1"
                || !EngineeringProductValuesV1.ValidDigest(c.Baseline.Digest) || !EngineeringProductValuesV1.ValidDigest(c.TechnicalManifestDigest)
                || c.Site?.Owner != EngineeringProductValuesV1.SiteOwner || c.Site.Id == Guid.Empty
                || !EngineeringProductValuesV1.ValidDigest(c.Site.Digest) || !EngineeringProductValuesV1.ValidText(c.Site.Version, 128)
                || c.Purpose is not ("ENGINEERING" or "TRIAL" or "PILOT" or "PRODUCTION")
                || Coordinate(c.ScopeFrom) >= Coordinate(c.ScopeTo) || !EngineeringProductValuesV1.ValidText(c.Unit, 32) || c.Unit != c.Unit.Trim())
                throw Error("EXECUTION_REQUEST_INVALID", 400);
            return c;
        }
        catch (JsonException) { throw Error("EXECUTION_REQUEST_INVALID", 400); }
    }

    private async Task<T> Transaction<T>(Func<OperationsAccessV1, Task<T>> body, CancellationToken ct)
    {
        if (!owner.Owns(db) || !fence.Owns(db) || runtime.EvidenceMode is not ("DEMO" or "REAL")
            || !db.Database.IsNpgsql() || db.Database.CurrentTransaction != null || System.Transactions.Transaction.Current != null)
            throw Error("AUTHORITY_FENCE_UNAVAILABLE", 503);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var committing = false;
        try
        {
            var lease = await fence.AcquireAsync(ct);
            var access = await Access(ct);
            var result = await body(access);
            await owner.ValidateFinalAuthorityAsync(access, access.ActorId, ct);
            await fence.ValidateAsync(lease, ct);
            committing = true;
            await tx.CommitAsync(ct);
            return result;
        }
        catch (Exception ex) when (committing) { throw new OrderPriceCorrectionException("OPERATIONS_OUTCOME_UNKNOWN", 503, ex); }
        catch (ScopeAuthorizationExceptionV1 ex) { throw new OrderPriceCorrectionException(ex.Message, ex.Status, ex); }
        catch (CurrentPermissionUnavailableException ex) { throw new OrderPriceCorrectionException("AUTHORITY_FENCE_UNAVAILABLE", 503, ex); }
        catch (Npgsql.NpgsqlException ex) { throw new OrderPriceCorrectionException("AUTHORITY_FENCE_UNAVAILABLE", 503, ex); }
    }

    private async Task<OperationsAccessV1> Access(CancellationToken ct)
    {
        var authority = await owner.AuthorityAsync(OperationsOwnerV1.Mes, "query", ct);
        return new OperationsAccessV1(db, owner, authority);
    }

    private ExecutionIntentScope CurrentScope(OperationsAccessV1 a) =>
        new(db.CurrentTenantId, a.ActorId, fence.EnvironmentId, runtime.EvidenceMode);

    public Task<ExecutionIntentScope> ScopeAsync(CancellationToken ct) => Transaction(a => Task.FromResult(CurrentScope(a)), ct);

    private async Task AuthorizeSource(OperationsAccessV1 a, ExecutionIntentRequest c, bool write, CancellationToken ct)
    {
        var baseline = await a.SourceAsync(OperationsOwnerV1.EngineeringBaseline, ct);
        await baseline.RequireEngineeringBaseline(fence.EnvironmentId, c.Baseline.Id, ct);
        a.AtCommit(t => baseline.RequireEngineeringBaseline(fence.EnvironmentId, c.Baseline.Id, t));
        (await a.SourceAsync(OperationsOwnerV1.PhysicalSite, ct)).RequirePhysicalSiteSourceAccess(db);
        if (write) await a.ActionAsync(OperationsOwnerV1.Mes, "add", ct);
        // 工程发起的意图继承该修订的部门归属。本人范围由原主体约束。
        foreach (var auth in a.Authorities.Where(x => x.Resource == OperationsOwnerV1.Mes && x.Scope is 2 or 3 or 4))
        {
            var revisions = StandaloneDepartmentScopeV1.Objects(db, auth, "plm-engineering-revision");
            async Task Check(CancellationToken t)
            {
                if (!await EngineeringBaselineStoreV1.Heads(db, fence.EnvironmentId)
                    .AnyAsync(x => x.Id == c.Baseline.Id && revisions.Contains(x.RevisionId), t))
                    throw Error("OBJECT_FORBIDDEN", 403);
            }
            await Check(ct);
            a.AtCommit(Check);
        }
    }

    private async Task VerifyDispatch(ExecutionIntentRequest c, CancellationToken ct)
    {
        var source = await db.Database.SqlQuery<Source>($"""
            SELECT i.payload AS "Payload", i.digest AS "Digest", b.baseline_id AS "BaselineId", b.digest AS "BaselineDigest"
            FROM cp6_engineering_baseline_v1.release_intents i JOIN cp6_engineering_baseline_v1.baselines b
              USING(environment_id,tenant_id,baseline_id)
            WHERE i.environment_id={fence.EnvironmentId} AND i.tenant_id={db.CurrentTenantId}
              AND i.operation_id={c.DispatchId} AND i.baseline_id={c.Baseline.Id}
            """).SingleOrDefaultAsync(ct) ?? throw Error("OBJECT_FORBIDDEN", 403);
        var dispatch = JsonSerializer.Deserialize<EngineeringReleaseDispatchV1>(source.Payload, EngineeringProductStoreV1.Json);
        if (dispatch == null || dispatch.Schema != SourceOwner || dispatch.EnvironmentId != fence.EnvironmentId
            || dispatch.TenantId != db.CurrentTenantId || dispatch.EvidenceMode != runtime.EvidenceMode
            || dispatch.Command.OperationId != c.DispatchId || dispatch.Command.Baseline.Id != source.BaselineId
            || dispatch.Command.Baseline.Digest != source.BaselineDigest || MainOwnerOperationJournalV1.Digest(source.Payload) != source.Digest)
            throw Error("EXECUTION_SOURCE_UNAVAILABLE", 503);
        if (source.Digest != c.DispatchDigest || dispatch.Command.Baseline != c.Baseline
            || dispatch.Command.TechnicalManifestDigest != c.TechnicalManifestDigest || dispatch.Command.Purpose != c.Purpose
            || !dispatch.Command.TargetRefs.Contains(c.Site))
            throw Error("EXECUTION_SOURCE_CHANGED", 412);
    }

    private Task<Row?> ReadRow(string key, CancellationToken ct) => db.Database.SqlQuery<Row>($"""
        SELECT i.actor_id AS "Actor", i.reserved_root AS "Root", i.evidence_mode AS "EvidenceMode", i.input AS "Input", i.digest AS "Digest",
          i.registered_at AS "RegisteredAt", c.closed_at AS "ClosedAt"
        FROM cp6_mes_execution_v1.intents i LEFT JOIN cp6_mes_execution_v1.closures c USING(reserved_root)
        WHERE i.environment_id={fence.EnvironmentId} AND i.tenant_id={db.CurrentTenantId}
          AND i.initiating_owner={SourceOwner} AND i.execution_key={key}
        """).SingleOrDefaultAsync(ct);

    private Task Hold(string key, CancellationToken ct) =>
        OwnerAdmissionLocksV1.Hold(db, $"{Registration}/{fence.EnvironmentId:D}/{db.CurrentTenantId:D}/{key}",
            () => db.Database.ExecuteSqlInterpolatedAsync($"""
                SELECT cp6_mes_execution_v1.hold({fence.EnvironmentId},{db.CurrentTenantId},{key})
                """, ct), ct);

    private async Task<ExecutionIntentView> View(OperationsAccessV1 a, string key, Row? row, CancellationToken ct,
        bool consumer = false, bool committedOnly = false)
    {
        if (row == null) return new("NOT_OBSERVED", null, null, null, a.EngineeringQueryReadActions());
        if (row.EvidenceMode != runtime.EvidenceMode || row.Actor != a.ActorId && (!consumer || a.Authorities[0].Scope == 1))
            throw Error("OBJECT_FORBIDDEN", 403);
        var c = Decode(row.Input);
        if (c.ExecutionRequestKey != key || MainOwnerOperationJournalV1.Digest(row.Input) != row.Digest)
            throw Error("EXECUTION_ORIGINAL_UNAVAILABLE", 503);
        await AuthorizeSource(a, c, false, ct);
        var identity = new ExecutionIntentIdentity(key, row.Root, row.Digest);
        var original = new ExecutionIntentOriginal(identity, row.Actor, row.RegisteredAt, c, row.Input);
        var journal = new MainOwnerOperationJournalV1(db);
        var created = committedOnly
            ? await journal.ReadCommitted(CreationJournal, row.Root, ct)
            : await journal.Read(CreationJournal, row.Root, ct);
        var exists = await db.WorkOrders.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(x => x.Id == row.Root && x.TenantId == db.CurrentTenantId, ct);
        if (created == null && !exists)
            return new(row.ClosedAt == null ? "PENDING" : "CLOSED", original, row.ClosedAt, null, a.EngineeringQueryReadActions());
        if (exists && row.ClosedAt == null && created is { State: "COMMITTED", Contract: CreationJournal }
            && created.Actor == row.Actor && MainOwnerOperationJournalV1.Matches(created, row.Input)
            && created.Objects.SequenceEqual([row.Root]))
        {
            var receipt = JsonSerializer.Deserialize<WorkOrderCreationResultV1>(created.Result);
            if (receipt?.WorkOrderId == row.Root && receipt.OperationId != Guid.Empty
                && await a.WorkOrders().AnyAsync(x => x.Id == row.Root && x.WorkOrderNo == receipt.WorkOrderNo, ct))
            {
                a.AtCommit(t => a.RequireWorkOrderIdentity(row.Root, t));
                return new("CREATED", original, null, receipt, a.EngineeringQueryReadActions());
            }
        }
        return new("CREATION_OUTCOME_UNKNOWN", original, null, null, a.EngineeringQueryReadActions());
    }

    public Task<ExecutionIntentView> ReadAsync(string key, CancellationToken ct)
    {
        ValidateKey(key);
        return Transaction(async a =>
        {
            var row = await ReadRow(key, ct);
            return await View(a, key, row?.Actor == a.ActorId && row.EvidenceMode == runtime.EvidenceMode ? row : null, ct);
        }, ct);
    }

    private async Task RequireWritable(OperationsAccessV1 a, ExecutionIntentRequest c, CancellationToken ct)
    {
        await AuthorizeSource(a, c, true, ct);
        await VerifyDispatch(c, ct);
        var from = Coordinate(c.ScopeFrom);
        var to = Coordinate(c.ScopeTo);
        // 同源现场的半开区间只能登记一次。冻结来源无单位换算证明时不能改单位另取份额。
        if (await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT FROM cp6_mes_execution_v1.intents WHERE tenant_id={db.CurrentTenantId}
              AND dispatch_id={c.DispatchId} AND site_id={c.Site.Id}
              AND (scope_from < {to} AND scope_to > {from} OR unit <> {c.Unit})) AS "Value"
            """).SingleAsync(ct))
            throw Error("EXECUTION_SOURCE_SCOPE_HELD", 409);
    }

    public Task<ExecutionIntentCheck> CheckAsync(byte[] requestBytes, CancellationToken ct)
    {
        var bytes = requestBytes.ToArray();
        var c = Decode(bytes);
        return Transaction(async a =>
        {
            if (c.ExpectedScope != CurrentScope(a)) throw Error("EXECUTION_SCOPE_CHANGED", 412);
            await RequireWritable(a, c, ct);
            return new ExecutionIntentCheck(c.ExecutionRequestKey, MainOwnerOperationJournalV1.Digest(bytes));
        }, ct);
    }

    public Task<ExecutionIntentView> RegisterAsync(byte[] requestBytes, CancellationToken ct)
    {
        var bytes = requestBytes.ToArray();
        var c = Decode(bytes);
        var key = c.ExecutionRequestKey;
        var digest = MainOwnerOperationJournalV1.Digest(bytes);
        return EngineeringIterationService.RetrySerialization(() => Transaction(async a =>
        {
            if (c.ExpectedScope != CurrentScope(a)) throw Error("EXECUTION_SCOPE_CHANGED", 412);
            var row = await ReadRow(key, ct);
            if (row == null)
            {
                await RequireWritable(a, c, ct);
                var from = Coordinate(c.ScopeFrom);
                var to = Coordinate(c.ScopeTo);
                var root = Guid.NewGuid();
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_mes_execution_v1.intents(environment_id,tenant_id,initiating_owner,execution_key,actor_id,reserved_root,evidence_mode,
                      dispatch_id,site_id,scope_from,scope_to,unit,input,digest)
                    VALUES({fence.EnvironmentId},{db.CurrentTenantId},{SourceOwner},{key},{a.ActorId},{root},{runtime.EvidenceMode},
                      {c.DispatchId},{c.Site.Id},{from},{to},{c.Unit},{bytes},{digest})
                    """, ct);
                await new MainOwnerOperationJournalV1(db).Store(Registration, Registration, root, a.ActorId, bytes,
                    new ExecutionIntentIdentity(key, root, digest), [root], new { action = "register", c.DispatchId, digest }, ct);
                row = await ReadRow(key, ct) ?? throw Error("EXECUTION_ORIGINAL_UNAVAILABLE", 503);
            }
            var view = await View(a, key, row, ct);
            if (!row.Input.AsSpan().SequenceEqual(bytes)) throw Error("ROOT_REQUEST_CONTENT_CONFLICT", 409);
            return view;
        }, ct), ct);
    }

    public Task<ExecutionIntentView> CloseAsync(ExecutionIntentIdentity expected, CancellationToken ct)
    {
        ValidateIdentity(expected);
        return EngineeringIterationService.RetrySerialization(() => Transaction(async a =>
        {
            await Hold(expected.ExecutionRequestKey, ct);
            var view = await ReadCurrent(a, expected, ct);
            if (view.State == "CLOSED") return view;
            if (view.State != "PENDING") throw Error("EXECUTION_CREATION_UNRESOLVED", 409);
            await AuthorizeSource(a, view.Original!.Request, true, ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_mes_execution_v1.closures(reserved_root,actor_id) VALUES({expected.ReservedRoot},{a.ActorId})
                """, ct);
            await new MainOwnerOperationJournalV1(db).Store(Closure, Closure, expected.ReservedRoot, a.ActorId,
                MainOwnerOperationJournalV1.Encode(expected), expected, [expected.ReservedRoot], new { action = "close", expected }, ct);
            return await ReadCurrent(a, expected, ct);
        }, ct), ct);
    }

    private static void ValidateIdentity(ExecutionIntentIdentity? expected)
    {
        if (expected == null || expected.ReservedRoot == Guid.Empty || !EngineeringProductValuesV1.ValidDigest(expected.RequestDigest))
            throw Error("EXECUTION_IDENTITY_INVALID", 400);
        ValidateKey(expected.ExecutionRequestKey);
    }

    private async Task<ExecutionIntentView> ReadCurrent(OperationsAccessV1 a, ExecutionIntentIdentity expected, CancellationToken ct,
        bool consumer = false, bool committedOnly = false)
    {
        var key = expected.ExecutionRequestKey;
        var view = await View(a, key, await ReadRow(key, ct), ct, consumer, committedOnly);
        if (view.Original == null) throw Error("EXECUTION_INTENT_NOT_OBSERVED", 409);
        if (view.Original.Identity != expected) throw Error("EXECUTION_INTENT_CHANGED", 412);
        return view;
    }

    private async Task<OperationsAccessV1> Join(CP6Context transaction, ScopeAuthorizationLeaseV1 lease,
        ExecutionIntentIdentity expected, CancellationToken ct)
    {
        ValidateIdentity(expected);
        if (!ReferenceEquals(transaction, db) || !owner.Owns(db) || !fence.Owns(db))
            throw Error("AUTHORITY_FENCE_UNAVAILABLE", 503);
        await fence.ValidateAsync(lease, ct);
        return await Access(ct);
    }

    // REL/DEV 使用已授权的本地根事务读取准确原件、原主体和当前头，保留本域自己的预约与 Claim 决定。
    public async Task<ExecutionIntentView> ReadOriginalAsync(CP6Context transaction, ScopeAuthorizationLeaseV1 lease,
        ExecutionIntentIdentity expected, CancellationToken ct)
    {
        var a = await Join(transaction, lease, expected, ct);
        var view = await ReadCurrent(a, expected, ct, consumer: true);
        await owner.ValidateFinalAuthorityAsync(a, a.ActorId, ct);
        return view;
    }

    // 最终创建须以原主体进入。行锁直到调用方提交或回滚才释放。
    public async Task<ExecutionIntentOriginal> HoldPendingAsync(CP6Context transaction, ScopeAuthorizationLeaseV1 lease,
        ExecutionIntentIdentity expected, CancellationToken ct)
    {
        var a = await Join(transaction, lease, expected, ct);
        await Hold(expected.ExecutionRequestKey, ct);
        var view = await ReadCurrent(a, expected, ct);
        if (view.State != "PENDING") throw Error("EXECUTION_INTENT_NOT_PENDING", 409);
        await AuthorizeSource(a, view.Original!.Request, true, ct);
        await owner.ValidateFinalAuthorityAsync(a, a.ActorId, ct);
        return view.Original;
    }

    internal async Task<ExecutionIntentOriginal> HoldCreatedForAdmissionAsync(CP6Context transaction,
        ScopeAuthorizationLeaseV1 lease, ExecutionIntentIdentity expected, CancellationToken ct)
    {
        var access = await Join(transaction, lease, expected, ct);
        await Hold(expected.ExecutionRequestKey, ct);
        // 沿用原列权限读取，按事务锁排除本轮自己登记或关闭的意图。
        await ResourceGateStoreV1.RequireNoLocalWrites(db,
            ["cp6_mes_execution_v1.intents", "cp6_mes_execution_v1.closures"], ct);
        var view = await ReadCurrent(access, expected, ct, committedOnly: true);
        if (view.State != "CREATED") throw Error("EXECUTION_INTENT_NOT_CREATED", 409);
        await VerifyDispatch(view.Original!.Request, ct);
        await owner.ValidateFinalAuthorityAsync(access, access.ActorId, ct);
        return view.Original;
    }
}
