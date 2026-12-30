using CP6.Space.Application;
using CP6.Space.Domain;
using CP6.Space.Infrastructure;
using Dapper;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit.Abstractions;

namespace CP6.Space.IntegrationTests;

public sealed class SpacePublicationFreezePostgreSqlTests(ITestOutputHelper output)
{
    private sealed record Execution(Guid TenantId, Guid ActorId) : ISpaceExecutionContext;

    [SpaceMigrationFact(allowPostgreSql: true)]
    public async Task Reservation_acl_history_rollback_and_abandonment_are_permanent()
    {
        var database = await SpaceMigrationTestDatabase.OpenIfSelectedAsync(output, true)
            ?? throw new InvalidOperationException("须使用本轮隔离的 PostgreSQL 数据库。");
        var actor = new Execution(Guid.NewGuid(), Guid.NewGuid());
        await using var db = database.CreateContext(actor, new SystemSpaceClock());
        await database.MigrateAsync(db, "20261223090000_SpaceS5AuthorizationV1");
        var model = SpaceModel.Create(actor.TenantId, Guid.NewGuid());
        var draft = SpaceModelVersion.CreateDraft(actor.TenantId, model.Id, 1, "预留测试");
        db.AddRange(model, draft);
        await db.SaveChangesAsync();
        await using var sql = new NpgsqlConnection(database.ConnectionString);
        await sql.OpenAsync();
        async Task<string[]> Originals() => (await sql.QueryAsync<string>("""
            SELECT encode(sha256(convert_to(to_jsonb(m)::text,'UTF8')),'hex') FROM public."Space_Model" m
            UNION ALL SELECT encode(sha256(convert_to(to_jsonb(v)::text,'UTF8')),'hex') FROM public."Space_ModelVersion" v
            UNION ALL SELECT encode(sha256(convert_to(to_jsonb(h)::text,'UTF8')),'hex') FROM cp6_space_gate_v1.heads h
            """)).ToArray();
        var originals = await Originals();
        Assert.Equal(3, originals.Length);
        await sql.ExecuteAsync("""
            CREATE ROLE wp1308_writer NOLOGIN;
            CREATE ROLE wp1308_member LOGIN;
            CREATE ROLE wp1308_version NOLOGIN;
            GRANT wp1308_writer TO wp1308_member;
            GRANT USAGE ON SCHEMA cp6_space_gate_v1 TO wp1308_writer,wp1308_version;
            GRANT SELECT,INSERT ON cp6_space_gate_v1.bindings TO wp1308_writer;
            GRANT SELECT ON public."Space_ModelVersion" TO wp1308_version;
            ALTER DEFAULT PRIVILEGES GRANT SELECT ON TABLES TO wp1308_member;
            ALTER DEFAULT PRIVILEGES GRANT EXECUTE ON FUNCTIONS TO wp1308_member;
            ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS TO wp1308_member;
            """);
        await database.MigrateAsync(db);
        await database.MigrateAsync(db);
        Assert.Equal(originals, await Originals());
        Assert.Equal(new[] { "20261002161945_PostgreSqlSpaceBaselineV1", "20261216030100_SpaceWarehouseFencesV1",
            "20261220162000_SpaceFrozenWriteGateV1", "20261223090000_SpaceS5AuthorizationV1",
            "20261225010000_SpacePublicationFreezeV1", "20261226010000_SpacePublicationSealV1",
            "20270110110000_SpacePublicationDeliveryV1", "20270113100000_SpacePublicationActivationV1",
            "20270114100000_SpacePublicationTransportV1" },
            (await db.Database.GetAppliedMigrationsAsync()).ToArray());
        Assert.False(await sql.QuerySingleAsync<bool>("""
            SELECT EXISTS(
              SELECT FROM pg_class c,LATERAL aclexplode(c.relacl) a
                WHERE c.relnamespace='cp6_space_publication_v1'::regnamespace AND a.grantee IN (0,'wp1308_member'::regrole)
              UNION ALL SELECT FROM pg_proc p,LATERAL aclexplode(p.proacl) a
                WHERE p.pronamespace='cp6_space_publication_v1'::regnamespace AND a.grantee IN (0,'wp1308_member'::regrole)
              UNION ALL SELECT FROM pg_namespace n,LATERAL aclexplode(n.nspacl) a
                WHERE n.nspname='cp6_space_publication_v1' AND a.grantee IN (0,'wp1308_member'::regrole))
            """));
        const string insert = """
            INSERT INTO cp6_space_publication_v1.reservations
              (tenant_id,model_id,site_id,version_id,publication_id,reservation_id,actor_id,content_revision,preview_digest)
            VALUES (@TenantId,@ModelId,@SiteId,@VersionId,@Publication,@Reservation,@ActorId,0,repeat('a',64))
            """;
        var args = new { actor.TenantId, actor.ActorId, model.SiteId, ModelId = model.Id, VersionId = draft.Id,
            Publication = Guid.NewGuid(), Reservation = Guid.NewGuid() };
        const string count = "SELECT count(*) FROM cp6_space_publication_v1.reservations";
        await sql.ExecuteAsync("SET ROLE wp1308_member");
        string[] sealedTables = ["seals", "targets", "source_refs", "commands", "outbox", "deliveries", "delivery_attempts"];
        foreach (var table in sealedTables)
        {
            var name = "cp6_space_publication_v1." + table;
            Assert.Equal(0, await sql.ExecuteScalarAsync<int>("SELECT count(*) FROM " + name));
            Assert.True(await sql.ExecuteScalarAsync<bool>("SELECT has_any_column_privilege(@name,'INSERT')", new { name }));
            Assert.False(await sql.ExecuteScalarAsync<bool>("SELECT has_column_privilege(@name,'recorded_xact','INSERT')", new { name }));
        }
        await using (var tx = await sql.BeginTransactionAsync())
        {
            await sql.ExecuteAsync("SAVEPOINT probe", transaction: tx);
            await sql.ExecuteAsync(insert, args, tx);
            Assert.Equal(0, await sql.ExecuteScalarAsync<int>(count +
                " WHERE recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned()", transaction: tx));
            Assert.Equal(0, await db.Database.SqlQueryRaw<int>(
                """SELECT count(*)::int AS "Value" FROM cp6_space_publication_v1.reservations""").SingleAsync());
            await tx.RollbackAsync();
        }
        Assert.Equal(0, await sql.ExecuteScalarAsync<int>(count));
        await sql.ExecuteAsync(insert, args);
        Assert.Equal(1, await sql.ExecuteScalarAsync<int>(count));
        await sql.ExecuteAsync("RESET ROLE; REVOKE wp1308_writer FROM wp1308_member");
        foreach (var role in new[] { "wp1308_member", "wp1308_version" })
        {
            await sql.ExecuteAsync("SET ROLE " + role);
            Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() => sql.ExecuteAsync(count))).SqlState);
            foreach (var table in sealedTables)
                Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() =>
                    sql.ExecuteAsync("SELECT * FROM cp6_space_publication_v1." + table))).SqlState);
            await sql.ExecuteAsync("RESET ROLE");
        }
        await sql.ExecuteAsync("""UPDATE public."Space_ModelVersion" SET "Status"=9 WHERE "Id"=@VersionId""", args);
        Assert.Equal(args.Publication, await sql.QuerySingleAsync<Guid>(
            "SELECT publication_id FROM cp6_space_publication_v1.reservations WHERE abandoned_at IS NOT NULL"));
        foreach (var statement in new[] { "UPDATE cp6_space_publication_v1.reservations SET abandoned_at=NULL",
            "DELETE FROM cp6_space_publication_v1.reservations", "TRUNCATE cp6_space_publication_v1.reservations CASCADE" })
            Assert.Equal("23514", (await Assert.ThrowsAsync<PostgresException>(() => sql.ExecuteAsync(statement))).SqlState);
        Assert.Equal(1, await sql.ExecuteScalarAsync<int>(count));
        foreach (var table in sealedTables)
            foreach (var action in new[] { "DELETE FROM ", "TRUNCATE " })
                Assert.Equal("23514", (await Assert.ThrowsAsync<PostgresException>(() =>
                    sql.ExecuteAsync(action + "cp6_space_publication_v1." + table +
                        (action == "TRUNCATE " ? " CASCADE" : "")))).SqlState);
    }
}
