using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Space;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Journal = CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private const string CertifyAction = "space-certify-missing";

    private static async Task<PublicationDeliveryResult> ClaimOnly(DeliverySample sample)
    {
        var q = await Activate(sample);
        var claimed = await PeerPublisher(sample, sample.Fixture.H).SelectTransportAsync(q.AttemptId, q.AttemptRevision, "CLAIM", null, default);
        Assert.Equal("UNKNOWN", claimed.Current.TransportState);
        Assert.Equal(TransportTicket(sample, q), claimed.Ticket);
        return claimed.Current;
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1067_B_HTTP_original_requires_current_read_and_independent_issue_action()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await TransportSample(f);
        var claimed = await ClaimOnly(s);
        var c = claimed.ConsumerLocator;
        var id = Guid.NewGuid();
        var body = new { operationId = id, claimed.DeliveryId, claimed.AttemptId,
            consumerOperationId = c.OperationId, c.PrecheckId, c.Alias, claimed.RawSha, claimed.ByteLength };
        await EngineeringAction(f.H, "wms-warehouse", CertifyAction);
        await using var host = await ResumeHost(f, TimeSpan.FromSeconds(60));
        var actor = await Login(host, f.H);
        var root = $"api/wms/warehouse/{c.WarehouseId.ToString("D").ToUpperInvariant()}/space-adoptions-v1/non-receipts";
        async Task<byte[]> Call(string path, HttpStatusCode status, object? command = null)
        {
            using var request = OperationsRequest(actor, command == null ? HttpMethod.Get : HttpMethod.Post,
                path, command == null ? null : JsonSerializer.SerializeToNode(command, JsonSerializerOptions.Web));
            if (command != null) request.Headers.Add("Idempotency-Key", id.ToString("D").ToUpperInvariant());
            using var response = await host.Send(request);
            Assert.Equal(status, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            return await response.Content.ReadAsByteArrayAsync();
        }
        var unresolved = await Call(root + "/resolve", HttpStatusCode.OK, body);
        Assert.Equal("NOT_REGISTERED", JsonNode.Parse(unresolved)!["data"]!["state"]!.GetValue<string>());
        Assert.Equal(0, await ProofCount(f));
        var issued = await Call(root, HttpStatusCode.OK, body);
        Assert.Equal("CERTIFIED", JsonNode.Parse(issued)!["data"]!["state"]!.GetValue<string>());
        var lookup = $"{root}/{id:D}";
        var missing = await Call($"{root}/{Guid.NewGuid():D}", HttpStatusCode.NotFound);
        Assert.Equal(missing, await Call(lookup.Replace(c.WarehouseId.ToString("D").ToUpperInvariant(),
            Guid.NewGuid().ToString("D")), HttpStatusCode.NotFound));
        await RevokeTransferAction(f.H, "wms-warehouse", CertifyAction);
        Assert.Equal(issued, await Call(lookup, HttpStatusCode.OK));
        Assert.Equal(issued, await Call(root + "/resolve", HttpStatusCode.OK, body));
        await RevokeTransferAction(f.H, "wms-warehouse", "query");
        Assert.Equal(missing, await Call(lookup, HttpStatusCode.NotFound));
        Assert.Equal(missing, await Call(root, HttpStatusCode.NotFound, body));
        Assert.Equal(missing, await Call(root + "/resolve", HttpStatusCode.NotFound, body with { Alias = "other" }));
    }

    private static SpaceNonReceiptCommandV1 CertificateRequest(PublicationDeliveryResult q) =>
        new(Guid.NewGuid(), q.DeliveryId, q.AttemptId, q.ConsumerLocator.OperationId,
            q.ConsumerLocator.PrecheckId, q.ConsumerLocator.Alias, q.RawSha, q.ByteLength);

    private static async Task<SpaceNonReceiptViewV1> Issue(SealFixture f, Guid warehouse, SpaceNonReceiptCommandV1 command)
    {
        await using var scope = f.Provider.CreateAsyncScope();
        var services = scope.ServiceProvider;
        services.GetRequiredService<ITenantContext>().CurrentTenantId = f.H.Tenant;
        return await services.GetRequiredService<SpaceTargetAdoptionService>().CertifyAsync(warehouse, command);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1067_A_concurrent_identical_commands_have_one_proof_and_other_keys_cannot_replace_it()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await TransportSample(f);
        var q = await ClaimOnly(s);
        await EngineeringAction(f.H, "wms-warehouse", CertifyAction);
        var w = q.ConsumerLocator.WarehouseId;
        var command = CertificateRequest(q);
        var pair = await Task.WhenAll(Issue(f, w, command), Issue(f, w, command));
        Assert.True(Journal.Encode(pair[0]).SequenceEqual(Journal.Encode(pair[1])));
        Assert.True(pair[0].Effective);
        Assert.Equal(4L, pair[0].Proof!.Generation);
        Assert.Equal(q.AttemptRevision, pair[0].Proof!.ClaimRevision);
        Assert.Equal(409, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            Issue(f, w, command with { Alias = "other" }))).Status);
        Assert.Equal(409, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            Issue(f, w, command with { OperationId = Guid.NewGuid() }))).Status);
        Assert.Equal(1, await ProofCount(f));
    }

    private static Task<int> ProofCount(SealFixture f) => f.H.Db.Database.SqlQuery<int>($"""
        SELECT count(*)::int AS "Value" FROM cp6_wms_adoption_v1.non_receipts WHERE tenant_id={f.H.Tenant}
        """).SingleAsync();

    private static async Task<SpaceAdoptionViewV1> ReceiveClaim(DeliverySample sample, PublicationDeliveryResult q)
    {
        var f = sample.Fixture;
        await using var scope = f.Provider.CreateAsyncScope();
        var services = scope.ServiceProvider;
        services.GetRequiredService<ITenantContext>().CurrentTenantId = f.H.Tenant;
        var h = f.H with { Db = services.GetRequiredService<CP6Context>() };
        var receiver = new SpaceTargetAdoptionService(h.Db, LocationDraftAuthority(h), SpaceTargets(h),
            LocationDrafts(h), ScopeFence(h), new PublicationAdoptionSource(PeerPublisher(sample, h),
                sample.Owner, TransportTicket(sample, q)));
        return await receiver.ReceiveAsync(q.ConsumerLocator.WarehouseId, PublicationDeliveryTransport.Parts(q));
    }

    // 在先到者提交前实查后到连接的锁等待，不用启动顺序猜赢家。
    private static async Task<T> HoldWinner<T>(SealFixture f, string insert, Func<Task<T>> first, Action startSecond)
    {
        var entered = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Hook.Before = async sql =>
        {
            if (sql.CommandText.Contains(insert) && entered.TrySetResult(((NpgsqlConnection)sql.Connection!).ProcessID))
                await release.Task.WaitAsync(TimeSpan.FromSeconds(60));
        };
        var winner = first();
        try
        {
            if (await Task.WhenAny(winner, entered.Task) == winner) return await winner;
            var pid = await entered.Task;
            startSecond();
            for (var i = 0; i < 200; i++)
            {
                if (await f.Space.Database.SqlQuery<bool>($"""
                    SELECT EXISTS(SELECT FROM pg_stat_activity WHERE datname=current_database()
                      AND {pid}=ANY(pg_blocking_pids(pid))) AS "Value"
                    """).SingleAsync()) break;
                Assert.True(i < 199, "第二连接未进入等待");
                await Task.Delay(50);
            }
        }
        finally
        {
            release.TrySetResult();
            f.Hook.Before = null;
        }
        return await winner;
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1067_A_receipt_commits_while_certificate_waits_then_adoption_and_replay_are_preserved()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await TransportSample(f);
        var q = await ClaimOnly(s);
        await EngineeringAction(f.H, "wms-warehouse", CertifyAction);
        var w = q.ConsumerLocator.WarehouseId;
        var c = CertificateRequest(q);
        Task<SpaceNonReceiptViewV1>? later = null;
        var received = await HoldWinner(f, "INSERT INTO cp6_wms_adoption_v1.deliveries",
            () => ReceiveClaim(s, q), () => later = Issue(f, w, c));
        var denied = await later!;
        Assert.Equal("RECEIVED", denied.State);
        Assert.Null(denied.Proof);
        Assert.Equal(received.Plan.CanonicalId, denied.CanonicalId);
        var receiver = s.Receiver(TransportTicket(s, q));
        var applied = await receiver.CommandAsync(w, AdoptionCommand(received));
        Assert.Equal("APPLIED", applied.State);
        Assert.Equal(denied, await Issue(f, w, c));
        var replay = await Adoptions(f.H).ReceiveAsync(w, PublicationDeliveryTransport.Parts(q, 137));
        Assert.Equal(applied.Receipt!.Reference, replay.Receipt!.Reference);
        Assert.Equal(0, await ProofCount(f));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1067_A_certificate_commits_while_receive_waits_and_closes_old_slot_including_aliases()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await TransportSample(f);
        var q = await ClaimOnly(s);
        await EngineeringAction(f.H, "wms-warehouse", CertifyAction);
        var w = q.ConsumerLocator.WarehouseId;
        var c = CertificateRequest(q);
        Task<SpaceAdoptionViewV1>? later = null;
        var proof = await HoldWinner(f, "INSERT INTO cp6_wms_adoption_v1.non_receipts",
            () => Issue(f, w, c), () => later = ReceiveClaim(s, q));
        Assert.True(proof.Effective);
        Assert.False(proof.RedispatchAllowed);
        Assert.Equal("SPACE_DELIVERY_GENERATION_CLOSED",
            (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => later!)).Message);
        var wire = PublicationDeliveryTransport.Parts(q, 107);
        foreach (var d in new[] { wire, wire with { Alias = "late" }, wire with { OperationId = Guid.NewGuid(),
                     Alias = "late", PrecheckId = Guid.NewGuid() } })
            Assert.Equal("SPACE_DELIVERY_GENERATION_CLOSED",
                (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Adoptions(f.H).ReceiveAsync(w, d))).Message);
        Assert.Null(await new SpaceAdoptionStoreV1(f.H.Db).Delivery(wire.OperationId, default));
        var observed = await Query(s, q);
        Assert.Equal("UNKNOWN", observed.TransportState);
        Assert.Equal(proof, await Adoptions(f.H).NonReceiptAsync(w, c.OperationId));
        Assert.Equal(1, await ProofCount(f));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1067_C_second_write_fails_then_serialization_retries_and_lost_commit_is_read_by_original_key()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await TransportSample(f);
        var q = await ClaimOnly(s);
        await EngineeringAction(f.H, "wms-warehouse", CertifyAction);
        var w = q.ConsumerLocator.WarehouseId;
        var c = CertificateRequest(q);
        var service = Adoptions(f.H);
        var writes = 0;
        f.Hook.Before = async sql =>
        {
            if (!sql.CommandText.Contains("INSERT INTO cp6_main_owner_v1.operations")) return;
            switch (++writes)
            {
                case 1: throw new IOException("模拟原键日志写入失败");
                case 2:
                    await using (var fail = new NpgsqlCommand("DO $$ BEGIN RAISE EXCEPTION 'SIMULATED' USING ERRCODE='40001'; END $$",
                        (NpgsqlConnection)sql.Connection!, (NpgsqlTransaction)sql.Transaction!))
                        await fail.ExecuteNonQueryAsync();
                    break;
                case 3: f.Fault.Armed = true; break;
            }
        };
        var failed = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Issue(f, w, c));
        Assert.IsType<IOException>(failed.GetBaseException());
        Assert.Equal(0, await ProofCount(f));
        Assert.Equal("NOT_REGISTERED", (await service.ResolveNonReceiptAsync(w, c)).State);
        var unknown = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Issue(f, w, c));
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN", unknown.Message);
        Assert.Equal(3, writes);
        Assert.False(f.Fault.Armed);
        f.Hook.Before = null;
        var actual = await service.NonReceiptAsync(w, c.OperationId);
        Assert.True(actual.Effective);
        Assert.Equal(actual, await service.ResolveNonReceiptAsync(w, c));
        Assert.Equal(actual, await Issue(f, w, c));
        Assert.Equal(1, await ProofCount(f));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1067_C_savepoints_hide_new_proof_and_reacquire_shared_target_once_in_either_order()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await TransportSample(f);
        var q = await ClaimOnly(s);
        await EngineeringAction(f.H, "wms-warehouse", CertifyAction);
        var w = q.ConsumerLocator.WarehouseId;
        var c = CertificateRequest(q);
        await using var scope = f.Provider.CreateAsyncScope();
        var services = scope.ServiceProvider;
        services.GetRequiredService<ITenantContext>().CurrentTenantId = f.H.Tenant;
        var db = services.GetRequiredService<CP6Context>();
        var count = 0;
        f.Hook.Before = sql =>
        {
            if (sql.CommandText.Contains("pg_advisory_xact_lock") && sql.Parameters.Cast<NpgsqlParameter>()
                .Any(p => p.Value is string text && text.StartsWith("cp6.wms-space-target.v1/"))) count++;
            return Task.CompletedTask;
        };
        var local = new SpaceNonReceiptStoreV1(db);
        var remote = new SpaceNonReceiptStoreV1(f.H.Db);
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            var target = new SpaceTargetDefinitionStoreV1(db);
            await tx.CreateSavepointAsync("before_root");
            await target.Hold(default);
            await SpaceSourceIdentityService.HoldTargetAsync(db, default);
            Assert.Equal(1, count);
            await tx.RollbackToSavepointAsync("before_root");
            await SpaceSourceIdentityService.HoldTargetAsync(db, default);
            await target.Hold(default);
            Assert.Equal(2, count);
            await tx.RollbackAsync();
        }
        f.Hook.Before = null;
        var proof = await Issue(f, w, c);
        var copy = CertificateRequest(q);
        var staged = proof.Proof! with { Command = copy, ClaimId = Guid.NewGuid() };
        var bytes = Journal.Encode(staged);
        async Task Invisible()
        {
            Assert.Null(await local.ReadCommitted(w, copy.OperationId, default));
            await using var other = await f.H.Db.Database.BeginTransactionAsync();
            Assert.Null(await remote.ReadCommitted(w, copy.OperationId, default));
            await other.RollbackAsync();
        }
        await using (var outer = await db.Database.BeginTransactionAsync())
        {
            await outer.CreateSavepointAsync("before_write");
            await outer.CreateSavepointAsync("writing_proof");
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_wms_adoption_v1.non_receipts
                  (tenant_id,warehouse_id,operation_id,delivery_id,claim_id,consumer_id,slot,body,digest,raw)
                VALUES({f.H.Tenant},{w},{copy.OperationId},{copy.DeliveryId},{staged.ClaimId},{copy.ConsumerOperationId},
                       {staged.Slot},{bytes},{Journal.Digest(bytes)},{q.Raw})
                """);
            await new Journal(db).Store("Main.Wms.SpaceAdoption.NonReceipt.v1", staged.Version, copy.OperationId,
                f.H.User, Journal.Encode(copy), staged, [w, copy.DeliveryId, copy.AttemptId, staged.ClaimId,
                    copy.ConsumerOperationId], new { staged.ClaimId }, default);
            await Invisible();
            await outer.ReleaseSavepointAsync("writing_proof");
            await Invisible();
            await outer.RollbackToSavepointAsync("before_write");
            await Invisible();
            await outer.RollbackAsync();
        }
        await using var verify = await db.Database.BeginTransactionAsync();
        await Invisible();
        await verify.RollbackAsync();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1067_B_only_committed_claim_and_exact_locator_can_be_certified_and_missing_history_is_not_authority()
    {
        await using var f = await PrepareSeal(advanceLegacy: true, memberCount: 2);
        var s = await TransportSample(f);
        var q = await Activate(s);
        var w = q.ConsumerLocator.WarehouseId;
        var c = CertificateRequest(q);
        await EngineeringAction(f.H, "wms-warehouse", CertifyAction);
        Assert.Equal(409, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Issue(f, w, c))).Status);
        await PeerPublisher(s, f.H).SelectTransportAsync(q.AttemptId, q.AttemptRevision, "CLAIM", null, default);
        foreach (var changed in new[] { c with { PrecheckId = Guid.NewGuid() }, c with { Alias = "another" },
                     c with { ByteLength = c.ByteLength - 1 }, c with { ConsumerOperationId = Guid.NewGuid() },
                     c with { RawSha = new string('0', 64) } })
            Assert.Equal(409, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Issue(f, w, changed))).Status);
        foreach (var absent in new[] { c with { DeliveryId = Guid.NewGuid() }, c with { AttemptId = Guid.NewGuid() } })
            Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Issue(f, w, absent))).Status);
        Assert.Equal(0, await ProofCount(f));
        var result = await Issue(f, w, c);
        Assert.True(result.Effective);
        var db = f.H.Db.Database;
        // 只在隔离库模拟源端原日志归档缺口，保留仓库证明和屏障。
        await db.ExecuteSqlRawAsync("""
            ALTER TABLE cp6_main_owner_v1.operations DISABLE TRIGGER immutable;
            UPDATE cp6_main_owner_v1.operations SET input_sha256=repeat('0',64)
              WHERE owner='Main.Space.DeliveryEvent.v1';
            ALTER TABLE cp6_main_owner_v1.operations ENABLE TRIGGER immutable;
            """);
        var historical = await Adoptions(f.H).NonReceiptAsync(w, c.OperationId);
        Assert.Equal("HISTORICAL", historical.State);
        Assert.Equal(result.Proof, historical.Proof);
        Assert.False(historical.Effective);
        Assert.Equal(503, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            Issue(f, w, c with { OperationId = Guid.NewGuid() }))).Status);
        Assert.Equal("SPACE_DELIVERY_GENERATION_CLOSED",
            (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => ReceiveClaim(s, q))).Message);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1067_B_revoked_source_or_issue_authority_and_damaged_raw_never_create_a_barrier()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await TransportSample(f);
        var q = await ClaimOnly(s);
        var c = CertificateRequest(q);
        var w = q.ConsumerLocator.WarehouseId;
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Issue(f, w, c))).Status);
        await EngineeringAction(f.H, "wms-warehouse", CertifyAction);
        await RevokeTransferAction(f.H, "space", "model:read");
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Issue(f, w, c))).Status);
        await EngineeringAction(f.H, "space", "model:read");
        await f.H.Db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE cp6_space_publication_v1.deliveries DISABLE TRIGGER USER;
            UPDATE cp6_space_publication_v1.deliveries
              SET raw=set_byte(raw,0,32),raw_sha=encode(sha256(set_byte(raw,0,32)),'hex');
            ALTER TABLE cp6_space_publication_v1.deliveries ENABLE TRIGGER USER;
            """);
        Assert.Equal(503, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Issue(f, w, c))).Status);
        Assert.Equal(0, await ProofCount(f));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1067_D_forward_migration_preserves_each_old_receipt_and_grants_only_direct_original_groups()
    {
        var tenant = Guid.NewGuid();
        var name = await server.CreateIsolatedDatabaseAsync("20270125100000_QuoteOrderEffectFenceV1");
        await using var db = server.ContextForDatabase(name, new TenantContext { CurrentTenantId = tenant });
        var prefix = "nr_" + Guid.NewGuid().ToString("N");
        var reader = prefix + "_reader";
        var writer = prefix + "_writer";
        var member = prefix + "_member";
        var master = prefix + "_master";
        var prepare = $"""
            CREATE ROLE {writer} NOLOGIN;
            CREATE ROLE {reader} NOLOGIN;
            CREATE ROLE {member} NOLOGIN;
            CREATE ROLE {master} NOLOGIN;
            GRANT {writer} TO {member};
            GRANT USAGE ON SCHEMA cp6_wms_adoption_v1 TO {writer},{reader},{master};
            GRANT SELECT ON cp6_wms_adoption_v1.intakes TO {master};
            GRANT SELECT ON cp6_wms_adoption_v1.deliveries TO {reader};
            GRANT SELECT,INSERT ON cp6_wms_adoption_v1.deliveries TO {writer};
            """;
        await db.Database.ExecuteSqlRawAsync(prepare);
        var id = Guid.NewGuid();
        var raw = Journal.Encode(new { id });
        var digest = Journal.Digest(raw);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_wms_adoption_v1.intakes(tenant_id,warehouse_id,canonical_id,slot,body,digest)
              VALUES({tenant},{Guid.NewGuid()},{id},{digest},{raw},{digest});
            INSERT INTO cp6_wms_adoption_v1.deliveries(tenant_id,operation_id,canonical_id,raw,digest,part_sizes,alias,precheck_id)
              VALUES({tenant},{Guid.NewGuid()},{id},{raw},{digest},ARRAY[{raw.Length}],'old',{Guid.NewGuid()})
            """);
        Task<string[]> Originals() => db.Database.SqlQueryRaw<string>("""
            SELECT encode(sha256(convert_to(to_jsonb(i)::text,'UTF8')),'hex') AS "Value" FROM cp6_wms_adoption_v1.intakes i
            UNION ALL SELECT encode(sha256(convert_to(to_jsonb(d)::text,'UTF8')),'hex') FROM cp6_wms_adoption_v1.deliveries d
            ORDER BY 1
            """).ToArrayAsync();
        var before = await Originals();
        Assert.Equal(2, before.Length);
        await db.GetService<IMigrator>().MigrateAsync();
        Assert.Equal(before, await Originals());
        Assert.True(await db.Database.SqlQuery<bool>($"""
            SELECT NOT EXISTS(SELECT FROM cp6_wms_adoption_v1.non_receipts)
              AND has_table_privilege({member},'cp6_wms_adoption_v1.non_receipts','SELECT')
              AND has_column_privilege({member},'cp6_wms_adoption_v1.non_receipts','body','INSERT')
              AND NOT has_column_privilege({member},'cp6_wms_adoption_v1.non_receipts','recorded_xact','INSERT')
              AND has_table_privilege({reader},'cp6_wms_adoption_v1.non_receipts','SELECT')
              AND NOT has_any_column_privilege({reader},'cp6_wms_adoption_v1.non_receipts','INSERT')
              AND NOT has_table_privilege({master},'cp6_wms_adoption_v1.non_receipts','SELECT')
              AND NOT EXISTS(SELECT FROM pg_class c,LATERAL aclexplode(c.relacl) a
                WHERE c.oid='cp6_wms_adoption_v1.non_receipts'::regclass AND a.grantee IN (0,to_regrole({member})))
              AND NOT EXISTS(SELECT FROM pg_attribute b,LATERAL aclexplode(b.attacl) a
                WHERE b.attrelid='cp6_wms_adoption_v1.non_receipts'::regclass AND a.grantee IN (0,to_regrole({member})))
              AS "Value"
            """).SingleAsync());
        var revoke = $"REVOKE {writer} FROM {member}";
        await db.Database.ExecuteSqlRawAsync(revoke);
        Assert.False(await db.Database.SqlQuery<bool>($"""
            SELECT has_table_privilege({member},'cp6_wms_adoption_v1.non_receipts','SELECT')
              OR has_any_column_privilege({member},'cp6_wms_adoption_v1.non_receipts','INSERT') AS "Value"
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1067_D_group_member_issues_and_reads_under_role_from_first_lock_then_loses_access()
    {
        var member = "nr_" + Guid.NewGuid().ToString("N");
        await using var f = await PrepareSeal(advanceLegacy: true, member: member);
        var sample = await TransportSample(f);
        await GrantDeliveryAuthority(f, member);
        var q = await ClaimOnly(sample);
        var w = q.ConsumerLocator.WarehouseId;
        var c = CertificateRequest(q);
        await EngineeringAction(f.H, "wms-warehouse", CertifyAction);
        var group = member + "_group";
        var graph = OperationsOwnerV1.GraphTableNames(f.H.Db, OperationsOwnerV1.Location, true);
        var locks = string.Join(",", graph.Business.Concat(graph.Masters).Distinct());
        var grant = $"""
            GRANT UPDATE ON {locks} TO {group};
            GRANT SELECT ON cp6_scope_authorization_v1.environment TO {group};
            GRANT SELECT,UPDATE ON cp6_scope_authorization_v1.fences TO {group};
            GRANT EXECUTE ON FUNCTION cp6_scope_authorization_v1.writers_ready() TO {group};
            GRANT INSERT(tenant_id,warehouse_id,operation_id,delivery_id,claim_id,consumer_id,slot,body,digest,raw)
              ON cp6_wms_adoption_v1.non_receipts TO {group};
            """;
        await f.H.Db.Database.ExecuteSqlRawAsync(grant);
        var issued = await Issue(f, w, c);
        Assert.True(issued.Effective);
        await using var scope = f.Provider.CreateAsyncScope();
        var services = scope.ServiceProvider;
        services.GetRequiredService<ITenantContext>().CurrentTenantId = f.H.Tenant;
        var service = services.GetRequiredService<SpaceTargetAdoptionService>();
        Assert.Equal(issued, await service.NonReceiptAsync(w, c.OperationId));
        var revoke = $"REVOKE {group} FROM {member}";
        await f.H.Db.Database.ExecuteSqlRawAsync(revoke);
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.NonReceiptAsync(w, c.OperationId));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1067_A_same_operation_different_body_waits_and_conflicts_without_replacing_proof()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await TransportSample(f);
        var q = await ClaimOnly(s);
        await EngineeringAction(f.H, "wms-warehouse", CertifyAction);
        var w = q.ConsumerLocator.WarehouseId;
        var c = CertificateRequest(q);
        Task<SpaceNonReceiptViewV1>? later = null;
        var issued = await HoldWinner(f, "INSERT INTO cp6_wms_adoption_v1.non_receipts",
            () => Issue(f, w, c), () => later = Issue(f, w, c with { RawSha = new string('0', 64) }));
        Assert.Equal(409, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => later!)).Status);
        Assert.Equal(issued, await Adoptions(f.H).NonReceiptAsync(w, c.OperationId));
        Assert.Equal(1, await ProofCount(f));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1067_B_different_tenant_changed_member_and_foreign_authorization_cannot_supply_proof()
    {
        await using var f = await PrepareSeal(advanceLegacy: true, memberCount: 2);
        var s = await TransportSample(f);
        var q = await ClaimOnly(s);
        await EngineeringAction(f.H, "wms-warehouse", CertifyAction);
        var c = CertificateRequest(q);
        var w = q.ConsumerLocator.WarehouseId;
        var service = Adoptions(f.H);
        var store = new SpaceTargetDefinitionStoreV1(f.H.Db);
        var cut = (await store.Precheck(c.PrecheckId, null, default))!;
        var changed = cut with { Members = cut.Members.Skip(1).ToArray() };
        async Task ReplaceCut(SpaceTargetPrecheckV1 value)
        {
            var bytes = Journal.Encode(value);
            await f.H.Db.Database.ExecuteSqlInterpolatedAsync($"""
                ALTER TABLE cp6_wms_space_target_v1.prechecks DISABLE TRIGGER USER;
                UPDATE cp6_wms_space_target_v1.prechecks SET body={bytes},digest={Journal.Digest(bytes)}
                  WHERE operation_id={value.OperationId};
                ALTER TABLE cp6_wms_space_target_v1.prechecks ENABLE TRIGGER USER;
                """);
        }
        await ReplaceCut(changed);
        Assert.Equal(503, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Issue(f, w, c))).Status);
        Assert.Equal(0, await ProofCount(f));
        await ReplaceCut(cut);
        var issued = await Issue(f, w, c);
        var other = Guid.NewGuid();
        await using var foreign = server.ContextForDatabase(f.Database, new TenantContext { CurrentTenantId = other });
        await using (var tx = await foreign.Database.BeginTransactionAsync())
        {
            Assert.Null(await new SpaceNonReceiptStoreV1(foreign).ReadCommitted(w, c.OperationId, default));
            await tx.RollbackAsync();
        }
        var proof = issued.Proof!;
        async Task ReplaceProof(byte[] bytes)
        {
            await f.H.Db.Database.ExecuteSqlInterpolatedAsync($"""
                ALTER TABLE cp6_wms_adoption_v1.non_receipts DISABLE TRIGGER adoption_immutable;
                ALTER TABLE cp6_main_owner_v1.operations DISABLE TRIGGER immutable;
                UPDATE cp6_wms_adoption_v1.non_receipts SET body={bytes},digest={Journal.Digest(bytes)}
                  WHERE operation_id={c.OperationId};
                UPDATE cp6_main_owner_v1.operations SET result_bytes={bytes}
                  WHERE owner='Main.Wms.SpaceAdoption.NonReceipt.v1' AND operation_id={c.OperationId};
                ALTER TABLE cp6_main_owner_v1.operations ENABLE TRIGGER immutable;
                ALTER TABLE cp6_wms_adoption_v1.non_receipts ENABLE TRIGGER adoption_immutable;
                """);
        }
        foreach (var change in new[] { "missing", "null", "empty", "owner", "id", "digest", "version" })
        {
            var node = JsonSerializer.SerializeToNode(proof)!.AsObject();
            var reference = node["Authorization"]!.AsObject();
            switch (change)
            {
                case "missing": reference.Remove("Owner"); break;
                case "null": node["Authorization"] = null; break;
                case "empty": reference["Owner"] = ""; break;
                case "owner": reference["Owner"] = "WMS-MASTER-01"; break;
                case "id": reference["Id"] = Guid.NewGuid(); break;
                case "digest": reference["Digest"] = new string('1', 64); break;
                case "version": reference["Version"] = "2"; break;
            }
            await ReplaceProof(Journal.Encode(node));
            if (change is "id" or "digest" or "version")
                Assert.False((await service.NonReceiptAsync(w, c.OperationId)).Effective);
            else
                Assert.Equal(503, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                    service.NonReceiptAsync(w, c.OperationId))).Status);
        }
        await ReplaceProof(Journal.Encode(proof));
        Assert.Equal(issued, await service.NonReceiptAsync(w, c.OperationId));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1067_D_older_receipt_and_distinct_slot_survive_while_new_definition_retires_proof()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await TransportSample(f);
        var q = await ClaimOnly(s);
        var c = CertificateRequest(q);
        var w = q.ConsumerLocator.WarehouseId;
        var service = Adoptions(f.H);
        var old = Assert.Single(await service.ListAsync(w));
        var receipt = (await service.PrecheckAsync(w, old)).Receipt!;
        await EngineeringAction(f.H, "wms-warehouse", CertifyAction);
        var current = await Issue(f, w, c);
        Assert.True(current.Effective);
        Assert.Equal(receipt.Reference, (await service.PrecheckAsync(w, old)).Receipt!.Reference);

        // 同仓、同一批库位的另一个业务发布仍走原接收路径。只模拟外部批准。
        var original = SpaceAdoptionWireV1.Decode(PublicationDeliveryTransport.Parts(q)).Envelope.Publication;
        var cut = (await new SpaceTargetDefinitionStoreV1(f.H.Db).Precheck(c.PrecheckId, null, default))!;
        var versions = cut.Members.ToDictionary(m => m.SourceLocationId, m => m.SourcePublishRevision);
        var source = new SimulatedSpacePublisher();
        var sibling = original with { PublicationRef = "independent-publication", SourceId = Guid.NewGuid(),
            Items = original.Items.Select(i => i with { Revision = versions[i.SourceId] }).ToArray() };
        var other = await Adoptions(f.H, source).ReceiveAsync(w, Delivery(source, sibling, c.PrecheckId));
        Assert.Equal("RECEIVED", other.Transport);
        Assert.NotEqual(old, other.Plan.CanonicalId);
        var definitions = SpaceTargets(f.H);
        var definition = await definitions.ReadAsync(w, q.TargetId);
        await definitions.PublishAsync(w, q.TargetId, new(Guid.NewGuid(), definition.Definition,
            definition.MemberIds, definition.Mappings));
        var history = await service.NonReceiptAsync(w, c.OperationId);
        Assert.Equal(current.Proof, history.Proof);
        Assert.Equal("HISTORICAL", history.State);
        Assert.False(history.Effective);
        Assert.Equal("SPACE_DELIVERY_GENERATION_CLOSED",
            (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => ReceiveClaim(s, q))).Message);
    }
}
