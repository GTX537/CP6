using System.Net;
using System.Text.Json;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Mes;
using CP6.Entity.DomainModels.Fin;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private async Task<(GlActors Actors, GlClient Maker, GlClient Reviewer, AuthenticationApiProcess Host)> ProfessionalBoard(
        Harness h, string kind, string? businessConnection = null, string legal = "SIM-LEGAL")
    {
        var actors = await SeedGlBoard(h,kind,kind == "tax" ? "tax-code" : "center",legal);
        foreach (var action in GlActions.Where(action => action != "import"))
            await GrantLegacyAuthorityAction(h,"fin-account",kind + "-" + action);
        var host = await AuthenticationApiProcess.Start(businessConnection ?? h.Db.Database.GetConnectionString()!,GlHostSettings());
        var route = $"api/fin/{kind}/owner-v1";
        var maker = new GlClient(host,await Login(host,h),route);
        var checker = new GlClient(host,await Login(host,"gl-checker-"+kind,"Price1!Password",h.Tenant.ToString("N")),route);
        if (businessConnection != null)
        {
            // IAM 的登录成功触发器先记录用户修订。财务请求开始前收回该共享表的写权。
            var login = new NpgsqlConnectionStringBuilder(businessConnection).Username!;
            await using var owner = new NpgsqlConnection(h.Db.Database.GetConnectionString());
            await owner.OpenAsync();
            await using var tighten = new NpgsqlCommand(
                $"REVOKE INSERT,UPDATE,DELETE ON cp6_authentication_v1.identity_admission_revisions FROM {new NpgsqlCommandBuilder().QuoteIdentifier(login)}", owner);
            await tighten.ExecuteNonQueryAsync();
            await using var runtime = new NpgsqlConnection(businessConnection);
            await runtime.OpenAsync();
            await using var rights = new NpgsqlCommand("""
                SELECT bool_and(c.relowner <> r.oid AND NOT r.rolsuper AND NOT r.rolbypassrls
                  AND has_table_privilege(c.oid,'SELECT')
                  AND NOT has_table_privilege(c.oid,'INSERT,UPDATE,DELETE,TRUNCATE,REFERENCES,TRIGGER,MAINTAIN'))
                FROM pg_class c JOIN pg_namespace n ON c.relnamespace=n.oid CROSS JOIN pg_roles r
                WHERE r.rolname=current_user AND c.relkind='r' AND (
                  n.nspname IN ('cp6_resource_source_v1','cp6_engineering_routing_v1','cp6_engineering_revision_v1','cp6_engineering_product_v1')
                  OR c.oid IN ('public."Sys_Dept"'::regclass,'public."M_Machine"'::regclass,'public."T_WorkCenter"'::regclass,
                      'cp6_operations_owner_v1.department_mappings'::regclass,'cp6_authentication_v1.identity_admission_revisions'::regclass))
                """, runtime);
            Assert.Equal(true, await rights.ExecuteScalarAsync());
        }
        await maker.AuthenticateBook();
        await checker.AuthenticateBook();
        return (actors,maker,checker,host);
    }

    private static async Task<string> ForwardFinanceLogin(Harness h)
    {
        var login = "finance_master_" + Guid.NewGuid().ToString("N");
        var password = Guid.NewGuid().ToString("N");
        // 在升级前按旧 schema 逐表授权。新表没有默认授权，配置表的业务身份只读。
        await using (var setup = new NpgsqlConnection(h.Db.Database.GetConnectionString()))
        {
            await setup.OpenAsync();
            await using var registration = new NpgsqlCommand($"""
                CREATE ROLE {login} LOGIN NOSUPERUSER NOBYPASSRLS PASSWORD '{password}';
                DO $rights$ DECLARE ns text; BEGIN
                  FOR ns IN SELECT nspname FROM pg_namespace WHERE nspname='public' OR left(nspname,4)='cp6_' LOOP
                    EXECUTE format('GRANT USAGE ON SCHEMA %I TO {login}',ns);
                    IF ns IN ('cp6_resource_source_v1','cp6_engineering_routing_v1','cp6_engineering_revision_v1','cp6_engineering_product_v1') THEN
                      EXECUTE format('GRANT SELECT ON ALL TABLES IN SCHEMA %I TO {login}',ns);
                      CONTINUE;
                    END IF;
                    EXECUTE format('GRANT SELECT,INSERT,UPDATE,DELETE ON ALL TABLES IN SCHEMA %I TO {login}',ns);
                    EXECUTE format('GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA %I TO {login}',ns);
                    EXECUTE format('GRANT USAGE ON ALL SEQUENCES IN SCHEMA %I TO {login}',ns);
                  END LOOP;
                END $rights$;
                REVOKE INSERT,UPDATE,DELETE ON cp6_fin_mfg_v1.ledgers,cp6_fin_mfg_v1.members,
                  public."Sys_Dept",public."M_Machine",public."T_WorkCenter",
                  cp6_operations_owner_v1.department_mappings FROM {login};
                """,setup);
            await registration.ExecuteNonQueryAsync();
            await using var before = new NpgsqlCommand("""
                SELECT NOT has_function_privilege(@login,'cp6_resource_source_v1.payload(text,jsonb)','EXECUTE')
                   AND NOT has_function_privilege(@login,'cp6_engineering_routing_v1.ready()','EXECUTE')
                """,setup);
            before.Parameters.AddWithValue("login",login);
            Assert.Equal(true,await before.ExecuteScalarAsync());
        }
        await h.Db.GetService<IMigrator>().MigrateAsync("20261129211500_FinanceMasterProfessionalVersions");
        var runtime = new NpgsqlConnectionStringBuilder(h.Db.Database.GetConnectionString()) {Username=login,Password=password};
        await using (var nonOwner = new NpgsqlConnection(runtime.ConnectionString))
        {
            await nonOwner.OpenAsync();
            await using var rights=new NpgsqlCommand("""
                SELECT has_function_privilege('cp6_resource_source_v1.payload(text,jsonb)','EXECUTE')
                  AND has_function_privilege('cp6_engineering_routing_v1.ready()','EXECUTE')
                  AND NOT has_function_privilege('cp6_resource_source_v1.capture(text,jsonb,boolean)','EXECUTE')
                  AND NOT has_function_privilege('cp6_engineering_routing_v1.advance()','EXECUTE')
                  AND current_user=session_user AND NOT r.rolsuper AND NOT r.rolbypassrls AND bool_and(c.relowner<>r.oid
                  AND has_table_privilege(c.oid,'SELECT')
                  AND has_table_privilege(c.oid,'INSERT')=(c.relname='invoice_tax_freezes')
                  AND NOT has_table_privilege(c.oid,'UPDATE,DELETE,TRUNCATE,REFERENCES,TRIGGER,MAINTAIN')
                  AND NOT EXISTS(SELECT FROM aclexplode(c.relacl) acl WHERE acl.grantee=0))
                FROM pg_roles r,pg_class c WHERE r.rolname=current_user AND c.relnamespace='cp6_fin_gl_v1'::regnamespace
                  AND c.relname IN ('legacy_sources','tax_policies','center_sources','invoice_tax_freezes')
                GROUP BY r.rolsuper,r.rolbypassrls HAVING count(*)=4
                """,nonOwner);
            Assert.Equal(true,await rights.ExecuteScalarAsync());
        }
        return runtime.ConnectionString;
    }

    [CurrentPermissionPostgresFact]
    public async Task Professional_tax_freezes_real_invoice_and_preserves_old_segments_and_receipt()
    {
        var name = await server.CreateIsolatedDatabaseAsync("20261129114500_IterationReviewNativeIdentities");
        await using var h = await SeedForDatabase(name);
        var old = new TaxCode { Code="SIM-OLD",Name="原进项",Rate=0.112233m,Direction=TaxDirection.Input,Recoverable=false };
        h.Db.TaxCodes.Add(old);
        await h.Db.SaveChangesAsync();
        var runtime = await ForwardFinanceLogin(h);
        Assert.Equal(old.Rate,(await h.Db.TaxCodes.AsNoTracking().SingleAsync(t=>t.Id==old.Id)).Rate);
        var account = new GlAccount { Code="SIM-FEE",Name="模拟费用科目",StandardScheme="SIM",IsActive=true };
        h.Db.GlAccounts.Add(account);
        await h.Db.SaveChangesAsync();
        await GrantLegacyAuthorityAction(h,"fin-ap-invoice","add");
        await GrantLegacyAuthorityAction(h,"fin-ap-invoice","tax-history");
        var (actors,maker,checker,host) = await ProfessionalBoard(h,"tax",runtime);
        await using var lifetime = host;
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_gl_v1.legacy_sources VALUES({h.Tenant},{actors.Ledger},'TAX_CODE',{old.Id})
            """);
        var legacy=Assert.Single((await maker.Read("/templates/legacy")).EnumerateArray());
        Assert.Equal("0.112233",legacy.GetProperty("rate").GetString());
        Assert.Equal("LEGACY_UNPROVEN",legacy.GetProperty("kind").GetString());
        Assert.Empty(await new ApMasterService(h.Db).ListTaxCodesAsync(true));
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        foreach (var (id,rate) in new[] {(first,"0.100000"),(second,"0.200000")})
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_gl_v1.tax_policies(tenant_id,ledger_id,id,direction,recoverable,rate_text,
                    jurisdiction_key,category_key,allowed_uses,valid_dates,enabled)
                VALUES({h.Tenant},{actors.Ledger},{id},'INPUT',true,{rate},'SIM-J','SIM-C',ARRAY['AP_INPUT'],
                    daterange({GlBusinessDay},null,'[)'),true)
                """);
        var content = new TaxCodeContentV1("模拟税码","0.100000","INPUT",true,"SIM-J","SIM-C",["AP_INPUT"],first,GlBusinessDay,null);
        var snapshot = await maker.Read("/roots");
        foreach (var bad in new[] { content with { Direction="OUTPUT",AllowedUses=["AR_OUTPUT"] },
            content with { Direction="0" }, content with { AllowedUses=["AR_OUTPUT"] } })
            await GlReject(maker,"/commands",GlInput(snapshot,"create",content:bad,code:"BAD",activate:true),
                HttpStatusCode.UnprocessableEntity,"TAX_COMBINATION_INVALID");
        foreach (var rate in new[] { "-0.100000","1e-1","1000.000000"," 0.100000","0.1234567" })
            await GlReject(maker,"/commands",GlInput(snapshot,"create",content:content with {Rate=rate},code:"BAD",activate:true),
                HttpStatusCode.UnprocessableEntity,"INVALID_INPUT");
        var missingDirection=JsonSerializer.SerializeToNode(content,JsonSerializerOptions.Web)!.AsObject();
        missingDirection.Remove("direction");
        using (var invalid=await maker.Send(HttpMethod.Post,"/commands",GlInput(snapshot,"create",content:missingDirection,code:"BAD",activate:true)))
            Assert.Equal(HttpStatusCode.BadRequest,invalid.StatusCode);
        var once=Guid.NewGuid();
        // 隔离库的下一笔事件确定中止一次；序列在事务回滚后保留尝试计数。
        await h.Db.Database.ExecuteSqlRawAsync("""
            CREATE SEQUENCE public.sim_finance_serial;
            CREATE FUNCTION public.sim_finance_retry() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
            BEGIN IF nextval('public.sim_finance_serial')=1
              THEN RAISE EXCEPTION '模拟并发中止' USING ERRCODE='40001'; END IF; RETURN NEW; END $$;

            CREATE CONSTRAINT TRIGGER sim_finance_event AFTER INSERT ON cp6_fin_gl_v1.events
              DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION public.sim_finance_retry();
            """);
        var created=await maker.Write("/commands",GlInput(snapshot,"create",code:"sim-tax",activate:true,content:content,operation:once));
        var root=created.GetProperty("rootId").GetGuid();
        Assert.Equal(2L,await h.Db.Database.SqlQueryRaw<long>("SELECT last_value AS \"Value\" FROM public.sim_finance_serial").SingleAsync());
        await GlRelease(maker,checker,root);
        var head = await maker.Head(root);
        var version = head.GetProperty("version").GetProperty("id").GetGuid();
        var date = GlBusinessDay.AddDays(2);
        var command = new TaxInvoiceCommandV1(Guid.NewGuid(), head.GetProperty("scopeRevision").GetInt64(),
            "SIM-BP","SIM-INV",date,date,"CNY",1m,[new(root,version,"SIM-J","SIM-C",123.45m,account.Id)]);
        var api = "api/fin/ap/invoice/professional-drafts";
        await GlReject(maker,api,command with {OperationRef=Guid.NewGuid(),
            Lines=[command.Lines[0] with {JurisdictionKey="SIM-OTHER"}]},HttpStatusCode.UnprocessableEntity,"TAX_USE_DENIED");
        var saved = await maker.Write(api,command);
        Assert.Equal("135.80",saved.GetProperty("grossAmount").GetString());
        Assert.Equal(version,saved.GetProperty("lines")[0].GetProperty("versionId").GetGuid());
        Assert.Equal("12.35",saved.GetProperty("lines")[0].GetProperty("actualTax").GetString());
        await GlStep(maker,root,"successor",content with {Rate="0.200000",PolicyId=second,From=date,ToExclusive=date.AddDays(3)},false);
        await GlRelease(maker,checker,root);
        var nextHead=await maker.Head(root);
        Assert.NotEqual(head.GetProperty("proposal").GetProperty("id").GetGuid(),nextHead.GetProperty("proposal").GetProperty("id").GetGuid());
        var parts=nextHead.GetProperty("timeline").GetProperty("segments");
        Assert.Equal(3,parts.GetArrayLength());
        Assert.Equal(version,parts[2].GetProperty("versionId").GetGuid());
        Assert.Equal(saved.GetRawText(),(await maker.Read(api+"/commands/"+command.OperationRef)).GetRawText());
        Assert.Equal(saved.GetRawText(),(await maker.Write(api,command)).GetRawText());
        var invoice=await h.Db.ApInvoices.Include(row=>row.Lines).SingleAsync(row=>row.Id==saved.GetProperty("invoiceId").GetGuid());
        Assert.Equal(12.35m,Assert.Single(invoice.Lines).TaxAmount);
        var legacyAp=new ApInvoiceService(h.Db,null!,new FinSequenceService(h.Db));
        var poRequest=new FinApInvoiceRequest { PurchaseOrderId=Guid.NewGuid(),SupplierId="SIM-BP",SupplierInvoiceNo="SIM-PO-TAX",
            InvoiceDate=date.ToDateTime(TimeOnly.MinValue),DueDate=date.ToDateTime(TimeOnly.MinValue),CurrencyCd="CNY",
            Lines=[new() {Qty=1,UnitPrice=123.45m,TaxCodeId=old.Id,ExpenseAccountId=account.Id}] };
        var po=await legacyAp.CreateInvoiceFromPurchaseAsync(poRequest,"SIM");
        Assert.Equal("TAX_VERSION_REQUIRED",po.Result.Code);
        Assert.False(await h.Db.ApInvoices.AnyAsync(i=>i.SupplierInvoiceNo=="SIM-PO-TAX"));
        var query=$"/selection?rootId={root}&date={date:yyyy-MM-dd}&purpose=AP_INPUT&jurisdiction=SIM-J&category=SIM-C&currency=CNY";
        Assert.Equal("0.200000",(await maker.Read(query)).GetProperty("rate").GetString());
        Assert.Equal(version,(await maker.Read(query.Replace(date.ToString("yyyy-MM-dd"),date.AddDays(3).ToString("yyyy-MM-dd")))).GetProperty("versionId").GetGuid());
        var routes=await h.Db.Database.SqlQuery<string>($"SELECT route_key AS \"Value\" FROM cp6_fin_gl_v1.outbox WHERE root_id={root}").ToArrayAsync();
        Assert.Equal(2,routes.Length);
        Assert.All(routes,r=>Assert.Equal("finance.tax-code.refresh.v1",r));
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE cp6_fin_gl_v1.tax_policies SET enabled=false WHERE id={second}");
        using var revoked=await maker.Send(HttpMethod.Get,query);
        Assert.Equal("TAX_POLICY_UNPROVEN",(await GlJson(revoked,HttpStatusCode.UnprocessableEntity)).GetProperty("message").GetString());
        await DeviceEvidence("wp11-02-tax.json",new {legacy,firstProposal=head.GetProperty("proposal"),successor=nextHead.GetProperty("proposal"),
            timeline=parts,originalInvoice=saved,storedApInvoice=invoice.Id,storedApTax=invoice.TaxAmount,poFallback=po.Result.Code,routes});
    }

    [CurrentPermissionPostgresFact]
    public Task Professional_center_checks_exact_machine_source_parent_type_and_interval_uniqueness() => ProfessionalCenterCase(false);

    [CurrentPermissionPostgresFact]
    public Task Fm15_machine_routing_and_parent_department_share_remain_held_until_outer_rollback() => ProfessionalCenterCase(true);

    [CurrentPermissionPostgresFact]
    public Task WP1139_rate_release_adopts_the_registered_FM15_machine_and_ancestor_versions() => ProfessionalCenterCase(true, true);

    private async Task ProfessionalCenterCase(bool checkUse, bool rateRelease = false)
    {
        var name = await server.CreateIsolatedDatabaseAsync("20261129114500_IterationReviewNativeIdentities");
        await using var h = await SeedForDatabase(name);
        var runtime = rateRelease ? null : await ForwardFinanceLogin(h);
        if (rateRelease)
            await h.Db.GetService<IMigrator>().MigrateAsync("20261129211500_FinanceMasterProfessionalVersions");
        var parent = await RoutingParent(h);
        var routeCommand = RoutingCreate(parent);
        await Routings(h).CommandAsync(routeCommand);
        var route = await Routings(h).ReadAsync(routeCommand.RoutingId);
        var departmentId = Guid.NewGuid();
        await GrantLegacyAuthorityAction(h,"pub-dept","query");
        h.Db.Sys_Depts.Add(new() {Id=departmentId,DeptCode="SIM-DEPT",DeptName="模拟车间",Path="/"+departmentId+"/",Enable=true});
        await h.Db.SaveChangesAsync();
        var authority=await GrantMachine(h);
        await SeedMachine(h);
        var machine=Assert.Single(await new ResourceSourceOwnerV1(h.Db,authority).ListAsync("MACHINE"));
        var legacyCenter=new CostCenter {Code="SIM-RAW",Name="旧裸串",Type=(CostCenterType)0,LinkMachineId="SIM-BARE"};
        h.Db.CostCenters.Add(legacyCenter);
        await h.Db.SaveChangesAsync();
        var (actors,maker,checker,host)=await ProfessionalBoard(h,"center",runtime);
        await using var lifetime=host;
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_gl_v1.center_sources VALUES({h.Tenant},{actors.Ledger},{machine.Reference.Owner},
                {machine.Reference.Id},daterange({GlBusinessDay},null,'[)'),true),
                ({h.Tenant},{actors.Ledger},'Main.Iam.Department.v1',{departmentId},daterange({GlBusinessDay},null,'[)'),true),
                ({h.Tenant},{actors.Ledger},{route.Reference.Owner},{route.Reference.Id},daterange({GlBusinessDay},null,'[)'),true)
            """);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_gl_v1.legacy_sources VALUES({h.Tenant},{actors.Ledger},'COST_CENTER',{legacyCenter.Id})
            """);
        var legacy=Assert.Single((await maker.Read("/templates/legacy")).EnumerateArray());
        Assert.Equal(0,legacy.GetProperty("type").GetInt32());
        Assert.Equal("SIM-BARE",legacy.GetProperty("linkMachineId").GetString());
        Assert.Equal("LEGACY_UNPROVEN",legacy.GetProperty("kind").GetString());
        Assert.Empty((await maker.Read("api/fin/cost-center?includeInactive=true")).GetProperty("data").EnumerateArray());
        var machineChoice = Assert.Single((await maker.Read($"/professional-options?centerType=MACHINE&date={GlBusinessDay:yyyy-MM-dd}")).EnumerateArray());
        var source=new FinancialSourceRefV1(machine.Reference.Owner,machine.Reference.Id,machine.Reference.Version,
            machine.Reference.Digest,"COST_ATTRIBUTION");
        Assert.Equal(source,machineChoice.GetProperty("source").Deserialize<FinancialSourceRefV1>(JsonSerializerOptions.Web));
        var ap=new ApInvoiceService(h.Db,null!,new FinSequenceService(h.Db));
        var ar=new ArInvoiceService(h.Db,null!,null!,new FinSequenceService(h.Db));
        var apResult=await ap.CreateAsync(new ApInvoice {SupplierId="SIM-CENTER",Lines=[new() {CostCenterId=legacyCenter.Id,Amount=1m}]},"SIM");
        var arResult=await ar.CreateAsync(new ArInvoice {CustomerId="SIM-CENTER",Lines=[new() {CostCenterId=legacyCenter.Id,Amount=1m}]},"SIM");
        Assert.Equal("COST_CENTER_VERSION_REQUIRED",apResult.Code);
        Assert.Equal("COST_CENTER_VERSION_REQUIRED",arResult.Code);
        foreach (var table in new[] {"Fin_ApInvoiceLine","Fin_ArInvoiceLine","Fin_BudgetLine","Fin_DepreciationEntry"})
        {
            // 私有合成库验证插入门先于未提供的其余业务字段生效。
            var denied=await Assert.ThrowsAsync<PostgresException>(()=>h.Db.Database.ExecuteSqlRawAsync(
                "INSERT INTO public.\""+table+"\"(\"TenantId\",\"CostCenterId\") VALUES({0},{1})",h.Tenant,legacyCenter.Id));
            Assert.Equal("23514",denied.SqlState);
            Assert.Equal("COST_CENTER_VERSION_REQUIRED",denied.MessageText);
        }
        var deptChoice=Assert.Single((await maker.Read($"/professional-options?centerType=DEPARTMENT&date={GlBusinessDay:yyyy-MM-dd}")).EnumerateArray());
        var deptSource=deptChoice.GetProperty("source").Deserialize<FinancialSourceRefV1>(JsonSerializerOptions.Web);
        var deptBody=new CostCenterContentV1("模拟部门中心","DEPARTMENT",null,deptSource,null,GlBusinessDay,null);
        await GlReject(maker,"/commands",GlInput(await maker.Read("/roots"),"create",content:deptBody with {CenterType="0"},code:"BAD",activate:true),
            HttpStatusCode.UnprocessableEntity,"MASTER_KIND_INVALID");
        foreach (var type in new[] {"DEPARTMENT","PROCESS"})
        {
            var absent=await GlCreate(maker,"SIM-UNPROVEN-"+type,deptBody with {CenterType=type,Source=null},true);
            await GlReject(maker,"/commands",GlInput(await maker.Head(absent),"submit",absent),HttpStatusCode.UnprocessableEntity,"CENTER_SOURCE_UNPROVEN");
        }
        var foreignLedger=Guid.NewGuid();
        var foreignRoot=Guid.NewGuid();
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_mfg_v1.ledgers(tenant_id,id,environment_id,mode,legal_entity_key,ledger_key,currency,business_date)
              SELECT tenant_id,{foreignLedger},environment_id,mode,'SIM-OTHER-LEGAL','SIM-OTHER-BOOK',currency,business_date
              FROM cp6_fin_mfg_v1.ledgers WHERE id={actors.Ledger};
            INSERT INTO cp6_fin_gl_v1.books(tenant_id,ledger_id,scheme,basis_key,roles,currencies,professional_available,policy_from)
              SELECT tenant_id,{foreignLedger},scheme,basis_key,roles,currencies,professional_available,policy_from
              FROM cp6_fin_gl_v1.books WHERE ledger_id={actors.Ledger};
            INSERT INTO cp6_fin_gl_v1.roots(tenant_id,ledger_id,id,code,master_kind)
              VALUES({h.Tenant},{foreignLedger},{foreignRoot},'SIM-FOREIGN','COST_CENTER')
            """);
        await GlReject(maker,"/commands",GlInput(await maker.Read("/roots"),"create",content:deptBody with {ParentRootId=foreignRoot},
            code:"SIM-FOREIGN-HIERARCHY",activate:true),HttpStatusCode.NotFound,"NOT_FOUND_OR_NOT_VISIBLE");
        var firstDraft=await GlCreate(maker,"sim-first-draft",deptBody,true);
        var childDraft=await GlCreate(maker,"sim-child-draft",deptBody with {ParentRootId=firstDraft},true);
        foreach (var invalidParent in new[] {firstDraft,childDraft})
            await GlReject(maker,"/commands",GlInput(await maker.Head(firstDraft),"revise",firstDraft,
                deptBody with {ParentRootId=invalidParent},activate:true),HttpStatusCode.UnprocessableEntity,"PARENT_CYCLE");
        var department=await GlCreate(maker,"sim-department",deptBody,true);
        await GlReject(maker,"/commands",GlInput(await maker.Head(department),"revise",department,deptBody with {ParentRootId=department},activate:true),
            HttpStatusCode.UnprocessableEntity,"PARENT_CYCLE");
        await GlRelease(maker,checker,department);
        var routeChoice=Assert.Single((await maker.Read($"/professional-options?centerType=PROCESS&date={GlBusinessDay:yyyy-MM-dd}")).EnumerateArray());
        var processBody=new CostCenterContentV1("模拟工序中心","PROCESS",department,
            routeChoice.GetProperty("source").Deserialize<FinancialSourceRefV1>(JsonSerializerOptions.Web),
            route.Body.Operations.Single().OccurrenceId,GlBusinessDay,null);
        var process=await GlCreate(maker,"sim-process",processBody,true);
        await GlRelease(maker,checker,process);
        var until=GlBusinessDay.AddDays(6);
        var content=new CostCenterContentV1("模拟机器中心","MACHINE",process,source,null,GlBusinessDay,until);
        await GlReject(maker,"/commands",GlInput(await maker.Read("/roots"),"create",content:content with {ParentRootId=Guid.NewGuid()},code:"SIM-FOREIGN-PARENT",activate:true),
            HttpStatusCode.NotFound,"NOT_FOUND_OR_NOT_VISIBLE");
        var root=await GlCreate(maker,"sim-machine",content,true);
        await GlRelease(maker,checker,root);
        var query=$"/selection?machineId={source.Id}&purpose=COST_ATTRIBUTION&date={GlBusinessDay:yyyy-MM-dd}";
        Assert.Equal(root,(await maker.Read(query)).GetProperty("rootId").GetGuid());
        if (checkUse)
        {
            await h.Db.Database.MigrateAsync();
            if (rateRelease)
            {
                await VerifyRegisteredRateReleaseAsync(h, actors, maker, checker, legacyCenter.Id, root,
                    route.Body.Operations.Single().OccurrenceId);
                return;
            }
            var sourceAuthority = RoutingAuthority(h);
            var used = await ProbeMasterItem(h,maker,actors.Ledger,FinanceMasterRulesV1.Center,"COST_ATTRIBUTION",root,null,
                sourceAuthority,() => CheckCenterRowLocks(h,source.Id,route.Reference.Id,departmentId));
            await CheckHistoricalCenterSourceAccess(h,maker,sourceAuthority,Assert.IsType<FinMasterUsedItemV1>(used));
            return;
        }
        var conflict=await GlCreate(maker,"sim-other-machine",content,true);
        var approved=await GlApproved(maker,checker,conflict);
        await GlReject(checker,$"/roots/{conflict}/publish-preview",GlPreviewInput(approved),
            HttpStatusCode.UnprocessableEntity,"MACHINE_INTERVAL_CONFLICT");
        var child=await GlCreate(maker,"sim-child",deptBody with {ParentRootId=root},true);
        var childHead=await GlApproved(maker,checker,child);
        using var invalid=await checker.Send(HttpMethod.Post,$"/roots/{child}/publish-preview",GlPreviewInput(childHead));
        Assert.Equal("CHILD_INTERVAL_CONFLICT",(await GlJson(invalid,HttpStatusCode.UnprocessableEntity)).GetProperty("message").GetString());
        var missing=await GlCreate(maker,"sim-no-source",content with {Source=null},true);
        await GlReject(maker,"/commands",GlInput(await maker.Head(missing),"submit",missing),
            HttpStatusCode.UnprocessableEntity,"CENTER_SOURCE_UNPROVEN");
        await GlStep(maker,department,"suspend");
        using var blockedParent=await maker.Send(HttpMethod.Get,query);
        Assert.Equal("PARENT_UNAVAILABLE",(await GlJson(blockedParent,HttpStatusCode.UnprocessableEntity)).GetProperty("message").GetString());
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE cp6_fin_gl_v1.center_sources SET enabled=false WHERE source_id={source.Id}");
        // 使用独立的根查询验证来源失证，避免暂停父链抢先拒绝。
        var restoreHead=await checker.Head(department);
        var decision=await checker.Write("/commands",GlInput(restoreHead,"approve-restore",department));
        await checker.Write("/commands",GlInput(await checker.Head(department),"restore",department,decisionId:decision.GetProperty("decisionId").GetGuid()));
        using var revoked=await maker.Send(HttpMethod.Get,query+"&rootId="+root);
        Assert.Equal("CENTER_SOURCE_UNPROVEN",(await GlJson(revoked,HttpStatusCode.UnprocessableEntity)).GetProperty("message").GetString());
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE cp6_fin_gl_v1.center_sources SET enabled=true WHERE source_id={source.Id}");
        Assert.Equal(root,(await maker.Read(query+"&rootId="+root)).GetProperty("rootId").GetGuid());
        var adjacent=await GlCreate(maker,"sim-adjacent",content with {From=until,ToExclusive=null},true);
        await GlRelease(maker,checker,adjacent);
        await GlStep(maker,root,"suspend");
        var restore=await checker.Write("/commands",GlInput(await checker.Head(root),"approve-restore",root));
        // 用相邻版本的真实引用注入重叠投影，覆盖显式、按机器推导和恢复的同一唯一域。
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_gl_v1.segments(tenant_id,ledger_id,root_id,revision,valid_from,to_exclusive,version_id,release_id)
              SELECT tenant_id,ledger_id,root_id,revision,{GlBusinessDay},{until},version_id,release_id
              FROM cp6_fin_gl_v1.segments WHERE root_id={adjacent} AND valid_from={until}
            """);
        foreach (var path in new[] {query,query+"&rootId="+root})
        {
            using var duplicate=await maker.Send(HttpMethod.Get,path);
            Assert.Equal("MACHINE_INTERVAL_CONFLICT",(await GlJson(duplicate,HttpStatusCode.UnprocessableEntity)).GetProperty("message").GetString());
        }
        await GlReject(checker,"/commands",GlInput(await checker.Head(root),"restore",root,decisionId:restore.GetProperty("decisionId").GetGuid()),
            HttpStatusCode.UnprocessableEntity,"MACHINE_INTERVAL_CONFLICT");
        var historical=(await maker.Head(root)).GetProperty("proposal");
        await GlStep(maker,root,"retire");
        using (var polluted=await maker.Send(HttpMethod.Get,query))
            Assert.Equal("MASTER_VERSION_INTERVAL_UNPROVEN",(await GlJson(polluted,HttpStatusCode.ServiceUnavailable)).GetProperty("message").GetString());
        Assert.Equal(adjacent,(await maker.Read(query.Replace(GlBusinessDay.ToString("yyyy-MM-dd"),until.ToString("yyyy-MM-dd")))).GetProperty("rootId").GetGuid());
        var prior=await maker.Read($"/roots/{root}/history?proposalId={historical.GetProperty("id").GetGuid()}&revision={historical.GetProperty("revision").GetInt64()}");
        Assert.Equal(source.Id,prior.GetProperty("version").GetProperty("content").GetProperty("source").GetProperty("id").GetGuid());
        await DeviceEvidence("wp11-02-centers.json",new {sourceLogin="来源只读非属主",deptChoice,routeChoice,machineChoice,legacy,department,process,machine=root,adjacent,source,prior});

    }

    [CurrentPermissionPostgresFact]
    public async Task Professional_zero_output_requires_policy_and_invoice_rights_and_preserves_retry_identity()
    {
        await using var h = await Seed();
        var (actors,maker,checker,host) = await ProfessionalBoard(h,"tax");
        await using var lifetime = host;
        var account = new GlAccount { Code="SIM-AR", Name="模拟收入", StandardScheme="SIM", IsActive=true };
        h.Db.GlAccounts.Add(account);
        await h.Db.SaveChangesAsync();
        var id=Guid.NewGuid();
        var draft=new TaxCodeContentV1("有证零率","0.000000","OUTPUT",false,"J","EXEMPT",["AR_OUTPUT"],id,GlBusinessDay,null);
        var root=await GlCreate(maker,"SIM-ZERO",draft,true);
        await GlReject(maker,"/commands",GlInput(await maker.Head(root),"submit",root),
            HttpStatusCode.UnprocessableEntity,"TAX_POLICY_UNPROVEN");
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_gl_v1.tax_policies VALUES({h.Tenant},{actors.Ledger},{id},'OUTPUT',false,'0.000000',
                'J','EXEMPT',ARRAY['AR_OUTPUT'],daterange({GlBusinessDay},null,'[)'),true)
            """);
        foreach (var (code,mismatch) in new[] {
            ("SIM-RATE-MISMATCH",draft with {Rate="0.010000"}),
            ("SIM-PURPOSE-MISMATCH",draft with {AllowedUses=["AR_OUTPUT","SALES_QUOTE"]}) })
        {
            var invalidRoot=await GlCreate(maker,code,mismatch,true);
            await GlReject(maker,"/commands",GlInput(await maker.Head(invalidRoot),"submit",invalidRoot),
                HttpStatusCode.UnprocessableEntity,"TAX_POLICY_UNPROVEN");
        }
        await GlStep(maker,root,"submit");
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE cp6_fin_gl_v1.tax_policies SET enabled=false WHERE id={id}");
        await GlReject(checker,"/commands",GlInput(await checker.Head(root),"approve",root),
            HttpStatusCode.UnprocessableEntity,"TAX_POLICY_UNPROVEN");
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE cp6_fin_gl_v1.tax_policies SET enabled=true WHERE id={id}");
        await GlStep(checker,root,"approve");
        var approved=await checker.Head(root);
        var preview=await GlPreview(checker,root,approved);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE cp6_fin_gl_v1.tax_policies SET enabled=false WHERE id={id}");
        await GlReject(checker,"/commands",GlInput(approved,"publish",root,previewId:preview.GetProperty("previewId").GetGuid()),
            HttpStatusCode.UnprocessableEntity,"TAX_POLICY_UNPROVEN");
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE cp6_fin_gl_v1.tax_policies SET enabled=true WHERE id={id}");
        approved=await checker.Head(root);
        preview=await GlPreview(checker,root,approved);
        await checker.Write("/commands",GlInput(approved,"publish",root,previewId:preview.GetProperty("previewId").GetGuid()));
        var head=await maker.Head(root);
        var line=new InvoiceTaxLineV1(root,head.GetProperty("version").GetProperty("id").GetGuid(),"J","EXEMPT",1.25m,account.Id);
        var cmd=new TaxInvoiceCommandV1(Guid.NewGuid(),head.GetProperty("scopeRevision").GetInt64(),"SIM-BP",null,
            GlBusinessDay,GlBusinessDay,"CNY",1m,[line]);
        await GrantLegacyAuthorityAction(h,"fin-ap-invoice","add");
        await GlReject(maker,"api/fin/ap/invoice/professional-drafts",cmd with {OperationRef=Guid.NewGuid(),SupplierInvoiceNo="SIM-WRONG-DIRECTION"},
            HttpStatusCode.UnprocessableEntity,"TAX_USE_DENIED");
        const string path="api/fin/ar/invoice/professional-drafts";
        await GlReject(maker,path,cmd,HttpStatusCode.Forbidden,"INVOICE_FORBIDDEN");
        await GrantLegacyAuthorityAction(h,"fin-ar-invoice","add");
        await GrantLegacyAuthorityAction(h,"fin-ar-invoice","tax-history");
        foreach (var (bad,reason,status) in new[] {
            (line with {RootId=Guid.NewGuid()},"MASTER_NOT_CONFIGURED_NO_ZERO_FALLBACK",HttpStatusCode.UnprocessableEntity),
            (line with {JurisdictionKey="OTHER"},"TAX_USE_DENIED",HttpStatusCode.UnprocessableEntity),
            (line with {ExpectedVersionId=Guid.NewGuid()},"STALE",HttpStatusCode.PreconditionFailed) })
            await GlReject(maker,path,cmd with {Lines=[bad]},status,reason);
        // 在冻结写入后、事务提交时中止。相同键三次均回滚，不留下孤票、冻结或原回执。
        await h.Db.Database.ExecuteSqlRawAsync("""
            CREATE SEQUENCE public.sim_failed_freeze;
            CREATE FUNCTION public.sim_freeze_abort() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN PERFORM nextval('public.sim_failed_freeze'); RAISE EXCEPTION '模拟提交冲突' USING ERRCODE='40001'; END $$;
            CREATE CONSTRAINT TRIGGER sim_abort AFTER INSERT ON cp6_fin_gl_v1.invoice_tax_freezes
              DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION public.sim_freeze_abort()
            """);
        await GlReject(maker,path,cmd,HttpStatusCode.ServiceUnavailable,"TECHNICAL_RETRY");
        Assert.Equal(3L,await h.Db.Database.SqlQueryRaw<long>("SELECT last_value AS \"Value\" FROM public.sim_failed_freeze").SingleAsync());
        Assert.False(await h.Db.ArInvoices.AnyAsync(row=>row.CustomerId=="SIM-BP"));
        Assert.Equal("NOT_OBSERVED",(await maker.Read(path+"/commands/"+cmd.OperationRef)).GetProperty("kind").GetString());
        await h.Db.Database.ExecuteSqlRawAsync("DROP TRIGGER sim_abort ON cp6_fin_gl_v1.invoice_tax_freezes");
        var receipt=await maker.Write(path,cmd);
        Assert.Equal("0.00",receipt.GetProperty("lines")[0].GetProperty("actualTax").GetString());
        Assert.Equal("1.25",receipt.GetProperty("grossAmount").GetString());
        Assert.Equal("0.000000",receipt.GetProperty("lines")[0].GetProperty("rate").GetString());
        await GlReject(maker,path,cmd with {FxRate=2m},HttpStatusCode.Conflict,"OPERATION_INPUT_CONFLICT");
        await GlStep(maker,root,"suspend");
        var fresh=(await maker.Head(root)).GetProperty("scopeRevision").GetInt64();
        await GlReject(maker,path,cmd with {OperationRef=Guid.NewGuid(),ExpectedScopeRevision=fresh},
            HttpStatusCode.UnprocessableEntity,"TAX_USE_DENIED");
        Assert.Equal(receipt.GetRawText(),(await maker.Read(path+"/commands/"+cmd.OperationRef)).GetRawText());
        h.Db.Sys_RoleFieldPerms.Add(new() {RoleId=72,ResourceKey="fin-ar-invoice",FieldName="TaxAmount",Access=3});
        await h.Db.SaveChangesAsync();
        using var withheld=await maker.Send(HttpMethod.Get,path+"/commands/"+cmd.OperationRef);
        Assert.Equal("INVOICE_FIELDS_WITHHELD",(await GlJson(withheld,HttpStatusCode.Forbidden)).GetProperty("message").GetString());
        await DeviceEvidence("wp11-02-ar.json",new {receipt,failedCommitAttempts=3,withheld.StatusCode});
    }

    [CurrentPermissionPostgresFact]
    public async Task Professional_legacy_tax_retries_aborted_body_and_commit_without_partial_writes()
    {
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var h = await SeedForDatabase(database);
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, GlHostSettings());
        var caller = new GlClient(host, await Login(host,h));
        const string path = "api/fin/ap/master/tax-code";
        var body = new { Code="SIM-TX-BODY", Name="执行期冲突", Rate=0.110000m, Direction=TaxDirection.Input };
        var commit = new { Code="SIM-TX-COMMIT", Name="提交期冲突", Rate=0.120000m, Direction=TaxDirection.Input };
        using (var denied = await caller.Send(HttpMethod.Post,path,body))
            Assert.Equal(HttpStatusCode.Forbidden,denied.StatusCode);
        await GrantLegacyAuthorityAction(h,"fin-ap-payment","tax");
        await h.Db.Database.ExecuteSqlRawAsync("""
            CREATE SEQUENCE public.sim_tax_body;
            CREATE SEQUENCE public.sim_tax_commit;
            CREATE FUNCTION public.sim_legacy_tax_abort() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
              IF TG_WHEN='BEFORE' THEN
                IF nextval('public.sim_tax_body') > 1 THEN RETURN NEW; END IF;
              ELSE
                IF nextval('public.sim_tax_commit') > 3 THEN RETURN NEW; END IF;
              END IF;
              RAISE EXCEPTION '模拟财务事务中止' USING ERRCODE='40001';
            END $$;
            CREATE TRIGGER sim_legacy_tax_body BEFORE INSERT ON public."Fin_TaxCode" FOR EACH ROW
              WHEN (NEW."Code"='SIM-TX-BODY') EXECUTE FUNCTION public.sim_legacy_tax_abort();
            CREATE CONSTRAINT TRIGGER sim_legacy_tax_commit AFTER INSERT ON public."Fin_TaxCode"
              DEFERRABLE INITIALLY DEFERRED FOR EACH ROW WHEN (NEW."Code"='SIM-TX-COMMIT') EXECUTE FUNCTION public.sim_legacy_tax_abort();
            """);
        var completed = await caller.Write(path,body);
        var saved = await h.Db.TaxCodes.AsNoTracking().SingleAsync(x=>x.Code==body.Code);
        Assert.Equal(saved.Id,completed.GetProperty("data").GetProperty("id").GetGuid());
        Assert.Equal(body.Rate,saved.Rate);
        Assert.Equal(2L,await h.Db.Database.SqlQueryRaw<long>("SELECT last_value AS \"Value\" FROM public.sim_tax_body").SingleAsync());
        var exhausted = await caller.Write(path,commit,HttpStatusCode.ServiceUnavailable);
        Assert.Equal("TECHNICAL_RETRY",exhausted.GetProperty("message").GetString());
        Assert.Equal(3L,await h.Db.Database.SqlQueryRaw<long>("SELECT last_value AS \"Value\" FROM public.sim_tax_commit").SingleAsync());
        Assert.False(await h.Db.TaxCodes.AnyAsync(x=>x.Code==commit.Code));
        var recovered = await caller.Write(path,commit);
        var after = await h.Db.TaxCodes.AsNoTracking().SingleAsync(x=>x.Code==commit.Code);
        Assert.Equal(after.Id,recovered.GetProperty("data").GetProperty("id").GetGuid());
        Assert.Equal(commit.Rate,after.Rate);
        Assert.Equal(4L,await h.Db.Database.SqlQueryRaw<long>("SELECT last_value AS \"Value\" FROM public.sim_tax_commit").SingleAsync());
        var duplicate = await caller.Write(path,commit,HttpStatusCode.BadRequest);
        Assert.Equal("E-FIN-231",duplicate.GetProperty("message").GetString());
        await DeviceEvidence("wp11-02-legacy-tax-retry.json",new {completed,exhausted,recovered,duplicate,bodyAttempts=2,commitAttempts=4});
    }

    [CurrentPermissionPostgresFact]
    public async Task Professional_legacy_duplicate_tax_rechecks_expiring_actor_before_returning_bad_request()
    {
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var h = await SeedForDatabase(database);
        await GrantLegacyAuthorityAction(h,"fin-ap-payment","tax");
        var settings = GlHostSettings();
        settings["Security__Token__AccessTokenMinutes"] = "1";
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!,settings);
        var cookies = await Login(host,h);
        var caller = new GlClient(host,cookies);
        const string path = "api/fin/ap/master/tax-code";
        var body = new { Code="SIM-TX-EXP", Name="模拟重复税码", Rate=0.100000m, Direction=TaxDirection.Input };
        await caller.Write(path,body);
        var duplicate = await caller.Write(path,body,HttpStatusCode.BadRequest);
        Assert.Equal("E-FIN-231",duplicate.GetProperty("message").GetString());

        // 用真实会话的签发时限，使重复检查先进入业务，再于最后一次主体复核前到期。
        var expiry = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().ReadJwtToken(cookies["cp6_at"]).ValidTo;
        var untilRequest = expiry - DateTime.UtcNow - TimeSpan.FromSeconds(8);
        Assert.InRange(untilRequest.TotalSeconds,0,60);
        await Task.Delay(untilRequest);
        await using var blocker = new NpgsqlConnection(h.Db.Database.GetConnectionString());
        await using var observer = new NpgsqlConnection(h.Db.Database.GetConnectionString());
        await blocker.OpenAsync();
        await observer.OpenAsync();
        await using var hold = await blocker.BeginTransactionAsync();
        await using var table = new NpgsqlCommand("""LOCK TABLE public."Fin_TaxCode" IN ACCESS EXCLUSIVE MODE""",blocker,hold);
        await table.ExecuteNonQueryAsync();
        var request = caller.Send(HttpMethod.Post,path,body);
        var wait = await WaitForFence(observer,blocker.ProcessID,"%Fin_TaxCode%",null,request);
        Assert.True(DateTime.UtcNow < expiry);
        await Task.Delay(expiry - DateTime.UtcNow + TimeSpan.FromMilliseconds(100));
        await hold.RollbackAsync();
        using var response = await request;
        var result = await GlJson(response,HttpStatusCode.Unauthorized);
        Assert.Equal("REAUTH_REQUIRED",result.GetProperty("message").GetString());
        Assert.Equal(1,await h.Db.TaxCodes.CountAsync(x=>x.Code==body.Code));
        await DeviceEvidence("wp11-02-expired-tax-rejection.json",new { expiry,wait,http=(int)response.StatusCode,priorRejection="E-FIN-231",saved=1 });
    }

    [CurrentPermissionPostgresFact]
    public async Task Professional_out_of_scope_rate_review_preserves_existing_decision_response_on_commit_abort()
    {
        var name = await server.CreateIsolatedDatabaseAsync();
        await using var h = await SeedForDatabase(name);
        var actors = await SeedGlBoard(h, "rate-protocol");
        await GrantLegacyAuthorityAction(h, "fin-cost", "qualification-admin");
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, GlHostSettings());
        var login = await Login(host,h);
        var client = new GlClient(host,login);
        await client.AuthenticateBook();

        await h.Db.Database.ExecuteSqlRawAsync("""
            CREATE SEQUENCE public.sim_rate_attempt;
            CREATE FUNCTION public.sim_abort_first_rate() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
              IF nextval('public.sim_rate_attempt')=1 THEN
                RAISE EXCEPTION '模拟费率资格首次提交中止' USING ERRCODE='40001';
              END IF;
              RETURN NEW;
            END $$;
            CREATE CONSTRAINT TRIGGER sim_rate AFTER INSERT ON cp6_fin_mfg_v1.qualification_decisions
              DEFERRABLE INITIALLY DEFERRED FOR EACH ROW WHEN (NEW.action='rate-review')
              EXECUTE FUNCTION public.sim_abort_first_rate()
            """);
        var op = Guid.NewGuid();
        var data = new ManufacturingQualificationCommandV1(op,actors.Checker,"rate-review",true,null,
            DateTimeOffset.UtcNow.AddHours(1),"模拟凭据","核对既有费率复核资格协议");
        using var request=OperationsRequest(login,HttpMethod.Post,"/api/fin/cost/owner-v1/qualifications",data);
        request.Headers.Add("X-Finance-Context",client.Context.ToString("D"));
        using var response=await host.Send(request);
        var body=await response.Content.ReadAsStringAsync();
        var attempts=await h.Db.Database.SqlQueryRaw<long>("SELECT last_value AS \"Value\" FROM public.sim_rate_attempt").SingleAsync();
        var saved=await h.Db.Database.SqlQuery<int>($"""SELECT count(*)::int AS "Value" FROM cp6_fin_mfg_v1.qualification_decisions WHERE command_id={op}""").SingleAsync();
        await DeviceEvidence("wp11-02-rate-protocol.json",new {http=(int)response.StatusCode,body,attempts,saved});
        Assert.Equal(HttpStatusCode.ServiceUnavailable,response.StatusCode);
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN",JsonDocument.Parse(body).RootElement.GetProperty("message").GetString());
        Assert.Equal(1L,attempts);
        Assert.Equal(0,saved);
    }

    [CurrentPermissionPostgresFact]
    public async Task Professional_legacy_invoice_retry_uses_original_amount_for_nonrecoverable_tax()
    {
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var h = await SeedForDatabase(database);
        var fixture = await SeedAp(h,"invoice-create");
        var tax = await h.Db.TaxCodes.SingleAsync(x=>x.Id==fixture.Tax);
        tax.Recoverable = false;
        tax.Rate = 0.110000m;
        await h.Db.SaveChangesAsync();
        await GrantLegacyAuthorityAction(h,"fin-ap-invoice","add");
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!,GlHostSettings());
        var maker = new GlClient(host,await Login(host,h));
        await h.Db.Database.ExecuteSqlRawAsync("""
            CREATE SEQUENCE public.sim_invoice_commit;
            CREATE FUNCTION public.sim_invoice_abort_once() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
              IF nextval('public.sim_invoice_commit')=1 THEN
                RAISE EXCEPTION '模拟建票提交中止' USING ERRCODE='40001';
              END IF;
              RETURN NEW;
            END $$;
            CREATE CONSTRAINT TRIGGER sim_invoice_commit AFTER INSERT ON public."Fin_ApInvoice"
              DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION public.sim_invoice_abort_once();
            """);
        var draft = ApDraft(fixture);
        var receipt = await maker.Write("api/fin/ap/invoice",draft);
        var invoice = await h.Db.ApInvoices.AsNoTracking().Include(i=>i.Lines).SingleAsync(i=>i.Id==fixture.Invoice);
        Assert.Equal(invoice.Id,receipt.GetProperty("data").GetProperty("id").GetGuid());
        Assert.Equal(2L,await h.Db.Database.SqlQueryRaw<long>("SELECT last_value AS \"Value\" FROM public.sim_invoice_commit").SingleAsync());
        Assert.Equal(1370.36m,Assert.Single(invoice.Lines).Amount);
        Assert.Equal(0m,invoice.TaxAmount);
        Assert.Equal(1370.36m,invoice.GrossAmount);
    }

    [CurrentPermissionPostgresFact]
    public async Task Professional_qualification_checks_source_read_only_login_and_retries_whole_decision()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261129114500_IterationReviewNativeIdentities");
        await using var h = await SeedForDatabase(database);
        var runtime = await ForwardFinanceLogin(h);
        await GrantLegacyAuthorityAction(h,"fin-cost","qualification-admin");
        var (actors,maker,_,host) = await ProfessionalBoard(h,"tax",runtime);
        await using var lifetime = host;
        const string path = "api/fin/cost/owner-v1/qualifications";
        var original = await h.Db.Database.SqlQuery<Guid>($"""
            SELECT qualification_id AS "Value" FROM cp6_fin_mfg_v1.qualifications
            WHERE tenant_id={h.Tenant} AND ledger_id={actors.Ledger} AND subject_id={actors.Checker} AND action='tax-code-review'
            """).SingleAsync();
        var command = new ManufacturingQualificationCommandV1(Guid.NewGuid(),actors.Checker,"tax-code-review",false,
            original,null,"模拟资格原件","撤销独立复核资格");
        await h.Db.Database.ExecuteSqlRawAsync("""
            CREATE SEQUENCE public.sim_qualification_attempt;
            CREATE FUNCTION public.sim_qualification_abort() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
            BEGIN
              IF nextval('public.sim_qualification_attempt') <= 3 THEN
                RAISE EXCEPTION '模拟签发提交中止' USING ERRCODE='40001';
              END IF;
              RETURN NEW;
            END $$;
            CREATE CONSTRAINT TRIGGER sim_qualification AFTER INSERT ON cp6_fin_mfg_v1.qualification_decisions
              DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION public.sim_qualification_abort()
            """);
        await GlReject(maker,path,command,HttpStatusCode.ServiceUnavailable,"TECHNICAL_RETRY");
        Assert.Equal(3L,await h.Db.Database.SqlQueryRaw<long>("SELECT last_value AS \"Value\" FROM public.sim_qualification_attempt").SingleAsync());
        var enabled = h.Db.Database.SqlQuery<bool>($"""SELECT enabled AS "Value" FROM cp6_fin_mfg_v1.qualifications WHERE qualification_id={original}""");
        Assert.True(await enabled.SingleAsync());
        var receipt = await maker.Write(path,command);
        Assert.False(await enabled.SingleAsync());
        Assert.Equal(receipt.GetRawText(),(await maker.Write(path,command)).GetRawText());
        Assert.Equal(4L,await h.Db.Database.SqlQueryRaw<long>("SELECT last_value AS \"Value\" FROM public.sim_qualification_attempt").SingleAsync());
        var center = command with {CommandId=Guid.NewGuid(),Purpose="center-release",Grant=true,ExpectedQualificationId=null,ExpiresAt=DateTimeOffset.UtcNow.AddHours(1)};
        Assert.True((await maker.Write(path,center)).GetProperty("enabled").GetBoolean());
        await DeviceEvidence("wp11-02-qualification-retry.json",new {receipt,abortedAttempts=3,successfulAttempt=4,sourceReadOnly=true});
    }

    [CurrentPermissionPostgresFact]
    public async Task Professional_legacy_budget_import_rejects_inactive_code_without_changing_an_existing_bucket()
    {
        await using var h=await Seed();
        var f=await SeedBudget(h,"line-import");
        await h.Db.CostCenters.Where(row=>row.Id==f.Center).ExecuteUpdateAsync(set=>set.SetProperty(row=>row.IsActive,false));
        var service=new BudgetLineService(h.Db);
        var before=await h.Db.BudgetLines.AsNoTracking().SingleAsync(line=>line.Id==f.Line);
        using var file=new MemoryStream(FixtureWorkbook());
        var preview=await service.PreviewImportAsync(f.Version,file);
        Assert.True(preview.HasFatal);
        file.Position=0;
        var result=await service.ConfirmImportAsync(f.Version,file);
        Assert.Equal("E-A5-IMPORT-001",result.Code);
        var after=Assert.Single(await h.Db.BudgetLines.AsNoTracking().Where(line=>line.VersionId==f.Version).ToListAsync());
        Assert.Equal(before.Id,after.Id);
        Assert.Equal(before.RowVersion,after.RowVersion);
    }

}
