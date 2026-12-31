using System.Data.Common;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Core.Services.Pur;

internal readonly record struct PurchaseReceiptPrGrantV1(Guid Pr, Guid Grant, long Revision);

public sealed partial class PurchaseRequestSourceOwner
{
    internal sealed record LookupQuery(string Kind, string LegalEntityKey, string SiteKey, string? ItemKey,
        string? Purpose, string? Search, string? Cursor, int PageSize);
    internal sealed record AuthorityLine(string ClientLineKey, PrNativeRef ItemOptionRef, PrNativeRef UomOptionRef,
        PrNativeRef TechnicalOptionRef, PrNativeRef? EstimateOptionRef, string Purpose);
    internal sealed record ResolveInput(string LegalEntityKey, string SiteKey, string RequestDate, PrNativeRef? RequesterRef,
        PrNativeRef? DepartmentRef, AuthorityLine[] Lines);
    internal sealed record RegistryQuery(string LegalEntityKey,string SiteKey,PrNativeRef SourceAllocationRef);
    private sealed record RegistryRow(string Cut, string Namespace, DateTimeOffset Until);
    private sealed record EvidenceRef(string Owner, string Id, string Version, string Digest);
    private sealed record RegistryCut(string Schema, string EnvironmentId, string TenantId, string NativeOwner, string SupportedSchema,
        string CanonicalizationVersion, PrNativeRef SourceAllocationRef, PrNativeRef SourceAuthorizationRef, EvidenceRef TechnicalBasisRef,
        string NamespaceDigest, string SupportedUomCode, string RegistryState, bool ScopeComplete, string CapturedAt);
    private sealed record NamespaceObservation(string Schema, string EnvironmentId, string TenantId, string NativeOwner, EvidenceRef PlanningSiteRef,
        EvidenceRef PlanningLegalEntityRef, EvidenceRef PlanningItemRef, EvidenceRef PlanningUomRef, string MappingMode, string SourceSiteId,
        string RequiredIssuer, string CapturedAt);
    private sealed record RegistryBody(RegistryCut Cut, NamespaceObservation Namespace, DateTimeOffset Until);
    private sealed record Head(Guid Creator, string Legal, string Site, string? Department, string Number, long Revision,
        string State, string Approval, string Kind, DateTimeOffset Created, byte[] Body);
    private sealed record Share(Guid Grant, string State, long Version, decimal Quantity, string Uom, Guid Line,
        string Source, byte[] Digest, byte[] Portion);

    internal Task<JsonElement> Choices(CancellationToken ct) => Run(null, false, async (a,t) =>
    {
        Fields(a, false, "Request", "Source", "Result");
        var eligible = new List<Grant>();
        foreach (var g in a.Grants)
        {
            try { eligible.Add(await Scope(a,g.Legal,g.Site,a.Actor.UserId,false,t)); }
            catch (OrderPriceCorrectionException e) when (e.Status == 404) { }
        }
        var writable = a.Actor.ActionKeys.Contains("pur-pr:add") && eligible.Any(g => g.Draft)
            && new[] { "Request","Source" }.All(f => a.FieldDecision.Fields[f].CanWrite);
        var dates = eligible.Where(g => g.Draft).Select(g => g.Date).Distinct().ToArray();
        return Element(new { scope = new { environmentId = a.Environment, tenantId = Tenant }, contextToken = a.Actor.UserId,
            legalEntities = eligible.Select(g => g.Legal).Distinct().Select(key => new { key, label = key }),
            sites = eligible.Select(g => g.Site).Distinct().Select(key => new { key, label = key }),
            capabilities = writable ? new[] { "pur-pr.read", "pur-pr.draft" } : ["pur-pr.read"], readFields = new[] { "request","source","result" },
            writeFields = writable ? new[] { "request","source" } : [], dependencies = new[] { new { owner = "PLAN-PO",
                availability = planning == null ? "NOT_CONFIGURED" : "AVAILABLE",
                contractRef = new PrNativeRef("PLAN-PO","PLAN_PO_CP18_OWNER_CURRENT_WIRE","1.0-proposed"),
                missing = planning == null ? new[] { "SAME_DB_PARTICIPANT" } : Array.Empty<string>() } },
            businessDate = dates.Length == 1 ? dates[0].ToString("yyyy-MM-dd") : null, isExecutionPermit = false, asOf = Now(clock.GetUtcNow()) });
    }, ct);

    internal Task<JsonElement> Lookup(LookupQuery q, CancellationToken ct) => Run(null, false, async (a,t) =>
    {
        var g = await Scope(a, q.LegalEntityKey, q.SiteKey, a.Actor.UserId, true, t);
        Need(q.PageSize is 20 or 50 && q.Kind is "ITEM" or "UOM" or "TECHNICAL_BASIS" or "ESTIMATE_BASIS"
            or "REQUESTER" or "DEPARTMENT" or "SUGGESTED_SUPPLIER", "FIELD_INVALID", 400);
        var candidates = await Options(g, t);
        var options = new List<(string Key, JsonElement Body)>();
        foreach (var o in candidates)
        {
            if (!o.Disclosed)
            {
                if (q.ItemKey != null || q.Purpose != null || q.Search != null || q.Kind is "REQUESTER" or "DEPARTMENT" or "SUGGESTED_SUPPLIER") continue;
                var opaque = OptionRef(o,g);
                options.Add((opaque.Id,Element(new { optionKey = opaque.Id,label = "受限选项",ownerRef = opaque,version = opaque.Version,
                    availability = "BLOCKED",unavailableReason = "FIELD_REDACTED",fieldProjection = new { kind = "REDACTED" } })));
                continue;
            }
            if (q.ItemKey != null && q.ItemKey != o.Item || q.Purpose != null && q.Purpose != o.Purpose) continue;
            var supplier = o.Supplier == null ? null : JsonSerializer.Deserialize<PrNativeRef>(o.Supplier,WireJson);
            var reference = q.Kind switch { "REQUESTER" => ReadRef(g.Requester), "DEPARTMENT" => ReadRef(g.Department),
                "SUGGESTED_SUPPLIER" => supplier, _ => OptionRef(o, g) };
            if (reference == null) continue;
            var label = q.Kind switch { "ITEM" => o.Item, "UOM" => o.Uom, "TECHNICAL_BASIS" => o.Purpose,
                "ESTIMATE_BASIS" => o.Item, _ => reference.Id };
            if (q.Search != null && !label.Contains(q.Search, StringComparison.OrdinalIgnoreCase)) continue;
            var key = reference.Id;
            if (options.Any(row => row.Key == key)) continue;
            options.Add((key, Element(new { optionKey = key, label, ownerRef = reference, version = reference.Version,
                availability = o.Availability, unavailableReason = o.Reason, fieldProjection = new { kind = "VALUE", value = new {
                    itemKey = o.Item, uomCode = o.Uom, technicalBasis = JsonDocument.Parse(o.Technical).RootElement,
                    estimate = JsonDocument.Parse(o.Estimate).RootElement, supplierRef = supplier } } })));
        }
        var page = options.OrderBy(o => o.Key,StringComparer.Ordinal).Where(o => q.Cursor == null ||
            string.CompareOrdinal(o.Key,q.Cursor)>0).Take(q.PageSize+1).ToArray();
        return Element(new { items = page.Take(q.PageSize).Select(x => x.Body), nextCursor = page.Length > q.PageSize ? page[q.PageSize-1].Key : null,
            asOf = Now(clock.GetUtcNow()), snapshotId = g.Policy, coverage = "COMPLETE" });
    }, ct);
    private static PrNativeRef? ReadRef(string? raw) => raw == null ? null : JsonSerializer.Deserialize<PrNativeRef>(raw,WireJson);
    internal Task<JsonElement> Resolve(JsonElement raw, CancellationToken ct) => Run(null, false, async (a,t) =>
    {
        var input = Parse<ResolveInput>(raw);
        var g = await Scope(a, input.LegalEntityKey, input.SiteKey, a.Actor.UserId, true, t);
        Header(g, input.RequestDate, input.RequesterRef, input.DepartmentRef);
        var options = await Options(g, t);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        Need(input.Lines.Length is > 0 and <= 500);
        foreach (var l in input.Lines)
        {
            Need(l != null && keys.Add(Key(l.ClientLineKey)));
            Need(options.Any(o => o.Disclosed && o.Availability == "AVAILABLE" && OptionRef(o,g) == l!.ItemOptionRef && l.UomOptionRef == l.ItemOptionRef
                && l.TechnicalOptionRef == l.ItemOptionRef && (l.EstimateOptionRef == null || l.EstimateOptionRef == l.ItemOptionRef)
                && l.Purpose == o.Purpose), "MANUAL_SOURCE_AUTHORITY_UNRESOLVED");
        }
        return Element(new { resolutionId = Guid.NewGuid(), policyLocator = g.Policy, policyRef = PolicyRef(g), authorizationRef = PolicyRef(g),
            authorizationRevision = g.Revision, inputDigest = Digest(Canonical(raw)), validUntil = Now(g.Until),
            issues = Array.Empty<object>(), isExecutionPermit = false });
    }, ct);

    private async Task<RegistryBody> Registry(Access a, Grant g, PrNativeRef allocation, CancellationToken ct,bool releasing=false)
    {
        var row = await db.Database.SqlQuery<RegistryRow>($"""
            SELECT registry_body AS "Cut",namespace_body AS "Namespace",valid_until AS "Until"
            FROM cp6_main_owner_v1.pr_registry_for({Tenant},CAST({Text(allocation)} AS jsonb))
            WHERE legal={g.Legal} AND site={g.Site} AND ({releasing} OR valid_until>clock_timestamp())
            """).SingleOrDefaultAsync(ct) ?? throw Error("OWNER_PROTOCOL_NOT_READY",503);
        var cut = Parse<RegistryCut>(JsonDocument.Parse(row.Cut).RootElement);
        var nsJson = JsonDocument.Parse(row.Namespace).RootElement;
        var ns = Parse<NamespaceObservation>(nsJson);
        Need(cut.Schema == "plan.po.pur-source-registry-cut/1.0-proposed" && ns.Schema == "plan.po.owner-namespace-observation/1.0-proposed"
            && cut.TenantId == Tenant.ToString("D") && ns.TenantId == cut.TenantId && cut.EnvironmentId == a.Environment
            && ns.EnvironmentId == a.Environment && cut.NativeOwner == "PUR-PR" && ns.NativeOwner == cut.NativeOwner
            && ns.MappingMode == "IDENTITY" && !string.IsNullOrWhiteSpace(ns.RequiredIssuer) && ns.SourceSiteId == g.Site && ns.PlanningSiteRef.Id == g.Site
            && ns.PlanningLegalEntityRef.Id == g.Legal && cut.SourceAllocationRef == allocation && cut.RegistryState == "CURRENT"
            && cut.ScopeComplete && cut.SupportedSchema == PlanSchema && cut.CanonicalizationVersion == Jcs
            && cut.NamespaceDigest == Digest(Canonical(nsJson)).Value, "OWNER_PROTOCOL_NOT_READY",503);
        foreach (var e in new[] { ns.PlanningSiteRef,ns.PlanningLegalEntityRef,ns.PlanningItemRef,ns.PlanningUomRef,cut.TechnicalBasisRef })
            Need(e.Owner.Length > 0 && e.Id.Length > 0 && e.Version.Length > 0
                && System.Text.RegularExpressions.Regex.IsMatch(e.Digest,"^[0-9a-f]{64}\\z"),"OWNER_PROTOCOL_NOT_READY",503);
        if(!releasing) a.RequireUntil(row.Until);
        return new(cut,ns,row.Until);
    }
    private static void ValidateRegistry(RegistryBody r, PrPlanIntakeCommand c)
    {
        var basis = c.TechnicalBasis.EvidenceRef;
        Need(r.Cut.SourceAuthorizationRef == c.SourceAuthorizationRef && r.Cut.SupportedUomCode == c.UomCode
            && r.Namespace.PlanningItemRef.Id == c.ItemKey && r.Namespace.PlanningUomRef.Id == c.UomCode
            && (c.TechnicalBasis.Result == "NOT_APPLICABLE_WITH_BASIS" && c.TechnicalBasis.RevisionRef == null
                || c.TechnicalBasis.RevisionRef == new PrNativeRef(r.Namespace.PlanningItemRef.Owner,r.Namespace.PlanningItemRef.Id,r.Namespace.PlanningItemRef.Version))
            && basis == new PrNativeRef(r.Cut.TechnicalBasisRef.Owner,r.Cut.TechnicalBasisRef.Id,r.Cut.TechnicalBasisRef.Version),
            "OWNER_CONTEXT_CHANGED",412);
    }

    internal Task<JsonElement> ReadRegistry(PrPlanningCaller caller, JsonElement raw, CancellationToken ct) =>
        Run(caller,false,async (a,t) =>
        {
            var q = Parse<RegistryQuery>(raw);
            var grant = await Scope(a,q.LegalEntityKey,q.SiteKey,a.Actor.UserId,false,t);
            var r = await Registry(a,grant,q.SourceAllocationRef,t);
            return Element(new { registryCut = r.Cut, namespaceObservation = r.Namespace });
        },ct);

    private sealed record PlanLocation(string Legal, string Site);

    internal Task<JsonElement> ByAllocation(PrPlanningCaller caller, JsonElement raw, CancellationToken ct,
        string? legalEntityKey = null, string? siteKey = null) => Run(caller, false, (a,t) =>
        ReadPlanOriginal(a, null, Parse<PrAllocationQuery>(raw), legalEntityKey, siteKey, t), ct);

    private async Task<JsonElement> ReadPlanOriginal(Access a, Guid? command, PrAllocationQuery? natural,
        string? legal, string? site, CancellationToken ct)
    {
        Fields(a, false, "Request", "Source", "Result");
        Need((legal == null) == (site == null), "NOT_FOUND", 404);
        var target = legal == null ? null : new PlanLocation(legal, site!);
        var readable = await ReadablePlanLocations(a, target, ct);
        Need(readable.Count > 0, "NOT_FOUND", 404);
        if (natural != null)
        {
            // 已登记分配只在其所属范围内可见，查询参数本身不授予读权。
            var registered = await db.Database.SqlQuery<PlanLocation>($"""
                SELECT legal AS "Legal", site AS "Site" FROM cp6_main_owner_v1.pr_registry_for(
                    {Tenant}, CAST({Text(natural.SourceAllocationRef)} AS jsonb))
                """).SingleOrDefaultAsync(ct);
            if (registered != null) readable.IntersectWith([registered]);
        }

        if (readable.Count > 0 &&
            await FindSlot(a.Actor.UserId, "PLAN", command, natural == null ? null : Text(natural), ct, readable) is { } slot)
        {
            try { return await Original(a, slot, null, ct); }
            catch (OrderPriceCorrectionException error) when (error is { Status: 404, Message: "NOT_FOUND" })
            {
                // 基地在当前授权内，原件的创建人或部门仍可能超出当前对象读权。
            }
        }

        return command.HasValue ? Missing(command.Value, true)
            : PlanNotObserved(Guid.Empty, ByAllocationRoute);
    }

    private async Task<HashSet<PlanLocation>> ReadablePlanLocations(Access a, PlanLocation? target, CancellationToken ct)
    {
        if (target != null)
        {
            await Scope(a, target.Legal, target.Site, a.Actor.UserId, false, ct);
            return [target];
        }

        var readable = new HashSet<PlanLocation>();
        foreach (var grant in a.Grants)
        {
            try { await Scope(a, grant.Legal, grant.Site, a.Actor.UserId, false, ct); }
            catch (OrderPriceCorrectionException error) when (error is { Status: 404, Message: "NOT_FOUND" }) { continue; }
            readable.Add(new(grant.Legal, grant.Site));
        }
        return readable;
    }

    private sealed record RevisionAuthor(DateTimeOffset Created, Guid Creator);
    internal Task<JsonElement> ReadDraft(Guid pr, PrPlanningCaller? caller, CancellationToken ct) => Run(caller,false,async (a,t) =>
    {
        var h = await ReadHead(pr,t);
        if (caller != null) await RequirePlanSlot(a,pr,t);
        var scope=await Scope(a,h.Legal,h.Site,h.Creator,false,t,true,h.Department);
        if (caller == null)
        {
            var revision = JsonSerializer.Deserialize<Dictionary<string,JsonElement>>(h.Body)!;
            revision.Remove("scope");
            revision["prNo"] = Element(h.Number);
            revision["contentDigest"] = Element(Digest(h.Body));
            revision["predecessorRevision"] = Element(h.Revision == 1 ? null : Sequence(h.Revision-1));
            revision["sourceKind"] = Element(h.Kind);
            var author = h.Revision == 1 ? null : await db.Database.SqlQuery<RevisionAuthor>($"""
                SELECT recorded_at AS "Created",subject AS "Creator" FROM cp6_main_owner_v1.pr_changes
                WHERE tenant_id={Tenant} AND pr_id={pr} AND ((revision={h.Revision} AND kind='REVISE') OR
                    (revision={h.Revision-1} AND kind IN ('RESTRUCTURE','CANCEL','CANCEL_LINE')))
                ORDER BY revision DESC,recorded_at DESC,command_id DESC LIMIT 1
                """).SingleOrDefaultAsync(t);
            revision["createdAt"] = Element(Now(author?.Created ?? h.Created));
            revision["createdBy"] = Element(author?.Creator ?? h.Creator);
            var control=await Control(pr,t);
            var cancelWork=await PendingWork(a,scope,pr,h,control.Version,t);
            return Element(new { prId = pr, prNo = h.Number, businessRevision = h.Revision.ToString(),
                rowVersion = RowVersion(pr,control.Version), documentState = h.State, approval = h.Approval, conversion = "NOT_STARTED",cancelWork,
                revision = new { kind = "VALUE", value = revision }, actions = Array.Empty<object>(),
                redactedFields = Array.Empty<string>(), asOf = Now(clock.GetUtcNow()) });
        }
        var shares = await db.Database.SqlQuery<Share>($"""
            SELECT s.grant_id AS "Grant",s.state AS "State",s.version AS "Version",s.quantity AS "Quantity",s.uom AS "Uom",
              x.line_id AS "Line",r.source_ref::text AS "Source",r.source_digest AS "Digest",r.source_portion AS "Portion"
            FROM cp6_main_owner_v1.pr_assignments x JOIN cp6_main_owner_v1.pr_shares s USING(tenant_id,grant_id)
            JOIN cp6_main_owner_v1.pr_roots r USING(tenant_id,root_id)
            WHERE x.tenant_id={Tenant} AND x.pr_id={pr} AND x.revision={h.Revision} AND s.state<>'SUPERSEDED' ORDER BY x.line_id,s.grant_id
            """).ToArrayAsync(t);
        return Element(new { prId = pr, prNo = h.Number, businessRevision = h.Revision.ToString(), documentState = h.State, approval = h.Approval,
            content = JsonDocument.Parse(h.Body).RootElement, shares = shares.Select(s => new { grantRef = Local(s.Grant), state = s.State,
                version = s.Version.ToString(), quantity = s.Quantity.ToString("F8",System.Globalization.CultureInfo.InvariantCulture), uomCode = s.Uom,
                prLineId = s.Line, sourceRef = ReadRef(s.Source), sourceDigest = JsonDocument.Parse(s.Digest).RootElement,
                sourcePortion = Convert.ToBase64String(s.Portion) }) });
    },ct);

    private async Task RequirePlanSlot(Access a, Guid pr, CancellationToken ct) =>
        Need(await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_main_owner_v1.pr_slots WHERE tenant_id={Tenant}
              AND subject={a.Actor.UserId} AND source_kind='PLAN' AND pr_id={pr}) AS "Value"
            """).SingleAsync(ct),"NOT_FOUND",404);

    private async Task<Head> ReadHead(Guid pr,CancellationToken ct, bool committedOnly = false, bool includeBody = true)
    {
        var head=await db.Database.SqlQuery<Head>(GoodsReceiptStoreV1.AdmissionQuery($"""
        SELECT h.creator AS "Creator",h.legal AS "Legal",h.site AS "Site",h.department::text AS "Department",h.pr_no AS "Number",h.business_revision AS "Revision",
          h.document_state AS "State",h.approval AS "Approval",coalesce(s.source_kind,'RESTRUCTURE') AS "Kind",h.created_at AS "Created",
          CASE WHEN {includeBody} THEN r.body ELSE ''::bytea END AS "Body"
        FROM cp6_main_owner_v1.pr_heads h JOIN cp6_main_owner_v1.pr_revisions r ON r.tenant_id=h.tenant_id AND r.pr_id=h.pr_id AND r.revision=h.business_revision
        LEFT JOIN cp6_main_owner_v1.pr_slots s ON s.tenant_id=h.tenant_id AND s.pr_id=h.pr_id
        WHERE h.tenant_id={Tenant} AND h.pr_id={pr}
        """, committedOnly, """
            cp6_pur_gr_v1.committed_tuple(h.xmin) AND cp6_pur_gr_v1.committed_tuple(r.xmin) AND (s.pr_id IS NULL OR cp6_pur_gr_v1.committed_tuple(s.xmin))
            """)).SingleOrDefaultAsync(ct) ?? throw Error("NOT_FOUND",404);
        if (head.Kind=="RESTRUCTURE")
        {
            var origin=await db.Database.SqlQuery<bool>(GoodsReceiptStoreV1.AdmissionQuery($"""
                SELECT true AS "Value" FROM cp6_main_owner_v1.pr_movement_heads m
                WHERE m.tenant_id={Tenant} AND m.pr_id={pr} AND m.revision=1 AND m.prior_revision IS NULL
                  AND m.target_key IS NOT NULL
                """,committedOnly,"cp6_pur_gr_v1.committed_tuple(m.xmin)")).SingleOrDefaultAsync(ct);
            Need(origin,"NOT_FOUND",404);
        }
        return head;
    }

    // 仅参与调用方的原生事务，批准、当前份额版本和主体均由服务端核对，外层负责提交与原键恢复。
    internal async Task HoldClaim(DbTransaction transaction, PrPlanningCaller caller, Guid pr, Guid grant, long expectedVersion,
        Guid claim, CancellationToken ct)
    {
        BpUseScopeGate.RequireTransaction(db,transaction,serializable:true);
        Need(caller.Tenant == Tenant && claim != Guid.Empty && expectedVersion > 0,"NOT_AUTHORIZED",403);
        await AuthenticationCompletionGateV1.AcquireAsync(db,ct);
        var a = await ReadAccess(caller,ct);
        var h = await ReadHead(pr,ct,committedOnly:true);
        await RequirePlanSlot(a,pr,ct);
        await ProtectLeaf(a,h,pr,grant,expectedVersion,claim,ct);
    }

    // RFQ 人员沿普通 PR 读取路径核对当前对象与字段。来源行、单位、原份额和责任均由 PR 解析。
    internal async Task<(RfqShare Share,string Item,string Site,string Legal,string Environment,DateTimeOffset Expires)> RfqLeaf(
        DbTransaction transaction, Guid pr, Guid grant, long revision, bool current, Guid? claim, CancellationToken ct,
        bool newReference=false)
    {
        BpUseScopeGate.RequireTransaction(db, transaction, serializable:true);
        return await ReadRfqLeaf(pr, grant, revision, current, claim, false, ct, newReference:newReference);
    }

    internal async Task HoldRfqLeavesForAdmissionAsync(IEnumerable<PurchaseReceiptPrGrantV1> leaves, Guid actor, GoodsReceiptStoreV1 locks,
        CancellationToken ct)
    {
        var requested = leaves.Distinct().ToArray();
        var heads = requested.Select(x => x.Pr).Distinct().Order().ToArray();
        foreach (var pr in heads)
            await locks.Hold($"pr/head/{pr:D}", () => db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT cp6_main_owner_v1.pr_hold_receipt_head({Tenant},{pr})", ct), ct);

        var sites = await db.Database.SqlQuery<ReceiptSite>($"""
            SELECT DISTINCT legal AS "Legal",site AS "Site" FROM cp6_main_owner_v1.pr_heads
            WHERE tenant_id={Tenant} AND pr_id=ANY({heads}) AND cp6_pur_gr_v1.committed_tuple(xmin)
            """).ToArrayAsync(ct);
        foreach (var site in sites.OrderBy(x => x.Legal, StringComparer.Ordinal).ThenBy(x => x.Site, StringComparer.Ordinal))
            await locks.Hold(ReceiptSiteAddress(actor, site.Legal, site.Site), async () =>
            {
                var held = await db.Database.SqlQuery<bool>($"""
                    SELECT EXISTS(SELECT FROM cp6_main_owner_v1.pr_receipt_site_for({Tenant},{actor},{site.Legal},{site.Site},true)) AS "Value"
                    """).SingleAsync(ct);
                if (!held) throw Error("NOT_FOUND",404);
            }, ct);
        foreach (var grant in requested.Select(x => x.Grant).Distinct().Order())
            await locks.Hold($"pr/grant/{grant:D}", () => db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT cp6_main_owner_v1.pr_hold_receipt_grant({Tenant},{grant})", ct), ct);
    }

    private sealed record ReceiptSite(string Legal, string Site);

    private static string ReceiptSiteAddress(Guid actor, string legal, string site) =>
        $"pr/site/{actor:D}/{JsonSerializer.Serialize(new[] { legal, site })}";

    internal async Task<(RfqShare Share, string Item, string Site, string Legal, string Environment, DateTimeOffset Expires)>
        RfqLeafForAdmissionAsync(DbTransaction transaction, PurchaseReceiptPrGrantV1 original, CancellationToken ct)
    {
        BpUseScopeGate.RequireTransaction(db, transaction);
        if (transaction.IsolationLevel != System.Data.IsolationLevel.ReadCommitted) throw BpUseScopeGate.Unproven();
        var locks = new GoodsReceiptStoreV1(db);
        await locks.Hold($"pr/head/{original.Pr:D}", () => throw BpUseScopeGate.LockUnproven(), ct);
        await locks.Hold($"pr/grant/{original.Grant:D}", () => throw BpUseScopeGate.LockUnproven(), ct);
        return await ReadRfqLeaf(original.Pr, original.Grant, original.Revision, false, null, true, ct);
    }

    internal Task<(RfqShare Share, string Item, string Site, string Legal, string Environment, DateTimeOffset Expires)>
        RfqLeafForDiscoveryAsync(DbTransaction transaction, PurchaseReceiptPrGrantV1 original, CancellationToken ct)
    {
        BpUseScopeGate.RequireTransaction(db, transaction);
        if (transaction.IsolationLevel != System.Data.IsolationLevel.ReadCommitted) throw BpUseScopeGate.Unproven();
        return ReadRfqLeaf(original.Pr, original.Grant, original.Revision, false, null, true, ct, discovery: true);
    }

    private async Task<(RfqShare Share, string Item, string Site, string Legal, string Environment, DateTimeOffset Expires)>
        ReadRfqLeaf(Guid pr, Guid grant, long revision, bool current, Guid? claim, bool committedOnly, CancellationToken ct,
            bool discovery = false, bool newReference=false)
    {
        // 历史披露仍联查原件及提交状态，不把整张修订正文随每条引用取回。
        var original = committedOnly ? await ReadHead(pr,ct,committedOnly:true,includeBody:false) : null;
        var a = await ReadAccess(null,ct,original == null ? null : new(original.Legal,original.Site), discovery);
        var acquiring=current || claim.HasValue;
        var h = original ?? await ReadHead(pr,ct,committedOnly:acquiring,includeBody:acquiring);
        var scope=await Scope(a,h.Legal,h.Site,h.Creator,false,ct,true,h.Department);
        var leaf = await RfqRows(pr,revision,[grant],committedOnly || acquiring).SingleOrDefaultAsync(ct)
            ?? throw Error("NOT_FOUND",404);
        // 历史询价、采购单和收货只核原版归属与当前披露。新引用和新效果不得复用旧叶。
        if (acquiring || newReference) Need(leaf.State!="SUPERSEDED","PR_SHARE_SUPERSEDED");
        if (acquiring)
        {
            Need(revision == h.Revision && h.State == "APPROVED" && h.Approval == "APPLIED" && leaf.State=="FREE",
                "RFQ_SOURCE_INVALID",422);
            await VerifyClaimSources(a,scope,h,pr,[grant],ct);
        }
        // PR 为八位数量，RFQ 为六位。无法精确表示时保留原件并拒绝采用。
        Need(decimal.Round(leaf.Quantity,6) == leaf.Quantity, "RFQ_SOURCE_QUANTITY_UNREPRESENTABLE",422);
        var share = new RfqShare(new(Owner,grant.ToString("D"),revision.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            pr,leaf.Line,leaf.Version,leaf.Quantity.ToString("F6",System.Globalization.CultureInfo.InvariantCulture),
            leaf.Uom,leaf.Root.ToString("D"));
        if (claim.HasValue)
        {
            await HoldClaimRoots([grant],ct);
            await ProtectLeaf(a,h,pr,grant,leaf.Version,claim.Value,ct,verified:true);
        }
        Need(a.Expires>clock.GetUtcNow() && await authority.CurrentSubjectAsync(ct)==a.Actor.UserId,"NOT_FOUND",404);
        return (share,leaf.Item,h.Site,h.Legal,a.Environment,a.Expires);
    }

    private sealed record RfqLeafRow(Guid Grant,Guid Line,string Item,decimal Quantity,string Uom,long Version,string State,Guid Root);

    private IQueryable<RfqLeafRow> RfqRows(Guid pr,long revision,Guid[] grants,bool committedOnly) =>
        db.Database.SqlQuery<RfqLeafRow>(GoodsReceiptStoreV1.AdmissionQuery($"""
            SELECT x.grant_id AS "Grant",x.line_id AS "Line",l.item AS "Item",s.quantity AS "Quantity",s.uom AS "Uom",s.version AS "Version",
                   s.state AS "State",r.root_id AS "Root" FROM cp6_main_owner_v1.pr_assignments x
            JOIN cp6_main_owner_v1.pr_lines l USING(tenant_id,pr_id,revision,line_id)
            JOIN cp6_main_owner_v1.pr_shares s USING(tenant_id,grant_id)
            JOIN cp6_main_owner_v1.pr_roots r USING(tenant_id,root_id)
            WHERE x.tenant_id={Tenant} AND x.pr_id={pr} AND x.revision={revision} AND x.grant_id=ANY({grants})
            """, committedOnly, """
              cp6_pur_gr_v1.committed_tuple(x.xmin) AND cp6_pur_gr_v1.committed_tuple(l.xmin)
                AND cp6_pur_gr_v1.committed_tuple(s.xmin) AND cp6_pur_gr_v1.committed_tuple(r.xmin)
              """));

    // 同一次选择或保护按申请批量核原件。先核齐各头，再按份额顺序写入，仍由询价外层事务统一提交。
    internal async Task<DateTimeOffset> RfqBatch(DbTransaction transaction,RfqShare[] shares,string legal,string site,
        Func<RfqShare,Guid>? claim,CancellationToken ct)
    {
        BpUseScopeGate.RequireTransaction(db,transaction,serializable:true);
        var a=await ReadAccess(null,ct);
        var heads=new Dictionary<Guid,Head>();
        foreach (var group in shares.GroupBy(s=>s.PrId).OrderBy(g=>g.Key))
        {
            var pr=group.Key;
            var h=await ReadHead(pr,ct,committedOnly:true);
            var scope=await Scope(a,h.Legal,h.Site,h.Creator,false,ct,true,h.Department);
            heads.Add(pr,h);
            var grants=group.Select(s=>s.NativeGrant).ToArray();
            Need(grants.Distinct().Count()==grants.Length,"RFQ_SHARE_CONFLICT");
            foreach (var version in group.GroupBy(s=>s.PrRevision))
            {
                var rows=await RfqRows(pr,version.Key,version.Select(s=>s.NativeGrant).ToArray(),true)
                    .ToDictionaryAsync(r=>r.Grant,ct);
                foreach(var expected in version)
                {
                    var row=rows.GetValueOrDefault(expected.NativeGrant) ?? throw Error("NOT_FOUND",404);
                    Need(row.State!="SUPERSEDED","PR_SHARE_SUPERSEDED");
                    Need(version.Key==h.Revision && h.State=="APPROVED" && h.Approval=="APPLIED" && row.State=="FREE",
                        "RFQ_SOURCE_INVALID");
                    Need(h.Site==site && h.Legal==legal && row.Line==expected.LineId && row.Version==expected.ExpectedVersion &&
                        row.Uom==expected.UomCode && decimal.Round(row.Quantity,6)==row.Quantity &&
                        row.Quantity.ToString("F6",System.Globalization.CultureInfo.InvariantCulture)==expected.Quantity,"RFQ_SHARE_CONFLICT");
                }
            }
            await VerifyClaimSources(a,scope,h,pr,grants,ct);
        }
        if (claim!=null)
        {
            await HoldClaimRoots(shares.Select(s=>s.NativeGrant).ToArray(),ct);
            foreach(var share in shares.OrderBy(s=>s.NativeGrant))
                await ProtectLeaf(a,heads[share.PrId],share.PrId,share.NativeGrant,share.ExpectedVersion,claim(share),ct,verified:true);
        }
        Need(a.Expires>clock.GetUtcNow() && await authority.CurrentSubjectAsync(ct)==a.Actor.UserId,"NOT_FOUND",404);
        return a.Expires;
    }

    // 单份和整组参加者共用事务内的锁登记。保存点回滚会连同该点之后取得的行锁一起撤销登记。
    private async Task HoldClaimRoots(Guid[] grants,CancellationToken ct)
    {
        var roots=await db.Database.SqlQuery<Guid>($"""
            SELECT DISTINCT root_id AS "Value" FROM cp6_main_owner_v1.pr_shares
            WHERE tenant_id={Tenant} AND grant_id=ANY({grants}) ORDER BY root_id
            """).ToArrayAsync(ct);
        var locks=new GoodsReceiptStoreV1(db);
        foreach(var root in roots)
            await locks.Hold($"pr/root/{root:D}",()=>db.Database.ExecuteSqlInterpolatedAsync($"""
                SELECT r.root_id FROM cp6_main_owner_v1.pr_roots r
                WHERE r.tenant_id={Tenant} AND r.root_id={root} ORDER BY r.root_id FOR UPDATE
                """,ct),ct);
    }

    internal async Task<DateTimeOffset> RfqProtected(DbTransaction transaction,RfqShare expected,Guid claim,CancellationToken ct)
    {
        var leaf=await RfqLeaf(transaction,expected.PrId,expected.NativeGrant,expected.PrRevision,false,null,ct,newReference:true);
        Need(leaf.Share.LineId==expected.LineId && leaf.Share.Quantity==expected.Quantity &&
            leaf.Share.UomCode==expected.UomCode,"SOURCE_VERSION_CONFLICT",409);
        var valid=await db.Database.SqlQuery<DateTimeOffset>($"""
            SELECT c.valid_until AS "Value" FROM cp6_main_owner_v1.pr_claims c JOIN cp6_main_owner_v1.pr_shares s USING(tenant_id,grant_id)
            JOIN cp6_main_owner_v1.pr_heads h ON h.tenant_id=c.tenant_id AND h.pr_id={expected.PrId}
            WHERE c.tenant_id={Tenant} AND c.grant_id={expected.NativeGrant} AND c.claim_id={claim}
              AND c.expected_version={expected.ExpectedVersion} AND c.valid_until>clock_timestamp() AND s.version=c.expected_version+1 AND s.state='PROTECTED'
              AND h.business_revision={expected.PrRevision} AND h.approval='APPLIED' AND h.document_state='APPROVED'
              AND EXISTS (SELECT FROM cp6_main_owner_v1.pr_assignments x WHERE x.tenant_id=h.tenant_id AND x.pr_id=h.pr_id
                AND x.revision=h.business_revision AND x.grant_id=s.grant_id)
            FOR SHARE OF c,s,h
            """).ToArrayAsync(ct);
        Need(valid.Length==1,"SOURCE_VERSION_CONFLICT",409);
        return valid[0]<leaf.Expires?valid[0]:leaf.Expires;
    }

    private async Task ProtectLeaf(Access a, Head h, Guid pr, Guid grant, long expectedVersion, Guid claim,CancellationToken ct,bool verified=false,
        bool conversion=false)
    {
        var scope = await Scope(a,h.Legal,h.Site,h.Creator,false,ct,true,h.Department);
        Need(scope.Claim && Can(a,conversion?"convert.execute":"convert"),"NOT_AUTHORIZED",403);
        Fields(a,true,"Source");
        var prior = await db.Database.SqlQuery<bool?>($"""
            SELECT grant_id={grant} AND subject={a.Actor.UserId} AND expected_version={expectedVersion}
              AND EXISTS(SELECT FROM cp6_main_owner_v1.pr_assignments x WHERE x.tenant_id={Tenant} AND x.pr_id={pr} AND x.grant_id={grant})
              AS "Value" FROM cp6_main_owner_v1.pr_claims WHERE tenant_id={Tenant} AND claim_id={claim}
            """).SingleOrDefaultAsync(ct);
        Need(a.Expires > clock.GetUtcNow(),"NOT_AUTHORIZED",403);
        if (prior.HasValue) { Need(prior.Value,"IDEMPOTENCY_CONFLICT",409); return; }
        if (!verified)
            Need(!await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_main_owner_v1.pr_assignments x JOIN cp6_main_owner_v1.pr_shares s USING(tenant_id,grant_id)
                    WHERE x.tenant_id={Tenant} AND x.pr_id={pr} AND x.grant_id={grant} AND s.state='SUPERSEDED') AS "Value"
                """).SingleAsync(ct),"PR_SHARE_SUPERSEDED");
        Need(h.Approval == "APPLIED" && h.State == "APPROVED","PR_APPROVAL_REQUIRED",409);
        if (!verified) await VerifyClaimSources(a,scope,h,pr,[grant],ct);
        var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH held AS (UPDATE cp6_main_owner_v1.pr_shares s SET state='PROTECTED',version=version+1
            WHERE tenant_id={Tenant} AND grant_id={grant} AND version={expectedVersion} AND state='FREE'
              AND EXISTS(SELECT FROM cp6_main_owner_v1.pr_assignments x WHERE x.tenant_id=s.tenant_id AND x.pr_id={pr}
                AND x.revision={h.Revision} AND x.grant_id=s.grant_id) RETURNING tenant_id, grant_id)
            INSERT INTO cp6_main_owner_v1.pr_claims SELECT tenant_id,{claim},grant_id,{expectedVersion},{a.Actor.UserId},{a.Expires} FROM held
            """,ct);
        Need(changed == 1,"SOURCE_VERSION_CONFLICT",409);
    }
}
