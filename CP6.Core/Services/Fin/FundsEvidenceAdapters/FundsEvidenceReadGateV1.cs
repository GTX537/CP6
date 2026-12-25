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

            // 开户引用旧科目。只有当前原行的登记决定和导入候选能证明它对应哪个版本根。
            var roots = await db.Database.SqlQuery<Guid>($"""
                SELECT c.root_id AS "Value"
                FROM public."Fin_GlAccount" a
                JOIN cp6_fin_gl_v1.legacy_gl_decisions d
                  ON d.tenant_id=a."TenantId" AND d.source_id=a."Id" AND d.ledger_id={ledger.Id}
                 AND d.row_digest=encode(sha256(convert_to(jsonb_build_object('table','Fin_GlAccount','row',to_jsonb(a),
                     'sourceRevision',a.xmin::text)::text,'UTF8')),'hex')
                JOIN cp6_fin_gl_v1.legacy_gl_candidates c
                  ON (c.tenant_id,c.ledger_id,c.source_id,c.decision_id,c.row_digest)
                   = (d.tenant_id,d.ledger_id,d.source_id,d.decision_id,d.row_digest)
                WHERE a."TenantId"={db.CurrentTenantId} AND a."Id"={local.Account.GlAccountId}
                LIMIT 2
                """).ToArrayAsync(ct);
            if (roots is not [var rootId]) return null;
            var store = new GlAccountWorkflowStoreV1(db);
            var root = await store.Root(ledger.Id, rootId, ct);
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
            string Currency(string? code) => string.IsNullOrWhiteSpace(code) ? ledger.Currency : code;
            var currency = Currency(local.Account.CurrencyCd);
            if (currency != Currency(local.Statement.CurrencyCd) || currency != Currency(row.CurrencyCd)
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
