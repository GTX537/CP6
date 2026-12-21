using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.KitCompositionV1;

namespace CP6.Core.Services.Wms;

public sealed partial class KitPlanningOwnerV1
{
    private async Task<KitRecipeV1> Recipe(OperationsAccessV1 a, KitDefinitionV1 definition, CancellationToken ct)
    {
        if (!Text(definition.Sku, 100) || !Text(definition.Name, 100) ||
            definition.Components is not { Length: >= 1 and <= 200 } || definition.Substitutions is not { Length: <= 200 } ||
            definition.Substitutions.Any(x => x == null || x.OccurrenceId == Guid.Empty || x.OperationId == Guid.Empty) ||
            definition.Substitutions.DistinctBy(x => x.OccurrenceId).Count() != definition.Substitutions.Length)
            throw Fail("KIT_DEFINITION_INVALID", 400);
        Exact(definition.Baseline, Baseline);
        foreach (var r in definition.Components.Prepend(definition.Product)) InventoryIdentityValuesV1.Reference(r);
        var value = await engineering.Current(a, definition, ct);
        if (value.TenantId != db.CurrentTenantId || value.EnvironmentId != scope.EnvironmentId ||
            value.EvidenceMode != runtime.EvidenceMode) throw Hidden();
        if (!(await Places(a, false, ct)).Any(p => p.SiteId == value.Site.Id)) throw Hidden();
        Validate(value);
        if (value.Baseline != definition.Baseline || value.Output.Item.Catalogue != definition.Product ||
            !value.Inputs.Select(x => x.Item.Catalogue).OrderBy(x => x.Id).SequenceEqual(definition.Components.OrderBy(x => x.Id)) ||
            !value.Inputs.Where(x => x.Resolution != null).Select(x => x.OccurrenceId).Order()
                .SequenceEqual(definition.Substitutions.Select(x => x.OccurrenceId).Order()))
            throw Fail("KIT_SOURCE_INVALID");
        var original = Hash(value);
        a.AtCommit(async last =>
        {
            var current = await a.EngineeringFinalObservation((observer, token) => engineering.Current(observer, definition, token), last);
            if (Hash(current) != original) throw Fail("KIT_SOURCE_CHANGED", 412);
        });
        return value;
    }

    private async Task<KitSnapshotV1> Definition(OperationsAccessV1 a, KitCommandV1 command, KitSnapshotV1? before, CancellationToken ct)
    {
        var selected = command.Definition ?? before!.Definition;
        if (command.Action == "RETIRE") return before! with { State = "RETIRED" };
        var recipe = await Recipe(a, selected, ct);
        if (before != null && (selected.Sku != before.Definition.Sku ||
            recipe.Output.Item.Engineering.Id != before.Recipe.Output.Item.Engineering.Id))
            throw Fail("KIT_DEFINITION_IDENTITY_CHANGED", 409);
        if (command.Action == "ACTIVATE" && Hash(recipe) != Hash(before!.Recipe)) throw Fail("KIT_SOURCE_CHANGED", 412);
        // 原子组件双向检查。已有套件不得作组件，已被其他版本采用的原子产品也不得再发布为可执行套件。
        var rows = Store.Rows.Where(x => x.Kind == "DEFINITION" && x.Id != command.ObjectId);
        foreach (var row in await rows.ToArrayAsync(ct))
        {
            var other = Store.Open(row).Snapshot;
            if (other.Definition.Sku == selected.Sku || other.Recipe.Output.Item.Engineering.Id == recipe.Output.Item.Engineering.Id)
                throw Fail("KIT_DEFINITION_EXISTS", 409);
            if (recipe.Inputs.Any(x => x.Item.Engineering.Id == other.Recipe.Output.Item.Engineering.Id) ||
                other.Recipe.Inputs.Any(x => x.Item.Engineering.Id == recipe.Output.Item.Engineering.Id))
                throw Fail("NESTED_KIT_UNSUPPORTED");
        }
        return new(db.CurrentTenantId, scope.EnvironmentId, before?.Creator ?? a.ActorId, before?.DepartmentId ?? command.DepartmentId,
            "DEFINITION", command.Action == "ACTIVATE" ? "ACTIVE" : "DRAFT", selected, recipe, null, null);
    }

    private async Task<(KitSnapshotV1 Definition, KitBirthV1? Birth)> Resolve(OperationsAccessV1 a, KitSelectionV1 selection, CancellationToken ct)
    {
        Reference(selection.Definition);
        KitBirthV1? birth = null;
        if (selection.Direction == "DISASSEMBLE")
        {
            if (selection.Predecessor == null) throw Fail("KIT_COMPOSITION_REQUIRED");
            Reference(selection.Predecessor, Composition);
            var prior = await Find(selection.Predecessor.Id, null, ct);
            await Disclose(a, prior, ct);
            birth = await History.Read(a, prior, ct) ?? throw Hidden();
            if (birth.Composition != selection.Predecessor || prior.Reference != birth.PreparedOrder ||
                prior.Snapshot is not { State: "APPROVED", Order.Direction: "ASSEMBLE", Plan: { } plan } ||
                prior.Snapshot.Order.Definition != selection.Definition || birth.PlanDigest != Hash(plan) ||
                plan.Outputs is not [var output] || output.Lot != birth.Lot.LotCode ||
                Number(birth.To) - Number(birth.From, true) != Number(output.BaseQuantity))
                throw Fail("KIT_PREDECESSOR_MISMATCH");
        }
        else if (selection.Direction != "ASSEMBLE" || selection.Predecessor != null) throw Fail("KIT_DIRECTION_INVALID", 400);
        var definition = await Find(selection.Definition.Id, selection.Definition.Version, ct);
        await Disclose(a, definition, ct);
        if (definition.Reference != selection.Definition || definition.Snapshot is not { Kind: "DEFINITION", State: "ACTIVE" })
            throw Fail("KIT_DEFINITION_STALE", 412);
        if (birth == null)
        {
            var head = await Find(definition.Reference.Id, null, ct);
            if (head.Reference != definition.Reference) throw Fail("KIT_DEFINITION_STALE", 412);
        }
        var snapshot = definition.Snapshot;
        if (Hash(await Recipe(a, snapshot.Definition, ct)) != Hash(snapshot.Recipe)) throw Fail("KIT_SOURCE_CHANGED", 412);
        return (snapshot, birth);
    }

    public Task<KitStockV1> SelectAsync(KitSelectionV1 input, CancellationToken ct = default)
    {
        var selection = OperationsOwnerV1.Freeze(input);
        return Run(false, async (a, t) =>
        {
            var (definition, birth) = await Resolve(a, selection, t);
            return await Eligible(a, selection, definition.Recipe, birth, await Places(a, true, t), t);
        }, ct);
    }

    private async Task<KitSnapshotV1> Order(OperationsAccessV1 a, KitCommandV1 command, KitSnapshotV1? before, CancellationToken ct)
    {
        if (command.Action == "CANCEL")
        {
            if (before?.Plan?.Dispatch != "NEVER_SENT" ||
                await new MainOwnerOperationJournalV1(db).Read(Composition, command.ObjectId, ct) != null)
                throw Fail("KIT_EFFECT_UNKNOWN", 409);
            return before with { State = "CANCELLED" };
        }
        var order = command.Order ?? before!.Order!;
        if (order.Picks is not { Length: > 0 and <= 1000 } || order.Picks.Any(p => p == null || p.RootId == Guid.Empty ||
            p.PoolId == Guid.Empty || p.OccurrenceId == Guid.Empty) || !Digest(order.StockDigest))
            throw Fail("KIT_SELECTION_INVALID", 400);
        UomProfileValuesV1.Reference(order.Unit);
        var selection = new KitSelectionV1(command.ObjectId, order.Definition, order.Direction, order.Predecessor,
            order.Picks.Select(x => x.PoolId).Distinct().Order().ToArray());
        var (definition, birth) = await Resolve(a, selection, ct);
        var recipe = definition.Recipe;
        var unit = await KitEngineeringV1.ReadUnit(db, a, order.Unit, true, ct);
        var places = await Places(a, true, ct);
        var destination = places.SingleOrDefault(p => p.Id == order.DestinationId) ?? throw Hidden();
        var cut = await Eligible(a, selection, recipe, birth, places, ct);
        var instructionVersion = command.Action == "EDIT"
            ? (UomProfileValuesV1.Revision(command.Expected!.Version) + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)
            : before?.Plan?.Instruction.Version ?? "1";
        var plan = KitCompositionV1.Plan(command.ObjectId, order, recipe, unit, destination, cut, birth, instructionVersion);
        if (command.Action is "PREPARE" or "APPROVE" && before!.Plan!.Instruction != plan.Instruction)
            throw Fail("KIT_PLAN_CHANGED", 412);
        if (command.Action == "APPROVE") return before! with { State = "APPROVED" };
        return new(db.CurrentTenantId, scope.EnvironmentId, before?.Creator ?? a.ActorId, before?.DepartmentId ?? command.DepartmentId,
            "ORDER", command.Action == "PREPARE" ? "PREPARED" : "DRAFT", definition.Definition, recipe, order, plan);
    }

    public Task<KitCompositionPlanV1> PreviewAsync(KitCommandV1 input, CancellationToken ct = default)
    {
        var command = OperationsOwnerV1.Freeze(input);
        return Run(false, async (a, t) =>
        {
            if (command.Action is not ("CREATE" or "EDIT") || command.Order == null || command.Definition != null)
                throw Fail("KIT_COMMAND_INVALID", 400);
            var before = await Target(a, command, t);
            return (await Order(a, command, before?.Snapshot, t)).Plan!;
        }, ct);
    }

    private async Task<KitRecordV1?> Target(OperationsAccessV1 a, KitCommandV1 command, CancellationToken ct)
    {
        if (command.ObjectId == Guid.Empty || command.OperationId == Guid.Empty || !Text(command.Reason, 500))
            throw Fail("KIT_COMMAND_INVALID", 400);
        var row = await Store.Rows.Where(x => x.Id == command.ObjectId).OrderByDescending(x => x.Revision).FirstOrDefaultAsync(ct);
        var prior = row == null ? null : Store.Open(row);
        if (prior != null) await Disclose(a, prior, ct);
        if (command.Action is "DEFINE" or "CREATE")
        {
            if (command.Expected != null) throw Fail("KIT_COMMAND_INVALID", 400);
            if (prior != null) throw Fail("KIT_OBJECT_EXISTS", 409);
        }
        else
        {
            if (prior == null) throw Hidden();
            Reference(command.Expected);
            if (command.DepartmentId != null || command.Expected != prior.Reference) throw Fail("KIT_REVISION_STALE", 412);
            if (!Next(prior.Snapshot).Contains(command.Action)) throw Fail("KIT_STATE_CONFLICT", 409);
        }
        return prior;
    }

    public Task<KitOriginalV1> CommandAsync(KitCommandV1 input, CancellationToken ct = default)
    {
        var c = OperationsOwnerV1.Freeze(input);
        var bytes = MainOwnerOperationJournalV1.Encode(c);
        if (bytes.Length > 1024 * 1024) throw Fail("KIT_COMMAND_TOO_LARGE", 413);
        return Run(true, async (a, t) =>
        {
            var s = Store;
            var prior = await s.Recover(c.OperationId, a.ActorId, record => Disclose(a, record, t), t);
            if (prior != null)
            {
                if (!bytes.SequenceEqual(MainOwnerOperationJournalV1.Encode(prior.Command))) throw Fail("KIT_COMMAND_CONFLICT", 409);
                return prior;
            }
            var permission = Permission(c.Action);
            if ((c.Action is "DEFINE" or "REVISE") != (c.Definition != null) ||
                (c.Action is "CREATE" or "EDIT") != (c.Order != null)) throw Fail("KIT_COMMAND_INVALID", 400);
            var before = await Target(a, c, t);
            var grant = await a.ActionAsync(OperationsOwnerV1.Kitting, permission, t);
            await grant.RequireKitPlan(before?.Snapshot.Creator ?? a.ActorId, before?.Snapshot.DepartmentId ?? c.DepartmentId, true, t);
            var value = c.Action == "DEFINE" || before?.Snapshot.Kind == "DEFINITION"
                ? await Definition(a, c, before?.Snapshot, t) : await Order(a, c, before?.Snapshot, t);
            var next = before == null ? 1 : checked(UomProfileValuesV1.Revision(before.Reference.Version) + 1);
            var record = await s.Save(c, next, value, t);
            var result = new KitResultV1(c.OperationId, c.ObjectId, c.Action, record.Reference, value.State,
                MainOwnerOperationJournalV1.Digest(bytes));
            await new MainOwnerOperationJournalV1(db).Store(Owner, Owner, c.OperationId, a.ActorId, bytes, result, [c.ObjectId],
                new { c.Reason, c.Action, c.Expected, record.Reference, value.EnvironmentId, value.DepartmentId, a.ReadScopeVersion,
                    value.Recipe.Baseline, Instruction = value.Plan?.Instruction, Cut = value.Plan?.Cut.CutId, result.Effect }, t);
            a.AtCommit(last => s.VerifyWrite(result, a.ActorId, bytes, last));
            return new KitOriginalV1(c, result);
        }, ct);
    }
}
