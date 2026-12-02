using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Fm15_use_grants_follow_direct_source_groups_and_their_membership()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261129114500_IterationReviewNativeIdentities");
        await using var h = await SeedForDatabase(database);
        var runtime = new NpgsqlConnectionStringBuilder(await ForwardFinanceLogin(h));
        var migrator = h.Db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261202030000_FxBusinessUseV1");
        await using var admin = new NpgsqlConnection(h.Db.Database.GetConnectionString());
        await admin.OpenAsync();

        var suffix = Guid.NewGuid().ToString("N");
        var versions = "fm_versions_" + suffix;
        var journal = "fm_journal_" + suffix;
        var splitMember = "fm_split_" + suffix;
        var tablesOnly = "fm_tables_" + suffix;
        var partialWriter = "fm_partial_" + suffix;
        var readerGroup = "fm_readers_" + suffix;
        var readerLogin = "fm_reader_" + suffix;
        var writerGroup = runtime.Username!;
        var writerLogin = "fm_writer_" + suffix;
        var reader = new NpgsqlConnectionStringBuilder(runtime.ConnectionString) {
            Username=readerLogin, Password=Guid.NewGuid().ToString("N")
        };
        runtime.Username = writerLogin;
        async Task Execute(string sql)
        {
            await using var statement = new NpgsqlCommand(sql,admin);
            await statement.ExecuteNonQueryAsync();
        }
        // 先分配旧权限，再前滚。业务进程实际登录写组成员，读组成员另行登录。
        await Execute($"""
            ALTER ROLE {writerGroup} NOLOGIN;
            CREATE ROLE {writerLogin} LOGIN INHERIT PASSWORD '{runtime.Password}';
            CREATE ROLE {readerLogin} LOGIN INHERIT PASSWORD '{reader.Password}';
            CREATE ROLE {versions} NOLOGIN;
            CREATE ROLE {journal} NOLOGIN;
            CREATE ROLE {readerGroup} NOLOGIN;
            CREATE ROLE {partialWriter} NOLOGIN;
            CREATE ROLE {tablesOnly} NOLOGIN;
            CREATE ROLE {splitMember} INHERIT;
            GRANT USAGE ON SCHEMA cp6_fin_gl_v1 TO {versions}, {readerGroup}, {partialWriter};
            GRANT USAGE ON SCHEMA cp6_main_owner_v1 TO {journal}, {readerGroup}, {partialWriter};
            GRANT USAGE ON SCHEMA public TO {journal}, {partialWriter};
            GRANT SELECT ON cp6_fin_gl_v1.versions TO {versions}, {readerGroup}, {partialWriter}, {tablesOnly};
            GRANT SELECT ON cp6_main_owner_v1.operations TO {journal}, {readerGroup}, {partialWriter}, {tablesOnly};
            GRANT INSERT ON cp6_main_owner_v1.operations TO {journal}, {partialWriter}, {tablesOnly};
            GRANT SELECT ON public."Fin_GlAccount" TO {journal}, {partialWriter}, {tablesOnly};
            GRANT INSERT ON cp6_fin_gl_v1.versions TO {versions}, {tablesOnly};
            GRANT SELECT ON cp6_fin_gl_v1.center_sources TO {versions}, {tablesOnly};
            GRANT {versions}, {journal} TO {splitMember}, {tablesOnly};
            GRANT {versions} TO {partialWriter}, {readerLogin}, {writerLogin};
            GRANT {journal} TO {readerGroup};
            GRANT {readerGroup} TO {readerLogin};
            GRANT {writerGroup} TO {writerLogin};
            -- 登录触发器临时写 IAM 修订，ProfessionalBoard 在登录后从该登录撤权。
            REVOKE INSERT,UPDATE,DELETE ON cp6_authentication_v1.identity_admission_revisions FROM {writerGroup};
            GRANT INSERT,UPDATE,DELETE ON cp6_authentication_v1.identity_admission_revisions TO {writerLogin};
            """);
        await migrator.MigrateAsync();

        async Task CheckRole(string role, string[] read, string[] write, bool pinScope, bool pinCenter)
        {
            await Execute($"SET ROLE {role}");
            await AssertFinanceUseGrants(admin,read,write);
            await using var pins = new NpgsqlCommand("""
                SELECT has_function_privilege('cp6_fin_gl_v1.pin_use_scope(uuid,uuid)','EXECUTE')=@scope
                   AND has_function_privilege('cp6_fin_gl_v1.pin_center_source(uuid,uuid,text,uuid)','EXECUTE')=@center
                """,admin);
            pins.Parameters.AddWithValue("scope",pinScope);
            pins.Parameters.AddWithValue("center",pinCenter);
            Assert.Equal(true,await pins.ExecuteScalarAsync());
            await Execute("RESET ROLE");
        }
        async Task CheckSplitSources(bool canReadJournal)
        {
            await using var query = new NpgsqlCommand("""
                SELECT has_schema_privilege(@member,'cp6_fin_gl_v1','USAGE')
                   AND has_table_privilege(@member,'cp6_fin_gl_v1.versions','SELECT')
                   AND (has_schema_privilege(@member,'cp6_main_owner_v1','USAGE')
                       AND has_table_privilege(@member,'cp6_main_owner_v1.operations','SELECT'))=@journal
                """,admin);
            query.Parameters.AddWithValue("member",splitMember);
            query.Parameters.AddWithValue("journal",canReadJournal);
            Assert.Equal(true,await query.ExecuteScalarAsync());
        }
        await CheckSplitSources(true);
        await CheckRole(splitMember,[],[],false,false);
        await Execute($"REVOKE {journal} FROM {splitMember}");
        await CheckSplitSources(false);
        await CheckRole(splitMember,[],[],false,false);
        await CheckRole(tablesOnly,[],[],false,false);
        await CheckRole(partialWriter,[..FinanceUseHistoryTables,"legacy_gl_decisions"],FinanceUseWriteTables,true,false);
        await CheckRole(readerLogin,FinanceUseHistoryTables,[],true,false);
        await CheckRole(writerLogin,[..FinanceUseHistoryTables,"legacy_gl_decisions"],
            [..FinanceUseWriteTables,"legacy_gl_candidates"],true,true);

        // 同时检查九表和五个函数的原始 ACL，PUBLIC 和三个纯成员都不能留下直接授权。
        await using var acl = new NpgsqlCommand("""
            WITH object_acl AS (
                SELECT a.grantee FROM pg_class c CROSS JOIN LATERAL aclexplode(coalesce(c.relacl,acldefault('r',c.relowner))) a
                WHERE c.relnamespace='cp6_fin_gl_v1'::regnamespace AND c.relname=ANY(@tables)
                UNION ALL
                SELECT a.grantee FROM pg_proc p CROSS JOIN LATERAL aclexplode(coalesce(p.proacl,acldefault('f',p.proowner))) a
                WHERE p.pronamespace='cp6_fin_gl_v1'::regnamespace AND p.proname IN
                    ('pin_use_scope','pin_center_source','require_use_transaction','guard_use_registration','master_scope_writer')
            )
            SELECT count(*) FROM object_acl WHERE grantee=0 OR grantee IN (SELECT oid FROM pg_roles WHERE rolname=ANY(@members))
            """,admin);
        var tables = FinanceUseHistoryTables.Concat(FinanceUseWriteTables)
            .Concat(["legacy_gl_candidates","legacy_gl_decisions","use_scope_fences"]).Distinct().ToArray();
        acl.Parameters.AddWithValue("tables",tables);
        acl.Parameters.AddWithValue("members",new[] {splitMember,readerLogin,writerLogin});
        var residual = (long)(await acl.ExecuteScalarAsync())!;
        Assert.Equal(0L,residual);

        var (board,maker,_,host,baseCommand) = await SetupInvoiceUse(h,runtime.ConnectionString);
        await using var lifetime = host;
        await RegisterInvoiceUse(h,board.Ledger);
        var line = baseCommand.Lines[0];
        var command = baseCommand with { Lines=Enumerable.Repeat(line,65).ToArray() };
        var saved = await maker.Write(InvoiceDrafts,command);
        var history = $"{InvoiceDrafts}/commands/{command.OperationRef:D}/master-uses";
        var adopted = await maker.Read(history);
        var batchSizes = adopted.GetProperty("batches").EnumerateArray().Select(b => b.GetProperty("items").GetArrayLength()).ToArray();
        Assert.Equal(new[] {64,1},batchSizes);
        var invoiceReceipts = saved.GetProperty("masterUseReceipts").EnumerateArray()
            .Select(r => Assert.IsType<string>(r.GetProperty("digest").GetString())).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(2,invoiceReceipts.Length);
        await GlStep(maker,line.RootId,"suspend");
        await GlStep(maker,line.RootId,"retire");
        Assert.Equal(adopted.GetRawText(),(await maker.Read(history)).GetRawText());

        await using var readConnection = new NpgsqlConnection(reader.ConnectionString);
        await readConnection.OpenAsync();
        await using var receipts = new NpgsqlCommand("""
            SELECT array_agg(encode(sha256(convert_to('UseReceiptBody' || chr(10) || r.body,'UTF8')),'hex'))
            FROM cp6_fin_gl_v1.use_receipts r JOIN cp6_fin_gl_v1.use_results f USING(tenant_id,ledger_id,id,uow)
            JOIN cp6_main_owner_v1.operations j ON (j.tenant_id,j.owner,j.operation_id)=(f.tenant_id,f.journal_owner,f.operation_id)
            WHERE j.tenant_id=@tenant AND j.actor_id=@actor AND j.operation_id=@operation AND f.object_id=@invoice
              AND f.object_id=ANY(j.object_ids)
            """,readConnection);
        receipts.Parameters.AddWithValue("tenant",h.Tenant);
        receipts.Parameters.AddWithValue("actor",h.User);
        receipts.Parameters.AddWithValue("operation",command.OperationRef);
        receipts.Parameters.AddWithValue("invoice",saved.GetProperty("invoiceId").GetGuid());
        var retiredReceipts = Assert.IsType<string[]>(await receipts.ExecuteScalarAsync());
        Assert.Equal(invoiceReceipts,retiredReceipts.Order(StringComparer.Ordinal));

        await Execute($"REVOKE {writerGroup} FROM {writerLogin}; REVOKE {readerGroup} FROM {readerLogin}");
        await CheckRole(writerLogin,[],[],false,false);
        await AssertFinanceUseGrants(readConnection,[],[]);
        await DeviceEvidence("wp11-04-r2-role-inheritance.json",new { tables,batchSizes,invoiceReceipts,retiredReceipts,
            publicAndMemberDirectGrants=residual,splitMemberSelectAfterRevoke=0,readerAndWriterRevoked=true });
    }
}
