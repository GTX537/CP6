using System.Security.Cryptography;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Fin;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.AssetDraftRulesV1;

namespace CP6.Core.Services.Fin;

internal sealed class AssetDraftPrecheckV1(CP6Context db, IamAdministrationV1 iam, ManufacturingFinanceScopeV1 scope,
    GlAccountWorkflowOwnerV1 masters, ResourceSourceOwnerV1 resources, IDataProtectionProvider protection,
    Func<CancellationToken, Task<Guid>> current)
{
    private readonly IDataProtector heads = protection.CreateProtector("Main.Fin.AssetDraft.Observation.v1");
    private static OrderPriceCorrectionException Hidden() => new("RESOURCE_NOT_FOUND", 404);

    private async Task RequireView(UserPermissionContext actor, string resource, CancellationToken ct, string actionCode = "view")
    {
        if (!actor.ActionKeys.Contains(resource + ":" + actionCode) || actor.DataScopes.GetValueOrDefault(resource, 5) != 5
            || actor.FieldPerms.GetValueOrDefault(resource)?.Any(field => field.Value is not (1 or 2)
                && (resource != GlAccountWorkflowOwnerV1.Resource || FinanceMasterRulesV1.CenterFields.Any(f => f.Name == field.Key))) == true
            || !await (from menu in db.Sys_Menus.AsNoTracking()
                       join action in db.Sys_MenuActions.AsNoTracking() on menu.MenuId equals action.MenuId
                       where menu.MenuKey == resource && menu.Enable && action.ActionCode == actionCode
                       select action.Id).AnyAsync(ct)) throw Hidden();
    }

    private Task<AssetDraftResultV1> Read(Guid context, FinanceScopeV1? expected, AssetCardDraftV1? card,
        Func<Guid, CancellationToken, Task<AssetDraftResultV1>> body, CancellationToken ct, Guid? observedCenterId = null) =>
        iam.ExecuteWithKnownAbortAsync(null, current, async (actor, cancel) =>
        {
            await RequireView(actor, "fin-asset-category", cancel);
            if (card != null) await RequireView(actor, "fin-asset-card", cancel);
            var ledger = await scope.RequireContextAsync(context, actor.UserId, cancel);
            if (expected != ledger.Scope(db.CurrentTenantId)) throw Hidden();
            if (card is { MachineId: not null } or { CostCenterId: not null })
            {
                // 推导前后均须有中心读权。没有唯一根时，映射诊断和观察头也受同一道读门约束。
                await RequireView(actor, GlAccountWorkflowOwnerV1.Resource, cancel, "center-view");
                if (card.CostCenterId is Guid supplied && observedCenterId is Guid selected && supplied != selected)
                    throw Hidden();
                if ((observedCenterId ?? card.CostCenterId) is Guid root)
                    await new GlAccountWorkflowStoreV1(db, FinanceMasterRulesV1.Center).Root(ledger.Id, root, cancel);
            }
            var result = await body(actor.UserId, cancel);
            if (await current(cancel) != actor.UserId ||
                (await scope.RequireContextAsync(context, actor.UserId, cancel)).Id != ledger.Id) throw Hidden();
            return result;
        }, ct, System.Data.IsolationLevel.Serializable);

    // 绑定已观察的目标与前驱。旧表没有账套和 treeRevision，不将观察头用作正式树 CAS 或批准。
    private AssetDraftResultV1? CheckHead(string? expected, object observed)
    {
        var digest = Convert.ToBase64String(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(observed)));
        if (string.IsNullOrWhiteSpace(expected)) return new(428, ["HEAD_REQUIRED"], heads.Protect(digest));
        try
        {
            if (expected.Length <= 1024 && heads.Unprotect(expected) == digest) return null;
        }
        catch (CryptographicException) { /* 失效或异体观察头统一要求重新预检。 */ }
        return new(412, ["HEAD_STALE"]);
    }

    internal Task<AssetDraftResultV1> CategoryAsync(Guid context, AssetCategoryDraftV1 draft, CancellationToken ct) =>
        Read(context, draft.Scope, null, async (actor, cancel) =>
        {
            var tree = await db.AssetCategories.AsNoTracking().Where(c => c.TenantId == db.CurrentTenantId)
                .OrderBy(c => c.Id).ToDictionaryAsync(c => c.Id, cancel);
            if (draft.Id is Guid id && !tree.ContainsKey(id)) throw Hidden();
            var issue = ParentIssue(db.CurrentTenantId, draft.Id, draft.ParentId, tree);
            if (issue == "PARENT_MISSING") throw Hidden();
            var head = CheckHead(draft.ExpectedHead, new { actor, draft.Scope, draft.Id, draft.ParentId,
                tree = tree.Values.Select(c => new { c.Id, c.ParentId, c.IsActive, c.RowVersion }) });
            return head ?? Category(draft, issue);
        }, ct);

    internal async Task<AssetDraftResultV1> CardAsync(Guid context, AssetCardDraftV1 draft, CancellationToken ct)
    {
        var dimensions = draft.MachineId.HasValue || draft.CostCenterId.HasValue;
        if (!dimensions) return await Inspect(null, null);

        // 各 Owner 自行检查本次读权。观察前后复核资产可见性，不把多个读快照当成同事务使用证明。
        await Inspect(null, null);
        Guid? observed = null;
        string? issue = null;
        try
        {
            if (draft.MachineId is Guid machine && machine != Guid.Empty)
            {
                var real = await resources.ReadAsync("MACHINE", machine, ct: ct);
                if (real.TenantId != db.CurrentTenantId || !real.SourcePresent || !real.SourceEnabled ||
                    !real.IsCurrent || !ValidMachine(real.Reference, machine)) issue = "CENTER_SOURCE_UNPROVEN";
            }
            if (issue == null && draft.EffectiveDate is DateOnly date && date != default && date != DateOnly.MaxValue)
            {
                var choice = await masters.ForProfessional("center").Selection(context, draft.CostCenterId,
                    draft.MachineId, date, "COST_ATTRIBUTION", null, null, null, current, ct);
                var selected = JsonSerializer.SerializeToElement(choice, JsonSerializerOptions.Web);
                observed = selected.GetProperty("rootId").GetGuid();
            }
        }
        catch (OrderPriceCorrectionException e) when (e.Status == 422) { issue = e.Message; }
        return await Inspect(observed, issue);

        Task<AssetDraftResultV1> Inspect(Guid? center, string? reason) =>
            Read(context, draft.Scope, draft, async (actor, cancel) =>
            {
                var category = await db.AssetCategories.AsNoTracking().SingleOrDefaultAsync(
                    c => c.TenantId == db.CurrentTenantId && c.Id == draft.CategoryId, cancel) ?? throw Hidden();
                var existing = draft.Id is Guid id ? await db.AssetCards.AsNoTracking().SingleOrDefaultAsync(
                    c => c.TenantId == db.CurrentTenantId && c.Id == id, cancel) ?? throw Hidden() : null;
                var head = CheckHead(draft.ExpectedHead, new { actor, draft.Scope, draft.Id, draft.CategoryId,
                    category.RowVersion, cardVersion = existing?.RowVersion, draft.MachineId, draft.CostCenterId, draft.EffectiveDate });
                if (head != null) return head;
                var result = Card(draft, category, existing);
                if (reason != null) return result with { Code = 422, Issues = [reason, .. result.Issues] };
                return result with { ObservedCenterId = center };
            }, ct, center);
    }
}
