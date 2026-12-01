using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Tests.Platform;
using System.Text.Json;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static async Task<BomOccurrenceV1> Wp0512MaterialRow(Harness h, EngineeringRevisionSnapshotV1 revision)
    {
        var item = (await MakeEngineering(h, EngineeringInput() with { Code = "W12-P", Name = "合成紧固件" })).Reference;
        var unit = (await MakeUnit(Units(h), BaseUnit("W12EA"))).Reference;
        return BomCreate(revision).Body.Occurrences[0] with
        {
            Path = "装配/左", Quantity = "2", ItemRef = new(item.Owner, item.Id, item.Version, item.Digest), UnitRef = unit
        };
    }

    [TenantManagementPostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Wp0512_reviewed_freeze_rejects_changed_bom_cycle_or_unknown_child_without_effects(bool cycle)
    {
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync());
        var (source, revision) = await InternalFreezeSource(h, true, singleOutput: true);
        var reviewed = await BaselineSetup(h, source: source);
        Assert.Equal("PASS", reviewed.Review.Source.Check.Original.State);
        var owner = Baselines(h, source.Files);
        var boms = Boms(h);
        var member = Assert.Single(revision.Draft.Components, row => row.Kind == "EBOM");
        var before = await boms.ReadAsync(member.SourceRef!.Id);
        var left = await Wp0512MaterialRow(h, revision);
        var right = left with { OccurrenceId = Guid.NewGuid(), Path = "装配/右", SemanticOrder = 20, Quantity = "3" };
        var child = right with { OccurrenceId = Guid.NewGuid(), ParentOccurrenceId = right.OccurrenceId,
            Path = "装配/右/子项", SemanticOrder = 30, ItemRef = null };
        if (cycle)
        {
            var part = (await MakeEngineering(h, EngineeringInput() with { Code = "W12-B", Name = "合成子件" })).Reference;
            child = child with { ItemRef = new(part.Owner, part.Id, part.Version, part.Digest) };
            right = right with { ParentOccurrenceId = child.OccurrenceId };
        }
        await boms.CommandAsync(BomRevise(before) with { Body = before.Body with
            { RevisionOrigin = revision.Reference, Occurrences = [left, right, child] } });
        var changed = await boms.ReadAsync(before.Reference.Id);
        var code = (cycle ? "STRUCTURE_CYCLE:" : "ITEM_REQUIRED:") + child.OccurrenceId;
        Assert.Contains(code, changed.Missing!);
        Assert.Equal(new[] { left, right, child }, changed.Body.Occurrences);
        if (cycle) Assert.Contains("STRUCTURE_CYCLE:" + right.OccurrenceId, changed.Missing!);
        Assert.Equal(before.OriginalJson, (await boms.ReadAsync(before.Reference.Id, before.Reference.Version)).OriginalJson);

        // 仅改变已评审 EBOM 的当前头。原命令仍带原签署、原清单和原配置。
        var refused = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.FreezeAsync(reviewed.Command));
        Assert.Equal(("ITERATION_REVIEW_CANDIDATE_NOT_READY", 422), (refused.Message, refused.Status));
        Assert.Equal("UNKNOWN", (await owner.OperationAsync(reviewed.Command.OperationId)).State);

        var authority = OutputAuthority(h, toolInstances: true);
        var revisions = new EngineeringRevisionOwnerV1(h.Db, authority, Documents(h, source.Files), Specifications(h, source.Files));
        await revisions.CommandAsync(PatchRevision(revision, new EngineeringDraftPatchV1
            { Op = "UPSERT_COMPONENT", Component = member with { SourceRef = changed.Reference } }));
        var current = await revisions.ReadAsync(revision.Reference.Id, null);
        var checks = new EngineeringSourceCheckService(h.Db, authority, Documents(h, source.Files),
            Specifications(h, source.Files), Outputs(h, source.Files));
        var rechecked = await checks.CheckAsync(source.Command with
            { OperationId = Guid.NewGuid(), Revision = current.Reference, Candidate = current.CandidateRef, ExpectedEtag = current.Etag });
        var run = await checks.ReadAsync(rechecked.CheckRunId);
        Assert.Contains(run.Original.Items, item => item.Source == changed.Reference && item.Code == code
            && item.State == (cycle ? "BLOCK" : "UNKNOWN"));
        var pin = Assert.Single(run.Original.Sources, item => item.Reference == changed.Reference && item.Path == "components/" + member.OccurrenceId);
        Assert.Contains(code, pin.Findings);
        Assert.Equal(changed.OriginalJson, pin.OriginalJson);
        var gate = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => authority.ExecuteAsync(
            OperationsOwnerV1.EngineeringRevision, "query", false, (access, token) => checks.HoldFreezeInput(access, run.Reference, token)));
        Assert.Equal(("ENGINEERING_CHECK_NOT_CURRENT_PASS", 412), (gate.Message, gate.Status));
        foreach (var table in new[] { "baselines", "members", "intents" }) Assert.Equal(0, await BaselineCount(h, table));
        var evidence = Environment.GetEnvironmentVariable("CP6_PERMISSION_PG_ROOT");
        if (!string.IsNullOrEmpty(evidence))
            await File.WriteAllBytesAsync(Path.Combine(evidence, cycle ? "bom-gate-cycle.json" : "bom-gate-unknown.json"),
                JsonSerializer.SerializeToUtf8Bytes(new
                {
                    candidate = reviewed.Command.SourceCandidate, reviewedBom = before.Reference, changedBom = changed.Reference,
                    frozenKey = reviewed.Command.OperationId, refusal = refused.Message, run = run.Reference, findings = pin.Findings,
                    originalCheckState = run.Original.State, gate = gate.Message, baselines = 0, members = 0, intents = 0
                }));
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0512_frozen_ebom_rejects_direct_edits_and_successor_preserves_original()
    {
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync());
        var (source, revision) = await InternalFreezeSource(h, true, singleOutput: true);
        var reviewed = await BaselineSetup(h, source: source);
        var owner = Baselines(h, source.Files);
        var member = Assert.Single(revision.Draft.Components, row => row.Kind == "EBOM");
        var boms = Boms(h);
        var ebom = await boms.ReadAsync(member.SourceRef!.Id);
        Assert.Empty(ebom.Body.Occurrences);
        var row = await Wp0512MaterialRow(h, revision);
        var committed = await owner.FreezeAsync(reviewed.Command);
        var baseline = await owner.ReadAsync(committed.Baseline.Id, requireOutputs: true);
        Assert.Contains(baseline.Original.Check.Sources, pin => pin.Reference == ebom.Reference && pin.OriginalJson == ebom.OriginalJson);
        var edit = BomRevise(ebom) with { Body = ebom.Body with { RevisionOrigin = revision.Reference, Occurrences = [row] } };
        var rejected = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => boms.CommandAsync(edit));
        Assert.Equal(("BOM_REVISION_SOURCE_CHANGED", 412), (rejected.Message, rejected.Status));
        Assert.Equal("UNKNOWN", (await boms.OperationAsync(edit.OperationId, false)).State);
        Assert.Equal(ebom.OriginalJson, (await boms.ReadAsync(ebom.Reference.Id)).OriginalJson);

        var successor = await owner.SuccessorAsync(new(Guid.NewGuid(), committed.Baseline, revision.Reference, revision.Etag, "从冻结结构建立后继"));
        await boms.CommandAsync(edit with { OperationId = Guid.NewGuid(), Body = edit.Body with { RevisionOrigin = successor.Revision } });
        var next = await boms.ReadAsync(ebom.Reference.Id);
        Assert.Equal(successor.Revision, next.Body.RevisionOrigin);
        Assert.Equal(row, Assert.Single(next.Body.Occurrences));
        Assert.NotEqual(ebom.Reference, next.Reference);
        Assert.Equal(ebom.OriginalJson, (await boms.ReadAsync(ebom.Reference.Id, ebom.Reference.Version)).OriginalJson);
        Assert.Equal(baseline.OriginalJson, (await owner.ReadAsync(committed.Baseline.Id, requireOutputs: true)).OriginalJson);
    }
}
