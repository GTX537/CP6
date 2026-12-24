using CP6.Core.Persistence;
using CP6.Space.Application;
using CP6.Space.Domain;
using CP6.Space.Infrastructure;
using Dapper;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit.Abstractions;

namespace CP6.Space.IntegrationTests;

public sealed class SpaceS5AuthorizationBindingPostgreSqlTests(ITestOutputHelper output)
{
    private sealed record Execution(Guid TenantId, Guid ActorId) : ISpaceExecutionContext;

    [Fact]
    public void All_61_fields_and_78_paths_are_unique_and_match_the_serializable_contract()
    {
        foreach (var (resource, count, paths) in new[]
        {
            (SpaceResourceType.PublishedScene,35,50), (SpaceResourceType.Stock,11,11), (SpaceResourceType.Task,15,17)
        })
        {
            var fields = SpaceS5FieldMap.Fields(resource);
            Assert.Equal(count, fields.Count);
            Assert.Equal(paths, fields.SelectMany(f => f.Paths).Distinct().Count());
            Assert.Equal(SpacePortalFieldCatalog.All.Where(f => f.ResourceType == resource)
                .Select(f => f.FieldName).Order(), fields.Select(f => f.Name).Order());
        }
    }

    [SpaceMigrationFact(allowPostgreSql: true)]
    public async Task Forward_only_preserves_each_original_and_grants_only_direct_business_roles()
    {
        var database = await SpaceMigrationTestDatabase.OpenIfSelectedAsync(output, true)
            ?? throw new InvalidOperationException("要求独占的 PostgreSQL 迁移库。");
        Assert.Equal(DatabaseProvider.PostgreSql, database.Database.Provider);
        var tenant = Guid.NewGuid();
        var user = Guid.NewGuid();
        await using var db = database.CreateContext(new Execution(tenant, user), new SystemSpaceClock());
        await database.MigrateAsync(db, "20261220162000_SpaceFrozenWriteGateV1");
        var org = SpaceExternalOrganization.Create(tenant, SpaceExternalOrganizationType.Customer, "SIM", "模拟组织");
        var policy = SpaceFieldPolicy.Create(tenant, "模拟字段", org.Type, true);
        var now = DateTime.UtcNow;
        var grant = SpaceExternalGrant.Create(tenant, org.Id, Guid.NewGuid(), policy.Id, true, now.AddDays(-1), null,
            SpaceExternalGrantStatus.Active);
        db.AddRange(org, policy, grant, SpaceExternalMembership.Create(tenant, org.Id, user,
            SpaceExternalMembershipRole.Viewer, now.AddDays(-1), null, SpaceExternalMembershipStatus.Active, null, now),
            SpaceExternalGrantFloor.Create(tenant, grant.Id, Guid.NewGuid()),
            SpaceExternalGrantZone.Create(tenant, grant.Id, Guid.NewGuid()),
            SpaceExternalGrantObject.Create(tenant, grant.Id, "task", "SIM-1"),
            SpaceExternalGrantOwner.Create(tenant, grant.Id, "SIM"),
            SpaceFieldPolicyField.Create(tenant, policy.Id, SpaceFieldPolicyResourceType.Task, "taskId", SpaceFieldMaskingRule.None));
        await db.SaveChangesAsync();
        await using var sql = new NpgsqlConnection(database.ConnectionString);
        await sql.OpenAsync();
        string[] sources = ["ExternalOrganization","ExternalMembership","ExternalGrant","ExternalGrantFloor",
            "ExternalGrantZone","ExternalGrantObject","ExternalGrantOwner","FieldPolicy","FieldPolicyField"];
        async Task<string[]> Originals()
        {
            var hashes = new List<string>();
            foreach (var name in sources)
                hashes.Add(await sql.QuerySingleAsync<string>($"""
                    SELECT encode(sha256(convert_to(to_jsonb(s)::text,'UTF8')),'hex') FROM public."Space_{name}" s
                    """));
            return hashes.ToArray();
        }
        var before = await Originals();
        await sql.ExecuteAsync("""
            CREATE ROLE s5_direct NOLOGIN;
            CREATE ROLE s5_member LOGIN;
            CREATE ROLE s5_master NOLOGIN;
            GRANT s5_direct TO s5_member;
            GRANT SELECT ON public."Space_ExternalOrganization" TO s5_master;
            GRANT INSERT ON public."Space_ExternalGrant" TO s5_direct;
            GRANT SELECT ON public."Space_Model", public."Space_ModelVersion" TO s5_direct;
            ALTER DEFAULT PRIVILEGES GRANT SELECT ON TABLES TO s5_master;
            ALTER DEFAULT PRIVILEGES GRANT EXECUTE ON FUNCTIONS TO s5_member;
            """);
        foreach (var source in sources)
            await sql.ExecuteAsync($"""GRANT SELECT ON public."Space_{source}" TO s5_direct""");
        await database.MigrateAsync(db);
        Assert.Equal(before, await Originals());
        Assert.Equal(3, await sql.QuerySingleAsync<int>(
            "SELECT count(*) FROM cp6_space_s5_v1.hold(@tenant,@org)", new { tenant, org = org.Id }));
        Assert.Equal(0, await sql.QuerySingleAsync<int>("""
            WITH direct AS (
                SELECT a.grantee FROM pg_class c, aclexplode(c.relacl) a WHERE c.relnamespace='cp6_space_s5_v1'::regnamespace
                UNION SELECT a.grantee FROM pg_proc p, aclexplode(p.proacl) a WHERE p.pronamespace='cp6_space_s5_v1'::regnamespace
                UNION SELECT a.grantee FROM pg_namespace n, aclexplode(n.nspacl) a WHERE n.nspname='cp6_space_s5_v1'
                UNION SELECT a.grantee FROM pg_attribute c, aclexplode(c.attacl) a
                    WHERE c.attrelid IN ('cp6_space_s5_v1.bindings'::regclass,'cp6_space_s5_v1.binding_references'::regclass))
            SELECT count(*) FROM direct WHERE grantee IN (0,'s5_member'::regrole,'s5_master'::regrole)
            """));
        await sql.ExecuteAsync("""
            SET ROLE s5_member;
            SELECT * FROM cp6_space_s5_v1.hold_published(@tenant,ARRAY[]::uuid[]);
            INSERT INTO cp6_space_s5_v1.bindings
              (tenant_id,binding_id,actor_id,organization_id,membership_id,site_id,resource,purpose,original,content_digest,valid_until)
              SELECT tenant_id,binding_id,actor_id,organization_id,membership_id,site_id,resource,purpose,original,content_digest,valid_until
              FROM cp6_space_s5_v1.bindings WHERE false;
            INSERT INTO cp6_space_s5_v1.binding_references(tenant_id,binding_id,reference_id)
              SELECT tenant_id,binding_id,binding_id FROM cp6_space_s5_v1.bindings WHERE false;
            """, new { tenant });
        foreach (var statement in new[]
        {
            "DELETE FROM cp6_space_s5_v1.bindings WHERE false",
            "DELETE FROM cp6_space_s5_v1.binding_references WHERE false",
            "SELECT cp6_space_s5_v1.prune(@tenant,1)"
        })
        {
            var forbidden = await Assert.ThrowsAsync<PostgresException>(() => sql.ExecuteAsync(statement, new { tenant }));
            Assert.Equal("42501", forbidden.SqlState);
        }
        await sql.ExecuteAsync("""
            RESET ROLE;
            REVOKE s5_direct FROM s5_member;
            SET ROLE s5_member;
            """);
        var denied = await Assert.ThrowsAsync<PostgresException>(() =>
            sql.ExecuteAsync("SELECT * FROM cp6_space_s5_v1.bindings"));
        Assert.Equal("42501", denied.SqlState);
        await sql.ExecuteAsync("RESET ROLE");
        Assert.Equal(before, await Originals());
    }
}
