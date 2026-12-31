using System.Globalization;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseRequestSourceOwner
{
    internal Task<JsonElement> CreateManual(JsonElement raw, CancellationToken ct)
    {
        var c = Parse<PrManualCommand>(raw);
        var key = Id(c.CommandId);
        var canonical = Canonical(raw);
        return ObserveCommit(key, null, canonical, () => Run(null, true, async (a, t) =>
        {
            var actor = a.Actor.UserId;
            var natural = Text(new { actor, c.ManualSubmissionKey });
            if (await Replay(a, "MANUAL", key, natural, canonical, t) is { } saved) return saved;
            ManualRequest(raw);
            var scope = await Scope(a, c.LegalEntityKey, c.SiteKey, actor, true, t);
            Header(scope, c.RequestDate, c.RequesterRef, c.DepartmentRef);
            var options = await Options(scope, t);
            var lines = new List<SourceLine>();
            foreach (var line in c.Lines)
            {
                lines.Add(await NewSource(line,options,scope,actor,c.ManualSubmissionKey,c.RequestDate,t));
            }
            return await Store(a, scope, "MANUAL", key, natural, Raw(raw), canonical, lines, c.RequestDate, c.RequesterRef,
                c.DepartmentRef, c.Remarks, null, t);
        }, ct));
    }

    private async Task<SourceLine> NewSource(PrDraftLine line,Option[] options,Grant scope,Guid actor,
        string manualSubmissionKey,string requestDate,CancellationToken t)
    {
        var matches = options.Where(o => o.Disclosed && o.Availability == "AVAILABLE" && o.Item == line.ItemKey && o.Uom == line.UomCode && o.Purpose == line.Purpose
            && Equal(o.Technical, line.TechnicalBasis) && Equal(o.Estimate, line.Estimate) && Equal(o.Supplier, line.SuggestedSupplierRef)).ToArray();
        Need(matches.Length == 1, "MANUAL_SOURCE_AUTHORITY_UNRESOLVED");
        var root = Guid.NewGuid();
        var auth = PolicyRef(scope);
        var portion = Canonical(Element(new { actor, manualSubmissionKey, line, authorizationRef = auth,
            optionRef = OptionRef(matches[0], scope), legalEntityKey = scope.Legal, siteKey = scope.Site, requestDate }));
        if (line.SuggestedSupplierRef is { } supplier) await Supplier(scope, supplier, actor, root, portion, matches[0].FinanceContext, t);
        return new(line, Guid.NewGuid(), root, Owner, root.ToString("D"), "1", Local(root), portion, Element(Digest(portion)), auth,
            [new(Guid.NewGuid(), Quantity(line.Quantity), line.Quantity, line.UomCode, Local(root), line.ClientLineKey, auth, 1, 1, OptionRef(matches[0], scope))]);
    }

    private static PrNativeRef PolicyRef(Grant g) => new("Main Procurement Policy", g.Policy.ToString("D"), g.Revision);
    private static PrNativeRef OptionRef(Option o, Grant g) => new("Main Procurement Policy", o.Id.ToString("D"), g.Revision);
    private static void Header(Grant g, string date, PrNativeRef? requester, PrNativeRef? department) =>
        Need(g.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) == date && Equal(g.Requester, requester)
            && Equal(g.Department, department), "MANUAL_SOURCE_AUTHORITY_UNRESOLVED");

    private async Task Supplier(Grant grant, PrNativeRef supplier, Guid actor, Guid root, byte[] portion, Guid? financeContext, CancellationToken ct)
    {
        Need(supplier.Owner == BusinessPartnerWorkspaceV1.DirectoryOwner && Guid.TryParseExact(supplier.Id, "D", out _)
            && long.TryParse(supplier.Version, NumberStyles.None, CultureInfo.InvariantCulture, out _), "BP_REFERENCE_INVALID");
        var consumer = new BpUseSourceRef(BpUseParticipant.PurchaseOwner, root.ToString("D"), "1", Digest(portion).Value, "PURCHASE_NEW_SOURCE");
        var use = new VerifiedBpUseRequest(Tenant, grant.Legal, Guid.Parse(supplier.Id), null, consumer.Purpose, consumer,
            long.Parse(supplier.Version, CultureInfo.InvariantCulture), null, root, actor.ToString("D"), root.ToString("D"));
        OperationsAccessV1? access = null;
        if (financeContext is { } context)
        {
            if (finance == null) throw Error("OWNER_PARTICIPANT_UNPROVEN",503);
            access = new(db,authority,await authority.AuthorityAsync(OperationsOwnerV1.BusinessPartner,"query",ct));
            use = use with { Finance = new(access,finance,context) };
        }
        await new BpUseParticipant(db, protection, clock).EnlistAsync(db.Database.CurrentTransaction!.GetDbTransaction(), use, ct);
        if (access != null) await authority.ValidateFinalAuthorityAsync(access,actor,ct);
    }

    internal Task<JsonElement> Receive(PrPlanningCaller caller, JsonElement raw, CancellationToken ct)
    {
        var c = Parse<PrPlanIntakeCommand>(raw);
        var key = Id(c.ConvertRequestId);
        var canonical = PlanCanonical(c);
        var wireCanonical = Canonical(raw);
        var natural = Text(new PrAllocationQuery(c.SourceAllocationRef, c.SourceAllocationRootKey, c.AllocationGeneration));
        return ObserveCommit(key, c, wireCanonical, () => Run(caller, true, async (a, t) =>
        {
            if (await Replay(a, "PLAN", key, natural, canonical, t) is { } saved) return saved;
            PlanRequest(raw);
            var scope = await Scope(a, c.LegalEntityKey, c.SiteKey, a.Actor.UserId, true, t, true,
                c.DepartmentRef == null ? null : Text(c.DepartmentRef));
            if (planning == null) throw Error("NOT_CONFIGURED", 503);
            var registry = await Registry(a, scope, c.SourceAllocationRef, t);
            ValidateRegistry(registry, c);
            var tx = db.Database.CurrentTransaction!.GetDbTransaction();
            var source = await planning.HoldAndConsumeAsync(tx, Tenant, a.Environment, c, t);
            Need(source != null && ReferenceEquals(source.Transaction, tx) && source.Tenant == Tenant
                && source.Environment == a.Environment, "OWNER_PARTICIPANT_UNPROVEN", 503);
            Need(source!.State == "FIRMED_PURCHASE" && source.SourcePortion.Length > 0 && ValidSourceDigest(source.SourceDigest),
                "PLAN_SOURCE_UNRESOLVED");
            a.RequireUntil(source.ValidUntil);
            using var authorized = JsonDocument.Parse(source.AuthorizedRequest);
            Need(PlanCanonical(PlanRequest(authorized.RootElement)).AsSpan().SequenceEqual(canonical), "PLAN_HEADER_AUTHORITY_UNRESOLVED");
            var conversions = source.Conversions.ToLookup(x => (x.Demand,x.SourceLine));
            Need(source.Conversions.Length == c.Pegging.Length, "PEGGING_QUANTITY_MISMATCH");
            var leaves = c.Pegging.Select(p =>
            {
                var facts = conversions[(p.SourceDemandRef,p.SourceLineKey)].ToArray();
                Need(facts.Length == 1, "PEGGING_QUANTITY_MISMATCH");
                var fact = facts[0];
                var quantity = fact.CanonicalQuantity;
                Need(quantity > 0 && quantity <= Quantity(c.Quantity) && decimal.Round(quantity, 8) == quantity
                    && fact.Numerator > 0 && fact.Denominator > 0 && fact.Evidence != null
                    && (p.UomCode != c.UomCode || fact.Numerator == fact.Denominator)
                    && new System.Numerics.BigInteger(Quantity(p.Quantity) * 100000000m) * fact.Numerator
                     == new System.Numerics.BigInteger(quantity * 100000000m) * fact.Denominator, "PEGGING_QUANTITY_MISMATCH");
                return new Leaf(Guid.NewGuid(), quantity, p.Quantity, p.UomCode, p.SourceDemandRef, p.SourceLineKey, p.MappingEvidenceRef,
                    fact.Numerator, fact.Denominator, fact.Evidence!);
            }).ToArray();
            Need(leaves.Sum(l => l.CanonicalQuantity) == Quantity(c.Quantity), "PEGGING_QUANTITY_MISMATCH");
            var line = new SourceLine(PlanLine(c), Guid.NewGuid(), Guid.NewGuid(), c.SourceAllocationRef.Owner, c.SourceAllocationRootKey,
                c.AllocationGeneration, c.SourceAllocationRef, source.SourcePortion, source.SourceDigest, c.SourceAuthorizationRef, leaves);
            return await Store(a, scope, "PLAN", key, natural, Raw(raw), canonical, [line], c.RequestDate, c.RequesterRef,
                c.DepartmentRef, null, c, t);
        }, ct));
    }

    private async Task<JsonElement> ObserveCommit(Guid key, PrPlanIntakeCommand? plan, byte[] wire, Func<Task<JsonElement>> work, Guid? target = null)
    {
        try { return await work(); }
        catch (OrderPriceCorrectionException e) when (e.Message == "OPERATIONS_OUTCOME_UNKNOWN")
        {
            var recordedAt = Now(clock.GetUtcNow());
            return plan == null
                ? Element(new { commandId = key, outcome = "UNKNOWN", replayed = false, effect = "UNCONFIRMED", resource = (object?)null,
                    errorCode = e.Message, queryRef = ChangeQuery(key,target), recordedAt })
                : Element(new { convertRequestId = key, outcome = "UNKNOWN", replayed = false, plan.SourceAllocationRef, requestDigest = Digest(wire),
                    resultRef = Local(key), prId = (Guid?)null, prNo = (string?)null, lineMappings = (object?)null, errorCode = e.Message,
                    queryRef = Query(key,true), recordedAt, provesNoEffect = false });
        }
    }

    private static byte[] PlanCanonical(PrPlanIntakeCommand c) => Canonical(Element(c with
    {
        Pegging = c.Pegging.OrderBy(p => p?.SourceDemandRef?.Owner, StringComparer.Ordinal).ThenBy(p => p?.SourceDemandRef?.Id, StringComparer.Ordinal)
            .ThenBy(p => p?.SourceDemandRef?.Version, StringComparer.Ordinal).ThenBy(p => p?.SourceLineKey, StringComparer.Ordinal).ToArray()
    }));

    private static bool ValidSourceDigest(JsonElement original)
    {
        string? value;
        if (original.ValueKind == JsonValueKind.String) value = original.GetString();
        else if (original.ValueKind == JsonValueKind.Object)
        {
            var digest = Parse<PrNativeDigest>(original);
            if (digest.Algorithm != "sha256" || string.IsNullOrWhiteSpace(digest.CanonicalizationVersion)) return false;
            value = digest.Value;
        }
        else return false;
        return value != null && System.Text.RegularExpressions.Regex.IsMatch(value,"^[0-9a-f]{64}\\z");
    }

    private async Task<JsonElement?> Replay(Access a, string kind, Guid key, string natural, byte[] canonical, CancellationToken ct)
    {
        // 锁的命名空间仅属于本 Owner。数据库唯一约束同时覆盖不同会话的首次插入。
        foreach (var name in new[] { "slot/" + kind + "/" + natural, "command/" + kind + "/" + key.ToString("D") })
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                SELECT pg_advisory_xact_lock(hashtextextended({Tenant.ToString("D") + "/pur.pr/" + name},0))
                """, ct);
        if (await FindSlot(a.Actor.UserId, kind, key, null, ct) is { } slot)
            return await Original(a, slot, canonical, ct);
        if (await FindSlot(a.Actor.UserId, kind, null, natural, ct) is { } used)
        {
            await Scope(a, used.Legal, used.Site, used.Creator, false, ct, true, used.Department);
            throw Error(kind == "PLAN" ? "SOURCE_ALLOCATION_IDENTITY_CONFLICT" : "INTENT_PAYLOAD_CONFLICT", 409);
        }
        return null;
    }

    private static object FrozenLine(SourceLine l,int number,PrPlanIntakeCommand? plan) =>
        new { prLineId = l.Id, lineNo = number, l.Line.ItemKey,
                l.Line.Quantity, l.Line.UomCode, l.Line.RequiredDate, l.Line.RequiredDateConstraint, l.Line.Purpose, l.Line.TechnicalBasis,
                l.Line.Estimate, l.Line.SuggestedSupplierRef, lineState = "ACTIVE", lineageRefs = Array.Empty<PrNativeRef>(),
                sourceShares = l.Leaves.OrderBy(v => v.Id.ToString("D"),StringComparer.Ordinal).Select(v => new { grantRef = Local(v.Id),
                    l.RootOwner, l.RootKey, generation = l.Generation, sourceBusinessVersion = plan?.PlannedOrderBusinessVersion ?? "1",
                    quantity = v.OriginalQuantity, sourceUom = v.OriginalUom, canonicalQuantity = v.CanonicalQuantity.ToString("F8",CultureInfo.InvariantCulture),
                    canonicalUom = l.Line.UomCode, conversionEvidenceRef = v.ConversionEvidence, conversionNumerator = v.Numerator.ToString(CultureInfo.InvariantCulture),
                    conversionDenominator = v.Denominator.ToString(CultureInfo.InvariantCulture), conversionAlgorithm = "EXACT_RATIONAL_V1",
                    l.Line.TechnicalBasis, provenance = new { owner = l.RootOwner, sourceKind = plan == null ? "MANUAL" : "PLAN_ALLOCATION",
                        sourceId = l.Source.Id, sourceLineId = v.SourceLine, authorizationScopeId = l.Authorization.Id } }) };

    private async Task InsertSource(Guid pr,long revision,int number,SourceLine line,CancellationToken ct)
    {
        var input = line.Line;
        var qty = Quantity(input.Quantity);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_main_owner_v1.pr_lines VALUES({Tenant},{pr},{revision},{line.Id},{number},{input.ItemKey},{input.UomCode},{qty},CAST({Text(input)} AS jsonb));
            INSERT INTO cp6_main_owner_v1.pr_roots VALUES({Tenant},{line.Root},{line.RootOwner},{line.RootKey},{line.Generation},
                CAST({Text(line.Source)} AS jsonb),{qty},{input.UomCode},{line.Portion},{Raw(line.OriginalDigest)});
            """, ct);
        foreach (var leaf in line.Leaves)
        {
            var provenance = Text(new { sourceDemandRef = leaf.Demand, sourceLineKey = leaf.SourceLine,
                quantity = leaf.OriginalQuantity, uomCode = leaf.OriginalUom, mappingEvidenceRef = leaf.Mapping, authorizationRef = line.Authorization });
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_main_owner_v1.pr_shares(tenant_id,grant_id,root_id,quantity,uom,provenance)
                    VALUES({Tenant},{leaf.Id},{line.Root},{leaf.CanonicalQuantity},{input.UomCode},CAST({provenance} AS jsonb));
                INSERT INTO cp6_main_owner_v1.pr_assignments VALUES({Tenant},{pr},{revision},{line.Id},{leaf.Id});
                """, ct);
        }
    }

    private async Task<JsonElement> Store(Access a, Grant scope, string kind, Guid command, string natural,
        byte[] raw, byte[] canonical, IReadOnlyList<SourceLine> lines, string date, PrNativeRef? requester, PrNativeRef? department,
        string? remarks, PrPlanIntakeCommand? plan, CancellationToken ct)
    {
        var pr = Guid.NewGuid();
        var number = await AllocateNumber(date,ct);
        var revision = Canonical(Element(new { scope = new { environmentId = a.Environment, tenantId = Tenant }, prId = pr,
            businessRevision = "1", legalEntityKey = scope.Legal, siteKey = scope.Site, requesterRef = requester, departmentRef = department,
            requestDate = date, remarks, lines = lines.Select((l, i) => FrozenLine(l,i+1,plan)) }));
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_main_owner_v1.pr_heads(tenant_id,pr_id,pr_no,creator,legal,site,department,business_revision)
              VALUES({Tenant},{pr},{number},{a.Actor.UserId},{scope.Legal},{scope.Site},CAST({(department == null ? null : Text(department))} AS jsonb),1);
            INSERT INTO cp6_main_owner_v1.pr_revisions VALUES({Tenant},{pr},1,{revision},CAST({Text(Digest(revision))} AS jsonb));
            """, ct);

        var mappings = new List<object>();
        var n = 0;
        foreach (var line in lines)
        {
            await InsertSource(pr,1,++n,line,ct);
            foreach (var leaf in line.Leaves)
            {
                mappings.Add(new { sourceLineKey = leaf.SourceLine, sourceDemandRef = leaf.Demand, prLineId = line.Id,
                    grantRef = Local(leaf.Id), quantity = leaf.OriginalQuantity, uomCode = leaf.OriginalUom });
            }
        }
        var recordedAt = Now(clock.GetUtcNow());
        var result = plan == null
            ? Element(new { commandId = command, outcome = "SUCCEEDED", replayed = false, effect = "PR_DRAFT_CREATED",
                resource = new { kind = "REQUEST", id = pr, businessRevision = "1", rowVersion = RowVersion(pr,1) },
                errorCode = (string?)null, recordedAt, queryRef = Query(command, false) })
            : Element(new { convertRequestId = command, outcome = "SUCCEEDED", replayed = false, plan.SourceAllocationRef,
                requestDigest = Digest(Canonical(JsonDocument.Parse(raw).RootElement)), resultRef = Local(command), prId = pr, prNo = number, lineMappings = mappings,
                errorCode = (string?)null, queryRef = Query(command, true), recordedAt, provesNoEffect = false });
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_main_owner_v1.pr_slots VALUES({Tenant},{a.Actor.UserId},{kind},{command},CAST({natural} AS jsonb),{pr},{raw})
            """, ct);
        if (plan != null)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_main_owner_v1.pr_outbox VALUES({Tenant},{command},{pr},{Canonical(result)})
                """, ct);
        await new MainOwnerOperationJournalV1(db).Store(Journal(a.Environment, a.Actor.UserId, kind), plan == null ? Manual : PlanSchema,
            command, a.Actor.UserId, canonical, result, [pr], new { action = "PR_DRAFT_CREATED", tenant = Tenant,
                actor = a.Actor.UserId, effectiveActor = a.Actor.UserId, pr, command, kind, recordedAt, inputDigest = Digest(canonical) }, ct);
        Need(scope.Until > clock.GetUtcNow(), "NOT_AUTHORIZED", 403);
        return result;
    }

    private async Task<string> AllocateNumber(string date,CancellationToken ct)
    {
        var day = DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var seq = (await db.Database.SqlQuery<long>($"""
            INSERT INTO cp6_main_owner_v1.pr_numbers AS n(tenant_id,business_date,last_number) VALUES({Tenant},{day},1)
            ON CONFLICT(tenant_id,business_date) DO UPDATE SET last_number=n.last_number+1 RETURNING last_number AS "Value"
            """).ToArrayAsync(ct)).Single();
        var number = FormattableString.Invariant($"PR3-{day:yyyyMMdd}-{seq:D4}");
        Need(number.Length <= 20, "NUMBER_RANGE_EXHAUSTED", 503);
        return number;
    }
}
