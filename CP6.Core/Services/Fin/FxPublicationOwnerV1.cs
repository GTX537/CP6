using System.Data.Common;
using System.Text.Json;
using CP6.Core.Auth;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.FxPublicationRules;
using Ledger = CP6.Core.Services.Fin.ManufacturingFinanceScopeV1.LedgerRow;

namespace CP6.Core.Services.Fin;

/// <summary>本位币汇率资料 Owner。所有观察与操作均取当前主体在真实账套内的身份。</summary>
public sealed partial class FxPublicationOwnerV1(CP6Context db, IamAdministrationV1 iam, ManufacturingFinanceScopeV1 scope)
{
    public const string Resource = "erp-fx-rate";
    public static readonly FieldRegistry.Field[] Fields = [
        new("Identity","币对和来源"),new("Rate","汇率原值"),new("Interval","有效区间"),
        new("Uses","用途"),new("Source","专业依据与原件"),new("Control","控制状态") ];
    private static readonly string[] Actions = ["read","source-read","history","resolve","draft","submit","review",
        "release","suspend","retire","restore-request","restore-review","restore-execute"];
    private readonly MainOwnerOperationJournalV1 journal = new(db);
    private sealed record Frame(Guid Context, UserPermissionContext Actor, Ledger Ledger, FxPublicationStoreV1 Store, FinanceScopeV1 Scope)
    {
        internal List<Func<CancellationToken, Task>> Final { get; } = [];
    }
    private sealed record Workflow(FxSeriesRow Root, FxVersion Version, FxProposal Proposal, FxControl Control, FxTimeline? Timeline);

    private static bool Can(UserPermissionContext actor, string action) => actor.ActionKeys.Contains(Resource + ":" + action);
    private static int Access(UserPermissionContext actor, string field) =>
        actor.FieldPerms.TryGetValue(Resource, out var rules) && rules.TryGetValue(field, out var level) ? level : 1;
    private static void Allow(UserPermissionContext actor, params string[] actions)
    {
        Require(actions.All(action => Can(actor, action)), "FX_FORBIDDEN", 403);
        Require(Fields.All(field => Access(actor, field.Name) is 1 or 2), "FX_FIELDS_WITHHELD", 403);
    }
    private static void Writable(Frame f, params string[] fields) =>
        Require(fields.All(field => Access(f.Actor, field) == 1), "FX_FIELD_READ_ONLY", 403);

    private async Task<object> Run(Func<CancellationToken, Task<Guid>> actor,
        Func<UserPermissionContext, CancellationToken, Task<object>> body, CancellationToken ct)
    {
        try
        {
            return await iam.ExecuteWithKnownAbortAsync(null, actor, async (current, token) =>
            {
                var result = await body(current, token);
                Require(await actor(token) == current.UserId, "REAUTH_REQUIRED", 401);
                return result;
            }, ct);
        }
        catch (IamAdministrationExceptionV1 e) { throw Error(e.Message, e.Status); }
        catch (CurrentPermissionUnavailableException) { throw Error("AUTHORITY_FENCE_UNAVAILABLE", 503); }
        catch (DbException) { throw Error("FX_STORE_UNAVAILABLE", 503); }
    }

    private Task<object> With(Guid context, Func<CancellationToken, Task<Guid>> actor,
        Func<Frame, CancellationToken, Task<object>> body, CancellationToken ct) =>
        Run(actor, async (current, token) =>
        {
            Allow(current, "read", "source-read");
            var ledger = await scope.RequireContextAsync(context, current.UserId, token);
            var store = new FxPublicationStoreV1(db, ledger.Id);
            await store.Gate(token);
            var pinned = await db.Database.SqlQuery<bool>($"""
                SELECT cp6_fin_fx_v1.pin_context({db.CurrentTenantId},{ledger.Id},{current.UserId},{context}) IS TRUE AS "Value"
                """).SingleAsync(token);
            Require(pinned, "FX_SCOPE_STALE", 412);
            var frame = new Frame(context, current, ledger, store, ledger.Scope(db.CurrentTenantId));
            var result = await body(frame, token);
            var final = await scope.RequireContextAsync(context, current.UserId, token);
            Require(final.Id == ledger.Id && final.Scope(db.CurrentTenantId) == ledger.Scope(db.CurrentTenantId)
                && final.BusinessDate == ledger.BusinessDate && final.Currency == ledger.Currency, "FX_SCOPE_STALE", 412);
            foreach (var check in frame.Final) await check(token);
            return result;
        }, ct);

    public Task<object> Options(Func<CancellationToken, Task<Guid>> actor, CancellationToken ct) =>
        Run(actor, async (current, token) =>
        {
            Allow(current, "read", "source-read");
            var choices = new List<object>();
            foreach (var ledger in await scope.ListAsync(current.UserId, token))
            {
                var store = new FxPublicationStoreV1(db, ledger.Id);
                await store.Gate(token);
                var policies = (await store.Policies(ledger.BusinessDate, token)).Where(p => p.BaseCurrency == ledger.Currency).ToArray();
                var bases = new Dictionary<Guid, FxBasisRow[]>();
                var sources = new Dictionary<Guid, FxPublicationStoreV1.SourceRow[]>();
                foreach (var policy in policies)
                {
                    bases[policy.Id] = await store.Bases(policy.Id, token);
                    sources[policy.Id] = await store.Sources(policy.Id).OrderBy(s => s.Provider).ThenBy(s => s.Reference).ToArrayAsync(token);
                }
                choices.Add(new
                {
                    contextToken = await scope.IssueContextAsync(ledger.Id, current.UserId, token),
                    scope = ledger.Scope(db.CurrentTenantId),
                    baseCurrency = ledger.Currency,
                    ledger.BusinessDate,
                    policies,
                    bases,
                    sources,
                    policyStatus = policies.Length == 0 ? "POLICY_UNPROVEN" : "OBSERVED"
                });
            }
            return new { kind = choices.Count == 0 ? "UNPROVEN" : "OBSERVED", choices,
                actions = Actions.Where(a => Can(current, a)), fields = Fields.ToDictionary(x => x.Name, x => Access(current, x.Name)) };
        }, ct);

    private static async Task<FxPolicyRow> Policy(Frame f, Guid id, DateOnly date, CancellationToken ct)
    {
        var policy = (await f.Store.Policies(date, ct)).SingleOrDefault(p => p.Id == id && p.BaseCurrency == f.Ledger.Currency);
        if (policy is null) throw Error("POLICY_UNPROVEN", 422);
        Require(policy.Available && policy.Providers.Distinct().Count() == policy.Providers.Length, "SOURCE_UNPROVEN", 503);
        return policy;
    }

    private static async Task Qualify(Frame f, Guid policy, string action, CancellationToken ct)
    {
        async Task Check(CancellationToken token) => Require(await f.Store.Qualified(policy, f.Actor.UserId, action, token),
            "FX_QUALIFICATION_REQUIRED", 403);
        await Check(ct);
        f.Final.Add(Check);
    }

    private static async Task Source(Frame f, Guid policy, string provider, string quote, FxRateDraft content, CancellationToken ct)
    {
        var row = await f.Store.Sources(policy).SingleOrDefaultAsync(s => s.Provider == provider && s.QuoteCurrency == quote
            && s.Reference == content.SourceObservationRef, ct);
        Require(row != null && row.RateDate == content.RateDate && row.ObservedAt == content.ObservedAt
            && decimal.Parse(row.Rate, System.Globalization.CultureInfo.InvariantCulture) == decimal.Parse(content.Rate, System.Globalization.CultureInfo.InvariantCulture),
            "SOURCE_UNPROVEN", 422);
    }

    private static async Task<Workflow> WorkflowFor(Frame f, Guid root, CancellationToken ct)
    {
        var series = await f.Store.Series().SingleOrDefaultAsync(x => x.Id == root, ct) ?? throw Error("NOT_FOUND_OR_NOT_VISIBLE", 404);
        var proposal = await f.Store.Latest<FxProposal>(root, "PROPOSAL", null, ct) ?? throw Error("FX_HISTORY_UNPROVEN", 503);
        var version = await f.Store.Latest<FxVersion>(root, "RATE", proposal.VersionId, ct) ?? throw Error("FX_HISTORY_UNPROVEN", 503);
        var control = await f.Store.Latest<FxControl>(root, "CONTROL", root, ct) ?? throw Error("FX_HISTORY_UNPROVEN", 503);
        return new(series, version, proposal, control, await f.Store.Latest<FxTimeline>(root, "TIMELINE", root, ct));
    }

    public Task<object> Rates(Guid context, string? basis, string? quote, string? type, string? provider, string? cursor, int limit,
        Func<CancellationToken, Task<Guid>> actor, CancellationToken ct) =>
        With(context, actor, async (f, t) =>
        {
            Require(limit is > 0 and <= 200, "INVALID_PAGE_SIZE", 400);
            var page = await f.Store.Series().Where(r => (basis == null || r.BaseCurrency == basis) && (quote == null || r.QuoteCurrency == quote)
                && (type == null || r.RateType == type) && (provider == null || r.SourceProviderKey == provider)
                && (cursor == null || string.Compare(r.Code, cursor) > 0)).OrderBy(r => r.Code).Take(limit + 1).ToArrayAsync(t);
            return new { rows = page.Take(limit), nextCursor = page.Length > limit ? page[limit - 1].Code : null, isExecutionPermit = false };
        }, ct);

    public Task<object> Detail(Guid context, Guid root, Func<CancellationToken, Task<Guid>> actor, CancellationToken ct) =>
        With(context, actor, async (f, t) =>
        {
            var w = await WorkflowFor(f, root, t);
            return new { w.Root, w.Version, w.Control, w.Timeline, observedAt = DateTimeOffset.UtcNow, isExecutionPermit = false };
        }, ct);

    private static FxHead Head(string kind, string key, string? rev, Guid observation, string? row = null) =>
        rev is null ? new(kind, key, "ABSENT", AbsenceObservationId: observation) : new(kind, key, "PRESENT", rev, row);

    private static async Task<FxHead[]> Heads(Frame f, Guid policy, Guid observation, Workflow? w, FxSeriesIdentity? identity,
        bool content, FxRestoreRequest? request, CancellationToken ct)
    {
        var heads = new List<FxHead> {
            Head("FX_SCOPE", f.Ledger.Id.ToString("D"), await f.Store.Scope(ct), observation),
            Head("POLICY", policy.ToString("D"), await f.Store.PolicyRevision(policy, ct), observation)
        };
        if (w is null)
        {
            var key = JsonSerializer.Serialize(new
            {
                f.Ledger.Id,
                identity!.BaseCurrency,
                identity.QuoteCurrency,
                identity.RateType,
                identity.SourceProviderKey
            }, WireFormat);
            heads.Add(Head("FX_SERIES", key, null, observation));
        }
        else
        {
            heads.Add(Head("RATE_CONTROL", w.Control.Id.ToString("D"), w.Control.Revision, observation));
            heads.Add(Head("RATE_TIMELINE", (w.Timeline?.Id ?? w.Root.Id).ToString("D"), w.Timeline?.Revision, observation));
            if (content) heads.Add(Head("RATE_PROPOSAL", w.Proposal.Id.ToString("D"), w.Proposal.Revision, observation, w.Proposal.RowVersion));
            if (request != null) heads.Add(Head("RESTORE_REQUEST", request.Id.ToString("D"), request.Revision, observation, request.RowVersion));
        }
        return heads.ToArray();
    }

    private static async Task<object> Observation(Frame f, Guid id, FxObservation data, object? detail, CancellationToken ct)
    {
        var expiresAt = await f.Store.Observe(id, f.Context, f.Actor.UserId, data, ct);
        return new
        {
            kind = "READY",
            observationId = id,
            data.Purpose,
            data.PolicyId,
            data.SeriesId,
            contextToken = f.Context,
            createContextId = data.Purpose == "CREATE" ? (Guid?)id : null,
            restoreContextId = data.Purpose == "RESTORE" ? (Guid?)id : null,
            previewId = data.Purpose == "RELEASE" ? (Guid?)id : null,
            subjectLocator = data.RequestId,
            expectedHeads = data.Heads,
            detail,
            expiresAt,
            observedAt = DateTimeOffset.UtcNow,
            isExecutionPermit = false
        };
    }

    public Task<object> Creation(Guid context, FxCreationQuery q, Func<CancellationToken, Task<Guid>> actor, CancellationToken ct) =>
        With(context, actor, async (f, t) =>
        {
            Allow(f.Actor, "draft");
            var p = await Policy(f, q.PolicyId, f.Ledger.BusinessDate, t);
            var k = q.SeriesIdentity;
            Require(k is not null && k.BaseCurrency == p.BaseCurrency && k.QuoteCurrency != k.BaseCurrency
                && p.Currencies.Contains(k.QuoteCurrency) && p.RateType == k.RateType && p.Providers.Contains(k.SourceProviderKey)
                && k.QuoteConvention == "BASE_PER_ONE_QUOTE" && !string.IsNullOrWhiteSpace(k.Code) && k.Code.Length <= 80, "INVALID_SERIES");
            var existing = await f.Store.Series().SingleOrDefaultAsync(x => x.BaseCurrency == k!.BaseCurrency
                && x.QuoteCurrency == k.QuoteCurrency && x.RateType == k.RateType && x.SourceProviderKey == k.SourceProviderKey, t);
            if (existing != null) return new { kind = "EXISTING", seriesId = existing.Id, objectLocator = existing.Id, observedAt = DateTimeOffset.UtcNow, isExecutionPermit = false };
            Require(!await f.Store.Series().AnyAsync(x => x.Code == k!.Code, t), "SERIES_CODE_CONFLICT", 409);
            var id = Guid.NewGuid();
            var heads = await Heads(f, p.Id, id, null, k, true, null, t);
            return await Observation(f, id, new("CREATE", p.Id, null, k, f.Ledger.BusinessDate, heads),
                new { objectKind = "FX_SERIES", canonicalIdentity = k, policySelectionLocator = p.Id, allowedActions = new[] { "draft" } }, t);
        }, ct);

    public Task<object> WorkflowContext(Guid context, Guid root, string purpose, Guid? policyId, Func<CancellationToken, Task<Guid>> actor, CancellationToken ct) =>
        With(context, actor, async (f, t) =>
        {
            Require(purpose is "CONTENT" or "RESTORE" or "REVISION", "INVALID_PURPOSE");
            if (purpose == "RESTORE") Allow(f.Actor, "restore-request");
            if (purpose == "REVISION") Allow(f.Actor, "draft");
            Require(policyId == null || purpose == "REVISION", "INVALID_POLICY_SELECTION");
            var w = await WorkflowFor(f, root, t);
            var selected = policyId ?? w.Version.PolicyId;
            if (purpose != "CONTENT")
            {
                var policy = await Policy(f, selected, f.Ledger.BusinessDate, t);
                Require(policy.RateType == w.Root.RateType && policy.Providers.Contains(w.Root.SourceProviderKey)
                    && policy.Currencies.Contains(w.Root.QuoteCurrency), "INVALID_POLICY_SELECTION");
            }
            var id = Guid.NewGuid();
            var heads = await Heads(f, selected, id, w, null, purpose != "RESTORE", null, t);
            FxRestoreSubject? subject = purpose == "RESTORE" ? await Subject(f, w, heads, [], [], t) : null;
            return await Observation(f, id, new(purpose, selected, root, null, f.Ledger.BusinessDate, heads, subject),
                new { w.Root, w.Version, w.Proposal, w.Timeline, w.Control, subject }, t);
        }, ct);

    public Task<object> Versions(Guid context, Guid root, Func<CancellationToken, Task<Guid>> actor, CancellationToken ct) =>
        With(context, actor, async (f, t) =>
        {
            Allow(f.Actor, "history");
            _ = await WorkflowFor(f, root, t);
            return await f.Store.ListFacts<FxVersion>("RATE", root, t);
        }, ct);

    private static FxExactRef Reference<T>(Guid id, string version, string purpose, T body) where T : notnull =>
        new("FIN-FX-01", id, version, MainOwnerOperationJournalV1.Digest(BusinessPartnerWorkspaceV1.Canonical(body)), purpose);

    private static async Task<FxRestoreSubject> Subject(Frame f, Workflow w, FxHead[] heads, Guid[] preparers, Guid[] basis, CancellationToken ct)
    {
        Require(w.Control.State == "SUSPENDED" && w.Timeline != null, "RESTORE_NOT_AVAILABLE", 409);
        var segments = w.Timeline!.Segments.Where(s => s.ToExclusive is null || s.ToExclusive > f.Ledger.BusinessDate).ToArray();
        Require(segments.Length > 0, "RESTORE_MEMBERS_MISSING", 422);
        var members = segments.Select(s => s.VersionId).Distinct().Order().ToArray();
        var makers = preparers.ToHashSet();
        var currentPolicy = Guid.Parse(heads.Single(h => h.Kind == "POLICY").ObjectKey);
        var policies = new List<FxExactRef>();
        var evidence = new SortedDictionary<Guid, FxExactRef>();
        foreach (var policyId in segments.Select(s => s.PolicyId).Append(currentPolicy).Distinct().Order())
        {
            var policy = await Policy(f, policyId, f.Ledger.BusinessDate, ct);
            policies.Add(Reference(policyId, policy.Revision, "FX_POLICY", policy));
            var basisIds = segments.Where(s => s.PolicyId == policyId).SelectMany(s => s.ProfessionalBasisIds)
                .Concat(policyId == currentPolicy ? basis : []).Distinct().ToArray();
            if (basisIds.Length == 0) continue;
            var rows = (await f.Store.Bases(policyId, ct)).Where(row => basisIds.Contains(row.Id)).ToArray();
            Require(rows.Length == basisIds.Length, "BASIS_UNPROVEN");
            foreach (var row in rows)
            {
                makers.Add(row.Preparer);
                evidence[row.Id] = Reference(row.Id, "1", "PROFESSIONAL_BASIS", row);
            }
        }
        var versions = new List<FxExactRef>();
        foreach (var member in members)
        {
            var version = await f.Store.Latest<FxVersion>(w.Root.Id, "RATE", member, ct) ?? throw Error("FX_HISTORY_UNPROVEN", 503);
            await Source(f, version.PolicyId, w.Root.SourceProviderKey, w.Root.QuoteCurrency, version.Content, ct);
            makers.Add(version.Maker);
            versions.Add(Reference(version.Id, version.Sequence, "RATE_VERSION", version));
        }
        return new(w.Root.Id, f.Ledger.BusinessDate, heads.Where(h => h.Kind != "RESTORE_REQUEST").ToArray(), segments,
            versions.ToArray(), makers.Order().ToArray(), basis, Reference(w.Control.Id, w.Control.Revision, "RATE_CONTROL", w.Control),
            Reference(w.Timeline.Id, w.Timeline.Revision, "RATE_TIMELINE", w.Timeline),
            Reference(w.Timeline.Id, w.Timeline.Revision, "RESTORE_MEMBERS", new { f.Scope, w.Root.Id, f.Ledger.BusinessDate, segments, versions }),
            policies.ToArray(), evidence.Values.ToArray());
    }

    public Task<object> Requests(Guid context, Guid? root, Guid? cursor, int limit, Func<CancellationToken, Task<Guid>> actor, CancellationToken ct) =>
        With(context, actor, async (f, t) =>
        {
            Require(Can(f.Actor, "restore-review") || Can(f.Actor, "restore-execute"), "FX_FORBIDDEN", 403);
            Require(limit is > 0 and <= 200, "INVALID_PAGE_SIZE", 400);
            var requests = await f.Store.ListFacts<FxRestoreRequest>("FX_RESTORE", root, t);
            var revision = await f.Store.Scope(t);
            var page = requests.Where(r => (Can(f.Actor, "restore-review") || r.State == "APPROVED") && (cursor == null || r.Id.CompareTo(cursor.Value) > 0))
                .OrderBy(r => r.Id).Take(limit + 1).ToArray();
            return new
            {
                rows = page.Take(limit)
                .Select(r => new
                {
                    r.Id,
                    state = RestoreState(r, revision, f.Ledger.BusinessDate),
                    originalState = r.State,
                    r.Revision,
                    r.RowVersion,
                    r.Subject.SeriesId,
                    r.DecisionId
                }),
                nextCursor = page.Length > limit ? (Guid?)page[limit - 1].Id : null,
                isExecutionPermit = false
            };
        }, ct);

    private static string RestoreState(FxRestoreRequest request, string? scopeRevision, DateOnly businessDate) =>
        request.State is ("APPROVED" or "PENDING_REVIEW") && (request.Subject.BusinessDate != businessDate
            || request.Subject.Heads.Single(h => h.Kind == "FX_SCOPE").Revision != scopeRevision) ? "STALE" : request.State;

    public Task<object> RequestContext(Guid context, Guid requestId, bool execute, Func<CancellationToken, Task<Guid>> actor, CancellationToken ct) =>
        With(context, actor, async (f, t) =>
        {
            Allow(f.Actor, execute ? "restore-execute" : "restore-review");
            var root = await f.Store.SeriesFor("FX_RESTORE", requestId, t);
            var request = (await f.Store.Latest<FxRestoreRequest>(root, "FX_RESTORE", requestId, t))!;
            var state = RestoreState(request, await f.Store.Scope(t), f.Ledger.BusinessDate);
            if (execute) Require(state != "STALE", "RESTORE_SUBJECT_STALE", 412);
            Require(!execute || request.State == "APPROVED", "RESTORE_APPROVAL_REQUIRED", 409);
            var w = await WorkflowFor(f, root, t);
            var policyId = Guid.Parse(request.Subject.Heads.Single(h => h.Kind == "POLICY").ObjectKey);
            var id = Guid.NewGuid();
            var heads = await Heads(f, policyId, id, w, null, false, request, t);
            var decision = request.DecisionId is Guid d ? await f.Store.Latest<FxRestoreDecision>(root, "RESTORE_DECISION", d, t) : null;
            return await Observation(f, id, new(execute ? "RESTORE_EXECUTE" : "RESTORE_REVIEW", policyId, root, null,
                f.Ledger.BusinessDate, heads, request.Subject, RequestId: requestId),
                new
                {
                    request.Id,
                    request.Revision,
                    request.RowVersion,
                    request.Subject,
                    state,
                    originalState = request.State,
                    request.Kind,
                    request.Scope,
                    request.CreatedAt,
                    request.RequestRef,
                    request.Requester,
                    request.Reviewer,
                    request.DecisionId,
                    request.DecisionBasis,
                    decision
                }, t);
        }, ct);

    public Task<object> Preview(Guid context, Guid root, FxCommand command, Func<CancellationToken, Task<Guid>> actor, CancellationToken ct) =>
        With(context, actor, async (f, t) =>
        {
            Allow(f.Actor, "release");
            command.RequireServerIdentity();
            var w = await WorkflowFor(f, root, t);
            var o = await f.Store.Observation(command.ObservationId, context, f.Actor.UserId, t);
            Require(o.Purpose == "CONTENT" && o.SeriesId == root && command.DecisionId == w.Proposal.DecisionId, "APPROVAL_STALE", 412);
            ValidateEnvelope(command, "preview");
            await Verify(f, o, w, command, null, t);
            RequireApproved(w, o.Heads, o.BusinessDate);
            await Qualify(f, o.PolicyId, "release", t);
            var before = w.Timeline?.Segments ?? [];
            var after = Replace(before, w.Version, w.Proposal, Guid.NewGuid());
            return await Observation(f, Guid.NewGuid(), o with { Purpose = "RELEASE", Before = before, After = after, DecisionId = command.DecisionId, ReleaseReason = command.Reason },
                new { before, after, command.Reason }, t);
        }, ct);
}
