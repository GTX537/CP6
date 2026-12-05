using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using static CP6.Core.Services.Pur.RfqCommercialWire;

namespace CP6.Core.Services.Pur;

public sealed partial class RfqRevisionOwner(CP6Context db, OperationsOwnerV1 authority, IHttpContextAccessor http,
    PurchaseRequestSourceOwner pr, BusinessPartnerWorkspaceV1 partners, IDataProtectionProvider protection,
    TimeProvider clock, BusinessPartnerFinanceReferenceReader partnerFinance, GlAccountWorkflowOwnerV1 financial,
    FxPublicationOwnerV1 fx,Func<PurchaseOrderCommercialOwner>? purchaseOrder=null) : IFinMasterUseConsumerV1
{
    internal const string Menu = "pur-rfq", Contract = "PUR-RFQ-01/1", JournalPrefix = "Main.Pur.Rfq/";
    public FinMasterConsumerIntentsV1 UseIntents { get; } = new(db);
    public static FieldRegistry.Field[] PermissionFields => [new("Inquiry", "询价及来源"), new("Commercial", "报价与商业依据"), new("Result", "原命令结果")];
    internal Func<AuthorizationCatalogSnapshotV1> Catalog { get; init; } = AuthorizationCatalogV1.Capture;
    private Guid Tenant => db.CurrentTenantId;
    private static OrderPriceCorrectionException Missing() => Error("RFQ_NOT_FOUND", 404);
    private sealed class Access(UserPermissionContext actor, FieldPermissionDecisionV1 fields, RfqSite[] sites, DateTimeOffset until)
    {
        internal UserPermissionContext Actor { get; } = actor;
        internal FieldPermissionDecisionV1 Fields { get; } = fields;
        internal RfqSite[] Sites { get; } = sites;
        internal DateTimeOffset Until { get; private set; } = until;
        internal void Pin(DateTimeOffset expiry) { if (expiry < Until) Until = expiry; }
        internal Dictionary<(string Resource, string Action), OperationsAccessV1> Participants { get; } = [];
        internal bool Can(string action) => Actor.ActionKeys.Contains(Menu + ":" + action);
        internal RfqSite Site(string key)
        {
            var site = Sites.SingleOrDefault(s => s.Site == key) ?? throw Missing();
            Pin(site.Until);
            return site;
        }
    }

    private async Task<Access> AccessNow(CancellationToken ct)
    {
        var actorId = await authority.CurrentSubjectAsync(ct);
        var current = await PostgreSqlPermissionReader.ReadAsync(db, actorId, ct);
        var actions = await (from a in db.Sys_MenuActions.AsNoTracking()
                             join m in db.Sys_Menus.AsNoTracking()
            on a.MenuId equals m.MenuId
                             where m.Enable && m.MenuKey == Menu
                             select Menu + ":" + a.ActionCode).ToArrayAsync(ct);
        current.ActionKeys.IntersectWith(actions);
        if (current.UserId != actorId || !current.ActionKeys.Contains(Menu + ":query")) throw Missing();
        var fields = await new CurrentFieldPermissionSourceReaderV1(db, http, Catalog).ReadTrustedSubjectAsync(Menu, actorId, ct);
        Require(fields.SubjectId == actorId && fields.TenantId == Tenant && current.RoleIds.Order().SequenceEqual(fields.Roles.Select(r => r.RoleId).Order())
            && fields.Fields.ToHashSet().SetEquals(PermissionFields.Select(f => f.Name)), "AUTHORITY_FENCE_UNAVAILABLE", 503);
        FieldPermissionUseV1[] uses = [FieldPermissionUseV1.Read, FieldPermissionUseV1.Write];
        const string mapping = "PUR-RFQ/1";
        var yes = FieldPermissionCheckV1.Allowed;
        var na = FieldPermissionCheckV1.NotApplicable;
        var mappings = from f in fields.Fields from u in uses select new FieldPermissionMappingV1(f, u, "/pur/rfq/v1/" + f, true, []);
        var constraints = from f in fields.Fields from u in uses select new FieldPermissionConstraintsV1(f, u, yes, yes, yes, na, na, yes, yes);
        var decision = fields.Evaluate(fields.Versions(mapping), mapping, mappings, constraints);
        Require(decision.IsAvailable, "AUTHORITY_FENCE_UNAVAILABLE", 503);
        if (!decision.Fields["Inquiry"].CanRead) throw Missing();
        var sites = await db.Database.SqlQuery<RfqSite>($"""
            SELECT legal AS "Legal",site AS "Site",evidence_mode AS "Mode",valid_until AS "Until",finance_context AS "Finance"
            FROM cp6_rfq_v1.site_access WHERE tenant_id={Tenant} AND subject={actorId} AND valid_until>clock_timestamp()
            """).ToArrayAsync(ct);
        if (sites.Length == 0) throw Missing();
        return new(current, decision, sites, fields.TenantExpiresAt is { } end ? new DateTimeOffset(end) : DateTimeOffset.MaxValue);
    }

    private async Task<RfqSite> Visible(Access a, RfqDoc doc, CancellationToken ct)
    {
        var site = a.Site(doc.Site);
        if (site.Legal != doc.Legal) throw Missing();
        var dept = doc.Department;
        var allowed = a.Actor.DataScopes.GetValueOrDefault(Menu, 1) switch
        {
            1 => doc.RootCreator == a.Actor.UserId && doc.Creator == a.Actor.UserId,
            2 => dept.HasValue && dept == a.Actor.DeptId,
            3 => dept.HasValue && a.Actor.DeptId.HasValue && await PostgreSqlOrganizationV1.Healthy(db)
                .AnyAsync(d => d.Id == dept && d.Path.StartsWith(a.Actor.DeptPath), ct),
            4 => dept.HasValue && a.Actor.CustomDeptIds.GetValueOrDefault(Menu, []).Contains(dept.Value),
            5 => true,
            _ => false
        };
        if (!allowed || doc.Kind != "RFQ_REVISION" && !a.Fields.Fields["Commercial"].CanRead ||
            doc.Kind == "GROUP_CLAIM" && !a.Can("conversion.read")) throw Missing();
        return site;
    }

    private Task<T> Run<T>(bool write, Func<Access, CancellationToken, Task<T>> work, CancellationToken ct)
    {
        Require(db.Database.IsNpgsql() && authority.Owns(db) && Tenant != Guid.Empty && db.Database.CurrentTransaction == null &&
            System.Transactions.Transaction.Current == null && !db.ChangeTracker.HasChanges(), "OWNER_PARTICIPANT_UNPROVEN", 503);
        return EngineeringIterationService.RetrySerialization(Attempt, ct);
        async Task<T> Attempt()
        {
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            if (write) await AuthenticationCompletionGateV1.AcquireAsync(db, ct);
            else await OperationsOwnerV1.HoldReadAuthorityFenceAsync(db, ct);
            var a = await AccessNow(ct);
            var result = await work(a, ct);
            foreach (var participant in a.Participants.Values)
                await authority.ValidateFinalAuthorityAsync(participant, a.Actor.UserId, ct);
            if (await authority.CurrentSubjectAsync(ct) != a.Actor.UserId) throw Error("REAUTH_REQUIRED", 401);
            if (a.Until <= clock.GetUtcNow()) throw Missing();
            ct.ThrowIfCancellationRequested();
            try { await tx.CommitAsync(ct); }
            catch (Exception ex) when (write && ex is not PostgresException)
            { throw new OrderPriceCorrectionException("RFQ_OUTCOME_UNKNOWN", 503, ex); }
            return result;
        }
    }

    private async Task<OperationsAccessV1> Participant(Access a, string resource, string action, CancellationToken ct)
    {
        if (a.Participants.TryGetValue((resource, action), out var existing)) return existing;
        var access = new OperationsAccessV1(db, authority, await authority.AuthorityAsync(resource, action, ct));
        a.Participants.Add((resource, action), access);
        return access;
    }

    private IQueryable<RfqDoc> Docs() => db.Database.SqlQuery<RfqDoc>($"""
        SELECT r.id AS "Id",q.id AS "Root",q.number AS "Number",q.creator AS "RootCreator",q.department AS "Department",
            q.site AS "Site",q.legal AS "Legal",q.purpose AS "Purpose",r.kind AS "Kind",r.family AS "Family",
            r.revision AS "Revision",r.predecessor AS "Predecessor",r.creator AS "Creator",coalesce(s.token,e.token,r.token) AS "Token",
            coalesce(e.content,r.content) AS "Content",encode(coalesce(sha256(e.content),r.content_hash),'hex') AS "Hash",
            greatest(r.created_at,e.recorded_at,s.recorded_at) AS "UpdatedAt"
        FROM cp6_rfq_v1.records r JOIN cp6_rfq_v1.rfqs q ON q.tenant_id=r.tenant_id AND q.id=r.rfq_id
        LEFT JOIN LATERAL (SELECT x.content,x.token,x.recorded_at FROM cp6_rfq_v1.edits x WHERE x.tenant_id=r.tenant_id AND x.record_id=r.id
             ORDER BY x.position DESC LIMIT 1) e ON true
        LEFT JOIN LATERAL (SELECT x.token,x.recorded_at FROM cp6_rfq_v1.states x WHERE x.tenant_id=r.tenant_id AND x.record_id=r.id
             ORDER BY x.position DESC LIMIT 1) s ON true WHERE r.tenant_id={Tenant}
        """);

    private Task<int> Lock(string key, CancellationToken ct) => db.Database.ExecuteSqlInterpolatedAsync(
        $"SELECT pg_advisory_xact_lock(hashtextextended({$"cp6-rfq/{Tenant:D}/{key}"},0))", ct);

    private Task<RfqCommandRow?> FindCommand(Guid id, CancellationToken ct) =>
        db.Database.SqlQuery<RfqCommandRow>($"""
            SELECT actor AS "Actor",legal AS "Legal",site AS "Site",journal_owner AS "Journal",record_id AS "Record",
                status AS "Status",response AS "Response",sources AS "Sources" FROM cp6_rfq_v1.commands WHERE tenant_id={Tenant} AND command_id={id}
            """).SingleOrDefaultAsync(ct);

    private async Task<RfqReply> Replay(Access a, Guid key, RfqCommandRow command, byte[]? input, CancellationToken ct)
    {
        if (command.Actor != a.Actor.UserId || !a.Can("command.read") || !a.Fields.Fields["Result"].CanRead ||
            a.Site(command.Site).Legal != command.Legal) throw Missing();
        var reads = new OriginalReads();
        if (command.Record is Guid id) await Readable(a, id, null, ct, reads);
        foreach (var source in Parse<RfqSourceOriginal[]>(command.Sources))
            await Source(a, a.Site(command.Site), source.Kind, source.Key, source.Version, ct, reads);
        var original = await new MainOwnerOperationJournalV1(db).Read(command.Journal, key, ct);
        Require(original != null && original.Actor == a.Actor.UserId && original.Contract == Contract, "RFQ_HISTORY_UNPROVEN", 503);
        if (input != null) Require(MainOwnerOperationJournalV1.Matches(original!, input), "RFQ_COMMAND_CONTENT_CONFLICT", 409);
        return new(command.Status, command.Response);
    }

    internal Task<RfqReply> Original(Guid id, CancellationToken ct) => Run(false, async (a, t) =>
    {
        if (!a.Can("command.read") || !a.Fields.Fields["Result"].CanRead) throw Missing();
        if (await FindCommand(id, t) is { } command) return await Replay(a, id, command, null, t);
        var fence = await FindFence(id, t) ?? throw Missing();
        await ReadFence(a, fence, t);
        return new RfqReply(200, fence.Response);
    }, ct);

    internal Task<object> Options(CancellationToken ct) => Run<object>(false, (a, t) => Task.FromResult<object>(new
    {
        actorKey = a.Actor.UserId.ToString("D"),
        sites = a.Sites.Select(s => new { siteKey = s.Site, legalEntityKey = s.Legal, evidenceMode = s.Mode }),
        capabilities = a.Actor.ActionKeys.Order(StringComparer.Ordinal),
        canWriteInquiry = a.Fields.Fields["Inquiry"].CanWrite,
        canWriteCommercial = a.Fields.Fields["Commercial"].CanWrite,
        canReadCommercial = a.Fields.Fields["Commercial"].CanRead
    }), ct);

    private static T Data<T>(RfqDoc doc) => Parse<RfqContent<T>>(doc.Content).Data;
    private static void Cas(RfqDoc doc, string expected) => Require(Convert.ToBase64String(doc.Token) == expected, "RFQ_VERSION_CONFLICT", 409);
    private static byte[] Token() => RandomNumberGenerator.GetBytes(8);
    private sealed record Result(RfqDoc Doc, string Effect, int Status, RfqSite Scope, List<RfqUseFinal>? Uses = null, string? RejectionCode = null);

    internal Task<RfqReply> Command(string action, Guid? target, string path, string method, Guid key, byte[] raw, CancellationToken ct) =>
        Run(true, async (a, t) =>
        {
            Require(key != Guid.Empty && raw.Length is > 0 and <= 2097152, "RFQ_INVALID_INPUT", 400);
            var input = CommandInput(method, path, raw);
            await Lock("command/" + key.ToString("D"), t);
            if (await FindCommand(key, t) is { } saved) return await Replay(a, key, saved, input, t);
            if (await FindFence(key, t) is { } fence)
            {
                await ReadFence(a, fence, t);
                Require(fence.Original == key && fence.OriginalHash == Hash(input), "RFQ_COMMAND_CONTENT_CONFLICT", 409);
                throw Error("RFQ_COMMAND_FENCED", 410);
            }
            var required = action switch { "quote.create" or "quote.successor" => "quote.edit", "price.successor" => "price.edit", _ => action };
            if (!a.Can(required) || !a.Fields.Fields["Result"].CanRead) throw Missing();
            var commercial = action is not ("create" or "revision.create" or "issue" or "draft.edit");
            if (!a.Fields.Fields[commercial ? "Commercial" : "Inquiry"].CanWrite) throw Missing();
            ValidateCommand(raw);
            var result = await Apply(a, action, target, key, raw, t);
            var doc = result.Doc;
            var journalOwner = JournalPrefix + (result.Uses?.FirstOrDefault()?.Ledger.ToString("N") ?? "local");
            var body = JsonSerializer.SerializeToUtf8Bytes(new
            {
                commandId = key,
                outcome = result.RejectionCode != null ? "REJECTED" : result.Status == 202 ? "ACCEPTED" : "SUCCEEDED",
                effect = result.Effect,
                replayed = false,
                changed = result.Effect != "ORIGINAL_RESULT_RETURNED",
                resource = new
                {
                    kind = doc.Kind,
                    id = doc.Id,
                    businessVersion = doc.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    version = Convert.ToBase64String(doc.Token)
                },
                currentReadable = true,
                errorCode = result.RejectionCode,
                recordedAt = clock.GetUtcNow(),
                operationUrl = $"/api/pur/rfq/v1/commands/{key:D}"
            }, RfqCommercialWire.Json);
            var journal = new MainOwnerOperationJournalV1(db);
            var receipts = result.Uses?.Select(u => u.Receipt).ToArray() ?? [];
            await journal.Store(journalOwner, Contract, key, a.Actor.UserId, input, new { Response = body, MasterUseReceipts = receipts },
                [doc.Id], new { action, doc.Root, doc.Id, doc.Hash, originalBytes = raw.Length, canonicalization = Canon }, t);
            var sources = Canonical(Parse<RfqContent<JsonElement>>(doc.Content).Sources);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_rfq_v1.commands(tenant_id,command_id,actor,legal,site,journal_owner,record_id,status,response,sources)
                  VALUES({Tenant},{key},{a.Actor.UserId},{result.Scope.Legal},{result.Scope.Site},{journalOwner},{doc.Id},{result.Status},{body},{sources})
                """, t);
            foreach (var use in result.Uses ?? [])
            {
                await use.Participant.FinalizeAsync(use.Intent, use.Subject, use.Receipt, key, doc.Id, t);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_rfq_v1.tax_receipts VALUES({Tenant},{doc.Id},{use.Receipt.Id},
                        {Canonical(use.Subject)},{Canonical(use.Receipt)})
                    """, t);
            }
            await Readable(a, doc.Id, doc.Kind, t);
            return new RfqReply(result.Status, body);
        }, ct);
}
