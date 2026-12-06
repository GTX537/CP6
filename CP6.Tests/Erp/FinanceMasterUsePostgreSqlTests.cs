using System.Net;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Fin;
using CP6.Tests.Platform;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private const string InvoiceDrafts = "api/fin/ap/invoice/professional-drafts";

    private static GlAccountWorkflowOwnerV1 NativeMaster(Harness h,OperationsOwnerV1? operations = null)
    {
        var http = new HttpContextAccessor { HttpContext=h.Http };
        var permissions = new CurrentPermissionContext(http,new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())),
            h.Db,new PermissionAggregator(h.Db));
        var iam = new IamAdministrationV1(h.Db,permissions,new EphemeralDataProtectionProvider());
        return new(h.Db,iam,new ManufacturingFinanceScopeV1(h.Db,ScopeEnvironment.ToString("D")),operations);
    }

    // 合成登记只用于检查提供者的专业门；业务单据的实际提交由 AP/AR 两个独立用例覆盖。
    private static async Task<FinMasterUsedItemV1?> ProbeMasterItem(Harness h,GlClient client, Guid ledger, string kind, string purpose,
        Guid root, string? denial, OperationsOwnerV1? operations=null, Func<Task>? whileHeld=null, string? subledger=null)
    {
        var consumer = new ApInvoiceService(h.Db,null!,new FinSequenceService(h.Db));
        var registeredSubledger = purpose=="GL_AUTO" ? "AR" : null;
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_gl_v1.use_registrations(tenant_id,ledger_id,id,consumer_owner,service_type,purpose,
                journal_prefix,result_contract,subledger,revision,enabled)
            VALUES({h.Tenant},{ledger},{Guid.NewGuid()},'SIM-PROBE',{consumer.GetType().FullName},{purpose},'SIM/','SIM',
                {registeredSubledger},1,true)
            ON CONFLICT(tenant_id,ledger_id,service_type,purpose) DO NOTHING
            """);
        var store = new GlAccountWorkflowStoreV1(h.Db,kind);
        var graph = new GlAccountGraphV1(await store.Roots(ledger).ToArrayAsync(),await store.Graph(ledger,default));
        var piece = Assert.IsType<GlAccountGraphV1.Piece>(graph.Current(root,GlBusinessDay));
        var isolation = kind is FinanceMasterRulesV1.Center or FinanceMasterRulesV1.Bank
            ? System.Data.IsolationLevel.Serializable : System.Data.IsolationLevel.ReadCommitted;
        await using var tx = await h.Db.Database.BeginTransactionAsync(isolation);
        var participant = await NativeMaster(h,operations).JoinConsumerAsync(consumer,purpose,client.Context,
            _ => Task.FromResult(h.User),(_,_) => Task.CompletedTask,default);
        var subject = new FinMasterUseSubjectV1(participant.Scope,"SIM-PROBE-"+root,"SIM-EFFECT-"+root,GlBusinessDay,"CNY",purpose,[
            new("line-1",root,new("FIN-MASTER",root,piece.Segment.VersionId.ToString("D"),piece.Digest,"FIN_MASTER_VERSION"),purpose,SubLedgerType:subledger)]);
        var intent = await participant.StageIntentAsync(subject,default);
        FinMasterUsedItemV1? used = null;
        if (denial != null)
            Assert.Equal(denial,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => participant.EnlistAsync(intent,subject,default))).Message);
        else
        {
            used = Assert.Single((await participant.EnlistAsync(intent,subject,default)).Items);
            Assert.Equal(root,used.RootId);
            if (whileHeld != null) await whileHeld();
        }
        await tx.RollbackAsync();
        Assert.Equal(new long[4],await UseCounts(h));
        return used;
    }

    private static async Task CheckHistoricalCenterSourceAccess(Harness h,GlClient client,OperationsOwnerV1 authority,
        FinMasterUsedItemV1 item)
    {
        async Task Check()
        {
            await using var tx = await h.Db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
            var consumer = new ApInvoiceService(h.Db,null!,new FinSequenceService(h.Db));
            var participant = await NativeMaster(h,authority).JoinConsumerAsync(consumer,"COST_ATTRIBUTION",client.Context,
                _ => Task.FromResult(h.User),(_,_) => Task.CompletedTask,default);
            await participant.RequireOriginalAccess(Guid.NewGuid(),[item],default);
            await tx.RollbackAsync();
        }
        await Check();
        var department = await h.Db.Sys_Menus.SingleAsync(menu => menu.MenuKey=="pub-dept");
        Assert.True(await h.Db.Sys_RoleActions.Where(grant => grant.MenuId==department.MenuId && grant.ActionCode=="query")
            .ExecuteDeleteAsync() > 0);
        var hidden = await Assert.ThrowsAsync<OrderPriceCorrectionException>(Check);
        Assert.Equal(403,hidden.Status);
        Assert.Equal("OBJECT_FORBIDDEN",hidden.Message);
    }

    private static async Task CheckCenterRowLocks(Harness h,Guid machine,Guid routing,Guid department)
    {
        await using var other = new NpgsqlConnection(h.Db.Database.GetConnectionString());
        await other.OpenAsync();
        foreach (var (query,id) in new[] {
            ("SELECT 1 FROM cp6_resource_source_v1.heads WHERE kind='MACHINE' AND resource_id=@id AND tenant_id=@tenant",machine),
            ("SELECT 1 FROM cp6_engineering_routing_v1.heads WHERE routing_id=@id AND tenant_id=@tenant",routing),
            ("SELECT 1 FROM public.\"Sys_Dept\" WHERE \"Id\"=@id AND \"TenantId\"=@tenant",department) })
        {
            await using var attempt = new NpgsqlCommand(query+" FOR UPDATE NOWAIT",other);
            attempt.Parameters.AddWithValue("id",id);
            attempt.Parameters.AddWithValue("tenant",h.Tenant);
            Assert.Equal("55P03",(await Assert.ThrowsAsync<PostgresException>(() => attempt.ExecuteScalarAsync())).SqlState);
        }
    }

    private static async Task RegisterInvoiceUse(Harness h, Guid ledger, string side = "ap")
    {
        var type = side == "ap" ? typeof(ApInvoiceService) : typeof(ArInvoiceService);
        var purpose = side == "ap" ? "AP_INPUT" : "AR_OUTPUT";
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_gl_v1.use_registrations(tenant_id,ledger_id,id,consumer_owner,service_type,purpose,
                journal_prefix,result_contract,revision,enabled)
            VALUES({h.Tenant},{ledger},{Guid.NewGuid()},{"FIN-"+side.ToUpperInvariant()},{type.FullName},{purpose},
                { "Main.Fin.InvoiceTax.v1/"+side+"/" },'FIN-MASTER-01.INVOICE-TAX.v1',1,true)
            """);
    }

    private async Task<(GlActors Board, GlClient Maker, GlClient Reviewer, AuthenticationApiProcess Host,
        TaxInvoiceCommandV1 Command)> SetupInvoiceUse(Harness h, string? runtime = null, string side = "ap")
    {
        await CP6.Tests.Fin.SimulatedFiscalCalendar.PrepareAsync(h.Db, GlBusinessDay.ToDateTime(TimeOnly.MinValue));
        await GrantLegacyAuthorityAction(h,$"fin-{side}-invoice","add");
        await GrantLegacyAuthorityAction(h,$"fin-{side}-invoice","tax-history");
        var payable = side == "ap";
        var purpose = payable ? "AP_INPUT" : "AR_OUTPUT";
        var direction = payable ? "INPUT" : "OUTPUT";
        var (board,maker,checker,host) = await ProfessionalBoard(h,"tax",runtime);
        try
        {
            var account = new GlAccount { Code="SIM-FM15", Name="模拟费用", StandardScheme="SIM", IsActive=true };
            h.Db.GlAccounts.Add(account);
            await h.Db.SaveChangesAsync();
            var id = Guid.NewGuid();
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_gl_v1.tax_policies(tenant_id,ledger_id,id,direction,recoverable,rate_text,jurisdiction_key,
                    category_key,allowed_uses,valid_dates,enabled) VALUES({h.Tenant},{board.Ledger},{id},{direction},{payable},
                    '0.100000','SIM-J','SIM-C',{new[] {purpose}},daterange({GlBusinessDay},null,'[)'),true)
                """);
            var content = new TaxCodeContentV1("模拟税额","0.100000",direction,payable,"SIM-J","SIM-C",[purpose],id,GlBusinessDay,null);
            var created = await maker.Write("/commands",GlInput(await maker.Read("/roots"),"create",code:"SIM-FM15",activate:true,content:content));
            var root = created.GetProperty("rootId").GetGuid();
            await GlRelease(maker,checker,root);
            var head = await maker.Head(root);
            var line = new InvoiceTaxLineV1(root,head.GetProperty("version").GetProperty("id").GetGuid(),"SIM-J","SIM-C",123.45m,account.Id);
            return (board,maker,checker,host,new(Guid.NewGuid(),head.GetProperty("scopeRevision").GetInt64(),"SIM-BP",payable ? "SIM-USE" : null,
                GlBusinessDay,GlBusinessDay,"CNY",1m,[line]) { BusinessEffectKey=Guid.NewGuid() });
        }
        catch { await host.DisposeAsync(); throw; }
    }

    private static async Task<long[]> UseCounts(Harness h) => await h.Db.Database.SqlQuery<long>($"""
        SELECT (SELECT count(*) FROM cp6_fin_gl_v1.use_intents WHERE tenant_id={h.Tenant}) AS "Value"
        UNION ALL SELECT count(*) FROM cp6_fin_gl_v1.use_proofs WHERE tenant_id={h.Tenant}
        UNION ALL SELECT count(*) FROM cp6_fin_gl_v1.use_receipts WHERE tenant_id={h.Tenant}
        UNION ALL SELECT count(*) FROM cp6_fin_gl_v1.use_results WHERE tenant_id={h.Tenant}
        """).ToArrayAsync();

    [CurrentPermissionPostgresFact]
    public async Task Fm15_legacy_sources_recheck_exact_decision_and_keep_unknown_fields_in_suspended_candidates()
    {
        await using var h = await Seed();
        var (parent,child) = await SeedLegacyGl(h);
        var foreign = new GlAccount { Code="SIM-OTHER-BOOK",Name="模拟其他账套",StandardScheme="CN-GAAP",IsActive=true };
        h.Db.GlAccounts.Add(foreign);
        await h.Db.SaveChangesAsync();
        var raw = await h.Db.Database.SqlQuery<string>($"""
            SELECT jsonb_agg(to_jsonb(a) ORDER BY a."Id")::text AS "Value" FROM public."Fin_GlAccount" a
            WHERE a."TenantId"={h.Tenant} AND a."Id"=ANY({new[] {parent,child}})
            """).SingleAsync();
        var board = await SeedGlBoard(h,"legacy-fm15");
        var otherLedger = Guid.NewGuid();
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_mfg_v1.ledgers(tenant_id,id,environment_id,mode,legal_entity_key,ledger_key,currency,business_date)
            SELECT tenant_id,{otherLedger},environment_id,mode,legal_entity_key,'SIM-OTHER',currency,business_date
              FROM cp6_fin_mfg_v1.ledgers WHERE tenant_id={h.Tenant} AND id={board.Ledger};
            INSERT INTO cp6_fin_gl_v1.books(tenant_id,ledger_id,scheme,basis_key,roles,currencies,professional_available,policy_from)
            SELECT tenant_id,{otherLedger},scheme,basis_key,roles,currencies,professional_available,policy_from
              FROM cp6_fin_gl_v1.books WHERE tenant_id={h.Tenant} AND ledger_id={board.Ledger};
            INSERT INTO cp6_fin_gl_v1.legacy_gl_decisions(tenant_id,ledger_id,source_id,decision_id,row_digest)
            SELECT {h.Tenant},{otherLedger},{foreign.Id},{Guid.NewGuid()},encode(sha256(convert_to(
                jsonb_build_object('table','Fin_GlAccount','row',to_jsonb(a),'sourceRevision',a.xmin::text)::text,'UTF8')),'hex')
              FROM public."Fin_GlAccount" a WHERE a."Id"={foreign.Id} AND a."TenantId"={h.Tenant}
            """);
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!,GlHostSettings());
        var maker = new GlClient(host,await Login(host,h));
        await maker.AuthenticateBook();
        var head = await maker.Read("/roots");
        Assert.DoesNotContain((await maker.Read("/templates/legacy")).GetProperty("rows").EnumerateArray(),
            row => row.GetProperty("id").GetGuid()==foreign.Id);
        await GlReject(maker,"/templates/preview",new { expectedScopeRevision=head.GetProperty("scopeRevision").GetInt64(),
            from=GlBusinessDay,legacyIds=new[]{foreign.Id} },HttpStatusCode.NotFound,"NOT_FOUND_OR_NOT_VISIBLE");
        var preview = new { expectedScopeRevision=head.GetProperty("scopeRevision").GetInt64(),from=GlBusinessDay,
            legacyIds=new[] {parent,child} };
        var first = await maker.Write("/templates/preview",preview);
        Assert.All(first.GetProperty("legacyCandidates").EnumerateArray(),row=>Assert.False(row.GetProperty("scopeProven").GetBoolean()));
        var decision = Guid.NewGuid();
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_gl_v1.legacy_gl_decisions(tenant_id,ledger_id,source_id,decision_id,row_digest)
            SELECT {h.Tenant},{board.Ledger},{child},{decision},encode(sha256(convert_to(
                jsonb_build_object('table','Fin_GlAccount','row',to_jsonb(a),'sourceRevision',a.xmin::text)::text,'UTF8')),'hex')
            FROM public."Fin_GlAccount" a WHERE a."Id"={child} AND a."TenantId"={h.Tenant}
            """);
        await GlReject(maker,"/commands",GlInput(head,"import-template",previewId:first.GetProperty("previewId").GetGuid()),
            HttpStatusCode.PreconditionFailed,"STALE");
        var second = await maker.Write("/templates/preview",preview);
        var current = second.GetProperty("legacyCandidates").EnumerateArray().ToArray();
        Assert.Equal(child,Assert.Single(current,r=>r.GetProperty("scopeProven").GetBoolean()).GetProperty("sourceId").GetGuid());
        var command = GlInput(head,"import-template",previewId:second.GetProperty("previewId").GetGuid());
        var saved = await maker.Write("/commands",command);
        Assert.Equal(saved.GetRawText(),(await maker.Write("/commands",command)).GetRawText());
        Assert.Equal(2,await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_fin_gl_v1.legacy_gl_candidates c
            JOIN cp6_fin_gl_v1.roots r ON (r.tenant_id,r.ledger_id,r.id)=(c.tenant_id,c.ledger_id,c.root_id)
            JOIN cp6_fin_gl_v1.versions v ON (v.tenant_id,v.ledger_id,v.root_id,v.id)=(c.tenant_id,c.ledger_id,c.root_id,c.initial_version_id)
            WHERE c.tenant_id={h.Tenant} AND c.ledger_id={board.Ledger} AND r.control_state='SUSPENDED'
                AND r.timeline_revision IS NULL AND octet_length(c.original_cipher)>0 AND (
                    c.source_id={parent} AND c.decision_id IS NULL AND v.payload::jsonb->>'currency' IS NULL OR
                    c.source_id={child} AND c.decision_id={decision})
            """).SingleAsync());
        Assert.Equal(new long[4],await UseCounts(h));
        Assert.Equal(raw,await h.Db.Database.SqlQuery<string>($"""
            SELECT jsonb_agg(to_jsonb(a) ORDER BY a."Id")::text AS "Value" FROM public."Fin_GlAccount" a
            WHERE a."TenantId"={h.Tenant} AND a."Id"=ANY({new[] {parent,child}})
            """).SingleAsync());
    }

    private static readonly string[] FinanceUseHistoryTables =
        ["use_registrations", "use_intents", "use_receipts", "use_results"];
    private static readonly string[] FinanceUseWriteTables =
        ["use_intents", "use_proofs", "use_receipts", "use_versions", "use_results"];

    private static async Task AssertFinanceUseGrants(NpgsqlConnection connection, string[] readable, string[] insertable)
    {
        foreach (var table in FinanceUseHistoryTables.Concat(FinanceUseWriteTables)
            .Concat(["legacy_gl_candidates", "legacy_gl_decisions", "use_scope_fences"]).Distinct())
        {
            var relation = "cp6_fin_gl_v1." + table;
            await using var rights = new NpgsqlCommand("""
                SELECT has_table_privilege(@relation,'SELECT')=@readable
                    AND has_table_privilege(@relation,'INSERT')=@insertable
                    AND NOT has_table_privilege(@relation,'UPDATE,DELETE,TRUNCATE,REFERENCES,TRIGGER,MAINTAIN')
                """,connection);
            rights.Parameters.AddWithValue("relation",relation);
            rights.Parameters.AddWithValue("readable",readable.Contains(table));
            rights.Parameters.AddWithValue("insertable",insertable.Contains(table));
            Assert.True(await rights.ExecuteScalarAsync() is true,$"{table} 的授权超出预期或缺失");
            await using var select = new NpgsqlCommand($"SELECT * FROM {relation} LIMIT 1",connection);
            if (readable.Contains(table)) await select.ExecuteScalarAsync();
            else Assert.Equal("42501",(await Assert.ThrowsAsync<PostgresException>(() => select.ExecuteScalarAsync())).SqlState);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Fm15_second_batch_rollback_original_key_and_retired_history_use_minimum_login()
    {
        var name = await server.CreateIsolatedDatabaseAsync("20261129114500_IterationReviewNativeIdentities");
        await using var h = await SeedForDatabase(name);
        var runtime = await ForwardFinanceLogin(h);
        var migrator = h.Db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261202030000_FxBusinessUseV1");
        var (board,maker,checker,host,baseCommand) = await SetupInvoiceUse(h,runtime);
        await using var lifetime = host;
        var old = await maker.Write(InvoiceDrafts,baseCommand with { BusinessEffectKey=null });
        Assert.False(old.TryGetProperty("masterUseReceipts",out _));
        var oldKey = $"{InvoiceDrafts}/commands/{baseCommand.OperationRef:D}";
        var oldId = old.GetProperty("invoiceId").GetGuid();
        async Task<string[]> OriginalDigests() => await h.Db.Database.SqlQuery<string>($"""
            SELECT '1/' || encode(sha256(input_bytes),'hex') AS "Value" FROM cp6_main_owner_v1.operations
              WHERE tenant_id={h.Tenant} AND operation_id={baseCommand.OperationRef}
            UNION ALL SELECT '2/' || encode(sha256(result_bytes),'hex') FROM cp6_main_owner_v1.operations
              WHERE tenant_id={h.Tenant} AND operation_id={baseCommand.OperationRef}
            UNION ALL SELECT '3/' || encode(sha256(convert_to(to_jsonb(f)::text,'UTF8')),'hex')
              FROM cp6_fin_gl_v1.invoice_tax_freezes f WHERE f.tenant_id={h.Tenant} AND f.invoice_id={oldId}
            ORDER BY 1
            """).ToArrayAsync();
        var oldDigests = await OriginalDigests();
        Assert.Equal(3,oldDigests.Length);

        var versionRole = "fm15_versions_" + Guid.NewGuid().ToString("N");
        var originalRole = "fm15_original_" + Guid.NewGuid().ToString("N");
        await using var access = new NpgsqlConnection(h.Db.Database.GetConnectionString());
        await access.OpenAsync();
        await using (var grant = new NpgsqlCommand($"""
            CREATE ROLE {versionRole} NOLOGIN NOSUPERUSER NOBYPASSRLS;
            GRANT USAGE ON SCHEMA cp6_fin_gl_v1 TO {versionRole};
            GRANT SELECT ON cp6_fin_gl_v1.versions TO {versionRole};
            CREATE ROLE {originalRole} NOLOGIN NOSUPERUSER NOBYPASSRLS;
            GRANT USAGE ON SCHEMA cp6_fin_gl_v1,cp6_main_owner_v1 TO {originalRole};
            GRANT SELECT ON cp6_fin_gl_v1.versions,cp6_main_owner_v1.operations TO {originalRole};
            """,access)) await grant.ExecuteNonQueryAsync();

        await migrator.MigrateAsync();
        Assert.Equal(old.GetRawText(),(await maker.Read(oldKey)).GetRawText());
        var forwardedDigests = await OriginalDigests();
        Assert.Equal(oldDigests,forwardedDigests);
        await using (var act = new NpgsqlCommand($"SET ROLE {versionRole}",access)) await act.ExecuteNonQueryAsync();
        await AssertFinanceUseGrants(access,[],[]);
        await using (var act = new NpgsqlCommand($"RESET ROLE; SET ROLE {originalRole}",access)) await act.ExecuteNonQueryAsync();
        await AssertFinanceUseGrants(access,FinanceUseHistoryTables,[]);
        await using (var minimal = new NpgsqlConnection(runtime))
        {
            await minimal.OpenAsync();
            await AssertFinanceUseGrants(minimal,[..FinanceUseHistoryTables,"legacy_gl_decisions"],
                [..FinanceUseWriteTables,"legacy_gl_candidates"]);
            await using var check = new NpgsqlCommand("""
                SELECT NOT r.rolsuper AND NOT r.rolbypassrls AND
                    has_table_privilege('cp6_fin_gl_v1.use_results','INSERT') AND
                    NOT has_table_privilege('cp6_fin_gl_v1.use_registrations','INSERT,UPDATE,DELETE') AND
                    NOT has_table_privilege('cp6_fin_gl_v1.legacy_gl_decisions','INSERT,UPDATE,DELETE') AND
                    NOT has_table_privilege('cp6_fin_gl_v1.use_scope_fences','UPDATE') AND
                    has_function_privilege('cp6_fin_gl_v1.pin_use_scope(uuid,uuid)','EXECUTE') AND
                    NOT has_function_privilege('public','cp6_fin_gl_v1.pin_center_source(uuid,uuid,text,uuid)','EXECUTE') AND
                    NOT has_table_privilege('cp6_resource_source_v1.heads','UPDATE')
                FROM pg_roles r WHERE rolname=current_user
                """,minimal);
            Assert.Equal(true,await check.ExecuteScalarAsync());
        }
        await RegisterInvoiceUse(h,board.Ledger);
        var line = baseCommand.Lines[0];
        var command = baseCommand with { OperationRef=Guid.NewGuid(),SupplierInvoiceNo="SIM-65",Lines=Enumerable.Repeat(line,65).ToArray() };
        var before = await h.Db.ApInvoices.AsNoTracking().CountAsync();
        var wrongLast = command.Lines.ToArray();
        wrongLast[64] = line with { JurisdictionKey="SIM-DIFFERENT" };
        await GlReject(maker,InvoiceDrafts,command with { Lines=wrongLast },HttpStatusCode.UnprocessableEntity,"TAX_USE_DENIED");
        Assert.Equal(new long[4],await UseCounts(h));
        Assert.Equal(before,await h.Db.ApInvoices.AsNoTracking().CountAsync());
        var history = $"{InvoiceDrafts}/commands/{command.OperationRef:D}/master-uses";
        using var absent = await maker.Send(HttpMethod.Get,history);
        var missing = (await GlJson(absent,HttpStatusCode.NotFound)).GetRawText();
        using var legacy = await maker.Send(HttpMethod.Get,oldKey+"/master-uses");
        Assert.Equal(missing,(await GlJson(legacy,HttpStatusCode.NotFound)).GetRawText());

        var saved = await maker.Write(InvoiceDrafts,command);
        Assert.Equal(2,saved.GetProperty("masterUseReceipts").GetArrayLength());
        Assert.Equal("8827.00",saved.GetProperty("grossAmount").GetString());
        Assert.Equal(new long[] {2,2,2,2},await UseCounts(h));
        Assert.Equal(1L,await h.Db.Database.SqlQuery<long>($"""
            SELECT count(DISTINCT uow) AS "Value" FROM cp6_fin_gl_v1.use_intents WHERE tenant_id={h.Tenant}
            """).SingleAsync());
        var exact = await maker.Read(history);
        Assert.Equal("HISTORY_ONLY",exact.GetProperty("kind").GetString());
        Assert.Equal(new[] {64,1},exact.GetProperty("batches").EnumerateArray().Select(b=>b.GetProperty("items").GetArrayLength()));
        Assert.False(exact.GetProperty("isNewUsePermit").GetBoolean());
        Assert.Equal(saved.GetRawText(),(await maker.Write(InvoiceDrafts,command)).GetRawText());
        await GlReject(maker,InvoiceDrafts,command with { SupplierInvoiceNo="SIM-CHANGE" },HttpStatusCode.Conflict,"OPERATION_INPUT_CONFLICT");
        await GlReject(maker,InvoiceDrafts,command with { OperationRef=Guid.NewGuid() },HttpStatusCode.Conflict,"OPERATION_INPUT_CONFLICT");
        await GlStep(maker,line.RootId,"suspend");
        var paused = await maker.Head(line.RootId);
        await GlReject(maker,InvoiceDrafts,command with { OperationRef=Guid.NewGuid(), BusinessEffectKey=Guid.NewGuid(),
            ExpectedScopeRevision=paused.GetProperty("scopeRevision").GetInt64() },HttpStatusCode.UnprocessableEntity,"MASTER_SUSPENDED");
        Assert.Equal(exact.GetRawText(),(await maker.Read(history)).GetRawText());
        await GlStep(maker,line.RootId,"retire");
        Assert.Equal(exact.GetRawText(),(await maker.Read(history)).GetRawText());
        Assert.Equal(saved.GetRawText(),(await maker.Write(InvoiceDrafts,command)).GetRawText());
        var retiredHead = await maker.Head(line.RootId);
        await GlReject(maker,InvoiceDrafts,command with { OperationRef=Guid.NewGuid(), BusinessEffectKey=Guid.NewGuid(),
            ExpectedScopeRevision=retiredHead.GetProperty("scopeRevision").GetInt64() },HttpStatusCode.UnprocessableEntity,"MASTER_RETIRED");
        var retiredDigests = new List<string>();
        await using (var read = new NpgsqlCommand("""
            SELECT encode(sha256(convert_to('UseReceiptBody' || chr(10) || r.body,'UTF8')),'hex')
            FROM cp6_fin_gl_v1.use_results f
            JOIN cp6_fin_gl_v1.use_receipts r USING(tenant_id,ledger_id,id,uow)
            JOIN cp6_fin_gl_v1.use_intents i USING(tenant_id,ledger_id,id,uow)
            JOIN cp6_main_owner_v1.operations j ON (f.tenant_id,f.journal_owner,f.operation_id)=(j.tenant_id,j.owner,j.operation_id)
            WHERE j.tenant_id=@tenant AND j.operation_id=@operation AND j.actor_id=@actor AND i.actor_id=@actor
              AND f.object_id=@invoice AND f.object_id=ANY(j.object_ids)
            """,access))
        {
            read.Parameters.AddWithValue("tenant",h.Tenant);
            read.Parameters.AddWithValue("operation",command.OperationRef);
            read.Parameters.AddWithValue("actor",h.User);
            read.Parameters.AddWithValue("invoice",saved.GetProperty("invoiceId").GetGuid());
            await using var receipts = await read.ExecuteReaderAsync();
            while (await receipts.ReadAsync()) retiredDigests.Add(receipts.GetString(0));
        }
        var originalReceipts = saved.GetProperty("masterUseReceipts").EnumerateArray()
            .Select(r => Assert.IsType<string>(r.GetProperty("digest").GetString()));
        Assert.Equal(originalReceipts.Order(StringComparer.Ordinal),retiredDigests.Order(StringComparer.Ordinal));
        await DeviceEvidence("wp11-04-r1-migration-grants.json",new { originalBefore=oldDigests,originalAfter=forwardedDigests,retiredDigests,
            versionOnly="逐表拒绝",businessReader="原件读权可查退休历史",businessWriter="仅写入采用图和旧行快照" });
        using var hidden = await checker.Send(HttpMethod.Get,history);
        Assert.Equal(missing,(await GlJson(hidden,HttpStatusCode.NotFound)).GetRawText());
        var originalContext = maker.Context;
        maker.Context = Guid.NewGuid();
        using var outside = await maker.Send(HttpMethod.Get,history);
        Assert.Equal(missing,(await GlJson(outside,HttpStatusCode.NotFound)).GetRawText());
        maker.Context = originalContext;
        var menu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == "fin-ap-invoice");
        await h.Db.Sys_MenuActions.Where(a => a.MenuId==menu.MenuId && a.ActionCode=="tax-history").ExecuteDeleteAsync();
        using var revoked = await maker.Send(HttpMethod.Get,history);
        Assert.Equal(missing,(await GlJson(revoked,HttpStatusCode.NotFound)).GetRawText());
        using var deniedInvoice = await maker.Send(HttpMethod.Get,$"{InvoiceDrafts}/commands/{command.OperationRef:D}");
        using var absentInvoice = await maker.Send(HttpMethod.Get,$"{InvoiceDrafts}/commands/{Guid.NewGuid():D}");
        Assert.Equal(missing,(await GlJson(deniedInvoice,HttpStatusCode.NotFound)).GetRawText());
        Assert.Equal(missing,(await GlJson(absentInvoice,HttpStatusCode.NotFound)).GetRawText());
        h.Db.Sys_MenuActions.Add(new() {MenuId=menu.MenuId,ActionCode="tax-history",ActionName="税额历史"});
        await h.Db.SaveChangesAsync();
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_fin_mfg_v1.members SET enabled=false WHERE tenant_id={h.Tenant} AND ledger_id={board.Ledger} AND subject_id={h.User}
            """);
        using var noMembership = await maker.Send(HttpMethod.Get,history);
        Assert.Equal(missing,(await GlJson(noMembership,HttpStatusCode.NotFound)).GetRawText());
        Assert.Equal(before+1,await h.Db.ApInvoices.AsNoTracking().CountAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task Fm15_registered_receivable_freezes_output_tax_in_actual_invoice_and_replays_original()
    {
        await using var h = await Seed();
        var (board,maker,_,host,command) = await SetupInvoiceUse(h,side:"ar");
        await using var lifetime = host;
        await RegisterInvoiceUse(h,board.Ledger,"ar");
        const string path = "api/fin/ar/invoice/professional-drafts";
        await GlReject(maker,path,command with { BusinessEffectKey=null },HttpStatusCode.UnprocessableEntity,"BUSINESS_EFFECT_REQUIRED");
        var saved = await maker.Write(path,command);
        Assert.Equal("135.80",saved.GetProperty("grossAmount").GetString());
        Assert.Equal("12.35",saved.GetProperty("lines")[0].GetProperty("actualTax").GetString());
        Assert.True(await h.Db.ArInvoices.AsNoTracking().AnyAsync(i => i.Id == saved.GetProperty("invoiceId").GetGuid()));
        Assert.Equal(saved.GetRawText(),(await maker.Write(path,command)).GetRawText());
        var original = await maker.Read($"{path}/commands/{command.OperationRef:D}/master-uses");
        Assert.Equal(command.Lines[0].ExpectedVersionId,original.GetProperty("batches")[0].GetProperty("items")[0]
            .GetProperty("versionRef").GetProperty("version").GetGuid());
        Assert.Equal(new long[] {1,1,1,1},await UseCounts(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task Fm15_outer_uow_competition_intent_proof_abort_retry_and_unknown()
    {
        var name = await server.CreateIsolatedDatabaseAsync();
        var fault = new CommitFault();
        await using var h = await SeedForDatabase(name,[fault]);
        var (board,maker,_,host,command) = await SetupInvoiceUse(h);
        await using var lifetime = host;
        await RegisterInvoiceUse(h,board.Ledger);
        h.Db.ChangeTracker.Clear();
        var owner = NativeMaster(h).ForProfessional("tax");
        var ap = new ApInvoiceService(h.Db,null!,new FinSequenceService(h.Db));
        Task<Guid> Current(CancellationToken token) => Task.FromResult(h.User);
        Task<FinMasterUseParticipantV1> Join() => owner.JoinConsumerAsync(ap,"AP_INPUT",maker.Context,Current,
            (_,_) => Task.CompletedTask,default);
        var notNative = await Assert.ThrowsAsync<OrderPriceCorrectionException>(Join);
        Assert.Equal("OWNER_PARTICIPANT_UNPROVEN",notNative.Message);
        var line = command.Lines[0];
        var v = await new GlAccountWorkflowStoreV1(h.Db,FinanceMasterRulesV1.Tax).Version(board.Ledger,line.RootId,line.ExpectedVersionId,default);
        FinMasterUseSubjectV1 Subject(FinMasterUseParticipantV1 p) => new(p.Scope,"SIM-USE","SIM-EFFECT",GlBusinessDay,
            "CNY","AP_INPUT",[new("line-1",line.RootId,new("FIN-MASTER",line.RootId,v.Id.ToString("D"),v.Digest,"FIN_MASTER_VERSION"),
                "AP_INPUT","INPUT","SIM-J","SIM-C")]);
        await using var other = server.ContextForDatabase(name,new TenantContext { CurrentTenantId=h.Tenant });
        FinMasterUseParticipantV1 first;
        FinancialSourceRefV1 oldIntent;
        await using (var outer = await h.Db.Database.BeginTransactionAsync())
        {
            first = await Join();
            var subject = Subject(first);
            oldIntent = await first.StageIntentAsync(subject,default);
            foreach (var changed in new[] { subject with { Currency="USD" }, subject with { BusinessDate=GlBusinessDay.AddDays(1) },
                subject with { Items=[subject.Items[0] with {ItemKey="line-2"}] } })
            {
                var wrong = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => first.EnlistAsync(oldIntent,changed,default));
                Assert.Equal("INTENT_SUBJECT_MISMATCH",wrong.Message);
            }
            var receipt = await first.EnlistAsync(oldIntent,subject,default);
            Assert.Single(receipt.Items);
            await using var competitor = await other.Database.BeginTransactionAsync();
            var foreign = new ApInvoiceService(other,null!,new FinSequenceService(other));
            Assert.Equal("DIFFERENT_OUTER_TRANSACTION",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                owner.JoinConsumerAsync(foreign,"AP_INPUT",maker.Context,Current,(_,_)=>Task.CompletedTask,default))).Message);
            var busy = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => GlAccountScopeGateV1.Enter(other,board.Ledger,true,default));
            Assert.Equal("TECHNICAL_RETRY",busy.Message);
            await GlAccountScopeGateV1.Enter(other,board.Ledger,false,default);
            var upgrade = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => GlAccountScopeGateV1.Enter(other,board.Ledger,true,default));
            Assert.Equal("FM_SCOPE_UPGRADE_DENIED",upgrade.Message);
            await competitor.RollbackAsync();
            var missing = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                first.FinalizeAsync(oldIntent,subject,receipt.ReceiptRef,Guid.NewGuid(),Guid.NewGuid(),default));
            Assert.Equal("CONSUMER_RESULT_UNPROVEN",missing.Message);
            // 消费者错误尝试提前提交，数据库延迟外键仍拦住孤儿。
            Assert.Equal("23503",(await Assert.ThrowsAsync<PostgresException>(()=>outer.CommitAsync())).SqlState);
        }
        Assert.Equal(new long[4],await UseCounts(h));
        await using (var next = await h.Db.Database.BeginTransactionAsync())
        {
            var current = await Join();
            Assert.Equal("DIFFERENT_OUTER_TRANSACTION",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                ()=>current.EnlistAsync(oldIntent,Subject(current),default))).Message);
            Assert.Equal("DIFFERENT_OUTER_TRANSACTION",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                ()=>first.StageIntentAsync(Subject(first),default))).Message);
            var intent = await current.StageIntentAsync(Subject(current),default);
            await current.EnlistAsync(intent,Subject(current),default);
            await next.RollbackAsync();
        }
        Assert.Equal(new long[4],await UseCounts(h));
        await using (var exclusive = await other.Database.BeginTransactionAsync())
        {
            await GlAccountScopeGateV1.Enter(other,board.Ledger,true,default);
            await GlReject(maker,InvoiceDrafts,command,HttpStatusCode.ServiceUnavailable,"TECHNICAL_RETRY");
            await exclusive.RollbackAsync();
        }
        await h.Db.Database.ExecuteSqlRawAsync("""
            CREATE SEQUENCE public.sim_fm15_attempt;
            CREATE FUNCTION public.sim_fm15_abort() RETURNS trigger LANGUAGE plpgsql AS $f$
            BEGIN IF nextval('public.sim_fm15_attempt')<=3 THEN RAISE EXCEPTION '模拟确定回滚' USING ERRCODE='40001'; END IF;
                RETURN NEW; END $f$;
            CREATE CONSTRAINT TRIGGER sim_fm15_abort AFTER INSERT ON cp6_fin_gl_v1.use_results DEFERRABLE INITIALLY DEFERRED
                FOR EACH ROW EXECUTE FUNCTION public.sim_fm15_abort();
            """);
        await GlReject(maker,InvoiceDrafts,command,HttpStatusCode.ServiceUnavailable,"TECHNICAL_RETRY");
        Assert.Equal(3L,await h.Db.Database.SqlQueryRaw<long>("""SELECT last_value AS "Value" FROM public.sim_fm15_attempt""").SingleAsync());
        Assert.Equal(new long[4],await UseCounts(h));
        fault.Armed=true;
        var unknown = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.CreateTaxInvoice(maker.Context,"ap",command,ap,null!,Current,default));
        Assert.Equal("IAM_OPERATION_UNKNOWN",unknown.Message);
        Assert.False(fault.Armed);
        var history = await maker.Read($"{InvoiceDrafts}/commands/{command.OperationRef:D}/master-uses");
        Assert.Equal("HISTORY_ONLY",history.GetProperty("kind").GetString());
        await maker.Write(InvoiceDrafts,command);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_fin_gl_v1.use_registrations SET enabled=false,revision=revision+1 WHERE tenant_id={h.Tenant} AND ledger_id={board.Ledger}
            """);
        await using (var recovery = await h.Db.Database.BeginTransactionAsync())
        {
            var participant = await Join();
            var subject = Subject(participant) with { UseKey=$"{command.OperationRef:N}/1",BusinessEffectKey=$"{command.BusinessEffectKey:N}/1" };
            var original = await participant.ReadOriginalAsync(subject,default);
            Assert.True(original?.Replayed);
            var intent = await participant.StageIntentAsync(subject,default);
            var replay = await participant.EnlistAsync(intent,subject,default);
            Assert.Equal(original!.ReceiptRef,replay.ReceiptRef);
            Assert.True(replay.Replayed);
            Assert.Equal("OPERATION_INPUT_CONFLICT",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                () => participant.StageIntentAsync(subject with { Currency="USD" },default))).Message);
            Assert.Equal("CONSUMER_REGISTRATION_UNPROVEN",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                () => participant.StageIntentAsync(subject with { UseKey="SIM-NEW" },default))).Message);
            await recovery.RollbackAsync();
        }
        Assert.Equal(new long[] {1,1,1,1},await UseCounts(h));
    }
}
