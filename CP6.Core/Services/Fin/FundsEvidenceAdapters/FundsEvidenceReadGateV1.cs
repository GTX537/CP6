using System.Globalization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Fin;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Fin.FundsEvidenceAdapters;

/// <summary>银行核验仅允许全租户范围的显式授权。旧账户没有可推断所属部门的可信字段。</summary>
public sealed class FundsEvidenceReadGateV1(CP6Context db, ICurrentPermissionContext permissions,
    ManufacturingFinanceScopeV1 finance)
{
    public const string Menu = "fin-bank-reconciliation";
    public const string Action = "verify-funds";
    public const int MenuId = 614;

    internal sealed record Read(Guid ActorId, FundsSubjectV1 Subject);

    internal async Task<Read?> Resolve(Guid context, Guid account, Guid statement, Guid line, CancellationToken ct)
    {
        try
        {
            // 两次读取各有独立快照，不跨来源调用持有事务，也不接受调用者的暂存事实。
            if (db.Database.CurrentTransaction != null || System.Transactions.Transaction.Current != null) return null;
            await using var snapshot = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
            var actor = await permissions.GetAsync();
            if (actor.UserId == Guid.Empty || !actor.MenuKeys.Contains(Menu) ||
                actor.DataScopes.GetValueOrDefault(Menu) != 5 ||
                actor.FieldPerms.GetValueOrDefault(Menu)?.Values.Any(a => a is not (1 or 2)) == true)
                return null;

            var declared = await (from definition in db.Sys_MenuActions.AsNoTracking()
                join menu in db.Sys_Menus.AsNoTracking() on definition.MenuId equals menu.MenuId
                where menu.Enable && menu.MenuId == MenuId && menu.MenuKey == Menu
                select definition.ActionCode).ToArrayAsync(ct);
            if (!OrderReadOwnerV1.HasDeclaredAction(actor.ActionKeys, Menu, "view", declared) ||
                !OrderReadOwnerV1.HasDeclaredAction(actor.ActionKeys, Menu, Action, declared)) return null;

            var ledger = await finance.RequireContextAsync(context, actor.UserId, ct);
            var local = await (from a in db.BankAccounts.AsNoTracking()
                join s in db.BankStatements.AsNoTracking() on a.Id equals s.BankAccountId
                join l in db.BankStatementLines.AsNoTracking() on s.Id equals l.StatementId
                where a.Id == account && s.Id == statement && l.Id == line && a.IsActive &&
                    a.TenantId == db.CurrentTenantId && s.TenantId == a.TenantId && l.TenantId == a.TenantId
                select new { Account = a, Statement = s, Line = l }).SingleOrDefaultAsync(ct);
            if (local is null) return null;

            var store = new GlAccountWorkflowStoreV1(db);
            var root = await store.Root(ledger.Id, local.Account.GlAccountId, ct);
            var day = ledger.BusinessDate;
            if (root.ControlState != "ENABLED" || root.RetiredOn <= day) return null;
            var timeline = await store.Timeline(ledger.Id, root, ct);
            var active = timeline?.Segments.Where(s => s.From <= day &&
                (s.ToExclusive == null || s.ToExclusive > day)).ToArray();
            if (active is not [var current]) return null;
            var version = await store.Version(ledger.Id, root.Id, current.VersionId, ct);
            if (version.Content is not GlAccountContentV1 content || content.From > day || content.ToExclusive <= day)
                return null;

            var row = local.Line;
            var currency = local.Account.CurrencyCd ?? ledger.Currency;
            if (currency != (local.Statement.CurrencyCd ?? ledger.Currency) || currency != (row.CurrencyCd ?? ledger.Currency)
                || row.Direction is not (BankLineDirection.Deposit or BankLineDirection.Withdrawal) || row.Amount <= 0
                || row.SignedAmount != (row.Direction == BankLineDirection.Deposit ? row.Amount : -row.Amount))
                return null;
            var locator = new FundsLocatorV1(ledger.Scope(db.CurrentTenantId), account, statement, line);
            return new(actor.UserId, new(locator, FundsEvidenceContractV1.LocalRevision(local.Account, local.Statement, row),
                new("FIN-MASTER", root.Id, version.Id, version.Digest), currency,
                row.Direction == BankLineDirection.Deposit ? "IN" : "OUT",
                row.Amount.ToString("F8", CultureInfo.InvariantCulture)));
        }
        catch (CurrentPermissionUnavailableException) { return null; }
        catch (OrderPriceCorrectionException error) when (error.Status == 404 || error.Message == "GL_VERSION_UNPROVEN")
        {
            return null;
        }
    }

    internal Task<DateTimeOffset> Now(CancellationToken ct) =>
        db.Database.SqlQueryRaw<DateTimeOffset>("SELECT clock_timestamp() AS \"Value\"").SingleAsync(ct);
}
