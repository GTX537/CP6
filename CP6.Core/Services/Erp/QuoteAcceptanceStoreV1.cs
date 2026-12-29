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
            LEFT JOIN cp6_quote_v1.active_acceptances a ON (a.tenant_id,a.quote_id,a.version_no,a.decision_id,a.fact_revision)=
                (f.tenant_id,f.quote_id,f.version_no,f.decision_id,f.fact_revision)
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
                AND version_no={first.VersionNo} AND decision_id={first.DecisionId} AND fact_revision={first.Fact.Revision}
            """, ct);
        if (count != 1) throw Corrupt();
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
