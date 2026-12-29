using System.Security.Cryptography;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;
using Journal = CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Erp;

internal sealed class QuoteAcceptanceStoreV1(CP6Context db, Guid environment, QuoteIssueStoreV1 vault)
{
    private const string Owner = "Main.Erp.QuoteAcceptance.v1";
    private const string Contract = "QTN-ACCEPTANCE/1";
    private Guid Tenant => db.CurrentTenantId;
    private static OrderPriceCorrectionException Corrupt() => Invalid("REPLAY_EVIDENCE_UNAVAILABLE", 503);
    internal sealed record Plan(Guid Tenant, Guid Environment, Guid Actor, QuoteAcceptancePlanV1 Response, string Vector,
        QuoteFxBasisV1? Fx);
    private sealed record Command(Guid Tenant, Guid Environment, Guid Actor, string Method, string Route,
        QuoteAcceptanceAttemptV1 Attempt, string? Intent, string? Fact);
    private sealed record Envelope(Guid Version, byte[] Material, Command Command, QuoteOfferHeadersV1 Headers, byte[] Mac);
    private sealed record Protected(byte[] Bytes);
    private sealed record DecisionRow(Guid Actor, Guid CommandKey, Guid DecisionId, Guid PlanId, Guid EvidenceId,
        Guid UseKey, byte[] Original, byte[] Fact, bool Active);

    // 与签发投影同源。内部估算、定价理由、计算备注、私有签章和版本摘要不进入对客摘要。
    internal static QuoteEvidenceBasisV1 Basis(QuoteSealedV1 version, QuotePublicDocumentV1 document)
    {
        var v = version.Content;
        var b = v.Body;
        var t = b.Terms;
        var s = v.Sources;
        if (version.Digest != Digest(v) || document.QuoteId != v.QuoteId || document.VersionNo != v.VersionNo ||
            document.Currency != b.Currency || document.Net != v.Totals.Net || document.OfferKey != b.OfferKey ||
            b.Customer == null || b.ValidUntilUtc == null || !Hash(document.Sha256) || document.ByteLength <= 0 ||
            v.Engineering.Basis?.Conditions == null || Digest(Calculate(b, s, v.SealedAt)) != Digest(v.Totals))
            throw Invalid("QUOTE_REISSUE_REQUIRED", 409);
        var commercial = new
        {
            v.QuoteId, v.VersionNo, b.Title, b.OfferKey, b.LegalEntityKey, Customer = b.Customer.Id,
            s.CustomerKey, s.CustomerDisplay, b.Currency, s.MinorDigits, s.PriceDigits, b.ValidUntilUtc, b.RequiredDate,
            s.TaxRate, s.TaxKind, b.Mode, v.Totals,
            Lines = b.Lines.OrderBy(l => l.DisplaySequence).Select(l => new
            {
                l.LineId, l.DisplaySequence, l.ItemName1, l.ItemName2, l.Quantity, l.Unit, l.UnitPrice, l.PrintTotal,
                l.LineTerms, s.Lines.Single(x => x.LineId == l.LineId).Unit.QuantityScale
            }),
            Terms = new { t.ProjectNoParent, t.ProjectNoChild, t.ProjectNoMaterial, t.ContactPerson, t.DeliveryLocation,
                t.DeliveryDeadline, t.Freight, t.PaymentCondition, t.OrderType, t.DimensionPrint, t.QtnNotes, t.PrintTotal },
            Conditions = v.Engineering.Basis.Conditions.Select(c => new { c.Text, c.RequiredBefore }),
            Rounding = new { Money = "HALF_EVEN", Net = "ROUND(CUMULATIVE_QUANTITY*UNIT_PRICE)",
                Tax = "ROUND(CUMULATIVE_NET*TAX_RATE/100)", Range = "END_MINUS_START", SplitWholeFee = false }
        };
        return new(b.LegalEntityKey, b.Customer.Id, document, Digest(commercial));
    }

    internal async Task SavePlan(Plan plan, CancellationToken ct)
    {
        var p = plan.Response;
        var e = p.Request.Evidence;
        var bytes = vault.Seal($"accept-plan/{p.Request.PlanId:D}", plan);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_quote_v1.acceptance_plans
            (tenant_id,environment_id,actor_id,plan_id,quote_id,version_no,document_id,evidence_id,expires_at,original)
            VALUES({Tenant},{environment},{plan.Actor},{p.Request.PlanId},{p.QuoteId},{p.VersionNo},
                {e.Basis.Document.DocumentId},{e.Reference.Id},{p.ExpiresAt},{bytes})
            """, ct);
        if (await ReadPlan(plan.Actor, p.QuoteId, p.VersionNo, p.Request.PlanId, ct) != plan) throw Corrupt();
    }

    internal async Task<Plan> ReadPlan(Guid actor, Guid root, long number, Guid id, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<byte[]>($"""
            SELECT original AS "Value" FROM cp6_quote_v1.acceptance_plans
            WHERE tenant_id={Tenant} AND environment_id={environment} AND actor_id={actor}
                AND quote_id={root} AND version_no={number} AND plan_id={id}
            """).SingleOrDefaultAsync(ct) ?? throw Missing();
        var plan = vault.Open<Plan>($"accept-plan/{id:D}", row);
        var p = plan.Response;
        var e = p.Request.Evidence;
        if (plan.Tenant != Tenant || plan.Environment != environment || plan.Actor != actor || p.QuoteId != root ||
            p.VersionNo != number || p.Request.PlanId != id || !Hash(plan.Vector) ||
            !await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_quote_v1.acceptance_plans WHERE tenant_id={Tenant} AND plan_id={id}
                    AND evidence_id={e.Reference.Id} AND document_id={e.Basis.Document.DocumentId}
                    AND expires_at={p.ExpiresAt}) AS "Value"
                """).SingleAsync(ct)) throw Corrupt();
        return plan;
    }

    private Command Request(Guid actor, QuoteAcceptanceReceiptV1 result) => new(Tenant, environment, actor, "POST",
        $"/api/main/v1/quotations/{result.QuoteId:D}/versions/{result.VersionNo}/customer-decisions",
        new(result.QuoteId, result.VersionNo, result.CommandKey, result.IfMatch, result.Request), null, null);

    private static byte[] Mac(Guid version, byte[] material, Command command) =>
        HMACSHA256.HashData(material, Journal.Encode(new { Contract, version, command }));

    internal async Task<QuoteAcceptanceReceiptV1?> Original(Guid actor, Guid key, CancellationToken ct, bool ownWrite = false)
    {
        var operation = QuoteIssueStoreV1.Address(actor, key);
        var journal = new Journal(db);
        var row = ownWrite ? await journal.Read(Owner, operation, ct) : await journal.ReadCommitted(Owner, operation, ct);
        if (row == null) return null;
        if (row.Actor != actor || row.Objects.Length != 4 || row.Objects[1] != environment) throw Missing();
        if (row.Contract != Contract || row.State != "COMMITTED" || row.Input == null || row.Digest != Journal.Digest(row.Input))
            throw Corrupt();
        var envelope = vault.Open<Envelope>($"accept-command/{operation:D}", row.Input);
        try
        {
            var payload = JsonSerializer.Deserialize<Protected>(row.Result) ?? throw Corrupt();
            var result = vault.Open<QuoteAcceptanceReceiptV1>($"accept-result/{operation:D}", payload.Bytes);
            var (received, tag) = FormalQuoteOwnerV1.DocumentHeaders(envelope.Headers);
            if (received != key || tag != result.IfMatch || result.CommandKey != key || result.RecordedBy != actor ||
                result.QuoteId != row.Objects[0] || result.DecisionId != row.Objects[2] || result.UseKey != row.Objects[3] ||
                envelope.Command != Request(actor, result) || envelope.Version == Guid.Empty || envelope.Material.Length != 32 ||
                !CryptographicOperations.FixedTimeEquals(envelope.Mac, Mac(envelope.Version, envelope.Material, envelope.Command)) ||
                !await db.Database.SqlQuery<bool>($"""
                    SELECT EXISTS(SELECT FROM cp6_main_owner_v1.operations WHERE tenant_id={Tenant} AND owner={Owner}
                        AND operation_id={operation} AND audit_json->>'action'='ACCEPT'
                        AND audit_json->>'digest'={Digest(payload)} AND audit_json->>'DecisionDigest'={result.DecisionDigest}
                        AND audit_json->>'ReceiptHash'={result.ReceiptHash} AND audit_json->>'fact'={result.Fact.Digest}) AS "Value"
                    """).SingleAsync(ct)) throw Corrupt();
            return result;
        }
        catch (JsonException) { throw Corrupt(); }
        finally { CryptographicOperations.ZeroMemory(envelope.Material); }
    }

    private static string DecisionDigest(Guid root, long number, Guid id, QuoteCustomerEvidenceV1 evidence,
        Guid actor, DateTimeOffset recordedAt) => Digest(new { root, number, id, action = "ACCEPT", evidence, actor, recordedAt });

    private static QuoteAcceptanceFactV1 Fact(Guid id, string decision, QuoteRefV1 reference) =>
        new(id, 1, "PROVEN", reference, Digest(new { id, decision, revision = 1, status = "PROVEN", reference }));

    internal async Task RequireVacant(Guid root, CancellationToken ct)
    {
        if (await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_quote_v1.active_acceptances WHERE tenant_id={Tenant} AND quote_id={root})
                OR EXISTS(SELECT FROM cp6_quote_v1.controls c WHERE c.tenant_id={Tenant} AND c.quote_id={root}
                    AND c.status='ACCEPTED' AND NOT EXISTS (
                       SELECT FROM cp6_quote_v1.customer_decisions d WHERE d.tenant_id=c.tenant_id
                         AND d.quote_id=c.quote_id AND d.version_no=c.version_no AND d.action='REVOKE_ACCEPTANCE'
                         AND d.revision>c.revision)) AS "Value"
            """).SingleAsync(ct)) throw Invalid("QUOTE_ALREADY_ACCEPTED", 409);
    }

    internal async Task<QuoteAcceptanceReceiptV1?> Decision(Guid root, long number, CancellationToken ct, bool history = false)
    {
        var row = await db.Database.SqlQuery<DecisionRow>($"""
            SELECT d.actor_id AS "Actor", d.command_key AS "CommandKey", d.decision_id AS "DecisionId",
                d.plan_id AS "PlanId",d.evidence_id AS "EvidenceId",d.use_key AS "UseKey",d.original AS "Original",
                f.original AS "Fact",a.decision_id IS NOT NULL AS "Active"
            FROM cp6_quote_v1.customer_decisions d
            LEFT JOIN cp6_quote_v1.acceptance_facts f ON
                (f.tenant_id,f.quote_id,f.version_no,f.decision_id)=(d.tenant_id,d.quote_id,d.version_no,d.decision_id)
                AND f.fact_revision=1 AND f.status='PROVEN'
            LEFT JOIN cp6_quote_v1.active_acceptances a ON (a.tenant_id,a.quote_id,a.version_no,a.decision_id)=
                (f.tenant_id,f.quote_id,f.version_no,f.decision_id)
            WHERE d.tenant_id={Tenant} AND d.quote_id={root} AND d.version_no={number} AND d.action='ACCEPT'
            """).SingleOrDefaultAsync(ct);
        if (row == null) return null;
        if (!history && !row.Active || row.Fact == null) throw Corrupt();
        var result = vault.Open<QuoteAcceptanceReceiptV1>($"decision/{row.DecisionId:D}", row.Original);
        var fact = vault.Open<QuoteAcceptanceFactV1>($"accept-fact/{row.DecisionId:D}/1", row.Fact);
        var e = result.Request.Evidence;
        if (result.QuoteId != root || result.VersionNo != number || result.CommandKey != row.CommandKey ||
            result.RecordedBy != row.Actor || result.UseKey != row.UseKey || result.DecisionId != row.DecisionId ||
            result.Request.PlanId != row.PlanId || e.Reference.Id != row.EvidenceId || result.Status != "ACCEPTED" ||
            result.DecisionDigest != DecisionDigest(root, number, row.DecisionId, e, row.Actor, result.RecordedAt) ||
            result.Fact != fact || fact != Fact(row.DecisionId, result.DecisionDigest, e.Reference)) throw Corrupt();
        return result;
    }

    internal Task<bool> IsActive(QuoteAcceptanceReceiptV1 first, CancellationToken ct) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_quote_v1.active_acceptances WHERE tenant_id={Tenant} AND quote_id={first.QuoteId}
                AND version_no={first.VersionNo} AND decision_id={first.DecisionId}) AS "Value"
            """).SingleAsync(ct);

    // 后续更正只撤效力时，必须有更正后的受保护事实。不能把单独的 WITHDRAWN 当成客户行为。
    internal async Task<bool> OnlyUnproven(QuoteAcceptanceReceiptV1 first, QuoteControlV1 control, CancellationToken ct)
    {
        if (control.Revision <= 3 || await IsActive(first, ct) || await Stop(first.QuoteId, first.VersionNo, ct) != null)
            return false;
        var fact = await db.Database.SqlQuery<FactRow>($"""
            SELECT fact_revision AS "Revision",status AS "Status",original AS "Original" FROM cp6_quote_v1.acceptance_facts
            WHERE tenant_id={Tenant} AND quote_id={first.QuoteId} AND version_no={first.VersionNo} AND decision_id={first.DecisionId}
            ORDER BY fact_revision DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);
        if (fact is not { Revision: > 1, Status: "UNPROVEN" }) return false;
        var original = vault.Open<QuoteAcceptanceFactV1>($"accept-fact/{first.DecisionId:D}/{fact.Revision}", fact.Original);
        return original.DecisionId == first.DecisionId && original.Revision == fact.Revision && original.Status == fact.Status &&
            Hash(original.Digest);
    }
    private sealed record FactRow(long Revision, string Status, byte[] Original);

    internal async Task ClearActive(QuoteAcceptanceReceiptV1 first, CancellationToken ct)
    {
        var count = await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM cp6_quote_v1.active_acceptances WHERE tenant_id={Tenant} AND quote_id={first.QuoteId}
                AND version_no={first.VersionNo} AND decision_id={first.DecisionId}
            """, ct);
        if (count != 1) throw Corrupt();
    }

    private const string CorrectionOwner = "Main.Erp.QuoteCorrection.v1";
    private const string CorrectionContract = "QTN-CORRECTION/1";
    internal sealed record Cut(Guid Tenant, Guid Environment, Guid Actor, Guid Coordinator, DateTimeOffset At,
        string Vector, string Authority, QuoteCorrectionReadV1 Read, QuoteFactCorrectionInputV1? Plan);
    private sealed record CutRow(Guid Decision, long Number, Guid Coordinator, DateTimeOffset At, string Vector,
        string Proof, byte[] Original);

    internal async Task SaveCut(Cut cut, CancellationToken ct)
    {
        var read = cut.Read;
        var target = read.Assessment;
        var id = cut.Plan?.PlanId ?? read.ReadId;
        var kind = cut.Plan == null ? "CORRECTION_READ" : "CORRECTION";
        var bytes = vault.Seal($"correction-plan/{id:D}", cut);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_quote_v1.correction_plans
                (tenant_id,quote_id,version_no,decision_id,actor_id,plan_id,kind,knowledge,held,coordinator,vector,proof,captured_at,original)
            VALUES({Tenant},{target.QuoteId},{target.VersionNo},{target.DecisionId},{cut.Actor},{id},{kind},'PROVEN',true,
                {cut.Coordinator},{cut.Vector},{Digest(cut)},{cut.At},{bytes})
            """, ct);
        if (Digest(await ReadCut(cut.Actor, target.QuoteId, id, cut.Plan != null, ct, true)) != Digest(cut)) throw Corrupt();
    }

    internal async Task<Cut> ReadCut(Guid actor, Guid root, Guid id, bool plan, CancellationToken ct, bool own = false)
    {
        var kind = plan ? "CORRECTION" : "CORRECTION_READ";
        var row = await db.Database.SqlQuery<CutRow>($"""
            SELECT decision_id AS "Decision",version_no AS "Number",coordinator AS "Coordinator",captured_at AS "At",
                vector AS "Vector",proof AS "Proof",original AS "Original"
            FROM cp6_quote_v1.correction_plans WHERE tenant_id={Tenant} AND quote_id={root} AND actor_id={actor}
                AND plan_id={id} AND kind={kind} AND knowledge='PROVEN' AND held
                AND ({own} OR xmin IS DISTINCT FROM pg_catalog.pg_current_xact_id_if_assigned()::xid)
            """).SingleOrDefaultAsync(ct) ?? throw Missing();
        var cut = vault.Open<Cut>($"correction-plan/{id:D}", row.Original);
        var a = cut.Read.Assessment;
        if (cut.Tenant != Tenant || cut.Environment != environment || cut.Actor != actor || cut.Coordinator != row.Coordinator ||
            cut.At != row.At || cut.Vector != row.Vector || Digest(cut) != row.Proof || a.QuoteId != root ||
            a.VersionNo != row.Number || a.DecisionId != row.Decision || (cut.Plan != null) != plan ||
            (cut.Plan?.PlanId ?? cut.Read.ReadId) != id || cut.Plan != null && cut.Plan.Read != cut.Read) throw Corrupt();
        return cut;
    }

    internal sealed record Pointer(Guid Decision, long Revision);
    internal Task<Pointer?> Active(Guid root, CancellationToken ct) => db.Database.SqlQuery<Pointer>($"""
        SELECT decision_id AS "Decision", fact_revision AS "Revision" FROM cp6_quote_v1.active_acceptances
        WHERE tenant_id={Tenant} AND quote_id={root}
        """).SingleOrDefaultAsync(ct);

    // 工作稿的标签和审批链保持不变。根修订同时计入各版已经追加的事实更正。
    internal async Task<long> RootRevision(QuoteStateV1 head, CancellationToken ct) => checked(head.Revision +
        await db.Database.SqlQuery<long>($"""
            SELECT count(*) AS "Value" FROM cp6_quote_v1.acceptance_facts
            WHERE tenant_id={Tenant} AND quote_id={head.QuoteId} AND fact_revision>1
            """).SingleAsync(ct));

    internal async Task<bool> Disputed(Guid root, long latest, CancellationToken ct) =>
        await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_quote_v1.customer_decisions d
                WHERE d.tenant_id={Tenant} AND d.quote_id={root} AND d.version_no<{latest} AND d.action='ACCEPT'
                  AND NOT EXISTS(SELECT FROM cp6_quote_v1.customer_decisions s
                    WHERE (s.tenant_id,s.quote_id,s.version_no)=(d.tenant_id,d.quote_id,d.version_no)
                      AND s.action='REVOKE_ACCEPTANCE' AND s.revision>d.revision)) AS "Value"
            """).SingleAsync(ct);

    internal async Task<QuoteAcceptanceFactV1> HeadFact(QuoteAcceptanceReceiptV1 first, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<FactRow>($"""
            SELECT fact_revision AS "Revision",status AS "Status",original AS "Original" FROM cp6_quote_v1.acceptance_facts
            WHERE tenant_id={Tenant} AND quote_id={first.QuoteId} AND version_no={first.VersionNo} AND decision_id={first.DecisionId}
            ORDER BY fact_revision DESC LIMIT 1
            """).SingleOrDefaultAsync(ct) ?? throw Corrupt();
        var fact = vault.Open<QuoteAcceptanceFactV1>($"accept-fact/{first.DecisionId:D}/{row.Revision}", row.Original);
        if (fact.DecisionId != first.DecisionId || fact.Revision != row.Revision || fact.Status != row.Status ||
            !Hash(fact.Digest) || fact.Revision == 1 && fact != first.Fact) throw Corrupt();
        return fact;
    }

    private sealed record CorrectionCommand(Guid Tenant, Guid Environment, Guid Actor, string Method, string Route,
        Guid Key, string Control, string Fact, string? Intent, QuoteFactCorrectionInputV1 Body);
    private sealed record CorrectionEnvelope(Guid Version, byte[] Material, CorrectionCommand Command,
        QuoteOfferHeadersV1 Headers, byte[] Mac);
    private CorrectionCommand CommandFor(QuoteFactCorrectionReceiptV1 r) => new(Tenant, environment, r.RecordedBy, "POST",
        $"/api/main/v1/quotations/{r.QuoteId:D}/acceptance-fact-corrections", r.CommandKey, r.IfMatch, r.FactIfMatch, null, r.Request);
    private static byte[] CorrectionMac(Guid version, byte[] material, CorrectionCommand command) =>
        HMACSHA256.HashData(material, Journal.Encode(new { CorrectionContract, version, command }));

    internal async Task<QuoteFactCorrectionReceiptV1?> OriginalCorrection(Guid actor, Guid key, CancellationToken ct, bool own = false)
    {
        var address = QuoteIssueStoreV1.Address(actor, key);
        var journal = new Journal(db);
        var row = own ? await journal.Read(CorrectionOwner, address, ct) : await journal.ReadCommitted(CorrectionOwner, address, ct);
        if (row == null) return null;
        if (row.Actor != actor || row.Objects.Length != 4 || row.Objects[1] != environment) throw Missing();
        if (row.State != "COMMITTED" || row.Contract != CorrectionContract || row.Input == null ||
            Journal.Digest(row.Input) != row.Digest) throw Corrupt();
        var envelope = vault.Open<CorrectionEnvelope>($"correction-command/{address:D}", row.Input);
        try
        {
            var payload = JsonSerializer.Deserialize<Protected>(row.Result) ?? throw Corrupt();
            var r = vault.Open<QuoteFactCorrectionReceiptV1>($"correction-result/{address:D}", payload.Bytes);
            var received = FormalQuoteOwnerV1.CorrectionHeaders(envelope.Headers);
            if (received != (key, r.IfMatch, r.FactIfMatch) || r.CommandKey != key || r.RecordedBy != actor ||
                r.Request.CorrectionKey != key || r.QuoteId != row.Objects[0] || r.Fact.DecisionId != row.Objects[2] ||
                r.EventId != row.Objects[3] || r.Digest != Digest(r with { Digest = "" }) || r.CustomerRevocationAsserted ||
                envelope.Version == Guid.Empty || envelope.Material.Length != 32 || Digest(CommandFor(r)) != Digest(envelope.Command) ||
                !CryptographicOperations.FixedTimeEquals(envelope.Mac, CorrectionMac(envelope.Version, envelope.Material, envelope.Command)) ||
                !await db.Database.SqlQuery<bool>($"""
                    SELECT EXISTS(SELECT FROM cp6_main_owner_v1.operations WHERE tenant_id={Tenant} AND owner={CorrectionOwner}
                      AND operation_id={address} AND audit_json->>'digest'={Digest(payload)}
                      AND audit_json->>'correctionDigest'={r.Digest} AND audit_json->>'action'='CORRECT') AS "Value"
                    """).SingleAsync(ct)) throw Corrupt();
            return r;
        }
        catch (JsonException) { throw Corrupt(); }
        finally { CryptographicOperations.ZeroMemory(envelope.Material); }
    }

    internal async Task AppendCorrection(QuoteFactCorrectionReceiptV1 r, QuoteOfferHeadersV1 headers, CancellationToken ct)
    {
        var f = r.Fact;
        var original = vault.Seal($"accept-fact/{f.DecisionId:D}/{f.Revision}", f);
        if (await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_quote_v1.acceptance_facts(tenant_id,quote_id,version_no,decision_id,fact_revision,status,original)
            SELECT {Tenant},{r.QuoteId},{r.VersionNo},{f.DecisionId},{f.Revision},{f.Status},{original}
            FROM cp6_quote_v1.acceptance_facts WHERE tenant_id={Tenant} AND quote_id={r.QuoteId} AND version_no={r.VersionNo}
                AND decision_id={f.DecisionId} AND fact_revision={f.Revision - 1}
            """, ct) != 1) throw Corrupt();
        if (r.CommercialEffect is "CURRENT_EVIDENCE_ONLY" or "CURRENT_EFFECT_WITHDRAWN")
        {
            if (await db.Database.ExecuteSqlInterpolatedAsync($"""
                DELETE FROM cp6_quote_v1.active_acceptances WHERE tenant_id={Tenant} AND quote_id={r.QuoteId}
                  AND version_no={r.VersionNo} AND decision_id={f.DecisionId} AND fact_revision={f.Revision - 1}
                """, ct) != 1) throw Corrupt();
        }
        if (r.CommercialEffect is "CURRENT_EVIDENCE_ONLY" or "RESTORED_CURRENT")
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_quote_v1.active_acceptances(tenant_id,quote_id,version_no,decision_id,fact_revision)
                VALUES({Tenant},{r.QuoteId},{r.VersionNo},{f.DecisionId},{f.Revision})
                """, ct);
        var address = QuoteIssueStoreV1.Address(r.RecordedBy, r.CommandKey);
        var command = CommandFor(r);
        var generation = Guid.NewGuid();
        var material = RandomNumberGenerator.GetBytes(32);
        try
        {
            var envelope = new CorrectionEnvelope(generation, material, command, headers, CorrectionMac(generation, material, command));
            var payload = new Protected(vault.Seal($"correction-result/{address:D}", r));
            await new Journal(db).Store(CorrectionOwner, CorrectionContract, address, r.RecordedBy,
                vault.Seal($"correction-command/{address:D}", envelope), payload, [r.QuoteId, environment, f.DecisionId, r.EventId],
                new { action = "CORRECT", r.CommandKey, r.VersionNo, f.DecisionId, f.Revision, r.CommercialEffect,
                    r.RootRevision, r.RecordedAt, correctionDigest = r.Digest, digest = Digest(payload) }, ct);
        }
        finally { CryptographicOperations.ZeroMemory(material); }
    }

    private const string ActionOwner = "Main.Erp.QuoteAction.v1";
    private const string ActionContract = "QTN-ACTION/1";
    private sealed record ActionCommand(Guid Tenant, Guid Environment, Guid Actor, string Method, string Route,
        QuoteActionAttemptV1 Attempt, string? Intent, string? Fact);
    private sealed record ActionEnvelope(Guid Version, byte[] Material, ActionCommand Command, QuoteOfferHeadersV1 Headers, byte[] Mac);
    private ActionCommand ActionRequest(Guid actor, QuoteActionAttemptV1 attempt)
    {
        var endpoint = attempt.Action switch
        {
            "REJECT" or "REVOKE_ACCEPTANCE" => "customer-decisions",
            "WITHDRAW" => "control",
            "NEGOTIATE" => "negotiations",
            _ => throw Corrupt()
        };
        return new(Tenant, environment, actor, "POST",
            $"/api/main/v1/quotations/{attempt.QuoteId:D}/versions/{attempt.VersionNo}/{endpoint}", attempt, null, null);
    }

    private static byte[] ActionMac(Guid version, byte[] material, ActionCommand command) =>
        HMACSHA256.HashData(material, Journal.Encode(new { ActionContract, version, command }));

    internal static QuoteActionAttemptV1 Attempt(QuoteActionReceiptV1 r) =>
        new(r.QuoteId, r.VersionNo, r.CommandKey, r.IfMatch, r.Action, r.Request, r.Reason);

    internal async Task<QuoteActionReceiptV1?> OriginalAction(Guid actor, Guid key, CancellationToken ct, bool ownWrite = false)
    {
        var address = QuoteIssueStoreV1.Address(actor, key);
        var journal = new Journal(db);
        var row = ownWrite ? await journal.Read(ActionOwner, address, ct) : await journal.ReadCommitted(ActionOwner, address, ct);
        if (row == null) return null;
        if (row.Actor != actor || row.Objects.Length != 3 || row.Objects[1] != environment) throw Missing();
        if (row.Contract != ActionContract || row.State != "COMMITTED" || row.Input == null ||
            row.Digest != Journal.Digest(row.Input)) throw Corrupt();
        var envelope = vault.Open<ActionEnvelope>($"action-command/{address:D}", row.Input);
        try
        {
            var stored = JsonSerializer.Deserialize<Protected>(row.Result) ?? throw Corrupt();
            var result = vault.Open<QuoteActionReceiptV1>($"action-result/{address:D}", stored.Bytes);
            var attempt = Attempt(result);
            var (received, tag) = FormalQuoteOwnerV1.ActionHeaders(result.Action, envelope.Headers);
            if (received != key || tag != result.IfMatch || result.CommandKey != key || result.RecordedBy != actor ||
                result.QuoteId != row.Objects[0] || result.DecisionId != row.Objects[2] || envelope.Version == Guid.Empty ||
                envelope.Material.Length != 32 || envelope.Command != ActionRequest(actor, attempt) ||
                !CryptographicOperations.FixedTimeEquals(envelope.Mac, ActionMac(envelope.Version, envelope.Material, envelope.Command)) ||
                result.DecisionDigest != Digest(result with { DecisionDigest = "" }) ||
                !await db.Database.SqlQuery<bool>($"""
                    SELECT EXISTS(SELECT FROM cp6_main_owner_v1.operations WHERE tenant_id={Tenant} AND owner={ActionOwner}
                      AND operation_id={address} AND audit_json->>'action'={result.Action}
                      AND audit_json->>'digest'={Digest(stored)} AND audit_json->>'DecisionDigest'={result.DecisionDigest}
                      AND audit_json->>'CommandKey'={key.ToString("D")} AND (audit_json->>'VersionNo')::bigint={result.VersionNo}) AS "Value"
                    """).SingleAsync(ct)) throw Corrupt();
            if (attempt.Request is { } body)
            {
                var original = await db.Database.SqlQuery<byte[]>($"""
                    SELECT original AS "Value" FROM cp6_quote_v1.customer_decisions WHERE tenant_id={Tenant}
                       AND quote_id={result.QuoteId} AND version_no={result.VersionNo} AND actor_id={actor}
                       AND command_key={key} AND decision_id={result.DecisionId} AND plan_id={body.PlanId}
                       AND action={result.Action} AND evidence_id={body.Evidence.Reference.Id} AND use_key IS NULL
                    """).SingleOrDefaultAsync(ct);
                if (original == null || vault.Open<QuoteActionReceiptV1>($"decision/{result.DecisionId:D}", original) != result)
                    throw Corrupt();
            }
            return result;
        }
        catch (JsonException) { throw Corrupt(); }
        finally { CryptographicOperations.ZeroMemory(envelope.Material); }
    }

    private sealed record ActionAddress(Guid Actor, Guid CommandKey);
    internal async Task<QuoteActionReceiptV1?> Stop(Guid root, long number, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<ActionAddress>($"""
            SELECT actor_id AS "Actor", (audit_json->>'CommandKey')::uuid AS "CommandKey"
            FROM cp6_main_owner_v1.operations WHERE tenant_id={Tenant} AND owner={ActionOwner}
              AND object_ids[1]={root} AND object_ids[2]={environment} AND (audit_json->>'VersionNo')::bigint={number}
              AND audit_json->>'action' IN ('REJECT','REVOKE_ACCEPTANCE','WITHDRAW')
            """).SingleOrDefaultAsync(ct);
        if (row == null) return null;
        var stop = await OriginalAction(row.Actor, row.CommandKey, ct);
        if (stop == null || stop.QuoteId != root || stop.VersionNo != number) throw Corrupt();
        return stop;
    }

    internal async Task<QuoteActionReceiptV1> RecordAction(QuoteActionAttemptV1 attempt, QuoteOfferHeadersV1 headers,
        Guid actor, DateTimeOffset at, QuoteControlV1 control, string? draftTag, CancellationToken ct)
    {
        var root = attempt.QuoteId;
        var number = attempt.VersionNo;
        var key = attempt.CommandKey;
        var id = Guid.NewGuid();
        var result = new QuoteActionReceiptV1(root, number, key, attempt.IfMatch, attempt.Action, attempt.Request,
            attempt.Reason, draftTag == null ? control.Status : "DRAFT", control.ETag, id, "", at, actor, draftTag);
        result = result with { DecisionDigest = Digest(result) };
        if (attempt.Request is { } body)
        {
            var bytes = vault.Seal($"decision/{id:D}", result);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_quote_v1.customer_decisions
                  (tenant_id,actor_id,command_key,decision_id,quote_id,version_no,revision,plan_id,evidence_id,use_key,action,original)
                VALUES({Tenant},{actor},{key},{id},{root},{number},{control.Revision},{body.PlanId},
                    {body.Evidence.Reference.Id},NULL,{attempt.Action},{bytes})
                """, ct);
        }
        var address = QuoteIssueStoreV1.Address(actor, key);
        var command = ActionRequest(actor, attempt);
        var generation = Guid.NewGuid();
        var material = RandomNumberGenerator.GetBytes(32);
        try
        {
            var envelope = new ActionEnvelope(generation, material, command, headers, ActionMac(generation, material, command));
            var payload = new Protected(vault.Seal($"action-result/{address:D}", result));
            await new Journal(db).Store(ActionOwner, ActionContract, address, actor, vault.Seal($"action-command/{address:D}", envelope),
                payload, [root, environment, id], new { action = result.Action, result.Status, result.VersionNo, result.CommandKey,
                    result.DecisionId, result.DecisionDigest, result.RecordedAt, digest = Digest(payload) }, ct);
        }
        finally { CryptographicOperations.ZeroMemory(material); }
        return result;
    }

    internal async Task<QuoteAcceptanceReceiptV1> Record(QuoteAcceptanceAttemptV1 attempt, QuoteOfferHeadersV1 headers,
        QuotePartnerResultV1 use, QuoteControlV1 control, CancellationToken ct)
    {
        var actor = use.Actor;
        var id = use.Command.EffectId;
        var key = attempt.CommandKey;
        var root = attempt.QuoteId;
        var number = attempt.VersionNo;
        var e = attempt.Request.Evidence;
        var decision = DecisionDigest(root, number, id, e, actor, use.RecordedAt);
        var fact = Fact(id, decision, e.Reference);
        var result = new QuoteAcceptanceReceiptV1(root, number, key, attempt.IfMatch, attempt.Request, control.Status,
            control.ETag, id, decision, fact, use.RecordedAt, actor, use.Command.UseKey, use.Receipt.ReceiptHash);
        var stored = vault.Seal($"decision/{id:D}", result);
        var proof = vault.Seal($"accept-fact/{id:D}/1", fact);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_quote_v1.customer_decisions
              (tenant_id,actor_id,command_key,decision_id,quote_id,version_no,revision,plan_id,evidence_id,use_key,action,original)
            VALUES({Tenant},{actor},{key},{id},{root},{number},{control.Revision},{result.Request.PlanId},
                {e.Reference.Id},{result.UseKey},'ACCEPT',{stored});
            INSERT INTO cp6_quote_v1.acceptance_facts(tenant_id,quote_id,version_no,decision_id,fact_revision,status,original)
            VALUES({Tenant},{root},{number},{id},1,'PROVEN',{proof});
            INSERT INTO cp6_quote_v1.active_acceptances(tenant_id,quote_id,version_no,decision_id,fact_revision)
            VALUES({Tenant},{root},{number},{id},1)
            """, ct);
        var operation = QuoteIssueStoreV1.Address(actor, key);
        var command = Request(actor, result);
        var generation = Guid.NewGuid();
        var material = RandomNumberGenerator.GetBytes(32);
        try
        {
            var input = new Envelope(generation, material, command, headers, Mac(generation, material, command));
            var payload = new Protected(vault.Seal($"accept-result/{operation:D}", result));
            await new Journal(db).Store(Owner, Contract, operation, actor, vault.Seal($"accept-command/{operation:D}", input),
                payload, [root, environment, id, result.UseKey],
                new { action = "ACCEPT", result.DecisionDigest, result.ReceiptHash, fact = fact.Digest,
                    result.CommandKey, result.DecisionId, result.UseKey, result.RecordedAt, digest = Digest(payload) }, ct);
        }
        finally { CryptographicOperations.ZeroMemory(material); }
        return result;
    }
}
