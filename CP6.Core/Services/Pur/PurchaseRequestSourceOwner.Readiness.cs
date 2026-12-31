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
            var f = await FrameFor(access,pr,t);
            var head = f.Head;
            var revision = Sequence(head.Revision);
            var check = await Review(access,f,t);
            var blockers = check.Blockers.ToList();
            if (expectedRevision.Length != 0 && expectedRevision != revision)
                blockers.Add("REVISION_CHANGED");
            return Element(new
            {
                prId = pr, prNo = head.Number, businessRevision = revision, documentState = head.State, approval = head.Approval,
                sourceKind = head.Kind, legalEntityKey = head.Legal, siteKey = head.Site, requestDate = f.Content.GetProperty("requestDate"),
                rowVersion = RowVersion(f.Pr,f.Control.Version), canSubmit = blockers.Count == 0, blockers, check.Warnings,
                cancelWork=await PendingWork(access,f.Grant,pr,head,f.Control.Version,t),
                asOf = Now(clock.GetUtcNow()), check.Lines
            });
        }, ct);

    // 同一叶在历史修订中可以重复出现，只能有一个当前分配。根量独立核对，不能用连接后的重复行凑平。
    private Task<CurrentLeaf[]> CurrentLeaves(Guid pr, long revision, CancellationToken ct) =>
        db.Database.SqlQuery<CurrentLeaf>($"""
            WITH chosen AS (
                SELECT a.line_id,s.* FROM cp6_main_owner_v1.pr_assignments a
                JOIN cp6_main_owner_v1.pr_shares s USING(tenant_id,grant_id)
                WHERE a.tenant_id={Tenant} AND a.pr_id={pr} AND a.revision={revision} AND s.state<>'SUPERSEDED'
            ), totals AS (
                SELECT s.root_id,sum(s.quantity) AS qty,bool_and(s.uom=r.uom) AS units
                FROM cp6_main_owner_v1.pr_shares s JOIN cp6_main_owner_v1.pr_roots r USING(tenant_id,root_id)
                WHERE s.tenant_id={Tenant} AND s.state<>'SUPERSEDED' AND s.root_id IN (SELECT root_id FROM chosen) GROUP BY s.root_id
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

    private sealed record PlanReview(Dictionary<PrNativeRef,PrPlanIntakeCommand> Requests,string? Issue);
    private sealed record PlanOrigin(Guid Root,string Source,string RootKey,string Generation,byte[]? Body);

    // 只核本版仍在使用的计划根。拆合通过原根回找真实的计划建单，不以新申请号伪造计划接入。
    private async Task<PlanReview?> CheckPlanRegistry(Access access, Grant grant, Guid pr, CancellationToken ct,Guid[]? onlyGrants=null,
        bool releasing=false)
    {
        var origins=await db.Database.SqlQuery<PlanOrigin>($"""
            SELECT DISTINCT r.root_id AS "Root",r.source_ref::text AS "Source",r.root_key AS "RootKey",
              r.generation AS "Generation",p.request_bytes AS "Body"
            FROM cp6_main_owner_v1.pr_heads h JOIN cp6_main_owner_v1.pr_assignments x USING(tenant_id,pr_id)
            JOIN cp6_main_owner_v1.pr_shares s USING(tenant_id,grant_id)
            JOIN cp6_main_owner_v1.pr_roots r USING(tenant_id,root_id)
            LEFT JOIN cp6_main_owner_v1.pr_slots p ON p.tenant_id=h.tenant_id AND p.source_kind='PLAN'
              AND p.natural_key->'sourceAllocationRef'=r.source_ref
            WHERE h.tenant_id={Tenant} AND h.pr_id={pr} AND x.revision=h.business_revision
              AND s.state NOT IN ('SUPERSEDED','RETURNED') AND r.owner<>{Owner}
              AND (CAST({onlyGrants} AS uuid[]) IS NULL OR s.grant_id=ANY(CAST({onlyGrants} AS uuid[])))
            ORDER BY "Root"
            """).ToArrayAsync(ct);
        if (origins.Length==0) return null;
        var originals=new Dictionary<PrNativeRef,PrPlanIntakeCommand>();
        foreach (var row in origins)
        {
            if (row.Body==null) return new(originals,"SOURCE_UNREGISTERED");
            var request=PlanRequest(JsonSerializer.Deserialize<JsonElement>(row.Body));
            if (request.SourceAllocationRef!=ReadRef(row.Source) || request.SourceAllocationRootKey!=row.RootKey ||
                request.AllocationGeneration!=row.Generation || !originals.TryAdd(request.SourceAllocationRef,request))
                return new(originals,"SOURCE_VERSION_CHANGED");
            try { ValidateRegistry(await Registry(access,grant,request.SourceAllocationRef,ct,releasing),request); }
            catch (OrderPriceCorrectionException e) when (e.Message=="OWNER_PROTOCOL_NOT_READY") { return new(originals,"SOURCE_UNREGISTERED"); }
            catch (OrderPriceCorrectionException e) when (e.Message=="OWNER_CONTEXT_CHANGED") { return new(originals,"SOURCE_VERSION_CHANGED"); }
        }
        return new(originals,null);
    }

    private static string Qty(decimal value) => value.ToString("F8", CultureInfo.InvariantCulture);

    private static object ReadinessLine(CurrentLine row, JsonElement frozen, CurrentLeaf[] leaves,
        ILookup<Guid, PoExecution> executions, Grant grant, SourceReview review, string revision, bool revising,
        List<string>? approvedWarnings=null)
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
        if (review.Plan?.Issue is { } planIssue && leaves.Any(l => l.RootOwner != Owner)) blockers.Add(planIssue);
        var shares = frozen.TryGetProperty("sourceShares", out var snapshot) && snapshot.ValueKind == JsonValueKind.Array
            ? snapshot.EnumerateArray().ToArray() : [];
        var byGrant = leaves.ToDictionary(l => l.Grant);
        var seen = new HashSet<Guid>();
        var consistent = shares.Length == leaves.Length && leaves.Sum(l => l.Quantity) == row.Quantity
            && shares.All(s => s.TryGetProperty("grantRef", out var r) && r.TryGetProperty("id", out var key)
                && Guid.TryParse(key.GetString(), out var id) && seen.Add(id) && byGrant.TryGetValue(id, out var leaf)
                && MatchesLeaf(leaf, s, row, executions[id].ToArray(), revision));
        if (!consistent) blockers.Add("SHARE_INCONSISTENT");
        else
        {
            var manual = leaves.All(l => l.RootOwner == Owner);
            var manualLeaves=leaves.Where(l=>l.RootOwner==Owner).ToDictionary(l=>l.Grant);
            var manualShares=shares.Where(x=>x.GetProperty("rootOwner").GetString()==Owner).ToArray();
            var plans=leaves.Where(l=>l.RootOwner!=Owner).ToArray();
            if (plans.Any(l=>review.Plan==null || !review.Plan.Requests.TryGetValue(ReadRef(l.Source)!,out var request)
                || request.SourceAuthorizationRef!=ReadRef(l.Authorization) || request.TechnicalBasis!=line.TechnicalBasis ||
                shares.Single(s=>s.GetProperty("grantRef").GetProperty("id").GetGuid()==l.Grant)
                    .GetProperty("sourceBusinessVersion").GetString()!=request.PlannedOrderBusinessVersion))
                blockers.Add("SOURCE_VERSION_CHANGED");
            if (manualLeaves.Count!=0 && CheckManualSource(grant, manualLeaves, manualShares, review) is { } manualIssue)
                blockers.Add(manualIssue);
            else if (!revising && SelectionIssue(line,manual,review) is { } issue)
            {
                // 批准后的估价和建议仅供参考。新稿、驳回重送与批准应用仍核现行选项。
                if (approvedWarnings!=null && issue is "ESTIMATE_STALE" or "SUPPLIER_STALE")
                    approvedWarnings.Add(issue);
                else
                {
                    blockers.Add(issue);
                    if (manual && issue=="ESTIMATE_STALE" && !review.Current.Any(o=>o.Disclosed && o.Availability=="AVAILABLE"))
                        blockers.Add("SOURCE_UNREGISTERED");
                }
            }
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

    private sealed record SourceReview(Option[] Current, Dictionary<string,Dictionary<Guid,Option>> Originals, PlanReview? Plan);

    private async Task<SourceReview> ReviewSources(Grant grant, Option[] options, CurrentLeaf[] leaves, PlanReview? plan, CancellationToken ct)
    {
        // 只从本租户已分配的人工份额取旧版本。其他政策即使同号选项存在也不读取。
        var versions = leaves.Where(l=>l.RootOwner==Owner).Select(l=>ReadRef(l.Authorization))
            .Where(r=>SamePolicy(r,grant)).Select(r=>r!.Version).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        var originals = new Dictionary<string,Dictionary<Guid,Option>>(StringComparer.Ordinal);
        foreach (var version in versions)
        {
            var rows = version==grant.Revision ? options : await Options(grant with { Revision=version },ct);
            originals.Add(version,rows.ToDictionary(o=>o.Id));
        }
        return new(options,originals,plan);
    }

    private static bool SamePolicy(PrNativeRef? policy, Grant grant) =>
        policy is { Owner:"Main Procurement Policy" } && Guid.TryParse(policy.Id,out var id) && id==grant.Policy
        && !string.IsNullOrWhiteSpace(policy.Version);

    private static string? CheckManualSource(Grant grant, Dictionary<Guid,CurrentLeaf> leaves, JsonElement[] shares, SourceReview review)
    {
        const string restricted = "SOURCE_VERIFICATION_RESTRICTED";
        if (leaves.Values.Any(l=>!SamePolicy(ReadRef(l.Authorization),grant))) return restricted;
        foreach (var share in shares)
        {
            var leaf = leaves[Guid.Parse(share.GetProperty("grantRef").GetProperty("id").GetString()!)];
            var authorization = ReadRef(leaf.Authorization)!;
            var reference = Parse<PrNativeRef>(share.GetProperty("conversionEvidenceRef"));
            if (reference.Owner!=authorization.Owner || reference.Version!=authorization.Version
                || !Guid.TryParse(reference.Id,out var optionId)
                || !review.Originals[authorization.Version].TryGetValue(optionId,out var option)) return "SOURCE_UNREGISTERED";
            if (!option.Disclosed) return restricted;
            if (option.Availability is not ("AVAILABLE" or "STALE")) return "SOURCE_UNREGISTERED";
        }
        return null;
    }

    private static bool MatchesBasis(Option option, PrDraftLine line) =>
        option.Item==line.ItemKey && option.Uom==line.UomCode && option.Purpose==line.Purpose
        && Equal(option.Technical,line.TechnicalBasis);

    private static string? SelectionIssue(PrDraftLine line, bool manual, SourceReview review)
    {
        // 计划原估价由计划登记证明。经人工选项替换的估价与建议必须仍在本版同一有效选项中。
        if (!manual && review.Plan is { } plan && line.SuggestedSupplierRef==null
            && plan.Requests.Values.Any(p=>p.ItemKey==line.ItemKey && p.UomCode==line.UomCode &&
                p.TechnicalBasis==line.TechnicalBasis && JsonElement.DeepEquals(p.Estimate,line.Estimate))) return null;
        var candidates = review.Current.Where(o=>o.Disclosed && MatchesBasis(o,line)).ToArray();
        var available = candidates.Where(o=>o.Availability=="AVAILABLE").ToArray();
        if (available.Length==0 && !candidates.Any(o=>o.Availability=="STALE")) return "SOURCE_POLICY_MISMATCH";
        var priced = available.Where(o=>Equal(o.Estimate,line.Estimate)).ToArray();
        if (priced.Length==0) return "ESTIMATE_STALE";
        return priced.Any(o=>Equal(o.Supplier,line.SuggestedSupplierRef)) ? null : "SUPPLIER_STALE";
    }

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
