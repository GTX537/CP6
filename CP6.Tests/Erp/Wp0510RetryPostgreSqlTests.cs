using System.Net;
using System.Text.Json;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Pub;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    // 在独占隔离 PG 的最后日志写点注入；序列计数不随事务回滚，能够观察整笔重试。
    private static Task R1InstallConflict(Harness h) => h.Db.Database.ExecuteSqlRawAsync("""
        CREATE SEQUENCE public.wp0510_r1_attempt;
        CREATE TABLE public.wp0510_r1_conflict(failures integer NOT NULL);
        INSERT INTO public.wp0510_r1_conflict VALUES(0);
        CREATE FUNCTION public.wp0510_r1_interrupt() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
          IF nextval('public.wp0510_r1_attempt') <= (SELECT failures FROM public.wp0510_r1_conflict) THEN
            RAISE EXCEPTION 'SIMULATED 40001' USING ERRCODE='40001';
          END IF;
          RETURN NEW;
        END $$;
        CREATE TRIGGER wp0510_r1_interrupt BEFORE INSERT ON cp6_main_owner_v1.operations
          FOR EACH ROW EXECUTE FUNCTION public.wp0510_r1_interrupt();
        """);
    private static Task R1RemoveConflict(Harness h) => h.Db.Database.ExecuteSqlRawAsync("""
        DROP TRIGGER wp0510_r1_interrupt ON cp6_main_owner_v1.operations;
        DROP FUNCTION public.wp0510_r1_interrupt();
        DROP TABLE public.wp0510_r1_conflict;
        DROP SEQUENCE public.wp0510_r1_attempt;
        """);
    private static async Task<string[]> R1BusinessState(Harness h)
    {
        var tables = await h.Db.Database.SqlQueryRaw<string>("""
            SELECT quote_ident(table_schema)||'.'||quote_ident(table_name) AS "Value" FROM information_schema.tables
            WHERE table_type='BASE TABLE' AND table_schema IN
              ('cp6_main_owner_v1','cp6_output_relations_v1','cp6_engineering_revision_v1','cp6_engineering_check_v1','cp6_engineering_baseline_v1')
            ORDER BY table_schema,table_name
            """).ToArrayAsync();
        var state = new List<string>();
        foreach (var table in tables)
            state.Add(table + ":" + await h.Db.Database.SqlQueryRaw<string>("SELECT coalesce(string_agg(to_jsonb(r)::text, E'\\n' ORDER BY to_jsonb(r)::text),'') AS \"Value\" FROM " + table + " r").SingleAsync());
        return state.ToArray();
    }
    private async Task<JsonElement> R1RetryWrite(Harness h, AuthenticationApiProcess host, Dictionary<string,string> cookies,
        string post, object? command, string original, int failures)
    {
        var action = command is EngineeringOutputRelationsCommandV1 relation ? relation.Action : command?.GetType().Name ?? "CLOSE";
        output.WriteLine($"R1 组合开始：{post}，动作 {action}，注入次数 {failures}");
        var before = await R1BusinessState(h);
        await h.Db.Database.ExecuteSqlRawAsync("ALTER SEQUENCE public.wp0510_r1_attempt RESTART WITH 1");
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE public.wp0510_r1_conflict SET failures={failures}");
        using var response = await host.Send(OperationsRequest(cookies, HttpMethod.Post, post, command));
        var text = await response.Content.ReadAsStringAsync();
        var attempts = await h.Db.Database.SqlQueryRaw<long>("SELECT last_value AS \"Value\" FROM public.wp0510_r1_attempt").SingleAsync();
        Assert.True(attempts >= 2, post + " 必须至少整笔尝试两次");
        JsonElement result;
        if (failures == 2)
        {
            Assert.True(response.StatusCode == HttpStatusCode.ServiceUnavailable, post + " " + response.StatusCode + " " + text);
            Assert.Contains("TECHNICAL_RETRY", text);
            Assert.Equal(2L, attempts);
            Assert.Equal(before, await R1BusinessState(h));
            using var receipt = await host.Send(OperationsRequest(cookies, HttpMethod.Get, original));
            Assert.Equal("UNKNOWN", (await DocumentHttpData<JsonElement>(receipt)).GetProperty("state").GetString());
            await h.Db.Database.ExecuteSqlRawAsync("UPDATE public.wp0510_r1_conflict SET failures=0");
            using var retry = await host.Send(OperationsRequest(cookies, HttpMethod.Post, post, command));
            result = await DocumentHttpData<JsonElement>(retry);
        }
        else result = await DocumentHttpData<JsonElement>(response);
        using var accepted = await host.Send(OperationsRequest(cookies, HttpMethod.Get, original));
        Assert.NotEqual("UNKNOWN", (await DocumentHttpData<JsonElement>(accepted)).GetProperty("state").GetString());
        var after = await R1BusinessState(h);
        using var replay = await host.Send(OperationsRequest(cookies, HttpMethod.Post, post, command));
        Assert.Equal(result.GetRawText(), (await DocumentHttpData<JsonElement>(replay)).GetRawText());
        Assert.Equal(after, await R1BusinessState(h));
        output.WriteLine($"R1 组合通过：{post}，动作 {action}，注入次数 {failures}，初次请求尝试数 {attempts}；同键恢复与重放一致");
        return result;
    }

    [TenantManagementPostgresTheory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Wp0510_R1_all_relation_write_HTTP_entries_retry_whole_transaction_or_return_503(int failures)
    {
        await using var h = await Seed();
        var f = await OutputSetup(h);
        var settings = await DocumentHostSettings(f.Quality.Files);
        settings["QualitySpecification__EvidenceMode"] = "DEMO";
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, settings, requestTimeout: TimeSpan.FromSeconds(90));
        var author = await Login(host, h);
        var reviewer = await DocumentReviewerLogin(host, h, f.Quality.First);
        const string root = "/api/plm-engineering-output-relations/owner-v1";
        await R1InstallConflict(h);
        try
        {
            await R1RetryWrite(h, host, author, root + "/commands", f.Create, root + "/operations/" + f.Create.OperationId, failures);
            var owner = Outputs(h, f.Quality.Files);
            foreach (var action in new[] { "REVISE", "POLICY", "QUALIFY", "WITHDRAW" })
            {
                var view = await owner.ReadAsync(f.Create.RelationId);
                var command = OutputCommand(view, action) with
                {
                    Body = action == "REVISE" ? view.Version.Original.Body with { Name = "SIMULATED 完整重试修订" } : null,
                    Policy = action == "POLICY" ? new(74, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(1), "SIMULATED 独立角色") : null
                };
                await R1RetryWrite(h, host, action == "QUALIFY" ? reviewer : author, root + "/commands", command, root + "/operations/" + command.OperationId, failures);
            }
            var id = Guid.NewGuid();
            await R1RetryWrite(h, host, author, root + "/operations/" + id + "/close", null, root + "/operations/" + id, failures);
            Assert.Equal(2, await h.Db.Database.SqlQuery<int>($"SELECT count(*)::integer AS \"Value\" FROM cp6_output_relations_v1.versions WHERE relation_id={f.Create.RelationId}").SingleAsync());
        }
        finally { await R1RemoveConflict(h); }
    }

    [TenantManagementPostgresTheory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Wp0510_R1_check_freeze_cancel_successor_revision_and_close_HTTP_entries_retry_atomically(int failures)
    {
        await using var h = await Seed();
        var settings = await DocumentHostSettings(new ContentStore());
        settings["RequirementEvaluation__EvidenceMode"] = "DEMO";
        settings["QualitySpecification__EvidenceMode"] = "DEMO";
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, settings, requestTimeout: TimeSpan.FromSeconds(90));
        var cookies = await Login(host, h);
        var f = await BaselineSetup(h);
        var files = new LocalFileStore(settings["Storage__LocalRoot"]);
        foreach (var item in f.Review.Source.Files.Bytes) await files.SaveAsync(new MemoryStream(item.Value), item.Key);
        const string checks = "/api/engineering-source-checks/owner-v1", root = "/api/plm-engineering-baselines/owner-v1", revisions = "/api/engineering-revisions/owner-v1";
        await R1InstallConflict(h);
        try
        {
            var check = f.Review.Source.Check.Original.Command with { OperationId = Guid.NewGuid() };
            await R1RetryWrite(h, host, cookies, checks + "/commands", check, checks + "/operations/" + check.OperationId, failures);
            var close = Guid.NewGuid();
            await R1RetryWrite(h, host, cookies, checks + "/operations/" + close + "/close", null, checks + "/operations/" + close, failures);
            var frozen = await R1RetryWrite(h, host, cookies, root + "/freeze", f.Command, root + "/operations/" + f.Command.OperationId, failures);
            var freeze = frozen.Deserialize<EngineeringFreezeResultV1>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            var cancel = new EngineeringFreezeCancelV1(Guid.NewGuid(), Guid.NewGuid(), "UNKNOWN", "SIMULATED 原键结束");
            await R1RetryWrite(h, host, cookies, root + "/cancel", cancel, root + "/operations/" + cancel.TargetOperationId, failures);
            var successor = new EngineeringBaselineSuccessorV1(Guid.NewGuid(), freeze.Baseline, f.Command.Revision, f.Command.ExpectedEtag, "SIMULATED 新版完整重试");
            await R1RetryWrite(h, host, cookies, root + "/successor", successor, root + "/successor-operations/" + successor.OperationId, failures);
            close = Guid.NewGuid();
            await R1RetryWrite(h, host, cookies, root + "/successor-operations/" + close + "/close", null, root + "/successor-operations/" + close, failures);
            var editor = new EngineeringRevisionOwnerV1(h.Db, CandidateAuthority(h), Documents(h, f.Review.Source.Files), Specifications(h, f.Review.Source.Files));
            var current = await editor.ReadAsync(f.Command.Revision.Id, null);
            var change = PatchRevision(current, new EngineeringDraftPatchV1 { Op = "SET_GOAL", Goal = "SIMULATED 序列化冲突后的准确配置版本" });
            await R1RetryWrite(h, host, cookies, revisions + "/commands", change, revisions + "/operations/" + change.OperationId, failures);
            close = Guid.NewGuid();
            await R1RetryWrite(h, host, cookies, revisions + "/operations/" + close + "/close", null, revisions + "/operations/" + close, failures);
            Assert.Equal(1, await BaselineCount(h, "baselines"));
        }
        finally { await R1RemoveConflict(h); }
    }
}
