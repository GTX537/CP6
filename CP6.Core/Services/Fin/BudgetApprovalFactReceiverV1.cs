using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Oa;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Oa.ApprovalBusinessProfileV2;

namespace CP6.Core.Services.Fin;

public sealed class BudgetApprovalFactReceiverV1(CP6Context db, ScopeAuthorizationFenceV1 scope,
    IApprovalServiceAuthorityV2 authority, ApprovalDecisionSourceV2 source, IDataProtectionProvider protection)
{
    private readonly BudgetApprovalStoreV1 approval = new(db, scope.EnvironmentId);
    private Guid Environment => scope.EnvironmentId;
    private Guid Tenant => db.CurrentTenantId;
    private sealed record Registration(Guid Revision, bool Enabled, bool Receive, bool Query, string Mode);
    private sealed record Grant(Guid Revision, bool Enabled, bool Receive, bool Query);
    private sealed record Access(ApprovalServiceIdentityV2 Identity, Registration Registration);
    private sealed record Inbox(Guid Id, Guid Submission, byte[] Raw, string Hash, DateTimeOffset At);
    private sealed record Ack(int Status, string Body);
    private sealed record ChainCursor(Guid Tenant, Guid Environment, Guid Principal, Guid Stream, long After,
        long Maximum, long Last, DateTimeOffset Expires);
    private sealed record ChainContinuation(string Snapshot, long Last);

    private static ScopeAuthorizationExceptionV1 Error(string code, int status = 503) => new(code, status);
    private static string Json(object value) => Encoding.UTF8.GetString(ApprovalCanonicalV2.Bytes(value));
    public static byte[] ResponseBytes(object value) => ApprovalCanonicalV2.Bytes(value);

    private async Task<Access> Service(CancellationToken ct)
    {
        var identity = await authority.CurrentAsync(ct);
        if (identity.Environment != Environment || identity.Tenant != Tenant || identity.Principal == Guid.Empty
            || identity.Audience != "CP6.Services") throw Error("PRODUCER_NOT_ALLOWED", 403);
        var registration = await db.Database.SqlQuery<Registration>($"""
            SELECT revision AS "Revision",enabled AS "Enabled",can_receive AS "Receive",can_query AS "Query",evidence_mode AS "Mode"
            FROM cp6_budget_approval_fact_v1.registrations WHERE (environment_id,tenant_id,principal_id)=({Environment},{Tenant},{identity.Principal})
            """).SingleOrDefaultAsync(ct);
        if (registration is not { Enabled: true, Query: true } || registration.Mode != identity.EvidenceMode)
            throw Error("PRODUCER_NOT_ALLOWED", 403);
        return new(identity, registration);
    }

    private async Task<Grant> Subject(Access access, Guid submission, bool write, CancellationToken ct)
    {
        var grant = await db.Database.SqlQuery<Grant>($"""
            SELECT revision AS "Revision",enabled AS "Enabled",can_receive AS "Receive",can_query AS "Query"
            FROM cp6_budget_approval_fact_v1.subject_grants
            WHERE (environment_id,tenant_id,principal_id,submission_id)=({Environment},{Tenant},{access.Identity.Principal},{submission})
            """).SingleOrDefaultAsync(ct);
        if (grant is not { Enabled: true, Query: true }) throw Error("RESOURCE_NOT_FOUND", 404);
        if (write && (!grant.Receive || !access.Registration.Receive || !access.Identity.CanSubmit))
            throw Error("COMMAND_FORBIDDEN", 403);
        return grant;
    }

    private Task<Inbox?> Find(Guid eventId, CancellationToken ct) => db.Database.SqlQuery<Inbox>($"""
        SELECT id AS "Id",submission_id AS "Submission",raw AS "Raw",raw_hash AS "Hash",received_at AS "At"
        FROM cp6_budget_approval_fact_v1.inbox WHERE (environment_id,tenant_id,event_id)=({Environment},{Tenant},{eventId})
        """).SingleOrDefaultAsync(ct);

    private async Task Final(ScopeAuthorizationLeaseV1 lease, Access access, Guid submission, Grant grant, bool write, CancellationToken ct)
    {
        if (await Service(ct) != access || await Subject(access, submission, write, ct) != grant)
            throw Error("AUTHORITY_CHANGED", 403);
        await scope.ValidateAsync(lease, ct);
    }

    private Task<T> Run<T>(Func<ScopeAuthorizationLeaseV1, Access, Task<T>> execute, CancellationToken ct)
        => EngineeringIterationService.RetrySerialization(() => RunOnce(execute, ct), ct, retryDeadlock: true);

    private async Task<T> RunOnce<T>(Func<ScopeAuthorizationLeaseV1, Access, Task<T>> execute, CancellationToken ct)
    {
        if (!db.Database.IsNpgsql() || db.Database.CurrentTransaction != null || db.ChangeTracker.HasChanges()
            || System.Transactions.Transaction.Current != null) throw Error("OWNER_FACT_TRANSACTION_REQUIRED");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var lease = await scope.AcquireAsync(ct);
        var access = await Service(ct);
        var result = await execute(lease, access);
        await scope.ValidateAsync(lease, ct);
        try { await tx.CommitAsync(ct); }
        catch (Npgsql.PostgresException error) when (error.SqlState is "40001" or "40P01") { throw; }
        catch (Exception error) when (error is System.Data.Common.DbException or TimeoutException or IOException)
        { throw new ScopeAuthorizationExceptionV1("OUTCOME_UNKNOWN", 504, error); }
        return result;
    }

    private Task Lock(string resource, CancellationToken ct)
    {
        var key = $"budget.approval/{Environment:D}/{Tenant:D}/{resource}";
        return db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key},0))", ct);
    }

    private static ApprovalFactReceiveResultV2 Pending(ApprovalDecisionEnvelopeV2 e, Inbox inbox) => new(202, new
    {
        kind = "PENDING_VALIDATION", e.EventId, e.DecisionId, e.SubmissionId, e.PayloadDigest,
        inboxId = inbox.Id, receivedAt = inbox.At, queryRef = BudgetDecisionRoute + "/" + e.EventId.ToString("D"),
    });

    public Task<ApprovalFactReceiveResultV2> ReceiveAsync(byte[] raw, CancellationToken ct = default)
    {
        var parsed = ApprovalDecisionWireV2.Parse(raw);
        var e = parsed.Value;
        return Run<ApprovalFactReceiveResultV2>(async (lease, access) =>
        {
            if (e.Scope != new ApprovalScopeV2(Environment.ToString("D"), Tenant) || e.ConsumerOwner != BudgetOwner || !For(BudgetOwner).Accepts(e.Subject))
                throw Error("PRODUCER_NOT_ALLOWED", 403);
            var grant = await Subject(access, e.SubmissionId, false, ct);
            var frozen = await approval.Submission(e.SubmissionId, ct) ?? throw Error("RESOURCE_NOT_FOUND", 404);
            if (frozen.Mode != access.Identity.EvidenceMode) throw Error("PRODUCER_NOT_ALLOWED", 403);
            await Lock("inbox/" + e.EventId.ToString("D"), ct);
            var old = await Find(e.EventId, ct);
            if (old is not null && old.Submission != e.SubmissionId) await Subject(access, old.Submission, false, ct);
            if (old is not null && old.Submission == e.SubmissionId && old.Raw.AsSpan().SequenceEqual(raw))
            {
                await Final(lease, access, e.SubmissionId, grant, false, ct);
                return await Recorded(e.EventId, ct) ?? Pending(e, old);
            }
            grant = await Subject(access, e.SubmissionId, true, ct);
            if (old is not null)
            {
                await Conflict(e, raw, "EVENT_ID_PAYLOAD_CONFLICT", ct);
                await Final(lease, access, e.SubmissionId, grant, true, ct);
                return new(409, new { code = "EVENT_ID_PAYLOAD_CONFLICT" });
            }
            var inbox = new Inbox(Guid.NewGuid(), e.SubmissionId, raw, ApprovalCanonicalV2.Hash(raw), await approval.Now(ct));
            var audit = Json(new { scope = lease.Snapshot, access.Identity.Principal, registration = access.Registration.Revision,
                subjectGrant = grant.Revision, originalSubmissionHash = frozen.Digest, application = "NOT_APPLIED" });
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_budget_approval_fact_v1.inbox(environment_id,tenant_id,event_id,id,submission_id,principal_id,raw,raw_hash,audit_json,received_at)
                VALUES ({Environment},{Tenant},{e.EventId},{inbox.Id},{e.SubmissionId},{access.Identity.Principal},{raw},{inbox.Hash},{audit},{inbox.At})
                """, ct);
            await Final(lease, access, e.SubmissionId, grant, true, ct);
            return Pending(e, inbox);
        }, ct);
    }

    public Task<ApprovalFactReceiveResultV2> ReadAsync(Guid eventId, CancellationToken ct = default) =>
        Run<ApprovalFactReceiveResultV2>(async (lease, access) =>
        {
            var inbox = await Find(eventId, ct);
            if (inbox is null)
            {
                var intended = await db.Database.SqlQuery<Guid?>($"""
                    SELECT submission_id AS "Value" FROM cp6_approval_decision_v2.outbox
                    WHERE (environment_id,tenant_id,id,consumer_owner)=({Environment},{Tenant},{eventId},{BudgetOwner})
                    """).SingleOrDefaultAsync(ct) ?? throw Error("RESOURCE_NOT_FOUND", 404);
                var intendedGrant = await Subject(access, intended, false, ct);
                var intendedSubmission = await approval.Submission(intended, ct);
                if (intendedSubmission?.Mode != access.Identity.EvidenceMode) throw Error("RESOURCE_NOT_FOUND", 404);
                await Final(lease, access, intended, intendedGrant, false, ct);
                return new(200, new ApprovalFactNotObservedV2("NOT_OBSERVED", eventId, await approval.Now(ct),
                    BudgetDecisionRoute + "/" + eventId.ToString("D")));
            }
            var grant = await Subject(access, inbox.Submission, false, ct);
            var frozen = await approval.Submission(inbox.Submission, ct) ?? throw Error("RESOURCE_NOT_FOUND", 404);
            if (frozen.Mode != access.Identity.EvidenceMode) throw Error("RESOURCE_NOT_FOUND", 404);
            var parsed = ApprovalDecisionWireV2.Parse(inbox.Raw);
            var e = parsed.Value;
            var result = await Recorded(eventId, ct);
            if (result is null && grant.Receive && access.Registration.Receive && access.Identity.CanSubmit)
            {
                await BudgetApprovalGateV1.Lock(db, frozen.Ledger, frozen.Root, ct);
                await Lock("decision", ct);
                result = await Recorded(eventId, ct) ?? await Process(inbox, parsed, frozen, access, ct);
            }
            await Final(lease, access, inbox.Submission, grant, false, ct);
            return result ?? Pending(e, inbox);
        }, ct);

    private async Task<ApprovalFactReceiveResultV2> Process(Inbox inbox, ApprovalDecisionWireV2.Parsed parsed,
        BudgetApprovalStoreV1.Frozen frozen, Access access, CancellationToken ct)
    {
        var e = parsed.Value;
        var original = frozen.Original().Value;
        if (e.Subject != original.Subject || e.Policy != original.Policy || e.RoundId != original.RoundId || e.Engineering is not null)
            return await RecordConflict(inbox, e, "SUBJECT_PAYLOAD_CONFLICT", ct);
        if (e.Sequence != "1")
        {
            var gap = new ApprovalFactAckV2("PROCESSED", e.EventId, e.DecisionId, e.SubmissionId, e.PayloadDigest, inbox.Id,
                "GAP", inbox.At, "NOT_APPLIED", null, null, null, "SEQUENCE_GAP");
            return await SaveAck(e.EventId, 202, gap, ct);
        }
        var matches = await approval.ConflictingFacts(e, ct);
        foreach (var previous in matches.Where(x => x.Submission != inbox.Submission))
            await Subject(access, previous.Submission, false, ct);
        if (matches.Any(x => x.Decision != e.DecisionId || x.Instance != e.InstanceId || x.Submission != e.SubmissionId || x.Core != parsed.Core))
            return await RecordConflict(inbox, e, "DECISION_PAYLOAD_CONFLICT", ct);

        ApprovalDecisionSourceV2.Proof proof;
        try { proof = await source.Read(parsed, ct); }
        catch (ScopeAuthorizationExceptionV1 error) when (error.Status == 409)
        { return await RecordConflict(inbox, e, error.Message, ct); }
        catch (ScopeAuthorizationExceptionV1 error) when (error.Message == "DECISION_EVIDENCE_UNAVAILABLE")
        { return Pending(e, inbox); }
        if (proof.Mode != frozen.Mode) throw Error("PRODUCER_NOT_ALLOWED", 403);
        var pin = await db.Database.SqlQuery<string>($"""
            SELECT ack_json AS "Value" FROM cp6_approval_intake_v2.submissions
            WHERE (environment_id,tenant_id,id,owner)=({Environment},{Tenant},{frozen.Id},{BudgetOwner})
            """).SingleOrDefaultAsync(ct);
        if (pin is null) return Pending(e, inbox);
        var selection = JsonSerializer.Deserialize<ApprovalSubmissionAckV2>(pin, ApprovalBindingOwnerV2.Json);
        if (selection?.Subject != e.Subject || selection.Policy != e.Policy || selection.BindingRevisionId != e.BindingRevisionId
            || selection.BindingTimelineRevisionId != e.BindingTimelineRevisionId || selection.FlowDefVersionId != e.FlowDefVersionId)
            return await RecordConflict(inbox, e, "BUDGET_DECISION_BINDING_CONFLICT", ct);
        var policy = await approval.Policy(frozen.Ledger, original.Subject.SubjectKind, original.Policy, ct)
            ?? throw BudgetApprovalStoreV1.Unavailable();
        if (!BudgetApprovalEvidenceV1.ValidActor(original, policy.Value(), e, proof.Evidence))
            return await RecordConflict(inbox, e, "BLOCKED_EVIDENCE", ct);

        var stale = (await new BudgetDraftStoreV1(db, frozen.Ledger).FindVersion(frozen.VersionId, null, ct))?.Revision != frozen.Revision
            || e.Decision != "WITHDRAWN" && await approval.Withdrawal(frozen.Id, ct) is not null;
        var prior = matches.SingleOrDefault();
        var stream = prior?.Stream ?? Guid.NewGuid();
        if (prior is null) await approval.Record(proof.Original, stream, stale ? "STALE" : "RECORDED", proof.EvidenceHash, ct);
        var state = stale ? "STALE_RECEIPT" : prior is null ? "RECORDED" : "DUPLICATE";
        var ack = new ApprovalFactAckV2("PROCESSED", e.EventId, e.DecisionId, e.SubmissionId, e.PayloadDigest, inbox.Id,
            state, inbox.At, "NOT_APPLIED", null, stream, BudgetApplicationRoute + stream.ToString("D") + "/result", null);
        return await SaveAck(e.EventId, 200, ack, ct);
    }

    private Task Conflict(ApprovalDecisionEnvelopeV2 e, byte[] raw, string code, CancellationToken ct) => db.Database.ExecuteSqlInterpolatedAsync($"""
        INSERT INTO cp6_budget_approval_fact_v1.conflicts(environment_id,tenant_id,event_id,submission_id,raw,raw_hash,code)
        VALUES ({Environment},{Tenant},{e.EventId},{e.SubmissionId},{raw},{ApprovalCanonicalV2.Hash(raw)},{code}) ON CONFLICT DO NOTHING
        """, ct);

    private async Task<ApprovalFactReceiveResultV2> RecordConflict(Inbox inbox, ApprovalDecisionEnvelopeV2 e, string code, CancellationToken ct)
    {
        await Conflict(e, inbox.Raw, code, ct);
        var ack = new ApprovalFactAckV2("PROCESSED", e.EventId, e.DecisionId, e.SubmissionId, e.PayloadDigest, inbox.Id,
            "CONFLICT", inbox.At, "NOT_APPLIED", null, null, null, code);
        return await SaveAck(e.EventId, 200, ack, ct);
    }

    private async Task<ApprovalFactReceiveResultV2?> Recorded(Guid id, CancellationToken ct)
    {
        var ack = await db.Database.SqlQuery<Ack>($"""
            SELECT status AS "Status",body AS "Body" FROM cp6_budget_approval_fact_v1.acknowledgements
            WHERE (environment_id,tenant_id,event_id)=({Environment},{Tenant},{id})
            """).SingleOrDefaultAsync(ct);
        return ack is null ? null : new(ack.Status, JsonSerializer.Deserialize<JsonElement>(ack.Body));
    }

    private async Task<ApprovalFactReceiveResultV2> SaveAck(Guid id, int status, object body, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_budget_approval_fact_v1.acknowledgements(environment_id,tenant_id,event_id,status,body)
            VALUES ({Environment},{Tenant},{id},{status},{Json(body)})
            """, ct);
        return new(status, body);
    }

    public Task<object> ApplicationAsync(Guid stream, CancellationToken ct = default) => Run<object>(async (lease, access) =>
    {
        var fact = await approval.Stream(stream, ct) ?? throw Error("RESOURCE_NOT_FOUND", 404);
        var grant = await Subject(access, fact.Submission, false, ct);
        var latest = await approval.Latest(stream, ct);
        await Final(lease, access, fact.Submission, grant, false, ct);
        return latest is null ? new ApprovalApplicationNotAppliedV2("NOT_APPLIED", stream, await approval.Now(ct))
            : new ApprovalApplicationFoundV2(latest);
    }, ct);

    public Task<object> ChainAsync(Guid stream, string afterRevision, int limit, string? cursor, CancellationToken ct = default)
    {
        if (!long.TryParse(afterRevision, NumberStyles.None, CultureInfo.InvariantCulture, out var after)
            || after < 0 || afterRevision != after.ToString(CultureInfo.InvariantCulture) || limit is < 1 or > 100)
            throw Error("RECEIPT_CHAIN_INPUT_INVALID", 422);
        return Run<object>(async (lease, access) =>
        {
            var fact = await approval.Stream(stream, ct) ?? throw Error("RESOURCE_NOT_FOUND", 404);
            var grant = await Subject(access, fact.Submission, false, ct);
            var protectionKey = protection.CreateProtector("CP6.FIN.Budget.ApprovalReceiptChain.v1");
            var latest = await approval.Latest(stream, ct);
            var maximum = latest is null ? 0 : long.Parse(latest.ReceiptRevision, CultureInfo.InvariantCulture);
            var now = await approval.Now(ct);
            var position = new ChainCursor(Tenant, Environment, access.Identity.Principal, stream, after, maximum, after, now.AddMinutes(15));
            string snapshot;
            if (cursor is not null)
            {
                try
                {
                    var continuation = JsonSerializer.Deserialize<ChainContinuation>(protectionKey.Unprotect(cursor)) ?? throw new JsonException();
                    snapshot = continuation.Snapshot;
                    var supplied = JsonSerializer.Deserialize<ChainCursor>(protectionKey.Unprotect(snapshot)) ?? throw new JsonException();
                    supplied = supplied with { Last = continuation.Last };
                    if (supplied.Tenant != Tenant || supplied.Environment != Environment || supplied.Principal != access.Identity.Principal
                        || supplied.Stream != stream || supplied.After != after || supplied.Last < after || supplied.Last >= supplied.Maximum
                        || supplied.Maximum > maximum || supplied.Expires <= now) throw new JsonException();
                    position = supplied;
                }
                catch (Exception error) when (error is CryptographicException or JsonException or FormatException)
                { throw Error("CURSOR_EXPIRED", 409); }
            }
            else snapshot = protectionKey.Protect(JsonSerializer.Serialize(position));
            var items = (await approval.Receipts(stream, position.Last, limit, ct)).Where(item =>
                long.Parse(item.ReceiptRevision, CultureInfo.InvariantCulture) <= position.Maximum).ToArray();
            var last = items.Length == 0 ? position.Last : long.Parse(items[^1].ReceiptRevision, CultureInfo.InvariantCulture);
            var next = last < position.Maximum ? protectionKey.Protect(JsonSerializer.Serialize(new ChainContinuation(snapshot, last))) : null;
            var decision = fact.Original().Value;
            await Final(lease, access, fact.Submission, grant, false, ct);
            return new ApprovalReceiptChainPageV2("CHAIN", stream, fact.Instance, decision.Subject.BusinessRevision,
                ApprovalBusinessProfileV2.For(BudgetOwner).ApplicationUnit(decision.Subject),
                position.Maximum.ToString(CultureInfo.InvariantCulture), items, next, snapshot);
        }, ct);
    }
}
