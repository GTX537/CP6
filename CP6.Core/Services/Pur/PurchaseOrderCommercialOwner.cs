using System.Data;
using System.Data.Common;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Sys;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using static CP6.Core.Services.Pur.RfqCommercialWire;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseOrderCommercialOwner(CP6Context db, OperationsOwnerV1 authority, IHttpContextAccessor http,
    RfqRevisionOwner rfq, PurchaseRequestSourceOwner pr, TimeProvider clock, BusinessPartnerWorkspaceV1? partners = null,
    IDataProtectionProvider? protection = null, BusinessPartnerFinanceReferenceReader? partnerFinance = null, FxPublicationOwnerV1? fx = null,
    GlAccountWorkflowOwnerV1? financial = null, Func<PoWorkParticipants>? workParticipants = null) : IFinMasterUseConsumerV1
{
    internal const string Contract = "PUR-PO-01/1", JournalOwner = "Main.Pur.PurchaseOrder", Menu = "pur-po";
    public FinMasterConsumerIntentsV1 UseIntents { get; } = new(db);
    internal static byte[] Canonical<T>(T value) => RfqCommercialWire.Canonical(value, true);
    public static FieldRegistry.Field[] PermissionFields => [new("Source", "采购来源"), new("Commercial", "订单商业内容"), new("Result", "原命令回执")];
    internal Func<AuthorizationCatalogSnapshotV1> Catalog { get; init; } = AuthorizationCatalogV1.Capture;
    private Guid Tenant => db.CurrentTenantId;
    private DbTransaction Transaction => db.Database.CurrentTransaction!.GetDbTransaction();
    private static OrderPriceCorrectionException Missing() => Error("PO_NOT_FOUND", 404);
    private static readonly FxConsumerRouteV1 FxRoute = new(JournalOwner, "pur/po/v1/create-order", "TRANSACTION_FREEZE");
    private sealed record Site(string Legal, string SiteKey, string Mode, DateTimeOffset Until, Guid? FinanceContext);
    private sealed record BoundRate(Guid Command, Guid Result, byte[] UseRef, decimal Rate);
    private sealed record Header(Guid Id, string PoNo, Guid Creator, Guid? Department, string Legal, string SiteKey,
        string Mode, string Origin, Guid CreationKey, string ManifestHash, Guid Revision, string Supplier, string Currency);
    private sealed record Event(Guid Id, Guid Revision, long Ordinal, string Kind, byte[] Body, DateTimeOffset At);
    private sealed record ReadScope(string Legal, string Site, string Mode);
    private sealed record CommandRow(Guid Key, Guid Actor, string? SiteKey, Guid? GroupId, Guid? PoId,
        int Status, byte[] Response, Guid? OriginalKey, string? OriginalHash, byte[] Refs, string JournalOwner, Guid? Preparation, byte[] Scopes);
    private sealed record Evidence(string Version, byte[] Body, DateTimeOffset Until);

    private sealed class Access(UserPermissionContext actor, FieldPermissionDecisionV1 fields, Site[] sites, DateTimeOffset until)
    {
        internal UserPermissionContext Actor { get; } = actor;
        internal Site[] Sites { get; } = sites;
        internal DateTimeOffset Until { get; private set; } = until;
        internal bool CommittedOnly { get; init; }
        internal PurchaseReceiptDiscoveryDisclosureV1? ReceiptDiscovery { get; set; }
        internal List<Func<CancellationToken, Task>> FinalChecks { get; } = [];
        internal void Pin(DateTimeOffset limit) { if (limit < Until) Until = limit; }
        internal bool Can(string action) => Actor.ActionKeys.Contains(Menu + ":" + action);
        internal bool CanWrite(string field) => fields.Fields[field].CanWrite;
        internal Site At(string key)
        {
            var site = Sites.SingleOrDefault(s => s.SiteKey == key) ?? throw Missing();
            Pin(site.Until);
            return site;
        }
    }

    private Task<Access> AccessNow(CancellationToken ct, bool committedOnly = false) =>
        ReadCommercialAccess(db,authority,http,Catalog,ct,committedOnly);

    // 采购申请只在本事务内取得当前商业原件的读权，不取得订单命令权。
    internal static async Task<DateTimeOffset> RequireCommercialReader(CP6Context db, OperationsOwnerV1 authority,
        IHttpContextAccessor http, Func<AuthorizationCatalogSnapshotV1> catalog, Guid subject, string legal,
        string site, string mode, CancellationToken ct, bool execute=false)
    {
        var access=await ReadCommercialAccess(db,authority,http,catalog,ct,true);
        var permission=access.At(site);
        if (access.Actor.UserId!=subject || permission.Legal!=legal || permission.Mode!=mode) throw Missing();
        if (execute && (!access.Can("command.read") || !access.Can("create.prepare") || !access.Can("create.execute")
            || !access.CanWrite("Commercial") || !access.CanWrite("Source"))) throw Missing();
        return access.Until;
    }

    internal bool ParticipatesIn(CP6Context context,PurchaseRequestSourceOwner source)=>
        ReferenceEquals(context,db) && ReferenceEquals(pr,source) && authority.Owns(db);

    private static async Task<Access> ReadCommercialAccess(CP6Context db, OperationsOwnerV1 authority,
        IHttpContextAccessor http, Func<AuthorizationCatalogSnapshotV1> catalog, CancellationToken ct, bool committedOnly)
    {
        var tenant=db.CurrentTenantId;
        var subject = await authority.CurrentSubjectAsync(ct);
        var actor = await PostgreSqlPermissionReader.ReadAsync(db, subject, ct);
        var actions = await (from m in db.Sys_Menus.AsNoTracking()
                             join a in db.Sys_MenuActions.AsNoTracking() on m.MenuId equals a.MenuId
                             where m.MenuKey == Menu && m.Enable
                             select Menu + ":" + a.ActionCode).ToArrayAsync(ct);
        actor.ActionKeys.IntersectWith(actions);
        if (actor.UserId != subject || !new[] { "query", "source.read", "commercial.read" }.All(x => actor.ActionKeys.Contains(Menu + ":" + x)))
            throw Missing();
        var source = await new CurrentFieldPermissionSourceReaderV1(db, http, catalog).ReadTrustedSubjectAsync(Menu, subject, ct);
        Require(source.SubjectId == subject && source.TenantId == tenant && actor.RoleIds.Order().SequenceEqual(source.Roles.Select(r => r.RoleId).Order())
            && source.Fields.ToHashSet().SetEquals(PermissionFields.Select(f => f.Name)), "AUTHORITY_FENCE_UNAVAILABLE", 503);
        const string mapping = "PUR-PO/1";
        FieldPermissionUseV1[] uses = [FieldPermissionUseV1.Read, FieldPermissionUseV1.Write];
        var yes = FieldPermissionCheckV1.Allowed;
        var na = FieldPermissionCheckV1.NotApplicable;
        var fields = source.Evaluate(source.Versions(mapping), mapping,
            from f in source.Fields from u in uses select new FieldPermissionMappingV1(f, u, "/pur/po/v1/" + f, true, []),
            from f in source.Fields from u in uses select new FieldPermissionConstraintsV1(f, u, yes, yes, yes, na, na, yes, yes));
        Require(fields.IsAvailable, "AUTHORITY_FENCE_UNAVAILABLE", 503);
        if (!fields.Fields.Values.All(f => f.CanRead)) throw Missing();
        var sites = await db.Database.SqlQuery<Site>(GoodsReceiptStoreV1.AdmissionQuery($"""
            SELECT legal AS "Legal",site AS "SiteKey",mode AS "Mode",valid_until AS "Until",finance_context AS "FinanceContext" FROM cp6_po_v1.site_access
            WHERE tenant_id={tenant} AND subject={subject} AND valid_until>clock_timestamp()
            """, committedOnly, "cp6_pur_gr_v1.committed_tuple(xmin)")).ToArrayAsync(ct);
        if (sites.Length == 0) throw Missing();
        return new(actor, fields, sites, source.TenantExpiresAt is { } expiry ? new DateTimeOffset(expiry) : DateTimeOffset.MaxValue)
            { CommittedOnly = committedOnly };
    }

    private async Task<T> Run<T>(bool write, Func<Access, CancellationToken, Task<T>> work, CancellationToken ct)
    {
        Require(db.Database.IsNpgsql() && Tenant != Guid.Empty && authority.Owns(db) && db.Database.CurrentTransaction == null &&
            System.Transactions.Transaction.Current == null && !db.ChangeTracker.HasChanges(), "PO_OWNER_ATOMICITY_UNAVAILABLE", 503);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                if (write) await AuthenticationCompletionGateV1.AcquireAsync(db, ct);
                else await OperationsOwnerV1.HoldReadAuthorityFenceAsync(db, ct);
                var access = await AccessNow(ct);
                var result = await work(access, ct);
                foreach (var check in access.FinalChecks) await check(ct);
                if (access.Until <= clock.GetUtcNow() || await authority.CurrentSubjectAsync(ct) != access.Actor.UserId) throw Missing();
                ct.ThrowIfCancellationRequested();
                try { await tx.CommitAsync(ct); }
                catch (Exception ex) when (write && ex is not PostgresException && RolledBackConflict(ex) == null)
                { throw new OrderPriceCorrectionException("PO_OUTCOME_UNKNOWN", 503, ex); }
                return result;
            }
            catch (Exception e) when (RolledBackConflict(e) is { } conflict)
            {
                ct.ThrowIfCancellationRequested();
                if (attempt >= 3) throw new OrderPriceCorrectionException("TECHNICAL_RETRY", 503, conflict);
            }
            catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404) { throw Missing(); }
        }
    }

    private static PostgresException? RolledBackConflict(Exception error)
    {
        if (error is OrderPriceCorrectionException known)
        {
            if (known.Message != "AUTHORITY_FENCE_UNAVAILABLE" || known.InnerException == null) return null;
            error = known.InnerException;
        }
        if (error is not (PostgresException or InvalidOperationException or DbUpdateException)) return null;
        return error.GetBaseException() is PostgresException { SqlState: "40001" or "40P01" } conflict ? conflict : null;
    }

    private Task Lock(string kind, Guid id, CancellationToken ct) => db.Database.ExecuteSqlInterpolatedAsync(
        $"SELECT pg_advisory_xact_lock(hashtextextended({$"cp6-po/{Tenant:D}/{kind}/{id:D}"},0))", ct);

    private IQueryable<Header> Headers(bool committedOnly = false) => db.Database.SqlQuery<Header>(GoodsReceiptStoreV1.AdmissionQuery($"""
        SELECT id AS "Id",po_no AS "PoNo",creator AS "Creator",department AS "Department",legal AS "Legal",site AS "SiteKey",
               mode AS "Mode",source_kind AS "Origin",creation_key AS "CreationKey",manifest_hash AS "ManifestHash",
               initial_revision AS "Revision",supplier AS "Supplier",currency AS "Currency"
        FROM cp6_po_v1.orders WHERE tenant_id={Tenant}
        """, committedOnly, "cp6_pur_gr_v1.committed_tuple(xmin)"));

    private Task<Event[]> Events(Guid order, CancellationToken ct, bool committedOnly = false) => db.Database.SqlQuery<Event>(GoodsReceiptStoreV1.AdmissionQuery($"""
        SELECT id AS "Id",revision_id AS "Revision",ordinal AS "Ordinal",kind AS "Kind",body AS "Body",recorded_at AS "At"
        FROM cp6_po_v1.events WHERE tenant_id={Tenant} AND po_id={order}
        """, committedOnly, "cp6_pur_gr_v1.committed_tuple(xmin)", "\n ORDER BY ordinal")).ToArrayAsync(ct);

    private async Task<Site> ReadGroup(Access a, Guid group, CancellationToken ct, PurchaseReceiptDisclosureV1? admission = null)
    {
        var (source, final) = admission != null ? await rfq.ReadPoGroupForAdmissionAsync(Transaction, group, admission, ct)
            : a.ReceiptDiscovery is { } discovery ? await rfq.ReadPoGroupForDiscoveryAsync(Transaction, group, discovery, ct)
            : await rfq.ReadPoGroup(Transaction, group, ct);
        var site = a.At(source.Site);
        if (source.Legal != site.Legal || source.Mode != site.Mode || source.Finance != site.FinanceContext) throw Missing();
        a.Pin(source.Until);
        a.FinalChecks.Add(final);
        return site;
    }

    private async Task<Header> ReadOrder(Access a, Guid id, CancellationToken ct, PurchaseReceiptDisclosureV1? admission = null)
    {
        var h = await Headers(a.CommittedOnly).SingleOrDefaultAsync(o => o.Id == id, ct) ?? throw Missing();
        var site = a.At(h.SiteKey);
        if (site.Legal != h.Legal || site.Mode != h.Mode) throw Missing();
        await CheckScope(a, h.Creator, h.Department, ct);
        if (h.Origin == "RFQ") await ReadGroup(a, h.CreationKey, ct, admission);
        else await ReadAuthorizedOrder(a, h, false, ct, admission);
        await ReadOrderContents(a, site, h, ct, admission);
        return h;
    }

    private Task CheckScope(Access a, Guid creator, Guid? department, CancellationToken ct) =>
        CheckScope(db,a.Actor,creator,department,ct);

    private static async Task CheckScope(CP6Context db,UserPermissionContext actor,Guid creator,Guid? department,CancellationToken ct)
    {
        var allowed = actor.DataScopes.GetValueOrDefault(Menu, 1) switch
        {
            1 => creator == actor.UserId,
            2 => department.HasValue && department == actor.DeptId,
            3 => department.HasValue && actor.DeptId.HasValue && await PostgreSqlOrganizationV1.Healthy(db)
                .AnyAsync(d => d.Id == department && d.Path.StartsWith(actor.DeptPath), ct),
            4 => department.HasValue && actor.CustomDeptIds.GetValueOrDefault(Menu, []).Contains(department.Value),
            5 => true,
            _ => false
        };
        if (!allowed) throw Missing();
    }

    private sealed record DirectObject(Guid Creator,Guid? Department);
    internal static async Task CheckDirectScope(CP6Context db,UserPermissionContext actor,string legal,string site,string mode,
        Guid? preparation,Guid? order,CancellationToken ct)
    {
        if(preparation==null && order==null) return;
        var originals=await db.Database.SqlQuery<DirectObject>($"""
            SELECT creator AS "Creator",department AS "Department" FROM cp6_po_v1.preparations
              WHERE tenant_id={db.CurrentTenantId} AND id={preparation} AND generation=1 AND legal={legal}
                AND site={site} AND mode={mode} AND cp6_pur_gr_v1.committed_tuple(xmin)
            UNION ALL
            SELECT creator,department FROM cp6_po_v1.orders WHERE tenant_id={db.CurrentTenantId} AND id={order}
              AND legal={legal} AND site={site} AND mode={mode} AND cp6_pur_gr_v1.committed_tuple(xmin)
            """).ToArrayAsync(ct);
        if(preparation==null || originals.Length!=(order.HasValue?2:1)) throw Missing();
        foreach(var item in originals) await CheckScope(db,actor,item.Creator,item.Department,ct);
    }

    private async Task ReadOrderContents(Access a, Site site, Header h, CancellationToken ct, PurchaseReceiptDisclosureV1? admission = null)
    {
        var rates = await db.Database.SqlQuery<BoundRate>(GoodsReceiptStoreV1.AdmissionQuery($"""
            SELECT command_id AS "Command",result_id AS "Result",use_ref AS "UseRef",rate AS "Rate" FROM cp6_po_v1.rates
            WHERE tenant_id={Tenant} AND po_id={h.Id}
            """, a.CommittedOnly, "cp6_pur_gr_v1.committed_tuple(xmin)")).ToArrayAsync(ct);
        var discovery = a.ReceiptDiscovery;
        var atCommit = admission?.AtCommit;
        if (discovery != null) atCommit = discovery.BeforeReturn.Add;
        foreach (var rate in rates)
        {
            if (discovery != null) discovery.Fx.Add(t => ReadRate(rate, t));
            else if (admission == null) await ReadRate(rate, ct);
            else admission.Fx.Add(t => ReadRate(rate, t));
        }
        foreach (var ev in await Events(h.Id, ct, a.CommittedOnly))
        {
            var body = Parse<JsonElement>(ev.Body);
            if (body.TryGetProperty("evidence", out var evidence))
                foreach (var reference in evidence.Deserialize<RfqRef[]>(RfqCommercialWire.Json)!) await ReadEvidence(a, site, reference, false, ct);
        }
        if (admission == null) await ReadPoTaxes(a, site, h, ct);
        else admission.Tax.Add(t => ReadPoTaxesForAdmission(a, site, h, t));

        async Task ReadRate(BoundRate rate, CancellationToken token)
        {
            var engine = fx ?? throw Error("PO_FX_USE_REQUIRED", 503);
            var context = site.FinanceContext ?? throw Missing();
            var bound = atCommit == null ? await engine.ReadBoundInConsumer(context, a.Actor.UserId, FxRoute, rate.Command, token)
                : await engine.ReadBoundInConsumerForAdmissionAsync(db, context, a.Actor.UserId, FxRoute, rate.Command, atCommit, token);
            if (bound.Result.Id != rate.Result || bound.UseRef != Parse<FxExactRef>(rate.UseRef) || Number(bound.Rate, 28, 12) != rate.Rate) throw Missing();
        }
    }

    private async Task<Evidence> ReadEvidence(Access a, Site site, RfqRef reference, bool current, CancellationToken ct)
    {
        reference.Checked();
        var fact = await EvidenceAt(a, site, reference.Owner, reference.Id, current ? null : reference.Version, ct);
        Require(fact.Version == reference.Version, "PO_EVIDENCE_SUPERSEDED", 409);
        return fact;
    }

    private async Task<Evidence> EvidenceAt(Access a, Site site, string kind, string key, string? version, CancellationToken ct)
    {
        var fact = await db.Database.SqlQuery<Evidence>(GoodsReceiptStoreV1.AdmissionQuery($"""
            SELECT e.version AS "Version",e.body AS "Body",r.valid_until AS "Until"
            FROM cp6_po_v1.evidence e JOIN cp6_po_v1.evidence_readers r USING(tenant_id,site,kind,source_key)
            WHERE e.tenant_id={Tenant} AND e.legal={site.Legal} AND e.site={site.SiteKey} AND e.mode={site.Mode}
              AND e.kind={kind} AND e.source_key={key} AND r.subject={a.Actor.UserId}
              AND r.valid_until>clock_timestamp() AND (CAST({version} AS text) IS NULL OR e.version={version})
            """, a.CommittedOnly, "cp6_pur_gr_v1.committed_tuple(e.xmin) AND cp6_pur_gr_v1.committed_tuple(r.xmin)",
            "\n ORDER BY e.generation DESC LIMIT 1")).SingleOrDefaultAsync(ct) ?? throw Missing();
        a.Pin(fact.Until);
        return fact;
    }

    private Task<CommandRow?> FindKey(Guid key, CancellationToken ct) => db.Database.SqlQuery<CommandRow>($"""
        SELECT key AS "Key",actor AS "Actor",site AS "SiteKey",group_id AS "GroupId",po_id AS "PoId",status AS "Status",
               response AS "Response",original_key AS "OriginalKey",original_hash AS "OriginalHash",refs AS "Refs",journal_owner AS "JournalOwner",
               preparation_id AS "Preparation",read_scopes AS "Scopes"
        FROM cp6_po_v1.commands WHERE tenant_id={Tenant} AND (key={key} OR original_key={key})
        """).SingleOrDefaultAsync(ct);

    private async Task<RfqReply> Replay(Access a, CommandRow row, byte[]? input, CancellationToken ct,bool direct=false)
    {
        if ((!direct && row.Actor != a.Actor.UserId) || !a.Can("command.read")) throw Missing();
        var scopes = Parse<ReadScope[]>(row.Scopes).ToHashSet();
        var site = a.Sites.FirstOrDefault(s => scopes.Contains(new(s.Legal, s.SiteKey, s.Mode)) && (row.SiteKey == null || row.SiteKey == s.SiteKey)) ?? throw Missing();
        a.Pin(site.Until);
        if (row.Preparation is { } preparation) await ReadPreparation(a, preparation, ct);
        if (row.PoId is { } order)
        {
            var header = await ReadOrder(a, order, ct);
            if (Parse<JsonElement>(row.Response).TryGetProperty("effect", out var effect) &&
                effect.GetString() == "PO_WORK_RECORDED")
                await ReadFulfilment(a, header, false, ct);
        }
        else if (row.GroupId is { } group)
        {
            if (await FindStop(group, ct) is { } stop) await ReadStoppedGroup(a, group, stop, ct);
            else await ReadGroup(a, group, ct);
        }
        foreach (var reference in Parse<RfqRef[]>(row.Refs))
        {
            var fact = await ReadEvidence(a, site, reference, false, ct);
            if (reference.Owner == "PO_AUTHORIZED_BUNDLE") await CheckAuthorized(a, site, Parse<PoAuthorizedBundle>(fact.Body), false, ct);
        }
        var journal=new MainOwnerOperationJournalV1(db);
        var original = direct ? await journal.ReadCommitted(row.JournalOwner,row.Key,ct)
            : await journal.Read(row.JournalOwner, row.Key, ct);
        Require(original?.Actor == row.Actor && original.Contract == Contract, "PO_HISTORY_UNPROVEN", 503);
        if (input != null) Require(MainOwnerOperationJournalV1.Matches(original!, input), "PO_COMMAND_CONTENT_CONFLICT", 409);
        return new(row.Status, row.Response);
    }

    internal Task<RfqReply> Original(Guid key, CancellationToken ct) => Run(false, async (a, t) =>
    {
        if (!a.Can("command.read")) throw Missing();
        return await Replay(a, await FindKey(key, t) ?? throw Missing(), null, t);
    }, ct);
}
