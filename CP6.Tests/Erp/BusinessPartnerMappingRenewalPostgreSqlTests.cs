using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.ErpIntegration;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP0442_Explicit_selection_never_falls_back_to_a_live_observation()
    {
        await using var h = await Seed();
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
        using var http = new HttpClient();
        var source = new QuoteIntake(bridge, http);
        var f = await DirectSeal(h, intake: source);
        var current = DirectCommand(f, "ACCEPT");
        var wire = JsonSerializer.SerializeToNode(current)!.AsObject();
        Assert.False(wire.ContainsKey("MappingRenewalId"));
        wire["MappingRenewalId"] = Guid.NewGuid();
        var selected = wire.Deserialize<QuotePartnerCommandV1>()!;
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(f.Quote.Owner, selected));
        Assert.Equal("OWNER_PARTICIPANT_UNPROVEN", error.Message);
        Assert.Empty(await QuoteEffects(h.Db, selected.UseKey));
        Assert.Equal(current, (await Consume(f.Quote.Owner, current)).Command);
    }

    private static BpMappingRenewalCommandV1 RenewalFor(DirectQuote f, QuoteIntake source) =>
        new(Guid.NewGuid(), DirectLegal, source.Account, f.Quote.Body.Customer!.Id, 1, source.Semantic);

    private static Task<string[]> RenewalOriginals(CP6Context db) => db.Database.SqlQuery<string>($"""
        SELECT kind||'/'||encode(sha256(convert_to(body,'UTF8')),'hex') AS "Value" FROM (
          SELECT '关系' kind,to_jsonb(o)::text body FROM main_bp.mapping_revisions o WHERE tenant_id={db.CurrentTenantId}
          UNION ALL SELECT '头',to_jsonb(o)::text FROM main_bp.mapping_slots o WHERE tenant_id={db.CurrentTenantId}
          UNION ALL SELECT '认领',to_jsonb(o)::text FROM main_bp.mapping_reverse_claims o WHERE tenant_id={db.CurrentTenantId}
          UNION ALL SELECT '决定',to_jsonb(o)::text FROM main_bp.mapping_owner_decisions o WHERE tenant_id={db.CurrentTenantId}
          UNION ALL SELECT '事件',to_jsonb(o)::text FROM main_bp.mapping_events o WHERE tenant_id={db.CurrentTenantId}
          UNION ALL SELECT '观察',to_jsonb(o)::text FROM main_bp.mapping_account_observations o WHERE tenant_id={db.CurrentTenantId}
          UNION ALL SELECT '用途',to_jsonb(o)::text FROM main_bp.use_receipts o WHERE tenant_id={db.CurrentTenantId}
          UNION ALL SELECT '投递',to_jsonb(o)::text FROM main_bp.mapping_deliveries o WHERE tenant_id={db.CurrentTenantId}
        ) originals ORDER BY 1
        """).ToArrayAsync();

    private static Task<int[]> RenewalCounts(CP6Context db) => db.Database.SqlQuery<int>($"""
        SELECT count(*)::int AS "Value" FROM main_bp.mapping_renewals WHERE tenant_id={db.CurrentTenantId}
        UNION ALL SELECT count(*)::int FROM main_bp.mapping_renewal_commands WHERE tenant_id={db.CurrentTenantId}
        UNION ALL SELECT count(*)::int FROM main_bp.mapping_renewal_audit WHERE tenant_id={db.CurrentTenantId}
        """).ToArrayAsync();

    [CurrentPermissionPostgresFact]
    public async Task WP0442_R1_Ordinary_observation_bytes_cannot_be_replayed_for_renewal()
    {
        await using var h = await Seed();
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
        using var http = new HttpClient();
        var source = new QuoteIntake(bridge, http);
        var f = await DirectSeal(h, intake: source);
        var capture = new RenewalSource(h.Db, source.Mapping);
        var ws = MappingService(h, h.Db, f.Quote.Protection, capture);
        await ObserveAccount(ws, source.Account);
        capture.Replay = true;
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => ws.RenewMappingAsync(RenewalFor(f, source)));
        Assert.Equal((409, "ACCOUNT_ORIGINAL_REPLAYED"), (error.Status, error.Message));
        Assert.Equal(2, capture.Reads);
        Assert.Equal(new[] { 0, 0, 0 }, await RenewalCounts(h.Db));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0442_R1_Valid_other_customer_proof_in_same_tenant_cannot_be_selected()
    {
        await using var h = await Seed();
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
        using var http = new HttpClient();
        var source = new QuoteIntake(bridge, http) { NeedReplacement = true };
        // 两次建联均会推进法人修订，须在工程选版前完成。原报价仍指向第一个客户。
        var other = new QuoteIntake(bridge, http, Guid.NewGuid());
        source.AfterLink = async workspace =>
        {
            bridge.Account(other.Account, "00004104");
            other.Observation = await ObserveAccount(workspace, other.Account);
            var partner = source.Replacement;
            var linked = await QuoteIntake.Apply(workspace, await other.Preview(h, workspace, "LINK", partner.Id, partner.Code));
            other.Semantic = linked.GetProperty("receipt").GetProperty("mapping").GetProperty("semanticHash").GetString()!;
            await other.Guard(h, true);
        };
        var f = await DirectSeal(h, intake: source);
        var ws = MappingService(h, h.Db, f.Quote.Protection, source.Mapping);
        var proof = await ws.RenewMappingAsync(new(Guid.NewGuid(), DirectLegal, other.Account, source.Replacement.Id, 1, other.Semantic));
        var own = await ws.RenewMappingAsync(RenewalFor(f, source));
        Assert.Equal(own.Binding.Tenant, proof.Binding.Tenant);
        Assert.NotEqual(own.Binding.Command.BpId, proof.Binding.Command.BpId);
        var cmd = DirectCommand(f, "ACCEPT") with { MappingRenewalId = proof.ProofId };
        Assert.Equal("OWNER_PARTICIPANT_UNPROVEN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => Consume(f.Quote.Owner, cmd))).Message);
        Assert.Empty(await QuoteEffects(h.Db, cmd.UseKey));
        var saved = await Consume(f.Quote.Owner, cmd with { MappingRenewalId = own.ProofId });
        Assert.Contains(own.Reference, saved.Receipt.DependencyRefs);
        Assert.DoesNotContain(proof.Reference, saved.Receipt.DependencyRefs);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0442_R1_Foreign_keys_reject_other_slot_tenant_and_swapped_audit()
    {
        await using var h = await Seed();
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
        using var http = new HttpClient();
        var source = new QuoteIntake(bridge, http);
        var f = await DirectSeal(h, intake: source);
        var ws = MappingService(h, h.Db, f.Quote.Protection, source.Mapping);
        var saved = await ws.RenewMappingAsync(RenewalFor(f, source));
        var tenant = Guid.NewGuid();
        var wrongSlot = Guid.NewGuid();
        var foreignSlot = Guid.NewGuid();
        var db = h.Db.Database;
        await using var tx = await db.BeginTransactionAsync();
        await BpUseScopeGate.LockAsync(h.Db, DirectLegal, true, default);
        await db.ExecuteSqlInterpolatedAsync($"""
            SELECT main_bp.lock_use_scope({tenant},{DirectLegal},true);
            INSERT INTO main_bp.scopes VALUES({tenant},{DirectLegal},'另一租户',true,1,'BP-NORM-U15.0-1',true);
            INSERT INTO main_bp.mapping_slots(tenant_id,legal_entity_key,account_id,scope_identity)
            VALUES ({h.Tenant},{DirectLegal},{Guid.NewGuid()},{wrongSlot}),({tenant},{DirectLegal},{source.Account},{foreignSlot})
            """);
        Task<int> CopyProof(Guid id, Guid slot) => db.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO main_bp.mapping_renewals
            SELECT tenant_id,{id},legal_entity_key,account_id,bp_id,revision,{slot},decision_position,
                encode(sha256(uuid_send({id})),'hex'),source_as_of,expires_at,proof_hash,protected_proof
            FROM main_bp.mapping_renewals WHERE tenant_id={h.Tenant} AND proof_id={saved.ProofId}
            """);
        async Task<string?> Failure(Func<Task<int>> insert)
        {
            await tx.CreateSavepointAsync("attempt");
            try { Assert.True(await insert() > 0); return null; }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ForeignKeyViolation)
            {
                return ex.ConstraintName;
            }
            finally { await tx.RollbackToSavepointAsync("attempt"); }
        }
        var slotError = await Failure(() => CopyProof(Guid.NewGuid(), wrongSlot));
        var tenantError = await Failure(() => CopyProof(Guid.NewGuid(), foreignSlot));
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        Assert.Equal(1, await CopyProof(first, saved.Binding.Scope));
        Assert.Equal(1, await CopyProof(second, saved.Binding.Scope));
        Assert.Equal(2, await db.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO main_bp.mapping_renewal_commands
            SELECT tenant_id,{h.User},gen_random_uuid(),legal_entity_key,proof_id,sha256(protected_proof)
            FROM main_bp.mapping_renewals WHERE tenant_id={h.Tenant} AND proof_id IN ({first},{second})
            """));
        var auditError = await Failure(() => db.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO main_bp.mapping_renewal_audit
            SELECT tenant_id,actor_id,command_id,legal_entity_key,CASE WHEN proof_id={first} THEN {second} ELSE {first} END,
                now(),repeat('a',64) FROM main_bp.mapping_renewal_commands
            WHERE tenant_id={h.Tenant} AND proof_id IN ({first},{second})
            """));
        await tx.RollbackAsync();
        Assert.Equal(new[] { "mapping_renewal_slot_fk", "mapping_renewal_slot_fk", "mapping_renewal_audit_command_fk" },
            new[] { slotError, tenantError, auditError });
        Assert.Equal(new[] { 1, 1, 1 }, await RenewalCounts(h.Db));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0442_Expired_LINKED_renewed_once_selected_exactly_old_ISSUE_restored()
    {
        var clock = new QuoteWriteProbe();
        await using var h = await Seed(clock);
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
        using var http = new HttpClient();
        var source = new QuoteIntake(bridge, http);
        var f = await DirectSeal(h, intake: source);
        var q = f.Quote;
        var capture = new RenewalSource(h.Db, source.Mapping);
        var ws = MappingService(h, h.Db, q.Protection, capture);
        var issue = await Consume(q.Owner, DirectCommand(f));
        var old = await h.Db.Database.SqlQuery<DateTimeOffset>($"""
            SELECT expires_at AS "Value" FROM main_bp.mapping_account_observations
            WHERE tenant_id={h.Tenant} AND observation_id={source.Observation}
            """).SingleAsync();
        var accept = DirectCommand(f, "ACCEPT");
        // 只推进数据库验时，保留原始签认和旧观察的完整十分钟。未选证时新观察和 CONFIRM 都不续期。
        clock.FinalClock = old;
        async Task Expired()
        {
            Assert.Equal("OWNER_PARTICIPANT_UNPROVEN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                () => Consume(q.Owner, accept))).Message);
            Assert.Empty(await QuoteEffects(h.Db, accept.UseKey));
        }
        await Expired();
        await ws.ProbeMappingAccount(UseElement(new { legalEntityKey = DirectLegal, accountId = source.Account }), default);
        await Expired();
        await QuoteIntake.Apply(ws, await source.Preview(h, ws, "CONFIRM", q.Body.Customer!.Id, null));
        await Expired();
        var before = await RenewalOriginals(h.Db);
        var command = RenewalFor(f, source);
        var reads = capture.Reads;
        var proof = await ws.RenewMappingAsync(command);
        Assert.True(proof.ExpiresAt > old);
        Assert.Equal(proof.SourceAsOf.AddMinutes(10), proof.ExpiresAt);
        Assert.Equal(proof, await ws.RenewMappingAsync(command));
        Assert.Equal(proof, await ws.RecoverMappingRenewalAsync(DirectLegal, command.CommandId));
        Assert.Equal(reads + 1, capture.Reads);
        Assert.Equal("COMMAND_IDEMPOTENCY_CONFLICT", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => ws.RenewMappingAsync(command with { Revision = 2 }))).Message);
        capture.Replay = true;
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => ws.RenewMappingAsync(command with { CommandId = Guid.NewGuid() }));
        Assert.Equal(new[] { 1, 1, 1 }, await RenewalCounts(h.Db));
        Assert.Equal(before, await RenewalOriginals(h.Db));
        capture.Replay = false;
        var later = await ws.RenewMappingAsync(RenewalFor(f, source));
        Assert.NotEqual(proof.ProofId, later.ProofId);
        Assert.Equal(proof, await ws.RecoverMappingRenewalAsync(DirectLegal, command.CommandId));
        await Expired();
        var selected = accept with { MappingRenewalId = proof.ProofId };
        var result = await Consume(q.Owner, selected);
        Assert.Equal("SALES_CONFIRM", result.Receipt.Purpose);
        Assert.Contains(proof.Reference, result.Receipt.DependencyRefs);
        Assert.DoesNotContain(later.Reference, result.Receipt.DependencyRefs);
        Assert.Contains(result.Receipt.DependencyRefs, x => x.Purpose == "ACCOUNT_IDENTITY" && x.Digest == proof.BodyHash);
        Assert.DoesNotContain(proof.Reference, issue.Receipt.DependencyRefs);
        Assert.Equal(Digest(issue), Digest(await q.Owner.RecoverPartnerAsync(issue.Command.CommandKey)));
        Assert.Equal(Digest(result), Digest(await q.Owner.RecoverPartnerAsync(accept.CommandKey)));
        Assert.Equal(Digest(result), Digest(await Consume(q.Owner, selected)));
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(q.Owner, accept));
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            Consume(q.Owner, DirectCommand(f, "ACCEPT") with { MappingRenewalId = proof.ProofId }));
        Assert.Equal(2, await UseReceiptCount(h));
        var rows = await QuoteEffects(h.Db, accept.UseKey);
        Assert.Equal(2, rows.Length);
        Assert.Single(rows.Distinct());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0442_Unlink_relink_and_correction_do_not_rebind_an_old_proof()
    {
        foreach (var correction in new[] { false, true })
        {
            await using var h = await Seed();
            await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
            using var http = new HttpClient();
            var source = new QuoteIntake(bridge, http);
            var f = await DirectSeal(h, intake: source);
            var ws = MappingService(h, h.Db, f.Quote.Protection, source.Mapping);
            var req = RenewalFor(f, source);
            var proof = await ws.RenewMappingAsync(req);
            if (correction)
            {
                var preview = await PrepareCorrection(h, f, source, bridge, ws);
                var changed = await QuoteIntake.Apply(ws, preview);
                source.Semantic = changed.GetProperty("receipt").GetProperty("mapping").GetProperty("semanticHash").GetString()!;
                await source.Guard(h, true, 2);
            }
            else
            {
                await QuoteIntake.Apply(ws, await source.Preview(h, ws, "UNLINK", null, null));
                await source.Link(h, ws, f.Estimate);
                await source.Guard(h, true, 3);
            }
            var selected = DirectCommand(f, "ACCEPT") with { MappingRenewalId = proof.ProofId };
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(f.Quote.Owner, selected));
            Assert.Empty(await QuoteEffects(h.Db, selected.UseKey));
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                ws.RenewMappingAsync(req with { CommandId = Guid.NewGuid() }));
            Assert.Equal(proof, await ws.RecoverMappingRenewalAsync(DirectLegal, req.CommandId));
        }
    }

    private sealed class RenewalSource(CP6Context db, BusinessPartnerMappingAuthorityV1 source)
        : BusinessPartnerMappingAuthorityV1
    {
        internal int Reads;
        internal bool Replay;
        internal Func<Task>? AfterRead;
        internal Func<BusinessPartnerMappingOriginalV1, BusinessPartnerMappingOriginalV1?>? Alter;
        private BusinessPartnerMappingOriginalV1? cached;

        public override async Task<BusinessPartnerMappingOriginalV1?> ReadAsync(BusinessPartnerMappingAuthorityBindingV1 binding,
            string operation, byte[] requestBody, CancellationToken ct)
        {
            Assert.Null(db.Database.CurrentTransaction);
            Reads++;
            var data = Replay ? cached : await source.ReadAsync(binding, operation, requestBody, ct);
            if (AfterRead != null) await AfterRead();
            if (data == null) return null;
            cached = new(data.Body.ToArray(), data.ReceivedTrust.ToArray());
            return Alter == null ? data : Alter(data);
        }

        public override Task<BusinessPartnerMappingDeliveryResultV1?> DeliverAsync(BusinessPartnerMappingAuthorityBindingV1 binding,
            byte[] originalBody, string bodyHash, CancellationToken ct) => throw new InvalidOperationException();
        public override byte[]? SignDecision(BusinessPartnerMappingAuthorityBindingV1 binding, byte[] signingBytes)
            => source.SignDecision(binding, signingBytes);
        public override bool VerifyDecision(BusinessPartnerMappingAuthorityBindingV1 binding, byte[] signingBytes, byte[] signature)
            => source.VerifyDecision(binding, signingBytes, signature);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0442_Reject_wrong_account_version_authority_signature_and_changes_during_fetch()
    {
        await using var h = await Seed();
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
        using var http = new HttpClient();
        var source = new QuoteIntake(bridge, http);
        var f = await DirectSeal(h, intake: source);
        var capture = new RenewalSource(h.Db, source.Mapping);
        var ws = MappingService(h, h.Db, f.Quote.Protection, capture);
        var command = RenewalFor(f, source);
        async Task Reject()
        {
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => ws.RenewMappingAsync(command));
            Assert.Equal(new[] { 0, 0, 0 }, await RenewalCounts(h.Db));
        }
        bridge.Account(source.Account, "00004103", "INACTIVE");
        await Reject();
        bridge.Account(source.Account, "00004103", revision: "9007199254740992");
        await Reject();
        bridge.Account(source.Account, "00004104");
        await Reject();
        bridge.Account(source.Account, "00004103", wrongSignature: true);
        await Reject();
        bridge.Account(source.Account, "00004103");
        capture.Alter = _ => null;
        await Reject();
        capture.Alter = x => x with { Body = [.. x.Body, 32] };
        await Reject();
        foreach (var field in new[] { "authority", "epoch", "keyId", "bodyHash", "requestHash", "signatureBase64" })
        {
            foreach (var value in new string?[] { null, "", "wrong", "missing" })
            {
                capture.Alter = x =>
                {
                    var trust = JsonNode.Parse(x.ReceivedTrust)!.AsObject();
                    var property = trust.Single(p => string.Equals(p.Key, field, StringComparison.OrdinalIgnoreCase)).Key;
                    if (value == "missing") trust.Remove(property);
                    else trust[property] = value;
                    return x with { ReceivedTrust = JsonSerializer.SerializeToUtf8Bytes(trust) };
                };
                await Reject();
            }
        }
        capture.Alter = null;
        capture.AfterRead = () => source.Guard(h, false);
        await Reject();
        await source.Guard(h, true);
        var account = bridge.Binding("ACCOUNT_IDENTITY");
        capture.AfterRead = () => InstallMappingBinding(h, account with { Epoch = "next" });
        await Reject();
        await InstallMappingBinding(h, account);
        capture.AfterRead = null;
        var proof = await ws.RenewMappingAsync(command);
        var selected = DirectCommand(f, "ACCEPT") with { MappingRenewalId = proof.ProofId };
        async Task Denied()
        {
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(f.Quote.Owner, selected));
            Assert.Empty(await QuoteEffects(h.Db, selected.UseKey));
        }
        await source.Guard(h, false);
        await Denied();
        await source.Guard(h, true);
        var decision = bridge.Binding("ACC_MAPPING_AUTHORITY");
        await InstallMappingBinding(h, decision with { Epoch = "next" });
        await Denied();
        await InstallMappingBinding(h, decision);
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            await BpUseScopeGate.LockAsync(h.Db, DirectLegal, true, default);
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE main_bp.mapping_slots SET owner_conflict=true WHERE tenant_id={h.Tenant} AND account_id={source.Account}
                """);
            await tx.CommitAsync();
        }
        await Denied();
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => ws.RenewMappingAsync(RenewalFor(f, source)));
        Assert.Equal(proof, await ws.RecoverMappingRenewalAsync(DirectLegal, command.CommandId));
        Assert.Equal(new[] { 1, 1, 1 }, await RenewalCounts(h.Db));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0442_Hidden_original_same_shape_and_wrong_target_never_discloses_or_uses()
    {
        await using var h = await Seed();
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
        using var http = new HttpClient();
        var source = new QuoteIntake(bridge, http);
        var f = await DirectSeal(h, intake: source);
        var ws = MappingService(h, h.Db, f.Quote.Protection, source.Mapping);
        var req = RenewalFor(f, source);
        var proof = await ws.RenewMappingAsync(req);
        var selected = DirectCommand(f, "ACCEPT") with { MappingRenewalId = proof.ProofId };
        var wrong = DirectCommand(f) with { MappingRenewalId = proof.ProofId };
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(f.Quote.Owner, wrong));
        Assert.Empty(await QuoteEffects(h.Db, wrong.UseKey));
        foreach (var bad in new[] { req with { AccountId = Guid.NewGuid() }, req with { BpId = Guid.NewGuid() },
            req with { LegalEntityKey = "OTHER" }, req with { SemanticHash = new string('b', 64) } })
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => ws.RenewMappingAsync(bad with { CommandId = Guid.NewGuid() }));
        async Task<byte[]> Hidden(string legal, Guid id)
        {
            var e = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => ws.RecoverMappingRenewalAsync(legal, id));
            Assert.Equal(404, e.Status);
            return JsonSerializer.SerializeToUtf8Bytes(new { e.Status, e.Message });
        }
        var missing = await Hidden(DirectLegal, Guid.NewGuid());
        Assert.Equal(missing, await Hidden("OTHER", req.CommandId));
        var upper = Guid.Parse(req.CommandId.ToString("D").ToUpperInvariant());
        Assert.Equal(proof, await ws.RecoverMappingRenewalAsync(DirectLegal, upper));
        await h.Db.Sys_RoleActions.Where(x => x.RoleId == 72 && x.MenuId == 212 && x.ActionCode == "mapping.read")
            .ExecuteDeleteAsync();
        Assert.Equal(missing, await Hidden(DirectLegal, req.CommandId));
        Assert.Equal(missing, await Hidden(DirectLegal, Guid.NewGuid()));
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            ws.RenewMappingAsync(req with { Revision = 2 }))).Status);
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(f.Quote.Owner, selected));
        Assert.Empty(await QuoteEffects(h.Db, selected.UseKey));
        Assert.Equal(new[] { 1, 1, 1 }, await RenewalCounts(h.Db));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0442_Ordinary_member_writes_consumes_and_loses_rights_after_revoke()
    {
        await using var h = await Seed();
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
        using var http = new HttpClient();
        var source = new QuoteIntake(bridge, http);
        var f = await DirectSeal(h, intake: source);
        var group = "renew_group_" + Guid.NewGuid().ToString("N");
        var member = "renew_actor_" + Guid.NewGuid().ToString("N");
        var grants = QuoteGroupGrants(group, member) + $"""
            GRANT USAGE ON SCHEMA erp_integration TO {group};
            GRANT SELECT ON erp_integration.ic_handoff_v1,erp_integration.ic_inbox_v1,erp_integration.ic_slot_v1,
                erp_integration.ic_request_v1,erp_integration.ic_generation_v1,erp_integration.ic_result_v1,
                erp_integration.ic_decision_v1,erp_integration.ic_intake_v1,erp_integration.ic_command_v1,
                erp_integration.ic_execution_v1 TO {group};
            GRANT UPDATE(tenant_id) ON main_bp.mapping_slots,main_bp.mapping_reverse_claims,
                main_bp.mapping_use_guards,main_bp.mapping_authorities TO {group};
            GRANT INSERT ON main_bp.mapping_renewals,main_bp.mapping_renewal_commands,main_bp.mapping_renewal_audit,
                main_bp.use_receipts TO {group};
            """;
        await h.Db.Database.ExecuteSqlRawAsync(grants);
        var clock = new QuoteWriteProbe();
        await using var business = server.Context(new TenantContext { CurrentTenantId = h.Tenant }, null, clock);
        await business.Database.OpenConnectionAsync();
        var change = $"SET ROLE {member}";
        await business.Database.ExecuteSqlRawAsync(change);
        try
        {
            var restricted = h with { Db = business };
            var ws = MappingService(restricted, business, f.Quote.Protection, source.Mapping);
            var req = RenewalFor(f, source);
            var proof = await ws.RenewMappingAsync(req);
            Assert.Equal(proof, await ws.RecoverMappingRenewalAsync(DirectLegal, req.CommandId));
            var owner = DirectOwner(restricted, f, source: source);
            var selected = DirectCommand(f, "ACCEPT") with { MappingRenewalId = proof.ProofId };
            // 证明已固定后才由另一连接放行报价根，模拟最终验时恰好到期，两侧暂写必须一起回滚。
            await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
            await using (var pause = await h.Db.Database.BeginTransactionAsync())
            {
                await new FormalQuoteStoreV1(h.Db, ScopeEnvironment, "REAL", f.Quote.Protection).Hold("root", f.Quote.Root, default);
                var pending = Consume(owner, selected);
                try
                {
                    await WaitForQuoteWriter(observer, ((NpgsqlConnection)h.Db.Database.GetDbConnection()).ProcessID,
                        ((NpgsqlConnection)business.Database.GetDbConnection()).ProcessID, "advisory");
                    clock.FinalClock = proof.ExpiresAt;
                }
                finally { await pause.RollbackAsync(); }
                await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => pending);
                Assert.Equal(1, clock.ClockReads);
                Assert.Empty(await QuoteEffects(observer, selected.UseKey));
            }
            clock.FinalClock = null;
            Assert.Contains(proof.Reference, (await Consume(owner, selected)).Receipt.DependencyRefs);
            Assert.Equal(2, (await QuoteEffects(h.Db, selected.UseKey)).Length);
            var revoke = $"REVOKE {group} FROM {member}";
            await h.Db.Database.ExecuteSqlRawAsync(revoke);
            Assert.False(await business.Database.SqlQueryRaw<bool>("""
                SELECT has_schema_privilege(current_user,'main_bp','USAGE') AS "Value"
                """).SingleAsync());
            // 成员已不能解析模式内的表名，由配置连接按成员身份逐表核实实际失权。
            Assert.False(await h.Db.Database.SqlQuery<bool>($"""
                SELECT has_table_privilege({member}::name,'main_bp.mapping_renewals','SELECT,INSERT')
                    OR has_table_privilege({member}::name,'main_bp.mapping_renewal_commands','SELECT,INSERT')
                    OR has_table_privilege({member}::name,'main_bp.mapping_renewal_audit','SELECT,INSERT') AS "Value"
                """).SingleAsync());
        }
        finally { await business.Database.ExecuteSqlRawAsync("RESET ROLE"); }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0442_Manual_quote_never_accepts_selection_and_foreign_proof_is_hidden()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h);
        var req = DirectCommand(f, "ACCEPT");
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(f.Quote.Owner,
            req with { MappingRenewalId = Guid.NewGuid() }));
        Assert.Empty(await QuoteEffects(h.Db, req.UseKey));
        var direct = await Consume(f.Quote.Owner, req);
        Assert.Null(direct.Receipt.Mapping);
        Assert.DoesNotContain(direct.Receipt.DependencyRefs, x => x.Purpose == "ACCOUNT_MAPPING_RENEWAL");
        await using var second = await Seed();
        await using var bridge = await MappingOwnerFixture.Start(second.Tenant, DirectLegal);
        using var http = new HttpClient();
        var source = new QuoteIntake(bridge, http);
        var other = await DirectSeal(second, intake: source);
        var ws = MappingService(second, second.Db, other.Quote.Protection, source.Mapping);
        var command = RenewalFor(other, source);
        var proof = await ws.RenewMappingAsync(command);
        await using var third = await Seed();
        await using var origin = await MappingOwnerFixture.Start(third.Tenant, DirectLegal);
        var intake = new QuoteIntake(origin, http);
        var target = await DirectSeal(third, intake: intake);
        var cross = DirectCommand(target, "ACCEPT") with { MappingRenewalId = proof.ProofId };
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(target.Quote.Owner, cross));
        var foreign = MappingService(third, third.Db, target.Quote.Protection, intake.Mapping);
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            foreign.RecoverMappingRenewalAsync(DirectLegal, command.CommandId))).Status);
        Assert.Empty(await QuoteEffects(third.Db, cross.UseKey));
    }
}
