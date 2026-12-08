using System.Data;
using System.Data.Common;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Space;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Plm;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Plm.ReleaseUsePolicy;

namespace CP6.Core.Services.Plm;

public sealed partial class ReleaseUseAuthorizationService(CP6Context db, OperationsOwnerV1 owner, ScopeAuthorizationFenceV1 fence,
    EngineeringBaselineOwnerV1 baselines, QualitySpecificationRuntimeV1 runtime, TimeProvider? time = null)
{
    internal const string Journal = "Main.Plm.ReleaseUse.v1";
    private readonly TimeProvider clock = time ?? TimeProvider.System;

    public static void RegisterPermissions()
    {
        DataScopeRegistry.Register(Resource, "用途许可", [1, 5], 1);
        FieldRegistry.Register(Resource, new("Decision", "政策与签署依据"), new("Meter", "计量上限"), new("Scope", "技术与使用范围"));
    }

    internal static void Require(OperationsOwnerV1.Authority authority, Guid? applicant = null, bool write = false)
    {
        if (applicant != null && authority.Scope != 5 && (authority.Scope != 1 || authority.Actor.UserId != applicant))
            throw Fail("OBJECT_FORBIDDEN", 403);
        if (Fields.Any(name => !authority.Fields.Fields.TryGetValue(name, out var f) || !f.CanRead || write && !f.CanWrite))
            throw Fail(write ? "FIELD_WRITE_FORBIDDEN" : "FIELD_READ_FORBIDDEN", 403);
    }

    private async Task<T> Transaction<T>(bool write, Func<OperationsOwnerV1.Authority, OperationsAccessV1, Task<T>> body, CancellationToken ct)
    {
        if (!owner.Owns(db) || !baselines.Owns(db) || !fence.Owns(db) || !db.Database.IsNpgsql() || db.CurrentTenantId == Guid.Empty
            || runtime.EvidenceMode is not ("REAL" or "DEMO")
            || db.Database.CurrentTransaction != null || System.Transactions.Transaction.Current != null || db.ChangeTracker.HasChanges())
            throw Fail("AUTHORITY_FENCE_UNAVAILABLE", 503);
        var committing = false;
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var lease = await fence.AcquireAsync(ct);
            var auth = await owner.AuthorityAsync(Resource, "query", ct);
            Require(auth);
            var access = new OperationsAccessV1(db, owner, auth);
            await EngineeringBaselineSourceFenceV1.Begin(db, ct);
            var value = await body(auth, access);
            await owner.ValidateFinalAuthorityAsync(access, access.ActorId, ct);
            await fence.ValidateAsync(lease, ct);
            ct.ThrowIfCancellationRequested();
            committing = true;
            await tx.CommitAsync(ct);
            return value;
        }
        catch (Exception e) when (e is DbException or DbUpdateException or TimeoutException or CurrentPermissionUnavailableException
            || committing && e is OperationCanceledException)
        {
            throw new OrderPriceCorrectionException(committing && write ? "OPERATIONS_OUTCOME_UNKNOWN" : "AUTHORITY_FENCE_UNAVAILABLE", 503, e);
        }
    }

    private Task Hold(string kind, Guid id, CancellationToken ct)
    {
        var identity = $"{Journal}/{db.CurrentTenantId:D}/{kind}/{id:D}";
        return OwnerAdmissionLocksV1.Hold(db, identity, () => db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended({identity},0))
            """, ct), ct);
    }

    private sealed record IntentBytes(byte[] Payload, string Digest, Guid Baseline);
    private async Task<(EngineeringReleaseDispatchV1 Dispatch, string Digest)> Intent(Guid dispatchId, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<IntentBytes>($"""
            SELECT payload AS "Payload",digest AS "Digest",baseline_id AS "Baseline"
            FROM cp6_engineering_baseline_v1.release_intents WHERE environment_id={fence.EnvironmentId}
              AND tenant_id={db.CurrentTenantId} AND operation_id={dispatchId}
            """).SingleOrDefaultAsync(ct) ?? throw Fail("OBJECT_FORBIDDEN", 403);
        var d = JsonSerializer.Deserialize<EngineeringReleaseDispatchV1>(row.Payload, EngineeringProductStoreV1.Json);
        if (d == null || d.Schema != "Main.Plm.EngineeringReleaseDispatch/1" || d.EvidenceMode != runtime.EvidenceMode
            || d.EnvironmentId != fence.EnvironmentId || d.TenantId != db.CurrentTenantId || d.Command.OperationId != dispatchId
            || d.Command.Baseline.Id != row.Baseline || MainOwnerOperationJournalV1.Digest(row.Payload) != row.Digest)
            throw Fail("REL_DISPATCH_UNAVAILABLE", 503);
        const string engineeringJournal = "Main.Plm.EngineeringBaseline.release.v1";
        var original = await new MainOwnerOperationJournalV1(db).Read(engineeringJournal,dispatchId,ct);
        if (original == null || original.State != "COMMITTED" || original.Contract != engineeringJournal
            || original.Actor != d.RequestedBy || !original.Objects.SequenceEqual(new[] { row.Baseline })
            || !MainOwnerOperationJournalV1.Matches(original,MainOwnerOperationJournalV1.Encode(d.Command))
            || JsonSerializer.Deserialize<EngineeringReleaseReceiptV1>(original.Result) != new EngineeringReleaseReceiptV1(dispatchId,d.Command.Baseline,row.Digest))
            throw Fail("REL_DISPATCH_UNAVAILABLE",503);
        return (d,row.Digest);
    }

    private static ReleaseUseRef Reference(EngineeringSourceRefV1 r) => new(r.Owner,r.Id,r.Version,r.Digest);

    private async Task<EngineeringBaselineViewV1> Source(OperationsAccessV1 access, ReleaseUseScope s, bool current, CancellationToken ct)
    {
        var r = s.Baseline;
        var v = await baselines.Source(access, new(r.Owner,r.Id,r.Version,r.Digest), current, ct);
        var site = await access.SourceAsync(OperationsOwnerV1.PhysicalSite, ct);
        site.RequirePhysicalSiteSourceAccess(db);
        if (v.Original.Manifest.Digest != s.ManifestDigest) throw Fail("REL_DISPATCH_MISMATCH", 409);
        if (current)
        {
            async Task CurrentSite(CancellationToken token)
            {
                var actual = await PhysicalSiteIdentityReaderV1.ReadOwnedAsync(db,site,s.Site.Id,token);
                if (!actual.Enabled || Reference(actual.Reference) != s.Site) throw Fail("REL_SITE_CHANGED",412);
            }
            await CurrentSite(ct);
            access.AtCommit(CurrentSite);
            if (v.Original.Check.State != "PASS" || v.Original.Review.Receipt.Application != "APPLIED"
                || v.Original.Review.Decision.Decision != "APPROVED") throw Fail("REL_TECHNICAL_BASIS_MISSING");
        }
        return v;
    }

    private static bool RequireManufacturingScope(EngineeringBaselineOriginalV1 b, ReleaseUseScope scope)
    {
        var check = b.Check;
        if (check.PolicyBody?.EngineeringChecks?.Manufacturing != "INTERNAL" || check.Command.Operations == null
            || b.OutputRelations == null) throw Fail("REL_MANUFACTURING_BASIS_REQUIRED");
        var limits = Limits(scope);
        var proven = new HashSet<Guid>();
        var requiresTool = false;
        foreach (var pin in check.Sources)
        {
            EngineeringSourceRefV1? site = null;
            if (pin.NativeSchema == "cp6_engineering_routing_v1")
            {
                var route = JsonSerializer.Deserialize<EngineeringRoutingStoredV1>(pin.OriginalJson,EngineeringProductStoreV1.Json)
                    ?? throw Fail("REL_ORIGINAL_UNAVAILABLE",503);
                site = route.Body.SiteRef;
                foreach (var op in route.Body.Operations)
                    if (check.Command.Operations.Count(x => x.OccurrenceId == op.OccurrenceId) == 1
                        && check.Command.Operations.Any(x => x.Routing == pin.Reference && x.OccurrenceId == op.OccurrenceId))
                        proven.Add(op.OccurrenceId);
                if (route.Body.Operations.Any(x => x.Tools.Length > 0)) requiresTool = true;
            }
            else if (pin.NativeSchema == "Main.Plm.EngineeringOutputRelationsSource/1")
            {
                using var original = JsonDocument.Parse(pin.OriginalJson);
                var relation = JsonSerializer.Deserialize<OutputRelationsOriginalV1>(
                    original.RootElement.GetProperty("versionOriginalJson").GetString()!,EngineeringProductStoreV1.Json)
                    ?? throw Fail("REL_ORIGINAL_UNAVAILABLE",503);
                var manufacturing = JsonSerializer.Deserialize<EngineeringManufacturingStoredV1>(
                    relation.ManufacturingOriginal,EngineeringProductStoreV1.Json) ?? throw Fail("REL_ORIGINAL_UNAVAILABLE",503);
                site = manufacturing.Body.SiteRef;
            }
            else if (pin.NativeSchema == "cp6_engineering_bom_v1")
                site = (JsonSerializer.Deserialize<EngineeringBomStoredV1>(pin.OriginalJson,EngineeringProductStoreV1.Json)
                    ?? throw Fail("REL_ORIGINAL_UNAVAILABLE",503)).Body.SiteRef;
            if (site != null && Reference(site) != scope.Site) throw Fail("REL_ENGINEERING_SITE_MISMATCH");
        }
        if (limits.Any(m => !proven.Contains(m.OccurrenceId))) throw Fail("REL_METER_BOUNDARY_UNPROVEN");
        return requiresTool;
    }

    private Task<byte[]?> SnapshotBytes(Guid id, int? version, CancellationToken ct) => db.Database.SqlQuery<byte[]>($"""
        SELECT snapshot AS "Value" FROM cp6_main_owner_v1.release_use_versions WHERE environment_id={fence.EnvironmentId}
          AND tenant_id={db.CurrentTenantId} AND dispatch_id={id} AND (CAST({version} AS integer) IS NULL OR version={version})
        ORDER BY version DESC LIMIT 1
        """).SingleOrDefaultAsync(ct);

    private async Task<ReleaseUseSnapshot?> Snapshot(Guid id, int? version, CancellationToken ct)
    {
        return Decode(await SnapshotBytes(id,version,ct));
    }

    private static ReleaseUseSnapshot? Decode(byte[]? bytes) =>
        bytes == null ? null : JsonSerializer.Deserialize<ReleaseUseSnapshot>(bytes) ?? throw Fail("REL_ORIGINAL_UNAVAILABLE",503);

    private static ReleaseUseView View(ReleaseUseSnapshot? s, byte[]? bytes, OperationsAccessV1 a) =>
        new(s,a.EngineeringQueryReadActions(),s?.AuthorizationId is Guid id
            ? new("Main.Plm.UseAuthorization.v1",id,s.Version.ToString(System.Globalization.CultureInfo.InvariantCulture),MainOwnerOperationJournalV1.Digest(bytes!))
            : null);

    private static ReleaseUseReceipt Receipt(ReleaseUseSnapshot s) => new(s.OperationId,s.DispatchId,s.Version,s.State,s.AuthorizationId);
    private static ReleaseConditionBasis[] Evidence(ReleaseUseSnapshot s, EngineeringBaselineOriginalV1 b)
    {
        return s.Policy!.Required.Select(condition => condition switch
        {
            "FROZEN_BASELINE" => new ReleaseConditionBasis(condition,s.Scope.Baseline.Owner,s.Scope.Baseline.Id,s.Scope.Baseline.Version,s.Scope.Baseline.Digest),
            "TECHNICAL_CHECK" => new(condition,b.Command.SourceCheck.Owner,b.Command.SourceCheck.Id,b.Command.SourceCheck.Version,b.Command.SourceCheck.Digest),
            "APPLIED_REVIEW" => new(condition,b.Review.Receipt.ProducerOwner,b.Review.Receipt.ReceiptId,b.Review.Receipt.ReceiptRevision,b.Review.Receipt.PayloadDigest.Value),
            "FROZEN_CONFIGURATION" => new(condition,s.Configuration.Owner,s.Configuration.Id,s.Configuration.Version,s.Configuration.Digest),
            "PHYSICAL_SITE" => new(condition,s.Scope.Site.Owner,s.Scope.Site.Id,s.Scope.Site.Version,s.Scope.Site.Digest),
            "METER_OBSERVATION" => new(condition,Journal,s.PolicyOperation!.Value,"1",MainOwnerOperationJournalV1.Digest(MainOwnerOperationJournalV1.Encode(s.Policy.Observations))),
            _ when !Posterior(condition) => new(condition,Journal,s.PolicyOperation!.Value,"1",s.Scope.Objective),
            _ => throw Fail("REL_REQUIRED_FENCED")
        }).ToArray();
    }

    public Task<ReleaseUseSession> Session(CancellationToken ct) => Transaction(false, (q,a) => Task.FromResult(
        new ReleaseUseSession(fence.EnvironmentId,db.CurrentTenantId,a.ActorId,runtime.EvidenceMode,Fields.All(k => q.Fields.Fields[k].CanWrite),
            new[] { "ENGINEERING", "TRIAL", "PILOT", "PRODUCTION" }.ToDictionary(p => p,Required))), ct);

    private async Task<ReleaseUseSnapshot> Visible(OperationsOwnerV1.Authority q, OperationsAccessV1 a, Guid id, int? version, CancellationToken ct)
    {
        var s = await Snapshot(id,version,ct) ?? throw Fail("OBJECT_FORBIDDEN",403);
        Require(q,s.Applicant);
        await Source(a,s.Scope,false,ct);
        return s;
    }

    public Task<ReleaseUseView> Read(Guid id, int? version, CancellationToken ct) => Transaction(false, async (q,a) =>
    {
        if (version is <= 0 || id == Guid.Empty) throw Fail("REL_VERSION_INVALID",400);
        var bytes = await SnapshotBytes(id,version,ct);
        var s = Decode(bytes);
        if (s == null)
        {
            if (version != null) throw Fail("OBJECT_FORBIDDEN",403);
            await ReadIntake(q,a,id,null,ct);
        }
        else
        {
            Require(q,s.Applicant);
            await Source(a,s.Scope,false,ct);
        }
        return View(s,bytes,a);
    }, ct);

    public Task<ReleaseUseView> Authorization(Guid id, int version, CancellationToken ct) => Transaction(false, async (q,a) =>
    {
        if (id == Guid.Empty || version <= 0) throw Fail("REL_VERSION_INVALID",400);
        var bytes = await db.Database.SqlQuery<byte[]>($"""
            SELECT snapshot AS "Value" FROM cp6_main_owner_v1.release_use_versions WHERE environment_id={fence.EnvironmentId}
              AND tenant_id={db.CurrentTenantId} AND authorization_id={id} AND version={version}
            """).SingleOrDefaultAsync(ct);
        var s = Decode(bytes) ?? throw Fail("OBJECT_FORBIDDEN",403);
        Require(q,s.Applicant);
        await Source(a,s.Scope,false,ct);
        return View(s,bytes,a);
    },ct);

    private async Task ReadIntake(OperationsOwnerV1.Authority q, OperationsAccessV1 a, Guid id, Guid? applicant, CancellationToken ct)
    {
        var (d,_) = await Intent(id,ct);
        Require(q,applicant ?? d.RequestedBy);
        await baselines.Source(a,d.Command.Baseline,false,ct);
        (await a.SourceAsync(OperationsOwnerV1.PhysicalSite,ct)).RequirePhysicalSiteSourceAccess(db);
    }

    private async Task<ReleaseUseReceipt> Original(OperationsOwnerV1.Authority q, OperationsAccessV1 a, Guid id,
        MainOwnerOperationJournalV1.Original o, byte[]? bytes, CancellationToken ct)
    {
        if (o.Actor != a.ActorId || o.Contract != Journal) throw Fail("ORIGINAL_OPERATION_FORBIDDEN",403);
        var result = JsonSerializer.Deserialize<ReleaseUseReceipt>(o.Result);
        if (result == null || o.State != "COMMITTED" || result.OperationId != id || !o.Objects.SequenceEqual(new[]{result.DispatchId}))
            throw Fail("REL_ORIGINAL_UNAVAILABLE",503);
        var s = await Visible(q,a,result.DispatchId,result.Version,ct);
        if (Receipt(s) != result) throw Fail("REL_ORIGINAL_UNAVAILABLE",503);
        if (bytes != null && !MainOwnerOperationJournalV1.Matches(o,bytes)) throw Fail("ORIGINAL_OPERATION_INPUT_CONFLICT",409);
        return result;
    }

    private async Task CheckClosed(OperationsOwnerV1.Authority q, OperationsAccessV1 a, MainOwnerOperationJournalV1.Original o, CancellationToken ct)
    {
        if (o.Actor != a.ActorId || o.Contract != Journal || o.Objects.Length != 2 || o.Objects[1] != fence.EnvironmentId)
            throw Fail("ORIGINAL_OPERATION_FORBIDDEN",403);
        var s = await Snapshot(o.Objects[0],null,ct);
        await ReadIntake(q,a,o.Objects[0],s?.Applicant,ct);
    }

    public Task<ReleaseUseOperation> Operation(Guid id, CancellationToken ct, ReleaseUseClose? close = null)
    {
        if (id == Guid.Empty) throw Fail("ORIGINAL_OPERATION_REQUIRED",400);
        Task<ReleaseUseOperation> Run() => Transaction(close != null, async (q,a) =>
        {
            await Hold("operation",id,ct);
            var journal = new MainOwnerOperationJournalV1(db);
            var o = await journal.Read(Journal,id,ct);
            if (o?.State == "CLOSED")
            {
                await CheckClosed(q,a,o,ct);
                if (close != null && JsonSerializer.Deserialize<ReleaseUseClose>(o.Result) != close)
                    throw Fail("ORIGINAL_OPERATION_INPUT_CONFLICT",409);
                return new ReleaseUseOperation("CLOSED",null,a.EngineeringQueryReadActions());
            }
            if (o != null)
            {
                var result = await Original(q,a,id,o,null,ct);
                if (close != null)
                {
                    var command = o.Input == null ? null : JsonSerializer.Deserialize<ReleaseUseCommand>(o.Input);
                    if (command == null) throw Fail("REL_ORIGINAL_UNAVAILABLE",503);
                    if (close.DispatchId != result.DispatchId || close.Action != command.Action)
                        throw Fail("ORIGINAL_OPERATION_INPUT_CONFLICT",409);
                }
                return new ReleaseUseOperation("COMMITTED",result,a.EngineeringQueryReadActions());
            }
            if (close == null) return new ReleaseUseOperation("UNKNOWN",null,a.EngineeringQueryReadActions());
            var writer = await owner.AuthorityAsync(Resource,Permission(close.Action),ct);
            a.Authorities.Add(writer);
            await Hold("dispatch",close.DispatchId,ct);
            var s = await Snapshot(close.DispatchId,null,ct);
            if (s == null && close.Action != "APPLY") throw Fail("OBJECT_FORBIDDEN",403);
            Require(q,s?.Applicant ?? a.ActorId);
            Require(writer,s?.Applicant ?? a.ActorId,true);
            await ReadIntake(q,a,close.DispatchId,s?.Applicant,ct);
            if (close.Action == "POLICY")
            {
                var meter = await owner.AuthorityAsync(Resource,"meter",ct);
                Require(meter,s!.Applicant,true);
                a.Authorities.Add(meter);
            }
            await journal.Store(Journal,Journal,id,a.ActorId,null,close,[close.DispatchId,fence.EnvironmentId],new { close.Action },ct);
            return new ReleaseUseOperation("CLOSED",null,a.EngineeringQueryReadActions());
        },ct);
        return close == null ? Run() : EngineeringIterationService.RetrySerialization(Run,ct);
    }

    public Task<ReleaseUseReceipt> Command(ReleaseUseCommand input, CancellationToken ct)
    {
        Validate(input);
        var c = OperationsOwnerV1.Freeze(input);
        var bytes = MainOwnerOperationJournalV1.Encode(c);
        return EngineeringIterationService.RetrySerialization(() => Transaction(true, async (q,a) =>
        {
            await Hold("operation",c.OperationId,ct);
            var journal = new MainOwnerOperationJournalV1(db);
            var o = await journal.Read(Journal,c.OperationId,ct);
            if (o?.State == "CLOSED")
            {
                await CheckClosed(q,a,o,ct);
                throw Fail("ORIGINAL_OPERATION_CLOSED",409);
            }
            if (o != null) return await Original(q,a,c.OperationId,o,bytes,ct);
            var writer = await owner.AuthorityAsync(Resource,Permission(c.Action),ct);
            a.Authorities.Add(writer);
            Require(writer,write:true);
            await Hold("dispatch",c.DispatchId,ct);
            var previous = await Snapshot(c.DispatchId,null,ct);
            var applicant = previous?.Applicant ?? a.ActorId;
            Require(q,applicant);
            Require(writer,applicant,true);
            var scope = previous?.Scope ?? c.Application ?? throw Fail("OBJECT_FORBIDDEN",403);
            var (dispatch,digest) = await Intent(scope.DispatchId,ct);
            if (previous == null) Require(q,dispatch.RequestedBy);
            var baselineReader = await a.SourceAsync(OperationsOwnerV1.EngineeringBaseline,ct);
            await baselineReader.RequireEngineeringBaseline(fence.EnvironmentId,dispatch.Command.Baseline.Id,ct);
            (await a.SourceAsync(OperationsOwnerV1.PhysicalSite,ct)).RequirePhysicalSiteSourceAccess(db);
            if (scope.DispatchDigest != digest || Reference(dispatch.Command.Baseline) != scope.Baseline || dispatch.Command.Purpose != scope.Purpose
                || dispatch.Command.TechnicalManifestDigest != scope.ManifestDigest || !dispatch.Command.TargetRefs.Any(site => Reference(site) == scope.Site))
                throw Fail("REL_DISPATCH_MISMATCH",409);
            var view = await Source(a,scope,c.Action is "POLICY" or "SIGN",ct);
            var b = view.Original;
            var now = clock.GetUtcNow();
            ReleaseUseSnapshot next;
            if (previous == null)
            {
                if (c.Action != "APPLY" || c.ExpectedVersion != 0) throw Fail("REL_VERSION_CHANGED",412);
                var config = b.Command.Configuration;
                var product = b.Revision.Draft.ProductRef ?? throw Fail("REL_TECHNICAL_BASIS_MISSING");
                var category = b.Check.PolicyBody?.EngineeringChecks?.ProductCategory ?? throw Fail("REL_TECHNICAL_BASIS_MISSING");
                var technical = new ReleaseUseTechnical(new(product.Owner,product.Id,product.Version,product.Digest),category,
                    b.OutputRelations == null ? null : Reference(b.OutputRelations),view.OutputBinding?.BodyDigest);
                next = new(c.DispatchId,1,"APPLIED",applicant,dispatch.RequestedBy,scope,new(config.Owner,config.Id,config.Version,config.Digest),
                    b.Command.ReviewPackageDigest,null,null,null,null,null,[],c.OperationId,a.ActorId,now,c.Reason,technical);
            }
            else
            {
                var state = Transition(previous,c,a.ActorId,now);
                if (c.Action == "POLICY")
                {
                    if (RequireManufacturingScope(b,scope) && !c.Policy!.Required.Contains("TOOL_QUALIFICATION"))
                        throw Fail("REL_TOOL_QUALIFICATION_REQUIRED");
                    var observer = await owner.AuthorityAsync(Resource,"meter",ct);
                    Require(observer,applicant,true);
                    a.Authorities.Add(observer);
                }
                next = previous with { Version = previous.Version + 1, State = state, OperationId = c.OperationId, Actor = a.ActorId,
                    RecordedAt = now, Reason = c.Reason };
                if (c.Action == "POLICY") next = next with { Policy = c.Policy, PolicyOperation = c.OperationId, PolicyActor = a.ActorId };
                if (c.Action == "SIGN")
                {
                    if (RequireManufacturingScope(b,scope)) throw Fail("REL_REQUIRED_FENCED");
                    await owner.RequireReleasePolicyAuthority(previous,ct);
                    a.AtCommit(token => owner.RequireReleasePolicyAuthority(previous,token));
                    next = next with { Basis = Evidence(previous,b), AuthorizationId = Guid.NewGuid(), Signer = a.ActorId };
                    a.AtCommit(_ => scope.Until > clock.GetUtcNow() ? Task.CompletedTask : throw Fail("REL_EXPIRED"));
                }
            }
            var result = Receipt(next);
            await journal.Store(Journal,Journal,c.OperationId,a.ActorId,bytes,result,[c.DispatchId],
                new { c.Action, c.ExpectedVersion, c.Reason, scope.DispatchDigest, a.ReadScopeVersion },ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_main_owner_v1.release_use_versions(environment_id,tenant_id,dispatch_id,version,operation_id,authorization_id,snapshot)
                VALUES ({fence.EnvironmentId},{db.CurrentTenantId},{c.DispatchId},{next.Version},{c.OperationId},{next.AuthorizationId},{JsonSerializer.SerializeToUtf8Bytes(next)})
                """,ct);
            return result;
        },ct),ct);
    }

    public Task<ReleaseUseGate> Check(Guid id, ReleaseUseCheck check, CancellationToken ct) => Transaction(false, async (q,a) =>
    {
        if (check == null || check.AuthorizationId == Guid.Empty) throw Fail("REL_CHECK_INVALID",400);
        await Hold("dispatch",id,ct);
        var s = await Snapshot(id,null,ct) ?? throw Fail("OBJECT_FORBIDDEN",403);
        return await CheckCurrent(q,a,s,check,ct);
    },ct);

    private async Task<ReleaseUseGate> CheckCurrent(OperationsOwnerV1.Authority q, OperationsAccessV1 a,
        ReleaseUseSnapshot s, ReleaseUseCheck check, CancellationToken ct)
    {
        Require(q,s.Applicant);
        var reason = Gate(s,check,clock.GetUtcNow());
        var view = await Source(a,s.Scope,reason == "ALLOWED",ct);
        if (reason == "ALLOWED")
        {
            if (RequireManufacturingScope(view.Original,s.Scope)) throw Fail("REL_REQUIRED_FENCED");
            await owner.RequireReleasePolicyAuthority(s,ct);
            a.AtCommit(token => owner.RequireReleasePolicyAuthority(s,token));
            a.AtCommit(_ => Gate(s,check,clock.GetUtcNow()) == "ALLOWED" ? Task.CompletedTask : throw Fail("REL_OUTSIDE_WINDOW"));
        }
        return new ReleaseUseGate(reason == "ALLOWED",reason,s.Version,a.EngineeringQueryReadActions());
    }
}
