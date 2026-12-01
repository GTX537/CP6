using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Entity.DomainModels.Fin;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private const string BankRoute = "api/fin/bank/owner-v1";

    private static async Task<string> UpgradeBank(Harness h)
    {
        var login = "sim_bank_"+Guid.NewGuid().ToString("N");
        var password = Guid.NewGuid().ToString("N");
        await using var cn = new NpgsqlConnection(h.Db.Database.GetConnectionString());
        await cn.OpenAsync();
        await using var setup = new NpgsqlCommand($"""
            CREATE ROLE {login} LOGIN NOSUPERUSER NOBYPASSRLS PASSWORD '{password}';
            DO $rights$ DECLARE ns text; BEGIN
              FOR ns IN SELECT nspname FROM pg_namespace WHERE nspname='public' OR left(nspname,4)='cp6_' OR nspname='main_bp' LOOP
                EXECUTE format('GRANT USAGE ON SCHEMA %I TO {login}',ns);
                IF ns IN ('cp6_file_content_v1','cp6_bp_finance_ref_v1','cp6_business_partner_identity_v1','main_bp') THEN CONTINUE; END IF;
                EXECUTE format('GRANT SELECT,INSERT,UPDATE,DELETE ON ALL TABLES IN SCHEMA %I TO {login}',ns);
                EXECUTE format('GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA %I TO {login}',ns);
                EXECUTE format('GRANT USAGE ON ALL SEQUENCES IN SCHEMA %I TO {login}',ns);
              END LOOP;
            END $rights$;
            REVOKE INSERT,UPDATE,DELETE ON public."T_WebBusinessPartner",public."M_Base",public."Fin_BankAccount",
              cp6_fin_mfg_v1.ledgers,cp6_fin_mfg_v1.members,cp6_operations_owner_v1.department_mappings FROM {login};
            GRANT SELECT ON main_bp.scopes,main_bp.bases,main_bp.base_grants,main_bp.heads,main_bp.profile_revisions,
              main_bp.relations,main_bp.use_writer_scopes,cp6_business_partner_identity_v1.heads,cp6_business_partner_identity_v1.versions,cp6_bp_finance_ref_v1.links,
              cp6_file_content_v1.contents,cp6_file_content_v1.heads,cp6_file_content_v1.events,
              cp6_file_content_v1.dispositions,cp6_file_content_v1.disposition_completions TO {login};

            REVOKE INSERT,UPDATE,DELETE ON cp6_fin_mfg_v1.qualifications,cp6_fin_mfg_v1.qualification_decisions FROM {login};
            CREATE ROLE {login}_bp LOGIN NOSUPERUSER NOBYPASSRLS PASSWORD '{password}';
            -- BP 副本复用正式登录签发的会话。只给基线查询、IAM 共享锁和 BP 拥有的写入。
            DO $bp$ DECLARE ns text; BEGIN
              FOR ns IN SELECT nspname FROM pg_namespace WHERE nspname='public' OR left(nspname,4)='cp6_' OR nspname='main_bp' LOOP
                IF ns='cp6_bp_finance_ref_v1' THEN CONTINUE; END IF;
                EXECUTE format('GRANT USAGE ON SCHEMA %I TO {login}_bp',ns);
                EXECUTE format('GRANT SELECT ON ALL TABLES IN SCHEMA %I TO {login}_bp',ns);
              END LOOP;
            END $bp$;
            GRANT UPDATE (revision) ON cp6_platform_admin_guard_v1.root TO {login}_bp;
            GRANT EXECUTE ON FUNCTION cp6_authentication_v1.acquire(),cp6_platform_admin_guard_v1.acquire() TO {login}_bp;
            GRANT INSERT ON public."Sys_OperLogs" TO {login}_bp;
            -- 主线普通 BP 资料改名与字段审计在同一事务中写入。
            GRANT INSERT ON public."Sys_FieldAuditLogs" TO {login}_bp;
            DO $audit$ DECLARE seq text=pg_get_serial_sequence('public."Sys_OperLogs"','Id'); BEGIN
              IF seq IS NOT NULL THEN EXECUTE format('GRANT USAGE ON SEQUENCE %s TO {login}_bp',seq); END IF;
            END $audit$;
            CREATE ROLE {login}_qual LOGIN NOSUPERUSER NOBYPASSRLS PASSWORD '{password}';
            GRANT {login} TO {login}_qual;
            GRANT INSERT,UPDATE ON cp6_fin_mfg_v1.qualifications TO {login}_qual;
            GRANT INSERT ON cp6_fin_mfg_v1.qualification_decisions TO {login}_qual;
            GRANT INSERT ON main_bp.previews,main_bp.normalized_identity,main_bp.audit,
              main_bp.commands,cp6_business_partner_identity_v1.heads,cp6_business_partner_identity_v1.versions TO {login}_bp;
            GRANT UPDATE ON main_bp.normalized_identity TO {login}_bp;
            GRANT UPDATE (revision) ON cp6_business_partner_identity_v1.heads TO {login}_bp;
            GRANT INSERT (tenant_id,legal_entity_key,bp_id,revision,row_version,content_hash,protected_body,recorded_at)
              ON main_bp.profile_revisions TO {login}_bp;
            GRANT UPDATE (revision,registration) ON main_bp.heads TO {login}_bp;
            GRANT UPDATE (revision) ON main_bp.scopes TO {login}_bp;
            GRANT UPDATE (base_cd) ON main_bp.bases,main_bp.base_grants TO {login}_bp;
            GRANT UPDATE (code) ON main_bp.option_values TO {login}_bp;
            GRANT UPDATE (used_command) ON main_bp.previews TO {login}_bp;
            GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA main_bp,cp6_business_partner_identity_v1 TO {login}_bp;
            -- 正式 BP 写者在 Scope X 后取伙伴整表 SHARE ROW EXCLUSIVE。
            GRANT UPDATE ON public."T_WebBusinessPartner" TO {login}_bp;
            -- 主线行版本触发器在更新伙伴时调用该序列的 nextval。
            GRANT USAGE ON SEQUENCE cp6_storage_core.rowversion_v1 TO {login}_bp;
            GRANT UPDATE ("BaseCd") ON public."M_Base" TO {login}_bp;
            """,cn);
        await setup.ExecuteNonQueryAsync();
        await h.Db.GetService<IMigrator>().MigrateAsync("20261130103000_SupplierBeneficiaryBank");
        await using var check = new NpgsqlCommand("""
            SELECT NOT EXISTS(SELECT FROM pg_roles WHERE rolname=@login || '_bp' AND (rolsuper OR rolbypassrls))
              AND NOT has_column_privilege(@login,'cp6_bp_finance_ref_v1.links','bp_revision','INSERT')
              AND has_column_privilege(@login || '_bp','cp6_bp_finance_ref_v1.links','bp_revision','INSERT')
              AND has_column_privilege(@login || '_bp','cp6_bp_finance_ref_v1.guards','revision','UPDATE')
              AND NOT has_column_privilege(@login || '_bp','cp6_bp_finance_ref_v1.guards','ledger_id','UPDATE')
              AND NOT has_any_column_privilege(@login || '_bp','cp6_bp_finance_ref_v1.links','UPDATE')
              AND NOT has_table_privilege(@login || '_bp','cp6_bp_finance_ref_v1.links','DELETE,TRUNCATE')
              AND NOT has_any_column_privilege(@login || '_bp','public."Sys_Users"','INSERT,UPDATE')
              AND NOT has_table_privilege(@login || '_bp','public."Sys_FieldAuditLogs"','UPDATE,DELETE,TRUNCATE')
              AND NOT has_table_privilege(@login || '_bp','cp6_fin_gl_v1.bank_secrets','INSERT,UPDATE,DELETE')
              AND NOT EXISTS(SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                WHERE c.oid IN ('cp6_bp_finance_ref_v1.guards'::regclass,'cp6_bp_finance_ref_v1.links'::regclass) AND a.grantee=0)
              AND NOT has_table_privilege(@login,'cp6_fin_mfg_v1.qualifications','INSERT,UPDATE,DELETE')
              AND NOT has_table_privilege(@login || '_bp','cp6_bp_finance_ref_v1.links','INSERT')
              AND has_function_privilege(@login,'main_bp.lock_use_scope(uuid,text,boolean)','EXECUTE')
              AND has_function_privilege(@login,'main_bp.use_scope_held(uuid,text,boolean)','EXECUTE')
              AND has_function_privilege(@login,'main_bp.use_scope_key(uuid,text)','EXECUTE')
              AND has_function_privilege(@login,'cp6_fin_gl_v1.lock_bank_file(uuid,uuid)','EXECUTE')
              AND has_table_privilege(@login,'cp6_fin_gl_v1.bank_proofs','INSERT')
              AND NOT has_table_privilege(@login,'cp6_fin_gl_v1.bank_proofs','UPDATE,DELETE,TRUNCATE')
              AND NOT has_table_privilege(@login,'cp6_fin_gl_v1.bank_formats','INSERT,UPDATE,DELETE')
              AND NOT has_table_privilege(@login,'cp6_file_content_v1.events','INSERT,UPDATE,DELETE')
              AND NOT has_table_privilege(@login,'main_bp.heads','INSERT,UPDATE,DELETE')
              AND NOT EXISTS(SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                WHERE c.relnamespace='cp6_fin_gl_v1'::regnamespace AND c.relname LIKE 'bank_%' AND a.grantee=0)
            """,cn);
        check.Parameters.AddWithValue("login",login);
        Assert.Equal(true,await check.ExecuteScalarAsync());
        return new NpgsqlConnectionStringBuilder(cn.ConnectionString){Username=login,Password=password}.ConnectionString;
    }

    private static async Task CheckBindingRetry(Harness h, AuthenticationApiProcess writer, Dictionary<string,string> editor,
        WorkspaceResponse preview,string login,Guid supplier,Guid ledger,Guid context)
    {
        var key=Guid.NewGuid();
        var reference=preview.Body.GetProperty("reference");
        var previewId=reference.GetProperty("previewId").GetGuid();
        Task<WorkspaceResponse> Confirm(int status) => WorkspaceCall(writer,editor,"/profile-apply",HttpMethod.Post,
            new { preview=reference },preview.ETag,key,status,financeContext:context);
        Task<long> Guard() => h.Db.Database.SqlQuery<long>($"""
            SELECT COALESCE((SELECT revision FROM cp6_bp_finance_ref_v1.guards WHERE tenant_id={h.Tenant} AND ledger_id={ledger}),0) AS "Value"
            """).SingleAsync();
        Task<bool> Matches(int added) => h.Db.Database.SqlQuery<bool>($"""
            SELECT (SELECT revision FROM main_bp.heads WHERE tenant_id={h.Tenant} AND bp_id={supplier})=1+{added}
              AND (SELECT count(*) FROM cp6_bp_finance_ref_v1.links WHERE tenant_id={h.Tenant} AND partner_id={supplier})={added}
              AND (SELECT count(*) FROM main_bp.commands WHERE tenant_id={h.Tenant} AND command_id={key})={added}
              AND (SELECT used_command IS NOT DISTINCT FROM CASE WHEN {added}=1 THEN {key} ELSE NULL END
                FROM main_bp.previews WHERE tenant_id={h.Tenant} AND preview_id={previewId}) AS "Value"
            """).SingleAsync();
        await h.Db.Database.ExecuteSqlRawAsync("""
            CREATE SEQUENCE public.sim_binding_attempt;
            CREATE FUNCTION public.sim_binding_abort() RETURNS trigger LANGUAGE plpgsql AS $$
              BEGIN IF nextval('public.sim_binding_attempt')<=4 THEN
                RAISE EXCEPTION '模拟绑定提交序列化中止' USING ERRCODE='40001'; END IF; RETURN NEW; END $$;
            CREATE CONSTRAINT TRIGGER sim_binding_abort AFTER INSERT ON cp6_bp_finance_ref_v1.links
              DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION public.sim_binding_abort()
            """);
        await h.Db.Database.ExecuteSqlRawAsync("GRANT USAGE ON SEQUENCE public.sim_binding_attempt TO "+new NpgsqlCommandBuilder().QuoteIdentifier(login));
        var plain=await WorkspaceCall(writer,editor,"/profile-previews",HttpMethod.Post,new {
            bpId=supplier,expectedRevision="1",changes=new[]{new {field="bpName",value="模拟仅改名称"}},
            relationChanges=Array.Empty<object>(),financeLinkChanges=Array.Empty<object>(),reason="普通 BP 对照"});
        Assert.True(plain.Body.GetProperty("canApply").GetBoolean());
        await h.Db.Database.ExecuteSqlRawAsync("""
            CREATE SEQUENCE public.sim_plain_attempt;
            CREATE FUNCTION public.sim_plain_abort() RETURNS trigger LANGUAGE plpgsql AS $$
              BEGIN PERFORM nextval('public.sim_plain_attempt'); RAISE EXCEPTION '模拟普通资料已知中止' USING ERRCODE='40001'; END $$;
            CREATE CONSTRAINT TRIGGER sim_plain_abort AFTER INSERT ON main_bp.commands
              DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION public.sim_plain_abort()
            """);
        await h.Db.Database.ExecuteSqlRawAsync("GRANT USAGE ON SEQUENCE public.sim_plain_attempt TO "+new NpgsqlCommandBuilder().QuoteIdentifier(login));
        var ordinary=await WorkspaceCall(writer,editor,"/profile-apply",HttpMethod.Post,new {preview=plain.Body.GetProperty("reference")},
            plain.ETag,Guid.NewGuid(),503);
        Assert.Contains("OPERATIONS_OUTCOME_UNKNOWN",ordinary.Body.GetRawText());
        Assert.Equal(1,await h.Db.Database.SqlQueryRaw<long>("""SELECT last_value AS "Value" FROM public.sim_plain_attempt""").SingleAsync());
        await h.Db.Database.ExecuteSqlRawAsync("DROP TRIGGER sim_plain_abort ON main_bp.commands");
        var before=await Guard();
        var exhausted=await Confirm(503);
        Assert.Contains("TECHNICAL_RETRY",exhausted.Body.GetRawText());
        Assert.True(await Matches(0));
        Assert.Equal(before,await Guard());
        // 下一次相同请求在语句内中止一次，验证两种已知中止都从同一 BP 事务入口恢复。
        await h.Db.Database.ExecuteSqlRawAsync("""
            DROP TRIGGER sim_binding_abort ON cp6_bp_finance_ref_v1.links;
            CREATE TRIGGER sim_binding_abort BEFORE INSERT ON cp6_bp_finance_ref_v1.links
              FOR EACH ROW EXECUTE FUNCTION public.sim_binding_abort()
            """);
        var success=await Confirm(200);
        var replay=await Confirm(200);
        Assert.True(replay.Body.GetProperty("replayed").GetBoolean());
        Assert.Equal(success.Body.GetProperty("receipt").GetRawText(),replay.Body.GetProperty("receipt").GetRawText());
        Assert.True(await Matches(1));
        Assert.Equal(before+1,await Guard());
        Assert.Equal(5,await h.Db.Database.SqlQueryRaw<long>("""SELECT last_value AS "Value" FROM public.sim_binding_attempt""").SingleAsync());
    }

    private static object BankDraft(Guid supplier,Guid payee,string? account,Guid? verification=null,DateOnly? from=null,DateOnly? until=null)
        => new { name="=模拟供应商",supplierBpId=supplier,beneficiaryBpId=payee,purpose="SUPPLIER_PAYMENT",currency="CNY",
            country="CN",identifierType="LOCAL",from=from??GlBusinessDay,toExclusive=until,
            secret=new { mode=account==null?"KEEP":"REPLACE",accountNumber=account,holderName=account==null?null:"模拟受益人",routing=(string?)null },
            verificationId=verification };

    private static async Task<Guid> VerifyBank(GlClient checker,Guid root,BankFileEvidenceV1 file)
    {
        var command=JsonSerializer.SerializeToNode(GlInput(await checker.Head(root),"verify",root))!.AsObject();
        command["evidence"]=JsonSerializer.SerializeToNode(file,new JsonSerializerOptions(JsonSerializerDefaults.Web));
        return (await checker.Write("/commands",command)).GetProperty("bankVerificationId").GetGuid();
    }

    private static async Task CheckBankFormats(Harness h,Guid ledger,GlClient maker,GlClient reviewer,BankFileEvidenceV1 file,
        Guid supplier,Guid payee)
    {
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_gl_v1.bank_formats VALUES
              ({h.Tenant},{ledger},'DE','IBAN',1,true,22,'0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ'),
              ({h.Tenant},{ledger},'CN','BIC',1,true,10,'0123456789')
            """);
        var bban=string.Concat(Enumerable.Range(0,18).Select(_=>RandomNumberGenerator.GetInt32(10).ToString()));
        var check=98-(int)(System.Numerics.BigInteger.Parse(bban+"131400",System.Globalization.CultureInfo.InvariantCulture)%97);
        var iban="DE"+check.ToString("00",System.Globalization.CultureInfo.InvariantCulture)+bban;
        var invalid="DE"+(check==98?"97":"98")+bban;
        (string Type,string Country,string Account,string? Routing,bool Valid)[] formats=[("IBAN","DE",iban,null,true),
            ("IBAN","DE",invalid,(string?)null,false),("BIC","CN",SimulatedAccount(),"SIMUCN2X",true),
            ("BIC","CN",SimulatedAccount(),"SIMUDE2X",false)];
        foreach (var sample in formats)
        {
            var body=JsonSerializer.SerializeToNode(BankDraft(supplier,payee,sample.Account,from:GlBusinessDay.AddDays(1)))!.AsObject();
            body["country"]=sample.Country; body["identifierType"]=sample.Type; body["secret"]!["routing"]=sample.Routing;
            var root=await GlCreate(maker,"SIM-"+sample.Type+(sample.Valid?"-OK":"-BAD"),body,false);
            var verify=JsonSerializer.SerializeToNode(GlInput(await reviewer.Head(root),"verify",root))!.AsObject();
            verify["evidence"]=JsonSerializer.SerializeToNode(file,BpFinanceJson);
            if (sample.Valid) Assert.NotEqual(Guid.Empty,(await reviewer.Write("/commands",verify)).GetProperty("bankVerificationId").GetGuid());
            else await GlReject(reviewer,"/commands",verify,HttpStatusCode.UnprocessableEntity,"BANK_FORMAT_INVALID");
        }
    }

    private static string SimulatedAccount() => "00"+RandomNumberGenerator.GetInt32(10000000,99999999);
    private static void Masked(JsonElement result,string original)
        => Assert.False(result.GetRawText().Contains(original,StringComparison.Ordinal),"公开响应包含测试秘密");

    [CurrentPermissionPostgresFact]
    public async Task Supplier_bank_forward_minimum_login_proof_successor_revocation_exports_originals_and_known_abort()
    {
        var database=await server.CreateIsolatedDatabaseAsync("20261130060000_EngineeringDeviationPolicy");
        await using var h=await SeedForDatabase(database);
        var own=new BankAccount {Code="SIM-OWN",Name="模拟本方账户",GlAccountId=Guid.NewGuid(),CurrencyCd="CNY"};
        h.Db.BankAccounts.Add(own);
        await h.Db.SaveChangesAsync();
        var bytes=Encoding.UTF8.GetBytes("SIMULATED 独立审核的受益人证明");
        var upload=await ContentInput(h,bytes);
        var files=ContentOwner(h,new ContentStore(),new ContentInspector());
        await files.UploadAsync(upload,new MemoryStream(bytes));
        var file=new BankFileEvidenceV1(upload.FileId,1,upload.Digest);
        var runtime=await UpgradeBank(h);
        await GrantLegacyAuthorityAction(h,"fin-cost","qualification-admin");
        Assert.Equal(own.GlAccountId,(await h.Db.BankAccounts.AsNoTracking().SingleAsync(b=>b.Id==own.Id)).GlAccountId);
        var downloaded = await files.DownloadAsync(upload.FileId,"1",upload.Digest);
        Assert.True(bytes.SequenceEqual(downloaded.Bytes));
        await ProvisionWorkspace(h,primaryLegal:"SIM-LEGAL");
        await GrantPartnerActions(h,"finance-reference-read");
        var actors=await SeedGlBoard(h,"bank","supplier-bank");
        foreach(var action in GlActions.Where(x=>x!="import").Concat(["secret-write","reveal","export","verify","revoke-verification"]))
            await GrantLegacyAuthorityAction(h,"fin-account","bank-"+action);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_gl_v1.bank_formats VALUES({h.Tenant},{actors.Ledger},'CN','LOCAL',1,true,10,'0123456789')
            """);
        foreach(var field in new[] {"purchaseFractionDiv","purchaseTaxFractionDiv","supplyConsignDiv","purchaseLotSplitDiv"})
        {
            var digest=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(field))).ToLowerInvariant();
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO main_bp.option_values VALUES({h.Tenant},'SIM-LEGAL',{field},'1','模拟采购值',
                  {BusinessPartnerWorkspaceV1.DirectoryOwner},{field},'1',{digest},true)
                """);
        }
        Guid supplier,payee;
        await using (var provision=await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!,GlHostSettings()))
        {
            var cookies=await Login(provision,h);
            var options=await WorkspaceCall(provision,cookies,"/options?legalEntityKey=SIM-LEGAL");
            async Task<Guid> Partner(string code,string[] roles,string[] self)
            {
                var draft=WorkspaceInput(options,code,code,registration:"REGISTERED",complete:true,legal:"SIM-LEGAL",
                    useRoles:roles,useSelf:self,overrides:new() {
                        ["supplierPattern"]="5",["deliveryConfirmFlg"]=true,["purchaseFractionDiv"]="1",
                        ["purchaseTaxFractionDiv"]="1",["supplyConsignDiv"]="1",["purchaseLotSplitDiv"]="1",
                        ["paymentScheduleDeptCd"]="DEP",["paymentClosingDay1"]=99 });
                var preview=await WorkspacePreview(provision,cookies,draft);
                Assert.True(preview.Body.GetProperty("canApply").GetBoolean(),preview.Body.GetRawText());
                return PartnerId(await ApplyWorkspace(provision,cookies,preview,Guid.NewGuid()));
            }
            supplier=await Partner("SIM-BANK-S",["Supplier","AccountsPayable","PaymentSchedule","Payment"],["SUPPLIER_AP","AP_SCHEDULE","SCHEDULE_PAYEE"]);
            payee=await Partner("SIM-BANK-P",["Payment"],[]);
        }
        await EnablePartnerUse(h.Db,h.Tenant,"SIM-LEGAL");
        var checkerPassword=Guid.NewGuid().ToString("N")+"aA1!";
        var checkerHash=new CP6.Core.Services.Sys.BCryptPasswordHasher(4).Hash(checkerPassword);
        await h.Db.Sys_Users.Where(user=>user.Id==actors.Checker).ExecuteUpdateAsync(s=>s.SetProperty(user=>user.Password,checkerHash));
        var replicaSettings=GlHostSettings();
        replicaSettings["JWT__Secret"]=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        await using var host=await AuthenticationApiProcess.Start(runtime,replicaSettings);
        var cookiesMaker=await Login(host,h);
        var maker=new GlClient(host,cookiesMaker,BankRoute);
        var reviewer=new GlClient(host,await Login(host,"gl-checker-bank",checkerPassword,h.Tenant.ToString("N")),BankRoute);
        await maker.AuthenticateBook();
        await reviewer.AuthenticateBook();
        Assert.True((await maker.Read("/partners")).GetProperty("partners").GetArrayLength()>=2);
        using(var wrong=await maker.Send(HttpMethod.Get,$"/roots/{own.Id}/workflow"))
            Assert.Equal("NOT_THIS_KIND",(await GlJson(wrong,HttpStatusCode.UnprocessableEntity)).GetProperty("message").GetString());
        var number=SimulatedAccount();
        var op=Guid.NewGuid();
        var draftBody=BankDraft(supplier,supplier,number);
        var command=GlInput(await maker.Read("/roots"),"create",code:"SIM-BANK",content:draftBody,activate:true,operation:op);
        var mixed=JsonSerializer.SerializeToNode(command)!.AsObject();
        mixed["content"]!["glAccountId"]=own.GlAccountId;
        using(var bad=await maker.Send(HttpMethod.Post,"/commands",mixed))
        {
            var error=await GlJson(bad,HttpStatusCode.BadRequest);
            Assert.Equal("UNKNOWN_FIELD",error.GetProperty("message").GetString());
            Masked(error,number);
        }
        foreach (var key in new[]{"tenantId","creator","id","approvalState"})
        {
            var injected=JsonSerializer.SerializeToNode(command)!.AsObject();
            injected[key]="SIMULATED";
            await GlReject(maker,"/commands",injected,HttpStatusCode.BadRequest,"UNKNOWN_FIELD");
        }
        await h.Db.Database.ExecuteSqlRawAsync("""
            CREATE SEQUENCE public.sim_bank_attempt;
            CREATE FUNCTION public.sim_bank_abort() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN IF nextval('public.sim_bank_attempt')=1 THEN RAISE EXCEPTION '模拟已知中止' USING ERRCODE='40001'; END IF; RETURN NEW; END $$;
            CREATE CONSTRAINT TRIGGER sim_bank_abort AFTER INSERT ON cp6_fin_gl_v1.bank_secrets DEFERRABLE INITIALLY DEFERRED
              FOR EACH ROW EXECUTE FUNCTION public.sim_bank_abort()
            """);
        // 注入器仅需这一个测试计数器的 nextval。来源表继续使用前滚时的只读 ACL。
        var login=new NpgsqlCommandBuilder().QuoteIdentifier(new NpgsqlConnectionStringBuilder(runtime).Username!);
        await h.Db.Database.ExecuteSqlRawAsync("GRANT USAGE ON SEQUENCE public.sim_bank_attempt TO "+login);
        var sealedCommand=await maker.Write("/commands/seal",command);
        Masked(sealedCommand,number);
        Assert.Equal(op,sealedCommand.GetProperty("operationRef").GetGuid());
        await GlReject(reviewer,"/commands/sealed",sealedCommand,HttpStatusCode.BadRequest,"BANK_COMMAND_INVALID");
        var created=await maker.Write("/commands/sealed",sealedCommand);
        var root=created.GetProperty("rootId").GetGuid();
        Masked(created,number);
        var qualificationConnection = new NpgsqlConnectionStringBuilder(runtime);
        qualificationConnection.Username += "_qual";
        await using (var qualHost = await AuthenticationApiProcess.Start(qualificationConnection.ConnectionString,GlHostSettings()))
        {
            var administrator = new GlClient(qualHost, await Login(qualHost,h), BankRoute);
            await administrator.AuthenticateBook();
            const string route = "api/fin/cost/owner-v1/qualifications";
            foreach (var purpose in new[]{"supplier-bank-review","supplier-bank-release"})
            {
                var original=await h.Db.Database.SqlQuery<Guid>($"""
                    SELECT qualification_id AS "Value" FROM cp6_fin_mfg_v1.qualifications
                    WHERE tenant_id={h.Tenant} AND ledger_id={actors.Ledger} AND subject_id={actors.Checker} AND action={purpose}
                    """).SingleAsync();
                var qualRevoke=new ManufacturingQualificationCommandV1(Guid.NewGuid(),actors.Checker,purpose,false,original,null,
                    "模拟资格依据","前滚后撤销");
                await administrator.Write(route,qualRevoke);
                if (purpose=="supplier-bank-review")
                {
                    var actions=(await reviewer.Head(root)).GetProperty("allowedActions").EnumerateArray();
                    Assert.DoesNotContain(actions,x=>x.GetString()=="verify");
                    var denied=JsonSerializer.SerializeToNode(GlInput(await reviewer.Head(root),"verify",root))!.AsObject();
                    denied["evidence"]=JsonSerializer.SerializeToNode(file,BpFinanceJson);
                    await GlReject(reviewer,"/commands/seal",denied,HttpStatusCode.Forbidden,"BANK_ACTION_UNAVAILABLE");
                    await GlReject(reviewer,"/commands",denied,HttpStatusCode.Forbidden,"PROFESSIONAL_QUALIFICATION_REQUIRED");
                }
                await administrator.Write(route,new ManufacturingQualificationCommandV1(Guid.NewGuid(),actors.Checker,purpose,
                    true,original,DateTimeOffset.UtcNow.AddHours(1),"模拟资格依据","前滚后重授"));
            }
        }

        Assert.Equal(2,await h.Db.Database.SqlQueryRaw<long>("""SELECT last_value AS "Value" FROM public.sim_bank_attempt""").SingleAsync());
        Assert.Equal(1,await h.Db.Database.SqlQuery<long>($"""SELECT count(*) AS "Value" FROM cp6_fin_gl_v1.bank_secrets WHERE tenant_id={h.Tenant}""").SingleAsync());
        var originalCipher=await h.Db.Database.SqlQuery<byte[]>($"""
            SELECT sealed_body AS "Value" FROM cp6_fin_gl_v1.bank_secrets WHERE tenant_id={h.Tenant} AND root_id={root}
            """).SingleAsync();
        var unchanged=await maker.Write("/commands",command);
        Assert.Equal(created.GetRawText(),unchanged.GetRawText());
        await GlReject(maker,"/commands",GlInput(await maker.Head(root),"submit",root),HttpStatusCode.UnprocessableEntity,"BANK_VERIFICATION_UNPROVEN");
        Assert.Empty((await maker.Head(root)).GetProperty("verificationChoices").EnumerateArray());
        async Task RejectVerification(GlClient client,BankFileEvidenceV1 evidence,HttpStatusCode status,string message)
        {
            var attempt=JsonSerializer.SerializeToNode(GlInput(await client.Head(root),"verify",root))!.AsObject();
            attempt["evidence"]=JsonSerializer.SerializeToNode(evidence,BpFinanceJson);
            await GlReject(client,"/commands",attempt,status,message);
        }
        await RejectVerification(maker,file,HttpStatusCode.Forbidden,"MAKER_CANNOT_VERIFY");
        await RejectVerification(reviewer,file with {Digest=new string('0',64)},HttpStatusCode.UnprocessableEntity,"BANK_FILE_UNPROVEN");
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_fin_gl_v1.bank_formats SET enabled=false,revision=2 WHERE tenant_id={h.Tenant} AND ledger_id={actors.Ledger}
            """);
        await RejectVerification(reviewer,file,HttpStatusCode.UnprocessableEntity,"BANK_FORMAT_UNPROVEN");
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_fin_gl_v1.bank_formats SET enabled=true,revision=3 WHERE tenant_id={h.Tenant} AND ledger_id={actors.Ledger};
            SELECT main_bp.lock_use_scope({h.Tenant},'SIM-LEGAL',true);
            UPDATE main_bp.scopes SET revision=9007199254740993 WHERE tenant_id={h.Tenant} AND legal_entity_key='SIM-LEGAL'
            """);
        for (var i=0;i<5;i++)
        {
            var superseded=await VerifyBank(reviewer,root,file);
            var voidProof=JsonSerializer.SerializeToNode(GlInput(await reviewer.Head(root),"revoke-verification",root))!.AsObject();
            voidProof["verificationId"]=superseded;
            await reviewer.Write("/commands",voidProof);
        }
        var proof=await VerifyBank(reviewer,root,file);
        await GlStep(maker,root,"revise",BankDraft(supplier,supplier,null,proof),true);
        var hiddenDraftProof=new CP6.Entity.DomainModels.Sys.Sys_RoleFieldPerm {
            RoleId=72,ResourceKey="fin-account",FieldName="BankVerification",Access=3 };
        h.Db.Sys_RoleFieldPerms.Add(hiddenDraftProof);
        await h.Db.SaveChangesAsync();
        var restrictedDraft=(await maker.Head(root)).GetProperty("version").GetProperty("content");
        Assert.Equal(JsonValueKind.Null,restrictedDraft.GetProperty("verified").ValueKind);
        var renamed=JsonSerializer.SerializeToNode(BankDraft(supplier,supplier,null))!.AsObject();
        renamed["name"]="=模拟供应商修订";
        await GlStep(maker,root,"revise",renamed,true);
        h.Db.Sys_RoleFieldPerms.Remove(hiddenDraftProof);
        await h.Db.SaveChangesAsync();
        var preserved=(await maker.Head(root)).GetProperty("version").GetProperty("content");
        Assert.Equal("=模拟供应商修订",preserved.GetProperty("name").GetString());
        Assert.Equal(proof,preserved.GetProperty("verificationId").GetGuid());
        await GlStep(maker,root,"submit");
        var blockedReview=new CP6.Entity.DomainModels.Sys.Sys_RoleFieldPerm {
            RoleId=72,ResourceKey="fin-account",FieldName="BankSecret",Access=3 };
        h.Db.Sys_RoleFieldPerms.Add(blockedReview);
        await h.Db.SaveChangesAsync();
        await GlReject(reviewer,"/commands",GlInput(await reviewer.Head(root),"approve",root),HttpStatusCode.Forbidden,"BANK_REVIEW_DISCLOSURE_REQUIRED");
        h.Db.Sys_RoleFieldPerms.Remove(blockedReview);
        await h.Db.SaveChangesAsync();
        await GlStep(reviewer,root,"approve");
        var approved=await reviewer.Head(root);
        var publishPreview=await GlPreview(reviewer,root,approved);
        var controls=publishPreview.GetProperty("bankControls");
        Assert.Equal("9007199254740993",controls.GetProperty("bpScopeRevision").GetString());
        Assert.Equal("6",controls.GetProperty("verificationRevocationRevision").GetString());
        var release=await reviewer.Write("/commands",GlInput(approved,"publish",root,previewId:publishPreview.GetProperty("previewId").GetGuid()));
        var accepted=await reviewer.Read("/commands/"+release.GetProperty("operationRef").GetGuid());
        Assert.Equal(controls.GetRawText(),accepted.GetProperty("bankControls").GetRawText());
        var version=release.GetProperty("versionId").GetGuid();
        object Use(Guid v,Guid recipient) => new {rootId=root,versionId=v,supplierBpId=supplier,beneficiaryBpId=recipient,purpose="SUPPLIER_PAYMENT",currency="CNY"};
        var queryOperation=Guid.NewGuid();
        var inputOne=new {operationRef=queryOperation,use=Use(version,supplier)};
        var begin=await maker.Write("/queries",inputOne);
        var queryOne=begin.GetProperty("queryId").GetGuid();
        Assert.Equal(begin.GetRawText(),(await maker.Write("/queries",inputOne)).GetRawText());
        var queryTwo=(await maker.Write("/queries",new {operationRef=Guid.NewGuid(),use=Use(version,supplier)})).GetProperty("queryId").GetGuid();
        Assert.Equal("HISTORY_ONLY",(await maker.Write($"/queries/{queryOne}/resume",new {})).GetProperty("kind").GetString());
        Assert.Equal("UNKNOWN",(await maker.Read($"/roots/{root}/query")).GetProperty("kind").GetString());
        var installed=await maker.Write($"/queries/{queryTwo}/resume",new {});
        Assert.Equal("OBSERVED_AS_OF",installed.GetProperty("kind").GetString());
        Assert.Equal("UNPROVEN",installed.GetProperty("currentEligibility").GetString());
        using(var inaccessible=await reviewer.Send(HttpMethod.Get,$"/queries/{queryTwo}"))
            Assert.Equal(HttpStatusCode.NotFound,inaccessible.StatusCode);
        var observed=await maker.Write("/selection",Use(version,supplier));
        Assert.False(observed.GetProperty("isPaymentAuthorization").GetBoolean());
        using(var revealed=await maker.Send(HttpMethod.Post,"/reveal",Use(version,supplier)))
        {
            Assert.Equal(HttpStatusCode.OK,revealed.StatusCode);
            Assert.True(revealed.Headers.CacheControl?.NoStore);
            using var doc=JsonDocument.Parse(await revealed.Content.ReadAsByteArrayAsync());
            Assert.True(doc.RootElement.GetProperty("accountNumber").GetString()==number,"原版秘密不符");
        }
        var reference=observed.GetProperty("reference").Deserialize<BusinessPartnerFinanceSourceRefV1>(BpFinanceJson)!;
        var bpConnection=new NpgsqlConnectionStringBuilder(runtime);
        bpConnection.Username += "_bp";
        await using (var bpWriter=await AuthenticationApiProcess.Start(bpConnection.ConnectionString,replicaSettings))
        {
            var editor=cookiesMaker;
            var change=new {bpId=supplier,expectedRevision="1",changes=Array.Empty<object>(),relationChanges=Array.Empty<object>(),
                financeLinkChanges=new[] {new {kind="PAYMENT_BANK",reference}},reason="模拟绑定准确付款银行原件"};
            var preview=await WorkspaceCall(bpWriter,editor,"/profile-previews",HttpMethod.Post,change,financeContext:maker.Context);
            Assert.True(preview.Body.GetProperty("canApply").GetBoolean(),"正式 BP 预览拒绝本版付款银行");
            await CheckBindingRetry(h,bpWriter,editor,preview,bpConnection.Username!,supplier,actors.Ledger,maker.Context);
        }
        var mapped=await FinanceReference(host,cookiesMaker,supplier,BusinessPartnerFinanceReferenceReader.PaymentBank,maker.Context);
        Assert.Equal(reference,mapped.Reference);
        Assert.True(mapped.Enabled);
        Assert.Equal("****",mapped.MaskedAccount);
        Assert.False(mapped.IsExecutionPermit);
        await h.Db.Database.ExecuteSqlRawAsync("ALTER TABLE cp6_fin_gl_v1.timelines RENAME TO sim_unavailable_timelines");
        var unavailable=await FinanceReference(host,cookiesMaker,supplier,BusinessPartnerFinanceReferenceReader.PaymentBank,maker.Context);
        Assert.Equal("UNPROVEN",unavailable.Availability);
        Assert.Null(unavailable.Reference);
        Assert.Null(unavailable.MaskedAccount);
        await h.Db.Database.ExecuteSqlRawAsync("ALTER TABLE cp6_fin_gl_v1.sim_unavailable_timelines RENAME TO timelines");
        await using (var busy=new NpgsqlConnection(h.Db.Database.GetConnectionString()))
        {
            await busy.OpenAsync();
            await using var tx=await busy.BeginTransactionAsync();
            await using var hold=new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended(@key,0))",busy,tx);
            hold.Parameters.AddWithValue("key",$"cp6-fin-gl/v1/{h.Tenant:N}/{actors.Ledger:N}");
            await hold.ExecuteNonQueryAsync();
            var locked=await FinanceReference(host,cookiesMaker,supplier,BusinessPartnerFinanceReferenceReader.PaymentBank,maker.Context);
            Assert.Equal("UNPROVEN",locked.Availability);
            Assert.Null(locked.Reference);
            await tx.RollbackAsync();
        }
        var finMenu=await h.Db.Sys_Menus.SingleAsync(m=>m.MenuKey=="fin-account");
        await h.Db.Sys_RoleActions.Where(a=>a.RoleId==72 && a.MenuId==finMenu.MenuId && a.ActionCode=="bank-view").ExecuteDeleteAsync();
        var deniedMap=await FinanceReference(host,cookiesMaker,supplier,BusinessPartnerFinanceReferenceReader.PaymentBank,maker.Context);
        Assert.Equal("NOT_AUTHORIZED",deniedMap.Availability);
        Assert.Null(deniedMap.Reference); Assert.Null(deniedMap.MaskedAccount);
        await GrantLegacyAuthorityAction(h,"fin-account","bank-view");
        using (var wrongActor=await reviewer.Send(HttpMethod.Get,"/commands/"+op))
            Assert.Equal(HttpStatusCode.Forbidden,wrongActor.StatusCode);

        var hidden=new CP6.Entity.DomainModels.Sys.Sys_RoleFieldPerm {
            RoleId=72,ResourceKey="fin-account",FieldName="BankSecret",Access=3 };
        h.Db.Sys_RoleFieldPerms.Add(hidden);
        await h.Db.SaveChangesAsync();
        using (var denied=await maker.Send(HttpMethod.Post,"/reveal",Use(version,supplier)))
        {
            Assert.Equal(HttpStatusCode.Forbidden,denied.StatusCode);
            Assert.True(denied.Headers.CacheControl?.NoStore);
            Assert.False((await denied.Content.ReadAsStringAsync()).Contains(number),"拒绝响应含测试秘密");
        }
        Masked(await maker.Read("/roots"),number);
        Masked(await maker.Read("/commands/"+op),number);
        var opaque=await maker.Write("/exports",new {});
        Masked(await maker.Write("/exports/pages",new {ticket=opaque.GetProperty("ticket").GetString(),page=0}),number);
        h.Db.Sys_RoleFieldPerms.Remove(hidden);
        await h.Db.SaveChangesAsync();
        await h.Db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION public.sim_bank_no_audit() RETURNS trigger LANGUAGE plpgsql AS $$
              BEGIN RAISE EXCEPTION '模拟审计暂不可写'; END $$;
            CREATE TRIGGER sim_bank_no_audit BEFORE INSERT ON cp6_fin_gl_v1.bank_disclosures
              FOR EACH ROW EXECUTE FUNCTION public.sim_bank_no_audit()
            """);
        using(var noAudit=await maker.Send(HttpMethod.Post,"/reveal",Use(version,supplier)))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable,noAudit.StatusCode);
            Assert.True(noAudit.Headers.CacheControl?.NoStore);
            Assert.False((await noAudit.Content.ReadAsStringAsync()).Contains(number),"失败响应含测试秘密");
        }
        await h.Db.Database.ExecuteSqlRawAsync("DROP TRIGGER sim_bank_no_audit ON cp6_fin_gl_v1.bank_disclosures");
        var ticket=(await maker.Write("/exports",new {})).GetProperty("ticket").GetString();
        var page=await maker.Write("/exports/pages",new {ticket,page=0});
        var csv=page.GetProperty("csv").GetString()!;
        Assert.StartsWith("\uFEFF编码,名称,控制状态,账号\r\n",csv);
        Assert.EndsWith("\r\n",csv);
        Assert.Contains("'=模拟供应商",csv); Assert.Contains("****",csv);
        Masked(page,number); Masked(await maker.Read("/roots"),number); Masked(await maker.Read("/commands/"+op),number);
        await h.Db.Sys_RoleActions.Where(a=>a.RoleId==72 && a.MenuId==finMenu.MenuId && a.ActionCode=="bank-export").ExecuteDeleteAsync();
        var refused=await maker.Write("/exports/pages",new {ticket,page=0},HttpStatusCode.Forbidden);
        Assert.False(refused.TryGetProperty("csv",out _)); Masked(refused,number);
        await GrantLegacyAuthorityAction(h,"fin-account","bank-export");
        var proofField=new CP6.Entity.DomainModels.Sys.Sys_RoleFieldPerm {
            RoleId=72,ResourceKey="fin-account",FieldName="BankVerification",Access=3 };
        h.Db.Sys_RoleFieldPerms.Add(proofField);
        await h.Db.SaveChangesAsync();
        var limited=await maker.Head(root);
        Assert.Equal(JsonValueKind.Null,limited.GetProperty("version").GetProperty("content").GetProperty("verified").ValueKind);
        Assert.Empty(limited.GetProperty("verificationChoices").EnumerateArray());
        var cut=limited.GetProperty("proposal");
        var redacted=await maker.Read($"/roots/{root}/history?proposalId={cut.GetProperty("id").GetGuid()}&revision={cut.GetProperty("revision").GetInt64()}");
        var safe=redacted.GetProperty("version").GetProperty("content");
        Assert.Equal(JsonValueKind.Null,safe.GetProperty("verificationId").ValueKind);
        Assert.False(safe.TryGetProperty("secretId",out _)); Masked(redacted,number);
        h.Db.Sys_RoleFieldPerms.Remove(proofField);
        await h.Db.SaveChangesAsync();
        async Task BaseVisible(bool visible)
        {
            await using var tx=await h.Db.Database.BeginTransactionAsync();
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                SELECT main_bp.lock_use_scope({h.Tenant},'SIM-LEGAL',true);
                UPDATE main_bp.base_grants SET can_read={visible},can_manage={visible}
                  WHERE tenant_id={h.Tenant} AND legal_entity_key='SIM-LEGAL' AND base_cd='BPA' AND role_id=72
                """);
            await tx.CommitAsync();
        }
        await BaseVisible(false);
        Assert.Empty((await maker.Read("/roots")).GetProperty("rows").EnumerateArray());
        foreach (var suffix in new[]{"/commands/"+op,$"/roots/{root}/revisions",$"/queries/{queryTwo}"})
        {
            using var rejected=await maker.Send(HttpMethod.Get,suffix);
            Assert.Equal(HttpStatusCode.NotFound,rejected.StatusCode);
        }
        await GlReject(maker,"/selection",Use(version,supplier),HttpStatusCode.NotFound,"NOT_FOUND_OR_NOT_VISIBLE");
        await GlReject(maker,"/queries",new {operationRef=Guid.NewGuid(),use=Use(version,payee)},HttpStatusCode.NotFound,"NOT_FOUND_OR_NOT_VISIBLE");
        await GlReject(maker,"/exports/pages",new {ticket,page=0},HttpStatusCode.PreconditionFailed,"EXPORT_STALE");
        await BaseVisible(true);
        var history=await maker.Read($"/roots/{root}/revisions");
        var last=history.EnumerateArray().First(x=>x.GetProperty("state").GetString()=="RELEASED");
        var historyPath=$"/roots/{root}/history?proposalId={last.GetProperty("proposalId").GetGuid()}&revision={last.GetProperty("revision").GetInt64()}";
        var historical=await maker.Read(historyPath);
        Masked(historical,number);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_fin_gl_v1.books SET professional_available=false WHERE tenant_id={h.Tenant} AND ledger_id={actors.Ledger}
            """);
        await GlStep(maker,root,"suspend");
        Assert.Equal(installed.GetRawText(),(await maker.Read($"/queries/{queryTwo}")).GetRawText());
        await GlReject(maker,"/reveal",Use(version,supplier),HttpStatusCode.UnprocessableEntity,"BANK_VERSION_NOT_CURRENT");
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_fin_gl_v1.books SET professional_available=true WHERE tenant_id={h.Tenant} AND ledger_id={actors.Ledger}
            """);
        var unchangedCipher=await h.Db.Database.SqlQuery<byte[]>($"""
            SELECT sealed_body AS "Value" FROM cp6_fin_gl_v1.bank_secrets WHERE tenant_id={h.Tenant} AND root_id={root}
            """).SingleAsync();
        Assert.True(originalCipher.SequenceEqual(unchangedCipher),"原版本保护字节变化");
        var other=SimulatedAccount();
        while (other==number) other=SimulatedAccount();
        await GlStep(maker,root,"successor",BankDraft(supplier,payee,other,proof,GlBusinessDay.AddDays(1)),false);
        Assert.False((await maker.Head(root)).GetProperty("version").GetProperty("content").GetProperty("verified").GetBoolean());
        await GlReject(maker,"/commands",GlInput(await maker.Head(root),"revise",root,content:BankDraft(supplier,payee,null,proof,GlBusinessDay.AddDays(1)),activate:false),
            HttpStatusCode.UnprocessableEntity,"BANK_VERIFICATION_UNPROVEN");
        await GlReject(maker,"/commands",GlInput(await maker.Head(root),"revise",root,content:BankDraft(payee,payee,null),activate:false),
            HttpStatusCode.UnprocessableEntity,"BANK_SUPPLIER_IMMUTABLE");
        // 后继起日前，当前付款链仍指旧受益人；独立核验此时必须拒绝。
        var verify=JsonSerializer.SerializeToNode(GlInput(await reviewer.Head(root),"verify",root))!.AsObject();
        verify["evidence"]=JsonSerializer.SerializeToNode(file,new JsonSerializerOptions(JsonSerializerDefaults.Web));
        await GlReject(reviewer,"/commands",verify,HttpStatusCode.UnprocessableEntity,"BP_PAYEE_CHAIN_MISMATCH");
        Assert.Equal(historical.GetRawText(),(await maker.Read(historyPath)).GetRawText());
        await GlReject(maker,"/exports/pages",new {ticket,page=0},HttpStatusCode.PreconditionFailed,"EXPORT_STALE");
        await using (var provision=await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!,GlHostSettings()))
        {
            var editor=await Login(provision,h);
            var patch=new {bpId=supplier,expectedRevision="2",changes=Array.Empty<object>(),
                relationChanges=new[]{new {slot="SCHEDULE_PAYEE",target=new {kind="BP",bpId=payee}}},
                financeLinkChanges=Array.Empty<object>(),reason="模拟受益人变更"};
            var preview=await WorkspaceCall(provision,editor,"/profile-previews",HttpMethod.Post,patch,financeContext:maker.Context);
            await ApplyWorkspace(provision,editor,preview,Guid.NewGuid(),path:"/profile-apply",financeContext:maker.Context);
        }
        var successorProof=await VerifyBank(reviewer,root,file);
        await GlStep(maker,root,"revise",BankDraft(supplier,payee,null,successorProof,GlBusinessDay.AddDays(1)),false);
        var successor=(await GlRelease(maker,reviewer,root)).GetProperty("versionId").GetGuid();
        await GlReject(reviewer,"/commands",GlInput(await reviewer.Head(root),"approve-restore",root),
            HttpStatusCode.UnprocessableEntity,"BP_PAYEE_CHAIN_MISMATCH");
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_fin_mfg_v1.ledgers SET business_date={GlBusinessDay.AddDays(1)}
              WHERE tenant_id={h.Tenant} AND id={actors.Ledger}
            """);
        var restore=await reviewer.Write("/commands",GlInput(await reviewer.Head(root),"approve-restore",root));
        await maker.Write("/commands",GlInput(await maker.Head(root),"restore",root,decisionId:restore.GetProperty("decisionId").GetGuid()));
        using(var revealed=await maker.Send(HttpMethod.Post,"/reveal",Use(successor,payee)))
        {
            Assert.Equal(HttpStatusCode.OK,revealed.StatusCode);
            using var doc=JsonDocument.Parse(await revealed.Content.ReadAsByteArrayAsync());
            Assert.True(doc.RootElement.GetProperty("accountNumber").GetString()==other,"后继版本秘密不符");
        }
        await GlReject(maker,"/reveal",Use(version,supplier),HttpStatusCode.UnprocessableEntity,"BANK_VERSION_NOT_CURRENT");
        var prior=await FinanceReference(host,cookiesMaker,supplier,BusinessPartnerFinanceReferenceReader.PaymentBank,maker.Context,mapped.BpRevision);
        Assert.Equal(reference,prior.Reference);
        Assert.False(prior.Enabled);
        Assert.Equal(mapped.BpRevision,prior.BpRevision);
        var revoke=JsonSerializer.SerializeToNode(GlInput(await reviewer.Head(root),"revoke-verification",root))!.AsObject();
        revoke["verificationId"]=successorProof;
        await reviewer.Write("/commands",revoke);
        await GlReject(maker,"/selection",Use(successor,payee),HttpStatusCode.UnprocessableEntity,"BANK_VERIFICATION_UNPROVEN");
        Assert.Equal(historical.GetRawText(),(await maker.Read(historyPath)).GetRawText());

        await h.Db.Database.ExecuteSqlRawAsync("""
            CREATE OR REPLACE FUNCTION public.sim_bank_abort() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN PERFORM nextval('public.sim_bank_attempt'); RAISE EXCEPTION '模拟持续已知中止' USING ERRCODE='40001'; END $$;
            """);
        var retry=GlInput(await maker.Read("/roots"),"create",content:BankDraft(supplier,payee,SimulatedAccount(),from:GlBusinessDay.AddDays(1)),
            code:"SIM-ABORT",activate:false,operation:Guid.NewGuid());
        var before=await h.Db.Database.SqlQueryRaw<long>("""SELECT last_value AS "Value" FROM public.sim_bank_attempt""").SingleAsync();
        await GlReject(maker,"/commands",retry,HttpStatusCode.ServiceUnavailable,"TECHNICAL_RETRY");
        Assert.Equal(before+3,await h.Db.Database.SqlQueryRaw<long>("""SELECT last_value AS "Value" FROM public.sim_bank_attempt""").SingleAsync());
        Assert.Equal(2,await h.Db.Database.SqlQuery<long>($"""SELECT count(*) AS "Value" FROM cp6_fin_gl_v1.bank_secrets WHERE tenant_id={h.Tenant}""").SingleAsync());
        await h.Db.Database.ExecuteSqlRawAsync("DROP TRIGGER sim_bank_abort ON cp6_fin_gl_v1.bank_secrets");
        await maker.Write("/commands",retry);
        var encryptedHistory=await h.Db.Database.SqlQuery<byte[]>($"""
            SELECT sealed_body AS "Value" FROM cp6_fin_gl_v1.bank_secrets WHERE tenant_id={h.Tenant} AND root_id={root}
            """).ToArrayAsync();
        Assert.Equal(2,encryptedHistory.Length);
        Assert.Single(encryptedHistory,b=>b.SequenceEqual(originalCipher));
        await CheckBankFormats(h,actors.Ledger,maker,reviewer,file,supplier,payee);
        Assert.True(await h.Db.Database.SqlQuery<bool>($"""
            SELECT NOT EXISTS(SELECT FROM cp6_main_owner_v1.operations WHERE tenant_id={h.Tenant} AND
              contract='FIN-MASTER-01.SUPPLIER_BANK.v1' AND (position(convert_to({number},'UTF8') IN input_bytes)>0 OR
              position(convert_to({number},'UTF8') IN result_bytes)>0)) AND NOT EXISTS (
                SELECT FROM cp6_fin_gl_v1.bank_secrets WHERE tenant_id={h.Tenant} AND position(convert_to({number},'UTF8') IN sealed_body)>0)
              AS "Value"
            """).SingleAsync());
    }
}
