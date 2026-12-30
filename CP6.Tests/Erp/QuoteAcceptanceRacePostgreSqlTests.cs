using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Integration;
using CP6.Core.Services.ErpIntegration;
using CP6.Core.Services.Plm;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Erp;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    // I18 仅由隔离测试显式注入。评估和第二份证据均在请求前准备。
    private sealed class AssessmentFixture : IQuoteAcceptanceAssessmentV1
    {
        internal readonly Dictionary<Guid, QuoteAssessmentV1> Records = [];
        internal bool Visible = true;
        internal bool Proven = true;
        internal readonly DateTimeOffset Until = DateTimeOffset.UtcNow.AddHours(1);
        internal QuoteAssessmentQueryV1 Prepare(PublishedOffer f, QuoteAcceptanceReceiptV1 first,
            QuoteAcceptanceFactV1 old, bool replace)
        {
            var original = first.Request.Evidence;
            var id = Guid.NewGuid();
            // 补来的另一封邮件由真实代表发出，登记后才收到，不能照抄误记的代表和时间。
            var proof = original with
            {
                Reference = original.Reference with { Id = Guid.NewGuid(), Digest = Digest(id) },
                CustomerActor = Guid.NewGuid(), OccurredAt = first.RecordedAt, ReceivedAt = DateTimeOffset.UtcNow
            };
            if (replace) f.Source.Earlier[proof.Reference.Id] = proof;
            var assessment = new QuoteAssessmentV1(new("AcceptanceFactOwner", id, "1", Digest(new { old, id }), "CORRECTION"),
                first.QuoteId, first.VersionNo, first.DecisionId, first.DecisionDigest, old.Revision, old.Digest,
                replace ? "EVIDENCE_REPLACED" : "ACCEPTANCE_UNPROVEN", replace ? proof : null, false, "核对原版客户整版答复");
            Records.Add(id, assessment);
            return new(first.VersionNo, first.DecisionId, id);
        }
        public async Task<QuoteAssessmentObservationV1?> ReadAsync(CP6Context context, NpgsqlTransaction tx,
            QuoteAssessmentLookupV1 lookup, bool hold, CancellationToken ct)
        {
            Assert.Same(context.Database.GetDbConnection(), tx.Connection);
            Assert.Equal(context.CurrentTenantId, lookup.Tenant);
            Assert.Equal(ScopeEnvironment, lookup.EnvironmentId);
            Assert.NotEqual(Guid.Empty, lookup.Actor);
            if (!Visible || !Records.TryGetValue(lookup.Query.AssessmentId, out var value)) return null;
            if (hold) await context.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock_shared(hashtextextended({value.Reference.Id.ToString("D")},0))", ct);
            return new(value, "1", Proven, Until);
        }
    }

    private static async Task<QuoteFactCorrectionInputV1> CorrectionPlan(FormalQuoteOwnerV1 owner,
        QuoteAcceptanceReceiptV1 first, QuoteAssessmentQueryV1 query)
    {
        var c = AcceptanceApi(owner, Guid.NewGuid(), first.ControlTag);
        var read = AcceptanceData<QuoteCorrectionReadV1>(c, await c.Assessment(first.QuoteId, query, default));
        Assert.Equal(query.AssessmentId, read.Assessment.Reference.Id);
        var plan = AcceptanceData<QuoteFactCorrectionInputV1>(c, await c.PreviewCorrection(first.QuoteId,
            new(read.ReadId, Guid.NewGuid()), default));
        Assert.Equal(Digest(read), Digest(plan.Read));
        Assert.True(plan.CanApply);
        return plan;
    }

    private static QuoteAcceptanceController CorrectApi(FormalQuoteOwnerV1 owner, QuoteFactCorrectionInputV1 plan)
    {
        var api = AcceptanceApi(owner, plan.CorrectionKey, plan.Read.ControlTag);
        api.Request.Headers["X-Acceptance-Fact-If-Match"] = plan.Read.FactTag;
        return api;
    }

    private static async Task<QuoteFactCorrectionReceiptV1> Correct(FormalQuoteOwnerV1 owner, QuoteFactCorrectionInputV1 plan)
    {
        var c = CorrectApi(owner, plan);
        var result = AcceptanceData<QuoteFactCorrectionReceiptV1>(c, await c.Correct(plan.Read.Assessment.QuoteId, plan, default));
        Assert.Equal(plan.Read.Fact.Revision + 1, result.Fact.Revision);
        Assert.Equal(plan.Read.RootRevision + 1, result.RootRevision);
        Assert.Equal(plan.CommercialEffect, result.CommercialEffect);
        Assert.False(result.CustomerRevocationAsserted);
        Assert.Equal(Digest(plan), Digest(result.Request));
        Assert.Equal(Digest(result), Digest(await owner.RecoverCommand(plan.CorrectionKey, default)));
        return result;
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411R1C_Replacement_rechecks_historical_window_and_current_revocation()
    {
        await using var h = await Seed();
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "acceptance-fact.correct");
        var source = new AssessmentFixture();
        var owner = DirectOwner(h, f.Fixture, evidence: f.Source, assessments: source);
        var c = AcceptanceApi(owner, Guid.NewGuid(), f.Issued.IssuedTag);
        var first = AcceptanceData<QuoteAcceptanceReceiptV1>(c,
            await c.Accept(f.Root, 1, (await AcceptancePlan(f, c)).Request, default));
        var removed = await Correct(owner, await CorrectionPlan(owner, first, source.Prepare(f, first, first.Fact, false)));
        var query = source.Prepare(f, first, removed.Fact, true);
        var assessment = source.Records[query.AssessmentId];
        var proof = assessment.Evidence!;
        var until = f.Fixture.Seal.State.Body.ValidUntilUtc!.Value;
        void Set(QuoteCustomerEvidenceV1 value)
        {
            source.Records[query.AssessmentId] = assessment with { Evidence = value };
            f.Source.Earlier[proof.Reference.Id] = value;
        }
        foreach (var bad in new[]
        {
            proof with { OccurredAt = f.Issued.IssuedAt.AddTicks(-10) },
            proof with { OccurredAt = until, ReceivedAt = until },
            proof with { OccurredAt = first.RecordedAt.AddTicks(10) },
            proof with { ReceivedAt = proof.OccurredAt.AddTicks(-10) }
        })
        {
            Set(bad);
            Assert.Contains("CORRECTION_EVIDENCE_TIME_INVALID", AcceptanceRefusal(c, await c.Assessment(f.Root, query, default), 409));
        }
        foreach (var basis in new[]
        {
            proof.Basis with { Customer = Guid.NewGuid() },
            proof.Basis with { Document = proof.Basis.Document with { VersionNo = 2 } },
            proof.Basis with { CommercialContentDigest = Digest(Guid.NewGuid()) }
        })
        {
            Set(proof with { Basis = basis });
            Assert.Contains("ACCEPTANCE_EVIDENCE_MISMATCH", AcceptanceRefusal(c, await c.Assessment(f.Root, query, default), 409));
        }
        Set(proof);
        Assert.NotEqual(first.Request.Evidence.CustomerActor, proof.CustomerActor);
        Assert.True(proof.ReceivedAt > first.RecordedAt);
        var restored = await Correct(owner, await CorrectionPlan(owner, first, query));
        Assert.Equal("RESTORED_CURRENT", restored.CommercialEffect);
        var cancel = AcceptanceApi(owner, Guid.NewGuid(), restored.ControlTag);
        f.Source.Reply("REVOKE_ACCEPTANCE", proof.OccurredAt);
        Assert.Contains("ACCEPTANCE_EVIDENCE_REQUIRED", AcceptanceRefusal(cancel, await cancel.Evidence(f.Root, f.Query, default), 422));
        f.Source.Reply("REVOKE_ACCEPTANCE", proof.OccurredAt.AddTicks(10));
        var revocation = (await AcceptancePlan(f, cancel)).Request;
        Assert.Equal("WITHDRAWN", AcceptanceData<QuoteActionReceiptV1>(cancel,
            await cancel.Accept(f.Root, 1, revocation, default)).Status);
        Assert.Equal(first, await owner.RecoverCommand(first.CommandKey, default));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411C2_Dual_tags_commit_loss_original_reads_and_replacements()
    {
        var probe = new QuoteCommitProbe();
        await using var h = await Seed(probe);
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        var source = new AssessmentFixture();
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "acceptance-fact.correct");
        var owner = DirectOwner(h, f.Fixture, evidence: f.Source, assessments: source);
        var c = AcceptanceApi(owner, Guid.NewGuid(), f.Issued.IssuedTag);
        var input = (await AcceptancePlan(f, c)).Request;
        var first = AcceptanceData<QuoteAcceptanceReceiptV1>(c, await c.Accept(f.Root, 1, input, default));
        var query = source.Prepare(f, first, first.Fact, true);
        var forged = input with { Evidence = first.Request.Evidence with
            { Reference = source.Records[query.AssessmentId].Reference, Action = "REVOKE_ACCEPTANCE" } };
        var revoke = AcceptanceApi(owner, Guid.NewGuid(), first.ControlTag);
        Assert.Contains("EVIDENCE_ACTION_MISMATCH", AcceptanceRefusal(revoke, await revoke.Accept(f.Root, 1, forged, default), 409));
        var missing = AcceptanceApi(DirectOwner(h, f.Fixture, evidence: f.Source), Guid.NewGuid(), first.ControlTag);
        Assert.Contains("ASSESSMENT_UNAVAILABLE", AcceptanceRefusal(missing, await missing.Assessment(f.Root, query, default), 503));
        source.Proven = false;
        Assert.Contains("ASSESSMENT_UNPROVEN", AcceptanceRefusal(c, await c.Assessment(f.Root, query, default), 409));
        source.Proven = true;
        var plan = await CorrectionPlan(owner, first, query);
        Assert.Equal("CURRENT_EVIDENCE_ONLY", plan.CommercialEffect);
        const string fact = "X-Acceptance-Fact-If-Match";
        foreach (var name in new[] { "If-Match", fact })
        {
            var api = CorrectApi(owner, plan);
            var headers = api.Request.Headers;
            var expected = headers[name].ToString();
            headers.Remove(name);
            AcceptanceRefusal(api, await api.Correct(f.Root, plan, default), 428);
            foreach (var invalid in new[] { "W/" + expected, "*", expected + "," + expected, expected + "\r" })
            {
                headers[name] = invalid;
                AcceptanceRefusal(api, await api.Correct(f.Root, plan, default), 400);
            }
            headers[name] = new Microsoft.Extensions.Primitives.StringValues(new[] { expected, expected });
            AcceptanceRefusal(api, await api.Correct(f.Root, plan, default), 400);
            headers[name] = expected.Replace((name == fact ? first.DecisionId : f.Root).ToString("D"), Guid.NewGuid().ToString("D"));
            Assert.Contains("PRECONDITION_BODY_MISMATCH", AcceptanceRefusal(api, await api.Correct(f.Root, plan, default), 412));
        }
        var commit = CorrectApi(owner, plan);
        commit.Request.Headers[fact] = " \t" + plan.Read.FactTag + " ";
        probe.Armed = true;
        Assert.Contains("OPERATIONS_OUTCOME_UNKNOWN", AcceptanceRefusal(commit, await commit.Correct(f.Root, plan, default), 503));
        Assert.Equal(2, probe.Attempts);
        var second = await Correct(owner, plan);
        Assert.Equal(first.ControlTag, second.ControlTag);
        Assert.Equal(plan.Read.Assessment.Evidence!.Reference, second.Fact.Evidence);
        var conflict = CorrectApi(owner, plan);
        conflict.Request.Headers[fact] = plan.Read.FactTag.Replace(":1\"", ":2\"");
        Assert.Contains("COMMAND_KEY_REUSED", AcceptanceRefusal(conflict, await conflict.Correct(f.Root, plan, default), 409));
        Assert.Equal(first, await owner.RecoverCommand(first.CommandKey, default));
        Assert.Equal(second.Fact, (await owner.CurrentAcceptance(f.Root, 1, default)).Fact);
        var menu = await h.Db.Sys_Menus.SingleAsync(x => x.MenuKey == FormalQuoteOwnerV1.Resource);
        Assert.True(await h.Db.Sys_RoleActions.Where(r => r.MenuId == menu.MenuId && r.ActionCode == "acceptance-fact.correct")
            .ExecuteUpdateAsync(update => update.SetProperty(r => r.ActionCode, "inactive-correction")) > 0);
        Assert.Equal(Digest(second), Digest(await Correct(owner, plan)));
        Assert.Equal(Digest(second), Digest(AcceptanceData<QuoteFactCorrectionCheckV1>(commit,
            await commit.CheckCorrection(f.Root, plan, default)).Result));
        var hidden = AcceptanceRefusal(c, await c.Assessment(f.Root, query with { AssessmentId = Guid.NewGuid() }, default), 404);
        source.Visible = false;
        Assert.Equal(hidden, AcceptanceRefusal(c, await c.Assessment(f.Root, query, default), 404));
        Assert.Equal(hidden, AcceptanceRefusal(commit, await commit.Correct(f.Root, plan, default), 404));
        Assert.Equal(hidden, AcceptanceRefusal(c, await c.Assessment(f.Root, query with { VersionNo = 7 }, default), 404));
        source.Visible = true;
        Assert.True(await h.Db.Sys_RoleActions.Where(r => r.MenuId == menu.MenuId && r.ActionCode == "customer.evidence.read")
            .ExecuteUpdateAsync(update => update.SetProperty(r => r.ActionCode, "inactive-evidence")) > 0);
        Assert.Equal(hidden, AcceptanceRefusal(commit, await commit.Correct(f.Root, plan, default), 404));
        var external = DocumentController(f.Fixture.Quote with { Owner = owner }, Guid.NewGuid(), first.ControlTag, new());
        Assert.Equal(hidden, AcceptanceRefusal(c, await external.Recover(plan.CorrectionKey, default), 404));
        Assert.Equal(hidden, AcceptanceRefusal(c, await external.Recover(Guid.NewGuid(), default), 404));
        Assert.Equal(2, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411C2_Impact_rollback_delivery_gap_and_ordinary_group()
    {
        var fault = new MissingSecondImpact("Main.Erp.QuoteOrderImpact.v1");
        await using var h = await Seed(fault);
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "acceptance-fact.correct");
        var source = new AssessmentFixture();
        var owner = DirectOwner(h, f.Fixture, evidence: f.Source, assessments: source);
        var c = AcceptanceApi(owner, Guid.NewGuid(), f.Issued.IssuedTag);
        var first = AcceptanceData<QuoteAcceptanceReceiptV1>(c,
            await c.Accept(f.Root, 1, (await AcceptancePlan(f, c)).Request, default));
        var protection = f.Fixture.Quote.Protection;
        var vault = new QuoteIssueStoreV1(h.Db, ScopeEnvironment, "REAL", protection);
        var impact = new QuoteFactImpactV1(h.Db, ScopeEnvironment, vault);
        var store = new FormalQuoteStoreV1(h.Db, ScopeEnvironment, "REAL", protection);
        var early = await CorrectionPlan(owner, first, source.Prepare(f, first, first.Fact, false));
        foreach (var order in new[] { Guid.NewGuid(), Guid.NewGuid() })
        {
            await using var tx = await h.Db.Database.BeginTransactionAsync();
            var current = await impact.HoldCurrent(store, first, default);
            Assert.NotNull(current);
            var originals = new { order, receipt = Guid.NewGuid(), allocation = Guid.NewGuid(), first.Fact, first.UseKey,
                state = "COMMITTED", quantity = "0.5000" };
            var use = new QuoteFactImpactV1.Use(order, originals.receipt, originals.allocation, Digest(originals));
            await new MainOwnerOperationJournalV1(h.Db).Store("Fixture.QuoteOrders", "SIMULATED/1", order, h.User,
                MainOwnerOperationJournalV1.Encode(originals), originals, [order, use.ReceiptId, use.AllocationId], new { use.SourceDigest }, default);
            await impact.Append(current with { Revision = current.Revision + 1, Orders = [.. current.Orders, use] }, h.User, default);
            await tx.CommitAsync();
        }
        async Task<string[]> Originals() => await h.Db.Database.SqlQuery<string>($"""
            SELECT encode(sha256(convert_to(to_jsonb(o)::text,'UTF8')),'hex') AS "Value"
            FROM cp6_main_owner_v1.operations o WHERE tenant_id={h.Tenant} AND owner='Fixture.QuoteOrders' ORDER BY operation_id
            """).ToArrayAsync();
        var originalsBefore = await Originals();
        Assert.Equal(2, originalsBefore.Length);
        var stale = CorrectApi(owner, early);
        AcceptanceRefusal(stale, await stale.Correct(f.Root, early, default), 412);
        var group = "qa_fix_group_" + Guid.NewGuid().ToString("N");
        var member = "qa_fix_member_" + Guid.NewGuid().ToString("N");
        var grants = QuoteGroupGrants(group, member) + $"GRANT DELETE ON cp6_quote_v1.active_acceptances TO {group};";
        await h.Db.Database.ExecuteSqlRawAsync(grants);
        await using var db = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await db.Database.OpenConnectionAsync();
        var change = $"SET ROLE {member}";
        await db.Database.ExecuteSqlRawAsync(change);
        try
        {
            var ordinary = DirectOwner(h with { Db = db }, f.Fixture, evidence: f.Source, assessments: source);
            var plan = await CorrectionPlan(ordinary, first, source.Prepare(f, first, first.Fact, false));
            Assert.Equal(2, plan.Orders.Length);
            var fail = CorrectApi(owner, plan);
            Assert.Contains("TECHNICAL_RETRY", AcceptanceRefusal(fail, await fail.Correct(f.Root, plan, default), 503));
            Assert.Equal(2, fault.Count);
            Assert.Equal(first.ControlTag, (await owner.ControlHistory(f.Root, 1, default)).ETag);
            Assert.True(await h.Db.Database.SqlQuery<bool>($"""
                SELECT NOT EXISTS(SELECT FROM cp6_quote_v1.acceptance_facts WHERE tenant_id={h.Tenant} AND fact_revision>1)
                  AND NOT EXISTS(SELECT FROM cp6_main_owner_v1.operations WHERE tenant_id={h.Tenant}
                    AND owner IN ('Main.Erp.QuoteCorrection.v1','Main.Erp.QuoteOrderImpact.v1','Main.Erp.QuoteFactImpact.v1')) AS "Value"
                """).SingleAsync());
            var second = await Correct(ordinary, plan);
            Assert.Equal("CURRENT_EFFECT_WITHDRAWN", second.CommercialEffect);
            await using (var tx = await h.Db.Database.BeginTransactionAsync())
            {
                Assert.Null(await impact.HoldCurrent(store, first, default));
                await tx.RollbackAsync();
            }
            var third = await Correct(ordinary, await CorrectionPlan(ordinary, first, source.Prepare(f, first, second.Fact, true)));
            Assert.Equal("RESTORED_CURRENT", third.CommercialEffect);
            Assert.NotEqual(first.Request.Evidence.CustomerActor, third.Request.Read.Assessment.Evidence!.CustomerActor);
            Assert.True(third.Request.Read.Assessment.Evidence.ReceivedAt > first.RecordedAt);
            var fourth = await Correct(ordinary, await CorrectionPlan(ordinary, first, source.Prepare(f, first, third.Fact, true)));
            Assert.Equal("CURRENT_EVIDENCE_ONLY", fourth.CommercialEffect);
            Assert.Equal(third.ControlTag, fourth.ControlTag);
            Assert.Equal(fourth.Fact, (await owner.CurrentAcceptance(f.Root, 1, default)).Fact);
            Assert.Equal(originalsBefore, await Originals());
            Assert.Equal(2, await UseReceiptCount(h));
            QuoteFactImpactV1.Event[] chain;
            await using (var chainRead = await h.Db.Database.BeginTransactionAsync())
            {
                chain = await impact.Chain(first, default);
                await chainRead.CommitAsync();
            }
            Assert.Equal(new long[] { 2, 3, 4 }, chain.Select(x => x.Fact.Revision));
            async Task<string> Receive(QuoteFactImpactV1.Event item)
            {
                await using var tx = await h.Db.Database.BeginTransactionAsync();
                var receipt = await impact.Receive(item, h.User, default);
                await tx.CommitAsync();
                return receipt;
            }
            Assert.Equal("WAITING_PREDECESSOR", await Receive(chain[1]));
            Assert.Equal("BLOCKED", await Receive(chain[0]));
            Assert.Equal("OWNER_REVALIDATION_REQUIRED", await Receive(chain[1]));
            Assert.Equal("OWNER_REVALIDATION_REQUIRED", await Receive(chain[2]));
            Assert.Equal("BLOCKED", await Receive(chain[0]));
            Assert.Equal("CONFLICT", await Receive(chain[2] with { EventId = Guid.NewGuid() }));
            Assert.Equal("CONFLICT", await Receive(chain[1] with { Orders = [] }));
            Assert.Equal(originalsBefore, await Originals());
            await using (var tx = await h.Db.Database.BeginTransactionAsync())
            {
                Assert.Null(await impact.HoldCurrent(store, first, default));
                var evidence = fourth.Request.Read.Assessment.Evidence!;
                Assert.NotNull(await impact.HoldCurrent(store, first, default, fourth.Fact, evidence));
                Assert.Null(await impact.HoldCurrent(store, first, default, fourth.Fact, first.Request.Evidence));
                await tx.RollbackAsync();
            }
            var revoke = $"REVOKE {group} FROM {member}";
            await h.Db.Database.ExecuteSqlRawAsync(revoke);
            Assert.False(await db.Database.SqlQueryRaw<bool>("""
                SELECT has_schema_privilege(current_user,'cp6_quote_v1','USAGE') AS "Value"
                """).SingleAsync());
        }
        finally { await db.Database.ExecuteSqlRawAsync("RESET ROLE"); }
    }

    [CurrentPermissionPostgresFact]
    public Task WP0411C2_Restore_before_successor_seal() => RestoreRace(true);

    [CurrentPermissionPostgresFact]
    public Task WP0411C2_Refused_successor_seal_before_restore() => RestoreRace(false);

    private async Task RestoreRace(bool restoreFirst)
    {
        var hold = new BeforeSuccessor();
        await using var h = await Seed(hold);
        var initial = true;
        async Task<QuoteReceiptV1> Prepare(DemoQuote q, QuoteReceiptV1 approved)
        {
            if (!initial) return approved;
            initial = false;
            return await SealOffer(q, approved);
        }
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: Prepare), new());
        var q = f.Fixture.Quote;
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "acceptance-fact.correct");
        var source = new AssessmentFixture();
        var owner = DirectOwner(h, f.Fixture, evidence: f.Source, assessments: source);
        var c = AcceptanceApi(owner, Guid.NewGuid(), f.Issued.IssuedTag);
        var first = AcceptanceData<QuoteAcceptanceReceiptV1>(c,
            await c.Accept(f.Root, 1, (await AcceptancePlan(f, c)).Request, default));
        var withdrawn = await Correct(owner, await CorrectionPlan(owner, first, source.Prepare(f, first, first.Fact, false)));
        var draft = await q.Owner.ExecuteAsync(q.Command(f.Fixture.Seal, "REVISE"));
        var saved = await SaveOffer(q with { Created = draft });
        var review = await q.Owner.ExecuteAsync(q.Command(saved, "SUBMIT") with { Engineering = q.Technical });
        var approved = await f.Fixture.Approve(review);
        var plan = await CorrectionPlan(owner, first, source.Prepare(f, first, withdrawn.Fact, true));
        Assert.True(plan.CanRestoreCurrent);
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await h.Db.Database.OpenConnectionAsync();
        await other.Database.OpenConnectionAsync();
        var follow = DirectOwner(h with { Db = other }, f.Fixture, evidence: f.Source, assessments: source);
        Task<QuoteFactCorrectionReceiptV1> Restore() => Correct(restoreFirst ? owner : follow, plan);
        Task<OrderPriceCorrectionException> Seal() => Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            SealOffer(q with { Owner = restoreFirst ? follow : owner }, approved));
        hold.Armed = true;
        var correction = restoreFirst ? Restore() : null;
        var seal = restoreFirst ? null : Seal();
        Task lead = (Task?)correction ?? seal!;
        try
        {
            if (await Task.WhenAny(lead, hold.Held.Task) == lead) await lead;
            Assert.True(hold.Held.Task.IsCompleted);
            correction ??= Restore();
            seal ??= Seal();
            await WaitForQuoteWriter(observer, ((NpgsqlConnection)h.Db.Database.GetDbConnection()).ProcessID,
                ((NpgsqlConnection)other.Database.GetDbConnection()).ProcessID, "");
        }
        finally { hold.Release.TrySetResult(); }
        Assert.Equal("ACCEPTANCE_TERMINATION_UNPROVEN", (await seal).Message);
        Assert.Equal("RESTORED_CURRENT", (await correction).CommercialEffect);
        Assert.Equal(1, (await owner.ReadAsync(f.Root)).State.VersionNo);
        Assert.Equal((await correction).Fact, (await owner.CurrentAcceptance(f.Root, 1, default)).Fact);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411C2_Intake_publishes_only_actual_control_changes()
    {
        await using var h = await Seed();
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal, new Uri(OwnedHttpPort.Url()).Port);
        using var http = new HttpClient();
        var intake = new QuoteIntake(bridge, http);
        var f = await PublishOffer(h, await DirectSeal(h, intake: intake, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "acceptance-fact.correct");
        var source = new AssessmentFixture();
        var owner = DirectOwner(h, f.Fixture, source: intake, evidence: f.Source, assessments: source);
        var c = AcceptanceApi(owner, Guid.NewGuid(), f.Issued.IssuedTag);
        var first = AcceptanceData<QuoteAcceptanceReceiptV1>(c,
            await c.Accept(f.Root, 1, (await AcceptancePlan(f, c)).Request, default));
        var fact = first.Fact;
        foreach (var replace in new[] { true, false, true, true })
        {
            var plan = await CorrectionPlan(owner, first, source.Prepare(f, first, fact, replace));
            fact = (await Correct(owner, plan)).Fact;
        }
        var query = new IcOriginalQueryV1("HO-ORIGINAL-QUERY/1", h.Tenant, "MAIN_INTAKE", DirectLegal,
            new("COMMERCIAL", intake.Handoff, intake.Source.RequestVersion, intake.Source.IntentDigest), null, 100);
        var entries = (await intake.Service.OriginalsAsync(intake.Caller, query)).Results
            .Where(x => x.Contract == CommercialOriginalV1.Quote).ToArray();
        var states = entries.Select(x => JsonSerializer.Deserialize<JsonElement>(Convert.FromBase64String(x.OriginalBodyBase64))
            .GetProperty("quoteStatus").GetString());
        Assert.Equal(new[] { "DRAFT", "ISSUED", "ACCEPTED", "WITHDRAWN", "ACCEPTED" }, states);
        Assert.Equal(2, await UseReceiptCount(h));
        Assert.Equal(first, Assert.Single(await owner.CustomerHistory(f.Root, 1, default)));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411C2_Check_rolls_back_and_waiting_duplicate_recovers_the_one_result()
    {
        var hold = new BeforeSuccessor();
        await using var h = await Seed(hold);
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        var source = new AssessmentFixture();
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "acceptance-fact.correct");
        var owner = DirectOwner(h, f.Fixture, evidence: f.Source, assessments: source);
        var c = AcceptanceApi(owner, Guid.NewGuid(), f.Issued.IssuedTag);
        var first = AcceptanceData<QuoteAcceptanceReceiptV1>(c,
            await c.Accept(f.Root, 1, (await AcceptancePlan(f, c)).Request, default));
        var plan = await CorrectionPlan(owner, first, source.Prepare(f, first, first.Fact, false));
        var api = CorrectApi(owner, plan);
        var check = AcceptanceData<QuoteFactCorrectionCheckV1>(api, await api.CheckCorrection(f.Root, plan, default));
        Assert.Equal("NOT_OBSERVED", check.Knowledge);
        Assert.Equal(first.ControlTag, (await owner.ControlHistory(f.Root, 1, default)).ETag);
        Assert.Null(check.Result);
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await h.Db.Database.OpenConnectionAsync();
        await other.Database.OpenConnectionAsync();
        var follow = DirectOwner(h with { Db = other }, f.Fixture, evidence: f.Source, assessments: source);
        hold.Armed = true;
        var lead = Correct(owner, plan);
        Task<QuoteFactCorrectionReceiptV1> retry;
        try
        {
            if (await Task.WhenAny(lead, hold.Held.Task) == lead) await lead;
            Assert.True(hold.Held.Task.IsCompleted);
            retry = Correct(follow, plan);
            await WaitForQuoteWriter(observer, ((NpgsqlConnection)h.Db.Database.GetDbConnection()).ProcessID,
                ((NpgsqlConnection)other.Database.GetDbConnection()).ProcessID, "");
        }
        finally { hold.Release.TrySetResult(); }
        var results = await Task.WhenAll(lead, retry);
        Assert.Equal(Digest(results[0]), Digest(results[1]));
        await SampleAction("correction", results[0]);
        Assert.Equal(2, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_quote_v1.acceptance_facts WHERE tenant_id={h.Tenant}
            """).SingleAsync());
        Assert.Equal(1, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_main_owner_v1.operations
            WHERE tenant_id={h.Tenant} AND owner='Main.Erp.QuoteFactImpact.v1'
            """).SingleAsync());
        Assert.Equal(2, await UseReceiptCount(h));
        var next = source.Prepare(f, first, results[0].Fact, true);
        var assessment = source.Records[next.AssessmentId];
        var evidence = assessment.Evidence!;
        foreach (var wrong in new[]
        {
            assessment with { CustomerRevocationAsserted = true },
            assessment with { Evidence = null },
            assessment with { Evidence = evidence with { OccurredAt = evidence.OccurredAt.AddSeconds(1) } },
            assessment with { Evidence = evidence with { Basis = evidence.Basis with { Customer = Guid.NewGuid() } } }
        })
        {
            source.Records[next.AssessmentId] = wrong;
            AcceptanceRefusal(c, await c.Assessment(f.Root, next, default), 409);
        }
        source.Records[next.AssessmentId] = assessment;
        var restoring = await CorrectionPlan(owner, first, next);
        source.Records[next.AssessmentId] = assessment with { Reason = "评估后改变" };
        var stale = CorrectApi(owner, restoring);
        Assert.Contains("CORRECTION_PLAN_STALE", AcceptanceRefusal(stale, await stale.Correct(f.Root, restoring, default), 412));
        Assert.Equal(results[0].ControlTag, (await owner.ControlHistory(f.Root, 1, default)).ETag);
        Assert.Equal(first, await owner.RecoverCommand(first.CommandKey, default));
    }

    // 隔离 I08 只返回预置原件。不能按请求现造证据，也不向生产宿主注册。
    private sealed class CustomerReply(QuoteCustomerEvidenceV1 original) : IQuoteCustomerEvidenceV1
    {
        private readonly Guid originalId = original.Reference.Id;
        internal QuoteCustomerEvidenceV1? Value = original;
        internal bool Authorized = true;
        internal bool Held = true;
        internal bool Visible = true;
        internal DateTimeOffset Expires = DateTimeOffset.UtcNow.AddHours(1);
        internal int Holds;
        internal readonly Dictionary<Guid, QuoteCustomerEvidenceV1> Earlier = [];
        internal void Reply(string action, DateTimeOffset at)
        {
            var before = Value!;
            Earlier[before.Reference.Id] = before;
            Value = before with
            {
                Action = action, OccurredAt = at, ReceivedAt = at,
                Reference = before.Reference with { Id = Guid.NewGuid(), Purpose = action, Digest = Digest(new { action, at }) }
            };
        }
        public async Task<QuoteEvidenceObservationV1?> ReadAsync(CP6Context context, NpgsqlTransaction transaction,
            QuoteEvidenceLookupV1 request, bool hold, CancellationToken ct)
        {
            Assert.Same(context.Database.GetDbConnection(), transaction.Connection);
            Assert.Equal(context.CurrentTenantId, request.Tenant);
            Assert.NotEqual(Guid.Empty, request.Actor);
            if (!Visible || Value == null) return null;
            if (Earlier.TryGetValue(request.EvidenceId, out var earlier))
                {
                if (hold) await context.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock_shared(hashtextextended({request.EvidenceId.ToString("D")},0))", ct);
                return new(earlier, Authorized, Held, Expires, "1");
            }
            if (request.EvidenceId != (Earlier.Count == 0 ? originalId : Value.Reference?.Id)) return null;
            if (hold)
            {
                Interlocked.Increment(ref Holds);
                await context.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock_shared(hashtextextended({request.EvidenceId.ToString("D")},0))", ct);
            }
            return new(Value, Authorized, Held, Expires, "1");
        }
    }

    private sealed record PublishedOffer(DirectQuote Fixture, QuoteIssuedV1 Issued, CustomerReply Source)
    {
        internal Guid PreviewKey { get; init; }
        internal Guid Root => Issued.QuoteId;
        internal QuoteEvidenceQueryV1 Query => new(1, Source.Value!.Reference.Id);
    }

    private static async Task<PublishedOffer> PublishOffer(Harness h, DirectQuote f, TemplateFixture templates)
    {
        var plan = await PreviewForIssue(h, f, templates);
        var issued = await IssueDocument(f, templates, plan, Guid.NewGuid());
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "customer.evidence.read");
        var c = DocumentController(f.Quote, Guid.NewGuid(), plan.ControlTag, templates);
        var doc = DocumentData<QuotePublicDocumentV1>(await c.VersionDocument(f.Quote.Root, 1, default), c);
        var basis = QuoteAcceptanceStoreV1.Basis(f.Seal.State.Version!, doc);
        var reply = new QuoteCustomerEvidenceV1(new("CustomerEvidenceOwner", Guid.NewGuid(), "1", Digest(basis), "ACCEPT"),
            basis, Guid.NewGuid(), "ACCEPT", "WHOLE_VERSION", false, issued.IssuedAt, issued.IssuedAt);
        return new(f, issued, new(reply)) { PreviewKey = plan.CommandKey };
    }

    private static QuoteAcceptanceController AcceptanceApi(FormalQuoteOwnerV1 owner, Guid key, string tag)
    {
        var c = new QuoteAcceptanceController(owner) { ControllerContext = new() { HttpContext = new DefaultHttpContext() } };
        c.Request.Headers.IfMatch = tag;
        c.Request.Headers["Idempotency-Key"] = key.ToString("D").ToUpperInvariant();
        return c;
    }

    private static T AcceptanceData<T>(QuoteAcceptanceController c, IActionResult response)
    {
        Assert.Equal("no-store", c.Response.Headers.CacheControl.ToString());
        Assert.True(response is OkObjectResult, JsonSerializer.Serialize((response as ObjectResult)?.Value));
        return JsonSerializer.SerializeToElement(((OkObjectResult)response).Value, JsonSerializerOptions.Web)
            .GetProperty("data").Deserialize<T>(JsonSerializerOptions.Web)!;
    }

    private static string AcceptanceRefusal(QuoteAcceptanceController c, IActionResult response, int status)
    {
        var rejection = Assert.IsType<ObjectResult>(response);
        Assert.Equal("no-store", c.Response.Headers.CacheControl.ToString());
        Assert.Equal(status, rejection.StatusCode);
        return JsonSerializer.Serialize(rejection.Value);
    }

    private static async Task<QuoteAcceptancePlanV1> AcceptancePlan(PublishedOffer f,
        QuoteAcceptanceController c, Guid? renewal = null)
    {
        var read = AcceptanceData<QuoteEvidenceReadV1>(c, await c.Evidence(f.Root, f.Query, default));
        Assert.Equal(f.Source.Value, read.Evidence);
        return AcceptanceData<QuoteAcceptancePlanV1>(c, await c.Preview(f.Root, 1, new(read, renewal), default));
    }

    private static async Task AssertNoDecision(Harness h)
    {
        Assert.Equal(1, await UseReceiptCount(h));
        Assert.True(await h.Db.Database.SqlQuery<bool>($"""
            SELECT NOT EXISTS(SELECT FROM cp6_quote_v1.customer_decisions WHERE tenant_id={h.Tenant})
                AND NOT EXISTS(SELECT FROM cp6_quote_v1.acceptance_facts WHERE tenant_id={h.Tenant})
                AND NOT EXISTS(SELECT FROM cp6_quote_v1.active_acceptances WHERE tenant_id={h.Tenant})
                AND NOT EXISTS(SELECT FROM cp6_quote_v1.controls WHERE tenant_id={h.Tenant} AND revision>2)
                AND NOT EXISTS(SELECT FROM cp6_main_owner_v1.operations WHERE tenant_id={h.Tenant}
                    AND owner='Main.Erp.QuoteAcceptance.v1') AS "Value"
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411B_Reject_requires_exact_action_and_locks_out_prior_acceptance()
    {
        var probe = new QuoteCommitProbe();
        await using var h = await Seed(probe);
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        var owner = DirectOwner(h, f.Fixture, evidence: f.Source);
        var key = Guid.NewGuid();
        var c = AcceptanceApi(owner, key, f.Issued.IssuedTag);
        var accept = await AcceptancePlan(f, c);
        f.Source.Reply("REVOKE_ACCEPTANCE", f.Issued.IssuedAt);
        AcceptanceRefusal(c, await c.Evidence(f.Root, f.Query, default), 409);
        f.Source.Reply("REJECT", f.Issued.IssuedAt);
        var vote = f.Source.Value!;
        f.Source.Value = vote with { Reference = vote.Reference with { Purpose = "ACCEPT" } };
        AcceptanceRefusal(c, await c.Evidence(f.Root, f.Query, default), 422);
        f.Source.Value = vote;
        var plan = await AcceptancePlan(f, c);
        var body = plan.Request;
        AcceptanceRefusal(c, await c.Accept(f.Root, 1, body with { Evidence = null! }, default), 422);
        AcceptanceRefusal(c, await c.Accept(f.Root, 1, body with { Evidence = vote with { ReceivedAt = vote.ReceivedAt.AddTicks(10) } }, default), 412);
        Assert.Equal("NOT_OBSERVED", AcceptanceData<JsonElement>(c, await c.Check(f.Root, 1, body, default)).GetProperty("knowledge").GetString());
        await AssertNoDecision(h);
        probe.Armed = true;
        Assert.Contains("OPERATIONS_OUTCOME_UNKNOWN", AcceptanceRefusal(c, await c.Accept(f.Root, 1, body, default), 503));
        Assert.Equal(2, probe.Attempts);
        var receipt = AcceptanceData<JsonElement>(c, await c.Accept(f.Root, 1, body, default));
        await SampleAction("reject", receipt);
        Assert.Equal("REJECTED", receipt.GetProperty("status").GetString());
        Assert.Equal(key, receipt.GetProperty("commandKey").GetGuid());
        Assert.True(JsonElement.DeepEquals(receipt, JsonSerializer.SerializeToElement(await owner.RecoverCommand(key, default), JsonSerializerOptions.Web)));
        Assert.Contains("COMMAND_KEY_REUSED", AcceptanceRefusal(c, await c.Accept(f.Root, 1, accept.Request, default), 409));
        var late = AcceptanceApi(owner, Guid.NewGuid(), accept.ControlTag);
        AcceptanceRefusal(late, await late.Accept(f.Root, 1, accept.Request, default), 412);
        Assert.Equal(1, await UseReceiptCount(h));
        Assert.True(await h.Db.Database.SqlQuery<bool>($"""
            SELECT (SELECT count(*) FROM cp6_quote_v1.customer_decisions WHERE tenant_id={h.Tenant} AND action='REJECT')=1
              AND NOT EXISTS(SELECT FROM cp6_quote_v1.active_acceptances WHERE tenant_id={h.Tenant})
              AND NOT EXISTS(SELECT FROM cp6_quote_v1.outbox WHERE tenant_id={h.Tenant}) AS "Value"
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411B_Revoke_preserves_original_fact_and_recovery_without_new_use()
    {
        await using var h = await Seed();
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        var owner = DirectOwner(h, f.Fixture, evidence: f.Source);
        var c = AcceptanceApi(owner, Guid.NewGuid(), f.Issued.IssuedTag);
        var plan = await AcceptancePlan(f, c);
        var first = AcceptanceData<QuoteAcceptanceReceiptV1>(c, await c.Accept(f.Root, 1, plan.Request, default));
        f.Source.Reply("REVOKE_ACCEPTANCE", first.RecordedAt.AddTicks(10));
        var stop = AcceptanceApi(owner, Guid.NewGuid(), first.ControlTag);
        var request = (await AcceptancePlan(f, stop)).Request;
        var original = f.Source.Value;
        f.Source.Value = null;
        AcceptanceRefusal(stop, await stop.Accept(f.Root, 1, request, default), 422);
        f.Source.Value = original;
        var response = AcceptanceData<JsonElement>(stop, await stop.Accept(f.Root, 1, request, default));
        await SampleAction("revoke", response);
        Assert.Equal("WITHDRAWN", response.GetProperty("status").GetString());
        Assert.NotEqual(first.DecisionId, response.GetProperty("decisionId").GetGuid());
        Assert.Equal(first, Assert.Single(await owner.AcceptanceHistory(f.Root, 1, default)));
        Assert.Equal(first, await owner.RecoverCommand(first.CommandKey, default));
        Assert.Equal(first, AcceptanceData<QuoteAcceptanceReceiptV1>(c, await c.Accept(f.Root, 1, plan.Request, default)));
        Assert.Equal("UNKNOWN", (await owner.CurrentAcceptance(f.Root, 1, default)).Knowledge);
        Assert.Equal(2, await UseReceiptCount(h));
        Assert.True(await h.Db.Database.SqlQuery<bool>($"""
            SELECT (SELECT count(*) FROM cp6_quote_v1.customer_decisions WHERE tenant_id={h.Tenant})=2
              AND (SELECT count(*) FROM cp6_quote_v1.acceptance_facts WHERE tenant_id={h.Tenant})=1
              AND NOT EXISTS(SELECT FROM cp6_quote_v1.active_acceptances WHERE tenant_id={h.Tenant}) AS "Value"
            """).SingleAsync());
    }

    private static async Task SampleAction(string name, object value)
    {
        if (Environment.GetEnvironmentVariable("WP0411_SAMPLES") is { } samples)
            await File.WriteAllTextAsync(Path.Combine(samples, name + ".json"),
                JsonSerializer.Serialize(value, JsonSerializerOptions.Web));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411B_Expired_and_frozen_still_allows_real_rejection_with_final_rollback()
    {
        var clock = new QuoteWriteProbe();
        await using var h = await Seed(clock);
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        var ws = UseWorkspace(h, h.Db, f.Fixture.Quote.Protection);
        await ApplyUseStatus(ws, await PrepareUseStatus(ws, f.Fixture.Quote.Body.Customer!.Id, "FROZEN"), Guid.NewGuid());
        var end = f.Fixture.Seal.State.Body.ValidUntilUtc!.Value;
        var at = end.AddMinutes(1).AddTicks(-(end.Ticks % 10));
        clock.FinalClock = at;
        f.Source.Expires = at.AddHours(1);
        f.Source.Reply("REJECT", at.AddSeconds(-1));
        f.Fixture.Quote.Host.IsCurrent = false;
        var owner = DirectOwner(h, f.Fixture, evidence: f.Source);
        var c = AcceptanceApi(owner, Guid.NewGuid(), f.Issued.IssuedTag);
        var plan = await AcceptancePlan(f, c);
        clock.Omit = "cp6_quote_v1.customer_decisions";
        AcceptanceRefusal(c, await c.Accept(f.Root, 1, plan.Request, default), 503);
        await AssertNoDecision(h);
        clock.Omit = null;
        var stop = AcceptanceData<QuoteActionReceiptV1>(c, await c.Accept(f.Root, 1, plan.Request, default));
        Assert.Equal("REJECTED", stop.Status);
        Assert.Equal(at, stop.RecordedAt);
        Assert.True(stop.RecordedAt > end);
        Assert.Equal(1, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411B_Company_withdrawal_draft_has_scope_and_exact_control()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer);
        var owner = f.Quote.Owner;
        var id = f.Quote.Root;
        var tag = $"\"QTN-CONTROL:{id:D}:1:1\"";
        var key = Guid.NewGuid();
        var c = AcceptanceApi(owner, key, tag);
        var missing = AcceptanceRefusal(c, await c.Withdraw(id, 9, new("公司决定撤回"), default), 404);
        Assert.Equal(missing, AcceptanceRefusal(c, await c.Withdraw(id, 1, new("公司决定撤回"), default), 404));
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "control");
        var other = AcceptanceApi(owner, key, tag.Replace(id.ToString("D"), Guid.NewGuid().ToString("D")));
        AcceptanceRefusal(other, await other.Withdraw(id, 1, new("公司决定撤回"), default), 412);
        Assert.Equal("NOT_OBSERVED", AcceptanceData<JsonElement>(c, await c.CheckWithdraw(id, 1, new("公司决定撤回"), default)).GetProperty("knowledge").GetString());
        var saved = AcceptanceData<QuoteActionReceiptV1>(c, await c.Withdraw(id, 1, new("公司决定撤回"), default));
        await SampleAction("withdraw", saved);
        Assert.Equal(("WITHDRAWN", "WITHDRAW"), (saved.Status, saved.Action));
        Assert.Equal(saved, await owner.RecoverCommand(key, default));
        Assert.Equal(saved, AcceptanceData<QuoteActionReceiptV1>(c, await c.Withdraw(id, 1, new("公司决定撤回"), default)));
        Assert.Contains("COMMAND_KEY_REUSED", AcceptanceRefusal(c, await c.Withdraw(id, 1, new("换了理由"), default), 409));
        Assert.Equal(0, await UseReceiptCount(h));
        var next = AcceptanceApi(owner, key, f.Seal.ETag);
        Assert.Contains("COMMAND_KEY_REUSED", AcceptanceRefusal(next, await next.Negotiate(id, 1, new("协商"), default), 409));
        var menu = await h.Db.Sys_Menus.SingleAsync(x => x.MenuKey == FormalQuoteOwnerV1.Resource);
        Assert.True(await h.Db.Sys_RoleActions.Where(r => r.MenuId == menu.MenuId && r.ActionCode == "negotiate")
            .ExecuteUpdateAsync(update => update.SetProperty(r => r.ActionCode, "inactive-negotiate")) > 0);
        var fresh = AcceptanceApi(owner, Guid.NewGuid(), f.Seal.ETag);
        Assert.Equal(missing, AcceptanceRefusal(fresh, await fresh.Negotiate(id, 1, new("协商"), default), 404));
        var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.ExecuteAsync(f.Quote.Command(f.Seal, "REVISE")));
        Assert.Equal(404, denied.Status);
        Assert.Equal(f.Seal.ETag, (await owner.ReadAsync(id)).ETag);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411B_Negotiate_after_rejection_reviews_new_price_and_retains_old_seal()
    {
        await using var h = await Seed();
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        var owner = DirectOwner(h, f.Fixture, evidence: f.Source);
        var q = f.Fixture.Quote;
        var first = f.Fixture.Seal;
        var c = AcceptanceApi(owner, Guid.NewGuid(), f.Issued.IssuedTag);
        f.Source.Reply("REJECT", f.Issued.IssuedAt);
        var plan = await AcceptancePlan(f, c);
        var refusal = AcceptanceData<QuoteActionReceiptV1>(c, await c.Accept(f.Root, 1, plan.Request, default));
        var key = Guid.NewGuid();
        var next = AcceptanceApi(owner, key, first.ETag);
        var start = AcceptanceData<QuoteActionReceiptV1>(next, await next.Negotiate(f.Root, 1, new("重新商定单价"), default));
        await SampleAction("negotiate", start);
        Assert.Equal(start, await owner.RecoverCommand(key, default));
        var again = AcceptanceApi(owner, Guid.NewGuid(), first.ETag);
        Assert.Contains("DRAFT_ALREADY_IN_PROGRESS", AcceptanceRefusal(again, await again.Negotiate(f.Root, 1, new("重新商定单价"), default), 409));
        var draft = await owner.ReadAsync(f.Root);
        Assert.Equal(("DRAFT", 1L, start.DraftTag), (draft.State.Phase, draft.State.VersionNo, draft.ETag));
        Assert.Null(draft.State.Review);
        Assert.Equal(Digest(first.State), draft.State.ParentDigest);
        var line = q.Host.Sources.Lines.Single();
        var price = line.Price! with { UnitPrice = "29", Reference = line.Price!.Reference with { Version = "2", Digest = Digest("再谈新价") } };
        await q.Host.Change(h.Db, q.Host.Sources with { Lines = [line with { Price = price }] });
        var lines = q.Body.Lines.Select(x => x with { UnitPrice = "29", PriceRef = price.Reference }).ToArray();
        var saved = await SaveOffer(q with { Created = draft, Body = q.Body with { Lines = lines } });
        // 工程结论精确绑定正文摘要，改价后不能沿用原版的结论。
        var stale = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.ExecuteAsync(q.Command(saved, "SUBMIT") with { Engineering = q.Technical }));
        Assert.Equal("OBJECT_FORBIDDEN", stale.Message);
        var selected = await owner.SelectAsync(f.Root, saved.ETag, saved.State.Body);
        var finding = new EngineeringQuoteFindingV1(selected.Subject, q.Technical.Policy, q.Clock.Now.AddHours(2),
            "NOT_APPLICABLE", null, null);
        var proof = await RealEngineering(h, q.Clock).SubmitAsync(new(Guid.NewGuid(), q.Technical.Finding, "新价重新核验", Finding: finding));
        var review = await owner.ExecuteAsync(q.Command(saved, "SUBMIT") with { Engineering = q.Technical with { Finding = proof.Reference } });
        var seal = await f.Fixture.Approve(review);
        Assert.Equal(2, seal.State.VersionNo);
        Assert.Equal(1, seal.State.Version!.Content.ParentVersion);
        Assert.NotEqual(first.State.Version!.Content.Totals.Net, seal.State.Version.Content.Totals.Net);
        Assert.Equal(refusal, await owner.RecoverCommand(refusal.CommandKey, default));
        Assert.Equal(Digest(first.State), Digest((await owner.ReadAsync(f.Root, 1)).State));
        Assert.Equal(1, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411B_Withdraw_then_issue_and_accept_successor_preserves_first_history()
    {
        await using var h = await Seed();
        var templates = new TemplateFixture();
        var first = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), templates);
        var q = first.Fixture.Quote;
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "control");
        var withdraw = AcceptanceApi(q.Owner, Guid.NewGuid(), first.Issued.IssuedTag);
        var stop = AcceptanceData<QuoteActionReceiptV1>(withdraw,
            await withdraw.Withdraw(q.Root, 1, new("撤回原报价后重新协商"), default));
        Assert.Equal("WITHDRAWN", stop.Status);
        var control = await q.Owner.ControlHistory(q.Root, 1, default);
        Assert.Equal(stop, Assert.Single(await q.Owner.CustomerHistory(q.Root, 1, default)));

        var next = AcceptanceApi(q.Owner, Guid.NewGuid(), first.Fixture.Seal.ETag);
        var start = AcceptanceData<QuoteActionReceiptV1>(next, await next.Negotiate(q.Root, 1, new("重新协商"), default));
        var draft = await q.Owner.ReadAsync(q.Root);
        Assert.Equal(start.DraftTag, draft.ETag);
        var saved = await SaveOffer(q with { Created = draft });
        var review = await q.Owner.ExecuteAsync(q.Command(saved, "SUBMIT") with { Engineering = q.Technical });
        var seal = await first.Fixture.Approve(review);
        Assert.Equal(2, seal.State.VersionNo);
        Assert.Equal(1, seal.State.Version!.Content.ParentVersion);

        var list = DocumentController(q, Guid.NewGuid(), seal.ETag, templates);
        var options = DocumentData<QuoteTemplateReadV1>(await list.Templates(q.Root, new(2), default), list);
        var preview = DocumentController(q, Guid.NewGuid(), options.ControlTag, templates);
        var plan = DocumentData<QuotePreviewCheckV1>(await preview.IssuePreview(q.Root, 2,
            new(options.Templates.Single(), options.PreviousPlanId, false), default), preview).Plan!;
        var issue = DocumentController(q, Guid.NewGuid(), plan.ControlTag, templates);
        var issued = DocumentData<QuoteIssuedV1>(await issue.Issue(q.Root, 2, IssueInput(plan), default), issue);
        Assert.NotEqual(first.Issued.DocumentId, issued.DocumentId);
        var doc = DocumentData<QuotePublicDocumentV1>(await issue.VersionDocument(q.Root, 2, default), issue);
        var basis = QuoteAcceptanceStoreV1.Basis(seal.State.Version, doc);
        // 仅模拟客户对第二版签发文件的独立整版答复。
        var source = new CustomerReply(new(new("CustomerEvidenceOwner", Guid.NewGuid(), "1", Digest(basis), "ACCEPT"),
            basis, Guid.NewGuid(), "ACCEPT", "WHOLE_VERSION", false, issued.IssuedAt, issued.IssuedAt));
        var owner = DirectOwner(h, first.Fixture with { Seal = seal }, evidence: source);
        var c = AcceptanceApi(owner, Guid.NewGuid(), issued.IssuedTag);
        var read = AcceptanceData<QuoteEvidenceReadV1>(c, await c.Evidence(q.Root, new(2, source.Value!.Reference.Id), default));
        var decision = AcceptanceData<QuoteAcceptancePlanV1>(c, await c.Preview(q.Root, 2, new(read), default));
        var accepted = AcceptanceData<QuoteAcceptanceReceiptV1>(c, await c.Accept(q.Root, 2, decision.Request, default));
        Assert.Equal((2L, "ACCEPTED"), (accepted.VersionNo, accepted.Status));
        Assert.Equal(accepted, Assert.Single(await owner.CustomerHistory(q.Root, 2, default)));
        Assert.Equal(Digest(first.Fixture.Seal.State), Digest((await owner.ReadAsync(q.Root, 1)).State));
        Assert.Equal(control, await owner.ControlHistory(q.Root, 1, default));
        Assert.Equal(stop, Assert.Single(await owner.CustomerHistory(q.Root, 1, default)));
        Assert.Equal(stop, await owner.RecoverCommand(stop.CommandKey, default));
        Assert.Equal(first.Issued, await owner.RecoverCommand(first.Issued.CommandKey, default));
    }

    [CurrentPermissionPostgresFact]
    public Task WP0411B_Acceptance_wins_before_withdrawal() => AcceptanceWithdrawal(true);

    [CurrentPermissionPostgresFact]
    public Task WP0411B_Withdrawal_wins_before_acceptance() => AcceptanceWithdrawal(false);

    private async Task AcceptanceWithdrawal(bool acceptFirst)
    {
        var hold = new HoldUseCommit();
        await using var h = await Seed(hold);
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "control");
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await h.Db.Database.OpenConnectionAsync();
        await other.Database.OpenConnectionAsync();
        var lead = DirectOwner(h, f.Fixture, evidence: f.Source);
        var follow = DirectOwner(h with { Db = other }, f.Fixture, evidence: f.Source);
        var accept = AcceptanceApi(acceptFirst ? lead : follow, Guid.NewGuid(), f.Issued.IssuedTag);
        var stop = AcceptanceApi(acceptFirst ? follow : lead, Guid.NewGuid(), f.Issued.IssuedTag);
        var plan = await AcceptancePlan(f, accept);
        Task<IActionResult> Accept() => accept.Accept(f.Root, 1, plan.Request, default);
        Task<IActionResult> Withdraw() => stop.Withdraw(f.Root, 1, new("公司撤回报价"), default);
        hold.Enabled = true;
        var first = acceptFirst ? Accept() : Withdraw();
        Task<IActionResult> second;
        try
        {
            if (await Task.WhenAny(hold.Staged.Task, first) == first) await first;
            Assert.True(hold.Staged.Task.IsCompleted);
            second = acceptFirst ? Withdraw() : Accept();
            await WaitForQuoteWriter(observer, ((NpgsqlConnection)h.Db.Database.GetDbConnection()).ProcessID,
                ((NpgsqlConnection)other.Database.GetDbConnection()).ProcessID, "transactionid");
        }
        finally { hold.Release.TrySetResult(); }
        var saved = AcceptanceData<JsonElement>(acceptFirst ? accept : stop, await first);
        Assert.Equal(acceptFirst ? "ACCEPTED" : "WITHDRAWN", saved.GetProperty("status").GetString());
        var rejected = Assert.IsType<ObjectResult>(await second);
        Assert.True(rejected.StatusCode is 409 or 412, JsonSerializer.Serialize(rejected.Value));
        if (acceptFirst)
        {
            var company = AcceptanceApi(lead, Guid.NewGuid(), saved.GetProperty("controlTag").GetString()!);
            Assert.Contains("CUSTOMER_REVOCATION_REQUIRED",
                AcceptanceRefusal(company, await company.Withdraw(f.Root, 1, new("公司撤回报价"), default), 409));
        }
        else
        {
            var check = AcceptanceData<QuoteAcceptanceCheckV1>(accept, await accept.Check(f.Root, 1, plan.Request, default));
            Assert.Equal("ACCEPTANCE_PLAN_SUPERSEDED", check.Reason);
        }
        Assert.Equal(acceptFirst ? 2 : 1, await UseReceiptCount(h));
    }


    [CurrentPermissionPostgresFact]
    public Task WP0411B_Seal_first_refuses_issued_predecessor_then_withdraws() => WithdrawSealRace(false);

    [CurrentPermissionPostgresFact]
    public Task WP0411B_Withdrawal_first_allows_approved_successor_to_seal() => WithdrawSealRace(true);

    [CurrentPermissionPostgresFact]
    public async Task WP0411B_Unproven_alone_cannot_replace_but_later_customer_revocation_can()
    {
        var visibility = new IncompleteAdoptions();
        await using var h = await Seed(visibility);
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        var q = f.Fixture.Quote;
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "acceptance-fact.correct");
        var source = new AssessmentFixture();
        var owner = DirectOwner(h, f.Fixture, evidence: f.Source, assessments: source);
        var c = AcceptanceApi(owner, Guid.NewGuid(), f.Issued.IssuedTag);
        var input = (await AcceptancePlan(f, c)).Request;
        var first = AcceptanceData<QuoteAcceptanceReceiptV1>(c, await c.Accept(f.Root, 1, input, default));
        var second = await Correct(owner, await CorrectionPlan(owner, first, source.Prepare(f, first, first.Fact, false)));
        Assert.Equal("CURRENT_EFFECT_WITHDRAWN", second.CommercialEffect);
        var tag = second.ControlTag;
        var next = AcceptanceApi(owner, Guid.NewGuid(), f.Fixture.Seal.ETag);
        var start = AcceptanceData<QuoteActionReceiptV1>(next, await next.Negotiate(f.Root, 1, new("协商新条件"), default));
        var draft = await owner.ReadAsync(f.Root);
        Assert.Equal(start.DraftTag, draft.ETag);
        var saved = await SaveOffer(q with { Created = draft });
        var review = await owner.ExecuteAsync(q.Command(saved, "SUBMIT") with { Engineering = q.Technical });
        var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Fixture.Approve(review));
        Assert.Equal("ACCEPTANCE_TERMINATION_UNPROVEN", denied.Message);
        var approved = await owner.ReadAsync(f.Root);
        Assert.Equal("APPROVED", approved.State.Phase);
        Assert.Equal(1, approved.State.VersionNo);
        var cancel = AcceptanceApi(owner, Guid.NewGuid(), tag);
        f.Source.Reply("REVOKE_ACCEPTANCE", first.RecordedAt.AddTicks(10));
        var request = (await AcceptancePlan(f, cancel)).Request;
        var stop = AcceptanceData<QuoteActionReceiptV1>(cancel, await cancel.Accept(f.Root, 1, request, default));
        Assert.Equal("WITHDRAWN", stop.Status);
        visibility.Hide = true;
        var missing = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => SealOffer(q, approved));
        Assert.Equal("QUOTE_ADOPTIONS_UNPROVEN", missing.Message);
        visibility.Hide = false;
        var third = await Correct(owner, await CorrectionPlan(owner, first, source.Prepare(f, first, second.Fact, true)));
        Assert.Equal(("HISTORICAL_ONLY", stop.ControlTag), (third.CommercialEffect, third.ControlTag));
        var seal = await SealOffer(q, approved);
        Assert.Equal(2, seal.State.VersionNo);
        var fourth = await Correct(owner, await CorrectionPlan(owner, first, source.Prepare(f, first, third.Fact, true)));
        Assert.Equal(("HISTORICAL_ONLY", stop.ControlTag), (fourth.CommercialEffect, fourth.ControlTag));
        // 合法后继实际签发和接受。隔离探针随后仅对祖先读取遮去独立停止，模拟旧系统遗留的争议。
        var templates = new TemplateFixture();
        var list = DocumentController(q, Guid.NewGuid(), seal.ETag, templates);
        var options = DocumentData<QuoteTemplateReadV1>(await list.Templates(q.Root, new(2), default), list);
        var preview = DocumentController(q, Guid.NewGuid(), options.ControlTag, templates);
        var plan = DocumentData<QuotePreviewCheckV1>(await preview.IssuePreview(q.Root, 2,
            new(options.Templates.Single(), options.PreviousPlanId, false), default), preview).Plan!;
        var issue = DocumentController(q, Guid.NewGuid(), plan.ControlTag, templates);
        var issued = DocumentData<QuoteIssuedV1>(await issue.Issue(q.Root, 2, IssueInput(plan), default), issue);
        var doc = DocumentData<QuotePublicDocumentV1>(await issue.VersionDocument(q.Root, 2, default), issue);
        var basis = QuoteAcceptanceStoreV1.Basis(seal.State.Version!, doc);
        var reply = new CustomerReply(new(new("CustomerEvidenceOwner", Guid.NewGuid(), "1", Digest(basis), "ACCEPT"),
            basis, Guid.NewGuid(), "ACCEPT", "WHOLE_VERSION", false, issued.IssuedAt, issued.IssuedAt));
        var newer = DirectOwner(h, f.Fixture with { Seal = seal }, evidence: reply);
        var consumer = AcceptanceApi(newer, Guid.NewGuid(), issued.IssuedTag);
        var read = AcceptanceData<QuoteEvidenceReadV1>(consumer, await consumer.Evidence(q.Root, new(2, reply.Value!.Reference.Id), default));
        var permission = AcceptanceData<QuoteAcceptancePlanV1>(consumer, await consumer.Preview(q.Root, 2, new(read), default));
        var accepted = AcceptanceData<QuoteAcceptanceReceiptV1>(consumer, await consumer.Accept(q.Root, 2, permission.Request, default));
        Assert.Equal("KNOWN", (await newer.CurrentAcceptance(q.Root, 2, default)).Knowledge);
        visibility.HideTermination = true;
        var repair = await CorrectionPlan(owner, first, source.Prepare(f, first, fourth.Fact, true));
        Assert.True(repair.Read.Disputed);
        Assert.False(repair.CanRestoreCurrent);
        var fifth = await Correct(owner, repair);
        Assert.Equal(("HISTORICAL_ONLY", stop.ControlTag), (fifth.CommercialEffect, fifth.ControlTag));
        Assert.Equal("UNKNOWN", (await newer.CurrentAcceptance(q.Root, 2, default)).Knowledge);
        var vault = new QuoteIssueStoreV1(h.Db, ScopeEnvironment, "REAL", q.Protection);
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            Assert.Equal(accepted.DecisionId, (await new QuoteAcceptanceStoreV1(h.Db, ScopeEnvironment, vault).Active(q.Root, default))!.Decision);
            Assert.Null(await new QuoteFactImpactV1(h.Db, ScopeEnvironment, vault)
                .HoldCurrent(new(h.Db, ScopeEnvironment, "REAL", q.Protection), accepted, default));
            await tx.RollbackAsync();
        }
        visibility.HideTermination = false;
        Assert.Equal(accepted, await newer.RecoverCommand(accepted.CommandKey, default));
        Assert.Equal(first, await owner.RecoverCommand(first.CommandKey, default));
        Assert.Equal(stop, await owner.RecoverCommand(stop.CommandKey, default));
    }

    private sealed class IncompleteAdoptions : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        internal bool Hide;
        internal bool HideTermination;
        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader>>
            ReaderExecutingAsync(System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
                Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader> result,
                CancellationToken ct = default)
        {
            if (HideTermination && command.CommandText.Contains("s.action='REVOKE_ACCEPTANCE'"))
                command.CommandText = command.CommandText.Replace("s.action='REVOKE_ACCEPTANCE'", "FALSE");
            if (HideTermination && command.CommandText.Contains("audit_json->>'action' IN ('REJECT','REVOKE_ACCEPTANCE','WITHDRAW')"))
                command.CommandText = command.CommandText.Replace("audit_json->>'action' IN ('REJECT','REVOKE_ACCEPTANCE','WITHDRAW')", "FALSE");
            if (Hide && command.CommandText.Contains("count(*)") && command.CommandText.Contains("object_ids[3]") &&
                command.Parameters.Cast<System.Data.Common.DbParameter>().Any(p => p.Value as string == "Main.Erp.QuoteSources.v1"))
                command.CommandText = command.CommandText.Replace("count(*)", "0::bigint");
            return ValueTask.FromResult(result);
        }
    }

    private sealed class BeforeSuccessor : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        internal bool Armed;
        internal Action? AfterRoot;
        internal readonly TaskCompletionSource Held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<int> NonQueryExecutedAsync(System.Data.Common.DbCommand command,
            Microsoft.EntityFrameworkCore.Diagnostics.CommandExecutedEventData eventData, int result, CancellationToken ct = default)
        {
            if (AfterRoot != null && command.Parameters.Cast<System.Data.Common.DbParameter>().Any(p =>
                p.Value is string address && address.StartsWith("formal-quote/") && address.Contains("/root/")))
            {
                AfterRoot();
                AfterRoot = null;
            }
            if (Armed && command.Parameters.Cast<System.Data.Common.DbParameter>().Any(p =>
                p.Value is string address && address.StartsWith("formal-quote/") && address.Contains("/offer-business/")))
            {
                Armed = false;
                Held.TrySetResult();
                await Release.Task.WaitAsync(TimeSpan.FromSeconds(15), ct);
            }
            return result;
        }
    }

    private async Task WithdrawSealRace(bool withdrawFirst)
    {
        var hold = new BeforeSuccessor();
        await using var h = await Seed(hold);
        var initial = true;
        async Task<QuoteReceiptV1> Prepare(DemoQuote q, QuoteReceiptV1 approved)
        {
            if (!initial) return approved;
            initial = false;
            return await SealOffer(q, approved);
        }
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: Prepare), new());
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "control");
        var q = f.Fixture.Quote;
        var draft = await q.Owner.ExecuteAsync(q.Command(f.Fixture.Seal, "REVISE"));
        var saved = await SaveOffer(q with { Created = draft });
        var review = await q.Owner.ExecuteAsync(q.Command(saved, "SUBMIT") with { Engineering = q.Technical });
        var approved = await f.Fixture.Approve(review);
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await h.Db.Database.OpenConnectionAsync();
        await other.Database.OpenConnectionAsync();
        var follow = DirectOwner(h with { Db = other }, f.Fixture, evidence: f.Source);
        var c = AcceptanceApi(withdrawFirst ? q.Owner : follow, Guid.NewGuid(), f.Issued.IssuedTag);
        Task<IActionResult> Stop() => c.Withdraw(f.Root, 1, new("终结尚未接受的报价"), default);
        Task<QuoteReceiptV1> Seal() => SealOffer(q with { Owner = withdrawFirst ? follow : q.Owner }, approved);
        var clock = q.Clock.Now;
        // 封存先取锁时让原版在根内越过期限。到期不能替代真实的撤回。
        if (!withdrawFirst) hold.AfterRoot = () => q.Clock.Now = f.Fixture.Seal.State.Body.ValidUntilUtc!.Value.AddSeconds(1);
        hold.Armed = true;
        var stop = withdrawFirst ? Stop() : null;
        var seal = withdrawFirst ? null : Seal();
        Task lead = (Task?)stop ?? seal!;
        try
        {
            if (await Task.WhenAny(lead, hold.Held.Task) == lead) await lead;
            Assert.True(hold.Held.Task.IsCompleted);
            stop ??= Stop();
            seal ??= Seal();
            await WaitForQuoteWriter(observer, ((NpgsqlConnection)h.Db.Database.GetDbConnection()).ProcessID,
                ((NpgsqlConnection)other.Database.GetDbConnection()).ProcessID, "");
        }
        finally { hold.Release.TrySetResult(); }
        Assert.Equal("WITHDRAWN", AcceptanceData<QuoteActionReceiptV1>(c, await stop).Status);
        if (!withdrawFirst)
        {
            var failure = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => seal);
            Assert.Equal("QUOTE_WITHDRAWAL_REQUIRED", failure.Message);
            Assert.True(q.Clock.Now > f.Fixture.Seal.State.Body.ValidUntilUtc);
            q.Clock.Now = clock;
            Assert.Equal(approved.ETag, (await q.Owner.ReadAsync(f.Root)).ETag);
            seal = Seal();
        }
        Assert.Equal(2, (await seal).State.VersionNo);
    }

    [CurrentPermissionPostgresFact]
    public Task WP0411B_Two_orders_before_stop_keep_original_responsibility() => AdoptionRace(true);

    [CurrentPermissionPostgresFact]
    public Task WP0411B_Stop_before_second_adoption_blocks_effect_even_without_delivery() => AdoptionRace(false);

    private sealed class MissingSecondImpact(string expectedOwner = "Main.Erp.OrderSourceStopped.v1") : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        internal int Count;
        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> NonQueryExecutingAsync(
            System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result, CancellationToken ct = default)
        {
            if (command.CommandText.Contains("INSERT INTO cp6_main_owner_v1.operations") &&
                command.Parameters.Cast<System.Data.Common.DbParameter>().Any(p => p.Value as string == expectedOwner)
                && ++Count == 2)
                return ValueTask.FromResult(Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>.SuppressWithResult(1));
            return ValueTask.FromResult(result);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411B_Second_impact_missing_rolls_back_stop_then_preserves_each_simulated_order()
    {
        var fault = new MissingSecondImpact();
        await using var h = await Seed(fault);
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        var owner = DirectOwner(h, f.Fixture, evidence: f.Source);
        var c = AcceptanceApi(owner, Guid.NewGuid(), f.Issued.IssuedTag);
        var plan = await AcceptancePlan(f, c);
        var first = AcceptanceData<QuoteAcceptanceReceiptV1>(c, await c.Accept(f.Root, 1, plan.Request, default));
        var protection = f.Fixture.Quote.Protection;
        var vault = new QuoteIssueStoreV1(h.Db, ScopeEnvironment, "REAL", protection);
        var sources = new QuoteFactImpactV1(h.Db, ScopeEnvironment, vault);
        var orders = new[] { Guid.NewGuid(), Guid.NewGuid() };
        foreach (var order in orders)
        {
            // 订单、采用回执、已占配额都是隔离样本，只有报价门和停止影响走正式逻辑。
            await using var tx = await h.Db.Database.BeginTransactionAsync();
            var current = await sources.HoldCurrent(new(h.Db, ScopeEnvironment, "REAL", protection), first, default);
            Assert.NotNull(current);
            var receipt = Guid.NewGuid();
            var allocation = Guid.NewGuid();
            var originals = new
            {
                order = new { id = order, state = "DRAFT", first.QuoteId, first.VersionNo },
                receipt = new { id = receipt, first.DecisionId, first.Fact, first.UseKey },
                allocation = new { id = allocation, state = "COMMITTED", quantity = "0.5000" }
            };
            var digest = Digest(originals);
            await new MainOwnerOperationJournalV1(h.Db).Store("Fixture.QuoteOrders", "SIMULATED/1", order, h.User,
                MainOwnerOperationJournalV1.Encode(originals), originals, [order, receipt, allocation], new { digest }, default);
            var use = new QuoteFactImpactV1.Use(order, receipt, allocation, digest);
            await sources.Append(current with { Revision = current.Revision + 1, Orders = [.. current.Orders, use] }, h.User, default);
            await tx.CommitAsync();
        }
        async Task<string[]> Originals() => await h.Db.Database.SqlQuery<string>($"""
            SELECT encode(sha256(convert_to(to_jsonb(o)::text,'UTF8')),'hex') AS "Value"
            FROM cp6_main_owner_v1.operations o WHERE tenant_id={h.Tenant} AND owner='Fixture.QuoteOrders' ORDER BY operation_id
            """).ToArrayAsync();
        var before = await Originals();
        Assert.Equal(2, before.Length);
        f.Source.Reply("REVOKE_ACCEPTANCE", first.RecordedAt.AddTicks(10));
        var stop = AcceptanceApi(owner, Guid.NewGuid(), first.ControlTag);
        var input = (await AcceptancePlan(f, stop)).Request;
        Assert.Contains("TECHNICAL_RETRY", AcceptanceRefusal(stop, await stop.Accept(f.Root, 1, input, default), 503));
        Assert.Equal(2, fault.Count);
        Assert.Equal("ACCEPTED", (await owner.ControlHistory(f.Root, 1, default)).Status);
        Assert.True(await h.Db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_quote_v1.active_acceptances WHERE tenant_id={h.Tenant} AND decision_id={first.DecisionId})
              AND NOT EXISTS(SELECT FROM cp6_quote_v1.customer_decisions WHERE tenant_id={h.Tenant} AND action<>'ACCEPT')
              AND NOT EXISTS(SELECT FROM cp6_main_owner_v1.operations WHERE tenant_id={h.Tenant}
                AND owner IN ('Main.Erp.OrderSourceStopped.v1','Main.Erp.QuoteAction.v1')) AS "Value"
            """).SingleAsync());
        Assert.Equal(before, await Originals());
        var result = AcceptanceData<QuoteActionReceiptV1>(stop, await stop.Accept(f.Root, 1, input, default));
        Assert.Equal("WITHDRAWN", result.Status);
        Assert.Equal(before, await Originals());
        Assert.Equal(4, fault.Count);
        Assert.Equal(2, await UseReceiptCount(h));
    }

    private async Task AdoptionRace(bool adoptFirst)
    {
        var hold = new HoldUseCommit();
        await using var h = await Seed(hold);
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        var owner = DirectOwner(h, f.Fixture, evidence: f.Source);
        var c = AcceptanceApi(owner, Guid.NewGuid(), f.Issued.IssuedTag);
        var plan = await AcceptancePlan(f, c);
        var first = AcceptanceData<QuoteAcceptanceReceiptV1>(c, await c.Accept(f.Root, 1, plan.Request, default));
        f.Source.Reply("REVOKE_ACCEPTANCE", first.RecordedAt.AddTicks(10));
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await h.Db.Database.OpenConnectionAsync();
        await other.Database.OpenConnectionAsync();
        var second = DirectOwner(h with { Db = other }, f.Fixture, evidence: f.Source);
        var stop = AcceptanceApi(adoptFirst ? second : owner, Guid.NewGuid(), first.ControlTag);
        var input = (await AcceptancePlan(f, stop)).Request;
        // H07 尚未实施。隔离库模拟两份真实持久的来源原件，写方和停止方共享产品的报价根与同步判断。
        QuoteFactImpactV1 Sources(CP6Context db) => new(db, ScopeEnvironment, new(db, ScopeEnvironment, "REAL", f.Fixture.Quote.Protection));
        async Task<bool> Adopt(CP6Context db, Guid order)
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            var sources = Sources(db);
            var held = await sources.HoldCurrent(new(db, ScopeEnvironment, "REAL", f.Fixture.Quote.Protection), first, default);
            if (held == null) return false;
            var item = new QuoteFactImpactV1.Use(order, Guid.NewGuid(), Guid.NewGuid(), Digest(new { order, first.Fact }));
            await sources.Append(held with { Revision = held.Revision + 1, Orders = [.. held.Orders, item] }, h.User, default);
            await tx.CommitAsync();
            return true;
        }
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        Assert.True(await Adopt(other, a));
        async Task<string[]> Originals() => await observer.Database.SqlQuery<string>($"""
            SELECT encode(sha256(result_bytes),'hex') AS "Value" FROM cp6_main_owner_v1.operations
            WHERE tenant_id={h.Tenant} AND owner='Main.Erp.QuoteSources.v1' ORDER BY operation_id
            """).ToArrayAsync();
        var before = await Originals();
        Assert.Equal(2, before.Length);
        hold.Enabled = true;
        Task<IActionResult> Revoke() => stop.Accept(f.Root, 1, input, default);
        var adopt = adoptFirst ? Adopt(h.Db, b) : null;
        var revoke = adoptFirst ? null : Revoke();
        Task lead = (Task?)adopt ?? revoke!;
        try
        {
            if (await Task.WhenAny(hold.Staged.Task, lead) == lead) await lead;
            Assert.True(hold.Staged.Task.IsCompleted);
            adopt ??= Adopt(other, b);
            revoke ??= Revoke();
            var blocker = ((NpgsqlConnection)h.Db.Database.GetDbConnection()).ProcessID;
            await WaitForQuoteWriter(observer, blocker, ((NpgsqlConnection)other.Database.GetDbConnection()).ProcessID,
                adoptFirst ? "transactionid" : "advisory");
            Assert.True(await observer.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM pg_locks WHERE pid={blocker} AND locktype='advisory'
                    AND mode='ExclusiveLock' AND granted) AS "Value"
                """).SingleAsync());
        }
        finally { hold.Release.TrySetResult(); }
        var result = AcceptanceData<QuoteActionReceiptV1>(stop, await revoke);
        Assert.Equal(adoptFirst, await adopt);
        Assert.Equal("WITHDRAWN", result.Status);
        var after = await Originals();
        Assert.Equal(adoptFirst ? 3 : 2, after.Length);
        Assert.All(before, x => Assert.Contains(x, after));
        var impacts = await observer.Database.SqlQuery<Guid>($"""
            SELECT object_ids[4] AS "Value" FROM cp6_main_owner_v1.operations
            WHERE tenant_id={h.Tenant} AND owner='Main.Erp.OrderSourceStopped.v1'
            """).ToArrayAsync();
        Assert.Equal((adoptFirst ? new[] { a, b } : new[] { a }).Order(), impacts.Order());
        Assert.False(await Adopt(other, Guid.NewGuid()));
        Assert.Equal(first, await owner.RecoverCommand(first.CommandKey, default));
        Assert.Equal(2, await UseReceiptCount(h));
        Assert.Equal(result, AcceptanceData<QuoteActionReceiptV1>(stop, await Revoke()));
        var q = f.Fixture.Quote;
        var draft = await owner.ExecuteAsync(q.Command(f.Fixture.Seal, "REVISE"));
        var saved = await SaveOffer(q with { Created = draft });
        var review = await owner.ExecuteAsync(q.Command(saved, "SUBMIT") with { Engineering = q.Technical });
        var refusal = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Fixture.Approve(review));
        Assert.Equal("QUOTE_SOURCE_IN_USE", refusal.Message);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411A2_Ordinary_member_whole_quote_recovery_history_and_revoke()
    {
        await using var h = await Seed();
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        var group = "qa_group_" + Guid.NewGuid().ToString("N");
        var member = "qa_member_" + Guid.NewGuid().ToString("N");
        var grants = QuoteGroupGrants(group, member) + $"GRANT INSERT ON main_bp.use_receipts TO {group};" +
            $"GRANT DELETE ON cp6_quote_v1.active_acceptances TO {group};";
        await h.Db.Database.ExecuteSqlRawAsync(grants);
        await using var db = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await db.Database.OpenConnectionAsync();
        var change = $"SET ROLE {member}";
        await db.Database.ExecuteSqlRawAsync(change);
        try
        {
            var owner = DirectOwner(h with { Db = db }, f.Fixture, evidence: f.Source);
            var key = Guid.NewGuid();
            var c = AcceptanceApi(owner, key, f.Issued.IssuedTag);
            var plan = await AcceptancePlan(f, c);
            var body = plan.Request;
            var check = AcceptanceData<QuoteAcceptanceCheckV1>(c, await c.Check(f.Root, 1, body, default));
            Assert.Equal("NOT_OBSERVED", check.Knowledge);
            await AssertNoDecision(h);
            var result = AcceptanceData<QuoteAcceptanceReceiptV1>(c, await c.Accept(f.Root, 1, body, default));
            if (Environment.GetEnvironmentVariable("WP0411_SAMPLES") is { } samples)
                await File.WriteAllTextAsync(Path.Combine(samples, "acceptance.json"),
                    JsonSerializer.Serialize(result, JsonSerializerOptions.Web));
            Assert.Equal((key, "ACCEPTED", "PROVEN", 1L), (result.CommandKey, result.Status, result.Fact.Status, result.Fact.Revision));
            Assert.Equal(body, result.Request);
            Assert.Equal(result.DecisionId, result.Fact.DecisionId);
            Assert.NotEqual(f.Issued.DocumentId, result.DecisionId);
            Assert.Equal(result, AcceptanceData<QuoteAcceptanceReceiptV1>(c, await c.Accept(f.Root, 1, body, default)));
            var q = f.Fixture.Quote with { Owner = owner };
            var recovery = OfferController(q, key, f.Issued.IssuedTag);
            Assert.Equal(result, DocumentData<QuoteAcceptanceReceiptV1>(await recovery.Recover(key, default), recovery));
            recovery.Request.QueryString = new("?includeDecisions=true");
            Assert.Equal(result, Assert.Single(DocumentData<QuoteAcceptanceReceiptV1[]>(
                await recovery.History(f.Root, new(1), default), recovery)));
            var current = AcceptanceData<QuoteCurrentReadV1>(c, await c.Current(f.Root, new(1), default));
            Assert.Equal(("KNOWN", "ACCEPTED", result.Fact), (current.Knowledge, current.Status, current.Fact));
            Assert.True(Hash(current.Proof));
            Assert.NotNull(current.ObservedAt);
            var changed = body with { Evidence = body.Evidence with { OccurredAt = body.Evidence.OccurredAt.AddSeconds(-1) } };
            Assert.Contains("COMMAND_KEY_REUSED", AcceptanceRefusal(c, await c.Accept(f.Root, 1, changed, default), 409));
            c.Request.Headers.IfMatch = f.Issued.ControlTag;
            Assert.Contains("COMMAND_KEY_REUSED", AcceptanceRefusal(c, await c.Accept(f.Root, 1, body, default), 409));
            var other = AcceptanceApi(owner, Guid.NewGuid(), f.Issued.IssuedTag);
            AcceptanceRefusal(other, await other.Accept(f.Root, 1, body, default), 409);
            Assert.Equal(2, await UseReceiptCount(h));
            Assert.True(await db.Database.SqlQuery<bool>($"""
                SELECT count(*)=1 AND NOT EXISTS (SELECT FROM cp6_quote_v1.outbox WHERE tenant_id={h.Tenant}) AS "Value"
                FROM cp6_quote_v1.customer_decisions d
                JOIN cp6_quote_v1.acceptance_facts f USING(tenant_id,quote_id,version_no,decision_id)
                JOIN cp6_quote_v1.active_acceptances a USING(tenant_id,quote_id,version_no,decision_id)
                JOIN cp6_quote_v1.controls c ON c.tenant_id=d.tenant_id AND c.quote_id=d.quote_id
                    AND c.version_no=d.version_no AND c.status='ACCEPTED'
                JOIN main_bp.use_receipts b ON b.tenant_id=d.tenant_id AND b.use_key=d.use_key
                JOIN cp6_main_owner_v1.operations o ON o.tenant_id=d.tenant_id AND o.owner='Main.Erp.QuoteAcceptance.v1'
                WHERE d.tenant_id={h.Tenant} AND d.decision_id={result.DecisionId} AND b.purpose='SALES_CONFIRM'
                    AND d.xmin=f.xmin AND d.xmin=a.xmin AND d.xmin=c.xmin AND d.xmin=b.xmin AND d.xmin=o.xmin
                """).SingleAsync());
            f.Source.Authorized = false;
            var unknown = AcceptanceData<QuoteCurrentReadV1>(c, await c.Current(f.Root, new(1), default));
            Assert.Equal("UNKNOWN", unknown.Knowledge);
            Assert.Null(unknown.ObservedAt);
            Assert.Null(unknown.Proof);
            Assert.Equal(result, DocumentData<QuoteAcceptanceReceiptV1>(await recovery.Recover(key, default), recovery));
            var original = f.Source.Value!;
            f.Source.Value = original with { Reference = original.Reference with { Owner = "Other" } };
            AssertIssueHidden(recovery, await recovery.Recover(key, default));
            f.Source.Value = original;
            f.Source.Visible = false;
            AssertIssueHidden(recovery, await recovery.Recover(key, default));
            AssertIssueHidden(recovery, await recovery.Recover(Guid.NewGuid(), default));
            f.Source.Visible = f.Source.Authorized = true;
            f.Source.Reply("REVOKE_ACCEPTANCE", result.RecordedAt.AddTicks(10));
            var cancel = AcceptanceApi(owner, Guid.NewGuid(), result.ControlTag);
            var cancelPlan = await AcceptancePlan(f, cancel);
            var stopped = AcceptanceData<QuoteActionReceiptV1>(cancel, await cancel.Accept(f.Root, 1, cancelPlan.Request, default));
            Assert.Equal(stopped, await owner.RecoverCommand(stopped.CommandKey, default));
            Assert.Equal(new object[] { result, stopped }, await owner.CustomerHistory(f.Root, 1, default));
            f.Source.Visible = false;
            var hidden = Assert.IsType<ObjectResult>(await recovery.Recover(stopped.CommandKey, default));
            var empty = Assert.IsType<ObjectResult>(await recovery.Recover(Guid.NewGuid(), default));
            Assert.Equal(404, hidden.StatusCode);
            Assert.Equal(JsonSerializer.Serialize(empty.Value), JsonSerializer.Serialize(hidden.Value));
            var revoke = $"REVOKE {group} FROM {member}";
            await h.Db.Database.ExecuteSqlRawAsync(revoke);
            Assert.False(await db.Database.SqlQueryRaw<bool>("""
                SELECT has_schema_privilege(current_user,'cp6_quote_v1','USAGE') AS "Value"
                """).SingleAsync());
        }
        finally { await db.Database.ExecuteSqlRawAsync("RESET ROLE"); }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411A2_Evidence_mismatch_and_late_expiry_refused_but_draft_preserves_preview()
    {
        var probe = new QuoteWriteProbe();
        await using var h = await Seed(probe);
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        var q = f.Fixture.Quote;
        var tag = f.Issued.IssuedTag;
        var key = Guid.NewGuid();
        var missing = AcceptanceApi(q.Owner, key, tag);
        AcceptanceRefusal(missing, await missing.Evidence(f.Root, f.Query, default), 503);
        Assert.Equal("UNKNOWN", AcceptanceData<QuoteCurrentReadV1>(missing, await missing.Current(f.Root, new(1), default)).Knowledge);
        var c = AcceptanceApi(DirectOwner(h, f.Fixture, evidence: f.Source), key, tag);
        var plan = await AcceptancePlan(f, c);
        var body = plan.Request;
        var e = body.Evidence;
        var basis = e.Basis;
        foreach (var wrong in new QuoteCustomerEvidenceV1?[] {
            null, e with { Coverage = "PARTIAL" }, e with { Amended = true }, e with { Action = "REJECT" },
            e with { CustomerActor = Guid.Empty }, e with { OccurredAt = f.Issued.IssuedAt.AddSeconds(-1) },
            e with { Reference = e.Reference with { Owner = "Other" } }, e with { Reference = e.Reference with { Version = "" } },
            e with { Reference = e.Reference with { Digest = null! } }, e with { Reference = null! },
            e with { Basis = basis with { Customer = Guid.NewGuid() } }, e with { Basis = basis with { Legal = "OTHER" } },
            e with { Basis = basis with { CommercialContentDigest = Digest("改价") } },
            e with { Basis = basis with { Document = basis.Document with { DocumentId = Guid.NewGuid() } } },
            e with { Basis = basis with { Document = basis.Document with { VersionNo = 2 } } },
            e with { Basis = basis with { Document = basis.Document with { ByteLength = 1 } } },
            e with { Basis = basis with { Document = basis.Document with { Sha256 = Digest("其他文件") } } } })
        {
            f.Source.Value = wrong;
            var response = Assert.IsType<ObjectResult>(await c.Accept(f.Root, 1, body, default));
            Assert.True(response.StatusCode is 404 or 409 or 412 or 422, JsonSerializer.Serialize(response.Value));
        }
        f.Source.Value = e;
        AcceptanceRefusal(c, await c.Accept(f.Root, 1, body with { Evidence = null! }, default), 422);
        f.Source.Held = false;
        Assert.IsType<ObjectResult>(await c.Accept(f.Root, 1, body, default));
        f.Source.Held = true;
        c.Request.Headers.IfMatch = tag.Replace(f.Root.ToString("D"), Guid.NewGuid().ToString("D"));
        AcceptanceRefusal(c, await c.Accept(f.Root, 1, body, default), 412);
        c.Request.Headers.IfMatch = tag;
        var end = f.Fixture.Seal.State.Body.ValidUntilUtc!.Value;
        FormalQuoteOwnerV1.RequireAcceptanceWindow(f.Issued.IssuedAt, end, end.AddTicks(-1));
        Assert.Equal("QUOTE_EXPIRED", Assert.Throws<OrderPriceCorrectionException>(() =>
            FormalQuoteOwnerV1.RequireAcceptanceWindow(f.Issued.IssuedAt, end, end)).Message);
        // PostgreSQL 的时钟粒度为微秒。取第一个不早于原期限的可表示时点，不截短报价本身。
        var databaseEnd = end.AddTicks((10 - end.Ticks % 10) % 10);
        probe.FinalClock = databaseEnd;
        Assert.Contains("QUOTE_EXPIRED", AcceptanceRefusal(c, await c.Accept(f.Root, 1, body, default), 409));
        probe.FinalClock = null;
        probe.Late = () => probe.FinalClock = databaseEnd;
        var late = Assert.IsType<ObjectResult>(await c.Accept(f.Root, 1, body, default));
        Assert.True(late.StatusCode is 409 or 412);
        Assert.NotNull(probe.FinalClock);
        probe.FinalClock = null;
        probe.Late = () => f.Source.Authorized = false;
        Assert.IsType<ObjectResult>(await c.Accept(f.Root, 1, body, default));
        Assert.False(f.Source.Authorized);
        probe.Late = null;
        f.Source.Authorized = true;
        await AssertNoDecision(h);
        // 后继草稿尚未封存，原版控制和已核实的整版预览仍有效，不能据此结束原编号。
        var draft = await q.Owner.ExecuteAsync(q.Command(f.Fixture.Seal, "REVISE"));
        Assert.Equal("NOT_OBSERVED", AcceptanceData<QuoteAcceptanceCheckV1>(c, await c.Check(f.Root, 1, body, default)).Knowledge);
        await AssertNoDecision(h);
        var accepted = AcceptanceData<QuoteAcceptanceReceiptV1>(c, await c.Accept(f.Root, 1, body, default));
        Assert.Equal(body, accepted.Request);
        Assert.Equal(draft.ETag, (await q.Owner.ReadAsync(f.Root)).ETag);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411A2_Draft_keeps_issued_version_available_for_evidence_acceptance_and_history()
    {
        await using var h = await Seed();
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        var q = f.Fixture.Quote;
        var draft = await q.Owner.ExecuteAsync(q.Command(f.Fixture.Seal, "REVISE"));
        Assert.Equal(("DRAFT", 1L), (draft.State.Phase, draft.State.VersionNo));
        // 在整版接受占用同版 SALES_CONFIRM 之前，单独核实独立伙伴用途仍要求当前工作头。
        var stale = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(q.Owner, DirectCommand(f.Fixture, "ACCEPT")));
        Assert.Equal("QUOTE_STALE", stale.Message);
        await AssertNoDecision(h);
        var owner = DirectOwner(h, f.Fixture, evidence: f.Source);
        var key = Guid.NewGuid();
        var c = AcceptanceApi(owner, key, f.Issued.IssuedTag);
        var plan = await AcceptancePlan(f, c);
        Assert.Equal(f.Issued.IssuedTag, plan.ControlTag);
        var accepted = AcceptanceData<QuoteAcceptanceReceiptV1>(c, await c.Accept(f.Root, 1, plan.Request, default));
        Assert.Equal(1L, accepted.VersionNo);
        Assert.Equal(draft.ETag, (await q.Owner.ReadAsync(f.Root)).ETag);
        var recovery = OfferController(q with { Owner = owner }, key, f.Issued.IssuedTag);
        Assert.Equal(accepted, DocumentData<QuoteAcceptanceReceiptV1>(await recovery.Recover(key, default), recovery));
        recovery.Request.QueryString = new("?includeDecisions=true");
        Assert.Equal(accepted, Assert.Single(DocumentData<QuoteAcceptanceReceiptV1[]>(
            await recovery.History(f.Root, new(1), default), recovery)));
        var current = AcceptanceData<QuoteCurrentReadV1>(c, await c.Current(f.Root, new(1), default));
        Assert.Equal(("KNOWN", "ACCEPTED", accepted.Fact), (current.Knowledge, current.Status, current.Fact));
        // 接受不改变工作稿，但原承诺未终结时，后继即使审批通过也不能封存。
        var saved = await SaveOffer(q with { Created = draft });
        var review = await q.Owner.ExecuteAsync(q.Command(saved, "SUBMIT") with { Engineering = q.Technical });
        var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Fixture.Approve(review));
        Assert.Equal("ACCEPTANCE_TERMINATION_UNPROVEN", denied.Message);
        Assert.Equal(accepted.Fact, AcceptanceData<QuoteCurrentReadV1>(c, await c.Current(f.Root, new(1), default)).Fact);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411A2_Newer_seal_rejects_old_and_new_previews_even_if_old_control_is_issued()
    {
        await using var h = await Seed();
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        var q = f.Fixture.Quote;
        var c = AcceptanceApi(DirectOwner(h, f.Fixture, evidence: f.Source), Guid.NewGuid(), f.Issued.IssuedTag);
        var read = AcceptanceData<QuoteEvidenceReadV1>(c, await c.Evidence(f.Root, f.Query, default));
        var plan = AcceptanceData<QuoteAcceptancePlanV1>(c, await c.Preview(f.Root, 1, new(read), default));
        var draft = await q.Owner.ExecuteAsync(q.Command(f.Fixture.Seal, "REVISE"));
        var saved = await SaveOffer(q with { Created = draft });
        var review = await q.Owner.ExecuteAsync(q.Command(saved, "SUBMIT") with { Engineering = q.Technical });
        Assert.Equal("QUOTE_WITHDRAWAL_REQUIRED",
            (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Fixture.Approve(review))).Message);
        // 在隔离库用原件存储模拟旧数据中的已封后继，刻意保留 V1 的 ISSUED 控制。
        var approved = await q.Owner.ReadAsync(f.Root);
        Assert.Equal("APPROVED", approved.State.Phase);
        await q.Authority.ExecuteAsync(FormalQuoteOwnerV1.Resource, "version.seal", true, async (access, ct) =>
        {
            var store = new FormalQuoteStoreV1(h.Db, ScopeEnvironment, "REAL", q.Protection);
            await store.Hold("root", q.Root, ct);
            var first = f.Fixture.Seal.State.Version!;
            var content = first.Content with { VersionNo = 2, ParentVersion = 1, Review = approved.State.Review! };
            var state = approved.State with { Revision = approved.State.Revision + 1, Phase = "SEALED", VersionNo = 2,
                ParentDigest = Digest(approved.State), Version = first with { Content = content, Digest = Digest(content) } };
            var seal = await store.Append(access, q.Command(approved, "SEAL"), state, DateTimeOffset.UtcNow, ct);
            var offers = new QuoteIssueStoreV1(h.Db, ScopeEnvironment, "REAL", q.Protection);
            return await offers.StoreSeal(QuoteIssueStoreV1.Subject(approved.State, first), seal, ct);
        });
        Assert.Equal(2L, (await q.Owner.ReadAsync(f.Root)).State.VersionNo);
        Assert.Contains("QUOTE_STALE", AcceptanceRefusal(c, await c.Evidence(f.Root, f.Query, default), 412));
        Assert.Contains("QUOTE_STALE", AcceptanceRefusal(c, await c.Preview(f.Root, 1, new(read), default), 412));
        Assert.Contains("QUOTE_STALE", AcceptanceRefusal(c, await c.Accept(f.Root, 1, plan.Request, default), 412));
        var terminal = AcceptanceData<QuoteAcceptanceCheckV1>(c, await c.Check(f.Root, 1, plan.Request, default));
        Assert.Equal(("REJECTED", "ACCEPTANCE_PLAN_SUPERSEDED"), (terminal.Knowledge, terminal.Reason));
        await AssertNoDecision(h);
        f.Source.Reply("REJECT", f.Issued.IssuedAt);
        var late = (await AcceptancePlan(f, c)).Request;
        var stopped = AcceptanceData<QuoteActionReceiptV1>(c, await c.Accept(f.Root, 1, late, default));
        Assert.Equal("REJECTED", stopped.Status);
        Assert.Equal(2, (await q.Owner.ReadAsync(f.Root)).State.VersionNo);
        Assert.Equal("DRAFT", (await q.Owner.ControlHistory(f.Root, 2, default)).Status);
        Assert.Equal(1, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public Task WP0411A2_Draft_commits_before_waiting_acceptance() => DraftAcceptanceRace(true);

    [CurrentPermissionPostgresFact]
    public Task WP0411A2_Acceptance_commits_before_waiting_draft() => DraftAcceptanceRace(false);

    private async Task DraftAcceptanceRace(bool draftFirst)
    {
        var hold = new HoldUseCommit();
        await using var h = await Seed(hold);
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        var q = f.Fixture.Quote;
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await h.Db.Database.OpenConnectionAsync();
        await other.Database.OpenConnectionAsync();
        var first = DirectOwner(h, f.Fixture, evidence: f.Source);
        var second = DirectOwner(h with { Db = other }, f.Fixture, evidence: f.Source);
        var c = AcceptanceApi(draftFirst ? second : first, Guid.NewGuid(), f.Issued.IssuedTag);
        var plan = await AcceptancePlan(f, c);
        Task<QuoteReceiptV1> Revise() => (draftFirst ? first : second).ExecuteAsync(q.Command(f.Fixture.Seal, "REVISE"));
        Task<IActionResult> Accept() => c.Accept(f.Root, 1, plan.Request, default);
        hold.Enabled = true;
        var draft = draftFirst ? Revise() : null;
        var acceptance = draftFirst ? null : Accept();
        Task leading = (Task?)draft ?? acceptance!;
        try
        {
            if (await Task.WhenAny(hold.Staged.Task, leading) == leading) await leading;
            Assert.True(hold.Staged.Task.IsCompleted);
            draft ??= Revise();
            acceptance ??= Accept();
            await WaitForQuoteWriter(observer, ((NpgsqlConnection)h.Db.Database.GetDbConnection()).ProcessID,
                ((NpgsqlConnection)other.Database.GetDbConnection()).ProcessID, "transactionid");
        }
        finally { hold.Release.TrySetResult(); }
        var revised = await draft;
        var accepted = AcceptanceData<QuoteAcceptanceReceiptV1>(c, await acceptance);
        Assert.Equal(("DRAFT", 1L), (revised.State.Phase, revised.State.VersionNo));
        Assert.Equal(revised.ETag, (await q.Owner.ReadAsync(f.Root)).ETag);
        var current = AcceptanceData<QuoteCurrentReadV1>(c, await c.Current(f.Root, new(1), default));
        Assert.Equal(("KNOWN", "ACCEPTED", accepted.Fact), (current.Knowledge, current.Status, current.Fact));
        Assert.Equal(2, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411A2_Frozen_customer_after_preview_and_unreadable_version_do_not_disclose_or_commit()
    {
        await using var h = await Seed();
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        var c = AcceptanceApi(DirectOwner(h, f.Fixture, evidence: f.Source), Guid.NewGuid(), f.Issued.IssuedTag);
        var plan = await AcceptancePlan(f, c);
        var ws = UseWorkspace(h, h.Db, f.Fixture.Quote.Protection);
        await ApplyUseStatus(ws, await PrepareUseStatus(ws, f.Fixture.Quote.Body.Customer!.Id, "FROZEN"), Guid.NewGuid());
        var refused = Assert.IsType<ObjectResult>(await c.Accept(f.Root, 1, plan.Request, default));
        Assert.Contains("BP_FROZEN", JsonSerializer.Serialize(refused.Value));
        var missing = AcceptanceRefusal(c, await c.Evidence(f.Root, f.Query with { VersionNo = 9 }, default), 404);
        var menu = await h.Db.Sys_Menus.SingleAsync(x => x.MenuKey == FormalQuoteOwnerV1.Resource);
        Assert.True(await h.Db.Sys_RoleActions.Where(a => a.MenuId == menu.MenuId && a.ActionCode == "customer.evidence.read")
            .ExecuteDeleteAsync() > 0);
        Assert.Equal(missing, AcceptanceRefusal(c, await c.Evidence(f.Root, f.Query, default), 404));
        Assert.Equal(missing, AcceptanceRefusal(c, await c.Accept(f.Root, 1, plan.Request, default), 404));
        await AssertNoDecision(h);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411A2_Concurrent_acceptance_returns_one_fact()
    {
        await using var h = await Seed();
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        var owner = DirectOwner(h, f.Fixture, evidence: f.Source);
        await using var db = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var second = DirectOwner(h with { Db = db }, f.Fixture, evidence: f.Source);
        var firstKey = Guid.NewGuid();
        var otherKey = Guid.NewGuid();
        var a = AcceptanceApi(owner, firstKey, f.Issued.IssuedTag);
        var b = AcceptanceApi(second, otherKey, f.Issued.IssuedTag);
        var plan = await AcceptancePlan(f, a);
        var result = await Task.WhenAll(a.Accept(f.Root, 1, plan.Request, default), b.Accept(f.Root, 1, plan.Request, default));
        var winner = Assert.Single(result.OfType<OkObjectResult>());
        Assert.Single(result.OfType<ObjectResult>(), r => r.StatusCode is 409 or 412);
        var receipt = AcceptanceData<QuoteAcceptanceReceiptV1>(a, winner);
        Assert.Equal(receipt, await owner.RecoverCommand(receipt.CommandKey, default));
        Assert.Equal(2, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411A2_Command_cut_excludes_uncommitted_subtransactions_and_reacquires_root()
    {
        var probe = new QuoteWriteProbe();
        await using var h = await Seed(probe);
        var f = await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer);
        var first = new FormalQuoteStoreV1(h.Db, ScopeEnvironment, "REAL", f.Quote.Protection);
        var second = new FormalQuoteStoreV1(h.Db, ScopeEnvironment, "REAL", f.Quote.Protection);
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var read = await observer.Database.BeginTransactionAsync();
        var monitor = new MainOwnerOperationJournalV1(observer);
        var journal = new MainOwnerOperationJournalV1(h.Db);
        foreach (var reverse in new[] { false, true })
        {
            probe.Order.Clear();
            var (left, right) = reverse ? (second, first) : (first, second);
            var id = Guid.NewGuid();
            const string owner = "Main.Erp.QuoteAcceptance.v1";
            await using var write = await h.Db.Database.BeginTransactionAsync();
            await write.CreateSavepointAsync("before");
            await left.Hold("root", f.Quote.Root, default);
            await right.Hold("root", f.Quote.Root, default);
            Assert.Equal(1, probe.Order.Count(item => item == "报价"));
            await write.CreateSavepointAsync("record");
            await journal.Store(owner, "QTN-ACCEPTANCE/1", id, h.User, [1], new { original = id },
                [f.Quote.Root, ScopeEnvironment, Guid.NewGuid(), Guid.NewGuid()], new { action = "ACCEPT" }, default);
            async Task Uncommitted()
            {
                Assert.NotNull(await journal.Read(owner, id, default));
                Assert.Null(await EngineeringQuoteStoreV1.CommittedCut(h.Db, default));
                Assert.Null(await monitor.ReadCommitted(owner, id, default));
            }
            await Uncommitted();
            await write.ReleaseSavepointAsync("record");
            await Uncommitted();
            await write.RollbackToSavepointAsync("before");
            Assert.Null(await journal.Read(owner, id, default));
            Assert.NotNull(await EngineeringQuoteStoreV1.CommittedCut(h.Db, default));
            await right.Hold("root", f.Quote.Root, default);
            await left.Hold("root", f.Quote.Root, default);
            Assert.Equal(2, probe.Order.Count(item => item == "报价"));
            await write.RollbackAsync();
            Assert.Null(await monitor.ReadCommitted(owner, id, default));
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411A4_Acceptance_pins_selected_rate_and_rejects_a_replaced_timeline()
    {
        await using var h = await Seed();
        var board = await FxSetup(h, "qtn-acceptance", legal: DirectLegal);
        await using var host = board.Host;
        var root = await FxCreate(board, "SIM-A");
        await FxPublish(board, root);
        var store = new FxPublicationStoreV1(h.Db, board.Ledger);
        var rate = await store.Latest<FxVersion>(root, "RATE", null, default);
        Assert.NotNull(rate);
        var reference = new QuoteRefV1("FIN-FX-01", rate.Id, rate.Sequence,
            MainOwnerOperationJournalV1.Digest(BusinessPartnerWorkspaceV1.Canonical(rate)), "RATE_VERSION");
        var basis = new QuoteFxBasisV1(root, reference, rate.Content.Rate, "CNY", "USD", GlBusinessDay.AddDays(3));
        var scope = new ManufacturingFinanceScopeV1(h.Db, ScopeEnvironment.ToString("D"));
        var context = await scope.IssueContextAsync(board.Ledger, h.User, default);
        var fx = new DirectFx(basis, new(h, context), new(h.Db, null!, scope));
        var f = await DirectSeal(h, fx: fx, saveOffer: SaveOffer, sealOffer: SealOffer);
        var offer = await PublishOffer(h, f, new());
        var owner = DirectOwner(h, f, fx.Ledger, evidence: offer.Source, rates: fx.Owner);
        var c = AcceptanceApi(owner, Guid.NewGuid(), offer.Issued.IssuedTag);
        var plan = await AcceptancePlan(offer, c);
        var originals = new QuoteAcceptanceStoreV1(h.Db, ScopeEnvironment, new(h.Db, ScopeEnvironment, "REAL", f.Quote.Protection));
        var held = await originals.ReadPlan(h.User, offer.Root, 1, plan.Request.PlanId, default);
        Assert.Equal(basis, held.Fx);
        await board.Maker.Write($"/rates/{root}/revisions", FxInput(await FxHead(board.Maker, root),
            new { draft = FxContent(GlBusinessDay.AddDays(2), false, "0.000000000001") }));
        await FxPublish(board, root);
        var response = AcceptanceRefusal(c, await c.Accept(offer.Root, 1, plan.Request, default), 412);
        Assert.Contains("QUOTE_RATE_CHANGED", response);
        Assert.Equal(held, await originals.ReadPlan(h.User, offer.Root, 1, plan.Request.PlanId, default));
        await AssertNoDecision(h);
        Assert.Equal(0L, await UseCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411A2_Commit_loss_40001_and_duplicate_have_one_decision()
    {
        var probe = new QuoteCommitProbe();
        await using var h = await Seed(probe);
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        var owner = DirectOwner(h, f.Fixture, evidence: f.Source);
        var key = Guid.NewGuid();
        var c = AcceptanceApi(owner, key, f.Issued.IssuedTag);
        var plan = await AcceptancePlan(f, c);
        probe.Armed = true;
        Assert.Contains("OPERATIONS_OUTCOME_UNKNOWN", AcceptanceRefusal(c, await c.Accept(f.Root, 1, plan.Request, default), 503));
        Assert.Equal(2, probe.Attempts);
        var prior = Assert.IsType<QuoteAcceptanceReceiptV1>(await owner.RecoverCommand(key, default));
        Assert.Equal(prior, AcceptanceData<QuoteAcceptanceReceiptV1>(c, await c.Accept(f.Root, 1, plan.Request, default)));
        Assert.Equal(2, await UseReceiptCount(h));
    }
}
