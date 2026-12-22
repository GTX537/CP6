using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Entity.DomainModels.Plm;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Tests.Plm;

[Collection("TenantManagementPostgres")]
public sealed class TechnicalReleaseMigrationTests(TenantManagementPostgresFixture server)
{
    [CurrentPermissionPostgresFact]
    public async Task Wp0534_forward_direct_grants_and_platform_outbox_rollback()
    {
        const string target = "20261220221500_TechnicalReleaseDeliveryV1";
        var tenant = new TenantContext { CurrentTenantId = Guid.NewGuid() };
        await using var installed = server.Context(tenant);
        var previous = installed.Database.GetMigrations().TakeWhile(m => m != target).Last();
        var isolated = await server.CreateIsolatedDatabaseAsync(previous);
        await using var db = server.ContextForDatabase(isolated, tenant);
        await using var connection = await server.LocalCluster.OpenOwnerAsync(isolated);
        var suffix = Guid.NewGuid().ToString("N");
        var writer = "rel_writer_" + suffix;
        var member = "rel_member_" + suffix;
        var master = "rel_master_" + suffix;
        async Task Execute(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
        Task<string[]> Originals() => db.Database.SqlQueryRaw<string>("""
            SELECT encode(sha256(convert_to(to_jsonb(o)::text,'UTF8')),'hex') AS "Value"
            FROM cp6_main_owner_v1.operations o ORDER BY o.operation_id
            """).ToArrayAsync();
        await Execute($"""
            CREATE ROLE {writer} NOLOGIN; CREATE ROLE {master} NOLOGIN; CREATE ROLE {member} LOGIN;
            GRANT {writer} TO {member};
            GRANT USAGE ON SCHEMA cp6_main_owner_v1 TO {writer},{master};
            GRANT SELECT ON cp6_main_owner_v1.release_use_versions,public."T_WorkOrder" TO {writer},{master};
            GRANT SELECT,INSERT ON cp6_main_owner_v1.operations TO {writer};
            ALTER DEFAULT PRIVILEGES GRANT SELECT,INSERT,UPDATE ON TABLES TO {member};
            INSERT INTO cp6_main_owner_v1.operations(tenant_id,owner,operation_id,actor_id,contract,state,result_bytes,object_ids,audit_json)
              SELECT gen_random_uuid(),'ISOLATED',gen_random_uuid(),gen_random_uuid(),'ORIGINAL','CLOSED',
                convert_to(n::text,'UTF8'),ARRAY[]::uuid[],jsonb_build_object() FROM generate_series(1,2) n;
            """);
        var before = await Originals();
        Assert.True(before.Length >= 2);
        await db.GetService<IMigrator>().MigrateAsync(target);
        Assert.Equal(before, await Originals());
        Assert.Equal(0, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
            WHERE c.relnamespace='cp6_main_owner_v1'::regnamespace AND c.relname LIKE 'technical_%'
              AND (a.grantee=0 OR a.grantee IN (SELECT oid FROM pg_roles WHERE rolname={member} OR rolname={master}))
            """).SingleAsync());
        // 由隔离库原命令写者准备外键。组成员只验证三张新增表，不扩展认证触发器所需的旧权限。
        await Execute("""
            INSERT INTO cp6_main_owner_v1.operations(tenant_id,owner,operation_id,actor_id,contract,state,result_bytes,object_ids,audit_json)
            VALUES(gen_random_uuid(),'Main.Plm.TechnicalRelease.v1',gen_random_uuid(),gen_random_uuid(),
                'Main.Plm.TechnicalRelease.v1','CLOSED',convert_to(jsonb_build_object('test',true)::text,'UTF8'),
                ARRAY[]::uuid[],jsonb_build_object());
            """);
        await Execute($"SET ROLE {member}");
        try
        {
            await Execute("""
                SELECT FROM cp6_main_owner_v1.technical_dispatch_links;
                SELECT FROM cp6_main_owner_v1.technical_messages;
                INSERT INTO cp6_main_owner_v1.technical_releases(environment_id,tenant_id,release_id,revision,operation_id,result_digest)
                    SELECT gen_random_uuid(),tenant_id,gen_random_uuid(),1,operation_id,repeat('a',64)
                    FROM cp6_main_owner_v1.operations WHERE owner='Main.Plm.TechnicalRelease.v1';
                SELECT FROM cp6_main_owner_v1.technical_releases;
                """);
        }
        finally { await Execute("RESET ROLE"); }
        await Execute($"REVOKE {writer} FROM {member}; SET ROLE {member}");
        try
        {
            foreach (var table in new[] { "technical_releases", "technical_dispatch_links", "technical_messages" })
                Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() =>
                    Execute($"SELECT FROM cp6_main_owner_v1.{table}"))).SqlState);
        }
        finally { await Execute("RESET ROLE"); }

        // 结构探针仅使用隔离数据，不作为正式签发依据。第二目标违反唯一约束应撤回整笔写入。
        var n = Sample(tenant.CurrentTenantId);
        var id = Guid.NewGuid();
        var duplicate = n with { TargetId = Guid.NewGuid() };
        var revision = new TechnicalReleaseRevisionV1(id, n.ReleaseId, 1, null, n.Reason, Guid.NewGuid(),
            DateTimeOffset.UtcNow, [], [n, duplicate], []);
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            await new MainOwnerOperationJournalV1(db).Store(n.Sender, n.Sender, id, revision.Issuer,
                Encode(n), revision, [n.Scope.RootId], new { test = "隔离结构探针" }, default);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_main_owner_v1.technical_releases(environment_id,tenant_id,release_id,revision,operation_id,result_digest)
                  VALUES({n.Scope.EnvironmentId},{tenant.CurrentTenantId},{n.ReleaseId},1,{id},{Digest(Encode(revision))})
                """);
            await TechnicalReleaseOutboxV1.Enqueue(db, revision with { Targets = [n] }, default);
            Assert.Equal(Encode(n), await TechnicalReleaseOutboxV1.Original(db, id, n, default));
            var error = await Assert.ThrowsAsync<DbUpdateException>(() =>
                TechnicalReleaseOutboxV1.Enqueue(db, revision with { Targets = [duplicate] }, default));
            Assert.Equal("23505", Assert.IsType<PostgresException>(error.GetBaseException()).SqlState);
            await tx.RollbackAsync();
        }
        Assert.Equal(0, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_main_owner_v1.operations WHERE operation_id={id}
            """).SingleAsync());
        Assert.Equal(0, await db.Database.SqlQueryRaw<int>("""
            SELECT count(*)::int AS "Value" FROM cp6_main_owner_v1.technical_messages
            """).SingleAsync());
    }

    private static WorkOrderTechnicalNoticeV1 Sample(Guid tenant)
    {
        var digest = new string('a', 64);
        var reference = new ReleaseUseRef("Main.Plm.UseAuthorization.v1", Guid.NewGuid(), "3", digest);
        var scope = new WorkOrderTechnicalScopeV1(tenant, Guid.NewGuid(), "DEMO", Guid.NewGuid(),
            new("Main.Mes.WorkOrderSnapshot.v1", Guid.NewGuid(), "1", digest), Guid.NewGuid(), digest,
            reference with { Owner = "Main.Space.Site" }, reference with { Owner = "Main.Plm.EngineeringBaseline.v1" },
            digest, reference, new(reference, "DEMO", reference, digest), "TRIAL", reference,
            new(Guid.NewGuid(), 1, digest), "0", "2", "件");
        return WorkOrderTechnicalNoticeV1.Create(Guid.NewGuid(), 1, Guid.NewGuid(), 1, Guid.NewGuid(), scope,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(10), "ROUTING_DOCUMENTS", "隔离合同样本");
    }

    [Fact]
    public void Wp0534_closed_identity_namespace_scope_and_successor_contract()
    {
        var n = Sample(Guid.NewGuid());
        var s = n.Scope;
        var target = new TechnicalReleaseTargetV1(s.RootId, s.Snapshot.Id, s.Snapshot.Digest, s.DispatchId,
            s.Authorization, s.Site, n.From, n.Until, n.Requirements);
        var command = new TechnicalReleaseCommandV1(Guid.NewGuid(), n.ReleaseId, 0, s.Baseline, s.ManifestDigest,
            s.Purpose, n.Reason, [target]);
        var wire = JsonSerializer.Serialize(command).Replace(s.RootId.ToString("D"), s.RootId.ToString("D").ToUpperInvariant());
        Assert.Equal(target, TechnicalReleaseDeliveryService.Normalize(JsonSerializer.Deserialize<TechnicalReleaseCommandV1>(wire)!).Targets[0]);
        foreach (var bad in new[] { s.Authorization with { Owner = null! }, s.Authorization with { Owner = "" },
            s.Authorization with { Owner = "Other.Owner" }, s.Authorization with { Id = Guid.Empty },
            s.Authorization with { Version = "4" }, s.Authorization with { Digest = new string('b', 64) } })
            Assert.Throws<OrderPriceCorrectionException>(() =>
                TechnicalReleaseDeliveryService.MatchTarget(command, target with { Authorization = bad }, s));
        var missing = wire.Replace("\"Owner\":\"Main.Plm.UseAuthorization.v1\",", "");
        Assert.Throws<OrderPriceCorrectionException>(() =>
            TechnicalReleaseDeliveryService.Normalize(JsonSerializer.Deserialize<TechnicalReleaseCommandV1>(missing)!));
        foreach (var invalid in new[] { n with { Contract = "H45" }, n with { Sender = "Main.Sales" },
            n with { Adoption = n.Adoption with { Required = false } }, n with { ScopeVersion = 2 } })
            Assert.Throws<OrderPriceCorrectionException>(() => WorkOrderTechnicalNoticeV1.Decode(Encode(invalid)));
        var b = Sample(s.TenantId);
        var r = new TechnicalReleaseRevisionV1(command.OperationId, n.ReleaseId, 1, null, n.Reason,
            Guid.NewGuid(), DateTimeOffset.UtcNow, [], [n, b with { ReleaseId = n.ReleaseId }], []);
        var changed = command with { OperationId = Guid.NewGuid(), ExpectedRevision = 1 };
        var next = TechnicalReleaseDeliveryService.Successor(changed, new Dictionary<Guid, WorkOrderTechnicalScopeV1>
            { [s.RootId] = s }, r, r.Issuer, DateTimeOffset.UtcNow, []);
        Assert.Equal(b.DeliveryId, Assert.Single(next.Outstanding).DeliveryId);
        Assert.Equal(2, r.Targets.Length);
        Assert.Equal(n.TargetId, Assert.Single(next.Targets).TargetId);
        Assert.NotEqual(n.DeliveryId, next.Targets[0].DeliveryId);
    }
}
