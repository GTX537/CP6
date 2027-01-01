using System.Globalization;
using System.Runtime.ExceptionServices;
using CP6.Core.Services.ErpIntegration;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Core.Services.Erp;

public sealed partial class FormalQuoteOwnerV1
{
    internal sealed record OrderPreviewTerms(DateTimeOffset ValidUntil, Guid? RenewalId, Guid? AcceptedRenewalId);

    internal Task<QuoteIntentCommandV1> PreviewOrderSource(Guid root, long version, QuoteOrderSourcePreviewInputV1 input,
        QuoteOfferHeadersV1 headers, CancellationToken ct)
    {
        var (key, control, _) = IntentCommandHeaders(headers, false);
        if (input == null || input.OrderIntentId == Guid.Empty || input.ExpectedPlanId == Guid.Empty ||
            input.MappingRenewalId == Guid.Empty || !Code(input.SalesOrganization, 10)) throw Invalid("QUOTE_COMMAND_INVALID", 400);
        var attempt = new QuoteIntentAttemptV1(root, version, null, key, control, null, null, null, input);
        return OfferRun((s, token) => PreviewCommand(s, attempt, headers, token), ct, intent: IntentAccess.Write);
    }

    private async Task<QuoteIntentCommandV1> PreviewCommand(OfferSession s, QuoteIntentAttemptV1 attempt,
        QuoteOfferHeadersV1 headers, CancellationToken ct)
    {
        var check = await CheckOrder(s, attempt, false, ct);
        if (check.Replay != null) return check.Replay;
        var gate = check.Gate!;
        var actor = gate.Subject.Actor;
        var root = gate.Subject.QuoteId;
        var key = attempt.CommandKey;
        var preview = new QuoteOrderPreviewV1(Guid.NewGuid(), gate.Subject.IntentId, gate.Expected, gate.Plan, gate.Proof);
        var persisted = await gate.Store.SavePreview(actor, root, preview, ct, s.Access);
        if (Digest(persisted.Previews.Single(p => p.PlanId == preview.PlanId)) != Digest(preview))
            throw OriginalUnavailable();
        var reply = new QuoteIntentCommandV1(key, attempt.Action, IntentView(gate.Seal, gate.Intent),
            QuoteOrderSourcePreviewV1.From(preview.PlanId, gate.Subject.SalesOrganization, gate.Seal.Version!.Content, gate.Plan, preview));
        await s.Offers.RecordIntent(actor, attempt, headers, reply, ct);
        s.Access.AtCommit(async last =>
        {
            var original = await s.Offers.OriginalIntent(actor, key, last, own: true) ?? throw OriginalUnavailable();
            if (original.Attempt != attempt || Digest(original.Result) != Digest(reply) ||
                await s.Offers.Control(root, gate.Subject.VersionNo, false, last) != gate.Control) throw OriginalUnavailable();
        });
        return reply;
    }

    private async Task<(QuoteIntentCommandV1? Replay, SalesAdmission? Gate)> CheckOrder(
        OfferSession s, QuoteIntentAttemptV1 attempt, bool adopting, CancellationToken ct)
    {
        var actor = s.Access.ActorId;
        var key = attempt.CommandKey;
        var root = attempt.QuoteId;
        var version = attempt.VersionNo!.Value;
        var observed = await s.Offers.OriginalIntent(actor, key, ct);
        // 先保护审批主体，再争用命令号。等待中若有迟交，只按原件的当前披露权处理。
        string? voters = null;
        ExceptionDispatchInfo? refusal = null;
        if (observed == null)
        {
            try
            {
                var candidate = await Visible(s.Access, await s.Store.Version(root, version, ct), ct);
                voters = await approval.CheckQuoteVoters(candidate.State, ct, orderPreview: true);
            }
            catch (Exception e) when (e is OrderPriceCorrectionException or ScopeAuthorizationExceptionV1 or CommercialProtocolException)
            {
                refusal = ExceptionDispatchInfo.Capture(e);
            }
        }
        if (observed == null || attempt.Order == null)
            await s.Store.Hold("offer-command", QuoteIssueStoreV1.Address(actor, key), ct);
        var saved = await s.Offers.OriginalIntent(actor, key, ct);
        var (seal, control, binding) = await ActionTarget(s, root, version, ct, command: false);
        await ScopedAction(s, seal.State, "order-source.read", ct);
        await ScopedAction(s, seal.State, "source.read", ct);
        var body = attempt.Order is { } input
            ? await PlanInput(actor, root, version, input, ct) : attempt.Preview!;
        var department = await SalesDepartment(s.Access, body.SalesOrganization, false, ct);
        // 这里只定位可读子键，状态和全部行必须在共同门内重放后确定。
        var state = await db.Database.SqlQuery<string>($"""
            SELECT r.state AS "Value" FROM cp6_quote_v1.order_intents i
            JOIN cp6_quote_v1.order_intent_revisions r USING (tenant_id,quote_id,intent_id)
            WHERE i.tenant_id={db.CurrentTenantId} AND i.environment_id={scope.EnvironmentId}
              AND i.quote_id={root} AND i.version_no={version} AND i.intent_id={body.OrderIntentId}
            ORDER BY r.revision DESC LIMIT 1
            """).SingleOrDefaultAsync(ct) ?? throw Missing();
        if (attempt.Order == null && body.ExpectedPlanId is Guid requested &&
            !await IntentStore().OwnsPreview(actor, root, version, body.OrderIntentId, requested, ct)) throw Missing();
        if (saved is { } original)
        {
            if (original.Attempt.QuoteId != root || original.Attempt.VersionNo != version)
                await ReadOrigin(s, binding, ct);
            await DiscloseIntent(s, original.Result, ct);
            if (adopting && attempt.Order == null || original.Attempt != attempt) throw Invalid("COMMAND_KEY_REUSED", 409);
            return (original.Result, null);
        }
        if (observed != null) throw OriginalUnavailable();
        if (await HiddenCommandCollision(s, key, CommandEntry.Intent, ct)) throw Missing();
        if (attempt.Order != null && state == "COMMITTED")
            return (await PriorOrder(s, attempt, ct), null);
        if (!adopting) await ScopedAction(s, seal.State, "order-source.preview", ct);
        await ScopedAction(s, seal.State, "order-source.prepare", ct);
        await SalesDepartment(s.Access, body.SalesOrganization, true, ct);
        s.LockedNewCommand = key;
        await ReadOrigin(s, binding, ct);
        var target = await AcceptanceVersion(s, root, version, ct);
        if (target.Control != control || target.Seal.ETag != seal.ETag) throw Invalid("QUOTE_STALE", 412);
        if (state != "PREPARED") throw Invalid("QUOTE_INTENT_NOT_PREPARED", 409);
        if (attempt.IfMatch != null && attempt.IfMatch != control.ETag) throw Invalid("QUOTE_STALE", 412);
        var until = seal.State.Body.ValidUntilUtc ?? throw OriginalUnavailable();
        if (body.MappingRenewalId != null && !binding.Origin.IsIntake) throw Invalid("QUOTE_COMMAND_INVALID", 400);
        RequireAcceptanceWindow(target.Manifest.Issue.IssuedAt, until, await s.Validation.DatabaseTime(ct));
        var basis = await CurrentAcceptanceBasis(s, target, ct);
        var renewal = body.MappingRenewalId ?? basis.Request.MappingRenewalId;
        if (renewal != null) await ScopedAction(s, seal.State, "customer.decide", ct);
        s.Validation.Preview = new(until, body.MappingRenewalId, basis.Request.MappingRenewalId);
        if (refusal != null)
        {
            // 预读时的审批人异常不能越过经办人的文档、客户证据、受理与伙伴读门。
            await DisclosePartner(s, basis.Use, ct, audit: true);
            await s.Validation.Validate(actor, ct);
            refusal.Throw();
        }
        var request = basis.Request with { MappingRenewalId = renewal };
        var cut = await ProtectAcceptance(s, target, new(root, version, key, basis.First.IfMatch, request),
            voters ?? throw BpUseScopeGate.LockUnproven(), null, basis.Plan, basis.Use, false, false, ct, basis.Amendment);
        var fact = basis.Amendment?.Fact ?? basis.First.Fact;
        var inventory = await Impacts(s).HoldCurrent(s.Store, basis.First, ct, fact, basis.Request.Evidence)
            ?? throw Invalid("QUOTE_PREVIEW_FACT_CHANGED", 412);
        var store = IntentStore();
        var book = await store.ReadForPlan(root, ct);
        var revision = book.Intents.SingleOrDefault(i => i.Intent.IntentId == body.OrderIntentId) ?? throw Missing();
        if (revision.State == "COMMITTED" && attempt.Order != null) throw Invalid("QUOTE_ORDER_ALREADY_ADOPTED", 409);
        if (revision.State != "PREPARED") throw Invalid("QUOTE_INTENT_NOT_PREPARED", 409);
        if (attempt.Order != null && attempt.IntentIfMatch != IntentTag(revision.Intent.IntentId, revision.Revision))
            throw Invalid("QUOTE_STALE", 412);
        var intent = revision.Intent;
        if (intent.VersionNo != version || intent.DecisionId != basis.First.DecisionId ||
            intent.DecisionDigest != basis.First.DecisionDigest) throw OriginalUnavailable();
        CheckAdoptions(inventory, book);
        var expected = await PreviewVector(s, target, basis, revision, inventory, cut.Vector, voters, ct);
        var prior = body.ExpectedPlanId is Guid planId
            ? book.Previews.SingleOrDefault(p => p.PlanId == planId && p.IntentId == intent.IntentId &&
                p.Sales?.Subject.Actor == actor) ?? throw Missing() : null;
        if (prior != null) RequireSameBasis(prior, expected, book.Set.AllocationSetRevision);
        var content = seal.State.Version!.Content;
        var plan = Allocate(content, book.Set, intent.Lines);
        if (prior != null) QuoteOrderSourcePreviewV1.RequireSameAllocation(prior.Plan, plan);
        var subject = new QuoteSalesSubjectV1(db.CurrentTenantId, scope.EnvironmentId, actor, root, version,
            intent.SealDigest, intent.IntentId, revision.Revision, expected.IntentDigest, body.SalesOrganization,
            department, Digest(plan));
        s.Validation.LimitSales(until);
        var gate = new SalesAdmission(this, Native, s.Access, s.Validation, store, s.Offers, subject, seal.State, control,
            revision, expected, plan, prior, basis.First, basis.Request.Evidence, basis.Use, binding, adopting);
        activeSales = gate;
        if (salesCreation is SalesOrderDraftOwnerV1 participant) participant.BindQuote(gate);
        if (adopting && salesCreation is not SalesOrderDraftOwnerV1) throw Invalid("ORDER_PARTICIPANT_UNPROVEN", 503);
        var proof = await HoldSalesCreation(s, subject, ct);
        if (prior != null && !proof.SameBasis(prior.Sales)) throw Invalid("QUOTE_SALES_CREATION_CHANGED", 412);
        gate.Proof = proof;
        return (null, gate);
    }

    private async Task<Guid> SalesDepartment(OperationsAccessV1 access, string organization, bool create, CancellationToken ct)
    {
        var grant = await access.ActionAsync("order", create ? "add" : "query", ct);
        grant.RequirePriceRead();
        grant.RequireAmountRead();
        if (create)
        {
            grant.RequirePriceWrite();
            grant.RequireAmountWrite();
        }
        var department = await db.Database.SqlQuery<Guid?>($"""
            SELECT department_id AS "Value" FROM cp6_order_owner_v1.department_mappings
            WHERE tenant_id={db.CurrentTenantId} AND enabled AND code={organization}
            """).SingleOrDefaultAsync(ct) ?? throw Missing();
        if (!await PostgreSqlOrganizationV1.Healthy(db).AnyAsync(d => d.Id == department, ct) ||
            !await grant.CanAccessEstimateDraft(access.ActorId, department, ct)) throw Missing();
        return department;
    }

    internal static bool ProvesSalesCreation(QuoteSalesProofV1? proof, QuoteSalesSubjectV1 subject) =>
        proof is { Eligible: true } && SalesProofFor(proof, subject);

    private static bool SalesProofFor(QuoteSalesProofV1 proof, QuoteSalesSubjectV1 subject) =>
        proof is { Owner: SalesOrderDraftOwnerV1.Owner, HeldUntilCommit: true } &&
        proof.Subject == subject && proof.ProofId != Guid.Empty && Code(proof.Version) && Hash(proof.Digest) &&
        proof.ValidUntil.Offset == TimeSpan.Zero && proof.ValidUntil != default;

    private async Task<QuoteSalesProofV1> HoldSalesCreation(OfferSession s, QuoteSalesSubjectV1 subject, CancellationToken ct)
    {
        if (salesCreation == null) throw Invalid("QUOTE_SALES_CREATION_UNPROVEN", 503);
        var proof = await salesCreation.ReadAsync(db, Native, subject, true, ct);
        await EngineeringQuoteStoreV1.RequireCommitted(db, ct);
        if (proof == null || !SalesProofFor(proof, subject)) throw Invalid("QUOTE_SALES_CREATION_UNPROVEN", 503);
        // 拒绝也必须来自本次准确、有效的销售原件。缺证或过期不能替销售方作决定。
        if (!proof.Eligible)
        {
            if (await s.Validation.DatabaseTime(ct) >= proof.ValidUntil) throw Invalid("QUOTE_SALES_CREATION_EXPIRED", 412);
            throw Invalid("QUOTE_SALES_CREATION_DENIED", 409);
        }
        s.Access.AtCommit(async last =>
        {
            if (await salesCreation.ReadAsync(db, Native, subject, false, last) != proof)
                throw Invalid("QUOTE_SALES_CREATION_CHANGED", 412);
        });
        s.Validation.SourceTerms += at =>
        {
            if (at >= proof.ValidUntil) throw Invalid("QUOTE_SALES_CREATION_EXPIRED", 412);
        };
        return proof;
    }

    internal static void CheckAdoptions(QuoteFactImpactV1.Inventory inventory, QuoteOrderBookV1 book)
    {
        // 销售采用和配额是同一笔经济量的两侧，不能相加，也不能在缺一侧时取另一侧。
        var ids = book.Set.Allocations.Where(a => a.VersionNo == inventory.VersionNo)
            .Select(a => a.AllocationId).ToHashSet();
        var claims = book.Claims.Where(c => ids.Contains(c.AllocationId))
            .Select(c => new QuoteFactImpactV1.Use(c.OrderId, c.ReceiptId, c.AllocationId, c.SourceDigest));
        if (ids.Count != inventory.Orders.Length ||
            !claims.OrderBy(c => c.AllocationId).SequenceEqual(inventory.Orders.OrderBy(o => o.AllocationId)))
            throw Invalid("QUOTE_ADOPTIONS_UNPROVEN", 409);
    }

    private async Task<QuoteOrderVectorV1> PreviewVector(OfferSession s, AcceptanceTarget target, CurrentBasis basis,
        QuoteIntentRevisionV1 intent, QuoteFactImpactV1.Inventory inventory, string proof, string voters, CancellationToken ct)
    {
        var seal = target.Seal.State.Version!;
        var version = seal.Content;
        var review = version.Review;
        var fact = basis.Amendment?.Fact ?? basis.First.Fact;
        var head = (await s.Store.Head(version.QuoteId, ct) ?? throw OriginalUnavailable()).Receipt.State;
        var rootRevision = await Acceptances(s).RootRevision(head, ct);
        var bp = basis.Use.Receipt.Bp;
        if (review.Envelope is not { } decision || review.Application is not { } application ||
            !long.TryParse(decision.Sequence, NumberStyles.None, CultureInfo.InvariantCulture, out var sequence) ||
            !long.TryParse(application.ReceiptRevision, NumberStyles.None, CultureInfo.InvariantCulture, out var receipt) ||
            !long.TryParse(bp.Revision, NumberStyles.None, CultureInfo.InvariantCulture, out var bpRevision) ||
            s.ScopeSnapshot == null) throw OriginalUnavailable();
        var iam = Digest(new { s.Access.ActorId, s.ScopeSnapshot, voters, Orders = await OrderDepartmentScopeV1.Version(db, ct),
            // Q23 的预览动作不授予 Q24 建单权。两处比较同一组实际采用权限及其版本。
            Grants = s.Access.Authorities.Where(a => a.Resource != Resource || a.Action != "order-source.preview")
                .Select(a => new { a.Resource, a.Action, a.Scope, a.Source.SourcePermissionVersion,
                a.Source.RegistryVersion, a.OrganizationVersion }).Distinct().OrderBy(a => a.Resource, StringComparer.Ordinal)
                .ThenBy(a => a.Action, StringComparer.Ordinal).ToArray() });
        var sources = new List<QuoteSourceStampV1>
        {
            new("QTN", version.Watermark, version.VersionNo, seal.Digest),
            new("BP", bp.ContentHash, bpRevision, Digest(basis.Use.Receipt)),
            new("ORIGIN", basis.Use.Origin.Digest, basis.Use.Origin.Version, Digest(basis.Use.Origin)),
            new("ACCEPTANCE", fact.Digest, fact.Revision, proof)
        };
        if (s.Validation.Mapping is { RenewalId: { } renewal } mapping)
        {
            if (mapping.References is not [.., { Owner: BusinessPartnerWorkspaceV1.DirectoryOwner,
                    Purpose: "ACCOUNT_MAPPING_RENEWAL", Version: "1" } selected] ||
                selected.Id != renewal.ToString("D") || !Hash(selected.Digest)) throw OriginalUnavailable();
            sources.Add(new("MAPPING_RENEWAL", selected.Id, 1, selected.Digest));
        }
        foreach (var line in version.Body.Lines.OrderBy(l => l.LineId))
            if (line.Estimate is { } estimate)
                sources.Add(new($"EST/{line.LineId:D}", estimate.SourceSetDigest, estimate.ControlRevision,
                    Digest(new { estimate, seal.Usages, seal.Corrections })));
        return new(rootRevision, head.Revision, target.Control.ETag, intent.Revision, Digest(intent.Intent),
            fact.Revision, fact.Digest, review.SubmissionId,
            [new(decision.StreamId, sequence, Digest(decision)), new(application.ReceiptId, receipt, Digest(application))],
            Digest(new { Approval = review.Policy, Pricing = version.Sources.Policy }), iam, [.. sources],
            inventory.Revision, Digest(inventory));
    }

    private static void RequireSameBasis(QuoteOrderPreviewV1 prior, QuoteOrderVectorV1 current, long setRevision)
    {
        var before = prior.Expected;
        if (before.FactRevision != current.FactRevision || before.FactDigest != current.FactDigest)
            throw Invalid("QUOTE_PREVIEW_FACT_CHANGED", 412);
        if (prior.Plan.Vector.AllocationSetRevision != setRevision)
            throw Invalid("QUOTE_PREVIEW_ALLOCATION_CHANGED", 412);
        if (before.Sources.SingleOrDefault(x => x.Scope == "MAPPING_RENEWAL") !=
            current.Sources.SingleOrDefault(x => x.Scope == "MAPPING_RENEWAL"))
            throw Invalid("QUOTE_PREVIEW_RENEWAL_CHANGED", 412);
        if (before.IamDigest != current.IamDigest) throw Invalid("QUOTE_PREVIEW_AUTHORITY_CHANGED", 412);
        if (before.PolicyDigest != current.PolicyDigest || !before.ReviewHeads.SequenceEqual(current.ReviewHeads))
            throw Invalid("QUOTE_PREVIEW_APPROVAL_CHANGED", 412);
        if (Digest(before) != Digest(current)) throw Invalid("QUOTE_PREVIEW_BASIS_CHANGED", 412);
    }
}
