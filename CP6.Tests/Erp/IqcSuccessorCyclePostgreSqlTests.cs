using System.Data.Common;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Wms;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace CP6.Tests.Erp;

// 不挂 PostgreSQL 夹具。用真实观察事件、逐槽清单、后继原件和分区规则跑同一张表。
public sealed class IqcInterruptionMatrixTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private enum Reading { Empty, Pass, PassVerified, Fail, Returned, FailVerified, Corrected, CorrectedVerified, Unknown }
    private enum Group { None, Open, PartialPass, Fail, VerifiedFail, CorrectedFail, Measured, AmendedAfterRuling,
        AmendedBase, ReturnedFail, ReviewedAgain, CurrentRuling }

    [Fact]
    public void Wp0914_R3_interruption_matrix_preserves_every_failure()
    {
        var errors = new List<string>();
        foreach (var reading in Enum.GetValues<Reading>())
        foreach (var group in Enum.GetValues<Group>())
        foreach (var keep in new[] { true, false })
        foreach (var issued in new[] { false, true })
        foreach (var count in new[] { 1, 2 })
        {
            var row = $"{reading},{group},{keep},{issued},{count}";
            var verified = reading is Reading.PassVerified or Reading.FailVerified or Reading.CorrectedVerified;
            // 空槽不能开组。有效裁决需要当前基础头已核。签发还要求所有复测都有覆盖当前头的裁决。
            var skip = reading == Reading.Empty && group != Group.None ? "无基础读数不能开组"
                : group == Group.CurrentRuling && !verified ? "基础未核不能有效裁决"
                : issued && (!verified || group is not (Group.None or Group.CurrentRuling)) ? "观察未齐不能签发" : null;
            if (skip != null) { output.WriteLine($"矩阵,{row},不可达,{skip}"); continue; }
            var error = Record.Exception(() => new Example().Check(reading, group, keep, issued, count));
            if (error != null) errors.Add($"{row} {error.Message}");
            var result = error != null ? "失败" : keep && group == Group.CurrentRuling ? "IQC_RETEST_REUSE_UNSUPPORTED" : "通过";
            output.WriteLine($"矩阵,{row},{result}");
        }
        Assert.True(errors.Count == 0, $"不符 {errors.Count} 项\n" + string.Join("\n", errors.Take(12)));
    }

    private sealed class Example
    {
        private readonly Guid author = Guid.NewGuid(), reviewer = Guid.NewGuid();
        private readonly EngineeringSourceRefV1 doc = new("TEST", Guid.NewGuid(), "1", new string('a', 64));
        private readonly IqcProfessionalCutV1 cut;
        private readonly PurchaseQualityBasisV1 commercial;
        private IqcFrozenTaskV1 task;
        private IqcObservationStateV1 state;
        private Guid Target => task.BaseSlots[1].Id;

        // 第 1 件始终合格，保留它以免整件作废的用例变成空范围。只填规则计算实际使用的商业字段。
        internal Example()
        {
            var at = DateTimeOffset.UnixEpoch;
            cut = new(Guid.NewGuid(), Guid.NewGuid(), reviewer, null!, doc.Digest, doc, author, reviewer, true, null, null);
            commercial = new(cut.Tenant, cut.Environment, "REAL", null!, doc, doc, doc, null!, false, at, at.AddDays(1), null!);
            var scope = new QualityPolicyScopeV1(null!, doc, "IQC", "GR", "TEST", null!, "1", null,
                at, at.AddDays(1), null, null, null, null, null);
            QualityRangeV1[] ranges = [new("0", "2")];
            var context = new QualityTaskContextV1(null!, "2", ranges, ranges, ranges, 1, doc.Digest, "F",
                new(scope, doc, doc, null, null, null, null), []);
            var policy = new QualityPolicyResolutionV1("REQUIRED", null, 1, null, null, null, [],
                [new("LABEL", "FULL_COUNT", 2, null, [], null)]);
            var program = new IqcObservationProgramV1(doc, null!, [new("LABEL", doc, doc, ["LABEL"], 1,
                "CATEGORICAL_SET", null, null, false, null, false, ["MATCH", "MISMATCH"], ["MATCH"],
                new(doc, "ALL_NEW_PASS_WITH_APPROVED_RETEST", 2, 1))]);
            task = new(Guid.NewGuid(), author, Guid.NewGuid(), Guid.NewGuid(), cut.Environment, null!, "TEST", "2",
                null!, "1", Guid.NewGuid(), Guid.NewGuid(), null!, context, policy, program,
                [new(Guid.NewGuid(), "A", doc, "LABEL", "LABEL", null, 1, new("0","1")),
                 new(Guid.NewGuid(), "B", doc, "LABEL", "LABEL", null, 1, new("1","2"))],
                new(2, Guid.NewGuid(), null!, doc, doc, doc.Digest, Range(2), null!, [], at, at.AddDays(1)));
            state = new(task, []);
            Measure(task.BaseSlots[0].Id, "MATCH", "VERIFIED");
        }

        private GoodsReceiptRangeResolutionV1 Range(long revision) => new(Guid.Empty, Guid.Empty, "1", revision, revision,
            "1", "2", null!, null!, null!, null!, new(Guid.Empty, null!, null!, "2", "2", null, "PENDING"),
            null!, Guid.Empty, doc.Digest);

        private void Measure(Guid id, string value, string? review = null)
        {
            if (state.Slot(id).Sample == null)
                state = state.Append(state.TakeSample(state.Slot(id), new(id, DateTimeOffset.UnixEpoch, doc, doc, null), author));
            var slot = state.Slot(id);
            state = state.Append(state.Measure(slot, new(id, slot.Sample!.Id, slot.HeadRevision, slot.Head?.Reference.Id,
                slot.Head?.Reference, DateTimeOffset.UnixEpoch, doc, doc, doc, [],
                value == "UNKNOWN" ? "NOT_OBSERVED" : "CATEGORICAL", value, null, null, "核对实测"), author, cut));
            if (review != null) Review(id, review);
        }

        private void Review(Guid id, string disposition = "VERIFIED") =>
            state = state.Append(state.Review(state.Slot(id), new(id, state.Slot(id).Head!.Reference, disposition, "复核"),
                reviewer, cut));

        private IqcEpisodeV1 Open()
        {
            var change = state.CreateEpisode(new(Target, state.Snapshot().Digest, doc), state.Slot(Target), reviewer, cut);
            state = state.Append(change);
            return change.Episode!;
        }

        private void Rule(IqcEpisodeV1 episode) => state = state.Append(state.RuleEpisode(
            new(episode.Id, state.Snapshot().Digest, doc, null), episode, reviewer, cut));

        private void Prepare(Reading reading, Group group)
        {
            void ReadBase()
            {
                if (reading == Reading.Empty) return;
                if (reading is Reading.Corrected or Reading.CorrectedVerified) Measure(Target, "MISMATCH");
                Measure(Target, reading switch
                {
                    Reading.Fail or Reading.Returned or Reading.FailVerified => "MISMATCH",
                    Reading.Unknown => "UNKNOWN", _ => "MATCH"
                }, reading switch
                {
                    Reading.Returned => "RETURN",
                    Reading.PassVerified or Reading.FailVerified or Reading.CorrectedVerified => "VERIFIED", _ => null
                });
            }
            // 裁决后还可能改基础读数。先用已核头裁决，再形成表中指定的当前状态。
            var changeBase = group == Group.AmendedBase || group is Group.AmendedAfterRuling or Group.ReviewedAgain &&
                reading is not (Reading.PassVerified or Reading.FailVerified or Reading.CorrectedVerified);
            if (changeBase) Measure(Target, "MATCH", "VERIFIED");
            else ReadBase();
            if (group == Group.None) return;
            var episode = Open();
            if (group == Group.Open) return;
            var child = episode.SlotIds[0];
            if (group == Group.AmendedBase)
            {
                Measure(child, "MISMATCH");
                ReadBase();
                return;
            }
            if (group is Group.Fail or Group.VerifiedFail or Group.CorrectedFail or Group.ReturnedFail)
            {
                Measure(child, "MISMATCH", group switch
                {
                    Group.VerifiedFail => "VERIFIED", Group.ReturnedFail => "RETURN", _ => null
                });
                if (group == Group.CorrectedFail)
                {
                    Measure(child, "MISMATCH", "RETURN");
                    Measure(child, "MATCH", "VERIFIED");
                }
                return;
            }
            Measure(child, "MATCH", "VERIFIED");
            if (group == Group.PartialPass) return;
            Measure(episode.SlotIds[1], "MATCH", "VERIFIED");
            if (group == Group.Measured) return;
            Rule(episode);
            if (group == Group.AmendedAfterRuling) Measure(child, "MISMATCH");
            if (group == Group.ReviewedAgain) Review(child);
            if (changeBase) ReadBase();
        }

        internal void Check(Reading reading, Group group, bool keep, bool issued, int count)
        {
            Prepare(reading, group);
            var original = state.Snapshot();
            if (issued) IqcPartitionV1.RequireComplete(original);
            var failures = original.SlotEntries.SelectMany(e => e.History).Where(m => m.Evaluation == "FAIL").ToArray();
            var childFailures = failures.Where(m => m.SlotId != Target).ToArray();
            var uninterrupted = state;
            if (keep && reading != Reading.Unknown && group is not (Group.AmendedBase or Group.CurrentRuling) &&
                original.Episodes.All(e => e.OriginalHead == state.Slot(Target).Head?.Reference))
            {
                // 对照分支只补齐空读数、复核和未决裁决。基础头变更后旧组不能合法裁决，按历史失败保守判断。
                Complete();
                foreach (var episode in original.Episodes) Rule(episode);
            }
            var failedWithoutBreak = state.Snapshot().State == "FAIL";
            state = uninterrupted;
            for (var round = 0; round < count; round++)
            {
                var snapshot = state.Snapshot();
                var range = Range(3 + round) with { Receipt = task.Receipt, Part = task.Part,
                    Physical = new(task.Part, null!, null!, "2", "2", task.StockRoot, "PENDING") };
                QualityRangeV1[] ranges = [new("0", keep ? "2" : "1")];
                var context = task.Context with { CanonicalRanges = ranges, LocalRanges = ranges };
                var slots = task.BaseSlots.Take(keep ? 2 : 1).Select(s => s with { Id = Guid.NewGuid() }).ToArray();
                var basis = new IqcReassessmentBasisV1(task.Id, task.Environment, 1, 1, Guid.NewGuid(), range, null!, null!,
                    doc.Digest, doc.Digest, doc.Digest, doc.Digest, null!, null!, context, task.Policy, task.Program, snapshot,
                    slots, doc, [], 2, issued && round == 0 ? null : new(task.Cycle!.Root, 1, 1, 1, Guid.NewGuid(), doc.Digest));
                if (keep && group == Group.CurrentRuling)
                {
                    Assert.Equal("IQC_RETEST_REUSE_UNSUPPORTED", Assert.Throws<OrderPriceCorrectionException>(() =>
                        IqcInspectionOwnerV1.ReassessmentLines(task, basis)).Message);
                    return;
                }
                var lines = IqcInspectionOwnerV1.ReassessmentLines(task, basis);
                var approval = new IqcReassessmentVersionV1(new(Guid.NewGuid(), task.Id, 4, "APPROVED", doc.Digest, "4"),
                    new(3, doc.Digest, lines, "复核清单"), basis, author, reviewer, doc, doc.Digest, "1", null);
                task = IqcCycleStoreV1.Successor(task, approval, commercial, Guid.NewGuid(), author);
                state = new(task, []);
                if (!keep) { Assert.Single(state.Snapshot().SlotEntries); continue; }
                if (childFailures.Length > 0)
                {
                    var line = Assert.Single(lines.Old, l => l.NewSlot == Target);
                    Assert.Equal(line.Action == "REUSE" ? "FAIL" : null, line.ReuseEvaluation);
                    Assert.False(lines.Matches(lines with { Old = lines.Old.Select(l => l == line ?
                        l with { RetestFailures = null } : l).ToArray() }));
                    Assert.True(JsonSerializer.SerializeToElement(line, IqcEvidenceV1.Json).TryGetProperty("retestFailures", out var refs),
                        "批准清单缺复测失败");
                    Assert.Equal(refs.GetRawText(), JsonSerializer.SerializeToElement(state.Slot(Target), IqcEvidenceV1.Json)
                        .GetProperty("retestFailures").GetRawText());
                    Assert.Equal(childFailures.Length, refs.GetArrayLength());
                    foreach (var m in childFailures)
                    {
                        var entry = original.SlotEntries.Single(e => e.Slot.Id == m.SlotId);
                        var review = entry.Reviews.LastOrDefault(r => r.Measurement == m.Reference);
                        var item = Assert.Single(refs.EnumerateArray(), r => r.GetProperty("slotId").GetGuid() == m.SlotId &&
                            r.GetProperty("measurement").GetProperty("version").GetString() == m.Reference.Version);
                        Assert.Equal(original.TaskId, item.GetProperty("taskId").GetGuid());
                        Assert.Equal(entry.Slot.EpisodeId, item.GetProperty("episodeId").GetGuid());
                        Assert.Equal(m.Reference, item.GetProperty("measurement").Deserialize<EngineeringSourceRefV1>(IqcEvidenceV1.Json));
                        Assert.Equal(review?.Id, item.GetProperty("review").Deserialize<Guid?>());
                        Assert.Equal(review?.Disposition ?? "UNREVIEWED", item.GetProperty("reviewDisposition").GetString());
                    }
                }
            }
            Complete();
            var failed = keep && failures.Length > 0;
            CheckPartition(failed);
            if (keep && failedWithoutBreak) Assert.Equal("FAIL", state.Snapshot().State);
            if (!keep || childFailures.Length == 0) return;
            var repeat = Open();
            foreach (var id in repeat.SlotIds) Measure(id, "MATCH", "VERIFIED");
            Rule(repeat);
            Assert.Equal("UNACCEPTABLE", Assert.Single(state.Snapshot().Rulings).Outcome);
            CheckPartition(true);
        }

        private void Complete()
        {
            foreach (var entry in state.Snapshot().SlotEntries)
            {
                if (entry.Head == null || entry.Head.Evaluation == "UNKNOWN") Measure(entry.Slot.Id, "MATCH", "VERIFIED");
                else if (entry.CurrentReview?.Disposition != "VERIFIED") Review(entry.Slot.Id);
            }
        }

        private void CheckPartition(bool failed)
        {
            var snapshot = state.Snapshot();
            Assert.Equal(failed ? "FAIL" : "REVIEWED", snapshot.State);
            IqcSegmentV1[] Resolve(bool reject) => IqcPartitionV1.Resolve(new(0, snapshot.Digest, "FULL_SNAPSHOT",
                task.BaseSlots.Select(s => new IqcSegmentV1(s.MemberRange!.From, s.MemberRange.To,
                    reject && s.MemberId == "B" ? "REJECTED" : "ACCEPTED")).ToArray(), [], "核对分区", null), new([]), task, snapshot);
            Assert.Equal(task.BaseSlots.Length, Resolve(failed).Length);
            if (task.BaseSlots.Length == 2)
                Assert.Equal("IQC_PARTITION_UNPROVEN", Assert.Throws<OrderPriceCorrectionException>(() => Resolve(!failed)).Message);
        }
    }
}

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        private static readonly IqcSegmentV1[] P80 =
            [new("0","20","ACCEPTED"), new("40","90","ACCEPTED"), new("90","100","REJECTED")];

        private async Task<DecisionFixture> CycleSource(string? previous = null, params IInterceptor[] probes)
        {
            var database = previous == null ? await server.CreateIsolatedDatabaseAsync() :
                await server.CreateIsolatedDatabaseAsync(previous);
            var f = Assert.Single(await SubmitMeasuredBatch(database, "100", true,
                (h, owner) => new StockIqcResultSourceV1(h.Db, owner, ScopeFence(h)), 90, probes, currentMove: true));
            if (probes.OfType<AbortSecondLeg>().Any())
            {
                await CorrectReassessmentReading(f, "90", "MATCH");
                await IssueReassessmentPredecessor(f);
            }
            else await Decide(f, await Approve(f, await Freeze(f, split:
                [new("0","90","ACCEPTED"),new("90","100","REJECTED")])));
            await ApplyLeafVoid(f, 1, [new("0","20"),new("40","100")], [new("20","40")]);
            return f;
        }

        private static async Task<IqcReassessmentReceiptV1> ApprovedCycleList(DecisionFixture f)
        {
            var options = await f.Author.ReassessmentOptionsAsync(f.Task.Id, default);
            var frozen = await FreezeList(f, options);
            return await f.Reviewer.ApproveReassessmentAsync(Guid.NewGuid(), f.Task.Id, frozen.Etag,
                Approval(options, frozen), default);
        }

        private static Task<IqcTaskReceiptV1> Activate(DecisionFixture f, IqcReassessmentReceiptV1 approval,
            Guid operation, IqcInspectionOwnerV1? owner = null) =>
            (owner ?? f.Author).ActivateCycleAsync(operation, f.Task.Id, approval.Etag,
                new(approval.Revision, approval.ContentDigest), default);

        private static async Task<DecisionFixture> StartCycle(DecisionFixture f, Guid id)
        {
            var view = await f.Author.ReadAsync(id, default);
            await f.Author.AssignAsync(Guid.NewGuid(), id, view.Etag, new(view.Revision, f.Purchase.H.User, "重新分派"), default);
            view = await f.Author.ReadAsync(id, default);
            await f.Author.StartAsync(Guid.NewGuid(), id, view.Etag, new(view.Revision, "复核新范围"), default);
            var store = new IqcInspectionStoreV1(f.Purchase.H.Db, ScopeEnvironment);
            return f with { Task = IqcInspectionStoreV1.Decode<IqcFrozenTaskV1>((await store.TaskAsync(id, default))!) };
        }

        private static async Task<IqcTaskReceiptV1> SubmitCycle(DecisionFixture f)
        {
            var task = await f.Author.ReadAsync(f.Task.Id, default);
            return await f.Author.SubmitAsync(Guid.NewGuid(), task.Id, task.Etag, new(task.Snapshot.Digest), default);
        }

        private static async Task<byte[]> CycleOriginals(DecisionFixture f)
        {
            var view = await f.Author.DispositionAsync(f.Task.Id, default);
            var task = await f.Author.ReadAsync(f.Task.Id, default);
            var gr = await f.Author.DeliveryAsync(task.Id, view.LastDecision!.GrKey, default);
            var stock = await f.Author.DeliveryAsync(task.Id, view.LastDecision.StockKey, default);
            return IqcEvidenceV1.Encode(new { task, view, gr, stock });
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0914_P80_approved_selection_activates_one_complete_successor()
        {
            await using var f = await CycleSource();
            var old = await f.Author.DispositionAsync(f.Task.Id, default);
            var approval = await ApprovedCycleList(f);
            var saved = await CycleOriginals(f);
            var physical = await f.Purchase.Gr.ReadReceiptAsync(f.Task.Receipt, default);
            var counts = await RegistrationCounts(f.Purchase.H);
            var operation = Guid.NewGuid();
            var input = new IqcCycleInputV1(approval.Revision, approval.ContentDigest);
            Task<IqcCycleCheckV1> Check(string tag) =>
                f.Author.CheckCycleAsync(operation, f.Task.Id, tag, input, default);
            Assert.Equal("REJECTED_BEFORE_REGISTRATION", (await Check(approval.Etag.Replace(
                f.Task.Id.ToString("D"), Guid.NewGuid().ToString("D")))).State);
            Assert.Equal("NOT_REGISTERED", (await Check(approval.Etag)).State);
            f.Evidence.RevokedAction = "ACTIVATE_CYCLE";
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Activate(f, approval, operation));
            f.Evidence.RevokedAction = null;
            Assert.Equal(counts, await RegistrationCounts(f.Purchase.H));
            f.Commit.Armed = true;
            Assert.Equal("IQC_OUTCOME_UNKNOWN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                () => Activate(f, approval, operation))).Message);
            f.Commit.Aborts.Enqueue("40001");
            var receipt = await f.Author.QueryAsync(operation, default);
            Assert.Equal(1, f.Commit.Aborted);
            Assert.Equal(receipt, (await Check(approval.Etag)).Receipt);
            Assert.Equal(receipt, await Activate(f, approval, operation));
            Assert.Equal(409, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Activate(f,
                approval with { ContentDigest = new string('a', 64) }, operation))).Status);
            var next = await f.Author.ReadAsync(receipt.TaskId!.Value, default);
            Assert.NotEqual(f.Task.Id, next.Id);
            Assert.Equal("80", next.Quantity);
            Assert.Equal(80, next.Snapshot.VerifiedSlots);
            Assert.Equal(1, next.Snapshot.Revision);
            Assert.Equal(10, next.Snapshot.SlotEntries.Count(e => e.Head?.Evaluation == "FAIL"));
            Assert.Equal(counts.Directories, (await RegistrationCounts(f.Purchase.H)).Directories);
            var prior = (await f.Author.ReadAsync(f.Task.Id, default)).Snapshot;
            foreach (var entry in next.Snapshot.SlotEntries)
            {
                var source = prior.SlotEntries.Single(s => s.Slot.MemberId == entry.Slot.MemberId);
                Assert.Equal(source.Sample, entry.Sample);
                Assert.Equal(source.Head!.Original.ObservedAt, entry.Head!.Original.ObservedAt);
                Assert.Equal(source.Head.Reference, entry.Head.Reference);
                Assert.Equal(source.CurrentReview, entry.CurrentReview);
            }
            var current = await StartCycle(f, next.Id);
            await SubmitCycle(current);
            foreach (var wrong in new IqcSegmentV1[][]
            {
                [new("0","90","ACCEPTED"),P80[2]], [new("0","80","ACCEPTED")], [P80[0],P80[2]],
                [P80[0],P80[0],P80[1],P80[2]], [new("0","10","REJECTED"),new("10","20","ACCEPTED"),new("40","100","ACCEPTED")],
                [P80[0],new("40","100","ACCEPTED")]
            }) await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Freeze(current, split: wrong));
            Assert.Equal("NEW_SCOPE_REQUIRES_FULL_SNAPSHOT", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                () => Freeze(current, "DELTA", P80, next.PolicyContext.CanonicalRanges))).Message);
            f.Evidence.RequireFirstNew = true;
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Freeze(current, split: P80));
            f.Evidence.RequireFirstNew = false;
            var frozen = await Freeze(current, split: P80);
            Assert.Equal(1, frozen.Revision);
            var approved = await Approve(current, frozen);
            f.Evidence.RevokedAction = "DECIDE";
            Assert.Equal(403, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Decide(current, approved))).Status);
            f.Evidence.RevokedAction = null;
            var key = Guid.NewGuid();
            f.Commit.Aborts.Enqueue("40P01");
            f.Commit.Armed = true;
            Assert.Equal("IQC_OUTCOME_UNKNOWN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                () => Decide(current, approved, key))).Message);
            var result = await f.Reviewer.QueryAsync(key, default);
            Assert.Equal(result, await Decide(current, approved, key));
            var decision = (await f.Author.DispositionAsync(next.Id, default)).LastDecision!;
            Assert.Equal(old.LastDecision!.Reference, decision.Previous);
            Assert.Equal(2, decision.Sequence);
            Assert.Equal(old.LastDecision.Stream, decision.Stream);
            Assert.Equal(P80, decision.Partition);
            var proof = await f.Author.ScopeProofAsync(next.Id, decision.Reference.Id, default);
            Assert.Equal(old.LastDecision.ScopeProof.InspectionSourceRef, proof.InspectionSourceRef);
            Assert.Equal(IqcQualityNoticeV1.EffectiveScope(f.Task.Receipt, physical.ScopeTag,
                physical.Scope.Single(s => s.PartId == f.Task.Part), proof.DomainRef, proof.InspectionSourceRef.Version),
                proof.EffectiveScopeRef);
            var gr = await f.Author.DeliveryAsync(next.Id, decision.GrKey, default);
            var stock = await f.Author.DeliveryAsync(next.Id, decision.StockKey, default);
            using var first = JsonDocument.Parse(gr.Body);
            using var second = JsonDocument.Parse(stock.Body);
            var embedded = first.RootElement.GetProperty("decision");
            Assert.Equal("FULL_SNAPSHOT", embedded.GetProperty("stateForm").GetString());
            Assert.Equal(embedded.GetProperty("subjects").GetRawText(), second.RootElement.GetProperty("subjects").GetRawText());
            Assert.Equal(embedded.GetProperty("decisionRef").GetRawText(), second.RootElement.GetProperty("decisionRef").GetRawText());
            Assert.Equal(decision.SemanticDigest, second.RootElement.GetProperty("semanticDigest").GetString());
            Assert.Equal(IqcEvidenceV1.Encode(physical), IqcEvidenceV1.Encode(await f.Purchase.Gr.ReadReceiptAsync(f.Task.Receipt, default)));
            Assert.Equal(saved, await CycleOriginals(f));
            await ApplyLeafVoid(f, 2, [new("0","20"),new("45","100")], [new("20","40"),new("40","45")]);
            Assert.Equal("REOPEN", (await f.Author.DispositionAsync(next.Id, default)).State);
            Assert.Equal(saved, await CycleOriginals(f));
            Assert.Equal(stock.Body, (await f.Author.DeliveryAsync(next.Id, decision.StockKey, default)).Body);
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Freeze(current, split: P80));
            Assert.Equal("75", (await f.Author.ReassessmentOptionsAsync(next.Id, default)).Basis.Population.PopulationQuantity);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0914_D_only_requires_real_new_observation_and_independent_review()
        {
            var leaves = await SubmitMeasuredBatch(await server.CreateIsolatedDatabaseAsync(), "100", true,
                (h, owner) => new StockIqcResultSourceV1(h.Db, owner, ScopeFence(h)), null, [], "40", currentMove: true);
            await using var c = leaves.Single(f => f.Task.BaseSlots.Length == 40);
            var d = leaves.Single(f => f.Task.BaseSlots.Length == 60);
            await Decide(c, await Approve(c, await Freeze(c)));
            await Decide(d, await Approve(d, await Freeze(d, split:
                [new("0","59","ACCEPTED"),new("59","60","REJECTED")])));
            var other = await CycleOriginals(c);
            Assert.Equal(1, ResultHead(await d.Author.DispositionAsync(d.Task.Id, default)));
            await CorrectLeaf(d, "30", "60");
            d.Evidence.RequireFirstNew = true;
            var approval = await ApprovedCycleList(d);
            var basis = (await d.Author.ReadReassessmentAsync(d.Task.Id, approval.Revision, default)).Basis;
            Assert.Equal(4, basis.ResultRevision);
            Assert.Equal(2, ResultHead(basis));
            var activated = await Activate(d, approval, Guid.NewGuid());
            var id = activated.TaskId!.Value;
            var f = await StartCycle(d, id);
            Task<IqcTaskViewV1> ReadNew() => f.Author.ReadAsync(id, default);
            var view = await ReadNew();
            Assert.Equal(1, ResultHead(await f.Author.DispositionAsync(id, default)));
            Assert.Equal(1, view.Snapshot.Revision);
            var empty = Assert.Single(view.Snapshot.SlotEntries, s => s.Head == null);
            Assert.Null(empty.Sample);
            Assert.Equal(49, view.Snapshot.VerifiedSlots);
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => SubmitCycle(f));
            var doc = f.Professional.Document.Reference;
            var now = DateTimeOffset.UtcNow.AddSeconds(-1);
            await f.Author.SampleAsync(Guid.NewGuid(), id, view.Etag, new(empty.Slot.Id, now, doc, doc, null), default);
            view = await ReadNew();
            var sample = view.Snapshot.SlotEntries.Single(s => s.Slot.Id == empty.Slot.Id).Sample!;
            await f.Author.MeasureAsync(Guid.NewGuid(), id, view.Etag, new(empty.Slot.Id, sample.Id, 0, null, null,
                now, doc, doc, doc, [], "CATEGORICAL", "MATCH", null, null, null), default);
            view = await ReadNew();
            var measured = view.Snapshot.SlotEntries.Single(s => s.Slot.Id == empty.Slot.Id).Head!;
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => SubmitCycle(f));
            await f.Reviewer.ReviewAsync(Guid.NewGuid(), id, view.Etag,
                new(empty.Slot.Id, measured.Reference, "VERIFIED", "核对实测"), default);
            await SubmitCycle(f);
            var frozen = await Freeze(f, split:
                [new("0","20","ACCEPTED"),new("30","59","ACCEPTED"),new("59","60","REJECTED")]);
            Assert.Equal(1, ResultHead(frozen.Packet!));
            Assert.Equal(id, frozen.Packet!.TaskId);
            await Decide(f, await Approve(f, frozen));
            Assert.Equal(other, await CycleOriginals(c));
            var old = await d.Author.DispositionAsync(d.Task.Id, default);
            Assert.Equal(("REOPEN", 2L), (old.State, ResultHead(old)));
            Assert.Equal(1, ResultHead(await f.Author.DispositionAsync(id, default)));
        }

        private static long ResultHead<T>(T original)
        {
            using var body = JsonDocument.Parse(IqcEvidenceV1.Encode(original));
            Assert.True(body.RootElement.TryGetProperty("resultSetHead", out var head), "缺少按任务分域的业务结果头");
            return head.Deserialize<long>(IqcEvidenceV1.Json);
        }

        // 先到者已持有采购及检验根，等另一连接确实排在它之后才允许落下处置事件。
        private sealed class CycleRace : DbCommandInterceptor
        {
            internal int Contender;
            internal string WaitAt = "INSERT INTO cp6_wms_iqc_v1.dispositions";
            internal readonly TaskCompletionSource Held = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
                CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
            {
                if (Contender == 0 || !command.CommandText.Contains(WaitAt,
                    StringComparison.Ordinal)) return result;
                var pid = Contender;
                Contender = 0;
                Held.SetResult();
                await using var wait = command.Connection!.CreateCommand();
                wait.Transaction = command.Transaction;
                wait.CommandText = $"SELECT pg_backend_pid() = ANY(pg_blocking_pids({pid}))";
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                while (await wait.ExecuteScalarAsync(timeout.Token) is not true)
                    await Task.Delay(20, timeout.Token);
                return result;
            }
        }

        [CurrentPermissionPostgresFact]
        public Task Wp0914_R1_void_first_renews_75_without_an_intermediate_decision() => RaceCycle(true);

        [CurrentPermissionPostgresFact]
        public Task Wp0914_R1_decision_first_keeps_both_originals_and_wakes_uses() => RaceCycle(false);

        private async Task RaceCycle(bool voidFirst)
        {
            var barrier = new CycleRace();
            await using var f = await CycleSource(null, barrier);
            var saved = await CycleOriginals(f);
            var predecessor = (await f.Author.DispositionAsync(f.Task.Id, default)).LastDecision!;
            var approval = await ApprovedCycleList(f);
            var activation = await Activate(f, approval, Guid.NewGuid());
            var id = activation.TaskId!.Value;
            var current = await StartCycle(f, id);
            await SubmitCycle(current);
            var approved = await Approve(current, await Freeze(current, split: P80));
            var snapshot = (await f.Author.ReadAsync(id, default)).Snapshot;
            var p = f.Purchase;
            var db = p.H.Db;
            await using var peer = PeerContext(f);
            await peer.Database.OpenConnectionAsync();
            await db.Database.OpenConnectionAsync();
            var (_, _, gr) = Owners(p.H with { Db = peer }, peer, p.Catalog, p.Professional);
            var reviewer = ReassessmentPeer(f, peer, true);
            var tag = (await p.Gr.ReadReceiptAsync(f.Task.Receipt, default)).ScopeTag;
            var correction = IssueLeafVoid(f, 2, [new("0","20"),new("45","100")], [new("20","40"),new("40","45")]);
            Task Correct(GoodsReceiptProviderV1 writer) =>
                writer.ApplyVoidAsync(Guid.NewGuid(), f.Task.Receipt, tag, new(correction), default);
            var send = Guid.NewGuid();
            barrier.Contender = ((NpgsqlConnection)peer.Database.GetDbConnection()).ProcessID;
            Assert.NotEqual(((NpgsqlConnection)db.Database.GetDbConnection()).ProcessID, barrier.Contender);
            var first = voidFirst ? Correct(p.Gr) : Decide(current, approved, send);
            await barrier.Held.Task.WaitAsync(TimeSpan.FromSeconds(30));
            var second = voidFirst
                ? Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Decide(current with { Reviewer = reviewer }, approved, send))
                : Correct(gr);
            await Task.WhenAll(first, second);
            var reopened = await f.Author.DispositionAsync(id, default);
            Assert.Equal("REOPEN", reopened.State);
            Assert.Equal(saved, await CycleOriginals(f));
            Assert.Equal(snapshot.Digest, (await f.Author.ReadAsync(id, default)).Snapshot.Digest);
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Decide(current, approved));
            Task<int> Legs(Guid task) => db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_wms_iqc_v1.deliveries WHERE task_id={task}
                """).SingleAsync();
            if (!voidFirst)
            {
                Assert.Equal(1, reopened.Impacts);
                Assert.Equal(2, reopened.LastDecision!.Sequence);
                Assert.Equal(2, await Legs(id));
                Assert.Equal(id, (await f.Reviewer.QueryAsync(send, default)).TaskId);
                Assert.Equal(reopened.LastDecision.GrKey, (await f.Author.DeliveryAsync(id, reopened.LastDecision.GrKey, default)).Key);
                Assert.Equal(reopened.LastDecision.StockKey, (await f.Author.DeliveryAsync(id, reopened.LastDecision.StockKey, default)).Key);
                return;
            }

            Assert.Null(reopened.LastDecision);
            Assert.Equal(0, await Legs(id));
            Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                f.Reviewer.QueryAsync(send, default))).Status);
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Activate(f, approval, Guid.NewGuid()));
            var nextApproval = await ApprovedCycleList(current);
            var basis = (await f.Author.ReadReassessmentAsync(id, nextApproval.Revision, default)).Basis;
            Assert.Equal((id, 3L, 2L), (basis.TaskId, basis.ResultRevision, ResultHead(basis)));
            Assert.Equal((f.Task.Id, 4L, 2L), (basis.IssuedTask!.TaskId, basis.IssuedTask.ResultRevision, basis.IssuedTask.ResultSetHead));
            Assert.Equal(snapshot.Digest, basis.Snapshot.Digest);
            var next = await Activate(current, nextApproval, Guid.NewGuid());
            Assert.Equal(next.TaskId, (await Activate(current, nextApproval, Guid.NewGuid())).TaskId);
            var third = await StartCycle(current, next.TaskId!.Value);
            Assert.Equal(3, third.Task.Cycle!.Number);
            Assert.Equal("75", third.Task.Quantity);
            Assert.Equal(predecessor.Reference, third.Task.Cycle.Previous.Reference);
            Assert.Equal(10, third.Task.Cycle.Reuse.Count(s => s.Head!.Evaluation == "FAIL"));
            await SubmitCycle(third);
            IqcSegmentV1[] p75 = [P80[0], new("45","90","ACCEPTED"), P80[2]];
            var ready = await Approve(third, await Freeze(third, split: p75));
            await Decide(third, ready);
            var issued = (await f.Author.DispositionAsync(third.Task.Id, default)).LastDecision!;
            Assert.Equal(predecessor.Reference, issued.Previous);
            Assert.Equal((predecessor.Stream, 2L), (issued.Stream, issued.Sequence));
            Assert.Equal(p75, issued.Partition);
            Assert.Equal("FULL_SNAPSHOT", ready.Packet!.Kind);
            Assert.Equal(2, await Legs(third.Task.Id));
            Assert.Equal(0, await Legs(id));
            Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                f.Author.DeliveryAsync(id, issued.StockKey, default))).Status);
            Assert.Equal(saved, await CycleOriginals(f));
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0914_R1_other_leaf_void_preserves_approved_D_and_its_scope()
        {
            var leaves = await SubmitMeasuredBatch(await server.CreateIsolatedDatabaseAsync(), "100", true,
                (h, owner) => new StockIqcResultSourceV1(h.Db, owner, ScopeFence(h)), null, [], "40", currentMove: true);
            await using var c = leaves.Single(f => f.Task.BaseSlots.Length == 40);
            var d = leaves.Single(f => f.Task.BaseSlots.Length == 60);
            await Decide(c, await Approve(c, await Freeze(c)));
            await Decide(d, await Approve(d, await Freeze(d, split:
                [new("0","59","ACCEPTED"),new("59","60","REJECTED")])));
            await ApplyLeafVoid(d, 1, [new("0","20"),new("30","60")], [new("20","30")]);
            var list = await ApprovedCycleList(d);
            var f = await StartCycle(d, (await Activate(d, list, Guid.NewGuid())).TaskId!.Value);
            await SubmitCycle(f);
            var packet = await Approve(f, await Freeze(f, split:
                [new("0","20","ACCEPTED"),new("30","59","ACCEPTED"),new("59","60","REJECTED")]));
            await ApplyLeafVoid(c, 2, [new("0","20"),new("30","40")], [new("20","30")]);
            var other = await CycleOriginals(c);
            await Decide(f, packet);
            var decision = (await f.Author.DispositionAsync(f.Task.Id, default)).LastDecision!;
            Assert.Equal(2, decision.Sequence);
            Assert.Equal(f.Task.Cycle!.Previous.Reference, decision.Previous);
            Assert.Equal(f.Task.Cycle.Range.ScopeTag, packet.Packet!.ScopeTag);
            Assert.Equal(other, await CycleOriginals(c));
            Assert.Equal("REOPEN", (await c.Author.DispositionAsync(c.Task.Id, default)).State);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0914_R1_shared_sample_for_mixed_characteristics()
        {
            await using var f = await CycleSource();
            var receipt = await Activate(f, await ApprovedCycleList(f), Guid.NewGuid());
            var current = await StartCycle(f, receipt.TaskId!.Value);
            var task = current.Task;
            var entry = task.Cycle!.Reuse[0];
            var slot = entry.Slot with { Id = Guid.NewGuid(), RequirementId = "SECOND" };
            var rule = task.Program.Requirements.Single() with { RequirementId = slot.RequirementId };
            var pair = task with { BaseSlots = [entry.Slot, slot], Cycle = task.Cycle with { Reuse = [entry] },
                Program = task.Program with { Requirements = [..task.Program.Requirements, rule] } };
            var state = new IqcObservationStateV1(pair, []);
            var pending = state.Slot(slot.Id);
            var sample = entry.Sample!;
            Assert.Equal(sample, pending.Sample);
            Assert.Null(pending.Head);
            Assert.Equal("IQC_SAMPLE_ALREADY_TAKEN", Assert.Throws<OrderPriceCorrectionException>(() =>
                state.TakeSample(pending, new(slot.Id, sample.TakenAt.AddSeconds(1), sample.Scan, sample.Location, null),
                    sample.Collector)).Message);
            var h = f.Purchase.H;
            await using var tx = await h.Db.Database.BeginTransactionAsync();
            var doc = f.Professional.Document.Reference;
            var cut = new IqcProfessionalCutV1(h.Tenant, ScopeEnvironment, h.User, tx, doc.Digest,
                doc, null, null, true, null, null);
            state = state.Append(state.Measure(pending, entry.Head!.Original with { SlotId = slot.Id,
                ObservedAt = DateTimeOffset.UtcNow }, h.User, cut));
            var review = f.Professional.First;
            state = state.Append(state.Review(state.Slot(slot.Id), new(slot.Id, state.Slot(slot.Id).Head!.Reference,
                "VERIFIED", "复核另一特性"), review, cut with { Actor = review }));
            var snapshot = state.Snapshot();
            Assert.Equal(2, snapshot.VerifiedSlots);
            Assert.Equal(sample.Id, Assert.Single(snapshot.SlotEntries.Select(e => e.Head!.Original.SampleId).Distinct()));
            Assert.Equal(entry.Head.Reference, state.Slot(entry.Slot.Id).Head!.Reference);
            await tx.RollbackAsync();
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0914_R1_void_before_sampling_keeps_pending_slots_and_last_real_decision()
        {
            await using var f = await CycleSource();
            var predecessor = (await f.Author.DispositionAsync(f.Task.Id, default)).LastDecision!;
            f.Evidence.RequireFirstNew = true;
            var id = (await Activate(f, await ApprovedCycleList(f), Guid.NewGuid())).TaskId!.Value;
            var task = IqcInspectionStoreV1.Decode<IqcFrozenTaskV1>(
                (await new IqcInspectionStoreV1(f.Purchase.H.Db, ScopeEnvironment).TaskAsync(id, default))!);
            var second = f with { Task = task };
            var before = await f.Author.ReadAsync(id, default);
            Assert.Equal("CREATED", before.ExecutionState);
            var pending = Assert.Single(before.Snapshot.SlotEntries, s => s.Head == null);
            await ApplyLeafVoid(f, 2, [new("0","20"),new("45","100")], [new("20","40"),new("40","45")]);
            f.Evidence.RequireFirstNew = false;
            var list = await ApprovedCycleList(second);
            var third = await StartCycle(second, (await Activate(second, list, Guid.NewGuid())).TaskId!.Value);
            var current = await f.Author.ReadAsync(third.Task.Id, default);
            Assert.Equal("75", current.Quantity);
            Assert.Equal(predecessor.Reference, third.Task.Cycle!.Previous.Reference);
            var fresh = Assert.Single(current.Snapshot.SlotEntries, s => s.Head == null);
            Assert.Equal(pending.Slot.MemberId, fresh.Slot.MemberId);
            Assert.Null(fresh.Sample);
            Assert.Equal(10, current.Snapshot.SlotEntries.Count(s => s.Head?.Evaluation == "FAIL"));
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => SubmitCycle(third));
            Assert.Equal(before.Snapshot.Digest, (await f.Author.ReadAsync(id, default)).Snapshot.Digest);
            var doc = f.Professional.Document.Reference;
            var at = DateTimeOffset.UtcNow.AddSeconds(-1);
            await f.Author.SampleAsync(Guid.NewGuid(), current.Id, current.Etag, new(fresh.Slot.Id, at, doc, doc, null), default);
            current = await f.Author.ReadAsync(current.Id, default);
            var sample = current.Snapshot.SlotEntries.Single(s => s.Slot.Id == fresh.Slot.Id).Sample!;
            await f.Author.MeasureAsync(Guid.NewGuid(), current.Id, current.Etag, new(fresh.Slot.Id, sample.Id, 0, null,
                null, at, doc, doc, doc, [], "CATEGORICAL", "MATCH", null, null, null), default);
            await ApplyLeafVoid(f, 3, [new("0","20"),new("50","100")], [new("20","45"),new("45","50")]);
            var again = await f.Author.ReassessmentOptionsAsync(current.Id, default);
            var excluded = Assert.Single(again.Lines.Old, l => l.OldSlot == fresh.Slot.Id);
            Assert.Equal(("EXCLUDE", "NOT_VERIFIED"), (excluded.Action, excluded.Reason));
            Assert.Null(excluded.Review);
            Assert.Null(Assert.Single(again.Lines.New, l => l.Action == "NEW_MEASUREMENT").OldSlot);
            Assert.Equal(predecessor.Reference, again.Basis.PreviousDecision.Reference);
        }

        private static IqcSlotEntryV1 BasisSlot(IqcTaskViewV1 view, string from) =>
            Assert.Single(view.Snapshot.SlotEntries, e => e.Slot.EpisodeId == null && e.Slot.MemberRange!.From == from);

        private static async Task ReviewReading(DecisionFixture f, string from, string result = "VERIFIED",
            bool self = false)
        {
            var view = await f.Author.ReadAsync(f.Task.Id, default);
            var entry = BasisSlot(view, from);
            await (self ? f.Author : f.Reviewer).ReviewAsync(Guid.NewGuid(), view.Id, view.Etag,
                new(entry.Slot.Id, entry.Head!.Reference, result, "核对原始测量"), default);
        }

        private static async Task AmendReadings(DecisionFixture f, params string[] starts)
        {
            var view = await f.Author.ReadAsync(f.Task.Id, default);
            await f.Author.MeasureBatchAsync(Guid.NewGuid(), view.Id, view.Etag, new(starts.Select(from =>
            {
                var entry = BasisSlot(view, from);
                var head = entry.Head!;
                return head.Original with { SlotId = entry.Slot.Id, ExpectedSlotRevision = entry.HeadRevision,
                    Previous = head.Reference, MeasurementId = head.Reference.Id, Value = "MATCH", Reason = "核对原记录后更正" };
            }).ToArray()), default);
        }

        private static async Task IssueAfterInterruption(DecisionFixture second, DecisionFixture third,
            IqcObservationSnapshotV1 original, IqcSegmentV1[] segments, int quantity = 75)
        {
            var owner = third.Author;
            var id = third.Task.Id;
            await SubmitCycle(third);
            var ready = await Approve(third, await Freeze(third, split: segments));
            Assert.Equal("FULL_SNAPSHOT", ready.Packet!.Kind);
            var send = Guid.NewGuid();
            var receipt = await Decide(third, ready, send);
            Assert.Equal(receipt, await Decide(third, ready, send));
            var issued = (await owner.DispositionAsync(id, default)).LastDecision!;
            var first = second.Task.Cycle!.Previous;
            Assert.Equal((first.Reference, first.Stream, 2L), (issued.Previous, issued.Stream, issued.Sequence));
            Assert.Equal(segments, issued.Partition);
            Assert.Equal((decimal)quantity, issued.Partition.Sum(s => decimal.Parse(s.To) - decimal.Parse(s.From)));
            Assert.Equal(quantity.ToString(), third.Task.Quantity);
            Assert.Null((await owner.DispositionAsync(second.Task.Id, default)).LastDecision);
            Assert.Equal(IqcEvidenceV1.Encode(original),
                IqcEvidenceV1.Encode((await owner.ReadAsync(second.Task.Id, default)).Snapshot));
            var db = third.Purchase.H.Db;
            Assert.Equal(1, await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_wms_iqc_v1.dispositions
                WHERE task_id={id} AND state='DECIDED'
                """).SingleAsync());
            Assert.Equal(2, await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_wms_iqc_v1.deliveries WHERE task_id={id}
                """).SingleAsync());
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0914_R2_interrupted_failures_resume_review_and_keep_every_revision()
        {
            await using var f = await CycleSource();
            // 一次建样。依次为未核、退回、退回后改测未核、未核后改测已核、退回后改测已核。
            string[] starts = ["0", "1", "2", "3", "4"];
            f.Evidence.RequireNewFrom = starts;
            var second = await StartCycle(f, (await Activate(f, await ApprovedCycleList(f), Guid.NewGuid())).TaskId!.Value);
            var id = second.Task.Id;
            Task<IqcTaskViewV1> Read() => f.Author.ReadAsync(id, default);
            var doc = f.Professional.Document.Reference;
            var at = DateTimeOffset.UtcNow.AddSeconds(-1);
            foreach (var from in starts)
            {
                var view = await Read();
                var slot = BasisSlot(view, from);
                Assert.Null(slot.Head);
                await f.Author.SampleAsync(Guid.NewGuid(), id, view.Etag, new(slot.Slot.Id, at, doc, doc, null), default);
            }
            var sampled = await Read();
            await f.Author.MeasureBatchAsync(Guid.NewGuid(), id, sampled.Etag, new(starts.Select(from =>
            {
                var slot = BasisSlot(sampled, from);
                return new IqcMeasurementInputV1(slot.Slot.Id, slot.Sample!.Id, 0, null, null, at, doc, doc, doc, [],
                    "CATEGORICAL", "MISMATCH", null, null, null);
            }).ToArray()), default);
            foreach (var from in new[] { "1", "2", "4" }) await ReviewReading(second, from, "RETURN");
            await AmendReadings(second, "2", "3", "4");
            await ReviewReading(second, "3");
            await ReviewReading(second, "4");
            var original = await Read();
            await ApplyLeafVoid(f, 2, [new("0","20"),new("45","100")], [new("20","40"),new("40","45")]);
            Assert.Equal("IQC_CYCLE_CHANGED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                ReviewReading(second, "0"))).Message);
            f.Evidence.RequireNewFrom = [];
            var list = await ApprovedCycleList(second);
            var version = await f.Author.ReadReassessmentAsync(id, list.Revision, default);
            var lines = version.Input.Lines;
            Assert.Equal(3, lines.New.Count(n => n.Action == "CARRY_PENDING"));
            Assert.False(lines.Matches(lines with { New = lines.New.Select(n => n.Action == "CARRY_PENDING"
                ? n with { Action = "REUSE" } : n).ToArray() }));
            var third = await StartCycle(second, (await Activate(second, list, Guid.NewGuid())).TaskId!.Value);
            var current = await f.Author.ReadAsync(third.Task.Id, default);
            Assert.Equal(72, current.Snapshot.VerifiedSlots);
            Assert.Equal("IQC_CYCLE_CHANGED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                f.Author.ReassessmentOptionsAsync(id, default))).Message);
            foreach (var from in starts)
            {
                var old = BasisSlot(original, from);
                var entry = BasisSlot(current, from);
                Assert.Equal(IqcEvidenceV1.Encode(old with { Slot = entry.Slot }), IqcEvidenceV1.Encode(entry));
                var line = Assert.Single(lines.Old, l => l.OldSlot == old.Slot.Id);
                var action = from is "3" or "4" ? "REUSE" : "CARRY_PENDING";
                Assert.Equal((action, entry.Slot.Id), (line.Action, line.NewSlot!.Value));
                Assert.Equal(action, Assert.Single(lines.New, n => n.OldSlot == old.Slot.Id).Action);
                Assert.Equal(old.CurrentReview?.Id, line.Review);
                Assert.Equal(action == "REUSE" ? "FAIL" : null, line.ReuseEvaluation);
                Assert.Equal("IQC_FAILED_OBSERVATION_REQUIRED", Assert.Throws<OrderPriceCorrectionException>(() =>
                    IqcInspectionOwnerV1.ReassessmentLines(second.Task, version.Basis with { RequireNew = [entry.Slot.Id] })).Message);
                if (old.History.Length == 1) continue;
                var failure = Assert.Single(line.PriorFailures!);
                Assert.Equal(old.History[0].Reference, failure.Measurement);
                using var encoded = JsonDocument.Parse(IqcEvidenceV1.Encode(failure));
                Assert.Equal(from == "3" ? "UNREVIEWED" : "RETURN",
                    encoded.RootElement.GetProperty("reviewDisposition").GetString());
                Assert.Equal(old.Reviews.FirstOrDefault(r => r.Measurement == failure.Measurement)?.Id,
                    encoded.RootElement.GetProperty("review").Deserialize<Guid?>());
            }
            IqcSegmentV1[] expected = [new("0","5","REJECTED"), new("5","20","ACCEPTED"), new("45","90","ACCEPTED"), P80[2]];
            Assert.Equal("IQC_RESULT_INCOMPLETE", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => SubmitCycle(third))).Message);
            Assert.Equal("IQC_OBSERVATION_SET_CHANGED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                Freeze(third, split: expected))).Message);
            var unsent = await f.Reviewer.DispositionAsync(third.Task.Id, default);
            Assert.Null(unsent.Packet);
            Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                f.Reviewer.DecideAsync(Guid.NewGuid(), third.Task.Id, unsent.Etag,
                    new(unsent.Revision, Guid.NewGuid(), current.Snapshot.Digest, "FULL_SNAPSHOT"), default))).Status);
            Assert.Equal("SEGREGATION_VIOLATION", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                ReviewReading(third, "0", self: true))).Message);
            await ReviewReading(third, "0");
            await AmendReadings(third, "1");
            await ReviewReading(third, "1");
            await ReviewReading(third, "2");
            var verified = await f.Author.ReadAsync(third.Task.Id, default);
            Assert.Equal(75, verified.Snapshot.VerifiedSlots);
            foreach (var from in starts)
            {
                var entry = BasisSlot(verified, from);
                Assert.Equal("VERIFIED", entry.CurrentReview!.Disposition);
                Assert.Equal(BasisSlot(original, from).History[0].Reference, entry.History[0].Reference);
                Assert.Equal("FAIL", entry.History[0].Evaluation);
            }
            Assert.Equal(BasisSlot(verified, "1").Slot.Id, BasisSlot(verified, "1").Head!.SlotId);
            // 从同一已提交快照分支推演再次中断。带入后直接复核和改测后复核的两种槽都能另建复测组。
            var h = f.Purchase.H;
            await using (var tx = await h.Db.Database.BeginTransactionAsync())
            {
                var state = await new IqcInspectionStoreV1(h.Db, ScopeEnvironment).Read(third.Task, default);
                var reviewer = f.Professional.First;
                var cut = new IqcProfessionalCutV1(h.Tenant, ScopeEnvironment, reviewer, tx, doc.Digest,
                    doc, h.User, reviewer, true, null, null);
                foreach (var from in new[] { "0", "1" })
                {
                    var slot = BasisSlot(verified, from).Slot.Id;
                    state = state.Append(state.CreateEpisode(new(slot, state.Snapshot().Digest, doc),
                        state.Slot(slot), reviewer, cut));
                }
                var again = IqcInspectionOwnerV1.ReassessmentLines(third.Task, version.Basis with
                {
                    TaskId = third.Task.Id, Snapshot = state.Snapshot(),
                    Slots = third.Task.BaseSlots.Select(s => s with { Id = Guid.NewGuid() }).ToArray()
                });
                Assert.Equal(2, again.ExcludedRetests!.Length);
                Assert.Equal(15, again.Old.Count(l => l.ReuseEvaluation == "FAIL"));
                await tx.RollbackAsync();
            }
            await IssueAfterInterruption(second, third, original.Snapshot, expected);
            // 已经签发的 T3 再次作废。未核、退回后改测的失败不能卡住 T4，也不能被抹掉。
            await ApplyLeafVoid(f, 3, [new("0","20"),new("46","100")], [new("20","45"),new("45","46")]);
            var renewed = await ApprovedCycleList(third);
            var signed = await f.Author.ReadReassessmentAsync(third.Task.Id, renewed.Revision, default);
            Assert.Null(signed.Basis.IssuedTask);
            var fourth = await Activate(third, renewed, Guid.NewGuid());
            var latest = await f.Author.ReadAsync(fourth.TaskId!.Value, default);
            foreach (var from in new[] { "1", "2", "3", "4" })
            {
                var old = BasisSlot(verified, from);
                var row = Assert.Single(signed.Input.Lines.Old, l => l.OldSlot == old.Slot.Id);
                var prior = Assert.Single(row.PriorFailures!);
                Assert.Equal(("FAIL", old.History[0].Reference, from == "3" ? "UNREVIEWED" : "RETURN"),
                    (row.ReuseEvaluation, prior.Measurement, prior.ReviewDisposition));
                Assert.Equal(old.Reviews.LastOrDefault(r => r.Measurement == prior.Measurement)?.Id, prior.Review);
                Assert.Equal(prior.Measurement, BasisSlot(latest, from).History[0].Reference);
            }
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0914_R2_interrupted_retests_keep_references_and_exclude_void_members()
        {
            await using var f = await CycleSource();
            var second = await StartCycle(f, (await Activate(f, await ApprovedCycleList(f), Guid.NewGuid())).TaskId!.Value);
            var id = second.Task.Id;
            Task<IqcTaskViewV1> Read() => f.Author.ReadAsync(id, default);
            var doc = f.Professional.Document.Reference;
            // 0 和 96 分别在基础合格、不合格时复测失败。93、98 裁决后再改测，一件作废，一件保留。
            foreach (var from in new[] { "90", "96", "97", "91", "92", "0", "93", "98" })
            {
                var view = await Read();
                var slot = BasisSlot(view, from);
                Assert.NotEqual(slot.Slot.Id, slot.Head!.SlotId);
                await f.Reviewer.ActivateEpisodeAsync(Guid.NewGuid(), id, view.Etag,
                    new(slot.Slot.Id, view.Snapshot.Digest, doc), default);
                if (from is "90" or "91") continue;
                view = await Read();
                var episode = Assert.Single(view.Snapshot.Episodes, e => e.BaseSlotId == slot.Slot.Id);
                await f.Author.MeasureBatchAsync(Guid.NewGuid(), id, view.Etag,
                    new(episode.SlotIds.Select((s, i) => slot.Head.Original with { SlotId = s,
                        Value = i == 0 && from is "0" or "96" ? "MISMATCH" : "MATCH" }).ToArray()), default);
                if (from is "96" or "0") continue;
                foreach (var child in episode.SlotIds)
                {
                    view = await Read();
                    var head = view.Snapshot.SlotEntries.Single(s => s.Slot.Id == child).Head!;
                    await f.Reviewer.ReviewAsync(Guid.NewGuid(), id, view.Etag, new(child, head.Reference, "VERIFIED", "核实复测"), default);
                }
                if (from is not ("92" or "93" or "98")) continue;
                view = await Read();
                await f.Reviewer.RuleEpisodeAsync(Guid.NewGuid(), id, view.Etag, new(episode.Id, view.Snapshot.Digest, doc, null), default);
                if (from == "92") continue;
                view = await Read();
                var adjusted = view.Snapshot.SlotEntries.Single(e => e.Slot.Id == episode.SlotIds[0]).Head!;
                await f.Author.MeasureAsync(Guid.NewGuid(), id, view.Etag, adjusted.Original with
                {
                    ExpectedSlotRevision = adjusted.Revision, Previous = adjusted.Reference,
                    MeasurementId = adjusted.Reference.Id, Value = "MISMATCH", Reason = "裁决后核对原始记录"
                }, default);
            }
            var original = await Read();
            await ApplyLeafVoid(f, 2, [new("0","20"),new("40","91"),new("96","100")], [new("20","40"),new("91","96")]);
            var list = await ApprovedCycleList(second);
            var version = await f.Author.ReadReassessmentAsync(id, list.Revision, default);
            Assert.Equal(IqcEvidenceV1.Encode(original.Snapshot), IqcEvidenceV1.Encode(version.Basis.Snapshot));
            using var input = JsonDocument.Parse(IqcEvidenceV1.Encode(version.Input.Lines));
            var excluded = input.RootElement.GetProperty("excludedRetests").EnumerateArray().ToArray();
            Assert.Equal(8, excluded.Length);
            foreach (var episode in original.Snapshot.Episodes)
            {
                var excludedGroup = Assert.Single(excluded, row => row.GetProperty("episodeId").GetGuid() == episode.Id);
                Assert.Equal(episode.SlotIds, excludedGroup.GetProperty("slotIds").Deserialize<Guid[]>());
                var from = original.Snapshot.SlotEntries.Single(s => s.Slot.Id == episode.BaseSlotId).Slot.MemberRange!.From;
                Assert.Equal(from is "91" or "92" or "93" ? "VOID" : "INCOMPLETE_RETEST", excludedGroup.GetProperty("reason").GetString());
                if (from is "93" or "98")
                    Assert.Equal(Assert.Single(original.Snapshot.Rulings, r => r.EpisodeId == episode.Id).Approval,
                        Assert.Single(excludedGroup.GetProperty("rulingApprovals").Deserialize<EngineeringSourceRefV1[]>(IqcEvidenceV1.Json)!));
            }
            var parent = BasisSlot(original, "90");
            var wrong = parent.Head! with { SlotId = Guid.NewGuid() };
            var broken = original.Snapshot with { SlotEntries = original.Snapshot.SlotEntries.Select(e =>
                e.Slot.Id == parent.Slot.Id ? e with { Head = wrong, History = [wrong] } : e).ToArray() };
            Assert.Equal("IQC_RETEST_INCOMPLETE", Assert.Throws<OrderPriceCorrectionException>(() =>
                IqcInspectionOwnerV1.ReassessmentLines(second.Task, version.Basis with { Snapshot = broken })).Message);
            Assert.Equal("IQC_RETEST_REUSE_UNSUPPORTED", Assert.Throws<OrderPriceCorrectionException>(() =>
                IqcInspectionOwnerV1.ReassessmentLines(second.Task, version.Basis with { Context = second.Task.Context })).Message);
            foreach (var entry in original.Snapshot.SlotEntries.Where(e => e.Slot.EpisodeId != null && e.Head != null))
            {
                var line = Assert.Single(version.Input.Lines.Old, l => l.OldSlot == entry.Slot.Id);
                Assert.Equal(("EXCLUDE", entry.Head!.Reference, entry.CurrentReview?.Id), (line.Action, line.Measurement, line.Review));
                Assert.Equal(entry.Slot.MemberRange!.From is "92" or "93" ? "VOID" : "INCOMPLETE_RETEST", line.Reason);
            }
            var third = await StartCycle(second, (await Activate(second, list, Guid.NewGuid())).TaskId!.Value);
            var next = await f.Author.ReadAsync(third.Task.Id, default);
            Assert.Empty(next.Snapshot.Episodes);
            Assert.Empty(next.Snapshot.Rulings);
            Assert.Equal(75, next.Snapshot.VerifiedSlots);
            Assert.Equal(5, next.Snapshot.SlotEntries.Count(s => s.Head!.Evaluation == "FAIL"));
            // 连续第二次真实中断，T3 未提交观察。核对 T2 的失败引用在 T3、T4 两次清单和任务查回中不变。
            await ApplyLeafVoid(f, 3, [new("0","20"),new("41","91"),new("96","100")],
                [new("20","40"),new("40","41"),new("91","96")]);
            var again = await ApprovedCycleList(third);
            var repeated = await f.Author.ReadReassessmentAsync(third.Task.Id, again.Revision, default);
            var fourth = await StartCycle(third, (await Activate(third, again, Guid.NewGuid())).TaskId!.Value);
            var latest = await f.Author.ReadAsync(fourth.Task.Id, default);
            Assert.Equal(4, fourth.Task.Cycle!.Number);
            Assert.Equal(f.Task.Id, repeated.Basis.IssuedTask!.TaskId);
            foreach (var from in new[] { "0", "96", "98" })
            {
                var child = Assert.Single(original.Snapshot.SlotEntries, e => e.Slot.EpisodeId != null &&
                    e.Slot.MemberRange!.From == from && e.Head?.Evaluation == "FAIL");
                var old = version.Input.Lines.Old.Single(l => l.OldSlot == BasisSlot(original, from).Slot.Id);
                var carried = repeated.Input.Lines.Old.Single(l => l.OldSlot == BasisSlot(next, from).Slot.Id);
                Assert.Equal(("FAIL", "FAIL"), (old.ReuseEvaluation, carried.ReuseEvaluation));
                foreach (var row in new object[] { old, BasisSlot(next, from), carried, BasisSlot(latest, from) })
                {
                    var failure = Assert.Single(JsonSerializer.SerializeToElement(row, IqcEvidenceV1.Json)
                        .GetProperty("retestFailures").EnumerateArray());
                    Assert.Equal(id, failure.GetProperty("taskId").GetGuid());
                    Assert.Equal(child.Slot.EpisodeId, failure.GetProperty("episodeId").GetGuid());
                    Assert.Equal(child.Slot.Id, failure.GetProperty("slotId").GetGuid());
                    Assert.Equal(child.Head!.Reference, failure.GetProperty("measurement").Deserialize<EngineeringSourceRefV1>(IqcEvidenceV1.Json));
                    Assert.Equal("UNREVIEWED", failure.GetProperty("reviewDisposition").GetString());
                    Assert.Equal(JsonValueKind.Null, failure.GetProperty("review").ValueKind);
                }
            }
            Assert.Equal(IqcEvidenceV1.Encode(original.Snapshot), IqcEvidenceV1.Encode((await Read()).Snapshot));
            Assert.Null((await f.Author.DispositionAsync(id, default)).LastDecision);
            await IssueAfterInterruption(third, fourth, next.Snapshot,
                [new("0","1","REJECTED"), new("1","20","ACCEPTED"), new("41","90","ACCEPTED"),
                 new("90","91","REJECTED"), new("96","100","REJECTED")], 74);
        }

        // 不改历史行。仅在前驱的处置查询中模拟多一次业务重开，保持事件总数、末次重开和双包不变。
        private sealed class CycleDrift : DbCommandInterceptor
        {
            internal IqcDispositionEventV1? EarlierReopen;
            internal IqcReassessmentVersionV1? SelfApproval;
            internal int Hits;

            public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
                CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
            {
                var sql = command.CommandText;
                if (EarlierReopen is { } head && sql.Contains("FROM cp6_wms_iqc_v1.dispositions", StringComparison.Ordinal) &&
                    sql.Contains("SELECT body AS", StringComparison.Ordinal) &&
                    command.Parameters.Cast<DbParameter>().Any(p => Equals(p.Value, head.TaskId)))
                {
                    Hits++;
                    command.Parameters.Add(new NpgsqlParameter("changedBody", IqcEvidenceV1.Encode(head)));
                    command.Parameters.Add(new NpgsqlParameter("changedDigest", IqcEvidenceV1.Digest(head)));
                    command.CommandText = sql.Replace("SELECT body AS", "SELECT CASE WHEN revision=1 THEN @changedBody ELSE body END AS",
                        StringComparison.Ordinal).Replace(",digest AS", ",CASE WHEN revision=1 THEN @changedDigest ELSE digest END AS",
                        StringComparison.Ordinal);
                }
                if (SelfApproval is { } version && command.Transaction?.IsolationLevel == System.Data.IsolationLevel.ReadCommitted &&
                    sql.Contains("FROM cp6_wms_iqc_v1.reassessments", StringComparison.Ordinal) &&
                    sql.Contains("ORDER BY revision DESC LIMIT 1", StringComparison.Ordinal))
                {
                    SelfApproval = null;
                    Hits++;
                    var prior = version.Receipt;
                    var staged = version with
                    {
                        Input = version.Input with { ExpectedRevision = prior.Revision },
                        PreviousTag = prior.Etag,
                        Receipt = prior with { Revision = prior.Revision + 1, RequestKey = Guid.NewGuid(),
                            Etag = IqcReassessmentStoreV1.Tag(prior.TaskId, prior.Revision + 1, prior.ContentDigest) }
                    };
                    await using var insert = command.Connection!.CreateCommand();
                    insert.Transaction = command.Transaction;
                    insert.CommandText = """
                        INSERT INTO cp6_wms_iqc_v1.reassessments
                          (tenant_id,environment_id,task_id,revision,scope_version,actor_id,operation_id,author_id,state,body,digest)
                        SELECT tenant_id,environment_id,task_id,revision+1,scope_version,actor_id,@operation,author_id,state,@body,@digest
                        FROM cp6_wms_iqc_v1.reassessments
                        WHERE task_id=@task AND revision=@revision AND state='APPROVED'
                        """;
                    insert.Parameters.Add(new NpgsqlParameter("operation", staged.Receipt.RequestKey));
                    insert.Parameters.Add(new NpgsqlParameter("body", IqcEvidenceV1.Encode(staged)));
                    insert.Parameters.Add(new NpgsqlParameter("digest", IqcEvidenceV1.Digest(staged)));
                    insert.Parameters.Add(new NpgsqlParameter("task", prior.TaskId));
                    insert.Parameters.Add(new NpgsqlParameter("revision", prior.Revision));
                    Assert.Equal(1, await insert.ExecuteNonQueryAsync(cancellationToken));
                }
                return result;
            }
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0914_R1_three_gates_recheck_heads_self_approval_method_and_action()
        {
            var probe = new CycleDrift();
            await using var f = await CycleSource(null, probe);
            var id = f.Task.Id;
            var approval = await ApprovedCycleList(f);
            var version = await f.Author.ReadReassessmentAsync(id, approval.Revision, default);
            var db = f.Purchase.H.Db;
            var originals = await CycleOriginals(f);
            var old = (await new IqcDispositionStoreV1(db, ScopeEnvironment).Read(id, default)).Latest!;
            Task<long> Effects() => db.Database.SqlQueryRaw<long>("""
                SELECT (SELECT count(*) FROM cp6_wms_iqc_v1.tasks) + (SELECT count(*) FROM cp6_wms_iqc_v1.dispositions)
                  + (SELECT count(*) FROM cp6_wms_iqc_v1.reassessments) + (SELECT count(*) FROM cp6_wms_iqc_v1.deliveries)
                  + (SELECT count(*) FROM cp6_quality_policy_v1.family_cuts) + (SELECT count(*) FROM cp6_quality_policy_v1.family_outbox)
                  + (SELECT count(*) FROM cp6_main_owner_v1.operations) AS "Value"
                """).SingleAsync();
            async Task Reject(string stage, Func<Task> attempt)
            {
                var count = await Effects();
                foreach (var fault in new[] { "SELF", "METHOD", "REASSESS_VERIFY", stage, "HEAD" })
                {
                    probe.Hits = 0;
                    probe.SelfApproval = fault == "SELF" ? version : null;
                    probe.EarlierReopen = fault == "HEAD" ? old with { Id = Guid.NewGuid(), Revision = 1 } : null;
                    f.Evidence.ChangedMethod = fault == "METHOD";
                    f.Evidence.RevokedAction = fault == stage || fault == "REASSESS_VERIFY" ? fault : null;
                    var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(attempt);
                    if (fault is "SELF" or "HEAD")
                    {
                        Assert.True(probe.Hits > 0);
                        Assert.Equal("IQC_REASSESSMENT_CHANGED", denied.Message);
                    }
                    if (fault == "DECIDE") Assert.Equal((403, "IQC_PROFESSIONAL_AUTHORITY_REVOKED"), (denied.Status, denied.Message));
                    if (fault == "METHOD") Assert.Equal("IQC_REUSE_METHOD_MISMATCH", denied.Message);
                    probe.EarlierReopen = null;
                    f.Evidence.ChangedMethod = false;
                    f.Evidence.RevokedAction = null;
                    Assert.Equal(count, await Effects());
                }
            }

            Task ActivateOld() => Activate(f, approval, Guid.NewGuid());
            await Reject("ACTIVATE_CYCLE", ActivateOld);
            var next = await StartCycle(f, (await Activate(f, approval, Guid.NewGuid())).TaskId!.Value);
            await SubmitCycle(next);
            Task FreezeNext() => Freeze(next, split: P80);
            await Reject("FREEZE", FreezeNext);
            var packet = await Approve(next, await Freeze(next, split: P80));
            Task Send() => Decide(next, packet);
            await Reject("DECIDE", Send);
            var before = await Effects();
            probe.EarlierReopen = new(Guid.NewGuid(), old.Actor, next.Task.Id, 1, "REOPEN",
                null, null, null, "MEASURE", null);
            Assert.Equal("CONTENT_APPROVAL_STALE", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(Send)).Message);
            probe.EarlierReopen = null;
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Decide(f, packet));
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Activate(next, approval, Guid.NewGuid()));
            Assert.Equal(before, await Effects());
            await ApplyLeafVoid(f, 2, [new("0","20"),new("45","100")], [new("20","40"),new("40","45")]);
            before = await Effects();
            foreach (var (stale, reason) in new (Func<Task>, string)[]
            {
                (ActivateOld, "IQC_REASSESSMENT_PREDECESSOR_REQUIRED"),
                // 冻结重新读取标签，签发仍持作废前的批准包，先被处置版本门拒绝。
                (FreezeNext, "IQC_CYCLE_CHANGED"), (Send, "IQC_DISPOSITION_CHANGED")
            })
            {
                Assert.Equal(reason, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(stale)).Message);
                Assert.Equal(before, await Effects());
            }
            Assert.Equal(originals, await CycleOriginals(f));
            Assert.Null((await f.Author.DispositionAsync(next.Task.Id, default)).LastDecision);
        }

        private sealed class AbortSecondLeg : DbCommandInterceptor
        {
            internal int Remaining;
            internal bool RollbackPair;
            internal int ExpireAt;
            public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
                CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
            {
                if (ExpireAt > 0 && command.CommandText.Contains("SELECT pg_catalog.clock_timestamp() AS \"Value\"",
                    StringComparison.Ordinal) && --ExpireAt == 0)
                    command.CommandText = command.CommandText.Replace("pg_catalog.clock_timestamp()",
                        "(pg_catalog.clock_timestamp() + interval '2 days')", StringComparison.Ordinal);
                return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
            }

            public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
                CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
            {
                if (RollbackPair && command.CommandText.Contains("INSERT INTO cp6_wms_iqc_v1.deliveries", StringComparison.Ordinal)
                    && Remaining == 2) await command.Transaction!.SaveAsync("before_pair", cancellationToken);
                if (Remaining > 0 && command.CommandText.Contains("INSERT INTO cp6_wms_iqc_v1.deliveries",
                        StringComparison.Ordinal) && --Remaining == 0 && !RollbackPair)
                    throw new IOException("隔离探针拒绝第二路信封");
                if (RollbackPair && Remaining == 0 && command.CommandText.Contains("INSERT INTO cp6_main_owner_v1.operations",
                        StringComparison.Ordinal))
                {
                    await command.Transaction!.RollbackAsync("before_pair", cancellationToken);
                    RollbackPair = false;
                }
                return result;
            }
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0914_H1_H3_concurrent_activation_and_second_leg_rollback()
        {
            var abort = new AbortSecondLeg();
            await using var f = await CycleSource(null, abort);
            var approval = await ApprovedCycleList(f);
            await using var peer = PeerContext(f);
            var writer = ReassessmentPeer(f, peer, false);
            var first = Guid.NewGuid();
            var other = Guid.NewGuid();
            abort.ExpireAt = 1;
            Assert.Equal("IQC_CYCLE_EXPIRED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                () => Activate(f, approval, first))).Message);
            var activated = await Task.WhenAll(Activate(f, approval, first), Activate(f, approval, other, writer));
            Assert.Equal(activated[0].TaskId, activated[1].TaskId);
            var id = activated[0].TaskId!.Value;
            var db = f.Purchase.H.Db;
            Assert.Equal(2, await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_wms_iqc_v1.tasks WHERE part_id={f.Task.Part}
                """).SingleAsync());
            var current = await StartCycle(f, id);
            await SubmitCycle(current);
            var retained = (await f.Author.ReadAsync(id, default)).Snapshot.SlotEntries.Single(s => s.Slot.MemberRange!.From == "90");
            Assert.Equal("PASS", retained.Head!.Evaluation);
            Assert.Equal("FAIL", retained.History[0].Evaluation);
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Freeze(current, split:
                [P80[0],new("40","91","ACCEPTED"),new("91","100","REJECTED")]));
            var approved = await Approve(current, await Freeze(current, split: P80));
            var previous = await RegistrationCounts(f.Purchase.H);
            var key = Guid.NewGuid();
            abort.Remaining = 2;
            await Assert.ThrowsAsync<IOException>(() => Decide(current, approved, key));
            Assert.Equal(0, abort.Remaining);
            Assert.Equal(previous, await RegistrationCounts(f.Purchase.H));
            Assert.Equal("APPROVED", (await f.Author.DispositionAsync(id, default)).State);
            Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                () => f.Reviewer.QueryAsync(key, default))).Status);
            Assert.Equal(id, (await f.Author.QueryAsync(other, default)).TaskId);
            Task<int> Count() => db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_wms_iqc_v1.deliveries WHERE task_id={id}
                """).SingleAsync();
            Assert.Equal(0, await Count());
            abort.RollbackPair = true;
            abort.Remaining = 2;
            Assert.Equal("IQC_ORIGINAL_UNPROVEN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                () => Decide(current, approved, key))).Message);
            Assert.False(abort.RollbackPair);
            Assert.Equal(0, await Count());
            abort.ExpireAt = 3;
            Assert.Equal("IQC_CYCLE_EXPIRED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                () => Decide(current, approved, key))).Message);
            Assert.Equal(0, await Count());
            await Decide(current, approved, key);
            Assert.Equal(2, await Count());
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0914_migration_H2_H4_preserves_originals_and_group_only_access()
        {
            await using var f = await CycleSource("20261229100000_IpqcObservationV1");
            var approval = await ApprovedCycleList(f);
            var db = f.Purchase.H.Db;
            await db.Database.OpenConnectionAsync();
            var conn = (NpgsqlConnection)db.Database.GetDbConnection();
            async Task Sql(string statement)
            {
                await using var cmd = new NpgsqlCommand(statement, conn);
                await cmd.ExecuteNonQueryAsync();
            }
            Task<string[]> Originals() => db.Database.SqlQueryRaw<string>("""
                SELECT digest AS "Value" FROM (
                    SELECT md5(to_jsonb(t)::text) digest FROM cp6_wms_iqc_v1.tasks t
                    UNION ALL SELECT md5(to_jsonb(t)::text) FROM cp6_wms_iqc_v1.observation_events t
                    UNION ALL SELECT md5(to_jsonb(t)::text) FROM cp6_wms_iqc_v1.dispositions t
                    UNION ALL SELECT md5(to_jsonb(t)::text) FROM cp6_wms_iqc_v1.deliveries t
                    UNION ALL SELECT md5(to_jsonb(t)::text) FROM cp6_wms_iqc_v1.reassessments t
                    UNION ALL SELECT md5(to_jsonb(t)::text) FROM cp6_quality_policy_v1.family_cuts t
                ) originals ORDER BY digest
                """).ToArrayAsync();
            var before = await Originals();
            Assert.True(before.Length > 300);
            var suffix = Guid.NewGuid().ToString("N")[..12];
            var group = "iqcc_group_" + suffix;
            var member = "iqcc_member_" + suffix;
            // 只在隔离库配置跨域依赖。成员无直接对象授权。
            await Sql($"""
                CREATE ROLE {group} NOLOGIN NOSUPERUSER NOBYPASSRLS;
                CREATE ROLE {member} NOLOGIN NOSUPERUSER NOBYPASSRLS INHERIT;
                GRANT {group} TO {member};
                DO $test$
                DECLARE s text;
                BEGIN
                    FOR s IN SELECT nspname FROM pg_namespace WHERE nspname LIKE 'cp6_%' OR nspname='public'
                    LOOP
                        EXECUTE format('GRANT USAGE ON SCHEMA %I TO {group}',s);
                        EXECUTE format('GRANT SELECT ON ALL TABLES IN SCHEMA %I TO {group}',s);
                        EXECUTE format('GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA %I TO {group}',s);
                    END LOOP;
                END $test$;
                GRANT UPDATE ON cp6_platform_admin_guard_v1.root,cp6_scope_authorization_v1.fences,public."T_Stock" TO {group};
                GRANT INSERT ON {string.Join(",",StockProfileRegistryV1.PostingTables)} TO {group};
                GRANT INSERT ON cp6_main_owner_v1.operations,cp6_inbound_receipt_v1.source_roots,
                    cp6_quality_policy_v1.family_cuts,cp6_quality_policy_v1.family_outbox,
                    cp6_wms_iqc_v1.tasks,cp6_wms_iqc_v1.observation_events,cp6_wms_iqc_v1.dispositions,
                    cp6_wms_iqc_v1.deliveries TO {group};
                """);
            await db.GetService<IMigrator>().MigrateAsync();
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
            Assert.Equal(before, await Originals());
            Assert.Equal(0, await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                WHERE c.relnamespace='cp6_wms_iqc_v1'::regnamespace AND (a.grantee=0 OR a.grantee=to_regrole({member}))
                """).SingleAsync());
            var key = Guid.NewGuid();
            var controller = new QcInspectionController(null!) { ControllerContext = new() { HttpContext = new DefaultHttpContext() } };
            async Task<byte[]> Denied(Task<IActionResult> call)
            {
                var result = Assert.IsType<NotFoundObjectResult>(await call);
                Assert.Equal(404, result.StatusCode);
                return JsonSerializer.SerializeToUtf8Bytes(result.Value);
            }
            var missing = await Denied(controller.ReadPurchaseOperation(f.Author, Guid.NewGuid(), default));
            Assert.Equal(missing, await Denied(controller.ReadReassessment(f.Author, f.Task.Id, 999, default)));
            controller.Request.Headers["Idempotency-Key"] = "AAAAAAAA-AAAA-AAAA-AAAA-AAAAAAAAAAAA";
            controller.Request.Headers.IfMatch = approval.Etag;
            var input = JsonSerializer.SerializeToElement(new { revision = approval.Revision, contentDigest = approval.ContentDigest });
            var bad = Assert.IsType<ObjectResult>(await controller.ActivateCycle(f.Author, f.Task.Id, input, default));
            Assert.Equal(400, bad.StatusCode);
            Assert.Equal("no-store", controller.Response.Headers.CacheControl.ToString());
            controller.Request.Headers["Idempotency-Key"] = key.ToString("D");
            try
            {
                await Sql($"SET ROLE {member}");
                var result = Assert.IsType<OkObjectResult>(await controller.ActivateCycle(f.Author, f.Task.Id, input, default));
                var activated = Assert.IsType<IqcTaskReceiptV1>(result.Value);
                var id = activated.TaskId!.Value;
                var current = await StartCycle(f, id);
                await SubmitCycle(current);
                var decision = await Decide(current, await Approve(current, await Freeze(current, split: P80)));
                Assert.Equal(activated, await f.Author.QueryAsync(key, default));
                Assert.Equal(missing, await Denied(controller.ReadDispositionDelivery(f.Author, id, Guid.NewGuid(), default)));
                await Sql($"RESET ROLE; REVOKE {group} FROM {member}; SET ROLE {member}");
                Assert.Equal(missing, await Denied(controller.ReadPurchaseOperation(f.Author, key, default)));
                Assert.Equal(missing, await Denied(controller.ReadDispositionDelivery(f.Author, id, decision.Disposition!.StockKey!.Value, default)));
                await Sql("RESET ROLE");
                f.Evidence.HideDisposition = true;
                Assert.Equal(missing, await Denied(controller.ReadPurchaseOperation(f.Author, key, default)));
                Assert.Equal(missing, await Denied(controller.ReadDispositionScopeProof(f.Author, id,
                    decision.Disposition.DecisionId!.Value, default)));
                f.Evidence.HideDisposition = false;
                // 另一个有效租户必须有自己的主体和读权。不能把原租户身份带到另一个租户上下文。
                await using var other = await fixtures.SeedForDatabase(db.Database.GetDbConnection().Database);
                await EngineeringAction(other, "wms-qc-inspection", "query");
                var foreign = ReassessmentPeer(f with { Purchase = f.Purchase with { H = other } }, other.Db, false);
                Assert.NotEqual(f.Purchase.H.Tenant, other.Tenant);
                Assert.Null(await new IqcInspectionStoreV1(other.Db, ScopeEnvironment).TaskAsync(id, default));
                Assert.Equal(missing, await Denied(controller.ReadPurchaseOperation(foreign, key, default)));
                Assert.Equal(missing, await Denied(controller.ReadPurchaseTask(foreign, id, default)));
                Assert.Equal(missing, await Denied(controller.ReadDispositionScopeProof(foreign, id,
                    decision.Disposition.DecisionId!.Value, default)));
            }
            finally { await Sql("RESET ROLE"); }
        }
    }
}
