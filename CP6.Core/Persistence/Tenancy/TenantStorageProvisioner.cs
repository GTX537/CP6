using System.Text.Json;
using Npgsql;

namespace CP6.Core.Persistence.Tenancy;

/// <summary>受支持消息布局的显式开通与升级控制。</summary>
internal sealed class TenantStorageProvisioner
{
    // A distinct database-local lock serializes first install before the directory exists.
    private const int ProvisioningLock = 1129330261;
    private readonly Func<TenantProvisioningCheckpoint, Task>? _checkpoint;
    internal TenantStorageProvisioner(Func<TenantProvisioningCheckpoint, Task>? checkpoint = null) => _checkpoint = checkpoint;

    internal async Task<TenantProvisioningResult> ProvisionAsync(TenantProvisioningRequest request,
        NpgsqlConnection connection, CancellationToken ct = default)
    {
        request.Validate();
        try
        {
            var target = request.Target;
            var scripts = await OpenTargetAsync(connection, target, request.RuntimeLogin, ct);
            await using var tx = await connection.BeginTransactionAsync(ct);
            async Task<int> Execute(string sql) => await Sql(connection, tx, sql, ct);
            await LockTargetAsync(connection, tx, target, ct);
            var exists = await InstallationExistsAsync(connection, tx, ct);
            var results = new List<TenantProvisioningResult>();
            var baselineVersion = TenantProvisioningMigrations.ProductVersion;
            if (exists)
            {
                var (saved, history, version) = await ReadInstallationAsync(connection, tx, target, scripts, request, ct);
                results = saved;
                baselineVersion = version;
                var previous = results.SingleOrDefault(r => r.OperationId == request.OperationId);
                if (previous is not null)
                {
                    await tx.CommitAsync(ct);
                    return previous;
                }
                if (results.Any(r => r.TenantId == request.TenantId || r.RuntimeLogin == request.RuntimeLogin))
                    throw new TenantProvisioningException("mapping-conflict");
                if (history.Length != TenantProvisioningMigrations.ErpManifest.Count)
                    throw new TenantProvisioningException("layout-upgrade-required");
            }
            else
            {
                if (await Scalar(connection,tx,TenantEmptyLayoutV1.Sql,ct) is not true) throw new TenantProvisioningException("unknown-layout");
            }

            var roleOid = await ValidateNewLogin(connection,tx,request,ct);
            var binding = new TenantLoginV1(request.TenantId,request.RuntimeLogin);
            if (!exists)
            {
                await Execute("SET LOCAL search_path = public");
                await Execute(scripts.ErpBaseline);
                await ErpTenantRowSecurityV1.InstallAsync(connection,tx,[binding],ct);
                await Execute(scripts.IdentityBaseline);
                await IdentityTenantRowSecurityV1.InstallAsync(connection,tx,[binding],true,ct);
                await Execute("SET LOCAL search_path = pg_catalog");
                await Execute(LedgerSql);
                // 空库按当前清单首次开通。已有共享布局仅接受独立的显式升级。
                await ApplyAndProtectErpExtensionsAsync(connection, tx, scripts, ct: ct);
            }
            else
            {
                await using (var insert = new NpgsqlCommand("INSERT INTO cp6_tenancy_v1.login_tenant VALUES (@oid,@role,@tenant)",connection,tx))
                {
                    insert.Parameters.AddWithValue("oid",NpgsqlTypes.NpgsqlDbType.Oid,roleOid); insert.Parameters.AddWithValue("role",request.RuntimeLogin);
                    insert.Parameters.AddWithValue("tenant",request.TenantId); await insert.ExecuteNonQueryAsync(ct);
                }
                await AppendRights(connection,tx,request.RuntimeLogin,results.Select(r => r.RuntimeLogin).Append(request.RuntimeLogin).ToArray(),ct);
            }
            var result = new TenantProvisioningResult(request.OperationId,request.TenantId,request.RuntimeLogin,roleOid,
                request.Schema,request.Database,request.DatabaseOid,request.SystemIdentifier,request.Profile,
                TenantMessagingProfile.CombinedMigrationVersion,scripts.Hash,DateTimeOffset.UtcNow);
            var json = JsonSerializer.Serialize(result);
            await Execute($"CREATE SCHEMA {Q(request.Schema)}; REVOKE ALL ON SCHEMA {Q(request.Schema)} FROM PUBLIC; GRANT USAGE ON SCHEMA {Q(request.Schema)} TO {Q(request.RuntimeLogin)}; "
                + $"CREATE TABLE {Q(request.Schema)}.initialization_history_v1 (operation_id uuid PRIMARY KEY, result text NOT NULL); REVOKE ALL ON {Q(request.Schema)}.initialization_history_v1 FROM PUBLIC");
            await using (var local = new NpgsqlCommand($"INSERT INTO {Q(request.Schema)}.initialization_history_v1 VALUES (@operation,@result)",connection,tx))
            {
                local.Parameters.AddWithValue("operation",request.OperationId); local.Parameters.AddWithValue("result",json);
                await local.ExecuteNonQueryAsync(ct);
            }
            await using (var save = new NpgsqlCommand("INSERT INTO cp6_provisioning_v1.operations VALUES (@operation,@canonical,@result)",connection,tx))
            {
                save.Parameters.AddWithValue("operation",request.OperationId); save.Parameters.AddWithValue("canonical",request.Canonical(scripts.Hash));
                save.Parameters.AddWithValue("result",json); await save.ExecuteNonQueryAsync(ct);
            }
            results.Add(result);
            await TenantLoginDirectoryV1.ValidateAsync(connection,tx,results.Select(r => new TenantLoginV1(r.TenantId,r.RuntimeLogin)).ToArray(),ct);
            await ValidateHistoryAsync(connection, tx, results,
                ErpHistory(baselineVersion, TenantProvisioningMigrations.ErpManifest.Count), "history-rejected", ct);
            await using (var save = new NpgsqlCommand("INSERT INTO cp6_provisioning_v1.installation VALUES (true,@hash) ON CONFLICT (singleton) DO UPDATE SET fingerprint=excluded.fingerprint",connection,tx))
            {
                save.Parameters.AddWithValue("hash",await TenantProvisioningCatalog.HashAsync(connection,tx,ct));
                await save.ExecuteNonQueryAsync(ct);
            }
            if (_checkpoint is not null) await _checkpoint(TenantProvisioningCheckpoint.BeforeCommit);
            await tx.CommitAsync(ct);
            if (_checkpoint is not null) await _checkpoint(TenantProvisioningCheckpoint.AfterCommit);
            return result;
        }
        catch (TenantProvisioningException) { throw; }
        catch (PostgresException error) { throw new TenantProvisioningException("database-" + error.SqlState + "-retry-same-operation"); }
        catch (OperationCanceledException) { throw new TenantProvisioningException("interrupted-retry-same-operation"); }
        catch { throw new TenantProvisioningException("execution-uncertain-retry-same-operation"); }
    }

    internal async Task<TenantErpLayoutUpgradeResult> UpgradeSharedErpLayoutAsync(TenantProvisioningTarget target,
        NpgsqlConnection connection, CancellationToken ct = default)
    {
        target.Validate();
        try
        {
            var scripts = await OpenTargetAsync(connection, target, runtimeLogin: null, ct);
            await using var tx = await connection.BeginTransactionAsync(ct);
            await LockTargetAsync(connection, tx, target, ct);
            if (!await InstallationExistsAsync(connection, tx, ct))
                throw new TenantProvisioningException("unknown-layout");

            var (results, before, baselineVersion) = await ReadInstallationAsync(connection, tx, target, scripts, request: null, ct);
            if (before.Length == TenantProvisioningMigrations.ErpManifest.Count)
            {
                await tx.CommitAsync(ct);
                return UpgradeResult(target, applied: false, before, before);
            }

            await ApplyAndProtectErpExtensionsAsync(connection, tx, scripts, before.Length, ct);
            var after = await ValidateHistoryAsync(connection, tx, results,
                ErpHistory(baselineVersion, TenantProvisioningMigrations.ErpManifest.Count), "migration-version-rejected", ct);
            var receipt = UpgradeResult(target, applied: true, before, after);

            // 保留旧升级回执。新回执、封印、DDL 和历史随同一事务提交。
            await Sql(connection, tx, "ALTER TABLE cp6_provisioning_v1.installation ADD COLUMN erp_layout_upgrade_v2 jsonb", ct);
            await using var save = new NpgsqlCommand("""
                UPDATE cp6_provisioning_v1.installation SET fingerprint=@seal, erp_layout_upgrade_v2=@receipt WHERE singleton
                """, connection, tx);
            save.Parameters.AddWithValue("seal", await TenantProvisioningCatalog.HashAsync(connection, tx, ct));
            save.Parameters.AddWithValue("receipt", NpgsqlTypes.NpgsqlDbType.Jsonb, JsonSerializer.Serialize(receipt));
            await save.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
            return receipt;
        }
        catch (TenantProvisioningException) { throw; }
        catch (PostgresException error) { throw new TenantProvisioningException("database-" + error.SqlState + "-retry-same-operation"); }
        catch (OperationCanceledException) { throw new TenantProvisioningException("interrupted-retry-same-operation"); }
        catch (NpgsqlException) { throw new TenantProvisioningException("execution-uncertain-retry-same-operation"); }
    }

    private static TenantErpLayoutUpgradeResult UpgradeResult(TenantProvisioningTarget target, bool applied,
        TenantProvisioningHistoryEntry[] before, TenantProvisioningHistoryEntry[] after)
        => new(applied, target.Database, target.DatabaseOid, target.SystemIdentifier,
            after.Length == TenantProvisioningMigrations.PreviousErpCount
                ? TenantProvisioningMigrations.PreviousErpManifestSha256
                : TenantProvisioningMigrations.ErpManifestSha256, before, after);

    private static async Task<TenantProvisioningMigrations> OpenTargetAsync(NpgsqlConnection connection,
        TenantProvisioningTarget target, string? runtimeLogin, CancellationToken ct)
    {
        var settings = new NpgsqlConnectionStringBuilder(connection.ConnectionString);
        if (settings.Host != target.Host || settings.Port != target.Port || settings.Database != target.Database
            || (runtimeLogin is not null && settings.Username == runtimeLogin) || settings.SearchPath != "pg_catalog"
            || settings.Enlist || settings.IncludeErrorDetail || !string.IsNullOrWhiteSpace(settings.Options))
            throw new TenantProvisioningException("connection-rejected");
        if (connection.State != System.Data.ConnectionState.Open) await connection.OpenAsync(ct);
        return new TenantProvisioningMigrations(connection);
    }

    private static async Task LockTargetAsync(NpgsqlConnection connection, NpgsqlTransaction tx,
        TenantProvisioningTarget target, CancellationToken ct)
    {
        await Sql(connection, tx, "SET LOCAL search_path = pg_catalog; SET LOCAL lock_timeout = '15s'; SET LOCAL statement_timeout = '60s'", ct);
        await Sql(connection, tx, $"SELECT pg_catalog.pg_advisory_xact_lock({ProvisioningLock},1)", ct);
        await using var identity = new NpgsqlCommand("""
            SELECT current_database()=@db AND (SELECT oid FROM pg_catalog.pg_database WHERE datname=current_database())=@oid
              AND (SELECT system_identifier::text FROM pg_catalog.pg_control_system())=@system
              AND current_user=session_user AND (SELECT rolsuper FROM pg_catalog.pg_roles WHERE rolname=current_user)
              AND (SELECT datdba=current_user::regrole FROM pg_catalog.pg_database WHERE datname=current_database())
            """, connection, tx);
        identity.Parameters.AddWithValue("db", target.Database);
        identity.Parameters.AddWithValue("oid", NpgsqlTypes.NpgsqlDbType.Oid, target.DatabaseOid);
        identity.Parameters.AddWithValue("system", target.SystemIdentifier);
        if (await identity.ExecuteScalarAsync(ct) is not true)
            throw new TenantProvisioningException("target-identity-rejected");
    }

    private static async Task<bool> InstallationExistsAsync(NpgsqlConnection c, NpgsqlTransaction tx, CancellationToken ct)
        => await Scalar(c, tx, "SELECT EXISTS(SELECT FROM pg_catalog.pg_namespace WHERE nspname='cp6_provisioning_v1')", ct) is true;

    private static async Task<(List<TenantProvisioningResult> Results, TenantProvisioningHistoryEntry[] History, string BaselineVersion)>
        ReadInstallationAsync(NpgsqlConnection c, NpgsqlTransaction tx, TenantProvisioningTarget target,
            TenantProvisioningMigrations scripts, TenantProvisioningRequest? request, CancellationToken ct)
    {
        await ValidateLedgerRoot(c, tx, ct);
        await Sql(c, tx, $"SELECT pg_catalog.pg_advisory_xact_lock({TenantLoginDirectoryV1.DirectoryLockNamespace},1); LOCK TABLE cp6_tenancy_v1.login_tenant IN ACCESS EXCLUSIVE MODE", ct);
        string seal;
        string? previousReceipt, receipt;
        await using (var state = new NpgsqlCommand("""
            SELECT fingerprint, NULLIF((to_jsonb(i)->'erp_layout_upgrade_v1')::text, 'null'),
                NULLIF((to_jsonb(i)->'erp_layout_upgrade_v2')::text, 'null')
            FROM cp6_provisioning_v1.installation i WHERE singleton
            """, c, tx))
        await using (var row = await state.ExecuteReaderAsync(ct))
        {
            if (!await row.ReadAsync(ct)) throw new TenantProvisioningException("incomplete-layout");
            seal = row.GetString(0);
            previousReceipt = row.IsDBNull(1) ? null : row.GetString(1);
            receipt = row.IsDBNull(2) ? null : row.GetString(2);
        }
        if (seal != await TenantProvisioningCatalog.HashAsync(c, tx, ct))
            throw new TenantProvisioningException("layout-drift");

        var results = new List<TenantProvisioningResult>();
        string? legacyHash = null;
        var hasPreviousResult = false;
        var hasCurrentResult = false;
        await using (var command = new NpgsqlCommand("SELECT canonical,result FROM cp6_provisioning_v1.operations ORDER BY operation_id", c, tx))
        await using (var rows = await command.ExecuteReaderAsync(ct))
            while (await rows.ReadAsync(ct))
            {
                var saved = JsonSerializer.Deserialize<TenantProvisioningResult>(rows.GetString(1))
                    ?? throw new TenantProvisioningException("incomplete-layout");
                var legacy = TenantProvisioningMigrations.IsLegacyHash(saved.Scripts);
                var previous = saved.Scripts == TenantProvisioningMigrations.PreviousHash;
                var current = saved.Scripts == scripts.Hash;
                if (saved.Database != target.Database || saved.DatabaseOid != target.DatabaseOid
                    || saved.SystemIdentifier != target.SystemIdentifier || saved.Profile != TenantMessagingProfile.CombinedModelVersion
                    || saved.Migration != TenantMessagingProfile.CombinedMigrationVersion
                    || !(legacy || previous || current)
                    || (legacy && legacyHash is not null && legacyHash != saved.Scripts))
                    throw new TenantProvisioningException("version-rejected");
                if (request is not null && saved.OperationId == request.OperationId && rows.GetString(0) != request.Canonical(saved.Scripts))
                    throw new TenantProvisioningException("operation-conflict");
                if (legacy)
                    legacyHash = saved.Scripts;
                hasPreviousResult |= previous;
                hasCurrentResult |= current;
                results.Add(saved);
            }
        if (results.Count == 0) throw new TenantProvisioningException("incomplete-layout");
        await TenantLoginDirectoryV1.ValidateAsync(c, tx, results.Select(r => new TenantLoginV1(r.TenantId, r.RuntimeLogin)).ToArray(), ct);

        var baselineVersion = legacyHash is not null ? TenantProvisioningMigrations.LegacyProductVersion : TenantProvisioningMigrations.ProductVersion;
        if (previousReceipt is not null)
        {
            if (legacyHash is null)
                throw new TenantProvisioningException("migration-version-rejected");
            ValidateUpgradeReceipt(previousReceipt, target, baselineVersion, 1, TenantProvisioningMigrations.PreviousErpCount);
        }
        var installedCount = hasPreviousResult || previousReceipt is not null ? TenantProvisioningMigrations.PreviousErpCount : 1;
        var currentCount = TenantProvisioningMigrations.ErpManifest.Count;
        if (receipt is not null)
        {
            if (legacyHash is null && !hasPreviousResult)
                throw new TenantProvisioningException("migration-version-rejected");
            ValidateUpgradeReceipt(receipt, target, baselineVersion, installedCount, currentCount);
            installedCount = currentCount;
        }
        else if (hasCurrentResult)
        {
            if (legacyHash is not null || hasPreviousResult)
                throw new TenantProvisioningException("migration-version-rejected");
            installedCount = currentCount;
        }
        var history = await ValidateHistoryAsync(c, tx, results, ErpHistory(baselineVersion, installedCount),
            request is null ? "migration-version-rejected" : "history-rejected", ct);
        return (results, history, baselineVersion);
    }

    private static void ValidateUpgradeReceipt(string receipt, TenantProvisioningTarget target, string baselineVersion,
        int from, int to)
    {
        using var stored = JsonDocument.Parse(receipt);
        var expected = UpgradeResult(target, applied: true, ErpHistory(baselineVersion, from), ErpHistory(baselineVersion, to));
        if (!JsonElement.DeepEquals(stored.RootElement, JsonSerializer.SerializeToElement(expected)))
            throw new TenantProvisioningException("migration-version-rejected");
    }

    private static async Task<uint> ValidateNewLogin(NpgsqlConnection c,NpgsqlTransaction tx,TenantProvisioningRequest request,CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            SELECT r.oid FROM pg_catalog.pg_roles r WHERE r.rolname=@role AND r.rolcanlogin
              AND NOT (r.rolsuper OR r.rolbypassrls OR r.rolcreatedb OR r.rolcreaterole OR r.rolreplication)
              AND NOT EXISTS(SELECT FROM pg_catalog.pg_auth_members WHERE member=r.oid OR roleid=r.oid)
              AND NOT EXISTS(SELECT FROM pg_catalog.pg_database WHERE datdba=r.oid)
              AND NOT EXISTS(SELECT FROM pg_catalog.pg_namespace WHERE nspowner=r.oid)
              AND NOT EXISTS(SELECT FROM pg_catalog.pg_class WHERE relowner=r.oid)
              AND NOT EXISTS(SELECT FROM pg_catalog.pg_proc WHERE proowner=r.oid)
              AND NOT EXISTS(SELECT FROM pg_catalog.pg_db_role_setting WHERE setrole=r.oid)
              AND NOT EXISTS(SELECT FROM pg_catalog.pg_namespace n,LATERAL pg_catalog.aclexplode(n.nspacl) a WHERE a.grantee=r.oid)
              AND NOT EXISTS(SELECT FROM pg_catalog.pg_class c,LATERAL pg_catalog.aclexplode(c.relacl) a WHERE a.grantee=r.oid)
              AND NOT EXISTS(SELECT FROM pg_catalog.pg_attribute c,LATERAL pg_catalog.aclexplode(c.attacl) a WHERE a.grantee=r.oid)
              AND NOT EXISTS(SELECT FROM pg_catalog.pg_proc p,LATERAL pg_catalog.aclexplode(p.proacl) a WHERE a.grantee=r.oid)
              AND NOT EXISTS(SELECT FROM pg_catalog.pg_database d,LATERAL pg_catalog.aclexplode(d.datacl) a
                WHERE d.datname=current_database() AND a.grantee=r.oid AND (a.privilege_type<>'CONNECT' OR a.is_grantable))
            """,c,tx);
        command.Parameters.AddWithValue("role",request.RuntimeLogin);
        return await command.ExecuteScalarAsync(ct) is uint oid ? oid : throw new TenantProvisioningException("runtime-login-rejected");
    }

    private static async Task AppendRights(NpgsqlConnection c,NpgsqlTransaction tx,string login,string[] all,CancellationToken ct)
    {
        var roles = string.Join(',',all.Select(Q)); var role = Q(login);
        foreach (var (schema,tables,storage) in new[] { ("erp_integration",ErpTenantRowSecurityV1.Tables,"cp6_storage_erp"),
            ("crm_identity_priority",IdentityTenantRowSecurityV1.Tables,"cp6_storage_identity") })
        {
            foreach (var table in tables)
            {
                var target=Q(schema)+"."+Q(table);
                await Sql(c,tx,$"LOCK TABLE {target} IN ACCESS EXCLUSIVE MODE; "
                    + string.Join(' ',new[] {"select","insert","update","delete"}.Select(p=>$"ALTER POLICY tenant_{p}_v1 ON {target} TO {roles};"))
                    + $" GRANT SELECT,INSERT{(table is "DeliveryReplayAudit" or "InboxReplayAudit" ? "" : ",UPDATE")} ON {target} TO {role}",ct);
            }
            await Sql(c,tx,$"GRANT USAGE ON SCHEMA {Q(schema)},{Q(storage)} TO {role}; GRANT USAGE ON SEQUENCE {Q(storage)}.rowversion_v1 TO {role}; GRANT EXECUTE ON FUNCTION {Q(storage)}.set_rowversion_v1() TO {role}",ct);
        }
        await Sql(c,tx,$"GRANT CONNECT ON DATABASE {Q(c.Database)} TO {role}; GRANT USAGE ON SCHEMA public,cp6_tenancy_v1 TO {role}; GRANT EXECUTE ON FUNCTION cp6_tenancy_v1.current_tenant_id(),public.cp6_cp936_length_v1(text) TO {role}",ct);
    }

    private static TenantProvisioningHistoryEntry[] ErpHistory(string baselineVersion, int count)
        => TenantProvisioningMigrations.ErpManifest.Take(count).Select((entry, index) => new TenantProvisioningHistoryEntry(
            entry.Id, index == 0 ? baselineVersion : TenantProvisioningMigrations.ProductVersion)).ToArray();

    private static async Task<TenantProvisioningHistoryEntry[]> ValidateHistoryAsync(NpgsqlConnection c, NpgsqlTransaction tx,
        List<TenantProvisioningResult> results, TenantProvisioningHistoryEntry[] expectedErp, string sharedError, CancellationToken ct)
    {
        var erp = await ReadHistoryAsync(c, tx, "__EFMigrationsHistory_ErpIntegration", ct);
        var identity = await ReadHistoryAsync(c, tx, "__EFMigrationsHistory_IdentityPriority", ct);
        var expectedIdentity = new TenantProvisioningHistoryEntry(TenantProvisioningMigrations.IdentityManifest[0].Id,
            expectedErp[0].ProductVersion);
        if (!erp.SequenceEqual(expectedErp) || identity.Length != 1 || identity[0] != expectedIdentity)
            throw new TenantProvisioningException(sharedError);

        foreach (var result in results)
        {
            await using var command = new NpgsqlCommand($"SELECT count(*)=1 AND bool_and(operation_id=@operation AND result=@result) FROM {Q(result.Schema)}.initialization_history_v1",c,tx);
            command.Parameters.AddWithValue("operation",result.OperationId); command.Parameters.AddWithValue("result",JsonSerializer.Serialize(result));
            if (await command.ExecuteScalarAsync(ct) is not true) throw new TenantProvisioningException("history-rejected");
        }
        return erp;
    }

    private static async Task<TenantProvisioningHistoryEntry[]> ReadHistoryAsync(NpgsqlConnection c, NpgsqlTransaction tx,
        string table, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand($"""
            SELECT "MigrationId", "ProductVersion" FROM public.{Q(table)} ORDER BY "MigrationId" COLLATE "C"
            """, c, tx);
        await using var rows = await command.ExecuteReaderAsync(ct);
        var history = new List<TenantProvisioningHistoryEntry>();
        while (await rows.ReadAsync(ct))
            history.Add(new TenantProvisioningHistoryEntry(rows.GetString(0), rows.GetString(1)));
        return history.ToArray();
    }

    internal static async Task ApplyAndProtectErpExtensionsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        TenantProvisioningMigrations scripts, int installedCount = 1, CancellationToken ct = default)
    {
        await Sql(connection, transaction, scripts.ErpExtensionsAfter(installedCount), ct);
        await Sql(connection, transaction, ProtectErpExtensionObjectsSql, ct);
    }

    // 新表是 C03 对象资格和商业 Owner 的原账。消息运行登录的基础队列表权限
    // 不派生出原账权限。函数只供原表触发器使用，剥离默认授权中的非 Owner 直授。
    private const string ProtectErpExtensionObjectsSql = """
        DO $cp6_extensions$
        DECLARE
            trigger_function regprocedure;
            recipient record;
        BEGIN
            FOREACH trigger_function IN ARRAY ARRAY[
                'erp_integration.ic_preserve_original_v1()'::regprocedure,
                'erp_integration.ic_progress_v1()'::regprocedure,
                'erp_integration.ic_immutable_v1()'::regprocedure]
            LOOP
                EXECUTE pg_catalog.format('REVOKE ALL ON FUNCTION %s FROM PUBLIC', trigger_function);
                FOR recipient IN SELECT DISTINCT r.rolname FROM pg_catalog.pg_proc p
                    CROSS JOIN LATERAL pg_catalog.aclexplode(p.proacl) a
                    JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
                    WHERE p.oid=trigger_function AND a.grantee<>p.proowner
                LOOP
                    EXECUTE pg_catalog.format('REVOKE ALL ON FUNCTION %s FROM %I', trigger_function, recipient.rolname);
                END LOOP;
            END LOOP;
            IF (SELECT count(*) FROM pg_catalog.pg_class c
                WHERE c.relnamespace='erp_integration'::regnamespace AND c.relkind='r'
                  AND c.relname IN ('BusinessPartnerResultReadV1','ic_source_control_v1','ic_source_publication_v1',
                                    'ic_grant_v1','ic_control_grant_v1','ic_execution_v1',
                                    'ic_generation_v1','ic_handoff_v1','ic_inbox_v1','ic_quarantine_v1',
                                    'ic_request_v1','ic_slot_v1','ic_read_v1','ic_command_v1',
                                    'ic_decision_v1','ic_intake_v1','ic_result_v1','ic_outbox_v1')
                  AND c.relowner=current_user::regrole
                  AND NOT EXISTS(SELECT FROM pg_catalog.aclexplode(c.relacl) a WHERE a.grantee<>c.relowner)
                  AND NOT EXISTS(SELECT FROM pg_catalog.pg_attribute col
                    CROSS JOIN LATERAL pg_catalog.aclexplode(col.attacl) a
                    WHERE col.attrelid=c.oid AND a.grantee<>c.relowner))<>18
            THEN
                RAISE EXCEPTION '租户开通的 ERP 新对象授权偏离审查结果' USING ERRCODE='42501';
            END IF;
        END
        $cp6_extensions$;
        """;

    private static async Task ValidateLedgerRoot(NpgsqlConnection c,NpgsqlTransaction tx,CancellationToken ct)
    {
        if (await Scalar(c,tx,"""
            SELECT (SELECT count(*) FROM pg_catalog.pg_namespace WHERE nspname='cp6_provisioning_v1'
              AND nspowner=current_user::regrole AND NOT EXISTS(SELECT FROM pg_catalog.aclexplode(nspacl) a WHERE a.grantee<>nspowner))=1
              AND (SELECT count(*) FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid=c.relnamespace
                WHERE n.nspname='cp6_provisioning_v1' AND c.relname IN ('installation','operations') AND c.relkind='r'
                  AND c.relowner=current_user::regrole AND NOT c.relrowsecurity AND NOT c.relforcerowsecurity
                  AND NOT EXISTS(SELECT FROM pg_catalog.aclexplode(c.relacl) a WHERE a.grantee<>c.relowner)
                  AND NOT EXISTS(SELECT FROM pg_catalog.pg_attribute t,LATERAL pg_catalog.aclexplode(t.attacl) a WHERE t.attrelid=c.oid AND a.grantee<>c.relowner)
                  AND NOT EXISTS(SELECT FROM pg_catalog.pg_trigger WHERE tgrelid=c.oid AND NOT tgisinternal)
                  AND NOT EXISTS(SELECT FROM pg_catalog.pg_rewrite WHERE ev_class=c.oid))=2
            """,ct) is not true) throw new TenantProvisioningException("ledger-rejected");
    }

    private const string LedgerSql = """
        CREATE SCHEMA cp6_provisioning_v1;
        REVOKE ALL ON SCHEMA cp6_provisioning_v1 FROM PUBLIC;
        CREATE TABLE cp6_provisioning_v1.installation(singleton boolean PRIMARY KEY CHECK(singleton),fingerprint text NOT NULL);
        CREATE TABLE cp6_provisioning_v1.operations(operation_id uuid PRIMARY KEY,canonical text NOT NULL,result text NOT NULL);
        REVOKE ALL ON ALL TABLES IN SCHEMA cp6_provisioning_v1 FROM PUBLIC;
        """;
    internal static string Q(string value) => new NpgsqlCommandBuilder().QuoteIdentifier(value);
    private static async Task<int> Sql(NpgsqlConnection c,NpgsqlTransaction tx,string sql,CancellationToken ct)
    { await using var command = new NpgsqlCommand(sql,c,tx); return await command.ExecuteNonQueryAsync(ct); }
    private static async Task<object?> Scalar(NpgsqlConnection c,NpgsqlTransaction tx,string sql,CancellationToken ct)
    { await using var command = new NpgsqlCommand(sql,c,tx); return await command.ExecuteScalarAsync(ct); }
}
