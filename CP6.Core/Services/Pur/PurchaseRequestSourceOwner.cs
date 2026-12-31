using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Runtime.CompilerServices;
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
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Core.Services.Pur;

/// <summary>计划参与者在同一连接和事务内持有 Firm、份额、头部权威及命名空间原件，并记录一次消费。</summary>
public interface IPrPlanningParticipant
{
    Task<PrPlanningSource> HoldAndConsumeAsync(DbTransaction transaction, Guid tenant, string environment,
        PrPlanIntakeCommand request, CancellationToken ct);
}
public sealed record PrPlanningSource(DbTransaction Transaction, Guid Tenant, string Environment, string State, DateTimeOffset ValidUntil,
    byte[] AuthorizedRequest, byte[] SourcePortion, JsonElement SourceDigest, PrPegConversion[] Conversions);
public sealed record PrPegConversion(PrNativeRef Demand, string SourceLine, decimal CanonicalQuantity,
    long Numerator, long Denominator, PrNativeRef Evidence);
internal sealed record PrPlanningCaller(Guid Tenant, string Issuer, string Client, Guid Token, DateTimeOffset Expires);

public sealed partial class PurchaseRequestSourceOwner(CP6Context db, OperationsOwnerV1 authority,
    IDataProtectionProvider protection, TimeProvider clock, IHttpContextAccessor http, IPrPlanningParticipant? planning = null,
    BusinessPartnerFinanceReferenceReader? finance = null)
{
    public static FieldRegistry.Field[] PermissionFields => [new("Request", "申请内容"), new("Source", "来源份额"), new("Result", "命令结果")];
    private const string Resource = "pur-pr";
    internal Func<AuthorizationCatalogSnapshotV1> FieldCatalog { get; init; } = AuthorizationCatalogV1.Capture;
    private Guid Tenant => db.CurrentTenantId;
    private sealed record Grant(string Legal, string Site, Guid Policy, string Revision, string? Requester, string? Department,
        DateOnly Date, DateTimeOffset Until, bool Read, bool Draft, bool Claim);
    private sealed class Access(UserPermissionContext actor, FieldPermissionDecisionV1 fields, string environment, Grant[] grants, DateTimeOffset expires)
    {
        internal UserPermissionContext Actor => actor;
        internal FieldPermissionDecisionV1 FieldDecision => fields;
        internal string Environment => environment;
        internal Grant[] Grants => grants;
        internal DateTimeOffset Expires { get; private set; } = expires;
        internal Action<DateTimeOffset>? FinalCheck { get; set; }
        internal void RequireUntil(DateTimeOffset deadline) { if (deadline < Expires) Expires = deadline; }
    }
    private sealed record Option(Guid Id, string Item, string Uom, string Purpose, string Technical, string Estimate, string? Supplier,
        Guid? FinanceContext, string Availability, string? Reason, bool Disclosed);
    private sealed record Slot(Guid Command, Guid Pr, Guid Creator, string Legal, string Site, string? Department, string Kind, string Natural);
    private sealed record SourceLine(PrDraftLine Line, Guid Id, Guid Root, string RootOwner, string RootKey, string Generation,
        PrNativeRef Source, byte[] Portion, JsonElement OriginalDigest, PrNativeRef Authorization, Leaf[] Leaves);
    private sealed record Leaf(Guid Id, decimal CanonicalQuantity, string OriginalQuantity, string OriginalUom, PrNativeRef Demand,
        string SourceLine, PrNativeRef Mapping, long Numerator, long Denominator, PrNativeRef ConversionEvidence);
    private string Journal(string environment, Guid actor, string kind) => $"Main.Pur.Pr/{environment}/{actor:D}/{kind}";
    private static PrNativeRef Local(Guid id) => new(Owner, id.ToString("D"), "1");
    private static bool Equal<T>(string? stored, T expected) =>
        stored == null ? expected == null : JsonElement.DeepEquals(JsonDocument.Parse(stored).RootElement, Element(expected));

    private Task<T> Run<T>(PrPlanningCaller? caller, bool write, Func<Access, CancellationToken, Task<T>> work, CancellationToken ct)
    {
        if (!authority.Owns(db) || !db.Database.IsNpgsql() || Tenant == Guid.Empty || db.Database.CurrentTransaction != null
            || System.Transactions.Transaction.Current != null || db.ChangeTracker.HasChanges()) throw Error("OWNER_PARTICIPANT_UNPROVEN", 503);
        if (caller != null && caller.Tenant != Tenant) throw Error("NOT_AUTHORIZED", 403);
        return EngineeringIterationService.RetrySerialization(Attempt, ct);
        async Task<T> Attempt()
        {
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var committing = false;
            try
            {
                if (write) await AuthenticationCompletionGateV1.AcquireAsync(db, ct);
                else await OperationsOwnerV1.HoldReadAuthorityFenceAsync(db, ct);
                var access = await ReadAccess(caller, ct);
                var result = await work(access, ct);
                if (caller == null && await authority.CurrentSubjectAsync(ct) != access.Actor.UserId) throw Error("REAUTH_REQUIRED", 401);
                Need(access.Expires > clock.GetUtcNow(), "NOT_AUTHORIZED", 403);
                if (access.FinalCheck != null)
                {
                    var now = await db.Database.SqlQueryRaw<DateTimeOffset>("""SELECT clock_timestamp() AS "Value" """).SingleAsync(ct);
                    Need(access.Expires > now, "NOT_AUTHORIZED", 403);
                    access.FinalCheck(now);
                }
                ct.ThrowIfCancellationRequested();
                committing = true;
                await tx.CommitAsync(ct);
                return result;
            }
            catch (Exception ex) when (committing && write && ex is not Npgsql.PostgresException)
            {
                throw new OrderPriceCorrectionException("OPERATIONS_OUTCOME_UNKNOWN", 503, ex);
            }
        }
    }

    private async Task<Access> ReadAccess(PrPlanningCaller? caller, CancellationToken ct, ReceiptSite? receiptSite = null,
        bool discovery = false)
    {
        var env = await db.Database.SqlQuery<string>($"""
            SELECT environment_id AS "Value" FROM cp6_main_owner_v1.pr_installations WHERE tenant_id={Tenant}
            """).SingleOrDefaultAsync(ct) ?? throw Error("NOT_CONFIGURED", 503);
        var expires = DateTimeOffset.MaxValue;
        Guid actor;
        if (caller == null) actor = await authority.CurrentSubjectAsync(ct);
        else
        {
            actor = await db.Database.SqlQuery<Guid>($"""
                SELECT subject AS "Value" FROM cp6_main_owner_v1.pr_route_for({Tenant},{caller.Issuer},{caller.Client}) WHERE enabled
                """).SingleOrDefaultAsync(ct);
            Need(actor != Guid.Empty, "NOT_AUTHORIZED", 403);
            var until = await db.Database.SqlQuery<DateTimeOffset?>($"""
                SELECT cp6_main_owner_v1.pr_credential_until({Tenant},{caller.Issuer},{caller.Client},{caller.Token.ToString("D")}) AS "Value"
                """).SingleAsync(ct);
            Need(until.HasValue && until > clock.GetUtcNow() && caller.Expires > clock.GetUtcNow(), "NOT_AUTHORIZED", 403);
            expires = until!.Value < caller.Expires ? until.Value : caller.Expires;
        }
        var current = await PostgreSqlPermissionReader.ReadAsync(db, actor, ct);
        var fields = await new CurrentFieldPermissionSourceReaderV1(db,http,FieldCatalog).ReadTrustedSubjectAsync(Resource,actor,ct);
        Need(fields.SubjectId == actor && fields.TenantId == Tenant && fields.Fields.ToHashSet(StringComparer.Ordinal)
            .SetEquals(PermissionFields.Select(f => f.Name)) && current.RoleIds.Order().SequenceEqual(fields.Roles.Select(r => r.RoleId).Order()),
            "AUTHORITY_FENCE_UNAVAILABLE",503);
        if (fields.TenantExpiresAt is { } untilTenant && new DateTimeOffset(untilTenant) < expires)
            expires = new DateTimeOffset(untilTenant);
        var registered = await (from a in db.Sys_MenuActions.AsNoTracking() join m in db.Sys_Menus.AsNoTracking() on a.MenuId equals m.MenuId
            where m.Enable && m.MenuKey == Resource select a.ActionCode).ToArrayAsync(ct);
        current.ActionKeys.IntersectWith(registered.Select(a => Resource + ":" + a));
        Need(current.ActionKeys.Contains("pur-pr:query"), "NOT_AUTHORIZED", 403);
        if (receiptSite != null && !discovery)
            await new GoodsReceiptStoreV1(db).Hold(ReceiptSiteAddress(actor, receiptSite.Legal, receiptSite.Site),
                () => throw BpUseScopeGate.LockUnproven(), ct);
        var source = receiptSite == null
            ? (FormattableString)$"cp6_main_owner_v1.pr_access_for({Tenant},{actor})"
            : (FormattableString)$"cp6_main_owner_v1.pr_receipt_site_for({Tenant},{actor},{receiptSite.Legal},{receiptSite.Site},false)";
        var grants = await db.Database.SqlQuery<Grant>(FormattableStringFactory.Create($"""
            SELECT legal AS "Legal",site AS "Site",policy_id AS "Policy",revision AS "Revision",requester::text AS "Requester",
              department::text AS "Department",business_date AS "Date",valid_until AS "Until",can_read AS "Read",
              can_draft AS "Draft",can_claim AS "Claim" FROM {source.Format}
            WHERE can_read AND valid_until>clock_timestamp()
            """, source.GetArguments())).ToArrayAsync(ct);
        const string mapping = "PUR-PR-SOURCE-V1";
        FieldPermissionUseV1[] uses = [FieldPermissionUseV1.Read,FieldPermissionUseV1.Write];
        var mappings = fields.Fields.SelectMany(f => uses.Select(u => new FieldPermissionMappingV1(f,u,"/pur/pr/v1/" + f,true,[])));
        var allowed = FieldPermissionCheckV1.Allowed;
        var na = FieldPermissionCheckV1.NotApplicable;
        var constraints = fields.Fields.SelectMany(f => uses.Select(u => new FieldPermissionConstraintsV1(f,u,allowed,allowed,allowed,na,na,allowed,allowed)));
        var decision = fields.Evaluate(fields.Versions(mapping),mapping,mappings,constraints);
        Need(decision.IsAvailable,"AUTHORITY_FENCE_UNAVAILABLE",503);
        return new(current, decision, env, grants, expires);
    }
    private void Fields(Access access, bool write, params string[] fields)
    {
        foreach (var field in fields)
        {
            var decision = access.FieldDecision.Fields[field];
            Need(write ? decision.CanWrite : decision.CanRead, write ? "FIELD_WRITE_FORBIDDEN" : "FIELD_READ_FORBIDDEN", 403);
        }
    }
    private async Task<Grant> Scope(Access a, string legal, string site, Guid creator, bool write, CancellationToken ct,
        bool existing = false, string? objectDepartment = null)
    {
        var grant = a.Grants.SingleOrDefault(g => g.Legal == legal && g.Site == site && g.Until > clock.GetUtcNow());
        Need(grant != null && (!write || grant.Draft && a.Actor.ActionKeys.Contains("pur-pr:add")), write ? "NOT_AUTHORIZED" : "NOT_FOUND", write ? 403 : 404);
        var scope = a.Actor.DataScopes.GetValueOrDefault(Resource, 1);
        var department = ReadRef(existing ? objectDepartment : grant!.Department);
        Guid? deptId = department?.Owner == "Main IAM" && Guid.TryParse(department.Id, out var id) ? id : null;
        var allowed = scope switch
        {
            1 => creator == a.Actor.UserId, 5 => true, 2 => deptId.HasValue && deptId == a.Actor.DeptId,
            3 => deptId.HasValue && a.Actor.DeptId.HasValue && await PostgreSqlOrganizationV1.Healthy(db).AnyAsync(
                d => d.Id == deptId && d.Path.StartsWith(a.Actor.DeptPath), ct),
            4 => deptId.HasValue && a.Actor.CustomDeptIds.GetValueOrDefault(Resource, []).Contains(deptId.Value), _ => false
        };
        Need(allowed, "NOT_FOUND", 404);
        a.RequireUntil(grant!.Until);
        Fields(a, write, "Request", "Source"); Fields(a, false, "Result");
        return grant;
    }
    private Task<Option[]> Options(Grant scope, CancellationToken ct) => db.Database.SqlQuery<Option>($"""
        SELECT option_id AS "Id",item AS "Item",uom AS "Uom",purpose AS "Purpose",technical::text AS "Technical",
          estimate::text AS "Estimate",supplier::text AS "Supplier",finance_context AS "FinanceContext",
          availability AS "Availability",unavailable_reason AS "Reason",disclose_value AS "Disclosed"
          FROM cp6_main_owner_v1.pr_options_for({Tenant},{scope.Policy},{scope.Revision})
        """).ToArrayAsync(ct);

    private async Task<Slot?> FindSlot(Guid actor, string kind, Guid? command, string? natural, CancellationToken ct,
        HashSet<PlanLocation>? readableLocations = null)
    {
        var slots = db.Database.SqlQuery<Slot>($"""
            SELECT s.command_id AS "Command",s.pr_id AS "Pr",h.creator AS "Creator",h.legal AS "Legal",h.site AS "Site",
              h.department::text AS "Department",s.source_kind AS "Kind",s.natural_key::text AS "Natural" FROM cp6_main_owner_v1.pr_slots s
            JOIN cp6_main_owner_v1.pr_heads h USING(tenant_id,pr_id)
            WHERE s.tenant_id={Tenant} AND s.subject={actor} AND s.source_kind={kind}
              AND (s.command_id={command} OR s.natural_key=CAST({natural} AS jsonb))
            """);
        if (readableLocations != null)
        {
            var locations = db.Database.SqlQuery<PlanLocation>($"""
                SELECT legal AS "Legal", site AS "Site"
                FROM jsonb_to_recordset(CAST({Text(readableLocations)} AS jsonb)) AS g(legal text, site text)
                """);
            slots = slots.Where(s => locations.Any(g => g.Legal == s.Legal && g.Site == s.Site));
        }
        return await slots.SingleOrDefaultAsync(ct);
    }

    private async Task<JsonElement> Original(Access a, Slot slot, byte[]? candidate, CancellationToken ct)
    {
        await Scope(a, slot.Legal, slot.Site, slot.Creator, false, ct, true, slot.Department);
        var original = await new MainOwnerOperationJournalV1(db).Read(Journal(a.Environment, a.Actor.UserId, slot.Kind), slot.Command, ct);
        Need(original?.Actor == a.Actor.UserId && original.Objects.SequenceEqual([slot.Pr]), "ORIGINAL_UNAVAILABLE", 503);
        if (candidate != null) Need(MainOwnerOperationJournalV1.Matches(original!, candidate), "INTENT_PAYLOAD_CONFLICT", 409);
        var body = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(original!.Result)!;
        body["replayed"] = Element(true);
        return Element(body);
    }
    private static string Query(Guid key, bool plan) => plan ? $"/internal/pur/pr/v1/plan-intakes/by-request/{key:D}" : $"/api/pur/pr/v1/commands/{key:D}";
    private JsonElement PlanNotObserved(Guid key, string queryRef) =>
        Element(new { convertRequestId = key, outcome = "NOT_OBSERVED", replayed = false, queryRef,
            observedAt = Now(clock.GetUtcNow()), provesNoEffect = false });

    private JsonElement Missing(Guid key, bool plan, Guid? target = null) => plan
        ? PlanNotObserved(key, Query(key, true))
        : Element(new { commandId = key, outcome = "NOT_OBSERVED", replayed = false, effect = "NONE_OBSERVED", resource = (object?)null,
            errorCode = "NOT_OBSERVED", recordedAt = Now(clock.GetUtcNow()), queryRef = ChangeQuery(key,target), provesNoEffect = false });

    internal Task<JsonElement> ByCommand(Guid key, PrPlanningCaller? caller, CancellationToken ct,
        string? legalEntityKey = null, string? siteKey = null) => Run(caller, false, async (a, t) =>
    {
        if (caller != null) return await ReadPlanOriginal(a, key, null, legalEntityKey, siteKey, t);
        Fields(a, false, "Result", "Source", "Request");
        var slot = await FindSlot(a.Actor.UserId, "MANUAL", key, null, t);
        if(slot!=null) return await Original(a,slot,null,t);
        if(a.Grants.Length>0 && Can(a,"history.read") && Can(a,"source.read") && Can(a,"commercial.read") && Can(a,"approval.read")
            && await FindChange(key,t) is { Kind:BatchKind or GroupKind } change && change.Actor==a.Actor.UserId)
        {
            try { return await ChangeResult(a,await FrameFor(a,change.Pr,t),key,change,t); }
            catch(OrderPriceCorrectionException e) when(e.Status is 403 or 404) { return Missing(key,false); }
        }
        return Missing(key, false);
    }, ct);
}
