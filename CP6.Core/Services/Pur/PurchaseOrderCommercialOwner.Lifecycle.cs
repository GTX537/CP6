using System.Text.Json;
using CP6.Core.Services.Erp;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.RfqCommercialWire;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseOrderCommercialOwner
{
    internal sealed record ApprovalInput(string SubjectKind, string SubjectId, string ExpectedVersion, RfqRef PolicyRef,
        string Reason, string? ReplacesSubmissionId);
    internal sealed record ApprovalProof(Guid RevisionId, string ContentHash, string Decision, RfqRef DecisionRef, DateTimeOffset ValidThrough);
    internal sealed record ReleaseInput(string ExpectedOrderVersion, string ExpectedRevisionVersion, string ApprovalSubmissionId,
        string RecipientKey, RfqRef DisclosureEvidenceRef);
    internal sealed record Disclosure(Guid RevisionId, string ContentHash, string Supplier, string Recipient, bool Complete,
        bool AllAttachmentsAllowed, DateTimeOffset ValidThrough);
    internal sealed record AckLine(string ScheduleId, string Quantity, string UomCode, string Response, RfqDelivery? ProposedDelivery, string? Reason);
    internal sealed record AckInput(string RevisionId, string ReleasedContentHash, RfqRef SupplierAcknowledgementRef, AckLine[] Lines, string? Notes);
    internal sealed record Statement(Guid ScheduleId, RfqRef ResponseRef, RfqRef? PredecessorResponseRef, string StreamEpoch, long Sequence,
        string Response, string Quantity, string UomCode, string SemanticHash, DateTimeOffset EffectiveAt, RfqRef AuthorityRef, RfqDelivery? ProposedDelivery);
    internal sealed record SupplierProof(Guid OrderId, Guid RevisionId, string Supplier, string ContentHash, Statement[] Responses, DateTimeOffset ValidThrough);
    internal sealed record HeadExpected(string ScheduleId, string HeadId, string ExpectedHeadRevision, RfqRef ResponseRef);
    internal sealed record ConfirmInput(string ExpectedOrderVersion, string RevisionId, string AcknowledgementId,
        string ExpectedAcknowledgementVersion, string[] ScheduleIds, HeadExpected[] ExpectedResponseHeads, RfqRef ConfirmationPolicyRef);
    internal sealed record ConfirmPolicy(Guid RevisionId, string ContentHash, string TimeZone, bool AllowLateRequested, DateTimeOffset ValidThrough,
        bool Permitted, Guid[] AllowedScheduleIds);
    internal sealed record Calendar(string TimeZone, DateOnly From, DateOnly Through, DayOfWeek[] WorkingWeekdays, DateOnly[] Closed, DateOnly[] Open);
    private sealed record Approval(ApprovalInput Input, string Hash, ApprovalProof Proof, RfqRef[] Evidence);
    private sealed record Release(string Hash, Guid ApprovalId, string Recipient, Guid DispatchKey, RfqRef[] Evidence);
    private sealed record Ack(AckInput Input, Statement[] Statements, RfqRef[] Evidence);
    private sealed record Assessment(Guid ScheduleId, string OriginalSnapshotHash, DateTimeOffset ConfirmedAt,
        DateOnly? AnchorLocalDate, DateOnly? ResolvedDate, RfqRef? CalendarRef, string Result, string? Reason = null);
    private sealed record Confirmed(Guid AcknowledgementId, Guid[] ScheduleIds, HeadExpected[] ResponseHeadBindings, Assessment[] Assessments, RfqRef[] Evidence);

    private static RfqRef[] Provenance(params RfqRef[] references) => references.Distinct()
        .OrderBy(r => r.Owner, StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal).ThenBy(r => r.Version, StringComparer.Ordinal).ToArray();

    private async Task<Effect> ApplyLifecycle(Access a, Header order, string action, byte[] raw, CancellationToken ct)
    {
        var site = a.At(order.SiteKey);
        var content = await Content(order, ct);
        var contentHash = Hash(Canonical(content));
        var events = await Events(order.Id, ct);
        var issued = events.SingleOrDefault(e => e.Kind == "PO_RELEASED");
        var ordinal = events[^1].Ordinal + 1;
        async Task<Effect> Record(string kind, string name, object body, RfqRef[] refs, int status = 201, string? topic = null)
        {
            var id = await Append(order.Id, order.Revision, ordinal, name, body, topic, ct);
            return new(order, kind, kind == "REVISION" ? order.Revision : id, 1, name, status, refs, body);
        }
        switch (action)
        {
            case "approval.submit":
                {
                    var input = Parse<ApprovalInput>(raw);
                    Require(input.SubjectKind == "PO_RELEASE" && Id(input.SubjectId) == order.Revision &&
                        input.ExpectedVersion == Version(order.Revision) && !string.IsNullOrWhiteSpace(input.Reason) &&
                        input.PolicyRef.Owner == "PO_RELEASE_POLICY" && issued == null, "PO_APPROVAL_SUBJECT_CONFLICT", 409);
                    var fact = await ReadEvidence(a, site, input.PolicyRef, true, ct);
                    var proof = Parse<ApprovalProof>(fact.Body);
                    Require(proof.RevisionId == order.Revision && proof.ContentHash == contentHash &&
                        proof.Decision is "APPROVED" or "NOT_REQUIRED_WITH_POLICY" or "PENDING" or "REJECTED" &&
                        proof.ValidThrough > clock.GetUtcNow(), "PO_APPROVAL_POLICY_MISSING");
                    a.Pin(proof.ValidThrough);
                    await ReadEvidence(a, site, proof.DecisionRef, false, ct);
                    var submissions = events.Where(e => e.Kind == "APPROVAL_RECORDED").ToArray();
                    foreach (var ev in submissions)
                    {
                        var prior = Parse<Approval>(ev.Body);
                        if (prior.Input.PolicyRef == input.PolicyRef && prior.Hash == contentHash)
                            return new(order, "APPROVAL", ev.Id, 1, "APPROVAL_RECORDED", 200, prior.Evidence, prior);
                    }
                    var previous = submissions.LastOrDefault();
                    Require(previous == null ? input.ReplacesSubmissionId == null :
                        input.ReplacesSubmissionId != null && Id(input.ReplacesSubmissionId) == previous.Id,
                        "PO_APPROVAL_SUBJECT_CONFLICT", 409);
                    var refs = Provenance(input.PolicyRef, proof.DecisionRef);
                    return await Record("APPROVAL", "APPROVAL_RECORDED", new Approval(input, contentHash, proof, refs), refs,
                        proof.Decision == "PENDING" ? 202 : 200);
                }
            case "release":
                {
                    if (!a.Can("attachment.disclose")) throw Missing();
                    var input = Parse<ReleaseInput>(raw);
                    Require(issued == null && input.ExpectedOrderVersion == Version(events[^1].Id) && input.ExpectedRevisionVersion == Version(order.Revision),
                        "PO_REVISION_CONFLICT", 409);
                    var approval = events.SingleOrDefault(e => e.Id == Id(input.ApprovalSubmissionId) && e.Kind == "APPROVAL_RECORDED") ?? throw Missing();
                    Require(approval.Id == events.Last(e => e.Kind == "APPROVAL_RECORDED").Id, "PO_APPROVAL_NOT_CURRENT", 409);
                    var original = Parse<Approval>(approval.Body);
                    var proof = Parse<ApprovalProof>((await ReadEvidence(a, site, original.Input.PolicyRef, true, ct)).Body);
                    Require(proof == original.Proof && proof.RevisionId == order.Revision && proof.ContentHash == contentHash &&
                        proof.Decision is "APPROVED" or "NOT_REQUIRED_WITH_POLICY" && proof.ValidThrough > clock.GetUtcNow(), "PO_APPROVAL_NOT_CURRENT", 409);
                    Require(input.DisclosureEvidenceRef.Owner == "PO_DISCLOSURE", "PO_DISCLOSURE_REQUIRED");
                    var disclosure = Parse<Disclosure>((await ReadEvidence(a, site, input.DisclosureEvidenceRef, true, ct)).Body);
                    Require(disclosure.Complete && disclosure.AllAttachmentsAllowed && disclosure.RevisionId == order.Revision &&
                        disclosure.ContentHash == contentHash && disclosure.Supplier == order.Supplier && disclosure.Recipient == Key(input.RecipientKey)
                        && disclosure.ValidThrough > clock.GetUtcNow(), "PO_DISCLOSURE_REQUIRED");
                    a.Pin(proof.ValidThrough);
                    a.Pin(disclosure.ValidThrough);
                    await CheckCommitment(a, order, ct);
                    var refs = Provenance([.. original.Evidence, input.DisclosureEvidenceRef]);
                    return await Record("REVISION", "PO_RELEASED", new Release(contentHash, approval.Id, input.RecipientKey, Guid.NewGuid(), refs), refs, 200, "PO_DISPATCH");
                }
            case "confirmation.record":
                {
                    var input = Parse<AckInput>(raw);
                    Require(issued != null && Id(input.RevisionId) == order.Revision && input.ReleasedContentHash == contentHash &&
                        input.SupplierAcknowledgementRef.Owner == "PO_SUPPLIER_RESPONSE" && input.Lines.Length > 0, "PO_ACK_REVISION_CONFLICT", 409);
                    var proof = Parse<SupplierProof>((await ReadEvidence(a, site, input.SupplierAcknowledgementRef, false, ct)).Body);
                    Require(proof.OrderId == order.Id && proof.Supplier == order.Supplier && proof.RevisionId == order.Revision &&
                        proof.ContentHash == contentHash && proof.Responses.Length == input.Lines.Length &&
                        proof.ValidThrough > clock.GetUtcNow(), "PO_ACK_EVIDENCE_INVALID");
                    a.Pin(proof.ValidThrough);
                    var byId = content.Lines.SelectMany(l => l.Schedules).ToDictionary(s => s.Id);
                    var seen = new HashSet<Guid>();
                    var material = new List<RfqRef> { input.SupplierAcknowledgementRef };
                    foreach (var line in input.Lines)
                    {
                        var id = Id(line.ScheduleId);
                        Require(seen.Add(id) && byId.ContainsKey(id), "PO_ACK_SCOPE_INVALID");
                        var matching = proof.Responses.Where(s => s.ScheduleId == id).ToArray();
                        Require(matching is [var p] && p.Response is "ACCEPTED" or "COUNTEROFFER" or "WITHDRAWN" or "REJECTED" &&
                            p.Sequence > 0 && !string.IsNullOrWhiteSpace(p.StreamEpoch) && !string.IsNullOrWhiteSpace(p.SemanticHash) &&
                            p.Response == line.Response && Number(p.Quantity, 19, 6) == Number(line.Quantity, 19, 6) &&
                            line.UomCode == p.UomCode && line.UomCode == byId[id].UomCode && p.EffectiveAt <= clock.GetUtcNow() &&
                            (p.Sequence == 1) == (p.PredecessorResponseRef == null) && (p.Response != "WITHDRAWN" || p.PredecessorResponseRef != null) &&
                            p.SemanticHash == ResponseHash(order.Supplier, order.Revision, contentHash, p) &&
                            Canonical(p.ProposedDelivery).SequenceEqual(Canonical(line.ProposedDelivery)), "PO_ACK_EVIDENCE_INVALID");
                        var statement = matching.Single();
                        material.Add(statement.ResponseRef);
                        material.Add(statement.AuthorityRef);
                        if (statement.PredecessorResponseRef != null) material.Add(statement.PredecessorResponseRef);
                    }
                    foreach (var ev in events.Where(e => e.Kind == "SUPPLIER_RESPONSE_RECORDED"))
                    {
                        var prior = Parse<Ack>(ev.Body);
                        if (prior.Input.SupplierAcknowledgementRef == input.SupplierAcknowledgementRef)
                            return new(order, "ACKNOWLEDGEMENT", ev.Id, 1, "SUPPLIER_RESPONSE_RECORDED", 200, prior.Evidence, prior);
                    }
                    var refs = Provenance(material.ToArray());
                    foreach (var reference in refs) await ReadEvidence(a, site, reference, false, ct);
                    var normalized = input with { Lines = input.Lines.OrderBy(l => Id(l.ScheduleId)).ToArray() };
                    var response = await Record("ACKNOWLEDGEMENT", "SUPPLIER_RESPONSE_RECORDED",
                        new Ack(normalized, proof.Responses.OrderBy(s => s.ScheduleId).ToArray(), refs), refs);
                    var confirmedHeads = events.Where(e => e.Kind == "CONFIRMATION_APPLIED")
                        .SelectMany(e => Parse<Confirmed>(e.Body).ResponseHeadBindings).ToArray();
                    if (confirmedHeads.Length > 0)
                    {
                        var before = ResponseHeads(events);
                        var after = ResponseHeads(await Events(order.Id, ct));
                        var changed = confirmedHeads.Where(binding =>
                        {
                            var schedule = Id(binding.ScheduleId);
                            return seen.Contains(schedule) && before.TryGetValue(schedule, out var prior) &&
                                prior.State == "CURRENT" && prior.Response?.ResponseRef == binding.ResponseRef &&
                                (after[schedule].State != "CURRENT" || after[schedule].Response?.ResponseRef != binding.ResponseRef);
                        }).ToArray();
                        if (changed.Length > 0)
                            await Append(order.Id, order.Revision, ordinal + 1, "SUPPLIER_COMMITMENT_CHANGED",
                                new { acknowledgementId = response.Resource, responseHeadBindings = changed, evidence = refs },
                                "SUPPLIER_COMMITMENT_CHANGED", ct);
                    }
                    return response;
                }
            case "confirmation.apply":
                {
                    var input = Parse<ConfirmInput>(raw);
                    var ack = events.SingleOrDefault(e => e.Id == Id(input.AcknowledgementId) && e.Kind == "SUPPLIER_RESPONSE_RECORDED") ?? throw Missing();
                    Require(issued != null && input.ExpectedOrderVersion == Version(events[^1].Id) && Id(input.RevisionId) == order.Revision &&
                        input.ExpectedAcknowledgementVersion == Version(ack.Id), "PO_REVISION_CONFLICT", 409);
                    var recorded = Parse<Ack>(ack.Body);
                    Require(input.ConfirmationPolicyRef.Owner == "PO_CONFIRMATION_POLICY", "PO_CONFIRMATION_POLICY_REQUIRED");
                    var policy = Parse<ConfirmPolicy>((await ReadEvidence(a, site, input.ConfirmationPolicyRef, true, ct)).Body);
                    Require(policy.Permitted && policy.RevisionId == order.Revision && policy.ContentHash == contentHash && policy.ValidThrough > clock.GetUtcNow(),
                        "PO_CONFIRMATION_POLICY_REQUIRED");
                    a.Pin(policy.ValidThrough);
                    var selected = input.ScheduleIds.Select(Id).Order().ToArray();
                    Require(selected.Length > 0 && selected.Distinct().Count() == selected.Length && selected.SequenceEqual(
                        input.ExpectedResponseHeads.Select(h => Id(h.ScheduleId)).Order()), "PO_ACK_SCOPE_INVALID");
                    var applied = events.Where(e => e.Kind == "CONFIRMATION_APPLIED").SelectMany(e => Parse<Confirmed>(e.Body).ScheduleIds).ToHashSet();
                    Require(!selected.Any(applied.Contains), "PO_ALREADY_CONFIRMED", 409);
                    var assessments = new List<Assessment>();
                    var refs = new List<RfqRef> { recorded.Input.SupplierAcknowledgementRef, input.ConfirmationPolicyRef };
                    var heads = ResponseHeads(events);
                    foreach (var id in selected)
                    {
                        var expected = input.ExpectedResponseHeads.Single(h => Id(h.ScheduleId) == id);
                        Require(policy.AllowedScheduleIds.Contains(id), "PO_CONFIRMATION_POLICY_REQUIRED");
                        var head = heads.GetValueOrDefault(id) ?? throw Error("PO_ACK_CHAIN_UNPROVEN", 409);
                        Require(head.State == "CURRENT", "PO_ACK_CHAIN_UNPROVEN", 409);
                        var statement = head.Response!;
                        var original = recorded.Statements.SingleOrDefault(s => s.ScheduleId == id);
                        Require(original != null && original.ResponseRef == statement.ResponseRef && original.SemanticHash == statement.SemanticHash &&
                            Id(expected.HeadId) == head.HeadId && expected.ExpectedHeadRevision == head.HeadRevision &&
                            expected.ResponseRef == statement.ResponseRef && statement.Response == "ACCEPTED", "PO_ACK_SUPERSEDED", 409);
                        refs.Add(await CheckCurrentResponse(a, site, order, contentHash, statement, ct));
                        var line = content.Lines.Single(l => l.Schedules.Any(s => s.Id == id));
                        var schedule = line.Schedules.Single(s => s.Id == id);
                        Require(Number(statement.Quantity, 19, 6) == Number(schedule.Quantity, 19, 6) && statement.UomCode == schedule.UomCode,
                            "PO_SCHEDULE_ACCEPTANCE_INCOMPLETE");
                        Assessment assessment;
                        try { assessment = await Assess(a, site, line, id, statement.EffectiveAt, policy, ct); }
                        catch (OrderPriceCorrectionException ex) when (ex.Message is "PO_DELIVERY_UNRESOLVED" or "PO_DELIVERY_CONFLICT")
                        {
                            assessment = new(id, line.DeliverySnapshotHash, statement.EffectiveAt, null, null, line.Terms.Delivery.CalendarRef, "BLOCKED", ex.Message);
                        }
                        assessments.Add(assessment);
                        if (assessment.CalendarRef != null) refs.Add(assessment.CalendarRef);
                    }
                    var evidence = Provenance(refs.ToArray());
                    await CheckCommitment(a, order, ct);
                    var decision = new Confirmed(ack.Id, selected, input.ExpectedResponseHeads.OrderBy(h => Id(h.ScheduleId)).ToArray(), assessments.ToArray(), evidence);
                    if (assessments.FirstOrDefault(s => s.Result == "BLOCKED") is { } blocked)
                        return (await Record("CONFIRMATION", "CONFIRMATION_BLOCKED", decision, evidence, 200)) with { Rejection = blocked.Reason };
                    return await Record("CONFIRMATION", "CONFIRMATION_APPLIED", decision, evidence, 201, "PO_SUPPLY_CONFIRMED");
                }
            default: throw Error("PO_INVALID_INPUT", 400);
        }
    }

    private async Task CheckCommitment(Access access, Header order, CancellationToken ct)
    {
        var bound = await db.Database.SqlQuery<bool>($"""
            SELECT coalesce(bool_and(s.state='EXECUTED' AND s.version=p.grant_version+2
                AND s.quantity=p.qty AND s.uom=p.uom AND c.expected_version=p.grant_version
                AND c.grant_id=p.grant_id),false) AS "Value"
            FROM cp6_po_v1.portions p JOIN cp6_main_owner_v1.pr_shares s USING(tenant_id,grant_id)
            JOIN cp6_main_owner_v1.pr_claims c USING(tenant_id,claim_id)
            WHERE p.tenant_id={Tenant} AND p.po_id={order.Id} AND p.revision_id={order.Revision}
            """).SingleAsync(ct);
        Require(bound, "SOURCE_VERSION_CONFLICT", 409);
        if (order.Origin == "RFQ")
        {
            var (until, final) = await rfq.CheckPoRelease(Transaction, order.CreationKey, order.Id, ct);
            access.Pin(until);
            access.FinalChecks.Add(final);
        }
        else await ReadAuthorizedOrder(access, order, true, ct);
    }

    private async Task<Assessment> Assess(Access a, Site site, PoCommercialLine line, Guid schedule, DateTimeOffset accepted,
        ConfirmPolicy policy, CancellationToken t)
    {
        var delivery = line.Terms.Delivery;
        Calendar? calendar = null;
        if (delivery.LeadDayKind == "WORKING_DAY" && delivery.CalendarRef != null)
            calendar = Parse<Calendar>((await ReadEvidence(a, site, delivery.CalendarRef, false, t)).Body);
        var result = AssessDelivery(delivery, accepted, policy, calendar, line.RequiredDate, line.RequirementKind);
        return new(schedule, line.DeliverySnapshotHash, accepted, result.Anchor, result.Resolved, delivery.CalendarRef, result.Result);
    }

    internal static (DateOnly Anchor, DateOnly Resolved, string Result) AssessDelivery(RfqDelivery delivery, DateTimeOffset accepted,
        ConfirmPolicy policy, Calendar? calendar, DateOnly? requiredDate, string? requirementKind)
    {
        if (!TimeZoneInfo.TryFindSystemTimeZoneById(policy.TimeZone, out var zone)) throw Error("PO_DELIVERY_UNRESOLVED");
        var local = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(accepted, zone).DateTime);
        DateOnly? calculated = null;
        if (delivery.LeadDays is int days)
        {
            Require(days is >= 0 and <= 3660, "PO_DELIVERY_UNRESOLVED");
            var date = delivery.StartBasis switch
            {
                "PO_CONFIRMED" => local,
                "SPECIFIED_DATE" when delivery.SpecifiedStart.HasValue => delivery.SpecifiedStart.Value,
                _ => throw Error("PO_DELIVERY_UNRESOLVED")
            };
            if (delivery.LeadDayKind == "CALENDAR_DAY") calculated = date.AddDays(days);
            else
            {
                Require(delivery.LeadDayKind == "WORKING_DAY" && delivery.CalendarRef != null, "PO_DELIVERY_UNRESOLVED");
                if (calendar == null) throw Error("PO_DELIVERY_UNRESOLVED");
                Require(calendar.TimeZone == policy.TimeZone && date >= calendar.From && date <= calendar.Through &&
                    !calendar.Open.Intersect(calendar.Closed).Any(), "PO_DELIVERY_UNRESOLVED");
                while (days > 0)
                {
                    Require(date < calendar.Through, "PO_DELIVERY_UNRESOLVED");
                    date = date.AddDays(1);
                    if (calendar.Open.Contains(date) || calendar.WorkingWeekdays.Contains(date.DayOfWeek) && !calendar.Closed.Contains(date)) days--;
                }
                calculated = date;
            }
        }
        if (delivery.PromisedDate.HasValue && calculated.HasValue)
            Require(delivery.JointInterpretation == "SAME_DATE" && calculated == delivery.PromisedDate, "PO_DELIVERY_CONFLICT");
        var resolved = calculated ?? delivery.PromisedDate ?? throw Error("PO_DELIVERY_UNRESOLVED");
        Require(requirementKind == "NONE" && requiredDate == null ||
            requirementKind is "REQUESTED" or "HARD" && requiredDate.HasValue, "PO_DELIVERY_UNRESOLVED");
        var late = resolved > requiredDate;
        Require(!late || requirementKind == "REQUESTED" && policy.AllowLateRequested, "PO_DELIVERY_CONFLICT");
        return (local, resolved, late ? "LATE_REQUESTED" : "MEETS");
    }
}
