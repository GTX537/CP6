using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Pub;
using CP6.Core.Services.Sys;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.BudgetDraftRulesV1;
using static CP6.Core.Services.Fin.BudgetDraftStoreV1;
using Version = CP6.Core.Services.Fin.BudgetDraftStoreV1.Version;

namespace CP6.Core.Services.Fin;

public sealed partial class BudgetDraftOwnerV1(CP6Context db, IDataProtectionProvider protection,
    FiscalPeriodReadGateV1 periods, GlAccountWorkflowOwnerV1 masters, FileContentOwnerV1 files,
    IEnumerable<IBudgetActualSourceOwnerV1> actualOwners, IEnumerable<IBudgetCostObjectOwnerV1> costObjectOwners) : IFinMasterUseConsumerV1
{
    public const string Resource = "fin-budget";
    public const string ReportAction = "report";
    private const string OriginalContract = "Main.Fin.Budget.commands.v1";
    private const int MaxLines = 2000;
    private readonly GlSourceStoreV1 ledgers = new(db, protection);
    private readonly MainOwnerOperationJournalV1 journal = new(db);
    private readonly BudgetDraftSourcesV1 sources = new(db, periods, masters, files, actualOwners, costObjectOwners);
    public FinMasterConsumerIntentsV1 UseIntents { get; } = new(db);

    internal BudgetDraftOwnerV1(CP6Context db, IDataProtectionProvider protection,
        FiscalPeriodReadGateV1 periods, GlAccountWorkflowOwnerV1 masters, FileContentOwnerV1 files,
        IEnumerable<IBudgetActualSourceOwnerV1> actualOwners, IEnumerable<IBudgetCostObjectOwnerV1> costObjectOwners,
        IBudgetWorkbookOriginalV1 isolatedFileOriginal)
        : this(db, protection, periods, masters, files, actualOwners, costObjectOwners)
    {
        sources = new(db, periods, masters, files, actualOwners, costObjectOwners, isolatedFileOriginal);
    }

    internal sealed record Frame(GlLedgerV1 Ledger, UserPermissionContext Actor, BudgetDraftStoreV1 Store)
    {
        internal Guid Subject => Actor.UserId;
        internal string JournalOwner(string route) => $"Main.Fin.Budget.v1/{Ledger.Id:N}/{route}";
    }

    internal async Task<BudgetLedgerV1[]> Options(UserPermissionContext actor, string environment, CancellationToken ct)
    {
        RequireNative();
        await RequireView(actor, ct);
        return (await ledgers.Ledgers(actor.UserId, environment, ct))
            .Select(l => new BudgetLedgerV1(l.Id, l.LegalEntityKey, l.LedgerKey, l.Currency, l.BusinessDate)).ToArray();
    }

    internal async Task<Frame> Open(UserPermissionContext actor, Guid ledger, string environment, CancellationToken ct)
    {
        RequireNative();
        await RequireView(actor, ct);
        return new(await ledgers.Ledger(actor.UserId, ledger, environment, ct) ?? throw Hidden(), actor, new(db, ledger));
    }

    internal async Task<BudgetRootV1[]> ListRoots(Frame frame, CancellationToken ct) =>
        (await frame.Store.Roots(ct)).Select(row => new BudgetRootV1(row.Id, row.CalendarId, row.FiscalYear, row.Name, row.Currency)).ToArray();

    internal Task<BudgetCalendarV1> CreationContext(Frame frame, int year, CancellationToken ct) =>
        sources.Calendar(frame.Ledger, year, ct);

    internal async Task<BudgetDraftVersionV1[]> ListVersions(Frame frame, Guid rootId, CancellationToken ct)
    {
        _ = await FindRoot(frame, rootId, ct);
        return (await frame.Store.Versions(rootId, ct)).Select(row => Project(row, Body(row))).ToArray();
    }

    internal async Task<BudgetVersionDetailV1> Detail(Frame frame, Guid versionId, long? revision, CancellationToken ct)
    {
        var row = await frame.Store.FindVersion(versionId, revision, ct) ?? throw Hidden();
        _ = await FindRoot(frame, row.RootId, ct);
        var body = await RequireVersionDisclosure(frame, row, ct);
        return new(Project(row, body), body.Calendar, body.Lines);
    }

    internal Task<BudgetMasterChoicesV1> Choices(Frame frame, CancellationToken ct) => sources.Choices(frame.Ledger, frame.Actor, ct);

    internal Task<BudgetCommandResultV1> CreateRoot(Frame frame, BudgetRootCommandV1 command, CancellationToken ct) =>
        RunCommand(frame, "roots", command.CommandId, command, async () =>
        {
            await RequireAction(frame, "add", ct);
            var calendar = await sources.Calendar(frame.Ledger, command.FiscalYear, ct);
            if (calendar.CalendarId != command.CalendarId || calendar.Digest != command.ExpectedCalendarDigest)
                throw Error("BUDGET_CALENDAR_STALE", 412);
            var id = Guid.NewGuid();
            if (!await frame.Store.CreateRoot(new(id, calendar.CalendarId, calendar.FiscalYear, Name(command.Name), calendar.Currency), ct))
                throw Error("BUDGET_ROOT_CONFLICT", 409);
            return new(command.CommandId, "roots", id, null, null, null);
        }, ct);

    internal async Task<BudgetCommandResultV1> CreateVersion(Frame frame, Guid rootId, BudgetCreateVersionV1 command, CancellationToken ct)
    {
        if (command is { ApprovedSource: null, MappingId: not null }) await RequireActualReport(frame, ct);
        return await RunCommand(frame, "versions", command.CommandId, new { rootId, command }, async () =>
        {
            var root = await FindRoot(frame, rootId, ct);
            await RequireAction(frame, "add", ct);
            var calendar = await ReadCalendar(frame, root, ct);
            var policy = await sources.PlanningPolicy(frame.Ledger, ct);
            if (command.ApprovedSource is not null && command.MappingId is not null)
                throw Error("BUDGET_COPY_SOURCE_INVALID");
            BudgetDraftLineV1[] lines = [];
            if (command.ApprovedSource is { } source)
            {
                await RequireAction(frame, "copy", ct);
                lines = await CopyApproved(frame, root, calendar, policy, source, ct);
            }
            else if (command.MappingId is Guid mapping)
                lines = await AttachMapping(frame, root, calendar, policy, mapping, ct);
            var versionId = Guid.NewGuid();
            var uses = await StageCenters(frame, "versions", command.CommandId, versionId, lines, ct);
            var body = new BudgetVersionBodyV1(Name(command.Name), calendar, lines, policy, command.ApprovedSource,
                command.MappingId, uses.Select(use => use.Receipt).ToArray(),
                ControlMode(command.DefaultControlMode) ?? "NONE", ControlBasis(command.DefaultControlBasis) ?? "YTD");
            var version = await frame.Store.CreateVersion(root.Id, versionId, frame.Subject, body, ct);
            var result = new BudgetCommandResultV1(command.CommandId, "versions", rootId, version.VersionId, version.Revision,
                command.MappingId, lines.Length, Rv: Rv(version.VersionId, version.Revision));
            await FinalizeCenters(frame, result, uses, ct);
            return result;
        }, ct);
    }

    private async Task<BudgetDraftLineV1[]> CopyApproved(Frame frame, Root target, BudgetCalendarV1 calendar,
        BudgetPlanningPolicyV1 policy, BudgetVersionStampV1 source, CancellationToken ct)
    {
        var row = await frame.Store.FindVersion(source.VersionId, source.Revision, ct) ?? throw Hidden();
        var body = await RequireVersionDisclosure(frame, row, ct);
        if (row.State != "APPROVED") throw Error("BUDGET_COPY_APPROVAL_REQUIRED", 409);
        if (row.RootId != target.Id || body.Calendar.Digest != calendar.Digest || body.Policy.Digest != policy.Digest)
            throw Error("BUDGET_COPY_SCOPE_MISMATCH");
        var choices = await Choices(frame, ct);
        foreach (var line in body.Lines)
        {
            await sources.RequireCurrent(frame.Ledger, frame.Actor, choices, line.Bucket, ct);
            if (!line.PeriodAmounts.Select(p => p.PeriodId).SequenceEqual(Ids(calendar)) ||
                Total(line.PeriodAmounts.Select(p => p.Value), policy) != Amount(line.AnnualAmount, policy))
                throw Error("BUDGET_COPY_SOURCE_INCOMPLETE");
        }
        return body.Lines.Select(line => line with { Id = Guid.NewGuid() }).ToArray();
    }

    internal Task<BudgetCommandResultV1> SaveLine(Frame frame, Guid versionId, Guid? lineId, BudgetLineCommandV1 command,
        CancellationToken ct) =>
        RunCommand(frame, "lines", command.CommandId, new { versionId, lineId, command }, async () =>
        {
            var (row, root, body) = await Editable(frame, versionId, command.ExpectedRv, "edit", ct);
            var calendar = await CurrentCalendar(frame, root, body, ct);
            var input = command.Line;
            if (input.Memo?.Length > 500 || !BudgetDraftSourcesV1.Exact(input.Account)) throw Error("BUDGET_LINE_INVALID");
            var bucket = new BudgetBucketV1(input.Account, Selection(input.Center), Selection(input.CostObject));
            var choices = await Choices(frame, ct);
            await sources.RequireCurrent(frame.Ledger, frame.Actor, choices, bucket, ct);
            if (lineId is Guid edit && !body.Lines.Any(line => line.Id == edit)) throw Hidden();
            if (body.Lines.Any(line => line.Id != lineId && BucketKey(line.Bucket) == BucketKey(bucket)))
                throw Error("BUDGET_DUPLICATE_BUCKET", 409);
            if (lineId is null && body.Lines.Length >= MaxLines) throw Error("BUDGET_LINE_LIMIT");
            var replacement = Line(lineId ?? Guid.NewGuid(), bucket, input.SpreadInput, Ids(calendar), input.Memo,
                body.Policy, input.ControlMode, input.ControlBasis);
            var lines = body.Lines.Where(line => line.Id != lineId).Append(replacement).ToArray();
            var uses = await StageCenters(frame, "lines", command.CommandId, versionId, [replacement], ct);
            var result = await Revise(frame, row, body with { Lines = lines, MasterUses = uses.Select(use => use.Receipt).ToArray() },
                command.CommandId, "lines", ct);
            await FinalizeCenters(frame, result, uses, ct);
            return result;
        }, ct);

    internal Task<BudgetCommandResultV1> RemoveLine(Frame frame, Guid versionId, Guid lineId, BudgetVersionCommandV1 command,
        CancellationToken ct) =>
        RunCommand(frame, "line-discard", command.CommandId, new { versionId, lineId, command }, async () =>
        {
            var (row, _, body) = await Editable(frame, versionId, command.ExpectedRv, "edit", ct);
            var lines = body.Lines.Where(line => line.Id != lineId).ToArray();
            if (lines.Length == body.Lines.Length) throw Hidden();
            return await Revise(frame, row, body with { Lines = lines }, command.CommandId, "line-discard", ct);
        }, ct);

    internal Task<BudgetCommandResultV1> ReviseVersion(Frame frame, Guid versionId, BudgetVersionCommandV1 command,
        bool discard, CancellationToken ct)
    {
        var route = discard ? "version-discard" : "version-revisions";
        return RunCommand(frame, route, command.CommandId, new { versionId, command }, async () =>
        {
            var (row, _, body) = await Editable(frame, versionId, command.ExpectedRv, discard ? "delete" : "edit", ct,
                reopen: !discard);
            return await Revise(frame, row, discard ? body : body with
                {
                    Name = Name(command.Name),
                    DefaultControlMode = ControlMode(command.DefaultControlMode) ?? body.DefaultControlMode,
                    DefaultControlBasis = ControlBasis(command.DefaultControlBasis) ?? body.DefaultControlBasis,
                },
                command.CommandId, route, ct, discard ? "DISCARDED" : "DRAFT");
        }, ct);
    }

    private static async Task<BudgetCommandResultV1> Revise(Frame frame, Version row, BudgetVersionBodyV1 body,
        Guid command, string route, CancellationToken ct, string state = "DRAFT")
    {
        var version = await frame.Store.Revise(row, frame.Subject, body, state, ct);
        return new(command, route, row.RootId, row.Id, version.Revision, null,
            Rv: Rv(row.Id, version.Revision), PreviousRv: Rv(row.Id, row.Revision));
    }

    private async Task<(Version Row, Root Root, BudgetVersionBodyV1 Body)> Editable(Frame frame, Guid version,
        string expected, string action, CancellationToken ct, bool reopen = false)
    {
        var row = await frame.Store.FindVersion(version, null, ct) ?? throw Hidden();
        var root = await FindRoot(frame, row.RootId, ct);
        var body = await RequireVersionDisclosure(frame, row, ct);
        await RequireAction(frame, action, ct);
        if (string.IsNullOrWhiteSpace(expected)) throw Error("BUDGET_VERSION_REQUIRED", 428);
        if (expected != Rv(row.Id, row.Revision)) throw Error("BUDGET_VERSION_STALE", 412);
        if (row.State != "DRAFT" && !(reopen && row.State is "REJECTED" or "WITHDRAWN"))
            throw Error("BUDGET_DRAFT_REQUIRED", 409);
        if (action == "delete" && await frame.Store.HasSubmission(row.Id, ct))
            throw Error("BUDGET_SUBMITTED_ORIGINAL_REQUIRED", 409);
        return (row, root, body);
    }

    private async Task<BudgetCommandResultV1> RunCommand(Frame frame, string route, Guid command, object input,
        Func<Task<BudgetCommandResultV1>> apply, CancellationToken ct)
    {
        if (command == Guid.Empty) throw Error("BUDGET_COMMAND_REQUIRED", 400);
        var owner = frame.JournalOwner(route);
        var original = MainOwnerOperationJournalV1.Encode(input);
        await ledgers.Lock(frame.Ledger.Id, owner, command, ct);
        if (await ReadBudgetCommand(owner, command, ct) is { } prior)
        {
            var recovered = await RequireOriginal(frame, route, command, prior, ct);
            if (!MainOwnerOperationJournalV1.Matches(prior, original)) throw Error("BUDGET_COMMAND_CONFLICT", 409);
            return recovered;
        }
        var result = await apply();
        await journal.Store(owner, OriginalContract, command, frame.Subject, original, result,
            result.VersionId is Guid id ? [result.RootId, id] : [result.RootId],
            new { action = route, result.RootId, result.VersionId, result.Revision, result.Outcome }, ct);
        return result;
    }

    internal async Task<BudgetCommandResultV1> CommandOriginal(Frame frame, string route, Guid command, CancellationToken ct)
    {
        if (route is not ("roots" or "versions" or "lines" or "line-discard" or "version-discard" or "version-revisions" or "imports"
            or "submit" or "withdraw" or "activate"))
            throw Hidden();
        var entry = await ReadBudgetCommand(frame.JournalOwner(route), command, ct) ?? throw Hidden();
        return await RequireOriginal(frame, route, command, entry, ct);
    }

    private async Task<MainOwnerOperationJournalV1.Original?> ReadBudgetCommand(string owner, Guid command, CancellationToken ct)
    {
        var original = await journal.Read(owner, command, ct);
        if (original is null || !(owner.EndsWith("/submit", StringComparison.Ordinal) ||
            owner.EndsWith("/withdraw", StringComparison.Ordinal) || owner.EndsWith("/activate", StringComparison.Ordinal)))
            return original;
        var committed = await db.Database.SqlQuery<bool>($"""
            SELECT cp6_budget_approval_v1.is_committed(xmin) AS "Value" FROM cp6_main_owner_v1.operations
            WHERE tenant_id={db.CurrentTenantId} AND owner={owner} AND operation_id={command}
            """).SingleAsync(ct);
        return committed ? original : throw Hidden();
    }

    private async Task<BudgetCommandResultV1> RequireOriginal(Frame frame, string route, Guid command,
        MainOwnerOperationJournalV1.Original original, CancellationToken ct)
    {
        if (original is not { Contract: OriginalContract, State: "COMMITTED" } || original.Actor != frame.Subject) throw Hidden();
        var reply = Decode<BudgetCommandResultV1>(original.Result);
        if (reply.Route != route || reply.CommandId != command) throw Hidden();
        await FindRoot(frame, reply.RootId, ct);
        if (reply.VersionId is Guid version && reply.Revision is long revision)
            await RequireVersionDisclosure(frame, await frame.Store.FindVersion(version, revision, ct) ?? throw Hidden(), ct);
        if (reply.PreviewId is Guid preview)
        {
            if (route == "imports") await ReadImport(frame, preview, ct);
        }
        return reply;
    }

    private async Task<BudgetVersionBodyV1> RequireVersionDisclosure(Frame frame, Version row, CancellationToken ct)
    {
        var body = Body(row);
        if (body.MappingSource is Guid mapping) await ReadMapping(frame, mapping, ct);
        await sources.RequireHistory(frame.Ledger, frame.Actor, body.Lines.Select(l => l.Bucket), ct);
        if (body.VersionSource is { } source)
        {
            var original = await frame.Store.FindVersion(source.VersionId, source.Revision, ct) ?? throw Hidden();
            await sources.RequireHistory(frame.Ledger, frame.Actor, Body(original).Lines.Select(l => l.Bucket), ct);
        }
        return body;
    }

    private async Task RequireView(UserPermissionContext actor, CancellationToken ct)
    {
        if (actor.UserId == Guid.Empty ||
            actor.DataScopes.GetValueOrDefault(Resource, 5) != 5 ||
            actor.FieldPerms.GetValueOrDefault(Resource)?.Values.Any(value => value >= 3) == true ||
            !await HasAction(actor, Resource, "view", ct)) throw Hidden();
    }

    private async Task RequireAction(Frame frame, string action, CancellationToken ct)
    {
        if (frame.Actor.FieldPerms.GetValueOrDefault(Resource)?.Values.Any(value => value >= 2) == true ||
            !await HasAction(frame.Actor, Resource, action, ct)) throw Error("BUDGET_ACTION_DENIED", 403);
    }

    private async Task<bool> HasAction(UserPermissionContext actor, string resource, string action, CancellationToken ct) =>
        actor.ActionKeys.Contains($"{resource}:{action}") &&
        await (from menu in db.Sys_Menus.AsNoTracking()
               join entry in db.Sys_MenuActions.AsNoTracking() on menu.MenuId equals entry.MenuId
               where menu.Enable && menu.MenuKey == resource && entry.ActionCode == action
               select entry.Id).AnyAsync(ct);

    private void RequireNative()
    {
        if (!db.Database.IsNpgsql() || db.Database.CurrentTransaction is null || db.CurrentTenantId == Guid.Empty)
            throw Error("BUDGET_NATIVE_TRANSACTION_REQUIRED", 503);
    }

    private async Task<BudgetCalendarV1> ReadCalendar(Frame frame, Root root, CancellationToken ct)
    {
        var calendar = await sources.Calendar(frame.Ledger, root.FiscalYear, ct);
        if (calendar.CalendarId != root.CalendarId || calendar.Currency != root.Currency)
            throw Error("BUDGET_CALENDAR_STALE", 412);
        return calendar;
    }

    private async Task<BudgetCalendarV1> CurrentCalendar(Frame frame, Root root, BudgetVersionBodyV1 body, CancellationToken ct)
    {
        var calendar = await ReadCalendar(frame, root, ct);
        if (calendar.Digest != body.Calendar.Digest) throw Error("BUDGET_CALENDAR_STALE", 412);
        if ((await sources.PlanningPolicy(frame.Ledger, ct)).Digest != body.Policy.Digest)
            throw Error("BUDGET_POLICY_STALE", 412);
        return calendar;
    }

    private static Guid[] Ids(BudgetCalendarV1 calendar) => calendar.Periods.Select(p => p.Id).ToArray();
    private static async Task<Root> FindRoot(Frame frame, Guid root, CancellationToken ct) =>
        await frame.Store.FindRoot(root, ct) ?? throw Hidden();
    private static BudgetVersionBodyV1 Body(Version row) => JsonSerializer.Deserialize<BudgetVersionBodyV1>(row.Body)
        ?? throw Error("BUDGET_ORIGINAL_UNAVAILABLE", 503);
    private static T Decode<T>(byte[] original) where T : class =>
        JsonSerializer.Deserialize<T>(original) ?? throw Error("BUDGET_ORIGINAL_UNAVAILABLE", 503);
    private static BudgetDraftVersionV1 Project(Version row, BudgetVersionBodyV1 body) =>
        new(row.Id, row.RootId, row.VersionNo, row.Revision, Rv(row.Id, row.Revision), body.Name, row.State);
    private static string Name(string? name) => name?.Trim() is { Length: > 0 and <= 100 } result
        ? result : throw Error("BUDGET_NAME_INVALID");
    private static FinancialSourceRefV1? Selection(BudgetDimensionV1? dimension) => dimension switch
    {
        { Kind: "ALL", Reference: null } => null,
        { Kind: "EXACT", Reference: { } reference } when BudgetDraftSourcesV1.Exact(reference) => reference,
        _ => throw Error("BUDGET_DIMENSION_UNPROVEN"),
    };
}
