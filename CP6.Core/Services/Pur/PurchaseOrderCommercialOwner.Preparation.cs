using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.RfqCommercialWire;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseOrderCommercialOwner
{
    internal sealed record RequiredDelivery(DateOnly? RequiredDate, string Constraint, string DestinationKey, RfqRef[] RequirementEvidenceRefs);
    internal sealed record PreparationLine(string? DraftLineId, string? ItemKey, string? Quantity, string? UomCode,
        RfqTechnical? TechnicalBasis, RequiredDelivery? RequiredDelivery, RfqRef? SourceAuthorizationRef, RfqRef? CommercialEvidenceRef, RfqTerms? ProposedTerms);
    internal sealed record PreparationInput(string? SupplierKey, string SiteKey, string BuyerKey, string OrderKind,
        DateOnly OrderDate, string? Title, string? Remarks, PreparationLine[] Lines);
    internal sealed record PreparationResolution(Guid PreparationId, string InputHash, RfqRef BundleRef, bool Permitted);
    private sealed record PreparationMutation(string ExpectedVersion);
    private sealed record PreparationExecution(string ExpectedVersion, string ExpectedValidatedSnapshotHash);
    private sealed record PreparationRow(Guid Id, Guid VersionId, long Generation, Guid Creator, Guid? Department,
        string Site, string Legal, string Mode, string State, byte[] Body, byte[]? Bundle, string? SnapshotHash, Guid? CreationKey, Guid? PoId);

    private static RfqRef[] DraftRefs(PreparationInput draft) => Provenance(draft.Lines.SelectMany(l =>
        new[]{l.SourceAuthorizationRef,l.CommercialEvidenceRef,l.TechnicalBasis?.EvidenceRef,l.TechnicalBasis?.RevisionRef,
            l.ProposedTerms?.TermsEvidenceRef,l.ProposedTerms?.Tax.PolicyRef,l.ProposedTerms?.Delivery.CalendarRef,l.ProposedTerms?.ZeroPriceEvidenceRef,
            l.ProposedTerms?.Validity.SourceDeclarationRef,l.ProposedTerms?.Validity.ApplicablePolicyRef}
        .Concat(l.RequiredDelivery?.RequirementEvidenceRefs ?? []).Concat(l.ProposedTerms?.Charges.Select(c => c.SourceRef) ?? []))
        .OfType<RfqRef>().ToArray());

    private async Task<PreparationRow> ReadPreparation(Access access, Guid id, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<PreparationRow>($"""
            SELECT id AS "Id",version_id AS "VersionId",generation AS "Generation",creator AS "Creator",department AS "Department",
                site AS "Site",legal AS "Legal",mode AS "Mode",state AS "State",body AS "Body",bundle_ref AS "Bundle",
                snapshot_hash AS "SnapshotHash",creation_key AS "CreationKey",po_id AS "PoId"
            FROM cp6_po_v1.preparations WHERE tenant_id={Tenant} AND id={id} ORDER BY generation DESC LIMIT 1
            """).SingleOrDefaultAsync(ct) ?? throw Missing();
        var site = access.At(row.Site);
        if (site.Legal != row.Legal || site.Mode != row.Mode) throw Missing();
        await CheckScope(access, row.Creator, row.Department, ct);
        foreach (var reference in DraftRefs(Parse<PreparationInput>(row.Body))) await ReadEvidence(access, site, reference, false, ct);
        if (row.Bundle != null)
        {
            var reference = Parse<RfqRef>(row.Bundle);
            var basis = Parse<PoAuthorizedBundle>((await ReadEvidence(access, site, reference, false, ct)).Body);
            await CheckAuthorized(access, site, basis, false, ct);
        }
        if (row.PoId is { } po) await ReadOrder(access, po, ct);
        return row;
    }

    private static object PreparationView(PreparationRow r) => new
    {
        r.Id,
        version = Version(r.VersionId),
        r.State,
        input = Parse<PreparationInput>(r.Body),
        validatedSnapshotHash = r.SnapshotHash,
        r.CreationKey,
        r.PoId,
        authorizedBundleRef = r.Bundle == null ? null : Parse<RfqRef>(r.Bundle)
    };

    internal Task<object> Preparation(Guid id, CancellationToken ct) => Run(false, async (a, t) => PreparationView(await ReadPreparation(a, id, t)), ct);

    private Task SavePreparation(PreparationRow r, CancellationToken ct) => db.Database.ExecuteSqlInterpolatedAsync($"""
        INSERT INTO cp6_po_v1.preparations VALUES({Tenant},{r.Id},{r.VersionId},{r.Generation},{r.Creator},{r.Department},{r.Site},
            {r.Legal},{r.Mode},{r.State},{r.Body},{r.Bundle},{r.SnapshotHash},{r.CreationKey},{r.PoId})
        """, ct);

    private static PreparationInput AssignLines(PreparationInput draft)
    {
        Require(draft.OrderKind is "STANDARD" or "SUBCONTRACT" && draft.Lines.Length <= 200, "PO_INVALID_INPUT", 400);
        var lines = draft.Lines.Select(l => l with { DraftLineId = l.DraftLineId == null ? Guid.NewGuid().ToString("D") : Id(l.DraftLineId).ToString("D") }).ToArray();
        Require(lines.Select(l => l.DraftLineId).Distinct().Count() == lines.Length, "PO_INVALID_INPUT", 400);
        return draft with { Lines = lines };
    }

    private static PreparationInput PatchPreparation(PreparationRow row, byte[] raw)
    {
        var patch = JsonNode.Parse(raw)!.AsObject();
        Require(patch["expectedVersion"] is JsonValue value && value.TryGetValue<string>(out var expected) &&
            expected == Version(row.VersionId), "PO_REVISION_CONFLICT", 409);
        var draft = JsonNode.Parse(row.Body)!.AsObject();
        foreach (var field in patch)
        {
            if (field.Key == "expectedVersion") continue;
            Require(draft.ContainsKey(field.Key), "PO_INVALID_INPUT", 400);
            draft[field.Key] = field.Value?.DeepClone();
        }
        return AssignLines(Parse<PreparationInput>(JsonSerializer.SerializeToUtf8Bytes(draft)));
    }

    private async Task<RfqReply> EditPreparation(Access access, string action, Guid? target, Guid key, byte[] input, byte[] raw, CancellationToken ct)
    {
        PreparationRow row;
        var proofRefs = new List<RfqRef>();
        if (action == "preparation.create")
        {
            var draft = AssignLines(Parse<PreparationInput>(raw));
            var site = access.At(draft.SiteKey);
            if (draft.Lines.Any(l=>l.SourceAuthorizationRef?.Owner=="PR_COMMERCIAL_SELECTION"))
                access.Pin(await pr.EnlistPreparation(Transaction,access.Actor.UserId,key,null,raw,ct));
            else if (Id(draft.BuyerKey) != access.Actor.UserId) throw Missing();
            row = new(Guid.NewGuid(), Guid.NewGuid(), 1, access.Actor.UserId, access.Actor.DeptId, site.SiteKey, site.Legal, site.Mode,
                "DRAFT", Canonical(draft), null, null, null, null);
        }
        else
        {
            await Lock("preparation", target ?? throw Missing(), ct);
            var old = await ReadPreparation(access, target.Value, ct);
            Require(old.State != "CREATED", "PO_PREPARATION_CLOSED", 409);
            if(Parse<PreparationInput>(old.Body).Lines.Any(l=>l.SourceAuthorizationRef?.Owner=="PR_COMMERCIAL_SELECTION"))
            {
                Require(action=="preparation.validate","PO_PREPARATION_CLOSED",409);
                access.Pin(await pr.EnlistPreparation(Transaction,access.Actor.UserId,key,old.Id,raw,ct));
            }
            var site = access.At(old.Site);
            row = old with { VersionId = Guid.NewGuid(), Generation = old.Generation + 1 };
            if (action == "preparation.edit")
            {
                var draft = PatchPreparation(old, raw);
                var newSite = access.At(draft.SiteKey);
                if (Id(draft.BuyerKey) != access.Actor.UserId) throw Missing();
                row = row with
                {
                    Site = newSite.SiteKey,
                    Legal = newSite.Legal,
                    Mode = newSite.Mode,
                    Body = Canonical(draft),
                    State = "DRAFT",
                    Bundle = null,
                    SnapshotHash = null,
                    CreationKey = null
                };
            }
            else
            {
                Require(Parse<PreparationMutation>(raw).ExpectedVersion == Version(old.VersionId), "PO_REVISION_CONFLICT", 409);
                var resolution = await EvidenceAt(access, site, "PO_PREPARATION_RESOLUTION", row.Id.ToString("D"), null, ct);
                var resolved = Parse<PreparationResolution>(resolution.Body);
                Require(resolved.Permitted && resolved.PreparationId == row.Id && resolved.InputHash == Hash(row.Body) &&
                    resolved.BundleRef.Owner == "PO_AUTHORIZED_BUNDLE", "PO_SOURCE_AUTHORIZATION_REQUIRED");
                var basis = Parse<PoAuthorizedBundle>((await ReadEvidence(access, site, resolved.BundleRef, true, ct)).Body);
                proofRefs.Add(new("PO_PREPARATION_RESOLUTION", row.Id.ToString("D"), resolution.Version));
                proofRefs.Add(resolved.BundleRef);
                var draft = Parse<PreparationInput>(row.Body);
                Require(basis.SupplierKey == draft.SupplierKey && basis.SiteKey == draft.SiteKey && basis.Buyer == Id(draft.BuyerKey) &&
                    basis.OrderKind == draft.OrderKind && basis.Lines.Length == draft.Lines.Length, "PO_SOURCE_MAPPING_INCOMPLETE");
                foreach (var line in draft.Lines)
                {
                    var bound = basis.Lines.SingleOrDefault(l => l.DraftLineId == Id(line.DraftLineId!));
                    Require(line.SourceAuthorizationRef != null && line.CommercialEvidenceRef != null && bound != null &&
                        bound.ItemKey == line.ItemKey && bound.UomCode == line.UomCode && line.Quantity != null &&
                        Number(line.Quantity, 19, 6) == Number(bound.Quantity, 19, 6) && basis.CommercialRefs.Contains(line.SourceAuthorizationRef) &&
                        basis.CommercialRefs.Contains(line.CommercialEvidenceRef), "PO_SOURCE_MAPPING_INCOMPLETE");
                    if (line.ProposedTerms != null) Require(Canonical(line.ProposedTerms).SequenceEqual(Canonical(bound!.Terms)), "PO_COMMERCIAL_BASIS_REQUIRED");
                    if (line.RequiredDelivery != null) Require(Canonical(line.RequiredDelivery).SequenceEqual(Canonical(bound!.DeliveryRequirement)) &&
                        line.RequiredDelivery.RequiredDate == bound.RequiredDate && line.RequiredDelivery.Constraint == bound.RequirementKind, "PO_DELIVERY_CONFLICT");
                    if (line.TechnicalBasis != null)
                    {
                        var tech = Parse<RfqTechnicalProof>((await ReadEvidence(access, site, bound!.TechnicalRef, true, ct)).Body);
                        Require(line.TechnicalBasis.ItemKey == tech.ItemKey && line.TechnicalBasis.SiteKey == tech.SiteKey &&
                            line.TechnicalBasis.Purpose == tech.Purpose && line.TechnicalBasis.RevisionRef == tech.RevisionRef &&
                            line.TechnicalBasis.Result == tech.Result && line.TechnicalBasis.EvidenceRef == bound.TechnicalRef, "PO_TECHNICAL_UNPROVEN");
                    }
                }
                await CheckAuthorized(access, site, basis, true, ct);
                row = row with { State = "VALIDATED", Bundle = Canonical(resolved.BundleRef), SnapshotHash = BundleHash(basis), CreationKey = basis.CreationKey };
            }
        }
        var refs = Provenance([.. DraftRefs(Parse<PreparationInput>(row.Body)), .. proofRefs]);
        var scope = access.At(row.Site);
        foreach (var reference in refs) await ReadEvidence(access, scope, reference, false, ct);
        await SavePreparation(row, ct);
        var status = action == "preparation.create" ? 201 : 200;
        var name = action switch { "preparation.create" => "PREPARATION_CREATED", "preparation.edit" => "PREPARATION_SAVED", _ => "PREPARATION_VALIDATED" };
        var body = Canonical(new
        {
            commandId = key,
            targetId = target ?? key,
            outcome = "SUCCEEDED",
            effect = name,
            requestHash = Hash(input),
            resource = new { kind = "PREPARATION", id = row.Id, businessRevision = Seq(row.Generation), version = Version(row.VersionId) },
            data = PreparationView(row)
        });
        await Store(access, key, input, row.Site, null, null, status, body, refs, null, null, ct, preparation: row.Id);
        return new(status, body);
    }
}
