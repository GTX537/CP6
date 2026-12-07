using CP6.Core.EFDbContext;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.GlSourceWireV1;

namespace CP6.Core.Services.Fin;

internal sealed record GlLedgerV1(Guid Id, string EnvironmentId, string LegalEntityKey, string LedgerKey,
    string Mode, string Currency, DateOnly BusinessDate)
{
    internal FinanceScopeV1 Scope(Guid tenant) => new(EnvironmentId, tenant, LegalEntityKey, LedgerKey, Mode);
}

internal sealed class GlSourceStoreV1(CP6Context db, IDataProtectionProvider protection)
{
    internal sealed record EventRow(Guid Id, string Producer, string EventType, long Generation,
        Guid PeriodId, DateOnly BusinessDate, byte[] Original);
    internal sealed record InboxRow(Guid ActorId, string Digest, byte[] Original);
    internal sealed record ReceiptRow(Guid Id, Guid EventId, Guid? CanonicalId, Guid TransportId);
    internal sealed record OriginalCommand(Guid EventId, string Route, byte[] Request, byte[] Result);
    internal sealed record SnapshotRow(byte[] Original, string Digest);
    private sealed record Preparation(Guid Actor, byte[] Result);

    private Guid Tenant => db.CurrentTenantId;
    private IDataProtector Protector(Guid ledger, string use) =>
        protection.CreateProtector("CP6.FIN.GL.v1", Tenant.ToString("D"), ledger.ToString("D"), use);
    internal byte[] Open(Guid ledger, string use, byte[] original) => Protector(ledger, use).Unprotect(original);
    private byte[] Seal(Guid ledger, string use, byte[] original) => Protector(ledger, use).Protect(original);

    internal Task<GlLedgerV1[]> Ledgers(Guid actor, string environment, CancellationToken ct) =>
        db.Database.SqlQuery<GlLedgerV1>($"""
            SELECT l.id AS "Id",l.environment_id AS "EnvironmentId",l.legal_entity_key AS "LegalEntityKey",
                   l.ledger_key AS "LedgerKey",l.mode AS "Mode",l.currency AS "Currency",l.business_date AS "BusinessDate"
            FROM cp6_fin_mfg_v1.ledgers l JOIN cp6_fin_mfg_v1.members m USING (tenant_id)
            WHERE l.tenant_id={Tenant} AND l.id=m.ledger_id AND m.subject_id={actor}
                AND l.environment_id={environment} AND l.mode='REAL' AND l.enabled AND m.enabled
            ORDER BY l.legal_entity_key,l.ledger_key
            """).ToArrayAsync(ct);

    internal async Task<GlLedgerV1?> Ledger(Guid actor, Guid ledger, string environment, CancellationToken ct) =>
        (await db.Database.SqlQuery<GlLedgerV1>($"""
            SELECT l.id AS "Id",l.environment_id AS "EnvironmentId",l.legal_entity_key AS "LegalEntityKey",
                   l.ledger_key AS "LedgerKey",l.mode AS "Mode",l.currency AS "Currency",l.business_date AS "BusinessDate"
            FROM cp6_fin_mfg_v1.ledgers l JOIN cp6_fin_mfg_v1.members m ON (m.tenant_id,m.ledger_id)=(l.tenant_id,l.id)
            WHERE l.tenant_id={Tenant} AND l.id={ledger} AND m.subject_id={actor}
                AND l.environment_id={environment} AND l.mode='REAL' AND l.enabled AND m.enabled
            FOR SHARE OF l,m
            """).ToArrayAsync(ct)).SingleOrDefault();

    internal async Task<GlLedgerV1?> Ledger(FinanceScopeV1 scope, CancellationToken ct) =>
        (await db.Database.SqlQuery<GlLedgerV1>($"""
            SELECT id AS "Id",environment_id AS "EnvironmentId",legal_entity_key AS "LegalEntityKey",
                   ledger_key AS "LedgerKey",mode AS "Mode",currency AS "Currency",business_date AS "BusinessDate"
            FROM cp6_fin_mfg_v1.ledgers
            WHERE tenant_id={Tenant} AND environment_id={scope.EnvironmentId} AND legal_entity_key={scope.LegalEntityKey}
                AND ledger_key={scope.LedgerKey} AND mode={scope.Mode} AND enabled
            FOR SHARE
            """).ToArrayAsync(ct)).SingleOrDefault();

    internal Task Lock(Guid ledger, string resource, object key, CancellationToken ct)
    {
        var slot = System.Text.Json.JsonSerializer.Serialize(new { Tenant, ledger, resource, key });
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended({slot},0))
            """, ct);
    }

    internal Task<InboxRow?> Inbox(Guid ledger, string owner, Guid transport, CancellationToken ct) =>
        db.Database.SqlQuery<InboxRow>($"""
            SELECT actor_id AS "ActorId",digest AS "Digest",original AS "Original"
            FROM cp6_fin_journal_v1.inbox WHERE (tenant_id,ledger_id,producer,transport_id)=({Tenant},{ledger},{owner},{transport})
            """).SingleOrDefaultAsync(ct);

    internal Task AddInbox(Guid ledger, GlSourceProducerV1 actor, GlSourceEnvelopeV1 envelope, byte[] original, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_journal_v1.inbox(tenant_id,ledger_id,producer,transport_id,actor_id,digest,original)
            VALUES ({Tenant},{ledger},{actor.Owner},{envelope.TransportEventId},{actor.PrincipalId},{Hash(original)},{Seal(ledger,"inbox",original)})
            """, ct);

    internal Task AddSourceConflict(Guid ledger, GlSourceProducerV1 producer, Guid transport, Guid? eventId,
        string code, byte[] original, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_journal_v1.source_conflicts(tenant_id,ledger_id,producer,transport_id,actor_id,event_id,digest,kind,original)
            VALUES ({Tenant},{ledger},{producer.Owner},{transport},{producer.PrincipalId},{eventId},{Hash(original)},
                {code},{Seal(ledger,"source-conflict",original)}) ON CONFLICT DO NOTHING
            """, ct);

    internal Task<ReceiptRow?> Receipt(Guid ledger, string owner, Guid transport, CancellationToken ct) =>
        db.Database.SqlQuery<ReceiptRow>($"""
            SELECT id AS "Id",event_id AS "EventId",canonical_id AS "CanonicalId",transport_id AS "TransportId"
            FROM cp6_fin_journal_v1.receipts WHERE (tenant_id,ledger_id,producer,transport_id)=({Tenant},{ledger},{owner},{transport})
            """).SingleOrDefaultAsync(ct);

    internal Task<ReceiptRow?> Canonical(Guid ledger, Guid eventId, CancellationToken ct) =>
        db.Database.SqlQuery<ReceiptRow>($"""
            SELECT id AS "Id",event_id AS "EventId",canonical_id AS "CanonicalId",transport_id AS "TransportId"
            FROM cp6_fin_journal_v1.receipts WHERE (tenant_id,ledger_id,event_id)=({Tenant},{ledger},{eventId}) AND canonical_id IS NULL
            """).SingleOrDefaultAsync(ct);

    internal Task<ReceiptRow?> SourceReceipt(Guid ledger, Guid receiptId, CancellationToken ct) =>
        db.Database.SqlQuery<ReceiptRow>($"""
            SELECT id AS "Id",event_id AS "EventId",canonical_id AS "CanonicalId",transport_id AS "TransportId"
            FROM cp6_fin_journal_v1.receipts WHERE (tenant_id,ledger_id,id)=({Tenant},{ledger},{receiptId})
            """).SingleOrDefaultAsync(ct);

    internal Task<ReceiptRow[]> SourceReceipts(Guid ledger, int limit, CancellationToken ct) =>
        db.Database.SqlQuery<ReceiptRow>($"""
            SELECT id AS "Id",event_id AS "EventId",canonical_id AS "CanonicalId",transport_id AS "TransportId"
            FROM cp6_fin_journal_v1.receipts WHERE (tenant_id,ledger_id)=({Tenant},{ledger}) AND canonical_id IS NULL
            ORDER BY recorded_at DESC,id LIMIT {limit}
            """).ToArrayAsync(ct);

    internal Task AddReceipt(Guid ledger, string owner, Guid transport, ReceiptRow receipt, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_journal_v1.receipts(tenant_id,ledger_id,id,producer,transport_id,event_id,canonical_id)
            VALUES ({Tenant},{ledger},{receipt.Id},{owner},{transport},{receipt.EventId},{receipt.CanonicalId})
            """, ct);

    internal Task EnqueueSourceRecorded(Guid ledger, ReceiptRow receipt, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_journal_v1.source_outbox(tenant_id,ledger_id,event_id,receipt_id,kind)
            VALUES ({Tenant},{ledger},{receipt.EventId},{receipt.Id},'GL_SOURCE_RECORDED')
            """, ct);

    internal Task<EventRow?> ExactSource(Guid ledger, GlSourceEnvelopeV1 envelope, CancellationToken ct) =>
        db.Database.SqlQuery<EventRow>($"""
            SELECT id AS "Id",producer AS "Producer",event_type AS "EventType",generation AS "Generation",
                   business_date AS "BusinessDate",period_id AS "PeriodId",original AS "Original"
            FROM cp6_fin_journal_v1.events WHERE
                (tenant_id,ledger_id,producer,fact_id,line_id,event_type,source_version,policy_digest)=
                ({Tenant},{ledger},{envelope.ProducerOwner},{envelope.SourceFactId},{envelope.SourceLineId},
                 {envelope.EventType},{envelope.SourceVersion},{Hash(Bytes(envelope.PolicyRef))})
            """).SingleOrDefaultAsync(ct);

    internal Task<EventRow?> LatestSource(Guid ledger, GlSourceEnvelopeV1 envelope, CancellationToken ct) =>
        db.Database.SqlQuery<EventRow>($"""
            SELECT id AS "Id",producer AS "Producer",event_type AS "EventType",generation AS "Generation",
                   business_date AS "BusinessDate",period_id AS "PeriodId",original AS "Original"
            FROM cp6_fin_journal_v1.events WHERE (tenant_id,ledger_id,producer,fact_id,line_id,event_type)=
                ({Tenant},{ledger},{envelope.ProducerOwner},{envelope.SourceFactId},{envelope.SourceLineId},{envelope.EventType})
            ORDER BY generation DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);

    internal Task<EventRow?> Event(Guid ledger, Guid id, CancellationToken ct) =>
        db.Database.SqlQuery<EventRow>($"""
            SELECT id AS "Id",producer AS "Producer",event_type AS "EventType",generation AS "Generation",
                   business_date AS "BusinessDate",period_id AS "PeriodId",original AS "Original"
            FROM cp6_fin_journal_v1.events WHERE (tenant_id,ledger_id,id)=({Tenant},{ledger},{id})
            """).SingleOrDefaultAsync(ct);

    internal Task AddEvent(Guid ledger, EventRow row, Guid? predecessor, string fact, string sourceLine, string version,
        string policyDigest, byte[] original, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_journal_v1.events(tenant_id,ledger_id,id,producer,fact_id,line_id,event_type,source_version,
                policy_digest,generation,predecessor_id,original,period_id,business_date)
            VALUES ({Tenant},{ledger},{row.Id},{row.Producer},{fact},{sourceLine},{row.EventType},{version},{policyDigest},
                {row.Generation},{predecessor},{Seal(ledger,"event",original)},{row.PeriodId},{row.BusinessDate})
            """, ct);

    internal Task AddPlan(Guid ledger, GlEventPlanV1 plan, CancellationToken ct)
    {
        var bytes = Bytes(plan);
        var state = plan.State == "NO_ACCOUNTING_EFFECT" ? plan.State : plan.Readiness;
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_journal_v1.plans(tenant_id,ledger_id,event_id,revision,original,digest,state)
            VALUES ({Tenant},{ledger},{plan.EventId},{plan.Revision},{Seal(ledger,"plan",bytes)},{Hash(bytes)},{state})
            """, ct);
    }

    internal async Task<GlEventPlanV1?> Plan(Guid ledger, Guid eventId, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<SnapshotRow>($"""
            SELECT original AS "Original",digest AS "Digest" FROM cp6_fin_journal_v1.plans
            WHERE (tenant_id,ledger_id,event_id)=({Tenant},{ledger},{eventId}) ORDER BY revision DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);
        return row is null ? null : ReadSnapshot<GlEventPlanV1>(ledger, "plan", row);
    }

    internal Task AddLeg(Guid ledger, Guid eventId, GlPlanLegV1 leg, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_journal_v1.legs(tenant_id,ledger_id,event_id,leg_key,journal_id)
            VALUES ({Tenant},{ledger},{eventId},{leg.LegKey},{leg.JournalId})
            """, ct);

    internal Task AddNoEffectReceipt(Guid ledger, GlEventPlanV1 plan, GlPlanLegV1 leg, CancellationToken ct)
    {
        var original = Bytes(new { plan.Scope, plan.EventId, plan.Revision, plan.SourceRef, plan.PolicyRef,
            leg.NoEffectReceiptId, leg.LegKey, leg.RuleRef, leg.Amount, leg.DecisionRef, leg.EvidenceRefs, leg.NotApplicableReason });
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_journal_v1.no_effect_receipts(tenant_id,ledger_id,id,event_id,leg_key,plan_revision,original,digest)
            VALUES ({Tenant},{ledger},{leg.NoEffectReceiptId},{plan.EventId},{leg.LegKey},{plan.Revision},
                {Seal(ledger,"no-effect",original)},{Hash(original)})
            """, ct);
    }

    internal Task AddRevision(Guid ledger, Guid eventId, Guid journalId, long revision, long planRevision,
        object snapshot, CancellationToken ct)
    {
        var bytes = Bytes(snapshot);
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_journal_v1.journal_revisions(tenant_id,ledger_id,event_id,journal_id,revision,plan_revision,original,digest)
            VALUES ({Tenant},{ledger},{eventId},{journalId},{revision},{planRevision},{Seal(ledger,"revision",bytes)},{Hash(bytes)})
            """, ct);
    }

    internal Task AddAllocation(Guid ledger, Guid journalId, long revision, string line, GlSourceAllocationV1 allocation, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_journal_v1.allocations(tenant_id,ledger_id,journal_id,revision,line_key,allocation_key,original)
            VALUES ({Tenant},{ledger},{journalId},{revision},{line},{allocation.AllocationKey},{Seal(ledger,"allocation",Bytes(allocation))})
            """, ct);

    internal Task<Guid?> JournalEvent(Guid ledger, Guid journalId, CancellationToken ct) =>
        db.Database.SqlQuery<Guid?>($"""
            SELECT event_id AS "Value" FROM cp6_fin_journal_v1.legs
            WHERE (tenant_id,ledger_id,journal_id)=({Tenant},{ledger},{journalId})
            """).SingleOrDefaultAsync(ct);

    internal Task<Guid[]> ManualJournals(Guid ledger, int limit, CancellationToken ct) =>
        db.Database.SqlQuery<Guid>($"""
            SELECT l.journal_id AS "Value" FROM cp6_fin_journal_v1.legs l JOIN cp6_fin_journal_v1.events e
                ON (l.tenant_id,l.ledger_id,l.event_id)=(e.tenant_id,e.ledger_id,e.id)
            WHERE (l.tenant_id,l.ledger_id)=({Tenant},{ledger}) AND e.event_type='MANUAL'
            ORDER BY e.created_at DESC,l.journal_id LIMIT {limit}
            """).ToArrayAsync(ct);

    internal async Task<GlStoredDraftV1?> Draft(Guid ledger, Guid journalId, long? revision, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<SnapshotRow>($"""
            SELECT original AS "Original",digest AS "Digest" FROM cp6_fin_journal_v1.journal_revisions
            WHERE (tenant_id,ledger_id,journal_id)=({Tenant},{ledger},{journalId}) AND revision=coalesce({revision}::bigint,revision)
            ORDER BY revision DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);
        return row is null ? null : ReadSnapshot<GlStoredDraftV1>(ledger, "revision", row);
    }

    internal Task<long> JournalHead(Guid ledger, Guid journal, CancellationToken ct) => db.Database.SqlQuery<long>($"""
        SELECT coalesce(max(revision),0) AS "Value" FROM cp6_fin_journal_v1.journal_revisions
        WHERE (tenant_id,ledger_id,journal_id)=({Tenant},{ledger},{journal})
        """).SingleAsync(ct);

    internal async Task<Guid> PreparedBy(Guid ledger, Guid eventId, long revision, CancellationToken ct)
    {
        var route = $"POST/events/{eventId:D}/prepare";
        var commands = await db.Database.SqlQuery<Preparation>($"""
            SELECT actor_id AS "Actor",result AS "Result" FROM cp6_fin_journal_v1.commands
            WHERE (tenant_id,ledger_id,event_id,route)=({Tenant},{ledger},{eventId},{route})
            """).ToArrayAsync(ct);
        var matches = commands.Where(command => Read<GlCommandResultV1>(Open(ledger, "result", command.Result)) is
            { Kind: "COMPLETED" } result && result.Revision == revision && result.EventId == eventId).ToArray();
        return matches is [{ Actor: var actor }] && actor != Guid.Empty ? actor : throw Error("GL_APPROVAL_EVIDENCE_UNAVAILABLE", 503);
    }

    internal async Task<byte[]> RevisionBytes(Guid ledger, Guid journal, long revision, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<SnapshotRow>($"""
            SELECT original AS "Original",digest AS "Digest" FROM cp6_fin_journal_v1.journal_revisions
            WHERE (tenant_id,ledger_id,journal_id,revision)=({Tenant},{ledger},{journal},{revision})
              AND cp6_gl_approval_v1.is_committed(xmin)
            """).SingleOrDefaultAsync(ct) ?? throw Hidden();
        var bytes = Open(ledger, "revision", row.Original);
        return Hash(bytes) == row.Digest ? bytes : throw Error("GL_ORIGINAL_UNAVAILABLE", 503);
    }

    internal Task<bool> HasPosted(Guid ledger, Guid eventId, CancellationToken ct) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT FROM cp6_fin_journal_v1.legs l JOIN cp6_fin_journal_v1.posted_legs p USING (tenant_id,ledger_id,journal_id)
                WHERE (l.tenant_id,l.ledger_id,l.event_id)=({Tenant},{ledger},{eventId})
            ) AS "Value"
            """).SingleAsync(ct);

    internal Task<OriginalCommand?> Command(Guid ledger, Guid actor, Guid command, CancellationToken ct) =>
        db.Database.SqlQuery<OriginalCommand>($"""
            SELECT event_id AS "EventId",route AS "Route",request AS "Request",result AS "Result"
            FROM cp6_fin_journal_v1.commands WHERE (tenant_id,ledger_id,actor_id,command_id)=({Tenant},{ledger},{actor},{command})
            """).SingleOrDefaultAsync(ct);

    internal Task AddCommand(Guid ledger, Guid actor, string route, byte[] request, GlCommandResultV1 result, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_journal_v1.commands(tenant_id,ledger_id,actor_id,command_id,event_id,route,request,result)
            VALUES ({Tenant},{ledger},{actor},{result.CommandId},{result.EventId},{route},
                {Seal(ledger,"command",request)},{Seal(ledger,"result",Bytes(result))})
            """, ct);

    private T ReadSnapshot<T>(Guid ledger, string use, SnapshotRow row) where T : class
    {
        var bytes = Open(ledger, use, row.Original);
        if (Hash(bytes) != row.Digest) throw new InvalidOperationException("GL 持久原件摘要不匹配。");
        return Read<T>(bytes);
    }
}
