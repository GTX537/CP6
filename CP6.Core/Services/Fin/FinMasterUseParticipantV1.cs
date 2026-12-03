using System.Data;
using System.Text;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.ErpIntegration;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using static CP6.Core.Services.Fin.GlAccountWorkflowStoreV1;

namespace CP6.Core.Services.Fin;

public sealed record FinMasterUseItemV1(string ItemKey, Guid RootId, FinancialSourceRefV1 ExpectedVersionRef,
    string Need, string? Direction = null, string? JurisdictionKey = null, string? TaxCategoryKey = null,
    Guid? SupplierBpId = null, Guid? BeneficiaryBpId = null, FinancialSourceRefV1? PartnerRef = null,
    string? SubLedgerType = null);

public sealed record FinMasterUseSubjectV1(FinanceScopeV1 Scope, string UseKey, string BusinessEffectKey,
    DateOnly BusinessDate, string Currency, string Purpose, FinMasterUseItemV1[] Items);

public sealed record FinMasterUsedItemV1(string ItemKey, Guid RootId, FinancialSourceRefV1 VersionRef,
    long ControlRevision, GlTimelineReferenceV1 Timeline, Guid ReleaseId, IFinanceMasterContentV1 Version,
    JsonElement DependencyProof);

public sealed record FinMasterReceiptV1(FinancialSourceRefV1 ReceiptRef, FinMasterUsedItemV1[] Items,
    bool Replayed = false)
{
    public bool IsPaymentAuthorization => false;
}

internal sealed record FinMasterRegistrationV1(Guid Id, string ConsumerOwner, string ServiceType, string Purpose,
    string JournalPrefix, string ResultContract, string? Subledger, long Revision, bool Enabled);

/// <summary>由实际消费者的 PostgreSQL 外层事务创建。所有方法均依附该事务，最终提交由业务 Owner 负责。</summary>
public sealed class FinMasterUseParticipantV1
{
    private readonly CP6Context db;
    private readonly NpgsqlTransaction transaction;
    private readonly FinMasterConsumerIntentsV1 consumerIntents;
    private readonly FinMasterRegistrationV1 registration;
    private readonly Guid ledger;
    private readonly Guid actor;
    private readonly string database;
    private readonly string xid;
    private readonly Func<FinMasterUseSubjectV1, CancellationToken, Task<FinMasterUsedItemV1[]>> resolve;
    private readonly Func<CancellationToken, Task> finalAuthority;
    private readonly Func<Guid, FinMasterUsedItemV1[], CancellationToken, Task> originalRead;
    public FinanceScopeV1 Scope { get; }
    internal Guid LedgerId => ledger;
    internal DateOnly BusinessDate { get; }

    internal FinMasterUseParticipantV1(CP6Context db, NpgsqlTransaction transaction, FinMasterConsumerIntentsV1 consumerIntents,
        FinMasterRegistrationV1 registration,
        Guid ledger, Guid actor, FinanceScopeV1 scope, DateOnly businessDate, string database, string xid,
        Func<FinMasterUseSubjectV1,CancellationToken,Task<FinMasterUsedItemV1[]>> resolve,
        Func<CancellationToken,Task> finalAuthority, Func<Guid,FinMasterUsedItemV1[],CancellationToken,Task> originalRead)
    {
        this.db = db;
        this.transaction = transaction;
        this.consumerIntents = consumerIntents;
        this.registration = registration;
        this.ledger = ledger;
        this.actor = actor;
        Scope = scope;
        BusinessDate = businessDate;
        this.database = database;
        this.xid = xid;
        this.resolve = resolve;
        this.finalAuthority = finalAuthority;
        this.originalRead = originalRead;
    }

    internal static NpgsqlTransaction Native(CP6Context context)
    {
        if (!context.Database.IsNpgsql() || context.Database.CurrentTransaction?.GetDbTransaction() is not NpgsqlTransaction tx
            || !ReferenceEquals(tx.Connection, context.Database.GetDbConnection()) || context.CurrentTenantId == Guid.Empty
            || tx.IsolationLevel is not (IsolationLevel.ReadCommitted or IsolationLevel.Serializable))
            throw Error("OWNER_PARTICIPANT_UNPROVEN", 503);
        return tx;
    }

    private void RequireNative()
    {
        if (!ReferenceEquals(Native(db), transaction) || db.CurrentTenantId != Scope.TenantId)
            throw Error("DIFFERENT_OUTER_TRANSACTION", 409);
    }

    private static bool Key(string? key) => key is { Length: > 0 and <= 200 } && !key.Any(char.IsControl);

    private string SubjectBody(FinMasterUseSubjectV1 subject)
    {
        RequireNative();
        if (subject.Scope != Scope || subject.Purpose != registration.Purpose || !Key(subject.UseKey)
            || !Key(subject.BusinessEffectKey) || subject.BusinessDate == default || subject.BusinessDate == DateOnly.MaxValue
            || subject.Currency is not { Length: 3 } || !subject.Currency.All(char.IsAsciiLetterUpper)
            || subject.Items is not { Length: >= 1 and <= 64 } || subject.Items.Any(item => item is null ||
                !Key(item.ItemKey) || item.Need != subject.Purpose || item.RootId == Guid.Empty ||
                item.ExpectedVersionRef is null || item.ExpectedVersionRef.Id != item.RootId)
            || subject.Items.DistinctBy(item => item.ItemKey, StringComparer.Ordinal).Count() != subject.Items.Length)
            throw Error("USE_INTENT_INVALID", 422);
        return Canonical(subject);
    }

    private static string Canonical<T>(T body) => Encoding.UTF8.GetString(CommercialCanonicalV1.Data(body));
    internal static string TypedDigest(string type, string canonical) => Digest(type + "\n" + canonical);

    private static FinancialSourceRefV1 Reference(string owner, Guid id, string purpose, string body) =>
        new(owner, id, "1", TypedDigest(purpose,body), purpose);

    /// <summary>真实消费方先暂存完整意图。只有当前连接的 xid 能取得后续 ReadInUow 证明。</summary>
    public async Task<FinancialSourceRefV1> StageIntentAsync(FinMasterUseSubjectV1 subject, CancellationToken ct)
    {
        var canonical = SubjectBody(subject);
        if (await Original(subject,canonical,ct) is { } saved) return saved.Intent;
        if (!registration.Enabled) throw Error("CONSUMER_REGISTRATION_UNPROVEN",422);
        var id = Guid.NewGuid();
        var body = Canonical(new { tenantId = Scope.TenantId, intentId = id, registration.ConsumerOwner,
            registration, uowId = xid, databaseBinding = database, actor, subject, subjectDigest = TypedDigest("UseIntentSubject",canonical),
            stagedAt = DateTimeOffset.UtcNow, Scope.Mode });
        if (!await consumerIntents.StageInUow(transaction, Scope.TenantId, ledger, actor, registration, id, subject, body, canonical, ct))
            return (await Original(subject,canonical,ct))?.Intent ?? throw Error("OPERATION_INPUT_CONFLICT");
        return Reference(registration.ConsumerOwner, id, "ConsumerIntentBody", body);
    }

    private async Task<string> ReadInUow(FinancialSourceRefV1 intent, string canonical, CancellationToken ct)
    {
        RequireNative();
        var row = await consumerIntents.ReadInUow(transaction, Scope.TenantId, ledger, actor, registration.Id, intent.Id, ct);
        if (row.Subject != canonical || Reference(registration.ConsumerOwner, intent.Id, "ConsumerIntentBody", row.Body) != intent)
            throw Error("INTENT_SUBJECT_MISMATCH",409);
        return row.Body;
    }

    public async Task<FinMasterReceiptV1> EnlistAsync(FinancialSourceRefV1 intent, FinMasterUseSubjectV1 subject,
        CancellationToken ct)
    {
        var canonical = SubjectBody(subject);
        if (await Original(subject,canonical,ct) is { } saved)
            return saved.Intent == intent ? saved.Receipt : throw Error("OPERATION_INPUT_CONFLICT");
        var row = await ReadInUow(intent, canonical, ct);
        var items = await resolve(subject, ct);
        var proof = Canonical(new { intentRef = intent, intent = JsonSerializer.Deserialize<JsonElement>(row), uowId = xid, databaseBinding = database,
            registration, visibility = "STAGED_IN_CURRENT_UOW", readAt = DateTimeOffset.UtcNow });
        var proofRef = Reference(registration.ConsumerOwner, Guid.NewGuid(), "ConsumerIntentProofBody", proof);
        var receipt = Canonical(new { schema = "FIN-MASTER-USE/1", receiptId = intent.Id, registration.ConsumerOwner,
            subject, intentRef = intent, intentProofRef = proofRef, items, heldProof = new { database, xid,
                scope = Scope, mode = "SHARED_UNTIL_OUTER_COMMIT" }, validatedAt = DateTimeOffset.UtcNow,
            isPaymentAuthorization = false });
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_gl_v1.use_proofs(tenant_id,ledger_id,id,proof_id,body) VALUES ({Scope.TenantId},{ledger},{intent.Id},{proofRef.Id},{proof});
            INSERT INTO cp6_fin_gl_v1.use_receipts(tenant_id,ledger_id,id,body) VALUES ({Scope.TenantId},{ledger},{intent.Id},{receipt})
            """, ct);
        foreach (var item in items)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_gl_v1.use_versions(tenant_id,ledger_id,id,item_key,root_id,version_id)
                VALUES ({Scope.TenantId},{ledger},{intent.Id},{item.ItemKey},{item.RootId},{Guid.Parse(item.VersionRef.Version)})
                """, ct);
        return new(Reference("FIN-MASTER", intent.Id, "UseReceiptBody", receipt), items);
    }

    /// <summary>以实际业务 Owner 当笔新写的原结果完成绑定。延迟外键在外层提交时逐意图检查。</summary>
    public async Task FinalizeAsync(FinancialSourceRefV1 intent, FinMasterUseSubjectV1 subject,
        FinancialSourceRefV1 receipt, Guid operation, Guid businessObject, CancellationToken ct)
    {
        var canonical = SubjectBody(subject);
        await ReadInUow(intent, canonical, ct);
        await finalAuthority(ct);
        var journalOwner = registration.JournalPrefix + ledger.ToString("N");
        var receiptJson = System.Text.Json.JsonSerializer.Serialize(new[] { receipt });
        var original = await db.Database.SqlQuery<string>($"""
            SELECT encode(sha256(j.result_bytes),'hex') AS "Value" FROM cp6_main_owner_v1.operations j
            JOIN cp6_fin_gl_v1.use_receipts r ON r.tenant_id=j.tenant_id AND r.ledger_id={ledger} AND r.id={intent.Id}
            WHERE j.tenant_id={Scope.TenantId} AND j.owner={journalOwner} AND j.operation_id={operation}
              AND j.actor_id={actor} AND j.contract={registration.ResultContract} AND j.state='COMMITTED'
              AND {businessObject}=ANY(j.object_ids) AND j.xmin=pg_current_xact_id()::xid
              AND (convert_from(j.result_bytes,'UTF8')::jsonb -> 'MasterUseReceipts') @> CAST({receiptJson} AS jsonb)
              AND r.uow=pg_current_xact_id() AND encode(sha256(convert_to('UseReceiptBody' || chr(10) || r.body,'UTF8')),'hex')={receipt.Digest}
            """).SingleOrDefaultAsync(ct);
        if (original is null || receipt.Id != intent.Id || receipt.Owner != "FIN-MASTER"
            || receipt.Purpose != "UseReceiptBody" || receipt.Version != "1")
            throw Error("CONSUMER_RESULT_UNPROVEN", 409);
        var result = Canonical(new { uowId = xid, subjectDigest = TypedDigest("UseIntentSubject",canonical), subject.BusinessEffectKey,
            consumerOriginal = new { journalOwner, operation, businessObject, digest = original }, intentRef = intent,
            masterUseReceiptRef = receipt, Scope.Mode });
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_gl_v1.use_results(tenant_id,ledger_id,id,journal_owner,operation_id,object_id,body)
            VALUES ({Scope.TenantId},{ledger},{intent.Id},{journalOwner},{operation},{businessObject},{result})
            """, ct);
    }

    private sealed record OriginalRow(Guid Id, Guid Operation, string Subject, string Intent, string Receipt);
    private sealed record OriginalUse(FinancialSourceRefV1 Intent, FinMasterReceiptV1 Receipt);

    /// <summary>只按原使用键与当前原件读权回放，已提交的旧意图无需在新事务重新暂存。</summary>
    public async Task<FinMasterReceiptV1?> ReadOriginalAsync(FinMasterUseSubjectV1 subject, CancellationToken ct)
        => (await Original(subject,SubjectBody(subject),ct))?.Receipt;

    internal Task RequireOriginalAccess(Guid operation,FinMasterUsedItemV1[] items,CancellationToken ct)
    {
        RequireNative();
        return originalRead(operation,items,ct);
    }

    private async Task<OriginalUse?> Original(FinMasterUseSubjectV1 subject, string canonical, CancellationToken ct)
    {
        var saved = await db.Database.SqlQuery<OriginalRow>($"""
            SELECT i.id AS "Id", f.operation_id AS "Operation", i.subject AS "Subject", i.body AS "Intent", r.body AS "Receipt"
            FROM cp6_fin_gl_v1.use_intents i JOIN cp6_fin_gl_v1.use_receipts r USING(tenant_id,ledger_id,id,uow)
            JOIN cp6_fin_gl_v1.use_results f USING(tenant_id,ledger_id,id,uow)
            WHERE i.tenant_id={Scope.TenantId} AND i.ledger_id={ledger} AND i.consumer_owner={registration.ConsumerOwner}
              AND i.actor_id={actor} AND i.use_key={subject.UseKey} AND i.uow<>pg_current_xact_id()
            """).SingleOrDefaultAsync(ct);
        if (saved is null) return null;
        using var document = System.Text.Json.JsonDocument.Parse(saved.Receipt);
        var items = Decode<FinMasterUsedItemV1[]>(document.RootElement.GetProperty("items").GetRawText());
        try { await RequireOriginalAccess(saved.Operation, items, ct); }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404) { return null; }
        if (canonical != saved.Subject) throw Error("OPERATION_INPUT_CONFLICT");
        return new(Reference(registration.ConsumerOwner,saved.Id,"ConsumerIntentBody",saved.Intent),
            new(Reference("FIN-MASTER", saved.Id, "UseReceiptBody", saved.Receipt), items, Replayed:true));
    }
}
