using System.Security.Cryptography;
using System.Text;
using CP6.Core.EFDbContext;
using CP6.Core.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Persistence;

public sealed class OrderCatalogFixture(CurrentPermissionPostgresFixture server) : IAsyncLifetime
{
    private readonly Guid tenant = Guid.NewGuid();
    private readonly string database = "order_catalog_" + Guid.NewGuid().ToString("N");

    public async Task InitializeAsync()
    {
        if (!CurrentPermissionPostgresFactAttribute.Selected) return;
        await using var admin = await server.OpenOwnerAsync("postgres");
        await CurrentPermissionPostgresFixture.Sql(admin, $"CREATE DATABASE {database}");
        await using var connection = await Open();
        var storage = new DatabaseOptions(DatabaseProvider.PostgreSql);
        var profile = DatabaseMigrationProfile.For(storage, DatabaseContextKind.Core);
        var options = DatabaseContextOptions.Configure(new DbContextOptionsBuilder<CP6Context>(), storage, connection,
            profile.MigrationsAssembly, profile.HistoryTable, profile.HistorySchema);
        await using var db = new CP6Context(options.Options);
        db.Database.SetCommandTimeout(120);
        await db.Database.MigrateAsync();
        db.Orders.Add(new() { TenantId = tenant, WebOrderNo = "SO-1", OrderType = "10", CustomerCd = "C1" });
        db.OrderDetails.Add(new() { TenantId = tenant, WebOrderNo = "SO-1", WebOrderDetailNo = 1, ProductCd = "P1" });
        db.Quotations.Add(new() { TenantId = tenant, QtnNo = "Q1", BaseCd = "B1", StaffCd = "S1", CustomerCd = "C1" });
        db.QuotationCalcs.Add(new() { TenantId = tenant, QtnNo = "Q1", QtnCalcNo = "QC1" });
        db.QuotationDetails.Add(new() { TenantId = tenant, QtnNo = "Q1", DetailNo = 1 });
        await db.SaveChangesAsync();
    }

    public Task<NpgsqlConnection> Open() => server.OpenOwnerAsync(database, "public");
    public Task DisposeAsync() => Task.CompletedTask;
}

[Collection("CurrentPermissionPostgres")]
public sealed class OrderCatalogPostgreSqlTests(OrderCatalogFixture fixture) : IClassFixture<OrderCatalogFixture>
{
    // 只使用上方新库和固定清单中的标识符。每个同名异义反例均回滚，并在事务外比对原数据。
    private async Task Probe(Func<NpgsqlConnection, Task> action)
    {
        await using var db = await fixture.Open();
        var before = await Digest(db);
        await using (var transaction = await db.BeginTransactionAsync())
        {
            await action(db);
            await transaction.RollbackAsync();
        }
        Assert.Equal(before, await Digest(db));
    }

    private static async Task<byte[]> Digest(NpgsqlConnection db)
    {
        const string sql = """
            SELECT jsonb_build_array((SELECT jsonb_agg(o ORDER BY "Id") FROM public."T_Order" o),
                (SELECT jsonb_agg(d ORDER BY "Id") FROM public."T_OrderDetail" d),
                (SELECT jsonb_agg(q ORDER BY "Id") FROM public."T_Quotation" q),
                (SELECT jsonb_agg(c ORDER BY "Id") FROM public."T_QuotationCalc" c),
                (SELECT jsonb_agg(l ORDER BY "Id") FROM public."T_QuotationDetail" l))::text
            """;
        var rows = Assert.IsType<string>(await CurrentPermissionPostgresFixture.Scalar(db, sql));
        return SHA256.HashData(Encoding.UTF8.GetBytes(rows));
    }

    [CurrentPermissionPostgresFact] public Task Foreign_key_detail() => ForeignKey(0);
    [CurrentPermissionPostgresFact] public Task Foreign_key_material() => ForeignKey(1);
    [CurrentPermissionPostgresFact] public Task Foreign_key_process() => ForeignKey(2);
    [CurrentPermissionPostgresFact] public Task Foreign_key_note() => ForeignKey(3);

    private Task ForeignKey(int ordinal) => Probe(async db =>
    {
        var row = OrderModelForeignKeyRepairTests.MissingForeignKeys.ElementAt(ordinal);
        var table = (string)row[0];
        var name = OrderModelForeignKeyRepairTests.ConstraintName(table, (string)row[1]);
        var principal = (string)row[2];
        var columns = (string[])row[3];
        const string sql = """
            SELECT EXISTS (
              SELECT FROM pg_catalog.pg_constraint c
              WHERE c.conrelid = to_regclass(format('public.%I', $1::text)) AND c.conname = $2
                AND c.confrelid = to_regclass(format('public.%I', $3::text)) AND c.contype = 'f'
                AND c.convalidated AND NOT c.condeferrable AND c.confdeltype = 'c' AND c.confupdtype = 'a'
                AND NOT EXISTS (SELECT FROM pg_catalog.pg_trigger t WHERE t.tgconstraint=c.oid AND t.tgenabled NOT IN ('O','A'))
                AND ARRAY(SELECT a.attname::text FROM unnest(c.conkey) WITH ORDINALITY k(n,i)
                    JOIN pg_catalog.pg_attribute a ON a.attrelid=c.conrelid AND a.attnum=k.n ORDER BY k.i) = $4
                AND ARRAY(SELECT a.attname::text FROM unnest(c.confkey) WITH ORDINALITY k(n,i)
                    JOIN pg_catalog.pg_attribute a ON a.attrelid=c.confrelid AND a.attnum=k.n ORDER BY k.i) = $4)
            """;
        Task<bool> Matches(string[] expected, string parent) => Check(db, sql, table, name, parent, expected);
        Assert.True(await Matches(columns, principal), name);
        Assert.False(await Matches(["TenantId", .. columns], principal));
        Assert.False(await Matches(columns, "T_Quotation"));
        if (columns.Length > 1) Assert.False(await Matches(columns.Reverse().ToArray(), principal));
        var fields = string.Join(", ", columns.Select(Quote));
        await CurrentPermissionPostgresFixture.Sql(db, $"""
            ALTER TABLE public.{Quote(table)} RENAME CONSTRAINT {Quote(name)} TO original_fk;
            ALTER TABLE public.{Quote(table)} ADD CONSTRAINT {Quote(name)} FOREIGN KEY ({fields})
                REFERENCES public.{Quote(principal)} ({fields}) ON DELETE RESTRICT;
            """);
        Assert.False(await Matches(columns, principal));
    });

    [CurrentPermissionPostgresFact]
    public Task All_query_indexes_match_and_reject_same_name_drift() => Probe(async db =>
    {
        const string sql = """
            SELECT EXISTS (
              SELECT FROM pg_catalog.pg_index i JOIN pg_catalog.pg_class r ON r.oid=i.indexrelid
              JOIN pg_catalog.pg_am m ON m.oid=r.relam
              WHERE i.indrelid=to_regclass(format('public.%I', $1::text)) AND r.relname=$2 AND m.amname='btree'
                AND NOT i.indisunique AND i.indisvalid AND i.indisready AND i.indislive
                AND i.indpred IS NULL AND i.indexprs IS NULL AND i.indnatts=i.indnkeyatts
                AND 0=ALL(i.indoption) AND NOT EXISTS (
                  SELECT FROM unnest(i.indkey, i.indcollation) p(n,coll)
                  JOIN pg_catalog.pg_attribute a ON a.attrelid=i.indrelid AND a.attnum=p.n
                  WHERE a.attcollation<>p.coll)
                AND ARRAY(SELECT a.attname::text FROM unnest(i.indkey) WITH ORDINALITY k(n,j)
                  JOIN pg_catalog.pg_attribute a ON a.attrelid=i.indrelid AND a.attnum=k.n ORDER BY k.j) = $3)
            """;
        foreach (var row in OrderModelIndexRepairTests.MissingIndexes)
            Assert.True(await Check(db, sql, row[0], row[1], row[2]), (string)row[1]);

        const string index = "IX_T_Order_OrderType_IsDeleted";
        foreach (var (unique, definition) in new[]
        {
            ("", """("IsDeleted","OrderType")"""), ("", """("OrderType" DESC,"IsDeleted")"""),
            ("UNIQUE", """("OrderType","IsDeleted")"""), ("", """("OrderType","IsDeleted") WHERE "IsDeleted" """),
            ("", """("OrderType","IsDeleted") INCLUDE ("Id")"""), ("", """("OrderType" COLLATE "C","IsDeleted")""")
        })
        {
            await CurrentPermissionPostgresFixture.Sql(db, $"""
                SAVEPOINT index_probe;
                ALTER INDEX public."{index}" RENAME TO original_index;
                CREATE {unique} INDEX "{index}" ON public."T_Order" {definition};
                """);
            Assert.False(await Check(db, sql, "T_Order", index, new[] { "OrderType", "IsDeleted" }), definition);
            await CurrentPermissionPostgresFixture.Sql(db, "ROLLBACK TO index_probe; RELEASE index_probe");
        }
    });

    [CurrentPermissionPostgresFact] public Task Audit_header_creator() => Capacity("T_Quotation", "Creator");
    [CurrentPermissionPostgresFact] public Task Audit_header_modifier() => Capacity("T_Quotation", "Modifier");
    [CurrentPermissionPostgresFact] public Task Audit_calc_creator() => Capacity("T_QuotationCalc", "Creator");
    [CurrentPermissionPostgresFact] public Task Audit_calc_modifier() => Capacity("T_QuotationCalc", "Modifier");
    [CurrentPermissionPostgresFact] public Task Audit_detail_creator() => Capacity("T_QuotationDetail", "Creator");
    [CurrentPermissionPostgresFact] public Task Audit_detail_modifier() => Capacity("T_QuotationDetail", "Modifier");

    private Task Capacity(string table, string column) => Probe(async db =>
    {
        const string metadata = """
            SELECT EXISTS (SELECT FROM pg_catalog.pg_attribute a
              JOIN pg_catalog.pg_collation c ON c.oid=a.attcollation
              WHERE a.attrelid=to_regclass(format('public.%I', $1::text)) AND a.attname=$2
                AND a.atttypid='bpchar'::regtype AND a.atttypmod=-1 AND NOT a.attnotnull
                AND NOT a.attisdropped AND a.attgenerated='' AND NOT a.atthasdef
                AND c.collname=$3 AND c.collnamespace='public'::regnamespace)
            """;
        Assert.True(await Check(db, metadata, table, column, "cp6_ci_as_provider_v1"));
        Assert.False(await Check(db, metadata, table, column, "C"));
        var target = $"public.{Quote(table)}";
        var field = Quote(column);
        Assert.Equal(1, await CurrentPermissionPostgresFixture.Sql(db, $"UPDATE {target} SET {field}=NULL"));
        var limit = new string('测', 98) + "\U00020000";
        await using var update = new NpgsqlCommand($"""
            UPDATE {target} SET {field}=$1 RETURNING convert_from(pg_catalog.bpcharsend({field}), 'UTF8')
            """, db);
        var value = update.Parameters.AddWithValue(limit);
        Assert.Equal(limit, await update.ExecuteScalarAsync());
        foreach (var overflow in new[] { limit + " ", new string('测', 101) })
        {
            await CurrentPermissionPostgresFixture.Sql(db, "SAVEPOINT overflow_probe");
            value.Value = overflow;
            var error = await Assert.ThrowsAsync<PostgresException>(() => update.ExecuteScalarAsync());
            Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
            Assert.Equal($"CK_{table}_{column}_Utf16Capacity", error.ConstraintName);
            await CurrentPermissionPostgresFixture.Sql(db, "ROLLBACK TO overflow_probe; RELEASE overflow_probe");
        }
    });

    private static async Task<bool> Check(NpgsqlConnection db, string sql, params object[] values)
    {
        await using var query = new NpgsqlCommand(sql, db);
        foreach (var value in values) query.Parameters.AddWithValue(value);
        return Assert.IsType<bool>(await query.ExecuteScalarAsync());
    }

    private static string Quote(string name) => new NpgsqlCommandBuilder().QuoteIdentifier(name);
}
