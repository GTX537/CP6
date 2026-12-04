using System.Net;
using System.Security.Cryptography;
using CP6.Core.Services.Pur;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP07_04_R1_rfq_group_http_keeps_original_bytes_when_po_projection_is_unreadable()
    {
        await using var h = await Seed();
        await RfqSetup(h);
        foreach (var action in new[] { "query", "source.read", "commercial.read", "command.read" })
            await GrantLegacyAuthorityAction(h, "pur-po", action);
        var root = Guid.Parse("1d00d4ca-508d-41d4-8d27-fa41fb57f917");
        var group = Guid.Parse("3d00d4ca-508d-41d4-8d27-fa41fb57f917");
        var basis = Guid.Parse("4d00d4ca-508d-41d4-8d27-fa41fb57f917");
        var digest = new string('4', 64);
        byte[] revisionBytes = [0, 0, 0, 0, 0, 0, 0, 1];
        var share = new RfqShare(new("PUR-PR", root.ToString("D"), "1"), root, basis, 1, "1.000000", "EA", "模拟来源");
        var body = RfqCommercialWire.CanonicalContent(new RfqProtectedBody(basis, group, digest, [share]), []);
        var original = RfqCommercialWire.Canonical(new { group });

        // 固定 RFQ 历史原件用于比较两套程序的原始 HTTP 响应。
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_rfq_v1.rfqs VALUES({h.Tenant},{root},'RFQ-WP07-04-R1',{h.User},{UseLegal},'BPA',NULL,'PROCUREMENT');
            INSERT INTO cp6_rfq_v1.records(tenant_id,id,rfq_id,kind,family,revision,creator,token,raw_body,content)
            VALUES({h.Tenant},{group},{root},'GROUP_CLAIM',{group},1,{h.User},{revisionBytes},{original},{body});
            INSERT INTO cp6_rfq_v1.group_bindings(tenant_id,selection_id,group_key,identity_body,token)
            VALUES({h.Tenant},{group},{group},{original},{revisionBytes});
            INSERT INTO cp6_rfq_v1.claim_bindings VALUES({h.Tenant},{group},{group});
            """);

        var reader = "rfq_projection_" + Guid.NewGuid().ToString("N");
        var loginProof = RandomNumberGenerator.GetHexString(48);
        await using var owner = await server.LocalCluster.OpenOwnerAsync(TenantManagementPostgresFixture.Database);
        Task<int> Grant(string sql) => CurrentPermissionPostgresFixture.Sql(owner, sql);
        await Grant($"""
            CREATE ROLE {reader} LOGIN PASSWORD '{loginProof}';
            GRANT USAGE ON SCHEMA public,cp6_rfq_v1,cp6_authentication_v1,cp6_platform_admin_guard_v1 TO {reader};
            GRANT SELECT ON ALL TABLES IN SCHEMA cp6_rfq_v1 TO {reader};
            GRANT SELECT ON ALL TABLES IN SCHEMA cp6_authentication_v1 TO {reader};
            GRANT SELECT, UPDATE ON cp6_platform_admin_guard_v1.root TO {reader};
            DO $grant$
            DECLARE name text;
            BEGIN
                FOR name IN SELECT tablename FROM pg_tables WHERE schemaname='public' AND left(tablename,4)='Sys_' LOOP
                    EXECUTE format('GRANT SELECT ON public.%I TO {reader}', name);
                END LOOP;
            END $grant$;
            """);

        var restricted = new NpgsqlConnectionStringBuilder(h.Db.Database.GetConnectionString()!)
        {
            Username = reader,
            Password = loginProof
        };
        await using var api = await AuthenticationApiProcess.Start(restricted.ConnectionString);
        Dictionary<string, string> session;
        // 临时成员权限仅用于在同一个测试进程中签发会话。撤组并验证后才发业务请求。
        await Grant($"GRANT fixture_owner TO {reader}");
        try { session = await Login(api, h); }
        finally { await Grant($"REVOKE fixture_owner FROM {reader}"); }

        await using var connection = new NpgsqlConnection(restricted.ConnectionString);
        await connection.OpenAsync();
        Assert.Equal(reader, await CurrentPermissionPostgresFixture.Scalar(connection, "SELECT current_user"));
        Assert.Equal(false, await CurrentPermissionPostgresFixture.Scalar(connection, "SELECT pg_has_role('fixture_owner','MEMBER')"));
        Assert.Equal(true, await CurrentPermissionPostgresFixture.Scalar(connection, "SELECT has_schema_privilege('cp6_rfq_v1','USAGE')"));
        Assert.Equal(false, await CurrentPermissionPostgresFixture.Scalar(connection, "SELECT has_schema_privilege('cp6_po_v1','USAGE')"));
        Assert.Equal(false, await CurrentPermissionPostgresFixture.Scalar(connection, """SELECT has_table_privilege('public."Pur_PurchaseOrder"','SELECT')"""));
        async Task<(HttpStatusCode Status, byte[] Body)> ReadGroup()
        {
            using var request = OperationsRequest(session, HttpMethod.Get, "api/pur/rfq/v1/groups/" + group.ToString("D"));
            using var response = await api.Send(request);
            return (response.StatusCode, await response.Content.ReadAsByteArrayAsync());
        }
        var held = await ReadGroup();
        Assert.Equal(HttpStatusCode.OK, held.Status);
        var heldJson = RfqJson(held.Body);
        Assert.Equal("CLAIMS_PROTECTED", heldJson.GetProperty("state").GetString());
        Assert.Equal("PENDING", heldJson.GetProperty("execution").GetString());
        Assert.Empty(heldJson.GetProperty("poLines").EnumerateArray());
        var heldHash = Convert.ToHexStringLower(SHA256.HashData(held.Body));
        // 主线 c7744bbe 的真实 HTTP 响应摘要。见 R1 基线原件 rfq-main.trx。
        Assert.Equal("62eb67ab9c7d8459618289531ed157408524a2589657171efd4ac1384e5aef77", heldHash);
        output.WriteLine("RFQ_R1_ORIGINAL_HTTP 200 " + heldHash);

        var order = Guid.NewGuid();
        var revision = Guid.NewGuid();
        var line = Guid.NewGuid();
        var receipt = RfqCommercialWire.Canonical(new { outcome = "SUCCEEDED", poLines = new[] { new { poId = order, poLineId = line } } });
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_po_v1.orders(tenant_id,id,po_no,creator,legal,site,mode,source_kind,creation_key,manifest_hash,initial_revision,supplier,currency)
            VALUES({h.Tenant},{order},'PO-WP07-04-R1',{h.User},{UseLegal},'BPA','SIMULATED','RFQ',{group},{digest},{revision},'模拟供应商','CNY');
            INSERT INTO cp6_po_v1.revisions(tenant_id,po_id,id,business_revision,content)
            VALUES({h.Tenant},{order},{revision},1,{original});
            INSERT INTO cp6_po_v1.events(tenant_id,po_id,revision_id,id,ordinal,kind,body)
            VALUES({h.Tenant},{order},{revision},{Guid.NewGuid()},1,'PO_CREATED',{receipt});
            INSERT INTO cp6_po_v1.site_access VALUES({h.Tenant},{h.User},{UseLegal},'BPA','SIMULATED',clock_timestamp()+interval '2 hours',NULL);
            """);
        var hidden = await ReadGroup();
        Assert.Equal(HttpStatusCode.OK, hidden.Status);
        Assert.Equal(held.Body, hidden.Body);
        output.WriteLine("RFQ_R1_HIDDEN_HTTP 200 " + Convert.ToHexStringLower(SHA256.HashData(hidden.Body)));

        await Grant($"GRANT USAGE ON SCHEMA cp6_po_v1 TO {reader}");
        var schemaOnly = await ReadGroup();
        Assert.Equal(HttpStatusCode.OK, schemaOnly.Status);
        Assert.Equal(held.Body, schemaOnly.Body);

        // 对照同一个订单。只在明确授予 PO 读权时返回已执行投影。
        await Grant($"GRANT SELECT ON ALL TABLES IN SCHEMA cp6_po_v1 TO {reader}");
        var visible = await ReadGroup();
        Assert.Equal(HttpStatusCode.OK, visible.Status);
        var view = RfqJson(visible.Body);
        Assert.Equal("SUCCEEDED", view.GetProperty("execution").GetString());
        Assert.True(view.GetProperty("executionTerminal").GetBoolean());
        Assert.Equal(order, Assert.Single(view.GetProperty("poLines").EnumerateArray()).GetProperty("poId").GetGuid());
    }
}
