using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Persistence;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Plm;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Wp0519_R1_forward_migration_business_login_reads_freezes_and_recovers_while_registration_commits()
    {
        var name = await server.CreateIsolatedDatabaseAsync("20261129070000_ToolAssociationCurrentRoundsV1");
        await using var h = await SeedForDatabase(name);
        var login = "iter_review_" + Guid.NewGuid().ToString("N");
        var password = Guid.NewGuid().ToString("N");
        // 部署方为隔离库注册普通登录。旧依赖沿用夹具读写权，评审 schema 单列合同授权。
        await h.Db.Database.ExecuteSqlRawAsync($"""
            CREATE ROLE {login} LOGIN NOSUPERUSER NOBYPASSRLS PASSWORD '{password}';
            DO $$ DECLARE ns text; BEGIN
              FOR ns IN SELECT nspname FROM pg_namespace WHERE nspname='public' OR left(nspname,4)='cp6_' LOOP
                EXECUTE format('GRANT USAGE ON SCHEMA %I TO {login}',ns);
                IF ns <> 'cp6_iteration_review_v1' THEN
                  EXECUTE format('GRANT SELECT,INSERT,UPDATE,DELETE ON ALL TABLES IN SCHEMA %I TO {login}',ns);
                  EXECUTE format('GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA %I TO {login}',ns);
                END IF;
                EXECUTE format('GRANT USAGE ON ALL SEQUENCES IN SCHEMA %I TO {login}',ns);
              END LOOP;
            END $$;
            GRANT SELECT,INSERT ON cp6_iteration_review_v1.policies,cp6_iteration_review_v1.submissions,cp6_iteration_review_v1.outbox TO {login};
            GRANT SELECT ON cp6_iteration_review_v1.delivery TO {login};
            GRANT EXECUTE ON FUNCTION cp6_iteration_review_v1.ready() TO {login};
            ALTER DEFAULT PRIVILEGES IN SCHEMA cp6_iteration_review_v1 GRANT SELECT ON TABLES TO {login};
            """);
        await h.Db.GetService<IMigrator>().MigrateAsync("20261129114500_IterationReviewNativeIdentities");
        var f = await IterationReviewSetup(h, 1);
        var connection = new NpgsqlConnectionStringBuilder(h.Db.Database.GetConnectionString()) {
            Username = login, Password = password, Pooling = false };
        var options = DatabaseContextOptions.Configure(new DbContextOptionsBuilder<CP6Context>(),
            new DatabaseOptions(DatabaseProvider.PostgreSql), connection.ConnectionString);
        await using var runtime = new CP6Context(options.Options,new TenantContext { CurrentTenantId=h.Tenant });
        await runtime.Database.OpenConnectionAsync();
        Assert.Equal(login, await runtime.Database.SqlQueryRaw<string>("SELECT session_user::text AS \"Value\"").SingleAsync());
        Assert.True(await runtime.Database.SqlQueryRaw<bool>("""
            SELECT current_user=session_user AND NOT r.rolsuper AND NOT r.rolbypassrls AND c.relowner<>r.oid
              AND has_table_privilege(c.oid,'SELECT') AND NOT has_table_privilege(c.oid,'INSERT,UPDATE,DELETE,TRUNCATE,MAINTAIN')
              AND NOT has_function_privilege('cp6_iteration_review_v1.validate()','EXECUTE') AS "Value"
            FROM pg_roles r,pg_class c WHERE r.rolname=current_user AND c.oid='cp6_iteration_review_v1.native_identities'::regclass
            """).SingleAsync());
        var business = h with { Db=runtime };
        var owner = IterationReviews(business,f.Files);
        var command = IterationSubmit(f);
        var id = command.Iteration.Id;
        var context = await owner.ContextAsync(id);
        Assert.Empty(context.Submissions);
        var pid = ((NpgsqlConnection)runtime.Database.GetDbConnection()).ProcessID;
        await using var registration = await h.Db.Database.BeginTransactionAsync();
        await RegisterReviewIdentity(h,f,"ROUND","登记先于冻结");
        var submit = owner.SubmitAsync(id,context.Etag,command);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
            while (!await h.Db.Database.SqlQuery<bool>($"""
                SELECT pg_backend_pid()=ANY(pg_blocking_pids({pid})) AS "Value"
                """).SingleAsync(timeout.Token))
            {
                if (submit.IsCompleted) await submit;
                Assert.False(submit.IsCompleted);
                await Task.Delay(40,timeout.Token);
            }
        }
        finally { await registration.CommitAsync(); }
        var result = await submit;
        var original = await owner.SubmissionAsync(id,result.Submission!.SubmissionId);
        Assert.Equal("登记先于冻结",original.Package.RoundId);
        Assert.Equal(result,(await owner.OperationAsync(command.OperationId,false)).Result);
        Assert.Equal(result,await owner.SubmitAsync(id,context.Etag,command));
        // 后登记的包身份不能改写已提交原件。
        await RegisterReviewIdentity(h,f,"PACKAGE",new CP6.Core.Services.Oa.ApprovalRefV2(IterationReviewStoreV1.PackageOwner,"后登记","1"));
        var reread = await owner.SubmissionAsync(id,result.Submission.SubmissionId);
        Assert.Equal(original.OriginalSubmission,reread.OriginalSubmission);
        Assert.Equal(original.OriginalSnapshot,reread.OriginalSnapshot);
        Assert.Single((await owner.ContextAsync(id)).Submissions);
        output.WriteLine("迁移后由独立业务登录完成上下文、并发送审、包回读和原键恢复；登记表只读。");
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0519_R1_missing_policy_and_frozen_technical_changes_leave_no_write_and_preserve_both_digests()
    {
        await using var h = await Seed();
        var f = await IterationReviewSetup(h,1,configurePolicy:false);
        var owner = IterationReviews(h,f.Files);
        var id = f.Context.IterationId;
        var current = f.Context.Iteration;
        var key = Guid.NewGuid();
        var command = new IterationReviewSubmitV1(key,current.Reference,current.Etag,current.Body.Iteration!.InputVersion,
            [f.Context.Candidates.Single().Reference],null,[f.Iteration.Reviewer],"核对原包","缺少策略");
        var missing = await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>owner.SubmitAsync(id,f.Context.Etag,command));
        Assert.Equal((422,"POLICY_REQUIRED"),(missing.Status,missing.Message));
        Assert.Empty((await owner.ContextAsync(id)).Submissions);
        Assert.Equal("UNKNOWN",(await owner.OperationAsync(key,false)).State);
        Assert.False(await h.Db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM cp6_iteration_review_v1.outbox WHERE tenant_id={h.Tenant}").AnyAsync());

        var at=DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        await owner.PolicyAsync(id,f.Context.Etag,new(Guid.NewGuid(),"ENABLED",[new("TECHNICAL","核对方案",72,1)],
            "RETURN",true,at.AddHours(-1),at.AddDays(1),"指定独立评审人"));
        var configured = await owner.ContextAsync(id);
        var submission = (await owner.SubmitAsync(id,configured.Etag,IterationSubmit(f with { Context=configured }))).Submission!;
        var before = await owner.SubmissionAsync(id,submission.SubmissionId);
        var candidate = Assert.Single(before.Package.Candidates);
        var update = f.Candidate with { OperationId=Guid.NewGuid(), Action="REVISE", CandidateId=candidate.Reference.Id,
            ExpectedVersion=candidate.Reference.Version, ExpectedEtag=candidate.Original.Etag,
            ObjectRefs=[], ChangeSummary="请求移除已冻结的技术引用" };
        var settings=new Dictionary<string,string> {
            ["ScopeAuthorization__EnvironmentId"]=ScopeEnvironment.ToString(), ["RequirementEvaluation__EvidenceMode"]="DEMO" };
        await using var host=await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!,settings);
        var cookies=await Login(host,h);
        using var request=OperationsRequest(cookies,HttpMethod.Patch,$"api/plm/candidates/{candidate.Reference.Id}");
        request.Content=JsonContent.Create(update);
        using var locked=await host.Send(request);
        Assert.Equal(HttpStatusCode.Conflict,locked.StatusCode);
        using var error=JsonDocument.Parse(await locked.Content.ReadAsStringAsync());
        Assert.Equal("IMMUTABLE_REVIEW",error.RootElement.GetProperty("message").GetString());
        Assert.Equal("UNKNOWN",(await f.Candidates.OperationAsync(update.OperationId,false)).State);
        var afterCandidate = await f.Candidates.ReadAsync(id,candidate.Reference.Id,null);
        var afterPackage = await owner.SubmissionAsync(id,submission.SubmissionId);
        Assert.Equal(candidate.Reference,afterCandidate.Reference);
        Assert.Equal(candidate.OriginalJson,afterCandidate.OriginalJson);
        Assert.Equal(before.Submission.Package,afterPackage.Submission.Package);
        Assert.Equal(before.OriginalSnapshot,afterPackage.OriginalSnapshot);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0519_R1_disclosure_rechecks_tenant_source_fields_file_and_original_receipt()
    {
        await using var h = await Seed();
        var f = await IterationReviewSetup(h,1);
        var reviews = IterationReviews(h,f.Files);
        var command = IterationSubmit(f);
        var id = command.Iteration.Id;
        var saved = await reviews.SubmitAsync(id,f.Context.Etag,command);
        var sid = saved.Submission!.SubmissionId;
        var detail = await reviews.SubmissionAsync(id,sid);
        var candidate = Assert.Single(detail.Package.Candidates);
        var attachment = Assert.Single(candidate.Original.Definition.TechnicalSource.Input.Components,c=>c.Kind=="DOCUMENT").SourceRef!;
        var documents = Documents(h,f.Files);
        var document = await documents.ReadAsync(attachment.Id,attachment.Version);
        var occurrence = document.Body.Contents.First().OccurrenceId;
        Assert.NotEmpty((await documents.DownloadAsync(attachment.Id,attachment.Version,occurrence)).Bytes);
        Assert.Equal(saved,(await reviews.OperationAsync(command.OperationId,false)).Result);
        var other = await Seed();
        await using var otherDb = other.Db;
        await RegisterScope(other);
        await GrantIteration(other);
        var foreign = IterationReviews(other,f.Files);
        async Task DeniedSame(Func<Guid,Task> lookup,Guid existing)
        {
            var existingError = await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>lookup(existing));
            var absentError = await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>lookup(Guid.NewGuid()));
            Assert.Equal(403,existingError.Status);
            Assert.Equal((absentError.Status,absentError.Message),(existingError.Status,existingError.Message));
        }
        await DeniedSame(i=>foreign.ContextAsync(i),id);
        await DeniedSame(i=>foreign.SubmissionAsync(i,sid),id);
        Assert.Equal("UNKNOWN",(await foreign.OperationAsync(command.OperationId,false)).State);
        h.Db.Sys_RoleFieldPerms.Add(new(){RoleId=72,ResourceKey="plm-engineering-iteration",FieldName="Inputs",Access=3});
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        Assert.Equal("FIELD_READ_FORBIDDEN",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>reviews.SubmissionAsync(id,sid))).Message);
        Assert.Equal(403,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>reviews.OperationAsync(command.OperationId,false))).Status);
        Assert.Equal(403,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>f.Candidates.ReadAsync(id,candidate.Reference.Id,"1"))).Status);
        await h.Db.Sys_RoleFieldPerms.Where(r=>r.ResourceKey=="plm-engineering-iteration" && r.FieldName=="Inputs").ExecuteDeleteAsync();
        var menu = await h.Db.Sys_Menus.SingleAsync(m=>m.MenuKey=="file-content");
        await h.Db.Sys_RoleActions.Where(r=>r.MenuId==menu.MenuId && r.ActionCode=="query").ExecuteDeleteAsync();
        Assert.Equal(403,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>documents.DownloadAsync(attachment.Id,attachment.Version,occurrence))).Status);
        Assert.Equal(403,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>reviews.SubmissionAsync(id,sid))).Status);
        Assert.Equal(403,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>reviews.OperationAsync(command.OperationId,false))).Status);
    }
}
