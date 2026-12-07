using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.GlAccountWorkflowStoreV1;

namespace CP6.Core.Services.Fin;

public sealed partial class GlAccountWorkflowOwnerV1
{
    // 外层商业原件读取准确税码版本时，保留专业资料历史页的账套、内容字段和源对象判定。
    internal Task RequirePurchaseTaxHistory(Guid context,Guid actorId,FinancialSourceRefV1 reference,CancellationToken ct) =>
        RequireTaxHistory(context, actorId, reference, sales: false, ct);

    internal Task RequireSalesTaxHistory(Guid context, Guid actorId, FinancialSourceRefV1 reference, CancellationToken ct) =>
        RequireTaxHistory(context, actorId, reference, sales: true, ct);

    private async Task RequireTaxHistory(Guid context, Guid actorId, FinancialSourceRefV1 reference, bool sales, CancellationToken ct)
    {
        _=FinMasterUseParticipantV1.Native(db);
        var tax=ForProfessional("tax");
        var actor=await PostgreSqlPermissionReader.ReadAsync(db,actorId,ct);
        var ledger=await tax.RequireContext(context,actorId,ct);
        tax.RequireOriginalRead(actor,"NOT_FOUND_OR_NOT_VISIBLE");
        await RequireDeclared(actor,Resource,"tax-view",ct);
        await RequireDeclared(actor,Resource,"tax-history",ct);
        var book=await tax.store.Book(ledger.Id,ct) ?? throw Error("NOT_FOUND_OR_NOT_VISIBLE",404);
        if (reference.Owner!="FIN-MASTER" || reference.Purpose!="FIN_MASTER_VERSION" || !Guid.TryParse(reference.Version,out var versionId))
            throw Error("NOT_FOUND_OR_NOT_VISIBLE",404);
        var version=await tax.store.Version(ledger.Id,reference.Id,versionId,ct);
        if(version.Digest!=reference.Digest || sales && version.Content is not TaxCodeContentV1 { Direction: "OUTPUT" })
            throw Error("NOT_FOUND_OR_NOT_VISIBLE",404);
        await tax.RequireSourceDisclosure(new Frame(actor,ledger,book),version.Content,ct);
    }

    private Task<bool> HasUseSchema(CancellationToken ct) => db.Database.SqlQueryRaw<bool>(
        """SELECT pg_catalog.to_regclass('cp6_fin_gl_v1.use_registrations') IS NOT NULL AS "Value" """).SingleAsync(ct);

    private async Task<FinMasterRegistrationV1?> Registration(Guid ledger, Type consumer, string purpose, CancellationToken ct)
    {
        // 升级前的数据库仍使用原专业单据合同。登记禁用与从未登记须分别处理。
        if (!await HasUseSchema(ct)) return null;
        var type = consumer.FullName;
        return await db.Database.SqlQuery<FinMasterRegistrationV1>($"""
            SELECT id AS "Id", consumer_owner AS "ConsumerOwner", service_type AS "ServiceType", purpose AS "Purpose",
                journal_prefix AS "JournalPrefix", result_contract AS "ResultContract", subledger AS "Subledger",
                revision AS "Revision", enabled AS "Enabled"
            FROM cp6_fin_gl_v1.use_registrations WHERE tenant_id={db.CurrentTenantId} AND ledger_id={ledger}
              AND service_type={type} AND purpose={purpose}
            """).SingleOrDefaultAsync(ct);
    }

    internal Task<FinMasterRegistrationV1?> RateAttributionRegistrationAsync(Guid ledger, CancellationToken ct)
        => Registration(ledger, typeof(ManufacturingRateOwnerV1), "COST_ATTRIBUTION", ct);

    internal async Task<FinancialSourceRefV1> RequireRateCenterRefAsync(Guid ledger, Guid root, Guid version, Guid actorId, Guid occurrence,
        DateOnly from, DateOnly? toExclusive, CancellationToken ct)
    {
        var professional = ForProfessional("center");
        var actor = await PostgreSqlPermissionReader.ReadAsync(db, actorId, ct);
        professional.RequireAction(actor, "view");
        professional.RequireDisclosure(actor);
        await RequireDeclared(actor, Resource, "center-view", ct);
        var graph = new GlAccountGraphV1(await professional.store.Roots(ledger).ToArrayAsync(ct),
            await professional.store.Graph(ledger, ct));
        var selected = graph.Current(root, from);
        if (selected == null || selected.Content is not CostCenterContentV1 || selected.Segment.VersionId != version)
            throw Error("CENTER_SOURCE_UNPROVEN", 422);
        var chain = graph.Ancestors(selected, from).ToArray();
        if (chain.Any(piece => piece.Segment.ToExclusive is DateOnly end && (toExclusive == null || end < toExclusive))
            || !chain.Any(piece => piece.Content is CostCenterContentV1 { CenterType: "PROCESS" } process && process.OccurrenceId == occurrence))
            throw Error("RATE_CENTER_SCOPE_MISMATCH", 422);
        return new("FIN-MASTER", root, version.ToString("D"), selected.Digest, "FIN_MASTER_VERSION");
    }

    private static string UseKind(string purpose) => purpose switch
    {
        "GL_MANUAL" or "GL_AUTO" => FinanceMasterRulesV1.Gl,
        "AP_INPUT" or "AR_OUTPUT" or "PURCHASE_QUOTE" or "SALES_QUOTE" => FinanceMasterRulesV1.Tax,
        "BUDGET_DIMENSION" or "EXPENSE_DIMENSION" or "COST_ATTRIBUTION" => FinanceMasterRulesV1.Center,
        "SUPPLIER_PAYMENT_PREPARE" => FinanceMasterRulesV1.Bank,
        _ => throw Error("USE_PURPOSE_DENIED", 422)
    };

    /// <summary>登记的服务实例在原业务事务中参加。当前用户与业务原件读权均来自消费者的可信入口。</summary>
    public async Task<FinMasterUseParticipantV1> JoinConsumerAsync(IFinMasterUseConsumerV1 consumer,
        string purpose, Guid context, Func<CancellationToken,Task<Guid>> current,
        Func<Guid,CancellationToken,Task> requireConsumerOriginalRead, CancellationToken ct)
    {
        var transaction = FinMasterUseParticipantV1.Native(db);
        var consumerIntents = consumer.UseIntents;
        consumerIntents.RequireNative(transaction, db.CurrentTenantId);
        await AuthenticationCompletionGateV1.AcquireAsync(db, ct);
        var actorId = await current(ct);
        var actor = await PostgreSqlPermissionReader.ReadAsync(db, actorId, ct);
        var ledger = await RequireContext(context, actorId, ct);
        var registration = await Registration(ledger.Id, consumer.GetType(), purpose, ct);
        if (registration is null) throw Error("CONSUMER_REGISTRATION_UNPROVEN", 422);
        var kind = UseKind(purpose);
        if (kind is FinanceMasterRulesV1.Center or FinanceMasterRulesV1.Bank
            && transaction.IsolationLevel != System.Data.IsolationLevel.Serializable)
            throw Error("AUTHORITY_FENCE_UNAVAILABLE",503);
        var owner = kind == masterKind ? this : new GlAccountWorkflowOwnerV1(db, iam, scope, operations, kind, bankProtection);
        await GlAccountScopeGateV1.Enter(db, ledger.Id, false, ct);
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT cp6_fin_gl_v1.pin_use_scope({db.CurrentTenantId},{ledger.Id}) AS "Value"
            """).SingleAsync(ct)) throw Error("OWNER_PARTICIPANT_UNPROVEN",503);
        var book = await owner.store.Book(ledger.Id, ct) ?? throw Error("LEDGER_CONTEXT_UNPROVEN", 404);
        var frame = new Frame(actor, ledger, book);
        var xid = await db.Database.SqlQueryRaw<string>("""SELECT pg_current_xact_id()::text AS "Value" """).SingleAsync(ct);
        var financeScope = ledger.Scope(db.CurrentTenantId);

        async Task Final(CancellationToken token)
        {
            if (await current(token) != actorId || (await RequireContext(context,actorId,token)).Scope(db.CurrentTenantId) != financeScope)
                throw Error("REAUTH_REQUIRED",401);
            foreach (var check in frame.FinalChecks) await check(token);
        }
        async Task Read(Guid operation, FinMasterUsedItemV1[] items, CancellationToken token)
        {
            owner.RequireOriginalRead(actor,"NOT_FOUND_OR_NOT_VISIBLE");
            await RequireDeclared(frame.Actor,Resource,FinanceMasterRulesV1.ActionPrefix(kind)+"view",token);
            await RequireDeclared(frame.Actor,Resource,FinanceMasterRulesV1.ActionPrefix(kind)+"history",token);
            await requireConsumerOriginalRead(operation,token);
            foreach (var item in items)
                await owner.RequireUseSourceDisclosure(frame,item,token);
            await Final(token);
        }
        return new(db, transaction, consumerIntents, registration, ledger.Id, actorId, financeScope, ledger.BusinessDate, transaction.Connection!.Database, xid,
            (subject,token) => owner.ResolveUse(frame, registration, subject, token), Final, Read);
    }

    private async Task RequireUseSourceDisclosure(Frame frame, FinMasterUsedItemV1 item, CancellationToken ct)
    {
        await RequireSourceDisclosure(frame,item.Version,ct);
        if (item.Version is SupplierBankVersionV1 bank)
        {
            var access = await BankPartnerAccess(frame,ct);
            if (!CanReviewBank(frame.Actor) || !access.CanReadPartnerField("Relations"))
                throw Error("NOT_FOUND_OR_NOT_VISIBLE",404);
            await RequireBankObjects(frame,bank,ct);
            var basis = Decode<BankSourceWitnessV1>(item.DependencyProof.GetProperty("witness").GetRawText());
            var parties = basis.Chain.Select(stamp => Guid.Parse(stamp.Split('/')[0])).Distinct().ToArray();
            if (await BankPartners(frame,access).CountAsync(p => parties.Contains(p.Id),ct) != parties.Length)
                throw Error("NOT_FOUND_OR_NOT_VISIBLE",404);
        }
        if (item.Version is not CostCenterContentV1) return;
        // 回执含父链的根、准确版本和摘要。按原版本逐一核当前对象读权，退休与后继版本不影响历史选择。
        foreach (var part in item.DependencyProof.GetProperty("ancestors").EnumerateArray())
        {
            var root = part.GetProperty("root").GetGuid();
            if (root == item.RootId) continue;
            var versionId = part.GetProperty("segment").GetProperty("versionId").GetGuid();
            var version = await store.Version(frame.Id,root,versionId,ct);
            if (version.Digest != part.GetProperty("digest").GetString()) throw Error("USE_HISTORY_UNPROVEN",503);
            await RequireSourceDisclosure(frame,version.Content,ct);
        }
    }

    private async Task<FinMasterUsedItemV1[]> ResolveUse(Frame frame, FinMasterRegistrationV1 registration,
        FinMasterUseSubjectV1 subject, CancellationToken ct)
    {
        RequireAction(frame.Actor,"view");
        RequireDisclosure(frame.Actor);
        await RequireDeclared(frame.Actor,Resource,FinanceMasterRulesV1.ActionPrefix(masterKind)+"view",ct);
        var date = subject.BusinessDate;
        GlAccountContentRulesV1.RequireProfessional(frame.Book, frame.Ledger.Currency, date, date.AddDays(1));
        if (!frame.Book.Currencies.Contains(subject.Currency,StringComparer.Ordinal)) throw Error("CURRENCY_MISMATCH",422);
        var graph = await Graph(frame, ct);
        var current = graph.AsOf(date);
        if (masterKind == FinanceMasterRulesV1.Center)
            await PinCenterDependencies(frame,graph,current,subject,ct);
        var result = new List<FinMasterUsedItemV1>(subject.Items.Length);
        var checkedItems = new Dictionary<FinMasterUseItemV1,FinMasterUsedItemV1>();
        var dependencies = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in subject.Items)
        {
            var requirement = item with { ItemKey = "" };
            if (checkedItems.TryGetValue(requirement,out var checkedItem))
            {
                result.Add(checkedItem with { ItemKey = item.ItemKey });
                continue;
            }
            var root = await store.Root(frame.Id, item.RootId, ct);
            if (root.ControlState != "ENABLED") throw Error("MASTER_" + root.ControlState, 422);
            var piece = current.GetValueOrDefault(root.Id) ?? throw Error("NO_EFFECTIVE_VERSION", 422);
            var expected = VersionReference(root.Id, piece);
            if (expected != item.ExpectedVersionRef) throw Error("VERSION_CHANGED", 409);
            var timeline = await store.Timeline(frame.Id,root,ct) ?? throw Error("TIMELINE_UNPROVEN",503);
            var proof = await UseDependencies(frame, registration, graph, root, piece, subject, item, dependencies, ct);
            if (dependencies.Count > 256) throw Error("DEPENDENCY_LIMIT",422);
            var used = new FinMasterUsedItemV1(item.ItemKey,root.Id,expected,root.ControlRevision,timeline.Reference(root.Id),
                piece.Segment.ReleaseId,piece.Content,proof);
            checkedItems.Add(requirement,used);
            result.Add(used);
        }
        return result.ToArray();
    }

    private async Task PinCenterDependencies(Frame frame, GlAccountGraphV1 graph, Dictionary<Guid,GlAccountGraphV1.Piece> current,
        FinMasterUseSubjectV1 subject, CancellationToken ct)
    {
        var sources = new HashSet<(string Kind,Guid Id)>();
        foreach (var root in subject.Items.Select(i => i.RootId).Distinct())
        {
            var piece = current.GetValueOrDefault(root) ?? throw Error("NO_EFFECTIVE_VERSION",422);
            foreach (var part in graph.Ancestors(piece,subject.BusinessDate))
            {
                if (part.Content is not CostCenterContentV1 { Source: { } source } center)
                    throw Error("CENTER_SOURCE_UNPROVEN",422);
                if (center.CenterType == "MACHINE" && current.Values.Count(p => p.Content is CostCenterContentV1
                    { CenterType:"MACHINE", Source: { } other } && other.Owner == source.Owner && other.Id == source.Id) != 1)
                    throw Error("MACHINE_INTERVAL_CONFLICT",422);
                sources.Add((center.CenterType,source.Id));
            }
        }
        if (sources.Count > 256) throw Error("DEPENDENCY_LIMIT",422);
        // 全批先按实际来源和稳定标识锁行，业务项目的输入次序不影响加锁顺序。
        foreach (var source in sources.OrderBy(s => s.Kind,StringComparer.Ordinal).ThenBy(s => s.Id))
            if (!await db.Database.SqlQuery<bool>($"""
                SELECT cp6_fin_gl_v1.pin_center_source({db.CurrentTenantId},{frame.Id},{source.Kind},{source.Id}) AS "Value"
                """).SingleAsync(ct)) throw Error("RESOURCE_PLAN_UNPROVEN",422);
    }

    private async Task RequireDeclared(UserPermissionContext actor, string menu, string action, CancellationToken ct)
    {
        var declared = await (from definition in db.Sys_MenuActions.AsNoTracking()
            join entry in db.Sys_Menus.AsNoTracking() on definition.MenuId equals entry.MenuId
            where entry.Enable && entry.MenuKey == menu && definition.ActionCode == action
            select definition.ActionCode).ToArrayAsync(ct);
        if (!OrderReadOwnerV1.HasDeclaredAction(actor.ActionKeys,menu,action,declared)) throw Error("ACTION_FORBIDDEN",403);
    }

    private static FinancialSourceRefV1 VersionReference(Guid root, GlAccountGraphV1.Piece piece)
    {
        if (piece.Content is SupplierBankVersionV1)
        {
            var bank = PaymentReference(root,piece.Segment.VersionId);
            return new(bank.Owner,root,piece.Segment.VersionId.ToString("D"),bank.Digest,bank.Purpose);
        }
        return new("FIN-MASTER",root,piece.Segment.VersionId.ToString("D"),piece.Digest,"FIN_MASTER_VERSION");
    }

    private async Task<System.Text.Json.JsonElement> UseDependencies(Frame frame, FinMasterRegistrationV1 registration, GlAccountGraphV1 graph,
        GlRootV1 root, GlAccountGraphV1.Piece piece, FinMasterUseSubjectV1 subject, FinMasterUseItemV1 item,
        HashSet<string> dependencies, CancellationToken ct)
    {
        var date = subject.BusinessDate;
        var until = date.AddDays(1);
        dependencies.Add(frame.Book.PolicyRevision.ToString("D"));
        object? witness = null;
        switch (piece.Content)
        {
            case TaxCodeContentV1 tax:
                if (item.Direction != tax.Direction) throw Error("TAX_USE_DENIED",422);
                await ObserveTax(frame,graph,root.Id,date,item.Need,item.JurisdictionKey,item.TaxCategoryKey,subject.Currency,ct);
                dependencies.Add(tax.PolicyId.ToString("D"));
                witness = new { tax.PolicyId, tax.Rate, tax.Recoverable };
                break;
            case GlAccountContentV1 account:
                var partnerQualified = false;
                if (account.RequirePartner && item.PartnerRef != null)
                {
                    await RequireGlPartnerUse(frame,registration,item.PartnerRef,subject,ct);
                    dependencies.Add(item.PartnerRef.Digest);
                    partnerQualified = true;
                }
                var screen = graph.Screen(root,date,item.Need,subject.Currency,frame.Ledger.Currency,
                    registration.Subledger == item.SubLedgerType ? item.SubLedgerType : null, partnerQualified);
                if (screen.Status != "OBSERVED_AS_OF") throw Error(screen.Reason ?? "GL_USE_DENIED",422);
                witness = new { item.PartnerRef, item.SubLedgerType };
                break;
            case SupplierBankVersionV1 bank:
                if (item.SupplierBpId != bank.SupplierBpId || item.BeneficiaryBpId != bank.BeneficiaryBpId ||
                    subject.Currency != bank.Currency || bank.Purpose != "SUPPLIER_PAYMENT")
                    throw Error("BANK_USE_DENIED",422);
                if (item.PartnerRef is null || item.PartnerRef.Id != bank.SupplierBpId) throw Error("PARTNER_AUTHORITY_UNPROVEN",422);
                await RequireUsePartner(frame,item.PartnerRef,ct);
                await RequireBankObjects(frame,bank,ct);
                var basis = await RequireBankBasis(frame,bank,date,until,ct);
                foreach (var link in basis.Chain) dependencies.Add(link);
                witness = basis;
                break;
        }

        var ancestors = new List<object>();
        foreach (var part in graph.Ancestors(piece,date))
        {
            var parent = await store.Root(frame.Id,part.Root,ct);
            if (part.Content is CostCenterContentV1 center)
            {
                await RequireProfessionalSource(frame,center,date,until,ct);
                dependencies.Add(center.Source!.Digest);
            }
            dependencies.Add(part.Digest);
            ancestors.Add(new { part.Root, part.Segment, part.Digest, parent.ControlRevision, parent.TimelineRevision });
        }
        return System.Text.Json.JsonSerializer.SerializeToElement(new { frame.Book.PolicyRevision, frame.Book.BasisKey, ancestors, witness }, System.Text.Json.JsonSerializerOptions.Web);
    }

    private async Task RequireGlPartnerUse(Frame frame, FinMasterRegistrationV1 registration,
        FinancialSourceRefV1 partner, FinMasterUseSubjectV1 subject, CancellationToken ct)
    {
        if (partner.Owner != "MAIN-BP" || partner.Purpose != "BP_USE_RECEIPT") throw Error("PARTNER_AUTHORITY_UNPROVEN",422);
        var raw = await db.Database.SqlQuery<string>($"""
            SELECT receipt::text AS "Value" FROM main_bp.use_receipts
            WHERE tenant_id={db.CurrentTenantId} AND legal_entity_key={frame.Ledger.LegalEntityKey}
              AND consumer_owner={registration.ConsumerOwner} AND use_key={partner.Id}
              AND business_effect_key={subject.BusinessEffectKey} AND xmin=pg_current_xact_id()::xid
            """).SingleOrDefaultAsync(ct) ?? throw Error("PARTNER_AUTHORITY_UNPROVEN",422);
        var actual = BpUseParticipant.ReadOriginal(raw);
        if (actual.ReceiptHash != partner.Digest || actual.Bp.Revision != partner.Version ||
            actual.Currency != subject.Currency || actual.IsReusablePermit) throw Error("PARTNER_AUTHORITY_UNPROVEN",422);
    }

    private async Task RequireUsePartner(Frame frame, FinancialSourceRefV1 expected, CancellationToken ct)
    {
        var access = await BankPartnerAccess(frame,ct);
        if (!await BpUseScopeGate.IsCutoverAsync(db,ct) ||
            !await BankPartners(frame,access).AnyAsync(p => p.Id == expected.Id && p.Active,ct))
            throw Error("PARTNER_AUTHORITY_UNPROVEN",422);
        var actual = await BusinessPartnerIdentityOwnerV1.ReadOwnedAsync(db,access,expected.Id,null,ct);
        if (!actual.IsCurrent || !actual.SourcePresent || expected.Purpose != "BpIdentityBody" ||
            actual.Reference != new BusinessPartnerIdentityRefV1(expected.Owner,expected.Id,expected.Version,expected.Digest))
            throw Error("PARTNER_AUTHORITY_UNPROVEN",422);
    }
}
