using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Plm;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Erp;
using CP6.WebApi.Controllers.Plm;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    // 固定 8dd0409e 的普通查询。新查询直接取自生产 Read 的命令，保留 EF 外层查询和参数顺序。
    private const string OldReview = """
        SELECT EXISTS(
          SELECT FROM cp6_iteration_review_v1.submissions s
          JOIN cp6_engineering_iteration_v1.heads h ON (h.tenant_id,h.object_id)=(s.tenant_id,s.iteration_id)
          JOIN cp6_engineering_iteration_v1.versions v ON (v.tenant_id,v.object_id,v.revision)=(h.tenant_id,h.object_id,h.revision)
          WHERE s.tenant_id=@p0
            AND convert_from(v.body_bytes,'UTF8')::jsonb#>>ARRAY['body','iteration','stage']='IN_REVIEW'
            AND convert_from(v.body_bytes,'UTF8')::jsonb#>>ARRAY['body','iteration','currentReview','submissionId']=s.id::text
            AND EXISTS(SELECT FROM jsonb_array_elements(convert_from(s.package_bytes,'UTF8')::jsonb->'candidates') AS c(value)
              WHERE c.value#>>ARRAY['original','definition','engineeringRevision','id']=@p1::text
                AND c.value#>>ARRAY['original','definition','engineeringRevision','version']=@p2)
        ) AS "Value"
        """;

    private sealed class ReviewTrace
    {
        internal readonly CommandHook Hook = new();
        internal string Sql = "";
        internal string Baseline = "";
        internal int Ordinary, Cut;
        internal bool Replay;
        internal Func<string, string>? Project;

        internal ReviewTrace()
        {
            Hook.Before = command =>
            {
                var sql = command.CommandText;
                if (!sql.Contains("FROM cp6_iteration_review_v1.submissions s") || !sql.Contains("jsonb_array_elements"))
                    return Task.CompletedTask;
                if (sql.Contains("pg_visible_in_snapshot")) Cut++;
                else
                {
                    Ordinary++;
                    Assert.Equal(new[] { "p0", "p1", "p2" }, command.Parameters.Cast<System.Data.Common.DbParameter>()
                        .Select(p => p.ParameterName.TrimStart('@')).ToArray());
                    Assert.Equal(new[] { typeof(Guid), typeof(Guid), typeof(string) },
                        command.Parameters.Cast<System.Data.Common.DbParameter>().Select(p => p.Value!.GetType()).ToArray());
                    Sql = sql;
                    var start = sql.IndexOf("SELECT EXISTS(", StringComparison.Ordinal);
                    var end = sql.LastIndexOf("AS \"Value\"", StringComparison.Ordinal) + "AS \"Value\"".Length;
                    Baseline = sql[..start] + OldReview + sql[end..];
                    if (Replay) sql = Baseline;
                }
                command.CommandText = Project?.Invoke(sql) ?? sql;
                return Task.CompletedTask;
            };
        }
    }

    private static Task<string> ReviewSnapshot(CP6Context db) =>
        db.Database.SqlQueryRaw<string>("SELECT pg_current_snapshot()::text AS \"Value\"").SingleAsync();

    private async Task CheckReview(Harness h, ReviewTrace trace, EngineeringRevisionRefV1 revision,
        string expected, string phase, string? snapshot = null)
    {
        await using var local = h.Db.Database.CurrentTransaction == null ? await h.Db.Database.BeginTransactionAsync() : null;
        var store = new EngineeringRevisionStoreV1(h.Db, snapshot == null ? null : new(h.Db, snapshot));
        await store.Fence(false, default);
        async Task<EngineeringRevisionSnapshotV1> Read(bool replay)
        {
            var before = (trace.Ordinary, trace.Cut);
            trace.Replay = replay;
            try
            {
                var row = await store.Read(revision.Id, long.Parse(revision.Version, CultureInfo.InvariantCulture), default);
                Assert.Equal(expected == "FROZEN" ? (0, 0) : snapshot == null ? (1, 0) : (0, 1),
                    (trace.Ordinary - before.Ordinary, trace.Cut - before.Cut));
                Assert.Equal(revision, row.Reference);
                Assert.Equal(expected, row.State);
                Assert.Equal(expected == "IN_REVIEW" ? expected : "NOT_REQUESTED", row.Review);
                Assert.Equal(expected == "FROZEN" ? expected : "NOT_REQUESTED", row.Freeze);
                Assert.Equal(revision.Digest, EngineeringRevisionStoreV1.Digest(Encoding.UTF8.GetBytes(row.OriginalJson)));
                return row;
            }
            finally { trace.Replay = false; }
        }
        var current = await Read(false);
        if (snapshot == null)
        {
            var original = await Read(true);
            Assert.True(EngineeringRevisionStoreV1.Encode(original).AsSpan().SequenceEqual(EngineeringRevisionStoreV1.Encode(current)), phase);
            Assert.True(original.OriginalJson == current.OriginalJson, phase);
        }
        output.WriteLine($"核对 {phase} v{revision.Version} {(snapshot == null ? "普通" : "切点")} {expected} 差异=0");
    }

    // 走真实控制器及错误过滤器，正文只在内存中比较。
    private static async Task CheckReviewResponse(Harness h, ReviewTrace trace, EngineeringRevisionOwnerV1 owner,
        Guid id, string? version, int expected, string? error = null)
    {
        var controller = new EngineeringRevisionController(owner) { ControllerContext = new()
        {
            HttpContext = h.Http, RouteData = new(), ActionDescriptor = new()
        } };
        var filters = new List<IFilterMetadata>();
        var action = new ActionExecutingContext(controller.ControllerContext, filters, new Dictionary<string, object?>(), controller);
        async Task<byte[]> Response(bool replay)
        {
            trace.Replay = replay;
            try
            {
                var result = new ActionExecutedContext(controller.ControllerContext, filters, controller);
                await new OrderOwnerResultAttribute().OnActionExecutionAsync(action, async () =>
                {
                    try { result.Result = await controller.Read(id, version, default); }
                    catch (OrderPriceCorrectionException ex) { result.Exception = ex; }
                    return result;
                });
                var response = Assert.IsAssignableFrom<ObjectResult>(result.Result);
                Assert.Equal(expected, response.StatusCode);
                var bytes = JsonSerializer.SerializeToUtf8Bytes(response.Value, JsonSerializerOptions.Web);
                using var json = JsonDocument.Parse(bytes);
                Assert.Equal(error == null ? 0 : expected, json.RootElement.GetProperty("code").GetInt32());
                if (error != null) Assert.Equal(error, json.RootElement.GetProperty("message").GetString());
                return bytes;
            }
            finally { trace.Replay = false; }
        }
        var old = await Response(true);
        var current = await Response(false);
        Assert.True(old.AsSpan().SequenceEqual(current), "控制器响应正文不同");
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0563_submission_savepoint_outer_rollback_and_two_connection_cuts()
    {
        var trace = new ReviewTrace();
        var writes = new StartWriteHook();
        await using var h = await Seed(trace.Hook, writes);
        var f = await IterationReviewSetup(h, 1);
        var revision = f.Check.Original.Command.Revision;
        var owner = IterationReviews(h, f.Files);
        var command = IterationSubmit(f);
        var id = f.Context.IterationId;
        await using var peer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await peer.Database.OpenConnectionAsync();
        await CheckReview(h, trace, revision, "DRAFT", "无提交");
        string? beforeCommit = null;
        var attempts = 0;
        writes.Before = async cmd =>
        {
            if (cmd.CommandText.Contains("UPDATE cp6_engineering_iteration_v1.heads SET revision="))
            {
                await h.Db.Database.CurrentTransaction!.CreateSavepointAsync("before_review");
                await CheckReview(h, trace, revision, "DRAFT", "写前");
            }
            if (!cmd.CommandText.Contains("INSERT INTO cp6_iteration_review_control_v1.heads")) return;
            attempts++;
            beforeCommit = await ReviewSnapshot(peer);
            await CheckReview(h, trace, revision, "IN_REVIEW", "已写未提交");
            await CheckReview(h, trace, revision, "DRAFT", "自身写者", await ReviewSnapshot(h.Db));
            if (attempts != 1) return;
            foreach (var column in new[] { "s", "v" })
            {
                trace.Project = sql => sql.Replace(column + ".substitution_writer_xid", "NULL::xid8");
                await CheckReview(h, trace, revision, "DRAFT", "自身写者单侧旧行 " + column, await ReviewSnapshot(h.Db));
            }
            trace.Project = null;
            await h.Db.Database.CurrentTransaction!.RollbackToSavepointAsync("before_review");
            await CheckReview(h, trace, revision, "DRAFT", "回退后重取围栏");
            throw new OrderPriceCorrectionException("PROBE_ROLLBACK", 409);
        };
        Task Submit() => owner.SubmitAsync(id, f.Context.Etag, command);
        Assert.Equal("PROBE_ROLLBACK", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(Submit)).Message);
        Assert.Equal(0, await peer.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_iteration_review_v1.submissions WHERE tenant_id={h.Tenant}
            """).SingleAsync());
        var peerStore = new EngineeringRevisionStoreV1(peer);
        await using (var read = await peer.Database.BeginTransactionAsync())
        {
            await peerStore.Fence(false, default);
            Assert.Equal("DRAFT", (await peerStore.Read(revision.Id, null, default)).State);
        }
        await Submit();
        writes.Before = null;
        Assert.Equal(2, attempts);
        Assert.NotNull(beforeCommit);
        await CheckReview(h, trace, revision, "DRAFT", "提交前签发", beforeCommit);
        await CheckReview(h, trace, revision, "IN_REVIEW", "提交后签发", await ReviewSnapshot(peer));
        // 只投影迁移前没有写者标记的列，分别隔离两个写者条件，不改任何原件。
        foreach (var (submission, version) in new[] { (true, false), (false, true), (true, true) })
        {
            trace.Project = sql =>
            {
                if (submission) sql = sql.Replace("s.substitution_writer_xid", "NULL::xid8");
                if (version) sql = sql.Replace("v.substitution_writer_xid", "NULL::xid8");
                return sql;
            };
            await CheckReview(h, trace, revision, submission && version ? "IN_REVIEW" : "DRAFT",
                $"旧行 s={submission} v={version}", beforeCommit);
        }
        trace.Project = null;
        await CheckReview(h, trace, revision, "IN_REVIEW", "重送成功");
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0563_withdraw_resubmit_ignore_old_round_and_late_decision()
    {
        var trace = new ReviewTrace();
        await using var h = await Seed(trace.Hook);
        var f = await IterationDecisionSetup(h);
        await GrantIterationWithdrawRelay(h, f);
        var id = f.Source.Context.IterationId;
        var revision = f.Source.Check.Original.Command.Revision;
        var reviews = IterationReviews(h, f.Source.Files);
        await IterationVote(h, f);
        var context = await reviews.ApplicationAsync(id, f.Submission);
        await using var peer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await peer.Database.OpenConnectionAsync();
        var active = await ReviewSnapshot(peer);
        await reviews.WithdrawAsync(id, f.Submission, "\"" + context.ControlRowVersion + "\"", new(Guid.NewGuid(), "撤回本轮"));
        var withdrawn = await ReviewSnapshot(peer);
        await CheckReview(h, trace, revision, "DRAFT", "撤回");
        await CheckReview(h, trace, revision, "IN_REVIEW", "撤回前", active);
        await CheckReview(h, trace, revision, "DRAFT", "撤回后", withdrawn);
        var next = await reviews.ContextAsync(id);
        var result = await reviews.SubmitAsync(id, next.Etag, IterationSubmit(f.Source with { Context = next }));
        Assert.NotEqual(f.Submission, result.Submission!.SubmissionId);
        await CheckReview(h, trace, revision, "IN_REVIEW", "重提");
        await CheckReview(h, trace, revision, "DRAFT", "重提后复读撤回切点", withdrawn);
        var receiver = await IterationReceiver(h, f);
        Assert.Equal("STALE_RECEIPT", FactAck(await receiver.Receiver.ReceiveAsync(receiver.Payload)).ReceiveState);
        await CheckReview(h, trace, revision, "IN_REVIEW", "迟到决定");
        // 两轮实际送审的修订相同。独立投影只保留旧轮包，当前头仍指向新轮。
        trace.Project = sql => sql.Replace("cp6_iteration_review_v1.submissions s",
            "(SELECT * FROM cp6_iteration_review_v1.submissions WHERE frozen_revision = " +
            "(SELECT min(x.frozen_revision) FROM cp6_iteration_review_v1.submissions x WHERE x.tenant_id=@p0)) s");
        await CheckReview(h, trace, revision, "DRAFT", "旧轮独有候选");
        trace.Project = null;
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0563_blocked_application_stays_active_and_return_ends_review()
    {
        foreach (var blocked in new[] { true, false })
        {
            var trace = new ReviewTrace();
            await using var h = await Seed(trace.Hook);
            var f = await IterationDecisionSetup(h);
            var id = f.Source.Context.IterationId;
            var owner = IterationReviews(h, f.Source.Files);
            if (blocked)
            {
                var issues = await owner.IssuesAsync(id);
                await owner.IssueAsync(id, issues.Etag, new(Guid.NewGuid(), f.Submission, Guid.NewGuid(), "CREATE", null,
                    "核实工序", new("PROCESS", null, null), h.User, new(2026, 11, 1), null, "阻断批准应用"));
            }
            await IterationVote(h, f, blocked ? "approve" : "reject");
            var receiver = await IterationReceiver(h, f);
            FactAck(await receiver.Receiver.ReceiveAsync(receiver.Payload));
            var c = await owner.ApplicationAsync(id, f.Submission);
            var result = await owner.ApplyAsync(id, c.Etag, new(Guid.NewGuid(), f.Submission, null, "核对应用后修订状态"));
            Assert.Equal(blocked ? "BLOCKED" : "APPLIED", result.Receipt.Application);
            await CheckReview(h, trace, f.Source.Check.Original.Command.Revision, blocked ? "IN_REVIEW" : "DRAFT",
                blocked ? "被阻" : "退回");
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0563_same_candidate_exact_text_both_versions_and_tenant()
    {
        var trace = new ReviewTrace();
        await using var h = await Seed(trace.Hook);
        await GrantEngineeringRevision(h);
        await RevisionRule(h);
        var owner = Revisions(h);
        var one = await MakeRevision(owner);
        await owner.CommandAsync(PatchRevision(one, new EngineeringDraftPatchV1 { Op = "SET_GOAL", Goal = "第二版" }));
        var two = await owner.ReadAsync(one.Reference.Id, null);
        var other = await MakeRevision(owner);
        await CheckReview(h, trace, one.Reference, "DRAFT", "空集");
        await CheckReviewResponse(h, trace, owner, one.Reference.Id, "1", 200);
        await CheckReviewResponse(h, trace, owner, one.Reference.Id, "3", 404, "ENGINEERING_WORKING_VERSION_NOT_FOUND");
        await using var foreign = await Seed();
        await GrantEngineeringRevision(foreign);
        await RevisionRule(foreign);
        var otherOwner = Revisions(foreign);
        var denied = await MakeRevision(otherOwner);
        await CheckReviewResponse(h, trace, owner, denied.Reference.Id, null, 403, "OBJECT_FORBIDDEN");
        await otherOwner.CommandAsync((await NewRevision(otherOwner)) with { RevisionId = one.Reference.Id });
        Assert.Equal("DRAFT", (await otherOwner.ReadAsync(one.Reference.Id, "1")).State);

        // 只投影三张关系的查询列。用真实修订两版交叉构造候选，不往业务表写入不完整的包。
        static object Candidate(string id, string version) => new { original = new { definition = new { engineeringRevision = new { id, version } } } };
        var a = one.Reference.Id.ToString();
        var b = other.Reference.Id.ToString();
        var iteration = Guid.NewGuid();
        var submission = Guid.NewGuid();
        var second = Guid.NewGuid();
        var next = Guid.NewGuid();
        await using var tx = await h.Db.Database.BeginTransactionAsync();
        await h.Db.Database.ExecuteSqlRawAsync("""
            CREATE TEMP TABLE probe_rounds(tenant_id uuid,iteration_id uuid,id uuid,package_bytes bytea) ON COMMIT DROP;
            CREATE TEMP TABLE probe_versions(tenant_id uuid,object_id uuid,revision bigint,body_bytes bytea) ON COMMIT DROP
            """);
        async Task Add(Guid root, Guid round, string stage, params object[] candidates)
        {
            var package = JsonSerializer.SerializeToUtf8Bytes(new { candidates });
            var body = JsonSerializer.SerializeToUtf8Bytes(new { body = new { iteration = new { stage, currentReview = new { submissionId = round } } } });
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO probe_rounds VALUES({h.Tenant},{root},{round},{package});
                INSERT INTO probe_versions VALUES({h.Tenant},{root},1,{body})
                """);
        }
        trace.Project = sql => sql.Replace("cp6_iteration_review_v1.submissions", "pg_temp.probe_rounds")
            .Replace("cp6_engineering_iteration_v1.heads", "pg_temp.probe_versions")
            .Replace("cp6_engineering_iteration_v1.versions", "pg_temp.probe_versions");
        await tx.CreateSavepointAsync("empty_rounds");
        await Add(iteration, submission, "IN_REVIEW", Candidate(a, "1"), Candidate(b, "2"), Candidate(a.ToUpperInvariant(), "2"), Candidate(a, "02"));
        await CheckReview(h, trace, one.Reference, "IN_REVIEW", "第一版");
        await CheckReview(h, trace, two.Reference, "DRAFT", "跨候选和非规范文本");
        await CheckReview(h, trace, other.Reference, "DRAFT", "同版异对象");
        foreach (var sql in new[] { trace.Baseline, trace.Sql })
        {
            await using var query = ReviewCommand(h.Db, trace.Project(sql), foreign.Tenant, one.Reference);
            Assert.False((bool)(await query.ExecuteScalarAsync())!);
        }
        await tx.RollbackToSavepointAsync("empty_rounds");
        await Add(iteration, submission, "IN_REVIEW", Candidate(a, "2"), Candidate(b, "1"));
        await CheckReview(h, trace, one.Reference, "DRAFT", "反向错版");
        await CheckReview(h, trace, two.Reference, "IN_REVIEW", "反向命中");
        await Add(second, next, "IN_REVIEW", Candidate(a, "2"));
        var ended = JsonSerializer.SerializeToUtf8Bytes(new { body = new { iteration = new { stage = "IN_DESIGN" } } });
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE pg_temp.probe_versions SET body_bytes={ended}
            WHERE object_id={iteration}
            """);
        await CheckReview(h, trace, two.Reference, "IN_REVIEW", "另一迭代仍在审");
        await CheckReview(h, trace, other.Reference, "DRAFT", "已结束迭代独有候选");
        trace.Project = null;
    }

    private static NpgsqlCommand ReviewCommand(CP6Context db, string sql, Guid tenant, EngineeringRevisionRefV1 revision)
    {
        var cmd = new NpgsqlCommand(sql, (NpgsqlConnection)db.Database.GetDbConnection(),
            (NpgsqlTransaction?)db.Database.CurrentTransaction?.GetDbTransaction());
        cmd.Parameters.AddWithValue("p0", NpgsqlDbType.Uuid, tenant);
        cmd.Parameters.AddWithValue("p1", NpgsqlDbType.Uuid, revision.Id);
        cmd.Parameters.AddWithValue("p2", NpgsqlDbType.Text, revision.Version);
        return cmd;
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0563_paired_plans_and_timings()
    {
        var clock = Stopwatch.StartNew();
        var trace = new ReviewTrace();
        await using var h = await Seed(trace.Hook);
        await h.Db.Database.OpenConnectionAsync();
        var f = await BaselineSetup(h, apply: false);
        var c = f.Command;
        var files = f.Review.Source.Files;
        var revision = c.Revision;
        var reviews = IterationReviews(h, files);
        var connection = (NpgsqlConnection)h.Db.Database.GetDbConnection();
        var backend = connection.ProcessID;
        var miss = Guid.NewGuid();
        Assert.True(clock.Elapsed < TimeSpan.FromMinutes(10));
        async Task<double> Measure(bool active)
        {
            var phase = active ? "在审" : "结束";
            var timer = Stopwatch.StartNew();
            await using var tx = await h.Db.Database.BeginTransactionAsync();
            Assert.Equal(backend, connection.ProcessID);
            await CheckReview(h, trace, revision, active ? "IN_REVIEW" : "DRAFT", phase);
            var stats = await h.Db.Database.SqlQuery<string>($"""
                WITH rounds AS (
                    SELECT octet_length(s.package_bytes) bytes,
                           jsonb_array_length(convert_from(s.package_bytes,'UTF8')::jsonb->'candidates') candidates,
                           octet_length(v.body_bytes) body,
                           convert_from(v.body_bytes,'UTF8')::jsonb#>>ARRAY['body','iteration','stage']='IN_REVIEW'
                           AND convert_from(v.body_bytes,'UTF8')::jsonb#>>ARRAY['body','iteration','currentReview','submissionId']=s.id::text active
                    FROM cp6_iteration_review_v1.submissions s
                    JOIN cp6_engineering_iteration_v1.heads h ON (h.tenant_id,h.object_id)=(s.tenant_id,s.iteration_id)
                    JOIN cp6_engineering_iteration_v1.versions v ON (v.tenant_id,v.object_id,v.revision)=(h.tenant_id,h.object_id,h.revision)
                    WHERE s.tenant_id={h.Tenant})
                SELECT json_build_object('rounds',count(*),'active',count(*) FILTER(WHERE active),
                    'candidates',sum(candidates),'package',array[min(bytes),avg(bytes),max(bytes)],
                    'version',array[min(body),avg(body),max(body)],'activeBytes',coalesce(sum(bytes) FILTER(WHERE active),0),
                    'submissions',(SELECT count(*) FROM cp6_iteration_review_v1.submissions),
                    'heads',(SELECT count(*) FROM cp6_engineering_iteration_v1.heads WHERE tenant_id={h.Tenant}),
                    'allHeads',(SELECT count(*) FROM cp6_engineering_iteration_v1.heads),
                    'versions',(SELECT count(*) FROM cp6_engineering_iteration_v1.versions WHERE tenant_id={h.Tenant}),
                    'allVersions',(SELECT count(*) FROM cp6_engineering_iteration_v1.versions))::text AS "Value" FROM rounds
                """).SingleAsync();
            output.WriteLine($"{phase} {stats}");
            var versionsOnly = OldReview[..OldReview.IndexOf("AND EXISTS(SELECT FROM jsonb_array_elements", StringComparison.Ordinal)]
                + ") AS \"Value\"";
            foreach (var (label, sql) in new[] { ("旧", trace.Baseline), ("新", trace.Sql), ("仅版本", versionsOnly) })
            {
                await using var explain = ReviewCommand(h.Db, "EXPLAIN (ANALYZE, BUFFERS, VERBOSE, TIMING OFF) " + sql, h.Tenant, revision);
                await using var reader = await explain.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                    output.WriteLine($"{phase} {label} " + Regex.Replace(reader.GetString(0), @"(?i)[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}", "<标识>"));
            }
            await using var old = ReviewCommand(h.Db, trace.Baseline, h.Tenant, revision);
            await using var current = ReviewCommand(h.Db, trace.Sql, h.Tenant, revision);
            async Task<double[]> Run(NpgsqlCommand cmd, int count)
            {
                var samples = new double[count];
                for (var i = 0; i < count; i++)
                {
                    var hit = i % 2 == 0;
                    cmd.Parameters["p1"].Value = hit ? revision.Id : miss;
                    var start = Stopwatch.GetTimestamp();
                    var value = (bool)(await cmd.ExecuteScalarAsync())!;
                    samples[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    Assert.True(value == (active && hit), $"{phase} 第 {i + 1} 行不符");
                }
                return samples;
            }
            await Run(old, 32);
            await Run(current, 32);
            var ratios = new List<double>();
            for (var group = 1; group <= 5; group++)
            {
                var medians = new double[2];
                foreach (var index in group % 2 == 1 ? new[] { 0, 1 } : new[] { 1, 0 })
                {
                    var samples = await Run(index == 0 ? old : current, 256);
                    Array.Sort(samples);
                    medians[index] = (samples[127] + samples[128]) / 2;
                    output.WriteLine(FormattableString.Invariant(
                        $"{phase} 组{group} {(index == 0 ? "旧" : "新")} n=256 总毫秒={samples.Sum():F4} 均值={samples.Average():F5} 中位={medians[index]:F5} P95={samples[243]:F5} 差异=0"));
                }
                ratios.Add(medians[1] / medians[0]);
            }
            ratios.Sort();
            output.WriteLine(FormattableString.Invariant($"{phase} 配对中位变化={(ratios[2] - 1) * 100:F3}% 秒={timer.Elapsed.TotalSeconds:F2}"));
            Assert.True(timer.Elapsed < TimeSpan.FromMinutes(8));
            return ratios[2];
        }
        var pending = await Measure(true);
        var context = await reviews.ApplicationAsync(c.IterationId, c.ReviewSubmissionId);
        var applied = await reviews.ApplyAsync(c.IterationId, context.Etag, new(Guid.NewGuid(), c.ReviewSubmissionId, null, "应用正式批准"));
        Assert.Equal("APPLIED", applied.Receipt.Application);
        var ended = await Measure(false);
        Assert.True(clock.Elapsed < TimeSpan.FromMinutes(30));
        Assert.True(ended <= .75 && pending <= 1.05, $"结束比值 {ended:F4}，在审比值 {pending:F4}");
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0563_approval_freeze_short_circuits_both_queries_and_preserves_response()
    {
        var trace = new ReviewTrace();
        await using var h = await Seed(trace.Hook);
        var f = await BaselineSetup(h, apply: false);
        var c = f.Command;
        var files = f.Review.Source.Files;
        var owner = new EngineeringRevisionOwnerV1(h.Db, CandidateAuthority(h), Documents(h, files), Specifications(h, files));
        await CheckReviewResponse(h, trace, owner, c.Revision.Id, null, 200);
        await CheckReview(h, trace, c.Revision, "IN_REVIEW", "批准未应用");
        var reviews = IterationReviews(h, files);
        var context = await reviews.ApplicationAsync(c.IterationId, c.ReviewSubmissionId);
        var applied = await reviews.ApplyAsync(c.IterationId, context.Etag, new(Guid.NewGuid(), c.ReviewSubmissionId, null, "确认批准"));
        await CheckReview(h, trace, c.Revision, "DRAFT", "批准已应用");
        await CheckReviewResponse(h, trace, owner, c.Revision.Id, null, 200);
        await using var peer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await peer.Database.OpenConnectionAsync();
        var before = await ReviewSnapshot(peer);
        await Baselines(h, files).FreezeAsync(c with { ApplicationReceiptId = applied.Receipt.ReceiptId });
        await CheckReview(h, trace, c.Revision, "DRAFT", "冻结前切点", before);
        await CheckReview(h, trace, c.Revision, "FROZEN", "冻结后切点", await ReviewSnapshot(peer));
        // 独立投影已冻结修订送审时的头版，证明另一分支原本能命中。
        trace.Project = sql => sql.Replace("h.revision)", "s.frozen_revision)");
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            foreach (var sql in new[] { trace.Baseline, trace.Sql })
            {
                await using var query = ReviewCommand(h.Db, trace.Project(sql), h.Tenant, c.Revision);
                Assert.True((bool)(await query.ExecuteScalarAsync())!);
            }
            await CheckReview(h, trace, c.Revision, "FROZEN", "冻结优先");
        }
        trace.Project = null;
        await CheckReviewResponse(h, trace, owner, c.Revision.Id, null, 200);
    }
}
