using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.GlAccountWorkflowStoreV1;

namespace CP6.Core.Services.Fin;

public sealed partial class GlAccountWorkflowOwnerV1
{
    private async Task RequireProfessionalSource(Frame frame, IFinanceMasterContentV1 body, DateOnly from,
        DateOnly? until, CancellationToken ct)
    {
        if (body is not GlAccountContentV1 && (from < body.From ||
            body.ToExclusive.HasValue && (!until.HasValue || until > body.ToExclusive)))
            throw Error("MASTER_VERSION_INTERVAL_UNPROVEN",503);
        if (body is SupplierBankVersionV1 bank) await RequireBankBasis(frame,bank,from,until,ct);
        if (body is TaxCodeContentV1 tax)
        {
            var allowed = await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS (SELECT FROM cp6_fin_gl_v1.tax_policies
                    WHERE tenant_id={db.CurrentTenantId} AND ledger_id={frame.Id} AND id={tax.PolicyId}
                    AND enabled AND valid_dates @> daterange({from},{until},'[)')
                    AND rate_text={tax.Rate} AND direction={tax.Direction} AND recoverable={tax.Recoverable}
                    AND jurisdiction_key={tax.JurisdictionKey} AND category_key={tax.TaxCategoryKey}
                    AND allowed_uses @> {tax.AllowedUses}) AS "Value"
                """).SingleAsync(ct);
            if (!allowed) throw Error("TAX_POLICY_UNPROVEN",422);
        }
        if (body is CostCenterContentV1 center)
            await RequireCenterSource(frame, center, from, until, ct);
    }

    private async Task RequireCenterSource(Frame frame, CostCenterContentV1 center, DateOnly from,
        DateOnly? until, CancellationToken ct)
    {
        if (center.Source is not { Id: var id, Purpose:"COST_ATTRIBUTION" } source || id == Guid.Empty ||
            string.IsNullOrWhiteSpace(source.Version) || source.Digest?.Length != 64)
            throw Error("CENTER_SOURCE_UNPROVEN",422);
        var registered = await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT FROM cp6_fin_gl_v1.center_sources WHERE tenant_id={db.CurrentTenantId}
              AND ledger_id={frame.Id} AND owner_key={source.Owner} AND source_id={id} AND enabled
              AND valid_dates @> daterange({from},{until},'[)')) AS "Value"
            """).SingleAsync(ct);
        if (!registered) throw Error("CENTER_SOURCE_UNPROVEN",422);

        var choices = await CurrentSourceChoices(frame,center.CenterType,id,ct);
        if (!choices.Any(choice => choice.Source == source && choice.OccurrenceId == center.OccurrenceId))
            throw Error("CENTER_SOURCE_UNPROVEN",422);
    }

    // 历史原件可保留失效版本。披露绑定当前来源对象读权，不用新版本替换旧引用。
    private async Task RequireSourceDisclosure(Frame frame, IFinanceMasterContentV1 body, CancellationToken ct)
    {
        if (body is not CostCenterContentV1 { Source: { } source } center) return;
        switch (center.CenterType)
        {
            case "MACHINE":
                var machines = await SourceAccess(frame,OperationsOwnerV1.Machine,ct);
                await machines.RequireResourceSource(db,"MACHINE",source.Id,ct);
                break;
            case "PROCESS":
                var routings = await SourceAccess(frame,OperationsOwnerV1.EngineeringRouting,ct);
                await routings.RequireEngineeringRouting(source.Id,ct);
                break;
            case "DEPARTMENT":
                if (!frame.Actor.ActionKeys.Contains("pub-dept:query") ||
                    !await db.Sys_Depts.AsNoTracking().AnyAsync(row=>row.Id==source.Id,ct))
                    throw Error("OBJECT_FORBIDDEN",403);
                break;
            default:
                throw Error("CENTER_TYPE_INVALID",422);
        }
    }

    private sealed record CenterSourceChoice(string Name, FinancialSourceRefV1 Source, Guid? OccurrenceId);

    private async Task<CenterSourceChoice[]> CurrentSourceChoices(Frame frame,string type,Guid id,CancellationToken ct)
    {
        const string purpose = "COST_ATTRIBUTION";
        switch (type)
        {
            case "DEPARTMENT":
                if (!frame.Actor.ActionKeys.Contains("pub-dept:query")) throw Error("OBJECT_FORBIDDEN",403);
                var departments = await db.Sys_Depts.AsNoTracking().ToDictionaryAsync(row => row.Id,ct);
                var version = await iam.Version("dept:" + id.ToString("D"),ct);
                if (!departments.TryGetValue(id,out var dept) || version == "absent" ||
                    !IamUserAdministrationV1.DepartmentAvailable(id,departments) ||
                    !IamDepartmentAdministrationV1.StructureValid(id,departments)) return [];
                var digest = Digest(Encode(new { dept.Id,dept.ParentId,dept.DeptCode,dept.DeptName,dept.Path,
                    dept.LeaderId,dept.Sort,dept.Enable,version }));
                return [new(dept.DeptName,new("Main.Iam.Department.v1",id,version,digest,purpose),null)];
            case "MACHINE":
                var access = await SourceAccess(frame,OperationsOwnerV1.Machine,ct);
                var machines = new ResourceSourceStoreV1(db);
                var machine = await machines.ReadSnapshot(access,"MACHINE",id,ct);
                var reference = machine.Reference;
                return machine.SourceEnabled ? [new(id.ToString("D"),new(reference.Owner,id,reference.Version,reference.Digest,purpose),null)] : [];
            case "PROCESS":
                var routingAccess = await SourceAccess(frame,OperationsOwnerV1.EngineeringRouting,ct);
                await routingAccess.RequireEngineeringRouting(id,ct);
                var routes = new EngineeringRoutingStoreV1(db);
                var route = await routes.ReadSnapshot(id,ct);
                var source = new FinancialSourceRefV1(route.Reference.Owner,id,route.Reference.Version,route.Reference.Digest,purpose);
                return route.Body.Operations.Select(op => new CenterSourceChoice(op.Name,source,op.OccurrenceId)).ToArray();
            default:
                throw Error("CENTER_TYPE_INVALID",422);
        }
    }

    public Task<object> ProfessionalLegacy(Guid context, Func<CancellationToken,Task<Guid>> current,CancellationToken ct)
        => With(context,current,async (frame,token) =>
        {
            RequireOriginalRead(frame.Actor,"WITHHELD");
            var ids = db.Database.SqlQuery<Guid>($"""
                SELECT legacy_id AS "Value" FROM cp6_fin_gl_v1.legacy_sources WHERE tenant_id={db.CurrentTenantId}
                    AND ledger_id={frame.Id} AND master_kind={masterKind}
                """);
            if (masterKind == FinanceMasterRulesV1.Tax)
            {
                var rows = await db.TaxCodes.AsNoTracking().Where(row => ids.Contains(row.Id)).OrderBy(row=>row.Code)
                    .Select(row=>new { row.Id,row.TenantId,row.Code,row.Name,row.Rate,row.Direction,row.Recoverable,row.IsActive,
                        row.Creator,row.CreateDate,row.Modifier,row.ModifyDate }).ToArrayAsync(token);
                return rows.Select(row=>new { row.Id,row.TenantId,row.Code,row.Name,rate=row.Rate.ToString("F6",System.Globalization.CultureInfo.InvariantCulture),
                    direction=(int)row.Direction,row.Recoverable,row.IsActive,row.Creator,row.CreateDate,row.Modifier,row.ModifyDate,
                    kind="LEGACY_UNPROVEN" }).ToArray();
            }
            return await db.CostCenters.AsNoTracking().Where(row=>ids.Contains(row.Id)).OrderBy(row=>row.Code)
                .Select(row=>new { row.Id,row.TenantId,row.Code,row.Name,type=(int)row.Type,row.ParentId,row.LinkMachineId,row.IsActive,
                    row.Creator,row.CreateDate,row.Modifier,row.ModifyDate,kind="LEGACY_UNPROVEN" }).ToArrayAsync(token);
        },ct);

    private sealed record TaxPolicyChoice(Guid Id,string Rate,string Direction,bool Recoverable,string JurisdictionKey,
        string TaxCategoryKey,string[] AllowedUses);

    public Task<object> ProfessionalOptions(Guid context,DateOnly date,string? centerType,
        Func<CancellationToken,Task<Guid>> current,CancellationToken ct) => With(context,current,async (frame,token) =>
    {
        RequireAction(frame.Actor,"view");
        RequireDisclosure(frame.Actor);
        if (masterKind == FinanceMasterRulesV1.Tax)
            return await db.Database.SqlQuery<TaxPolicyChoice>($"""
                SELECT id AS "Id",rate_text AS "Rate",direction AS "Direction",recoverable AS "Recoverable",
                  jurisdiction_key AS "JurisdictionKey", category_key AS "TaxCategoryKey",allowed_uses AS "AllowedUses"
                FROM cp6_fin_gl_v1.tax_policies WHERE tenant_id={db.CurrentTenantId} AND ledger_id={frame.Id}
                  AND enabled AND valid_dates @> {date} ORDER BY jurisdiction_key,category_key,rate_text,id
                """).ToArrayAsync(token);
        var owner = centerType switch { "DEPARTMENT" => "Main.Iam.Department.v1", "PROCESS" => EngineeringRoutingValuesV1.Owner,
            "MACHINE" => ResourceSourceStoreV1.Owner, _ => throw Error("CENTER_TYPE_INVALID",422) };
        var ids = await db.Database.SqlQuery<Guid>($"""
            SELECT source_id AS "Value" FROM cp6_fin_gl_v1.center_sources WHERE tenant_id={db.CurrentTenantId}
              AND ledger_id={frame.Id} AND owner_key={owner} AND enabled AND valid_dates @> {date} ORDER BY source_id
            """).ToArrayAsync(token);
        var options = new List<CenterSourceChoice>();
        foreach (var id in ids)
        {
            try { options.AddRange(await CurrentSourceChoices(frame,centerType!,id,token)); }
            catch (Erp.OrderPriceCorrectionException error) when (error.Message == "OBJECT_FORBIDDEN") { }
        }
        return options;
    },ct);

    private async Task<OperationsAccessV1> SourceAccess(Frame frame, string resource, CancellationToken ct)
    {
        if (operations is null) throw Error("SOURCE_AUTHORITY_UNAVAILABLE",503);
        var authority = await operations.AuthorityAsync(resource,"query",ct);
        if (authority.Actor.UserId != frame.Actor.UserId) throw Error("REAUTH_REQUIRED",401);
        var access = new OperationsAccessV1(db,operations,authority);
        frame.FinalChecks.Add(final => operations.ValidateFinalAuthorityAsync(access,frame.Actor.UserId,final));
        return access;
    }

    public Task<object> Selection(Guid context, Guid? rootId, Guid? machineId, DateOnly date, string purpose,
        string? jurisdiction, string? category, string? currency, Func<CancellationToken,Task<Guid>> current, CancellationToken ct)
        => With(context,current,async (frame,token) =>
        {
            RequireAction(frame.Actor,"view");
            RequireDisclosure(frame.Actor);
            if (date == default || date == DateOnly.MaxValue) throw Error("INVALID_EFFECTIVE_INTERVAL",422);
            var graph = await Graph(frame,token);
            var currentParts = graph.AsOf(date);
            if (masterKind == FinanceMasterRulesV1.Center)
            {
                if (purpose is not ("BUDGET_DIMENSION" or "EXPENSE_DIMENSION" or "COST_ATTRIBUTION"))
                    throw Error("CENTER_USE_DENIED",422);
                var selected = rootId.HasValue ? currentParts.GetValueOrDefault(rootId.Value) : null;
                if (selected?.Content is CostCenterContentV1 {CenterType:"MACHINE"} center)
                {
                    if (center.Source == null || machineId.HasValue && machineId != center.Source.Id)
                        throw Error("CENTER_SOURCE_UNPROVEN",422);
                    machineId = center.Source.Id;
                }
                if (machineId is Guid machine)
                {
                    var matches = currentParts.Values.Where(p => p.Content is CostCenterContentV1
                        { CenterType:"MACHINE", Source: { Owner:ResourceSourceStoreV1.Owner } source } && source.Id == machine).ToArray();
                    if (matches.Length != 1 || rootId.HasValue && matches[0].Root != rootId)
                        throw Error(matches.Length > 1 ? "MACHINE_INTERVAL_CONFLICT" : "CENTER_SOURCE_UNPROVEN",422);
                    selected = matches[0];
                }
                if (selected == null || (await store.Root(frame.Id,selected.Root,token)).ControlState != "ENABLED")
                    throw Error("CENTER_NOT_AVAILABLE",422);
                foreach (var part in graph.Ancestors(selected,date))
                    await RequireProfessionalSource(frame,part.Content,date,date.AddDays(1),token);
                GlAccountContentRulesV1.RequireProfessional(frame.Book,frame.Ledger.Currency,date,date.AddDays(1));
                return new { kind="OBSERVED_AS_OF", rootId=selected.Root, selected.Segment.VersionId, date, purpose, isExecutionPermit=false };
            }
            var tax = await ObserveTax(frame,graph,rootId,date,purpose,jurisdiction,category,currency,token);
            return new { kind="OBSERVED_AS_OF", rootId, tax.VersionId, tax.Content.Rate, tax.Content.Recoverable,
                tax.Content.PolicyId, date, purpose, isExecutionPermit=false };
        },ct);

    private async Task<(Guid VersionId, TaxCodeContentV1 Content)> ObserveTax(Frame frame, GlAccountGraphV1 graph,
        Guid? root, DateOnly date, string purpose, string? jurisdiction, string? category, string? currency, CancellationToken ct)
    {
        if (root is not Guid id || graph.Current(id,date) is not { Content: TaxCodeContentV1 tax } part)
            throw Error("MASTER_NOT_CONFIGURED_NO_ZERO_FALLBACK",422);
        if ((await store.Root(frame.Id,id,ct)).ControlState != "ENABLED" || !tax.AllowedUses.Contains(purpose) ||
            tax.JurisdictionKey != jurisdiction || tax.TaxCategoryKey != category || !frame.Book.Currencies.Contains(currency))
            throw Error("TAX_USE_DENIED",422);
        GlAccountContentRulesV1.RequireProfessional(frame.Book,frame.Ledger.Currency,date,date.AddDays(1));
        await RequireProfessionalSource(frame,tax,date,date.AddDays(1),ct);
        return (part.Segment.VersionId,tax);
    }
}
