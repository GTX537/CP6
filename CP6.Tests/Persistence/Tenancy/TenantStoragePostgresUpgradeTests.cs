using System.Text.Json;
using CP6.Core.Persistence.Tenancy;
using Npgsql;
using NpgsqlTypes;

namespace CP6.Tests.Persistence.Tenancy;

[CollectionDefinition("TenantProvisioningUpgradePostgres", DisableParallelization = true)]
public sealed class TenantProvisioningUpgradePostgresCollection : ICollectionFixture<TenantStoragePostgresFixture>;

[Collection("TenantProvisioningUpgradePostgres")]
public sealed class TenantStoragePostgresUpgradeTests(TenantStoragePostgresFixture server)
{
    private const string PreviousHash = "268784EF8BECD367847F98EAFBE51F1348169A1E9822DB307740D7F633D83FFC";
    private const string PreviousManifestHash = "921F30515F6ED0E82D66DBA652BA7E96C14CFA3C8654BE73CDB0122154C74BFF";
    private const string LegacyHash674564E = "674564E031E60FF319BF9861FCD332473C549AABB2E352ACE14A0EB0C810AC6D";
    private const string LegacyHash834461E = "834461E493A31AE693B5ACED2264B4EE945F940E5CCBD520BBEBA2EDEF9E9F03";
    private const string LastMigration = "20261212224500_CommercialIntakeV1";

    [TenantStoragePostgresFact]
    public Task Previous_provisioning_hash_allows_upgrade_of_only_the_missing_migration()
        => AssertUpgradeAsync("upgrade_previous", PreviousHash, legacy: false, hasPreviousReceipt: false);

    [TenantStoragePostgresFact]
    public Task Legacy_hash_allows_upgrade_from_the_baseline()
        => AssertUpgradeAsync("upgrade_legacy_baseline", LegacyHash674564E, legacy: true, hasPreviousReceipt: false);

    [TenantStoragePostgresFact]
    public Task Legacy_hash_and_previous_receipt_allow_upgrade_without_rewriting_the_receipt()
        => AssertUpgradeAsync("upgrade_legacy_receipt", LegacyHash834461E, legacy: true, hasPreviousReceipt: true);

    private async Task AssertUpgradeAsync(string database, string oldHash, bool legacy, bool hasPreviousReceipt)
    {
        await using var admin = await server.OpenOwnerAsync("postgres");
        await TenantStoragePostgresFixture.Sql(admin, $"CREATE DATABASE {database}");
        try
        {
            await using var connection = await server.OpenOwnerAsync(database);
            var system = Assert.IsType<string>(await TenantStoragePostgresFixture.Scalar(connection,
                "SELECT system_identifier::text FROM pg_control_system()"));
            var oid = Assert.IsType<uint>(await TenantStoragePostgresFixture.Scalar(connection,
                "SELECT oid FROM pg_database WHERE datname=current_database()"));
            var first = new TenantProvisioningRequest(Guid.NewGuid(), TenantStorageContext.A, "tenant_a",
                "127.0.0.1", TenantStoragePostgresFixture.Port, database, system, oid);
            var second = first with { OperationId = Guid.NewGuid(), TenantId = TenantStorageContext.B, RuntimeLogin = "tenant_b" };
            var provisioner = new TenantStorageProvisioner();
            var installed = await provisioner.ProvisionAsync(first, connection);
            Assert.NotEqual(oldHash, installed.Scripts);
            var oldResult = installed with { Scripts = oldHash };
            await TenantStoragePostgresFixture.Sql(connection, $"""
                INSERT INTO erp_integration."Aggregate"
                    ("TenantId","Kind","AggregateId","LastRequestVersion","LastAggregateVersion","LastResultVersion")
                VALUES ('{first.TenantId}',1,'{Guid.NewGuid()}',1,1,1)
                """);
            const string aggregate = """SELECT to_jsonb(a)::text FROM erp_integration."Aggregate" a""";
            var oldAggregate = Assert.IsType<string>(await TenantStoragePostgresFixture.Scalar(connection, aggregate));
            var oldCount = legacy && !hasPreviousReceipt ? 1 : 3;
            var previousHistory = new[]
            {
                new TenantProvisioningHistoryEntry("20261002151345_PostgreSqlErpIntegrationBaselineV1", legacy ? "8.0.30" : "10.0.15"),
                new TenantProvisioningHistoryEntry("20261118154500_BusinessPartnerResultReadV1", "10.0.15"),
                new TenantProvisioningHistoryEntry("20261120081000_CommercialProtectionV1", "10.0.15")
            };
            var oldHistory = previousHistory[..oldCount];
            var previousReceipt = hasPreviousReceipt
                ? new TenantErpLayoutUpgradeResult(true, database, oid, system, PreviousManifestHash, oldHistory[..1], oldHistory)
                : null;
            await StagePreviousLayoutAsync(connection, first, oldResult, oldCount, legacy, previousReceipt);

            // 用原操作重放取回旧回执。新租户应等到显式前滚，再追加到同一个共享布局。
            Assert.Equal(oldResult, await provisioner.ProvisionAsync(first, connection));
            var required = await Assert.ThrowsAsync<TenantProvisioningException>(() => provisioner.ProvisionAsync(second, connection));
            Assert.Equal("layout-upgrade-required", required.Code);
            Assert.True(await TenantStoragePostgresFixture.Scalar(connection,
                "SELECT to_regclass('erp_integration.ic_intake_v1') IS NULL") is true);

            var upgrade = await provisioner.UpgradeSharedErpLayoutAsync(first.Target, connection);
            Assert.True(upgrade.Applied);
            Assert.Equal(oldHistory, upgrade.HistoryBefore);
            Assert.Equal(previousHistory.Append(new(LastMigration, "10.0.15")), upgrade.HistoryAfter);
            Assert.NotEqual(PreviousManifestHash, upgrade.ManifestSha256);
            Assert.Equal(oldAggregate, await TenantStoragePostgresFixture.Scalar(connection, aggregate));
            var intakeTable = Assert.IsType<uint>(await TenantStoragePostgresFixture.Scalar(connection,
                "SELECT 'erp_integration.ic_intake_v1'::regclass::oid"));
            Assert.Equal(oldResult, await provisioner.ProvisionAsync(first, connection));
            Assert.Equal(installed.Scripts, (await provisioner.ProvisionAsync(second, connection)).Scripts);

            var repeated = await provisioner.UpgradeSharedErpLayoutAsync(first.Target, connection);
            Assert.False(repeated.Applied);
            Assert.Equal(upgrade.ManifestSha256, repeated.ManifestSha256);
            Assert.Equal(upgrade.HistoryAfter, repeated.HistoryBefore);
            Assert.Equal(upgrade.HistoryAfter, repeated.HistoryAfter);
            Assert.Equal(intakeTable, await TenantStoragePostgresFixture.Scalar(connection,
                "SELECT 'erp_integration.ic_intake_v1'::regclass::oid"));
            if (previousReceipt is not null)
            {
                var persisted = Assert.IsType<string>(await TenantStoragePostgresFixture.Scalar(connection,
                    "SELECT erp_layout_upgrade_v1::text FROM cp6_provisioning_v1.installation"));
                using var receipt = JsonDocument.Parse(persisted);
                Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(previousReceipt), receipt.RootElement));
            }
        }
        finally
        {
            // 清理由本集合创建的隔离库和库间唯一的目录辅助角色。
            await TenantStoragePostgresFixture.Sql(admin, $"DROP DATABASE {database}");
            await TenantStoragePostgresFixture.Sql(admin, "DROP ROLE IF EXISTS cp6_tenant_lookup_v1");
        }
    }

    private static async Task StagePreviousLayoutAsync(NpgsqlConnection connection, TenantProvisioningRequest request,
        TenantProvisioningResult result, int count, bool legacy, TenantErpLayoutUpgradeResult? receipt)
    {
        // 在隔离夹具中还原已知旧快照，保留真实安装的绑定、权限和账本合同。
        await using var tx = await connection.BeginTransactionAsync();
        await using var setup = new NpgsqlCommand("""
            DROP TABLE erp_integration.ic_outbox_v1,erp_integration.ic_result_v1,erp_integration.ic_intake_v1,
                erp_integration.ic_decision_v1,erp_integration.ic_command_v1,erp_integration.ic_read_v1,
                erp_integration.ic_slot_v1,erp_integration.ic_request_v1,erp_integration.ic_quarantine_v1,
                erp_integration.ic_inbox_v1,erp_integration.ic_handoff_v1,erp_integration.ic_generation_v1;
            DROP FUNCTION erp_integration.ic_progress_v1(),erp_integration.ic_immutable_v1();
            DELETE FROM public."__EFMigrationsHistory_ErpIntegration" WHERE "MigrationId"=@last;
            """, connection, tx);
        setup.Parameters.AddWithValue("last", LastMigration);
        await setup.ExecuteNonQueryAsync();
        if (count == 1)
        {
            await using var drop = new NpgsqlCommand("""
                DROP TABLE erp_integration."BusinessPartnerResultReadV1",erp_integration.ic_source_control_v1,
                    erp_integration.ic_source_publication_v1,erp_integration.ic_grant_v1,
                    erp_integration.ic_control_grant_v1,erp_integration.ic_execution_v1;
                DROP FUNCTION erp_integration.ic_preserve_original_v1();
                DELETE FROM public."__EFMigrationsHistory_ErpIntegration" WHERE "MigrationId">'20261002151345_PostgreSqlErpIntegrationBaselineV1';
                """, connection, tx);
            await drop.ExecuteNonQueryAsync();
        }
        if (legacy)
        {
            await using var version = new NpgsqlCommand("""
                UPDATE public."__EFMigrationsHistory_ErpIntegration" SET "ProductVersion"='8.0.30'
                WHERE "MigrationId"='20261002151345_PostgreSqlErpIntegrationBaselineV1';
                UPDATE public."__EFMigrationsHistory_IdentityPriority" SET "ProductVersion"='8.0.30';
                """, connection, tx);
            await version.ExecuteNonQueryAsync();
        }
        if (receipt is not null)
        {
            await using var save = new NpgsqlCommand("""
                ALTER TABLE cp6_provisioning_v1.installation ADD COLUMN erp_layout_upgrade_v1 jsonb;
                UPDATE cp6_provisioning_v1.installation SET erp_layout_upgrade_v1=@receipt WHERE singleton;
                """, connection, tx);
            save.Parameters.AddWithValue("receipt", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(receipt));
            await save.ExecuteNonQueryAsync();
        }
        await using var ledger = new NpgsqlCommand($"""
            UPDATE cp6_provisioning_v1.operations SET canonical=@canonical,result=@result WHERE operation_id=@operation;
            UPDATE "{request.Schema}".initialization_history_v1 SET result=@result WHERE operation_id=@operation;
            UPDATE cp6_provisioning_v1.installation SET fingerprint=@seal WHERE singleton;
            """, connection, tx);
        ledger.Parameters.AddWithValue("canonical", request.Canonical(result.Scripts));
        ledger.Parameters.AddWithValue("result", JsonSerializer.Serialize(result));
        ledger.Parameters.AddWithValue("operation", result.OperationId);
        ledger.Parameters.AddWithValue("seal", await TenantProvisioningCatalog.HashAsync(connection, tx, default));
        await ledger.ExecuteNonQueryAsync();
        await tx.CommitAsync();
    }
}
