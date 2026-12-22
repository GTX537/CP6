using System.Data;
using System.Globalization;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Oa;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Oa.ApprovalBusinessProfileV2;
using Ledger = CP6.Core.Services.Fin.ManufacturingFinanceScopeV1.LedgerRow;

namespace CP6.Core.Services.Fin;

public sealed partial class AssetControlOwnerV1(CP6Context db, IamAdministrationV1 iam,
    ManufacturingFinanceScopeV1 finance, GlAccountWorkflowOwnerV1 masters) : IFinMasterUseConsumerV1
{
    public const string Consumer = "Finance Asset";
    public const string UsePrefix = "Main.Fin.Asset.Use.v1/";
    public const string UseContract = "Main.Fin.Asset.Use.result.v1";
    private const string Contract = "FIN-ASSET-01.v1";
    private readonly MainOwnerOperationJournalV1 journal = new(db);
    public FinMasterConsumerIntentsV1 UseIntents { get; } = new(db);
    private Guid Tenant => db.CurrentTenantId;
    private sealed record Frame(Ledger Ledger, UserPermissionContext Actor, Guid Context, string Kind,
        Func<CancellationToken, Task<Guid>> Current, AssetApprovalStoreV1 Approval)
    {
        internal Guid User => Actor.UserId;
        internal Guid Book => Ledger.Id;
        internal Guid Environment => Guid.Parse(Ledger.EnvironmentId);
        internal string Subject => Kind == "category" ? AssetCategoryKind : AssetCardKind;
    }
    private sealed record Row(Guid Id, string Kind, string Code, Guid? CategoryId, long Revision, Guid Stamp,
        Guid Maker, string State, string Body, Guid? Submission, Guid? Receipt)
    {
        internal string Rv => Convert.ToBase64String(Id.ToByteArray().Concat(Stamp.ToByteArray()).ToArray());
        internal Document Value => JsonSerializer.Deserialize<Document>(Body) ?? throw Error("ASSET_ORIGINAL_UNAVAILABLE", 503);
    }
    private sealed record Document(AssetInputV1 Draft, AssetBasisV1? Basis = null, string? CategoryRevision = null);
    private sealed record Node(Guid Id, long Revision, long Tree, Guid? Parent, bool Retired, string Body);
    private sealed record Snapshot(Guid Ledger, Guid Root, string Revision, Guid[] Makers, AssetBasisV1 Basis,
        AssetInputV1 Draft, string ReviewedHead);
    private static OrderPriceCorrectionException Error(string code, int status = 422) => new(code, status);
    private static OrderPriceCorrectionException Hidden() => Error("RESOURCE_NOT_FOUND", 404);
    private static string Number(long n) => n.ToString(CultureInfo.InvariantCulture);
    private static string Hash(object obj) => MainOwnerOperationJournalV1.Digest(MainOwnerOperationJournalV1.Encode(obj));
    private static string? Tree(Node[] nodes) => nodes.Length == 0 ? null : Number(nodes.Max(x => x.Tree));
    private static string Resource(string kind) => kind switch
    {
        "category" => "fin-asset-category", "card" => "fin-asset-card", _ => throw Hidden()
    };
    private static string Permission(string kind, string action) => action switch
    {
        "create" => "add", "revise" or "metadata" => "edit", "review" => "submit",
        "publish" when kind == "category" => "publish", "retire" when kind == "category" => "retire",
        "activate" when kind == "card" => "activate", "withdraw" => "review-withdraw", _ => throw Hidden()
    };
    private async Task Require(UserPermissionContext actor, string resource, string action, CancellationToken ct)
    {
        if (!actor.ActionKeys.Contains(resource + ":" + action) || actor.DataScopes.GetValueOrDefault(resource, 5) != 5
            || actor.FieldPerms.GetValueOrDefault(resource)?.Any(field => field.Value is not (1 or 2)) == true
            || !await (from menu in db.Sys_Menus.AsNoTracking()
                       join declared in db.Sys_MenuActions.AsNoTracking() on menu.MenuId equals declared.MenuId
                       where menu.MenuKey == resource && menu.Enable && declared.ActionCode == action
                       select declared.Id).AnyAsync(ct)) throw Hidden();
    }

    private async Task ReadGate(UserPermissionContext actor, string kind, CancellationToken ct)
    {
        await Require(actor, Resource(kind), "view", ct);
        if (kind == "card") await Require(actor, Resource("category"), "view", ct);
    }
    private async Task<T> Run<T>(Guid context, string kind, Func<CancellationToken, Task<Guid>> current,
        Func<Frame, CancellationToken, Task<T>> work, CancellationToken ct) =>
        await iam.ExecuteWithKnownAbortAsync(null, current, async (actor, cancel) =>
        {
            await ReadGate(actor, kind, cancel);
            var ledger = await finance.RequireContextAsync(context, actor.UserId, cancel);
            if (!Guid.TryParse(ledger.EnvironmentId, out var environment)) throw Hidden();
            var f = new Frame(ledger, actor, context, kind, current, new(db, environment));
            var result = await work(f, cancel);
            if (await current(cancel) != actor.UserId ||
                (await finance.RequireContextAsync(context, actor.UserId, cancel)).Id != ledger.Id) throw Hidden();
            return result;
        }, ct, IsolationLevel.Serializable);

    private IQueryable<Row> Rows(Guid ledger, string kind) => db.Database.SqlQuery<Row>($"""
        SELECT r.id AS "Id",r.kind AS "Kind",r.code AS "Code",r.category_id AS "CategoryId",
               v.revision AS "Revision",v.rv AS "Stamp",v.maker_id AS "Maker",v.state AS "State",
               v.body AS "Body",v.submission_id AS "Submission",v.receipt_id AS "Receipt"
        FROM cp6_fin_asset_v1.roots r JOIN cp6_fin_asset_v1.revisions v
          ON (v.tenant_id,v.ledger_id,v.root_id)=(r.tenant_id,r.ledger_id,r.id)
        WHERE r.tenant_id={Tenant} AND r.ledger_id={ledger} AND r.kind={kind}
          AND cp6_asset_approval_v1.is_committed(v.xmin)
        """);
    private async Task<Row> Head(Frame f, Guid id, CancellationToken ct) =>
        await Rows(f.Book, f.Kind).Where(x => x.Id == id).OrderByDescending(x => x.Revision)
            .FirstOrDefaultAsync(ct) ?? throw Hidden();

    private Task<Node[]> Nodes(Guid ledger, CancellationToken ct) => db.Database.SqlQuery<Node>($"""
        SELECT DISTINCT ON(t.root_id) t.root_id AS "Id", t.revision AS "Revision", t.tree_revision AS "Tree",
            t.parent_id AS "Parent", t.retired AS "Retired", v.body AS "Body"
        FROM cp6_fin_asset_v1.tree_versions t JOIN cp6_fin_asset_v1.revisions v
            USING(tenant_id,ledger_id,root_id,revision)
        WHERE t.tenant_id={Tenant} AND t.ledger_id={ledger} AND cp6_asset_approval_v1.is_committed(t.xmin)
        ORDER BY t.root_id,t.tree_revision DESC
        """).ToArrayAsync(ct);

    private static string Absence(Frame f, Guid id, Node[] nodes) =>
        Hash(new { f.Book, f.Kind, id, tree = Tree(nodes), state = "ABSENT" });

    internal Task<object> Creation(Guid context, string kind, Func<CancellationToken, Task<Guid>> current, CancellationToken ct) =>
        Run<object>(context, kind, current, async (f, cancel) =>
        {
            await Require(f.Actor, Resource(kind), "add", cancel);
            var id = Guid.NewGuid();
            var nodes = await Nodes(f.Book, cancel);
            return new { id, expectedHead = Absence(f, id, nodes), scope = f.Ledger.Scope(Tenant), treeRevision = Tree(nodes),
                originalRouteKey = kind + "/create" };
        }, ct);

    private async Task<AssetItemV1> Item(Frame f, Row row, CancellationToken ct)
    {
        var value = row.Value;
        await Disclosure(f.Actor, f.Ledger, value, ct);
        var fact = row.Submission is Guid sid ? await f.Approval.CommittedDecision(sid, ct) : null;
        var receipt = fact == null ? null : await f.Approval.Latest(fact.Stream, ct);
        return new(row.Id, Number(row.Revision), row.Rv, row.State, value.Draft, row.Submission, fact?.Decision,
            fact?.Original().Value.Decision, receipt?.Application, receipt?.ReceiptId, value.Basis, row.Maker);
    }

    internal Task<object> List(Guid context, string kind, Guid? id, long? revision, int page,
        Func<CancellationToken, Task<Guid>> current, CancellationToken ct) =>
        Run<object>(context, kind, current, async (f, cancel) =>
        {
            if (page is < 1 or > 100000 || id == null && revision != null) throw Hidden();
            var all = Rows(f.Book, kind);
            var query = id == null ? all.Where(x => !all.Any(n => n.Id == x.Id && n.Revision > x.Revision))
                : all.Where(x => x.Id == id && (revision == null || x.Revision == revision));
            var rows = await query.OrderBy(x => x.Code).ThenByDescending(x => x.Revision).Skip((page - 1) * 20)
                .Take(21).ToArrayAsync(cancel);
            if (id.HasValue && rows.Length == 0) throw Hidden();
            var items = new List<AssetItemV1>();
            foreach (var row in rows.Take(20)) items.Add(await Item(f, row, cancel));
            return new { items, hasMore = rows.Length > 20, scope = f.Ledger.Scope(Tenant), treeRevision = Tree(await Nodes(f.Book, cancel)) };
        }, ct);

    internal Task<object> Preview(Guid context, string kind, Guid id, Func<CancellationToken, Task<Guid>> current, CancellationToken ct) =>
        Run<object>(context, kind, current, async (f, cancel) =>
        {
            var row = await Head(f, id, cancel);
            await Disclosure(f.Actor, f.Ledger, row.Value, cancel);
            if (row.State != "DRAFT") throw Error("DRAFT_REQUIRED", 409);
            var basis = await Basis(f, row, await Nodes(f.Book, cancel), cancel);
            return new { id, row.Rv, basis, preview = Hash(new { row.Rv, basis }), isExecutionPermit = false };
        }, ct);

    private static string Owner(Frame f, string action) => $"Main.Fin.Asset.v1/{f.Book:N}/{f.Kind}/{action}";
    private async Task<AssetResultV1?> Original(Frame f, string action, Guid command, CancellationToken ct)
    {
        await Require(f.Actor, Resource(f.Kind), Permission(f.Kind, action), ct);
        var owner = Owner(f, action);
        var entry = await journal.ReadCommitted(owner, command, ct);
        if (entry == null) return null;
        if (entry.Actor != f.User || entry.Contract != Contract || entry.State != "COMMITTED" ||
            !await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_main_owner_v1.operations WHERE tenant_id={Tenant} AND owner={owner}
                    AND operation_id={command} AND cp6_asset_approval_v1.is_committed(xmin)) AS "Value"
                """).SingleAsync(ct)) throw Hidden();
        var result = JsonSerializer.Deserialize<AssetResultV1>(entry.Result) ?? throw Hidden();
        if (result.CommandId != command || result.OriginalRouteKey != f.Kind + "/" + action ||
            result.Intent.Scope != f.Ledger.Scope(Tenant) || !entry.Objects.Contains(result.Id)
            || !MainOwnerOperationJournalV1.Matches(entry, MainOwnerOperationJournalV1.Encode(result.Intent))) throw Hidden();
        var row = await Rows(f.Book, f.Kind).SingleOrDefaultAsync(x => x.Id == result.Id &&
            x.Revision == long.Parse(result.Revision, CultureInfo.InvariantCulture), ct) ?? throw Hidden();
        await Disclosure(f.Actor, f.Ledger, row.Value, ct);
        if (result.Intent.Draft is { } proposed) await Disclosure(f.Actor, f.Ledger, new(proposed), ct);
        return result;
    }

    internal Task<AssetResultV1> Recover(Guid context, string kind, string action, Guid command,
        Func<CancellationToken, Task<Guid>> current, CancellationToken ct) =>
        Run(context, kind, current, async (f, cancel) => await Original(f, action, command, cancel) ?? throw Hidden(), ct);

    private async Task Disclosure(UserPermissionContext actor, Ledger ledger, Document value, CancellationToken ct)
    {
        await Require(actor, GlAccountWorkflowOwnerV1.Resource, "view", ct);
        if (value.Draft.Card is not { } card) return;
        await Require(actor, "fin-period", "view", ct);
        if (card.CostCenterId != null || card.MachineId != null)
            await Require(actor, GlAccountWorkflowOwnerV1.Resource, "center-view", ct);
        if (card.MachineId != null || value.Basis?.Machine != null)
            await Require(actor, OperationsOwnerV1.Machine, "query", ct);
    }

    internal async Task ValidateApprovalParticipant(AssetApprovalStoreV1.Frozen frozen, UserPermissionContext actor,
        string? action, CancellationToken ct)
    {
        var original = frozen.Original().Value;
        var kind = original.Subject.SubjectKind == AssetCategoryKind ? "category" : "card";
        await ReadGate(actor, kind, ct);
        var ledger = (await finance.ListAsync(actor.UserId, ct)).SingleOrDefault(x => x.Id == frozen.Ledger) ?? throw Hidden();
        var row = await Rows(ledger.Id, kind).SingleOrDefaultAsync(x => x.Id == frozen.Root && x.Revision == frozen.Revision, ct)
            ?? throw Hidden();
        if (row.Submission != original.SubmissionId || row.Value.Basis?.Scope != ledger.Scope(Tenant)) throw Hidden();
        var snapshot = JsonSerializer.Deserialize<Snapshot>(Convert.FromBase64String(original.Snapshot.CanonicalBytesBase64),
            ApprovalBindingOwnerV2.Json);
        if (snapshot == null || snapshot.Root != row.Id || snapshot.Ledger != ledger.Id ||
            snapshot.Revision != Number(row.Revision) || Hash(snapshot.Basis) != Hash(row.Value.Basis) ||
            Hash(snapshot.Draft) != Hash(row.Value.Draft) || !snapshot.Makers.SequenceEqual(original.SeparationSubjectIds))
            throw Hidden();
        await Disclosure(actor, ledger, row.Value, ct);
        if (action == null) return;
        await Require(actor, Resource(kind), action, ct);
        if (action != "review-withdraw" && (!await AssetControlGateV1.Current(db, frozen, ct)
            || row.Value.Basis.ExpiresAt <= await new AssetApprovalStoreV1(db, Guid.Parse(ledger.EnvironmentId)).Now(ct)))
            throw Error("ASSET_REVIEW_STALE", 412);
    }
}
