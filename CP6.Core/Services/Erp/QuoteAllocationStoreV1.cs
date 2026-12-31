using System.Data;
using System.Text.Json.Serialization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Plm;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;
using Journal = CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Erp;

// 外层先取得 IAM、命令及来源门。这里仅参加同连接事务，按报价根串行重放完整历史。
internal sealed partial class QuoteAllocationStoreV1(CP6Context db, Guid environment, string mode,
    IDataProtectionProvider protection)
{
    private const string Owner = "Main.Erp.QuoteAllocation.v1";
    private const string Contract = "QTN-ALLOCATION/1";
    private Guid Tenant => db.CurrentTenantId;
    private readonly FormalQuoteStoreV1 formal = new(db, environment, mode, protection);
    private readonly QuoteIssueStoreV1 vault = new(db, environment, mode, protection);
    private static OrderPriceCorrectionException Broken() => Invalid("QUOTE_ALLOCATION_EVIDENCE_UNAVAILABLE", 503);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record Entry(Guid Tenant, Guid Environment, Guid Root, long Sequence, string? Previous,
        Guid Actor, Guid Id, QuoteOrderIntentV1? Intent, QuoteOrderPreviewV1? Preview, QuoteOrderClaimV1? Claim,
        QuoteReleaseHistoryV1? Release,
        // 乙一原件没有该属性。空值不进入序列化，保留原封套、摘要及前项链。
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] QuoteOrderAbsenceV1? Cancellation = null);

    private sealed record Source(QuoteSealedV1 Seal, QuoteAcceptanceReceiptV1 Acceptance, QuoteAcceptanceFactV1[] Facts);
    private sealed class Ledger(Guid root)
    {
        internal long Sequence;
        internal string? Previous;
        internal readonly Dictionary<long, Source> Versions = [];
        internal readonly Dictionary<Guid, QuoteIntentRevisionV1> Intents = [];
        internal readonly Dictionary<Guid, QuoteOrderPreviewV1> Plans = [];
        internal readonly Dictionary<Guid, QuoteOrderClaimV1> Claims = [];
        internal readonly List<QuoteReleaseHistoryV1> Releases = [];
        internal readonly Dictionary<Guid, QuoteAllocationV1> Allocations = [];
        internal readonly Projection Rows = new();
        internal QuoteAllocationSetV1 Set => new(root, 1L + Allocations.Count + Releases.Count,
            Allocations.Values.OrderBy(a => a.AllocationId).ToArray());
        internal QuoteOrderBookV1 Book => new(Set, [.. Intents.Values], [.. Plans.Values], [.. Claims.Values], [.. Releases]);
    }

    internal async Task<QuoteOrderBookV1?> Read(Guid root, CancellationToken ct)
    {
        var ledger = await Load(root, ct);
        return ledger.Sequence == 0 ? null : ledger.Book;
    }

    // 仅给这次 Q23/Q24 的同一实例留一份重放结果。重新确认根锁、未暂写、全投影和原件数，
    // 不能把保存点回退前或其他事务的视图带进本次采用。
    private (Guid Transaction, Guid Root, Ledger Ledger, string Digest)? protectedPlan;

    internal async Task<QuoteOrderBookV1> ReadForPlan(Guid root, CancellationToken ct)
    {
        var ledger = await Load(root, ct);
        if (ledger.Sequence == 0) throw Broken();
        var book = ledger.Book;
        protectedPlan = (db.Database.CurrentTransaction!.TransactionId, root, ledger, Digest(book));
        return book;
    }

    private async Task<Ledger> HeldPlan(Guid root, CancellationToken ct)
    {
        if (protectedPlan is not { } saved || saved.Root != root ||
            db.Database.CurrentTransaction?.TransactionId != saved.Transaction) throw Broken();
        await formal.Hold("root", root, ct);
        await EngineeringQuoteStoreV1.RequireCommitted(db, ct);
        if (Digest(saved.Ledger.Book) != saved.Digest || await db.Database.SqlQuery<long>($"""
            SELECT count(*) AS "Value" FROM cp6_main_owner_v1.operations
            WHERE tenant_id={Tenant} AND owner={Owner} AND object_ids[1]={root}
            """).SingleAsync(ct) != saved.Ledger.Sequence) throw Broken();
        await VerifyRows(root, saved.Ledger.Rows, ct);
        return saved.Ledger;
    }

    internal async Task<QuoteOrderBookV1> SalesBook(Guid root, CancellationToken ct) =>
        (await HeldPlan(root, ct)).Book;

    private sealed record PlanOriginal(Guid Operation, byte[] Input);

    // 缺号和他人计划同样只扫本人的受保护原件。逐条开封，不按行往返，不提前取得报价根。
    internal async Task<bool> OwnsPreview(Guid actor, Guid root, long version, Guid intent, Guid id, CancellationToken ct)
        => await FindPreview(actor, root, version, intent, id, ct) != null;

    internal async Task<QuoteOrderPreviewV1?> FindPreview(Guid actor, Guid root, long version, Guid intent, Guid id, CancellationToken ct)
    {
        await EngineeringQuoteStoreV1.RequireCommitted(db, ct);
        var rows = db.Database.SqlQuery<PlanOriginal>($"""
            SELECT operation_id AS "Operation",input_bytes AS "Input" FROM cp6_main_owner_v1.operations
            WHERE tenant_id={Tenant} AND owner={Owner} AND actor_id={actor} AND contract={Contract}
              AND object_ids[1]={root} AND object_ids[2]={environment} AND state='COMMITTED'
            """);
        Guid? match = null;
        await foreach (var row in rows.AsAsyncEnumerable().WithCancellation(ct))
        {
            var item = vault.Open<Entry>($"allocation/{row.Operation:D}", row.Input);
            if (item.Preview?.PlanId != id) continue;
            match = row.Operation;
            break;
        }
        if (match == null) return null;
        var original = await Original(root, match.Value, false, ct);
        return original.Preview is { Sales.Subject: { } subject } plan && plan.PlanId == id &&
            original.Actor == actor && subject.Actor == actor && subject.Tenant == Tenant &&
            subject.Environment == environment && subject.QuoteId == root && subject.VersionNo == version &&
            subject.IntentId == intent && plan.IntentId == intent &&
            await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_quote_v1.order_previews
                  WHERE tenant_id={Tenant} AND quote_id={root} AND intent_id={intent}
                    AND plan_id={id} AND plan_digest={Digest(plan)}) AS "Value"
                """).SingleAsync(ct) ? plan : null;
    }

    internal Task<QuoteOrderBookV1> Prepare(Guid actor, QuoteOrderIntentV1 intent, CancellationToken ct) =>
        Append(actor, intent.QuoteId, intent, null, null, ct);

    internal Task<QuoteOrderBookV1> SavePreview(Guid actor, Guid root, QuoteOrderPreviewV1 preview, CancellationToken ct,
        Integration.OperationsAccessV1? access = null) =>
        Append(actor, root, null, preview, null, ct, access);

    internal Task<QuoteOrderBookV1> AppendAllocation(Guid actor, Guid root, QuoteOrderClaimV1 claim, CancellationToken ct) =>
        Append(actor, root, null, null, claim, ct);

    // 账本必须在第一笔暂写前重放。只有同次 I10 返回的完整原件可以通过下方的采用检查。
    internal async Task<(QuoteOrderBookV1 Book, SalesOrderDraftOwnerV1.QuoteDraftReceipt Sale, BpUseReceipt Use)>
        AdoptSale(FormalQuoteOwnerV1.SalesAdmission gate, SalesOrderDraftOwnerV1 sales, BpUseParticipant partner,
            CancellationToken ct)
    {
        if (!ReferenceEquals(gate.Store, this) || !gate.Matches(db, gate.Transaction) || !gate.Adopting ||
            gate.Prior == null || gate.Proof?.SameBasis(gate.Prior.Sales) != true) throw Broken();
        var subject = gate.Subject;
        var root = subject.QuoteId;
        var ledger = await HeldPlan(root, ct);
        if (!ledger.Plans.TryGetValue(gate.Prior.PlanId, out var plan) || Digest(plan) != Digest(gate.Prior) ||
            Digest(ledger.Intents[subject.IntentId]) != Digest(gate.Intent)) throw Broken();
        await RequireCurrent(ValidatePlan(ledger, plan), gate.Expected, ct);
        var sale = await sales.EnlistQuote(db, gate.Transaction, gate, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), ct);
        var use = await partner.RecordQuoteSale(gate, sale, ct);
        var entry = new Entry(Tenant, environment, root, ledger.Sequence + 1, ledger.Previous, subject.Actor,
            Guid.NewGuid(), null, null, sale.Claim, null);
        var book = await Persist(ledger, entry, ct, sale);
        gate.Access.AtCommit(async last =>
        {
            if (Digest(await Original(root, entry.Id, true, last)) != ledger.Previous) throw Broken();
            await VerifyRows(root, ledger.Rows, last);
            await RequireCurrent(ledger.Versions[subject.VersionNo], gate.Expected, last);
        });
        return (book, sale, use);
    }

    private QuoteIntentSubjectV1 Subject(QuoteIntentRevisionV1 prior) => new(Tenant, environment,
        prior.Intent.QuoteId, prior.Intent.IntentId, prior.Revision, Digest(prior.Intent));

    private static bool ProvesAbsence(QuoteOrderAbsenceV1? proof, QuoteIntentSubjectV1 subject) =>
        proof is { State: "ABSENT", Owner: SalesOrderDraftOwnerV1.Owner } && proof.Subject == subject &&
        proof.ProofId != Guid.Empty && Code(proof.Version) && Hash(proof.Digest);

    internal async Task<QuoteIntentRevisionV1> Cancel(Guid actor, QuoteIntentRevisionV1 prior,
        IQuoteOrderAbsenceV1? provider, Integration.OperationsAccessV1 access, CancellationToken ct)
    {
        var root = prior.Intent.QuoteId;
        var ledger = await Load(root, ct);
        if (!ledger.Intents.TryGetValue(prior.Intent.IntentId, out var current) ||
            current.State != "PREPARED" || Digest(current) != Digest(prior)) throw Invalid("QUOTE_STALE", 412);
        var subject = Subject(current);
        if (provider == null) throw Invalid("QUOTE_ORDER_ABSENCE_UNPROVEN", 503);
        if (provider is SalesOrderDraftOwnerV1 sales) sales.BindAbsence(db, subject, access);
        var proof = await provider.Hold(db, subject, ct);
        if (!ProvesAbsence(proof, subject)) throw Invalid("QUOTE_ORDER_ABSENCE_UNPROVEN", 503);
        var entry = new Entry(Tenant, environment, root, ledger.Sequence + 1, ledger.Previous,
            actor, Guid.NewGuid(), null, null, null, null, proof);
        await Persist(ledger, entry, ct);
        access.AtCommit(async last =>
        {
            if (await provider.Hold(db, subject, last) != proof) throw Invalid("QUOTE_ORDER_ABSENCE_UNPROVEN", 503);
            if (Digest(await Original(root, entry.Id, true, last)) != ledger.Previous) throw Broken();
            await VerifyRows(root, ledger.Rows, last);
        });
        return ledger.Intents[subject.IntentId];
    }

    private async Task<Ledger> Load(Guid root, CancellationToken ct)
    {
        if (Tenant == Guid.Empty || environment == Guid.Empty || root == Guid.Empty ||
            db.Database.CurrentTransaction?.GetDbTransaction() is not NpgsqlTransaction tx ||
            !ReferenceEquals(tx.Connection, db.Database.GetDbConnection()) ||
            tx.IsolationLevel is not (IsolationLevel.ReadCommitted or IsolationLevel.Serializable))
            throw Invalid("MAIN_OWNER_TRANSACTION_REQUIRED", 503);
        await formal.Hold("root", root, ct);
        return await LoadHistory(root, ct);
    }

    internal async Task<QuoteOrderBookV1> ReadHistory(Guid root, CancellationToken ct) =>
        (await LoadHistory(root, ct)).Book;

    private async Task<Ledger> LoadHistory(Guid root, CancellationToken ct)
    {
        // 仅比较 xmin 会漏掉子事务。保存点释放后也必须等外层提交。
        await EngineeringQuoteStoreV1.RequireCommitted(db, ct);
        var ledger = new Ledger(root);
        var ids = await db.Database.SqlQuery<Guid>($"""
            SELECT operation_id AS "Value" FROM cp6_main_owner_v1.operations
            WHERE tenant_id={Tenant} AND owner={Owner} AND object_ids[1]={root}
            ORDER BY (audit_json->>'Sequence')::bigint
            """).ToArrayAsync(ct);
        foreach (var id in ids)
        {
            var entry = await Original(root, id, false, ct);
            await Apply(ledger, entry, false, ct);
        }
        // 即使共同原件数为零也要核对七张表，防止残存索引被当成从未建账。
        await VerifyRows(root, ledger.Rows, ct);
        return ledger;
    }

    private async Task<Entry> Original(Guid root, Guid id, bool own, CancellationToken ct)
    {
        var journal = new Journal(db);
        var row = own ? await journal.Read(Owner, id, ct) : await journal.ReadCommitted(Owner, id, ct);
        if (row?.Input == null || row.State != "COMMITTED" || row.Contract != Contract ||
            row.Digest != Journal.Digest(row.Input) || !row.Objects.SequenceEqual(new[] { root, environment })) throw Broken();
        var entry = vault.Open<Entry>($"allocation/{id:D}", row.Input);
        if (entry.Id != id || entry.Root != root || entry.Tenant != Tenant || entry.Environment != environment ||
            entry.Actor != row.Actor || !row.Result.AsSpan().SequenceEqual(Journal.Encode(Digest(entry))) ||
            !await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_main_owner_v1.operations WHERE tenant_id={Tenant} AND owner={Owner}
                  AND operation_id={id} AND audit_json=jsonb_build_object('Sequence',{entry.Sequence})) AS "Value"
                """).SingleAsync(ct)) throw Broken();
        return entry;
    }

    private async Task<QuoteOrderBookV1> Append(Guid actor, Guid root, QuoteOrderIntentV1? intent,
        QuoteOrderPreviewV1? preview, QuoteOrderClaimV1? claim, CancellationToken ct,
        Integration.OperationsAccessV1? access = null)
    {
        var ledger = preview != null && protectedPlan.HasValue ? await HeldPlan(root, ct) : await Load(root, ct);
        var entry = new Entry(Tenant, environment, root, ledger.Sequence + 1, ledger.Previous, actor, Guid.NewGuid(),
            intent, preview, claim, null);
        var book = await Persist(ledger, entry, ct);
        if (access != null)
            access.AtCommit(async last =>
            {
                if (Digest(await Original(root, entry.Id, true, last)) != ledger.Previous) throw Broken();
                await VerifyRows(root, ledger.Rows, last);
            });
        return book;
    }

    private async Task<QuoteOrderBookV1> Persist(Ledger ledger, Entry entry, CancellationToken ct,
        SalesOrderDraftOwnerV1.QuoteDraftReceipt? sale = null, QuoteOrderCorrectionEvidenceV1? correction = null)
    {
        var root = entry.Root;
        var rows = await Apply(ledger, entry, true, ct, sale, correction);
        var bytes = vault.Seal($"allocation/{entry.Id:D}", entry);
        await new Journal(db).Store(Owner, Contract, entry.Id, entry.Actor, bytes, Digest(entry), [root, environment],
            new { entry.Sequence }, ct);
        await InsertRows(rows, ct);
        // 暂写只在这一处用于最终核写，不能作为下一条命令的依据。
        if (Digest(await Original(root, entry.Id, true, ct)) != ledger.Previous) throw Broken();
        await VerifyRows(root, ledger.Rows, ct);
        return ledger.Book;
    }

    private async Task<Source> ReadSource(QuoteOrderIntentV1 intent, CancellationToken ct)
    {
        var root = intent.QuoteId;
        var number = intent.VersionNo;
        var store = new QuoteAcceptanceStoreV1(db, environment, vault);
        var subject = await db.Database.SqlQuery<byte[]>($"""
            SELECT original AS "Value" FROM cp6_quote_v1.seals
            WHERE tenant_id={Tenant} AND quote_id={root} AND version_no={number}
            """).SingleOrDefaultAsync(ct) ?? throw Broken();
        var exact = vault.Open<QuoteSealSubjectV1>($"subject/{root:D}/{number}", subject);
        var original = await vault.FindBusiness(formal, exact, ct) ?? throw Broken();
        var state = original.Seal.Receipt.State;
        var accepted = await store.Decision(root, number, ct, history: true) ?? throw Broken();
        var control = await vault.Control(root, number, false, ct, 3);
        if (exact.Quote != root || state.QuoteId != root || state.VersionNo != number || state.Phase != "SEALED" ||
            state.Version is not { } seal || seal.Content.QuoteId != root || seal.Content.VersionNo != number ||
            seal.Content.EvidenceMode != mode || Digest(seal.Content.Body) != Digest(state.Body) ||
            Digest(seal.Content.Sources) != Digest(state.Sources) || control is not { Status: "ACCEPTED" } ||
            control.Digest != seal.Digest || control.ETag != accepted.ControlTag ||
            await store.Original(accepted.RecordedBy, accepted.CommandKey, ct) != accepted ||
            (await store.ReadPlan(accepted.RecordedBy, root, number, accepted.Request.PlanId, ct)).Response.Request != accepted.Request)
            throw Broken();
        var chain = await new QuoteFactImpactV1(db, environment, vault).Chain(accepted, ct);
        return new(seal, accepted, [accepted.Fact, .. chain.Select(item => item.Fact)]);
    }

    internal async Task<(QuoteSealedV1 Seal, QuoteAcceptanceReceiptV1 Decision)> CurrentSale(
        QuoteOrderIntentV1 intent, QuoteOrderVectorV1 vector, CancellationToken ct)
    {
        await EngineeringQuoteStoreV1.RequireCommitted(db, ct);
        var source = await ReadSource(intent, ct);
        await RequireCurrent(source, vector, ct);
        return (source.Seal, source.Acceptance);
    }

    // 仅供销售方在外层提交回调核写。不能把本事务的分配条目当成下一次预览依据。
    internal async Task VerifySalesClaim(Guid actor, Guid root, QuoteOrderIntentV1 intent, QuoteOrderPreviewV1 plan,
        QuoteOrderClaimV1 claim, CancellationToken ct)
    {
        var digest = Digest(new { Tenant, Environment = environment, Root = root, Intent = intent, plan, claim });
        var ids = await db.Database.SqlQuery<Guid>($"""
            SELECT operation_id AS "Value" FROM cp6_main_owner_v1.operations
            WHERE tenant_id={Tenant} AND owner={Owner} AND object_ids[1]={root}
            ORDER BY (audit_json->>'Sequence')::bigint DESC LIMIT 1
            """).ToArrayAsync(ct);
        if (ids.Length != 1) throw Broken();
        var entry = await Original(root, ids[0], true, ct);
        if (entry.Actor != actor || entry.Claim != claim || !await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_quote_v1.allocations
              WHERE tenant_id={Tenant} AND quote_id={root} AND intent_id={intent.IntentId} AND plan_id={claim.PlanId}
                AND allocation_id={claim.AllocationId} AND order_id={claim.OrderId} AND receipt_id={claim.ReceiptId}
                AND set_revision={plan.Plan.Vector.AllocationSetRevision + 1} AND digest={digest}) AS "Value"
            """).SingleAsync(ct)) throw Broken();
    }

    private async Task RequireCurrent(Source source, QuoteOrderVectorV1? vector, CancellationToken ct)
    {
        var a = source.Acceptance;
        var store = new QuoteAcceptanceStoreV1(db, environment, vault);
        var current = await vault.Control(a.QuoteId, a.VersionNo, false, ct);
        var fact = source.Facts[^1];
        if (fact.Status != "PROVEN" || current is not { Status: "ACCEPTED" } || current.Digest != source.Seal.Digest ||
            (await formal.LatestSeal(a.QuoteId, ct))?.Receipt.State.Version?.Digest != source.Seal.Digest ||
            await store.Active(a.QuoteId, ct) != new QuoteAcceptanceStoreV1.Pointer(a.DecisionId, fact.Revision) ||
            await store.Disputed(a.QuoteId, a.VersionNo, ct) ||
            vector != null && (vector.ControlTag != current.ETag || vector.FactRevision != fact.Revision ||
                vector.RootRevision != await store.RootRevision((await formal.Head(a.QuoteId, ct) ?? throw Broken()).Receipt.State, ct)))
            throw Invalid("QUOTE_STALE", 412);
    }

    private async Task<Projection> Apply(Ledger ledger, Entry entry, bool writing, CancellationToken ct,
        SalesOrderDraftOwnerV1.QuoteDraftReceipt? sale = null, QuoteOrderCorrectionEvidenceV1? correction = null)
    {
        if (entry.Sequence != ledger.Sequence + 1 || entry.Previous != ledger.Previous || entry.Actor == Guid.Empty ||
            new object?[] { entry.Intent, entry.Preview, entry.Claim, entry.Release, entry.Cancellation }.Count(x => x != null) != 1)
            throw Broken();
        var rows = new Projection();
        var root = entry.Root;
        if (entry.Intent is { } intent)
        {
            if (intent.QuoteId != root || intent.VersionNo <= 0 || intent.IntentId == Guid.Empty ||
                !Code(intent.ClientIntentRef) || intent.Lines is not { Length: > 0 and <= 200 }) throw Broken();
            if (ledger.Intents.ContainsKey(intent.IntentId) ||
                ledger.Intents.Values.Any(i => i.Intent.ClientIntentRef == intent.ClientIntentRef))
                throw writing ? Invalid("QUOTE_INTENT_CONFLICT", 409) : Broken();
            if (!ledger.Versions.TryGetValue(intent.VersionNo, out var source))
                ledger.Versions.Add(intent.VersionNo, source = await ReadSource(intent, ct));
            if (intent.SealDigest != source.Seal.Digest || intent.DecisionId != source.Acceptance.DecisionId ||
                intent.DecisionDigest != source.Acceptance.DecisionDigest) throw Broken();
            if (writing) await RequireCurrent(source, null, ct);
            // 准备只核原行、精度和原版上限。余额与实际区间到预览时才取。
            _ = Allocate(source.Seal.Content, new(root, 1, []), intent.Lines);
            ledger.Intents.Add(intent.IntentId, new(intent, 1, "PREPARED"));
            rows.Add("order_intents", new { tenant_id = Tenant, quote_id = root, environment_id = environment,
                version_no = intent.VersionNo, decision_id = intent.DecisionId, intent_id = intent.IntentId,
                document_id = source.Acceptance.Request.Evidence.Basis.Document.DocumentId, first_fact = 1,
                client_ref = Digest(intent.ClientIntentRef) });
            rows.Revision(Tenant, root, ledger.Intents[intent.IntentId]);
            if (entry.Sequence == 1) rows.Set(Tenant, ledger.Set);
        }
        else if (entry.Cancellation is { } cancellation)
        {
            if (cancellation.Subject is not { } subject || !ledger.Intents.TryGetValue(subject.IntentId, out var prior) ||
                prior.State != "PREPARED" || !ProvesAbsence(cancellation, Subject(prior))) throw Broken();
            var next = prior with { Revision = prior.Revision + 1, State = "CANCELLED" };
            ledger.Intents[subject.IntentId] = next;
            rows.Revision(Tenant, root, next);
            // 历史计划仍须能逐份复验。后续采用只能通过 ValidatePlan 的 PREPARED 和修订校验。
        }
        else if (entry.Preview is { } preview)
        {
            if (preview.PlanId == Guid.Empty || !ledger.Plans.TryAdd(preview.PlanId, preview)) throw Broken();
            var source = ValidatePlan(ledger, preview);
            if (preview.Sales is { } sales)
            {
                var subject = sales.Subject;
                var prepared = ledger.Intents[preview.IntentId];
                if (subject == null || subject.Actor != entry.Actor || subject.Tenant != Tenant ||
                    subject.Environment != environment || subject.QuoteId != root ||
                    subject.VersionNo != prepared.Intent.VersionNo || subject.SealDigest != source.Seal.Digest ||
                    subject.IntentId != preview.IntentId || subject.IntentRevision != prepared.Revision ||
                    subject.IntentDigest != preview.Expected.IntentDigest || subject.PlanDigest != Digest(preview.Plan) ||
                    !Code(subject.SalesOrganization, 10) || subject.DepartmentId == Guid.Empty ||
                    !FormalQuoteOwnerV1.ProvesSalesCreation(sales, subject)) throw Broken();
            }
            if (writing) await RequireCurrent(source, preview.Expected, ct);
            rows.Add("order_previews", new { tenant_id = Tenant, quote_id = root, intent_id = preview.IntentId,
                intent_revision = preview.Expected.IntentRevision, plan_id = preview.PlanId,
                set_revision = ledger.Set.AllocationSetRevision, plan_digest = Digest(preview) });
        }
        else if (entry.Claim is { } claim)
        {
            if (claim.AllocationId == Guid.Empty || claim.OrderId == Guid.Empty || claim.ReceiptId == Guid.Empty ||
                !Hash(claim.SourceDigest) || !ledger.Plans.TryGetValue(claim.PlanId, out var plan) ||
                ledger.Claims.Values.Any(c => c.OrderId == claim.OrderId || c.ReceiptId == claim.ReceiptId) ||
                !ledger.Claims.TryAdd(claim.AllocationId, claim)) throw Broken();
            if (writing && plan.Plan.Vector.AllocationSetRevision != ledger.Set.AllocationSetRevision)
                throw Invalid("QUOTE_STALE", 412);
            if (writing && ledger.Intents[plan.IntentId].State != "PREPARED") throw Invalid("QUOTE_STALE", 412);
            // Q23 的完整计划不得通过只验账本的旧参加者采用。Q24 须在实际建单事务重取全部共同门。
            if (writing && plan.Sales != null && (sale == null || sale.Claim != claim ||
                sale.Source.Subject != plan.Sales.Subject || sale.Source.Subject.Actor != entry.Actor ||
                Digest(sale.Source.Preview) != Digest(plan) || Digest(sale.Source) != claim.SourceDigest ||
                Digest(sale.Source.Intent) != plan.Expected.IntentDigest))
                throw Invalid("QUOTE_ORDER_ADMISSION_REQUIRED", 409);
            var source = ValidatePlan(ledger, plan);
            if (writing) await RequireCurrent(source, plan.Expected, ct);
            var prior = ledger.Intents[plan.IntentId];
            var next = prior with { Revision = prior.Revision + 1, State = "COMMITTED" };
            ledger.Intents[plan.IntentId] = next;
            var ranges = plan.Plan.Lines.SelectMany(line => line.Ranges.Select(range =>
                new QuoteAllocationRangeV1(line.LineId, range.From, range.To))).ToArray();
            var digest = Digest(new { entry.Tenant, entry.Environment, entry.Root, prior.Intent, plan, claim });
            ledger.Allocations.Add(claim.AllocationId, new(claim.AllocationId, prior.Intent.VersionNo, 1, digest,
                "COMMITTED", ranges));
            rows.Revision(Tenant, root, next);
            var set = ledger.Set;
            rows.Set(Tenant, set);
            rows.Add("allocations", new { tenant_id = Tenant, quote_id = root, allocation_id = claim.AllocationId,
                revision = 1, set_revision = set.AllocationSetRevision, intent_id = plan.IntentId, plan_id = claim.PlanId,
                order_id = claim.OrderId, receipt_id = claim.ReceiptId, digest });
            rows.Ranges(Tenant, root, claim.AllocationId, plan.Plan);
        }
        else if (entry.Release is { } release)
        {
            // 历史释放必须精确对应整份原占用。独立证明缺失、未决或有任何后续效果均不可采用。
            if (writing != (correction != null) || !ledger.Claims.TryGetValue(release.AllocationId, out var original) ||
                !ledger.Allocations.TryGetValue(release.AllocationId, out var held) || held.State != "COMMITTED" ||
                release.ProofId == Guid.Empty || release.OrderId != original.OrderId || release.ReceiptId != original.ReceiptId ||
                release.SourceDigest != original.SourceDigest || release.AllocationDigest != held.Digest ||
                !release.WholeOrderCancelled || !release.NeverConfirmed || !release.NoUnknownEffect ||
                !release.NoDemand || !release.NoStock) throw Broken();
            await new QuoteCorrectionStoreV1(db, vault).Verify(environment, root, entry.Id, entry.Actor,
                release, held, original, ledger.Plans[original.PlanId], correction, ct);
            ledger.Releases.Add(release);
            ledger.Allocations[held.AllocationId] = held with
            {
                State = "OWNER_RELEASED", Revision = 2, Digest = Digest(new { held.Digest, release })
            };
            var set = ledger.Set;
            rows.Set(Tenant, set);
            rows.Add("allocation_releases", new { tenant_id = Tenant, quote_id = root, allocation_id = held.AllocationId,
                revision = 2, set_revision = set.AllocationSetRevision, proof_id = release.ProofId });
        }
        ledger.Sequence = entry.Sequence;
        ledger.Previous = Digest(entry);
        ledger.Rows.Merge(rows);
        return rows;
    }

    private static Source ValidatePlan(Ledger ledger, QuoteOrderPreviewV1 preview)
    {
        if (!ledger.Intents.TryGetValue(preview.IntentId, out var intent) || intent.State != "PREPARED" ||
            preview.Expected is not { } v || v.IntentRevision != intent.Revision || v.IntentDigest != Digest(intent.Intent) ||
            v.RootRevision <= 0 || v.DraftRevision <= 0 || !Code(v.ControlTag) || v.FactRevision <= 0 ||
            v.ObservationRevision <= 0 || !Hash(v.ObservationDigest) || !Hash(v.PolicyDigest) || !Hash(v.IamDigest) ||
            v.ReviewHeads is not { Length: > 0 } ||
            v.ReviewHeads.Any(x => x == null || x.HeadId == Guid.Empty || x.Revision <= 0 || !Hash(x.Digest)) ||
            v.ReviewHeads.DistinctBy(x => x.HeadId).Count() != v.ReviewHeads.Length ||
            v.Sources is not { Length: > 0 } ||
            v.Sources.Any(x => x == null || !Code(x.Scope) || !Code(x.Watermark) || x.Generation <= 0 || !Hash(x.Proof)) ||
            v.Sources.DistinctBy(x => x.Scope).Count() != v.Sources.Length) throw Broken();
        var source = ledger.Versions[intent.Intent.VersionNo];
        if (source.Seal.Content.Review.SubmissionId != v.ReviewCase ||
            !source.Facts.Any(f => f.Revision == v.FactRevision && f.Status == "PROVEN" && f.Digest == v.FactDigest) ||
            v.FactRevision == 1 && v.ControlTag != source.Acceptance.ControlTag) throw Broken();
        // 按事件原顺序用当时的完整集合和原封版重算。之后已释放的区间在当时仍然占用。
        var calculated = Allocate(source.Seal.Content, ledger.Set, intent.Intent.Lines);
        if (preview.Plan?.Vector == null || preview.Plan.Vector.Stamps.IsDefault || preview.Plan.Lines.IsDefault ||
            !calculated.Vector.Matches(preview.Plan.Vector) || Digest(calculated) != Digest(preview.Plan)) throw Broken();
        return source;
    }
}
