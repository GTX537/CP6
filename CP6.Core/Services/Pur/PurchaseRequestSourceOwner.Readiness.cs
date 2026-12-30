using System.Globalization;
using System.Text.Json;
using CP6.Core.Services.Erp;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseRequestSourceOwner
{
    private sealed record CurrentLine(Guid Id, int Number, string Item, decimal Quantity, string Uom, string Body);
    private sealed record CurrentLeaf(Guid Line, Guid Grant, string State, decimal Quantity, string Uom,
        string RootOwner, string RootKey, string Generation, string Source, string SourceLine, string Authorization,
        bool Balanced, bool UniqueAssignment, Guid? Claim);
    private sealed record ExecutionEvent(Guid Id, byte[] Body);

    // 只观察当前修订。旧读数只用于提示换版，不能决定要读哪个修订，也不授予写权限。
    internal Task<JsonElement> ReadReadiness(Guid pr, string expectedRevision, CancellationToken ct) =>
        Run(null, false, async (access, t) =>
        {
            Fields(access, false, "Request", "Source", "Result");
            Need(access.Grants.Length != 0, "NOT_FOUND", 404);
            var head = await ReadHead(pr, t);
            var grant = await Scope(access, head.Legal, head.Site, head.Creator, false, t, true, head.Department);
            var revision = head.Revision.ToString(CultureInfo.InvariantCulture);
            using var doc = JsonDocument.Parse(head.Body);
            var content = doc.RootElement;
            var scope = content.GetProperty("scope");
            Need(scope.GetProperty("tenantId").GetGuid() == Tenant && scope.GetProperty("environmentId").GetString() == access.Environment
                && content.GetProperty("prId").GetGuid() == pr && content.GetProperty("legalEntityKey").GetString() == head.Legal
                && content.GetProperty("siteKey").GetString() == head.Site, "NOT_FOUND", 404);
            Need(content.GetProperty("businessRevision").GetString() == revision && await db.Database.SqlQuery<bool>($"""
                SELECT digest=CAST({Text(Digest(head.Body))} AS jsonb) AS "Value"
                FROM cp6_main_owner_v1.pr_revisions WHERE tenant_id={Tenant} AND pr_id={pr} AND revision={head.Revision}
                """).SingleAsync(t), "REVISION_UNAVAILABLE", 503);

            var lines = await db.Database.SqlQuery<CurrentLine>($"""
                SELECT line_id AS "Id",line_no AS "Number",item AS "Item",quantity AS "Quantity",uom AS "Uom",body::text AS "Body"
                FROM cp6_main_owner_v1.pr_lines WHERE tenant_id={Tenant} AND pr_id={pr} AND revision={head.Revision} ORDER BY line_no
                """).ToArrayAsync(t);
            var frozen = content.GetProperty("lines").EnumerateArray().ToArray();
            Need(lines.Length > 0 && lines.Length == frozen.Length, "REVISION_UNAVAILABLE", 503);
            var leaves = (await CurrentLeaves(pr, head.Revision, t)).ToLookup(x => x.Line);
            var executions = await ReadExecutions(pr, t);
            var options = head.Kind == "MANUAL" ? await Options(grant, t) : [];
            var planIssue = head.Kind == "PLAN" ? await CheckPlanRegistry(access, grant, pr, t) : null;
            var blockers = new List<string> { "APPROVAL_SOURCE_MISSING" };
            if (head.Approval == "STALE" || expectedRevision.Length != 0 && expectedRevision != revision)
                blockers.Add("REVISION_CHANGED");
            if (head.State is not ("DRAFT" or "REJECTED")) blockers.Add("DOCUMENT_NOT_DRAFT");
            if (head.Approval is not ("NOT_SUBMITTED" or "REJECTED" or "WITHDRAWN" or "STALE"))
                blockers.Add("APPROVAL_NOT_READY");

            return Element(new
            {
                prId = pr, prNo = head.Number, businessRevision = revision, documentState = head.State, approval = head.Approval,
                sourceKind = head.Kind, legalEntityKey = head.Legal, siteKey = head.Site, requestDate = content.GetProperty("requestDate"),
                canSubmit = false, blockers, asOf = Now(clock.GetUtcNow()),
                lines = lines.Select((line, i) => ReadinessLine(line, frozen[i], leaves[line.Id].ToArray(),
                    executions, grant, options, head.Kind, planIssue, revision))
            });
        }, ct);

    // 同一叶在历史修订中可以重复出现，只能有一个当前分配。根量独立核对，不能用连接后的重复行凑平。
    private Task<CurrentLeaf[]> CurrentLeaves(Guid pr, long revision, CancellationToken ct) =>
        db.Database.SqlQuery<CurrentLeaf>($"""
            WITH chosen AS (
                SELECT a.line_id,s.* FROM cp6_main_owner_v1.pr_assignments a
                JOIN cp6_main_owner_v1.pr_shares s USING(tenant_id,grant_id)
                WHERE a.tenant_id={Tenant} AND a.pr_id={pr} AND a.revision={revision}
            ), totals AS (
                SELECT s.root_id,sum(s.quantity) AS qty,bool_and(s.uom=r.uom) AS units
                FROM cp6_main_owner_v1.pr_shares s JOIN cp6_main_owner_v1.pr_roots r USING(tenant_id,root_id)
                WHERE s.tenant_id={Tenant} AND s.root_id IN (SELECT root_id FROM chosen) GROUP BY s.root_id
            )
            SELECT s.line_id AS "Line",s.grant_id AS "Grant",s.state AS "State",s.quantity AS "Quantity",s.uom AS "Uom",
                r.owner AS "RootOwner",r.root_key AS "RootKey",r.generation AS "Generation",r.source_ref::text AS "Source",
                s.provenance->>'sourceLineKey' AS "SourceLine",(s.provenance->'authorizationRef')::text AS "Authorization",
                (totals.qty=r.quantity AND totals.units) AS "Balanced",
                NOT EXISTS (SELECT FROM cp6_main_owner_v1.pr_assignments x JOIN cp6_main_owner_v1.pr_heads h USING(tenant_id,pr_id)
                    WHERE x.tenant_id=s.tenant_id AND x.grant_id=s.grant_id AND x.revision=h.business_revision AND x.pr_id<>{pr})
                    AS "UniqueAssignment",c.claim_id AS "Claim"
            FROM chosen s JOIN cp6_main_owner_v1.pr_roots r USING(tenant_id,root_id) JOIN totals USING(root_id)
            LEFT JOIN cp6_main_owner_v1.pr_claims c ON c.tenant_id=s.tenant_id AND c.grant_id=s.grant_id
                AND c.expected_version=s.version-CASE WHEN s.state='EXECUTED' THEN 2 ELSE 1 END
            ORDER BY s.line_id,s.grant_id
            """).ToArrayAsync(ct);

    private async Task<ILookup<Guid, PoExecution>> ReadExecutions(Guid pr, CancellationToken ct)
    {
        var events = await db.Database.SqlQuery<ExecutionEvent>($"""
            SELECT event_id AS "Id",body AS "Body" FROM cp6_main_owner_v1.pr_outbox
            WHERE tenant_id={Tenant} AND pr_id={pr}
            """).ToArrayAsync(ct);
        var bindings = new List<PoExecution>();
        foreach (var entry in events)
        {
            using var doc = JsonDocument.Parse(entry.Body);
            if (!doc.RootElement.TryGetProperty("state", out var state) || state.GetString() != "EXECUTION_BOUND") continue;
            var binding = RfqCommercialWire.Parse<PoExecution>(entry.Body);
            if (binding.ExecutionEffectId == entry.Id && Guid.TryParse(binding.GrantRef.Id, out _)) bindings.Add(binding);
        }
        return bindings.ToLookup(x => Guid.Parse(x.GrantRef.Id));
    }

    private async Task<string?> CheckPlanRegistry(Access access, Grant grant, Guid pr, CancellationToken ct)
    {
        var raw = await db.Database.SqlQuery<byte[]>($"""
            SELECT request_bytes AS "Value" FROM cp6_main_owner_v1.pr_slots
            WHERE tenant_id={Tenant} AND pr_id={pr} AND source_kind='PLAN'
            """).SingleAsync(ct);
        using var doc = JsonDocument.Parse(raw);
        var request = PlanRequest(doc.RootElement);
        try
        {
            ValidateRegistry(await Registry(access, grant, request.SourceAllocationRef, ct), request);
            return null;
        }
        catch (OrderPriceCorrectionException e) when (e.Message == "OWNER_PROTOCOL_NOT_READY") { return "SOURCE_UNREGISTERED"; }
        catch (OrderPriceCorrectionException e) when (e.Message == "OWNER_CONTEXT_CHANGED") { return "SOURCE_VERSION_CHANGED"; }
    }

    private static string Qty(decimal value) => value.ToString("F8", CultureInfo.InvariantCulture);

    private static object ReadinessLine(CurrentLine row, JsonElement frozen, CurrentLeaf[] leaves,
        ILookup<Guid, PoExecution> executions, Grant grant, Option[] options, string kind, string? planIssue, string revision)
    {
        using var doc = JsonDocument.Parse(row.Body);
        var line = Parse<PrDraftLine>(doc.RootElement);
        Need(row.Id == frozen.GetProperty("prLineId").GetGuid() && row.Number == frozen.GetProperty("lineNo").GetInt32()
            && line.ItemKey == row.Item && line.UomCode == row.Uom && Quantity(line.Quantity) == row.Quantity
            && doc.RootElement.EnumerateObject().Where(p => p.Name != "clientLineKey")
                .All(p => frozen.TryGetProperty(p.Name, out var value) && JsonElement.DeepEquals(p.Value, value)),
            "REVISION_UNAVAILABLE", 503);
        var blockers = new List<string>();
        var basis = line.TechnicalBasis;
        if (basis.Result == "BLOCKED") blockers.Add("TECHNICAL_BASIS_BLOCKED");
        else if (basis.Result is not ("APPLICABLE" or "NOT_APPLICABLE_WITH_BASIS") || basis.EvidenceRef == null
            || basis.Result == "APPLICABLE" && basis.RevisionRef == null || basis.ItemKey != row.Item
            || basis.Purpose != line.Purpose || basis.SiteKey != grant.Site) blockers.Add("TECHNICAL_BASIS_MISSING");
        if (line.RequiredDateConstraint == "UNKNOWN") blockers.Add("DATE_UNKNOWN");
        // 建议供应商不能证明供应资格。甲段没有商业或审批执行权威。
        blockers.Add(line.SuggestedSupplierRef == null ? "SUPPLY_BASIS_MISSING" : "SUPPLY_BASIS_UNVERIFIED");
        if (planIssue != null) blockers.Add(planIssue);
        var shares = frozen.TryGetProperty("sourceShares", out var snapshot) && snapshot.ValueKind == JsonValueKind.Array
            ? snapshot.EnumerateArray().ToArray() : [];
        var byGrant = leaves.ToDictionary(l => l.Grant);
        var seen = new HashSet<Guid>();
        var consistent = shares.Length == leaves.Length && leaves.Sum(l => l.Quantity) == row.Quantity
            && shares.All(s => s.TryGetProperty("grantRef", out var r) && r.TryGetProperty("id", out var key)
                && Guid.TryParse(key.GetString(), out var id) && seen.Add(id) && byGrant.TryGetValue(id, out var leaf)
                && MatchesLeaf(leaf, s, row, executions[id].ToArray(), revision));
        if (kind == "MANUAL" && consistent && CheckManualSource(grant, line, leaves, shares, options) is { } manualIssue)
            blockers.Add(manualIssue);
        if (!consistent) blockers.Add("SHARE_INCONSISTENT");
        else
        {
            if (leaves.Any(s => s.State == "UNKNOWN")) blockers.Add("SHARE_UNKNOWN");
            if (leaves.Any(s => s.State == "BLOCKED")) blockers.Add("SHARE_BLOCKED");
            if (leaves.Any(s => s.State == "RETURNED")) blockers.Add("SHARE_RETURNED");
            if (leaves.Any(s => s.State is "EXECUTED" or "PROTECTED")) blockers.Add("SHARE_IN_USE");
        }
        string? Bucket(string state) => consistent && leaves.All(l => l.State != "UNKNOWN")
            ? Qty(leaves.Where(s => s.State == state).Sum(s => s.Quantity)) : null;

        var estimate = line.Estimate;
        var known = estimate.GetProperty("kind").GetString() == "KNOWN";
        var priceUom = known ? estimate.GetProperty("priceUom").GetString() : null;
        var estimateReason = known ? priceUom == line.UomCode ? null : "ESTIMATE_UOM_MISMATCH"
            : estimate.TryGetProperty("reasonCode", out var reason) ? reason.GetString() : "ESTIMATE_NOT_APPLICABLE";
        return new
        {
            prLineId = row.Id, lineNo = row.Number, line.ItemKey, quantity = Qty(row.Quantity), line.UomCode,
            line.RequiredDate, line.RequiredDateConstraint, technicalResult = basis.Result, suggestedSupplierId = line.SuggestedSupplierRef?.Id,
            @protected = Bucket("PROTECTED"), executed = Bucket("EXECUTED"), remaining = Bucket("FREE"),
            estimateAmount = known ? estimate.GetProperty("amount").GetString() : null,
            currencyCode = known ? estimate.GetProperty("currencyCode").GetString() : null, priceUom, estimateReason, blockers,
            sources = (consistent ? leaves : []).Select(s => new
            {
                grantId = s.Grant, s.RootOwner, s.RootKey, s.Generation, sourceId = ReadRef(s.Source)!.Id,
                sourceLineId = s.SourceLine, quantity = Qty(s.Quantity), s.State
            })
        };
    }

    private static string? CheckManualSource(Grant grant, PrDraftLine line, CurrentLeaf[] leaves, JsonElement[] shares, Option[] options)
    {
        if (leaves.Length == 0) return "SOURCE_UNREGISTERED";
        // 选项只来自查看人的当前政策，不能据此推断其他政策下的登记已失效。
        const string restricted = "SOURCE_VERIFICATION_RESTRICTED";
        if (leaves.Any(l => !SamePolicyRef(ReadRef(l.Authorization), PolicyRef(grant)))) return restricted;
        foreach (var share in shares)
        {
            var reference = Parse<PrNativeRef>(share.GetProperty("conversionEvidenceRef"));
            var option = options.FirstOrDefault(o => SamePolicyRef(reference, OptionRef(o, grant)));
            if (option is { Disclosed: false }) return restricted;
            if (option == null || option.Availability != "AVAILABLE" || option.Item != line.ItemKey
                || option.Uom != line.UomCode || option.Purpose != line.Purpose
                || !Equal(option.Technical, line.TechnicalBasis) || !Equal(option.Estimate, line.Estimate)
                || !Equal(option.Supplier, line.SuggestedSupplierRef)) return "SOURCE_UNREGISTERED";
        }
        return null;
    }

    private static bool SamePolicyRef(PrNativeRef? actual, PrNativeRef expected) =>
        actual != null && actual.Owner == expected.Owner && actual.Version == expected.Version
        && Guid.TryParse(actual.Id, out var id) && id == Guid.Parse(expected.Id);

    private static bool MatchesLeaf(CurrentLeaf leaf, JsonElement share, CurrentLine row, PoExecution[] bindings, string revision)
    {
        var source = ReadRef(leaf.Source);
        var reference = Parse<PrNativeRef>(share.GetProperty("grantRef"));
        var provenance = share.GetProperty("provenance");
        if (!leaf.Balanced || !leaf.UniqueAssignment || leaf.Uom != row.Uom || reference.Owner != Owner || reference.Version != "1"
            || share.GetProperty("canonicalUom").GetString() != leaf.Uom || Quantity(share.GetProperty("canonicalQuantity").GetString()!) != leaf.Quantity
            || share.GetProperty("rootOwner").GetString() != leaf.RootOwner || share.GetProperty("rootKey").GetString() != leaf.RootKey
            || share.GetProperty("generation").GetString() != leaf.Generation || source?.Owner != leaf.RootOwner
            || provenance.GetProperty("sourceId").GetString() != source.Id || provenance.GetProperty("sourceLineId").GetString() != leaf.SourceLine
            || provenance.GetProperty("authorizationScopeId").GetString() != ReadRef(leaf.Authorization)?.Id) return false;
        if (leaf.State == "EXECUTED")
            return bindings is [var effect] && effect.GrantRef.Owner == Owner && effect.GrantRef.Version == revision
                && effect.ClaimId == leaf.Claim && effect.ClaimId != Guid.Empty
                && effect.PoId != Guid.Empty && effect.ScheduleId != Guid.Empty && effect.UomCode == leaf.Uom
                && Quantity(effect.Quantity) == leaf.Quantity;
        return bindings.Length == 0 && leaf.State switch
        {
            "PROTECTED" => leaf.Claim != null,
            "FREE" => leaf.Claim == null,
            "UNKNOWN" or "BLOCKED" or "RETURNED" => true,
            _ => false
        };
    }
}
