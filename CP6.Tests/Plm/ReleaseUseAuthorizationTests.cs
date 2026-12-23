using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Plm;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static ReleaseUseRef UseRef(EngineeringSourceRefV1 r) => new(r.Owner,r.Id,r.Version,r.Digest);

    private static ReleaseUseScope UseScope(EngineeringReleaseCommandV1 intent, string digest, DateTimeOffset now, Guid occurrence) =>
        new(intent.OperationId,digest,UseRef(intent.Baseline),intent.TechnicalManifestDigest,UseRef(intent.TargetRefs[0]),
            intent.Purpose,"MANUFACTURE",intent.Purpose switch { "ENGINEERING" => "本次工程探索", "TRIAL" => "取得指定设计证据",
                "PILOT" => "验证产线重复性", _ => "正式供给" },"限定本次申请去向","达到上限或活动终止",
            new("REL-UNIT-START-v1","件","一工序首次实物进入","试验批 A","6",occurrence),now.AddHours(-1),now.AddHours(1));

    private sealed class ReleaseTestClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Current { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Current;
    }

    private static ReleasePurposePolicy UsePolicy(string[] conditions, ReleaseUseScope scope) =>
        new(conditions,ReleaseUsePolicy.Limits(scope).Select(m => new ReleaseMeterObservation(m,"实物首次进入登记","现场观测能力单@1")).ToArray(),
            ReleaseUsePolicy.Professional.Select(c => new ReleaseConditionReview(c,conditions.Contains(c),
                conditions.Contains(c) ? "模拟专业要求单@1要求该条件" : "模拟分类适用性原件@1核实本次无需此条件")).ToArray());

    [Theory]
    [InlineData("ENGINEERING")]
    [InlineData("TRIAL")]
    [InlineData("PILOT")]
    [InlineData("PRODUCTION")]
    public void ReleaseUse_policy_matrix_requires_every_selected_condition_without_inheriting_other_purposes(string purpose)
    {
        var now = DateTimeOffset.UtcNow;
        var reference = new EngineeringSourceRefV1("SIMULATED",Guid.NewGuid(),"1",new string('a',64));
        var scope = UseScope(new(Guid.NewGuid(),reference,reference.Digest,purpose,[reference]),reference.Digest,now,Guid.NewGuid());
        foreach (var other in new[] { "ANALYSIS","SHIP","ITER_ADOPT","VER_REQUEST","FREEZE" })
            Assert.Equal("REL_APPLICATION_INVALID",Assert.Throws<OrderPriceCorrectionException>(() =>
                ReleaseUsePolicy.Scope(scope with { Activity=other })).Message);
        var applicant = Guid.NewGuid();
        var s = new ReleaseUseSnapshot(scope.DispatchId,1,"APPLIED",applicant,applicant,scope,scope.Baseline,reference.Digest,
            null,null,null,null,null,[],Guid.NewGuid(),applicant,now,"模拟申请");
        var policyActor = Guid.NewGuid();
        var signer = Guid.NewGuid();
        var required = ReleaseUsePolicy.Required(purpose);
        var policy = UsePolicy(required,scope);
        var command = new ReleaseUseCommand(Guid.NewGuid(),s.DispatchId,1,"POLICY","核对必要条件",Policy:policy);
        foreach (var subset in required.Select(k => required.Except([k]).ToArray()).Append([]))
        {
            var incomplete = command with { Policy = policy with { Required = subset } };
            Assert.Equal("REL_POLICY_INCOMPLETE",Assert.Throws<OrderPriceCorrectionException>(
                () => ReleaseUsePolicy.Transition(s,incomplete,policyActor,now)).Message);
        }
        foreach (var missing in new[] { Array.Empty<ReleaseConditionReview>(), policy.Applicability.Skip(1).ToArray(),
            policy.Applicability.Select(r => r.Condition == "QA" ? r with { Required=null } : r).ToArray() })
            Assert.Equal("REL_POLICY_APPLICABILITY_INCOMPLETE",Assert.Throws<OrderPriceCorrectionException>(() =>
                ReleaseUsePolicy.Transition(s,command with { Policy=policy with { Applicability=missing } },policyActor,now)).Message);
        var secondLimit = scope.Meter with { Profile="REL-QUANTITY-ENTRY-v1", Unit="kg", Maximum="2.5" };
        var twoLimits = scope with { AdditionalMeters=[secondLimit] };
        var attested = UsePolicy(required,twoLimits);
        ReleaseUsePolicy.Policy(twoLimits,attested);
        foreach (var missing in new[] { policy.Observations, new[] { attested.Observations[0],attested.Observations[0] },
            attested.Observations.Select(o => o.Limit == secondLimit ? o with { Record="" } : o).ToArray(),
            attested.Observations.Select(o => o.Limit == secondLimit ? o with { Limit=o.Limit with { Unit="升" } } : o).ToArray() })
            Assert.Equal("REL_METER_OBSERVATION_INCOMPLETE",Assert.Throws<OrderPriceCorrectionException>(() =>
                ReleaseUsePolicy.Policy(twoLimits,attested with { Observations=missing })).Message);
        foreach (var extra in new string?[] { null, "QA", "VER_PLAN", "CUSTOMER", "DEV", "TOOL_QUALIFICATION" })
        {
            var c = command with { Policy = UsePolicy(extra == null ? required : [..required,extra],scope) };
            var state = ReleaseUsePolicy.Transition(s,c,policyActor,now);
            var fenced = extra != null || purpose is "PILOT" or "PRODUCTION";
            Assert.Equal(fenced ? "RequiredFenced" : "ASSESSED",state);
            var reviewed = s with { State = state, Version = 2, Policy = c.Policy, PolicyActor = policyActor };
            var sign = c with { Action = "SIGN", Policy = null, ExpectedVersion = 2 };
            if (fenced)
            {
                Assert.Equal("REL_REQUIRED_FENCED",Assert.Throws<OrderPriceCorrectionException>(
                    () => ReleaseUsePolicy.Transition(reviewed,sign,signer,now)).Message);
                continue;
            }
            var issued = reviewed with { State = ReleaseUsePolicy.Transition(reviewed,sign,signer,now), Version = 3, AuthorizationId = Guid.NewGuid() };
            foreach (var measure in new[] { scope.Meter, scope.Meter with { Profile = "REL-QUANTITY-ENTRY-v1", Maximum = "6.125", Unit = "kg" },
                scope.Meter with { Profile = "REL-OPERATION-OCCURRENCE-v1", Unit = "次" } })
            {
                var terms = scope with { Meter = measure };
                var permit = issued with { Scope = terms };
                var check = new ReleaseUseCheck(permit.AuthorizationId!.Value,3,terms);
                Assert.Equal("ALLOWED",ReleaseUsePolicy.Gate(permit,check,now));
                foreach (var mismatch in new[] { terms with { Baseline = scope.Baseline with { Id = Guid.NewGuid() } },
                    terms with { Site = scope.Site with { Version = "2" } }, terms with { Purpose = "PRODUCTION" },
                    terms with { Meter = measure with { Maximum = "7" } }, terms with { Meter = measure with { Unit = "另一单位" } },
                    terms with { Until = terms.Until.AddDays(1) } })
                    Assert.Equal("REL_SCOPE_MISMATCH",ReleaseUsePolicy.Gate(permit,check with { Scope = mismatch },now));
                var second = measure with { OccurrenceId = Guid.NewGuid(), Profile = "REL-OPERATION-OCCURRENCE-v1", Unit = "次", Maximum = "2" };
                var simultaneous = terms with { AdditionalMeters = [second] };
                var combined = permit with { Scope = simultaneous };
                Assert.Equal("ALLOWED",ReleaseUsePolicy.Gate(combined,check with { Scope = simultaneous },now));
                Assert.Equal("REL_SCOPE_MISMATCH",ReleaseUsePolicy.Gate(combined,check,now));
                Assert.Equal("REL_SCOPE_MISMATCH",ReleaseUsePolicy.Gate(combined,
                    check with { Scope = simultaneous with { AdditionalMeters = [second with { Maximum = "3" }] } },now));
                Assert.Equal("REL_OUTSIDE_WINDOW",ReleaseUsePolicy.Gate(permit,check,terms.Until));
                foreach (var control in new[] { "SUSPEND", "REVOKE", "EXPIRE" })
                {
                    var at = control == "EXPIRE" ? terms.Until : now;
                    var changed = ReleaseUsePolicy.Transition(permit,sign with { ExpectedVersion = 3, Action = control },signer,at);
                    Assert.NotEqual("ALLOWED",ReleaseUsePolicy.Gate(permit with { State = changed, Version = 4 },check with { Version = 4 },at));
                    Assert.Equal("ALLOWED",ReleaseUsePolicy.Gate(permit,check,now));
                }
            }
        }
    }

    [Fact]
    public void ReleaseUse_two_permits_cannot_supply_each_others_site_baseline_or_version()
    {
        var now = DateTimeOffset.UtcNow;
        var digest = new string('a',64);
        var baseline = new EngineeringSourceRefV1("Main.Plm.EngineeringBaseline.v1",Guid.NewGuid(),"1",digest);
        var site = new EngineeringSourceRefV1("Main.Space.PhysicalSiteIdentity.v1",Guid.NewGuid(),"1",digest);
        var a = UseScope(new(Guid.NewGuid(),baseline,digest,"TRIAL",[site]),digest,now,Guid.NewGuid());
        var b = a with { DispatchId=Guid.NewGuid(), Baseline=a.Baseline with { Id=Guid.NewGuid() }, Site=a.Site with { Id=Guid.NewGuid() } };
        var actor = Guid.NewGuid();
        ReleaseUseSnapshot Permit(ReleaseUseScope scope) => new(scope.DispatchId,3,"SIGNED",actor,actor,scope,scope.Baseline,digest,
            UsePolicy(ReleaseUsePolicy.Required(scope.Purpose),scope),Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),[],Guid.NewGuid(),actor,now,"模拟签署原件");
        var first = Permit(a);
        var second = Permit(b);
        foreach (var (selected,other) in new[] { (first,second),(second,first) })
        {
            var own = new ReleaseUseCheck(selected.AuthorizationId!.Value,selected.Version,selected.Scope);
            Assert.Equal("ALLOWED",ReleaseUsePolicy.Gate(selected,own,now));
            Assert.Equal("REL_SCOPE_MISMATCH",ReleaseUsePolicy.Gate(selected,own with { Scope=selected.Scope with { Site=other.Scope.Site } },now));
            Assert.Equal("REL_SCOPE_MISMATCH",ReleaseUsePolicy.Gate(selected,own with { Scope=selected.Scope with { Baseline=other.Scope.Baseline } },now));
            Assert.Equal("REL_AUTHORIZATION_MISMATCH",ReleaseUsePolicy.Gate(selected,own with { AuthorizationId=other.AuthorizationId!.Value },now));
            Assert.Equal("REL_AUTHORIZATION_MISMATCH",ReleaseUsePolicy.Gate(selected,own with { Version=2 },now));
        }
    }

    private static OperationsOwnerV1 ReleaseAuthority(Harness h, bool includeWorkOrder = false, bool includePlanning = false)
    {
        var catalog=new AuthorizationCatalogStoreV1();
        foreach(var key in new[]{"plm-engineering-baseline","plm-engineering-output-relations","plm-engineering-manufacturing","wms-plate-mold","plm-engineering-iteration","plm-configuration-rule","quality-specification","plm-controlled-document","file-content","plm-engineering-revision","plm-engineering-product","space-site","uom-profile","plm-engineering-bom","plm-engineering-routing","plm-tool-specification","erp-plate-mold","mes-machine","mes-work-center","product","plm-requirement-set","plm-engineering-requirement"})
        {
            catalog.RegisterScope(key,key,[1,2,3,4,5],5);catalog.RegisterFields(key,key switch{
                "plm-engineering-iteration"=>[new("Metadata","项目计划"),new("Inputs","准确输入"),new("Tasks","任务交付")],
                "plm-requirement-set"=>[new("Scope","适用范围"),new("Members","准确成员")],"plm-engineering-requirement"=>[new("Definition","需求定义"),new("Source","需求来源")],
                "wms-plate-mold"=>ToolFields.Select(field => new FieldRegistry.Field(field, field)).ToArray(),
                "quality-specification"=>[new("Metadata","规格资料"),new("Requirements","完整质量要求")],
                "plm-controlled-document"=>[new("Content","文档内容"),new("Metadata","文档资料")],"file-content"=>[new("Content","文件内容"),new("FileName","文件名称")],_=>[]});
        }
        catalog.RegisterScope(ReleaseUsePolicy.Resource,"用途许可",[1,5],1);
        catalog.RegisterFields(ReleaseUsePolicy.Resource,[new("Decision","政策与签署依据"),new("Meter","计量上限"),new("Scope","技术与使用范围")]);
        if (includePlanning)
        {
            foreach (var key in new[] { OperationsOwnerV1.Planning, OperationsOwnerV1.Production })
            {
                catalog.RegisterScope(key, key, [1, 2, 3, 4, 5], 1);
                catalog.RegisterFields(key, []);
            }
        }
        if (includeWorkOrder)
        {
            catalog.RegisterScope(OperationsOwnerV1.Mes, "工单", [1,2,3,4,5], 5);
            catalog.RegisterFields(OperationsOwnerV1.Mes, []);
        }
        catalog.Seal();return new(h.Db,new OperationsHttp{HttpContext=h.Http},_=>Task.FromResult(h.User),catalog.Capture);
    }

    private static async Task GrantReleaseLogin(Harness h, string role, string password)
    {
        await using var transaction = await h.Db.Database.BeginTransactionAsync();
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_catalog.set_config('cp6_sim.release_login_secret',{password},true)");
        // 只授本场景读取的原件与函数。两个 IAM 列沿用现行围栏，业务写入限本卡版本和共用原命令。
        await h.Db.Database.ExecuteSqlRawAsync($"""
            DO $$ BEGIN
              EXECUTE format('CREATE ROLE %I LOGIN NOSUPERUSER NOBYPASSRLS PASSWORD %L','{role}',current_setting('cp6_sim.release_login_secret'));
            END $$;
            GRANT USAGE ON SCHEMA
              cp6_approval_binding_v2, cp6_approval_decision_v2, cp6_approval_intake_v2, cp6_approval_runtime_v2,
              cp6_approval_start_v2,
              cp6_approval_tasks_v2, cp6_approval_withdraw_v2, cp6_authentication_v1, cp6_configuration_rule_v1,
              cp6_controlled_document_v1, cp6_document_review_application_v1, cp6_document_review_fact_v1,
              cp6_document_review_v1, cp6_engineering_baseline_v1, cp6_engineering_bom_v1, cp6_engineering_check_v1,
              cp6_engineering_iteration_v1, cp6_engineering_manufacturing_v1, cp6_engineering_product_v1,
              cp6_engineering_requirement_v1, cp6_engineering_revision_v1, cp6_engineering_routing_v1,
              cp6_file_content_v1, cp6_iteration_candidate_v1, cp6_iteration_review_application_v1,
              cp6_iteration_review_control_v1, cp6_iteration_review_fact_v1, cp6_iteration_review_v1,
              cp6_main_owner_v1, cp6_output_relations_v1, cp6_physical_site_identity_v1, cp6_platform_admin_guard_v1,
              cp6_quality_specification_v1, cp6_requirement_evaluation_v1, cp6_requirement_impact_v1,
              cp6_requirement_set_review_application_v1, cp6_requirement_set_review_fact_v1,
              cp6_requirement_set_review_v1, cp6_requirement_set_v1, cp6_resource_capability_v1,
              cp6_resource_source_v1, cp6_scope_authorization_v1, cp6_uom_profile_v1, cp6_uom_time_v1,
              cp6_workflow_authoring_v2, public TO {role};
            GRANT SELECT ON
              cp6_approval_decision_v2.decisions, cp6_approval_intake_v2.submissions,
              cp6_authentication_v1.identity_admission_revisions, cp6_configuration_rule_v1.heads,
              cp6_configuration_rule_v1.versions, cp6_controlled_document_v1.availability,
              cp6_controlled_document_v1.heads, cp6_controlled_document_v1.versions,
              cp6_document_review_application_v1.applications, cp6_document_review_application_v1.receipts,
              cp6_engineering_baseline_v1.baselines, cp6_engineering_baseline_v1.release_intents,
              cp6_engineering_baseline_v1.release_links, cp6_engineering_baseline_v1.source_guard_revision,
              cp6_engineering_bom_v1.heads, cp6_engineering_bom_v1.versions, cp6_engineering_check_v1.runs,
              cp6_engineering_iteration_v1.heads, cp6_engineering_iteration_v1.versions,
              cp6_engineering_manufacturing_v1.heads, cp6_engineering_manufacturing_v1.versions,
              cp6_engineering_product_v1.heads, cp6_engineering_product_v1.versions,
              cp6_engineering_requirement_v1.heads, cp6_engineering_requirement_v1.versions,
              cp6_engineering_revision_v1.heads, cp6_engineering_revision_v1.working_versions,
              cp6_engineering_routing_v1.heads, cp6_engineering_routing_v1.versions, cp6_file_content_v1.contents,
              cp6_file_content_v1.disposition_completions, cp6_file_content_v1.dispositions,
              cp6_file_content_v1.events, cp6_file_content_v1.heads, cp6_iteration_candidate_v1.heads,
              cp6_iteration_candidate_v1.versions, cp6_iteration_review_application_v1.applications,
              cp6_iteration_review_application_v1.receipts, cp6_iteration_review_control_v1.heads,
              cp6_iteration_review_control_v1.issues, cp6_iteration_review_fact_v1.facts,
              cp6_iteration_review_fact_v1.streams, cp6_iteration_review_v1.policies,
              cp6_iteration_review_v1.submissions, cp6_main_owner_v1.operations, cp6_output_relations_v1.controls,
              cp6_output_relations_v1.heads, cp6_output_relations_v1.records, cp6_output_relations_v1.versions,
              cp6_physical_site_identity_v1.heads, cp6_physical_site_identity_v1.versions,
              cp6_platform_admin_guard_v1.root, cp6_quality_specification_v1.controls,
              cp6_quality_specification_v1.heads, cp6_quality_specification_v1.records,
              cp6_quality_specification_v1.versions, cp6_requirement_evaluation_v1.controls,
              cp6_requirement_evaluation_v1.heads, cp6_requirement_evaluation_v1.records,
              cp6_requirement_impact_v1.cases, cp6_requirement_impact_v1.requests,
              cp6_requirement_set_review_application_v1.applications,
              cp6_requirement_set_review_application_v1.receipts, cp6_requirement_set_review_fact_v1.facts,
              cp6_requirement_set_review_fact_v1.streams, cp6_requirement_set_review_v1.submissions,
              cp6_requirement_set_v1.heads, cp6_requirement_set_v1.versions, cp6_resource_capability_v1.heads,
              cp6_resource_capability_v1.versions, cp6_resource_source_v1.heads, cp6_resource_source_v1.versions,
              cp6_scope_authorization_v1.environment, cp6_scope_authorization_v1.fences, cp6_uom_profile_v1.heads,
              cp6_uom_profile_v1.versions, cp6_uom_time_v1.heads, cp6_uom_time_v1.versions, public."Space_Site",
              public."Sys_Dept", public."Sys_MenuAction", public."Sys_Menus", public."Sys_RoleAction",
              public."Sys_RoleDataScope", public."Sys_RoleFieldPerm", public."Sys_RoleMenus", public."Sys_Roles",
              public."Sys_Tenants", public."Sys_UserRole", public."Sys_Users", public."T_WorkCenter" TO {role};
            GRANT EXECUTE ON FUNCTION
              cp6_approval_binding_v2.ready(), cp6_approval_decision_v2.ready(),
              cp6_approval_decision_v2.ready_before_recovery(), cp6_approval_intake_v2.ready(),
              cp6_approval_start_v2.ready(), cp6_approval_start_v2.ready_before_subflows(),
              cp6_approval_tasks_v2.ready(), cp6_approval_withdraw_v2.ready(), cp6_authentication_v1.acquire(),
              cp6_controlled_document_v1.availability_ready(), cp6_controlled_document_v1.ready(),
              cp6_document_review_application_v1.ready(), cp6_document_review_fact_v1.ready(),
              cp6_document_review_v1.ready(), cp6_engineering_baseline_v1.hold_source(text),
              cp6_engineering_baseline_v1.ready(), cp6_engineering_bom_v1.ready(),
              cp6_engineering_iteration_v1.ready(), cp6_engineering_manufacturing_v1.ready(),
              cp6_engineering_requirement_v1.ready(), cp6_engineering_routing_v1.ready(),
              cp6_file_content_v1.ready(), cp6_file_content_v1.workflow_ready(), cp6_iteration_candidate_v1.ready(),
              cp6_iteration_review_application_v1.ready(), cp6_iteration_review_control_v1.effects_ready(),
              cp6_iteration_review_control_v1.ready(), cp6_iteration_review_fact_v1.ready(),
              cp6_iteration_review_v1.ready(), cp6_output_relations_v1.ready(),
              cp6_physical_site_identity_v1.payload(jsonb), cp6_platform_admin_guard_v1.acquire(),
              cp6_quality_specification_v1.ready(), cp6_requirement_evaluation_v1.ready(),
              cp6_requirement_impact_v1.ready(), cp6_requirement_set_review_application_v1.ready(),
              cp6_requirement_set_review_fact_v1.ready(), cp6_requirement_set_review_v1.ready(),
              cp6_requirement_set_v1.ready(), cp6_resource_capability_v1.approval_ready(),
              cp6_resource_capability_v1.ready(), cp6_resource_source_v1.payload(text, jsonb),
              cp6_scope_authorization_v1.writers_ready(), cp6_workflow_authoring_v2.activation_ready(),
              cp6_workflow_authoring_v2.publication_ready(), cp6_workflow_authoring_v2.ready() TO {role};
            GRANT UPDATE(revision) ON cp6_platform_admin_guard_v1.root TO {role};
            GRANT UPDATE(epoch) ON cp6_scope_authorization_v1.fences TO {role};
            GRANT INSERT ON cp6_main_owner_v1.operations TO {role};
            """);
        await transaction.CommitAsync();
    }

    [CurrentPermissionPostgresFact]
    public async Task ReleaseUse_actual_HTTP_requires_current_query_exact_inputs_CSRF_and_no_cache()
    {
        await using var h = await Seed();
        await RegisterScope(h);
        await EngineeringAction(h,ReleaseUsePolicy.Resource,"query");
        await EngineeringAction(h,ReleaseUsePolicy.Resource,"apply");
        var settings = await DocumentHostSettings(new ContentStore());
        settings["QualitySpecification__EvidenceMode"] = "DEMO";
        settings["RequirementEvaluation__EvidenceMode"] = "DEMO";
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!,settings,requestTimeout:TimeSpan.FromSeconds(90));
        var cookies = await Login(host,h);
        const string root = "/api/release-use/owner-v1";
        var id = Guid.NewGuid();
        var command = new ReleaseUseCommand(Guid.NewGuid(),id,1,"SIGN","模拟签署");
        async Task<HttpResponseMessage> Send(HttpMethod method,string path,object? body = null,bool csrf = true)
        {
            using var request = OperationsRequest(cookies,method,root+path,body,csrf);
            return await host.Send(request);
        }
        using (var session = await Send(HttpMethod.Get,"/scope"))
        {
            Assert.True(session.Headers.CacheControl?.NoStore);
            var policy = await DocumentHttpData<ReleaseUseSession>(session);
            Assert.Equal(h.Tenant,policy.TenantId);
            Assert.Equal(4,policy.RequiredConditions.Count);
        }
        using (var response = await Send(HttpMethod.Post,"/commands",command,false))
            Assert.Equal(System.Net.HttpStatusCode.Forbidden,response.StatusCode);
        var injected = JsonSerializer.SerializeToNode(command,new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        injected["authorizationId"] = Guid.NewGuid();
        using (var response = await Send(HttpMethod.Post,"/commands",injected))
            Assert.Equal(System.Net.HttpStatusCode.BadRequest,response.StatusCode);
        var original = "/operations/"+command.OperationId;
        using (var response = await Send(HttpMethod.Get,original))
            Assert.Equal("UNKNOWN",(await DocumentHttpData<ReleaseUseOperation>(response)).State);
        using (var response = await Send(HttpMethod.Get,"/"+id+"?version=1"))
            Assert.Equal(System.Net.HttpStatusCode.Forbidden,response.StatusCode);
        using (var response = await Send(HttpMethod.Post,original+"/close",new ReleaseUseClose(id,"APPLY")))
            Assert.Equal(System.Net.HttpStatusCode.Forbidden,response.StatusCode);
        var menu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == ReleaseUsePolicy.Resource);
        await h.Db.Sys_RoleActions.Where(a => a.MenuId == menu.MenuId && a.ActionCode == "query").ExecuteDeleteAsync();
        using (var response = await Send(HttpMethod.Get,original))
        {
            Assert.Equal(System.Net.HttpStatusCode.Forbidden,response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task ReleaseUse_forward_minimal_login_independent_trial_signature_original_retry_and_current_gate()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261130090000_EngineeringBaselineSourceFences");
        await using var h = await SeedForDatabase(database);
        var policyActor = Guid.NewGuid();
        h.Db.Sys_Users.Add(new(){ Id=policyActor, UserName="REL政策负责人", Password="SIMULATED", RoleId=72 });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var (internalSource,_) = await InternalFreezeSource(h,true,singleOutput:true);
        var occurrence = internalSource.Command.Operations!.Single().OccurrenceId;
        var f = await BaselineSetup(h, source:internalSource, additionalProjectMember:policyActor, beforeCheck:async () =>
        {
            await EngineeringAction(h,"plm-engineering-baseline","release-request");
            foreach (var action in new[] { "query","apply","policy","meter","decide","control" })
                await EngineeringAction(h,ReleaseUsePolicy.Resource,action);
            h.Db.Sys_RoleDataScopes.Add(new(){ RoleId=72, ResourceKey=ReleaseUsePolicy.Resource, ScopeType=5 });
            await h.Db.SaveChangesAsync();
            h.Db.ChangeTracker.Clear();
        });
        var files = f.Review.Source.Files;
        var baseline = Baselines(h,files);
        var frozen = await baseline.FreezeAsync(f.Command);
        var route = await Routings(h).ReadAsync(internalSource.Command.Operations![0].Routing.Id);
        var site = route.Body.SiteRef ?? (await Iterations(h,files).SitesAsync()).First(s => s.Enabled).Reference;
        var trial = new EngineeringReleaseCommandV1(Guid.NewGuid(),frozen.Baseline,frozen.TechnicalManifestDigest,"TRIAL",[site]);
        var dispatch = await baseline.RequestReleaseAsync(trial);
        var formal = trial with { OperationId=Guid.NewGuid(), Purpose="PRODUCTION" };
        var formalDispatch = await baseline.RequestReleaseAsync(formal);
        var engineering = trial with { OperationId=Guid.NewGuid(),Purpose="ENGINEERING" };
        var engineeringDispatch = await baseline.RequestReleaseAsync(engineering);
        // 资格办理前，冻结、已应用的 ITER 专业评审及用途委托都没有产生许可。
        Assert.Equal(0,await h.Db.Database.SqlQueryRaw<int>(
            "SELECT count(*)::int AS \"Value\" FROM cp6_main_owner_v1.operations WHERE owner='Main.Plm.ReleaseUse.v1'").SingleAsync());
        var before = (await baseline.ReadAsync(frozen.Baseline.Id)).OriginalJson;
        var role = "rel_use_" + Guid.NewGuid().ToString("N");
        var password = Guid.NewGuid().ToString("N");
        await GrantReleaseLogin(h,role,password);
        await h.Db.Database.MigrateAsync();
        Assert.Equal(before,(await baseline.ReadAsync(frozen.Baseline.Id)).OriginalJson);
        var hook = new ToolAssociationSqlHook();
        var observe = new ToolAssociationSqlHook { Before = sql =>
        {
            Assert.False(sql.CommandText.TrimStart().StartsWith("LOCK TABLE ",StringComparison.OrdinalIgnoreCase),
                "REL 读取来源须使用已登记的来源围栏。");
            return Task.CompletedTask;
        }};
        await using var login = ReviewLoginContext(h,role,password,observe,hook);
        await login.Database.OpenConnectionAsync();
        Assert.Equal(role,await login.Database.SqlQueryRaw<string>("SELECT session_user::text AS \"Value\"").SingleAsync());
        Assert.True(await login.Database.SqlQueryRaw<bool>("""
            SELECT has_function_privilege(current_user,'cp6_main_owner_v1.release_use_original()','EXECUTE')
              AND NOT has_function_privilege('public','cp6_main_owner_v1.release_use_original()','EXECUTE')
              AND has_table_privilege('cp6_main_owner_v1.release_use_versions','SELECT')
              AND has_table_privilege('cp6_main_owner_v1.release_use_versions','INSERT')
              AND NOT has_table_privilege('cp6_main_owner_v1.release_use_versions','UPDATE,DELETE,TRUNCATE,MAINTAIN')
              AND NOT has_table_privilege('public','cp6_main_owner_v1.release_use_versions','SELECT,INSERT,UPDATE')
              AND NOT EXISTS(SELECT FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid=c.relnamespace
                WHERE left(n.nspname,11)='cp6_finance' AND c.relkind IN ('r','p') AND has_table_privilege(c.oid,'SELECT,INSERT,UPDATE,DELETE'))
              AND NOT has_table_privilege('cp6_engineering_baseline_v1.release_intents','INSERT,UPDATE,DELETE,MAINTAIN')
              AND NOT has_table_privilege('cp6_engineering_revision_v1.heads','INSERT,UPDATE,DELETE,MAINTAIN') AS "Value"
            """).SingleAsync());
        var business = h with { Db = login };
        var clock = new ReleaseTestClock(DateTimeOffset.UtcNow);
        ReleaseUseAuthorizationService Owner(Harness x) => new(x.Db,ReleaseAuthority(x),ScopeFence(x),Baselines(x,files),new("DEMO"),clock);
        var applicant = Owner(business);
        var policy = Owner(DecisionActor(business,policyActor));
        var signer = Owner(DecisionActor(business,f.Review.Source.Iteration.Reviewer));
        var single = UseScope(trial,dispatch.DispatchDigest,clock.Current,occurrence);
        var scope = single with { AdditionalMeters=[single.Meter with { Profile="REL-QUANTITY-ENTRY-v1",Unit="kg",Maximum="2.5" }] };
        Assert.True((await applicant.Session(default)).FieldsWritable);
        Assert.Null((await applicant.Read(trial.OperationId,null,default)).Snapshot);
        var apply = new ReleaseUseCommand(Guid.NewGuid(),scope.DispatchId,0,"APPLY","首次试制",scope);
        var applied = await applicant.Command(apply,default);
        Assert.Equal(applied,await applicant.Command(apply,default));
        Assert.Equal("ORIGINAL_OPERATION_INPUT_CONFLICT",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => applicant.Command(apply with { Reason="改体" },default))).Message);
        var p = UsePolicy(ReleaseUsePolicy.Required("TRIAL"),scope);
        var assess = new ReleaseUseCommand(Guid.NewGuid(),scope.DispatchId,1,"POLICY","确认前置",Policy:p);
        Assert.Equal("REL_INDEPENDENT_DECISION_REQUIRED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => applicant.Command(assess,default))).Message);
        await policy.Command(assess,default);
        var sign = new ReleaseUseCommand(Guid.NewGuid(),scope.DispatchId,2,"SIGN","依据本用途全部原件签发");
        var attempts = 0;
        hook.Before = async sql =>
        {
            if (sql.CommandText.Contains("INSERT INTO cp6_main_owner_v1.release_use_versions") && ++attempts <= 2)
                await RaiseToolSerialization(sql);
        };
        var retry = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => signer.Command(sign,default));
        Assert.Equal(("TECHNICAL_RETRY",503,2),(retry.Message,retry.Status,attempts));
        Assert.Equal("UNKNOWN",(await signer.Operation(sign.OperationId,default)).State);
        attempts = 1;
        var issued = await signer.Command(sign,default);
        hook.Before = null;
        Assert.Equal(3,attempts);
        var signed = (await signer.Read(scope.DispatchId,3,default)).Snapshot!;
        Assert.Equal(frozen.OutputBindingDigest,signed.Technical!.OutputBindingDigest);
        Assert.Equal(internalSource.Command.OutputRelations!.Id,signed.Technical.OutputRelations!.Id);
        var referenced = await signer.Authorization(issued.AuthorizationId!.Value,issued.Version,default);
        Assert.Equal("Main.Plm.UseAuthorization.v1",referenced.Authorization!.Owner);
        Assert.Equal(issued.OperationId,referenced.Snapshot!.OperationId);
        Assert.Equal(signed.AuthorizationId,issued.AuthorizationId);
        Assert.Equal(p.Required,signed.Basis.Select(x => x.Condition));
        Assert.Equal(MainOwnerOperationJournalV1.Encode(scope),MainOwnerOperationJournalV1.Encode(signed.Scope));
        Assert.Equal(ReleaseUsePolicy.Limits(scope),signed.Policy!.Observations.Select(o => o.Limit).ToArray());
        var check = new ReleaseUseCheck(signed.AuthorizationId!.Value,3,scope);
        Assert.True((await signer.Check(scope.DispatchId,check,default)).Allowed);
        Assert.Equal("REL_SCOPE_MISMATCH",(await signer.Check(scope.DispatchId,check with { Scope=single },default)).Reason);
        Assert.False((await signer.Check(scope.DispatchId,check with { Scope = scope with { DispatchId = formal.OperationId } },default)).Allowed);
        Assert.Equal(issued,(await signer.Operation(issued.OperationId,default,new(scope.DispatchId,"SIGN"))).Result);
        Assert.Equal("ORIGINAL_OPERATION_INPUT_CONFLICT",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            signer.Operation(issued.OperationId,default,new(scope.DispatchId,"REJECT")))).Message);
        Assert.Null((await baseline.ReconcileReleaseAsync(trial.OperationId)).Link);
        await signer.Command(sign with { OperationId=Guid.NewGuid(),ExpectedVersion=3,Action="SUSPEND" },default);
        Assert.False((await signer.Check(scope.DispatchId,check with { Version=4 },default)).Allowed);
        await signer.Command(sign with { OperationId=Guid.NewGuid(),ExpectedVersion=4,Action="REVOKE" },default);
        Assert.Equal("SIGNED",(await signer.Read(scope.DispatchId,3,default)).Snapshot!.State);
        Assert.Equal(issued,(await signer.Operation(sign.OperationId,default)).Result);
        var formalScope = UseScope(formal,formalDispatch.DispatchDigest,DateTimeOffset.UtcNow,occurrence);
        await applicant.Command(apply with { OperationId=Guid.NewGuid(),DispatchId=formal.OperationId,Application=formalScope },default);
        var fenced = await policy.Command(assess with { OperationId=Guid.NewGuid(),DispatchId=formal.OperationId,
            Policy=UsePolicy(ReleaseUsePolicy.Required("PRODUCTION"),formalScope) },default);
        Assert.Equal("RequiredFenced",fenced.State);
        var denied = sign with { OperationId=Guid.NewGuid(), DispatchId=formal.OperationId };
        Assert.Equal("REL_REQUIRED_FENCED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => signer.Command(denied,default))).Message);
        var rejected = await signer.Command(denied with { OperationId=Guid.NewGuid(),Action="REJECT" },default);
        Assert.Equal("REJECTED",rejected.State);
        Assert.Null((await baseline.ReconcileReleaseAsync(formal.OperationId)).Link);
        Assert.Equal("CLOSED",(await signer.Operation(denied.OperationId,default,new(formal.OperationId,"SIGN"))).State);
        Assert.Equal("ORIGINAL_OPERATION_CLOSED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => signer.Command(denied,default))).Message);
        Assert.Equal("ORIGINAL_OPERATION_INPUT_CONFLICT",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            signer.Operation(denied.OperationId,default,new(formal.OperationId,"REJECT")))).Message);
        Assert.Equal("ORIGINAL_OPERATION_FORBIDDEN",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            applicant.Operation(issued.OperationId,default))).Message);
        Assert.Equal("REL_VERSION_INVALID",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            applicant.Read(Guid.Empty,null,default))).Message);
        var engScope = UseScope(engineering,engineeringDispatch.DispatchDigest,clock.Current,occurrence);
        await applicant.Command(apply with { OperationId=Guid.NewGuid(),DispatchId=engineering.OperationId,Application=engScope },default);
        await policy.Command(assess with { OperationId=Guid.NewGuid(),DispatchId=engineering.OperationId,
            Policy=UsePolicy(ReleaseUsePolicy.Required("ENGINEERING"),engScope) },default);
        var engSigned = await signer.Command(sign with { OperationId=Guid.NewGuid(),DispatchId=engineering.OperationId },default);
        var engCheck = new ReleaseUseCheck(engSigned.AuthorizationId!.Value,engSigned.Version,engScope);
        clock.Current = engScope.Until;
        Assert.Equal("REL_OUTSIDE_WINDOW",(await signer.Check(engineering.OperationId,engCheck,default)).Reason);
        var expired = await signer.Command(sign with { OperationId=Guid.NewGuid(),ExpectedVersion=3,DispatchId=engineering.OperationId,Action="EXPIRE" },default);
        Assert.Equal("EXPIRED",expired.State);
        Assert.Equal("SIGNED",(await signer.Authorization(engSigned.AuthorizationId.Value,3,default)).Snapshot!.State);
        var events = await login.Database.SqlQuery<byte[]>($"""
            SELECT snapshot AS "Value" FROM cp6_main_owner_v1.release_use_versions WHERE tenant_id={h.Tenant}
              AND environment_id={ScopeEnvironment} ORDER BY dispatch_id,version
            """).ToArrayAsync();
        var snapshots = events.Select(v => JsonSerializer.Deserialize<ReleaseUseSnapshot>(v)!).ToArray();
        Assert.Equal(12,snapshots.Length);
        Assert.Equal(new[] { "APPLIED","ASSESSED","SIGNED","SUSPENDED","REVOKED" },
            snapshots.Where(x => x.DispatchId == scope.DispatchId).Select(x => x.State));
        Assert.Equal(new[] { "APPLIED","RequiredFenced","REJECTED" },
            snapshots.Where(x => x.DispatchId == formal.OperationId).Select(x => x.State));
        var evidence = Environment.GetEnvironmentVariable("CP6_PERMISSION_PG_ROOT")!;
        await File.WriteAllBytesAsync(Path.Combine(evidence,"rel-use-chain.json"),JsonSerializer.SerializeToUtf8Bytes(new
        {
            data="SIMULATED",baseline=frozen,trial=dispatch,production=formalDispatch,engineering=engineeringDispatch,issued,rejected,engSigned,expired,
            originalDigests=events.Select(MainOwnerOperationJournalV1.Digest),snapshots,
            frozenBeforeAndAfter=MainOwnerOperationJournalV1.Digest(System.Text.Encoding.UTF8.GetBytes(before))
        }));

        await using var other = await SeedForDatabase(database);
        await RegisterScope(other);
        await EngineeringAction(other,ReleaseUsePolicy.Resource,"query");
        await using var otherLogin = ReviewLoginContext(other,role,password);
        var outsider = Owner(other with { Db=otherLogin });
        Assert.Equal("UNKNOWN",(await outsider.Operation(issued.OperationId,default)).State);
        Assert.Equal("OBJECT_FORBIDDEN",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            outsider.Authorization(issued.AuthorizationId.Value,3,default))).Message);

        var siteMenu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == "space-site");
        await h.Db.Sys_RoleActions.Where(a => a.MenuId == siteMenu.MenuId && a.ActionCode == "query").ExecuteDeleteAsync();
        Assert.Equal(403,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            signer.Authorization(issued.AuthorizationId.Value,3,default))).Status);
        h.Db.Sys_RoleFieldPerms.Add(new() { RoleId=72,ResourceKey=ReleaseUsePolicy.Resource,FieldName="Meter",Access=3 });
        await h.Db.SaveChangesAsync();
        Assert.Equal("FIELD_READ_FORBIDDEN",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            signer.Operation(issued.OperationId,default))).Message);
    }
}
