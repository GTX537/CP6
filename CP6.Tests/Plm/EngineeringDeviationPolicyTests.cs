using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CP6.Tests.Platform;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Plm;
using CP6.Entity.DomainModels.Sys;
using CP6.Entity.DomainModels.Wf;
using CP6.Core.Services.Wf;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private const string DevResource = "plm-engineering-deviation";
    private static EngineeringDeviationPolicyService DevOwner(Harness h) => new(h.Db, DevAuthority(h), ScopeFence(h));

    private static OperationsOwnerV1 DevAuthority(Harness h)
    {
        var catalog = new AuthorizationCatalogStoreV1();
        catalog.RegisterScope(DevResource, "临时偏离", [1,5], 1);
        catalog.RegisterFields(DevResource, [new("Decision","决定"), new("Exposure","计量"), new("Scope","范围")]);
        catalog.RegisterScope("plm-engineering-revision","工程修订",[1,2,3,4,5],5);
        catalog.RegisterFields("plm-engineering-revision",[]);
        catalog.Seal();
        return new OperationsOwnerV1(h.Db, new OperationsHttp { HttpContext = h.Http }, _ => Task.FromResult(h.User), catalog.Capture);
    }

    private static async Task<(Guid Eng, Guid Quality)> PrepareDeviation(Harness h)
    {
        await RegisterScope(h);
        foreach (var action in new[] { "query","propose","engineering","quality","customer","meter","decide","stop" })
            await EngineeringAction(h, DevResource, action);
        h.Db.Sys_RoleDataScopes.Add(new() { RoleId=72, ResourceKey=DevResource, ScopeType=5 });
        var users = new[] { "工程评价", "质量评价" }.Select(name => new Sys_User
            { UserName=name, Password="SIMULATED", RoleId=72 }).ToArray();
        h.Db.Sys_Users.AddRange(users);
        await h.Db.SaveChangesAsync(); h.Db.ChangeTracker.Clear();
        return (users[0].Id, users[1].Id);
    }

    private static async Task<DeviationProposal> DevProposal(Harness h)
    {
        await GrantEngineeringRevision(h);
        await RevisionRule(h);
        var reference = (await MakeRevision(Revisions(h))).Reference;
        var now = DateTimeOffset.UtcNow;
        return new("申请一", "DEVIATION", new(reference.Id,reference.Version,reference.Digest,"第十一条","B17","上海","配置甲","批次甲","试制"),
            "材料厚度偏离",null,null,null, now.AddHours(-1),now.AddDays(1),
            new("AFFECTED_UNIT","首次实际采用","件",0,"谱系内唯一实物","CUMULATIVE",h.User),"10","试制后检验",false);
    }
    private static Task<DeviationReceipt> DevSend(EngineeringDeviationPolicyService owner, Guid id, int version, string action,
        DeviationProposal? p=null, DeviationOpinion? opinion=null, DeviationOpening? opening=null) =>
        owner.Command(new(Guid.NewGuid(),id,version,action,"模拟业务说明",p,opinion,opening),default);

    [CurrentPermissionPostgresFact]
    public async Task Deviation_forward_login_successor_keeps_exposure_history_and_separate_decisions()
    {
        var dbName=await server.CreateIsolatedDatabaseAsync("20261129211500_FinanceMasterProfessionalVersions");
        await using var h=await SeedForDatabase(dbName);
        const string login="deviation_policy_business";
        var credential=Guid.NewGuid().ToString("N");
        // 前滚之前登记既有原命令读写角色。业务来源仅给当前 IAM 查询所用的表级读取。
        await using (var grant = await h.Db.Database.BeginTransactionAsync())
        {
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                SELECT set_config('cp6_sim.deviation_password',{credential},true);
                DO $role$
                BEGIN
                  EXECUTE format('CREATE ROLE deviation_policy_business LOGIN NOSUPERUSER NOBYPASSRLS PASSWORD %L',
                    current_setting('cp6_sim.deviation_password'));
                END $role$;
                GRANT USAGE ON SCHEMA cp6_authentication_v1,cp6_scope_authorization_v1,cp6_platform_admin_guard_v1,cp6_main_owner_v1,cp6_engineering_revision_v1 TO deviation_policy_business;
                GRANT SELECT ON public."Sys_Tenants",public."Sys_Users",public."Sys_Roles",public."Sys_UserRole",
                  public."Sys_RoleMenus",public."Sys_Menus",public."Sys_MenuAction",public."Sys_RoleAction",public."Sys_RoleDataScope",
                  public."Sys_RoleFieldPerm",public."Sys_Dept",cp6_authentication_v1.identity_admission_revisions,
                  cp6_scope_authorization_v1.environment,cp6_scope_authorization_v1.fences,cp6_platform_admin_guard_v1.root TO deviation_policy_business;
                GRANT UPDATE(revision) ON cp6_platform_admin_guard_v1.root TO deviation_policy_business;
                GRANT UPDATE(epoch) ON cp6_scope_authorization_v1.fences TO deviation_policy_business;
                GRANT EXECUTE ON FUNCTION cp6_authentication_v1.acquire(),cp6_platform_admin_guard_v1.acquire(),
                  cp6_scope_authorization_v1.writers_ready() TO deviation_policy_business;
                GRANT SELECT ON cp6_engineering_revision_v1.heads,cp6_engineering_revision_v1.working_versions TO deviation_policy_business;
                GRANT SELECT,INSERT ON cp6_main_owner_v1.operations TO deviation_policy_business;
                """);
            await grant.CommitAsync();
        }
        await RegisterScope(h);
        var sourceBefore=await DevProposal(h);
        Task<string> OriginalDigest() => h.Db.Database.SqlQuery<string>($"""
            SELECT encode(sha256(body_bytes),'hex') AS "Value" FROM cp6_engineering_revision_v1.working_versions
            WHERE tenant_id={h.Tenant} AND revision_id={sourceBefore.Scope.SourceId} AND revision=1
            """).SingleAsync();
        var before = await OriginalDigest();
        await h.Db.GetService<IMigrator>().MigrateAsync();
        Assert.Equal(before, await OriginalDigest());
        Assert.Equal(sourceBefore.Scope.SourceDigest, before);
        var reviewers = new[] { Guid.NewGuid(), Guid.NewGuid() };
        foreach(var id in reviewers) h.Db.Sys_Users.Add(new(){Id=id,UserName=id.ToString(),Password="SIMULATED",RoleId=72});
        foreach(var action in new[]{"query","propose","engineering","quality","customer","meter","decide","stop"})
            await EngineeringAction(h,DevResource,action);
        h.Db.Sys_RoleDataScopes.Add(new(){RoleId=72,ResourceKey=DevResource,ScopeType=5});
        await h.Db.SaveChangesAsync();h.Db.ChangeTracker.Clear();
        await using var runtime=ReviewLoginContext(h,login,credential);
        var business=h with { Db=runtime };var owner=DevOwner(business);
        var eng=DevOwner(DecisionActor(business,reviewers[0]));var quality=DevOwner(DecisionActor(business,reviewers[1]));
        Assert.Equal(login,await runtime.Database.SqlQueryRaw<string>("SELECT current_user::text AS \"Value\"").SingleAsync());
        Assert.True(await runtime.Database.SqlQueryRaw<bool>("""
            SELECT has_function_privilege(current_user,'cp6_main_owner_v1.deviation_original()','EXECUTE')
              AND NOT has_function_privilege('public','cp6_main_owner_v1.deviation_original()','EXECUTE') AS "Value"
            """).SingleAsync());
        Assert.False(await runtime.Database.SqlQueryRaw<bool>("""
            SELECT has_table_privilege(current_user,'cp6_main_owner_v1.deviation_versions','UPDATE')
              OR has_table_privilege(current_user,'public."Sys_Users"','UPDATE') AS "Value"
            """).SingleAsync());
        var scope=Guid.NewGuid();var p=sourceBefore;
        Assert.Equal(h.User,(await owner.Session(default)).ActorId);
        var command=new DeviationCommand(Guid.NewGuid(),scope,0,"PROPOSE","原始申请",p);
        var first=await owner.Command(command,default);
        Assert.Equal(first,await owner.Command(command,default));
        Assert.Equal(first,(await owner.Operation(first.OperationId,null,default)).Result);
        Assert.Equal(403,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>eng.Operation(first.OperationId,null,default))).Status);
        Assert.Equal(409,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>owner.Command(command with { Reason="改体" },default))).Status);
        Assert.Contains(scope,await owner.List(1,default));
        var other=Guid.NewGuid();
        Assert.Equal(409,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>DevSend(owner,other,0,"PROPOSE",p with {Application="换号"}))).Status);
        Assert.Equal("UNKNOWN",(await owner.Operation(other,null,default)).State);
        Assert.Equal("CLOSED",(await owner.Operation(other,new(other,p.Scope.SourceId,"PROPOSE"),default)).State);
        var opening=new DeviationOpening("4","2","原观察单","7");
        await DevSend(owner,scope,1,"OPENING",opening:opening);
        var yes=new DeviationOpinion("SUPPORTED","专业原意见","3");
        async Task ReviewAndAccept(int v)
        {
            await DevSend(eng,scope,v,"ENGINEERING",opinion:yes);
            await DevSend(quality,scope,v+1,"QUALITY",opinion:yes);
            await DevSend(quality,scope,v+2,"ACCEPT");
        }
        await ReviewAndAccept(2);
        var accepted=await owner.Read(scope,null,default);
        Assert.Equal("4",accepted.Balance);
        Assert.True((await owner.Applicability(scope,p.Scope,default)).DevScopeMatches);
        Assert.False((await owner.Applicability(scope,p.Scope,default)).ExecutionAuthorized);
        foreach (var mismatch in new[] { p.Scope with { Site="异地" }, p.Scope with { ObjectScope="另一批次" },
            p.Scope with { BaselineVersion="B18" }, p.Scope with { Purpose="生产" }, p.Scope with { Configuration="配置乙" } })
        {
            var result = await owner.Applicability(scope,mismatch,default);
            Assert.False(result.DevScopeMatches); Assert.False(result.ExecutionAuthorized);
        }
        await DevSend(owner,scope,5,"PROPOSE",p with { Application="申请二",Total="12",Until=p.Until!.Value.AddDays(2) });
        var draft=await owner.Read(scope,null,default);
        Assert.Equal("4",draft.Balance); Assert.Equal(opening,draft.Exposure!.Opening);
        Assert.Equal(p.Until,draft.Accepted!.Policy.Proposal.Until);
        Assert.Equal(p.Until!.Value.AddDays(2),draft.Pending!.Proposal.Until);
        // 即使在迁移属主会话，原接受版本的截止也无法原地延后。
        var mutation=await Assert.ThrowsAsync<Npgsql.PostgresException>(()=>h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.deviation_versions
            SET snapshot=convert_to(jsonb_set(convert_from(snapshot,'UTF8')::jsonb,
              ARRAY['Accepted','Policy','Proposal','Until'],to_jsonb(CAST({p.Until.Value.AddDays(2)} AS timestamptz)))::text,'UTF8')
            WHERE tenant_id={h.Tenant} AND scope_id={scope} AND version=5
            """));
        Assert.Equal("23514",mutation.SqlState);
        Assert.Equal(p.Until,(await owner.Read(scope,5,default)).Accepted!.Policy.Proposal.Until);
        await ReviewAndAccept(6);
        var successor = await owner.Read(scope,9,default);
        Assert.Equal("6",successor.Balance);
        Assert.Equal(opening,successor.Exposure!.Opening);
        Assert.Equal(p.Until!.Value.AddDays(2),successor.Accepted!.Policy.Proposal.Until);
        Assert.Equal(p.Until,(await owner.Read(scope,5,default)).Accepted!.Policy.Proposal.Until);
        Assert.Null((await owner.Read(scope,1,default)).Exposure);
        Assert.Equal("4",(await owner.Read(scope,5,default)).Balance);
        await DevSend(owner,scope,9,"STOP");
        Assert.False((await owner.Applicability(scope,p.Scope,default)).DevScopeMatches);
        await DevSend(owner,scope,10,"PROPOSE",p with { Application="缩限", Total="3" });
        await ReviewAndAccept(11);
        var shortfall=await owner.Read(scope,null,default);
        Assert.Equal("-3",shortfall.Balance);Assert.Equal(opening,shortfall.Exposure!.Opening);
        Assert.False((await owner.Applicability(scope,p.Scope,default)).DevScopeMatches);
        await DevSend(owner,scope,14,"PROPOSE",p with {Application="待拒绝"});
        await DevSend(eng,scope,15,"REJECT");
        Assert.Equal(3,(await owner.Read(scope,16,default)).Accepted!.Policy.Number);
        Assert.Equal(4,(await owner.Read(scope,16,default)).Rejected!.Policy.Number);

        // 同一永久谱系上同时存在当前有效政策与获批将来窗口，实际新用按有效窗口判断。
        var now = DateTimeOffset.UtcNow;
        await DevSend(owner,scope,16,"PROPOSE",p with { Application="恢复",Total="12" });
        await ReviewAndAccept(17);
        var future = p with { Application="下一窗口",From=now.AddDays(2),Until=now.AddDays(3),
            Scope=p.Scope with {Purpose="未来用途"}, Total="20" };
        await DevSend(owner,scope,20,"PROPOSE",future);
        await ReviewAndAccept(21);
        var current = await owner.Applicability(scope,p.Scope,default);
        Assert.True(current.DevScopeMatches); Assert.Equal(5,current.EffectivePolicyNumber); Assert.Equal("6",current.EffectiveBalance);
        Assert.False((await owner.Applicability(scope,future.Scope,default)).DevScopeMatches);
        await DevSend(owner,scope,24,"STOP");
        await DevSend(owner,scope,25,"PROPOSE",future with { Application="停止后的将来窗口" });
        await ReviewAndAccept(26);
        var gap = await owner.Applicability(scope,p.Scope,default);
        Assert.False(gap.DevScopeMatches); Assert.Null(gap.EffectivePolicyNumber); Assert.Null(gap.EffectiveBalance);
    }

    [CurrentPermissionPostgresFact]
    public async Task Deviation_concession_real_times_conflicts_missing_basis_and_permission_revocation()
    {
        await using var h=await Seed();var (e,q)=await PrepareDeviation(h);
        var owner=DevOwner(h);var engineering=DevOwner(DecisionActor(h,e));var quality=DevOwner(DecisionActor(h,q));
        var scope=Guid.NewGuid();var when=DateTimeOffset.UtcNow.AddDays(-3);
        var p=(await DevProposal(h)) with { Kind="CONCESSION",Nonconformance="NCR-003",OccurredAt=when,DiscoveredAt=when.AddHours(2) };
        await DevSend(owner,scope,0,"PROPOSE",p with { Meter=null,Total="10" });
        Assert.Equal("DEV_POLICY_BASIS_REQUIRED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>DevSend(quality,scope,1,"ACCEPT"))).Message);
        await DevSend(quality,scope,1,"REJECT");
        var first=await DevSend(owner,scope,2,"PROPOSE",p);
        var blocked=new DeviationOpinion("NON_WAIVABLE","法规原件","1");var yes=new DeviationOpinion("SUPPORTED","工程原件","1");
        await DevSend(quality,scope,3,"QUALITY",opinion:blocked);
        await DevSend(engineering,scope,4,"ENGINEERING",opinion:yes);
        await DevSend(owner,scope,5,"OPENING",opening:new("4","2","原计量","1"));
        Assert.Equal("DEV_PROFESSIONAL_CONFLICT",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>DevSend(quality,scope,6,"ACCEPT"))).Message);
        await DevSend(engineering,scope,6,"REJECT");
        Assert.Equal("DEV_METER_MAPPING_REQUIRED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>DevSend(owner,scope,7,"PROPOSE",p with { Meter=p.Meter! with {Unit="kg"} }))).Message);
        await DevSend(owner,scope,7,"PROPOSE",p with {Application="补正"});
        await DevSend(quality,scope,8,"QUALITY",opinion:yes);
        await DevSend(engineering,scope,9,"ENGINEERING",opinion:yes);
        await DevSend(quality,scope,10,"ACCEPT");
        var actual=(await owner.Read(scope,null,default)).Accepted!;
        Assert.Equal(when,actual.Policy.Proposal.OccurredAt);Assert.Equal("NCR-003",actual.Policy.Proposal.Nonconformance);
        Assert.True(actual.DecidedAt>actual.Policy.Proposal.DiscoveredAt);
        Assert.Equal(actual.DecidedAt,actual.EffectiveFrom);
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>DevSend(owner,scope,11,"PROPOSE",p with {Kind="DEVIATION"}));
        var applicability=await owner.Applicability(scope,p.Scope,default);
        Assert.False(applicability.DevScopeMatches);Assert.False(applicability.ExecutionAuthorized);
        Assert.Empty(await h.Db.Wf_FlowInstances.AsNoTracking().Where(i=>i.BizType=="PLM_DEV_DECISION").ToListAsync());
        await DevSend(owner,scope,11,"PROPOSE",p with {Application="未定截止",Until=null});
        await DevSend(quality,scope,12,"QUALITY",opinion:yes);
        await DevSend(engineering,scope,13,"ENGINEERING",opinion:yes);
        Assert.Equal("DEV_POLICY_BASIS_REQUIRED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>DevSend(quality,scope,14,"ACCEPT"))).Message);
        await DevSend(quality,scope,14,"REJECT");
        await DevSend(owner,scope,15,"PROPOSE",p with { Application="客户条件续期",Until=p.Until!.Value.AddDays(3),RequiresCustomer=true });
        var draft=await owner.Read(scope,null,default);
        Assert.Equal(p.Until,draft.Accepted!.Policy.Proposal.Until);
        Assert.Equal(p.Until.Value.AddDays(3),draft.Pending!.Proposal.Until);
        Assert.Equal(draft.Accepted.Policy.Number,actual.Policy.Number);
        await DevSend(quality,scope,16,"QUALITY",opinion:yes);
        await DevSend(engineering,scope,17,"ENGINEERING",opinion:yes);
        Assert.Equal("DEV_PROFESSIONAL_CONFLICT",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>DevSend(quality,scope,18,"ACCEPT"))).Message);
        var customer=Guid.NewGuid();
        h.Db.Sys_Users.Add(new(){Id=customer,UserName="模拟客户确认人",Password="SIMULATED",RoleId=72});
        await h.Db.SaveChangesAsync(); h.Db.ChangeTracker.Clear();
        await DevSend(DevOwner(DecisionActor(h,customer)),scope,18,"CUSTOMER",opinion:new("SUPPORTED","客户确认单","9"));
        await DevSend(quality,scope,19,"ACCEPT");
        var renewed=(await owner.Read(scope,null,default)).Accepted!;
        Assert.Equal(p.Until.Value.AddDays(3),renewed.Policy.Proposal.Until);
        Assert.Contains(renewed.Policy.Assessments,a=>a.ActorId==customer && a.Opinion.EvidenceVersion=="9");
        var menu=await h.Db.Sys_Menus.SingleAsync(m=>m.MenuKey==DevResource);
        await h.Db.Sys_RoleActions.Where(a=>a.MenuId==menu.MenuId && a.ActionCode=="query").ExecuteDeleteAsync();
        Assert.Equal(403,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>owner.Operation(first.OperationId,null,default))).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task Deviation_competing_versions_original_keys_and_serialization_retry_are_atomic()
    {
        await using var h = await Seed();
        await PrepareDeviation(h);
        var p = await DevProposal(h);
        var owner = DevOwner(h);
        var id = Guid.NewGuid();
        var command = new DeviationCommand(Guid.NewGuid(), id, 0, "PROPOSE", "登记原申请", p);
        // 延迟约束在 COMMIT 注入一次已确认的回滚。序列只作为夹具尝试次数。
        await h.Db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION public.sim_deviation_abort() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN IF NEW.owner='Main.Plm.Deviation.v1' AND nextval('public.sim_deviation_attempt')<=1
              THEN RAISE EXCEPTION '模拟提交冲突' USING ERRCODE='40001'; END IF; RETURN NULL; END $$;
            CREATE SEQUENCE public.sim_deviation_attempt;
            CREATE CONSTRAINT TRIGGER sim_deviation_abort AFTER INSERT ON cp6_main_owner_v1.operations
              DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION public.sim_deviation_abort();
            """);
        try
        {
            var saved = await owner.Command(command, default);
            Assert.Equal(1,saved.Version);
            Assert.Equal(saved,(await owner.Operation(command.OperationId,null,default)).Result);
            Assert.Equal(2,await h.Db.Database.SqlQueryRaw<long>("SELECT last_value AS \"Value\" FROM public.sim_deviation_attempt").SingleAsync());
            var peerDb=server.ContextForDatabase(CP6.Tests.Platform.TenantManagementPostgresFixture.Database,
                new CP6.Core.Services.Common.TenantContext {CurrentTenantId=h.Tenant});
            await using var peer = peerDb;
            var other=DevOwner(h with {Db=peer});
            async Task<string> Compete(EngineeringDeviationPolicyService candidate)
            {
                try { await DevSend(candidate,id,1,"OPENING",opening:new("4","2","观察单","1")); return "COMMITTED"; }
                catch(OrderPriceCorrectionException error) { return error.Message; }
            }
            var results=await Task.WhenAll(Compete(owner),Compete(other));
            Assert.Contains("COMMITTED",results);Assert.Contains("DEV_VERSION_CHANGED",results);
            await h.Db.Database.ExecuteSqlRawAsync("ALTER SEQUENCE public.sim_deviation_attempt RESTART WITH -2 MINVALUE -2");
            var key=Guid.NewGuid();
            var retry=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>owner.Operation(key,new(id,p.Scope.SourceId,"OPENING"),default));
            Assert.Equal(("TECHNICAL_RETRY",503),(retry.Message,retry.Status));
            Assert.Equal("UNKNOWN",(await owner.Operation(key,null,default)).State);
            Assert.Equal(2,(await owner.Read(id,null,default)).Version);
        }
        finally
        {
            await h.Db.Database.ExecuteSqlRawAsync("""
                DROP TRIGGER sim_deviation_abort ON cp6_main_owner_v1.operations;
                DROP FUNCTION public.sim_deviation_abort();
                DROP SEQUENCE public.sim_deviation_attempt;
                """);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Deviation_originals_require_current_native_source_object_field_and_actor()
    {
        await using var h=await Seed();
        var (reviewer,_) = await PrepareDeviation(h);
        var p=await DevProposal(h);
        var owner=DevOwner(h);
        var scope=Guid.NewGuid();
        var cmd=new DeviationCommand(Guid.NewGuid(),scope,0,"PROPOSE","原依据",p);
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>owner.Command(cmd with {
            Proposal=p with {Scope=p.Scope with {SourceDigest=new string('0',64)}} },default));
        Assert.Empty(await owner.List(1,default));
        var receipt=await owner.Command(cmd,default);
        // 模拟恢复时只拿到共同日志，缺少专业 Owner 的对应版本。不得返回已提交回执。
        var incomplete=cmd with { OperationId=Guid.NewGuid() };
        await using (var tx=await h.Db.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted))
        {
            await new MainOwnerOperationJournalV1(h.Db).Store("Main.Plm.Deviation.v1","Main.Plm.Deviation.commands.v1",
                incomplete.OperationId,h.User,MainOwnerOperationJournalV1.Encode(incomplete),
                receipt with {OperationId=incomplete.OperationId},[scope],new { source="SIMULATED" },default);
            await tx.CommitAsync();
        }
        Assert.Equal("DEV_ORIGINAL_UNAVAILABLE",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>owner.Operation(incomplete.OperationId,null,default))).Message);
        var peer=DevOwner(DecisionActor(h,reviewer));
        await h.Db.Sys_RoleDataScopes.Where(r=>r.ResourceKey=="plm-engineering-revision")
            .ExecuteUpdateAsync(s=>s.SetProperty(r=>r.ScopeType,1));
        Assert.Empty(await peer.List(1,default));
        Assert.Equal(403,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>peer.Read(scope,1,default))).Status);
        var close=Guid.NewGuid();
        Assert.Equal(403,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>peer.Operation(close,new(scope,p.Scope.SourceId,"QUALITY"),default))).Status);
        Assert.Equal("UNKNOWN",(await owner.Operation(close,null,default)).State);
        var hidden=new Sys_RoleFieldPerm {RoleId=72,ResourceKey=DevResource,FieldName="Exposure",Access=3};
        h.Db.Sys_RoleFieldPerms.Add(hidden);await h.Db.SaveChangesAsync();h.Db.ChangeTracker.Clear();
        Assert.Equal(403,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>owner.Operation(receipt.OperationId,null,default))).Status);
        Assert.Equal(403,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>owner.Read(scope,1,default))).Status);
        Assert.Equal(403,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>owner.Command(cmd,default))).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task Deviation_actual_HTTP_strict_original_identity_and_no_cache_after_revocation()
    {
        await using var h = await Seed();
        await PrepareDeviation(h);
        var proposal = await DevProposal(h);
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!,
            new Dictionary<string,string> { ["ScopeAuthorization__EnvironmentId"] = ScopeEnvironment.ToString() });
        var cookies = await Login(host,h);
        const string root = "api/engineering-deviations/owner-v1";
        async Task<HttpResponseMessage> Request(HttpMethod method, string path, object? body = null)
        {
            var request = OperationsRequest(cookies,method,root+path);
            if (body != null) request.Content = JsonContent.Create(body);
            return await host.Send(request);
        }
        using var session = await Request(HttpMethod.Get,"/scope");
        Assert.Equal(HttpStatusCode.OK,session.StatusCode);
        var id=Guid.NewGuid();
        var command=new DeviationCommand(Guid.NewGuid(),id,0,"PROPOSE","申请",proposal);
        var payload=JsonSerializer.SerializeToNode(command,new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        payload["decidedAt"]="2000-01-01T00:00:00Z";
        using var invalid=await Request(HttpMethod.Post,"/commands",payload);
        Assert.Equal(HttpStatusCode.BadRequest,invalid.StatusCode);
        using var saved=await Request(HttpMethod.Post,"/commands",command);
        Assert.Equal(HttpStatusCode.OK,saved.StatusCode);
        using var replay=await Request(HttpMethod.Post,"/commands",command);
        Assert.Equal(await saved.Content.ReadAsStringAsync(),await replay.Content.ReadAsStringAsync());
        using var historical=await Request(HttpMethod.Get,$"/{id}?version=1");
        Assert.Equal(HttpStatusCode.OK,historical.StatusCode);
        using var assessed=await Request(HttpMethod.Post,$"/{id}/applicability",proposal.Scope);
        Assert.Equal(HttpStatusCode.OK,assessed.StatusCode);
        using var data=JsonDocument.Parse(await assessed.Content.ReadAsStringAsync());
        Assert.False(data.RootElement.GetProperty("data").GetProperty("executionAuthorized").GetBoolean());
        var menu=await h.Db.Sys_Menus.SingleAsync(m=>m.MenuKey=="plm-engineering-revision");
        await h.Db.Sys_RoleActions.Where(a=>a.MenuId==menu.MenuId && a.ActionCode=="query").ExecuteDeleteAsync();
        using var denied=await Request(HttpMethod.Get,$"/operations/{command.OperationId}");
        Assert.Equal(HttpStatusCode.Forbidden,denied.StatusCode);
        Assert.True(denied.Headers.CacheControl?.NoStore);
    }

    [Fact]
    public async Task Deviation_workflow_terminal_cannot_replace_owner_decision() =>
        Assert.Equal("APP_DECISION_OWNER_REQUIRED",(await Assert.ThrowsAsync<ScopeAuthorizationExceptionV1>(()=>
            new ApprovalDispatcher([]).OnInstanceFinishedAsync(new Wf_FlowInstance{BizType="PLM_DEV_DECISION"},true,Guid.NewGuid(),null))).Message);
}
