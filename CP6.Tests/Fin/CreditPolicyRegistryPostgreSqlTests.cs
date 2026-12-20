using System.Data;
using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using CP6.Entity.Contracts.FinCredit;
using CP6.Entity.DomainModels.Sys;
using CP6.Persistence.PostgreSql.Contracts;
using CP6.Tests.Platform;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Npgsql;
using static CP6.Core.Services.Fin.CreditIdentityWireV1;

namespace CP6.Tests.Fin;

[Collection("TenantManagementPostgres")]
public sealed partial class CreditPolicyRegistryPostgreSqlTests(TenantManagementPostgresFixture server)
{
    private const int Role = 32755;
    private const string Menu = "fin-cost";
    private const string Consumer = "SIMULATED-Credit-identity-consumer/1";
    private const string Action = "ORDER_CREATE";
    private static readonly DateTimeOffset EffectiveFrom = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly LedgerDate = new(2026, 11, 1);
    private static readonly string InputDigest = Hash("SIMULATED request"u8.ToArray());

    [CurrentPermissionPostgresFact]
    public async Task WP1105_core_migration_installs_empty_credit_owner_registry()
    {
        var tenant = Guid.NewGuid();
        await using var db = server.Context(new TenantContext { CurrentTenantId = tenant });
        Assert.True(await db.Database.SqlQueryRaw<bool>("""
            SELECT to_regclass('cp6_fin_credit_v1.scope_bindings') IS NOT NULL
                AND to_regclass('cp6_fin_credit_v1.policies') IS NOT NULL AS "Value"
            """).SingleAsync());
        Assert.Equal(0L, await db.Database.SqlQuery<long>($"""
            SELECT count(*) AS "Value" FROM cp6_fin_credit_v1.policies WHERE tenant_id={tenant}
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1105_reference_type_and_long_unicode_survive_both_scope_directions_and_gl_is_fenced()
    {
        var setup = await Seed();
        var scope = await Bind(setup);
        Assert.Equal("SCOPE_BINDING_CONFLICT", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Bind(setup))).Message);
        var a = Reference(scope, "CreditEvaluation");
        var b = Reference(scope, "CreditReservation");
        await RegisterReference(setup, scope, a);
        await RegisterReference(setup, scope, b);
        Assert.NotEqual(a.Target, b.Target);
        Assert.Equal(a.Body.Original with { Type = b.Body.Original.Type }, b.Body.Original);
        Assert.Equal(200, a.Body.Original.Id.EnumerateRunes().Count());
        await InUow(setup, async db =>
        {
            var service = Registry(db);
            Assert.Equal(scope.Digest, (await service.FindCurrentInUowAsync(setup.Actor, setup.Source, default)).Digest);
            Assert.Equal(scope.Digest, (await service.FindCurrentInUowAsync(setup.Actor, setup.Target, default)).Digest);
            foreach (var expected in new[] { a, b })
            {
                var original = await service.ResolveHistoricalInUowAsync(setup.Ledger, setup.Actor, expected.Target, default);
                Assert.Equal(Bytes(expected), Bytes(original));
                Assert.Equal(expected.Body.OriginalWireDigest, Hash(Convert.FromBase64String(original.Body.OriginalWireUtf8Base64)));
                Assert.Equal("NONE", original.Body.AccountingAuthority);
                var source = new CostPolicyRefV1(original.Target.Owner, original.Target.Id, original.Target.Version, original.Target.Digest, "SOURCE_FACT");
                var amount = new GlSourceAmountV1("KNOWN", "CNY", "1", [source]);
                var envelope = new GlSourceEnvelopeV1("gl.source/1.0", setup.Target, Guid.NewGuid(), original.Target.Owner,
                    source.Id, "LINE", source.Version, "模拟信用 PASS", "INVOICE", source,
                    [new("LINE", source.Version, source, "1", amount, amount, "ENTERPRISE_OWNED", [source])],
                    "COMPLETE", LedgerDate, "CNY", source, source, [new("SOURCE_FACT", source)], [], null, null, InputDigest);
                Assert.Equal("SOURCE_EVENT_UNSUPPORTED",
                    Assert.Throws<OrderPriceCorrectionException>(() => GlSourceWireV1.Envelope(GlSourceWireV1.Bytes(envelope))).Message);
            }

            var row = await db.Database.SqlQuery<byte[]>($"""
                SELECT original_wire AS "Value" FROM cp6_fin_credit_v1.reference_bindings WHERE binding_id={a.Body.BindingId}
                """).SingleAsync();
            Assert.Equal(Convert.FromBase64String(a.Body.OriginalWireUtf8Base64), row);
            Assert.Equal(setup.Actor, await db.Database.SqlQuery<Guid>($"""
                SELECT registered_by AS "Value" FROM cp6_fin_credit_v1.reference_bindings WHERE binding_id={a.Body.BindingId}
                """).SingleAsync());
            var caseChanged = setup.Source with { TenantId = setup.Source.TenantId.ToLowerInvariant() };
            await AssertHidden(() => service.FindCurrentInUowAsync(setup.Actor, caseChanged, default));
            return true;
        });
    }

    [Fact]
    public void WP1105_identity_rejects_unverified_proof_altered_bytes_duplicates_and_noncanonical_target()
    {
        var source = new CreditScopeV1("SIM-租户", "SIM-法人", "SIM-账", "SIM-环境", "PRODUCTION");
        var target = new FinanceScopeV1("SIM-ENV", Guid.NewGuid(), "SIM-LE", "SIM-GL", "REAL");
        var body = new CreditScopeBindingBodyV1(Guid.NewGuid(), "1", "ACTIVE", source, target,
            [new("TENANT", source.TenantId, target.TenantId.ToString("D"), SimProof("T")),
             new("ENVIRONMENT", source.EnvironmentId, target.EnvironmentId, SimProof("E")),
             new("LEGAL_ENTITY", source.LegalEntityId, target.LegalEntityKey, SimProof("L")),
             new("LEDGER", source.LedgerId, target.LedgerKey, SimProof("G"))],
            SimProof("CREDIT"), SimProof("GL"), UtcText(EffectiveFrom), null);
        var scope = new CreditScopeBindingV1(body, Digest(ScopeContract, body));
        Validate(scope);
        var expected = Reference(scope, "CreditEvaluation");
        var original = Convert.FromBase64String(expected.Body.OriginalWireUtf8Base64);
        Assert.Equal(original, Validate(expected, scope));
        var malformed = new[]
        {
            Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(original).Trim().Insert(1, "\"owner\":\"SIMULATED-CREDIT\",")),
            Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(original).Trim().Insert(1, "\"unregistered\":null,")),
            new byte[] { 0xed, 0xa0, 0x80 },
            Bytes(expected.Body.Original with { Id = expected.Body.Original.Id.Normalize() })
        };
        foreach (var wire in malformed)
        {
            var tampered = expected.Body with { OriginalWireUtf8Base64 = Convert.ToBase64String(wire), OriginalWireDigest = Hash(wire) };
            var digest = Digest(RefContract, tampered);
            Assert.Equal("REFERENCE_PROOF_INVALID", Assert.Throws<OrderPriceCorrectionException>(() =>
                Validate(new(tampered, digest, expected.Target with { Digest = digest }), scope)).Message);
        }
        var uppercaseAlias = body.Aliases[0] with { Target = target.TenantId.ToString("D").ToUpperInvariant() };
        var changed = body with { Aliases = [uppercaseAlias, .. body.Aliases.Skip(1)] };
        Assert.Throws<OrderPriceCorrectionException>(() => Validate(new CreditScopeBindingV1(changed, Digest(ScopeContract, changed))));
        foreach (var invalid in new[] { body with { Target = target with { Mode = "DEMO" } }, body with { Revision = "01" } })
            Assert.Throws<OrderPriceCorrectionException>(() => Validate(new CreditScopeBindingV1(invalid, Digest(ScopeContract, invalid))));

        var vectorId = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var vectorSource = new CreditScopeV1("tenant " + new string('x', 190), "legal", "ledger", "production-environment", "PRODUCTION");
        var vectorTarget = new FinanceScopeV1("prod-1", vectorId, "legal-1", "ledger-1", "REAL");
        CreditIdentityProofV1 Proof(string id) => new("TEST-OWNER", id, "1", new('a', 64), "TEST-PROOF/1");
        var vector = new CreditScopeBindingBodyV1(vectorId, "1", "ACTIVE", vectorSource, vectorTarget,
            [new("TENANT", vectorSource.TenantId, vectorId.ToString("D"), Proof("TENANT")),
             new("ENVIRONMENT", vectorSource.EnvironmentId, vectorTarget.EnvironmentId, Proof("ENVIRONMENT")),
             new("LEGAL_ENTITY", vectorSource.LegalEntityId, vectorTarget.LegalEntityKey, Proof("LEGAL_ENTITY")),
             new("LEDGER", vectorSource.LedgerId, vectorTarget.LedgerKey, Proof("LEDGER"))],
            Proof("source-authority"), Proof("target-authority"), "2026-10-11T12:00:00.000Z", null);
        // 财务补充合同 contract-vectors.json 的原域分离摘要。
        Validate(new CreditScopeBindingV1(vector, "467349d841827304a7006826077909c41aaebbf00a1a0af7d403d8b64a54db06"));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1105_whitelist_and_scope_successor_keep_original_replay_and_hide_on_revocation()
    {
        var setup = await Seed();
        var scope = await Bind(setup);
        var reference = Reference(scope, "CreditEvaluation");
        await RegisterReference(setup, scope, reference, whitelist: false, expectedError: "REFERENCE_TYPE_UNREGISTERED");
        await RegisterReference(setup, scope, reference);

        var operation = Guid.NewGuid().ToString("D");
        var original = await Use(setup, scope, reference, operation);
        var successor = await Bind(setup, scope);
        Assert.Equal("2", successor.Body.Revision);
        var retired = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Use(setup, scope, reference, "SIM-new-use"));
        Assert.Equal("BINDING_RETIRED", retired.Message);
        Assert.Equal(Bytes(original), Bytes(await Use(setup, scope, reference, operation)));
        Assert.Equal(Bytes(original), Bytes(await Recover(setup, operation)));
        var conflict = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Use(setup, scope, reference, operation, new('e', 64)));
        Assert.Equal((409, "BINDING_USE_CONFLICT"), (conflict.Status, conflict.Message));

        await using var authority = Context(setup);
        foreach (var permission in new[] { "whitelist", "field", "scope", "action", "membership", "menu" })
        {
            await Flip(permission, false);
            var missing = await AssertHidden(() => Recover(setup, "SIM-absent"));
            Assert.Equal(missing, await AssertHidden(() => Recover(setup, operation)));
            Assert.Equal(missing, await AssertHidden(() => Use(setup, scope, reference, operation, new('e', 64))));
            if (permission == "whitelist")
            {
                var hiddenCommands = await TraceRecovery(operation);
                Assert.Single(hiddenCommands);
                Assert.Equal(await TraceRecovery("SIM-absent"), hiddenCommands);
            }
            await Flip(permission, true);
            Assert.Equal(Bytes(original), Bytes(await Recover(setup, operation)));
        }
        Assert.Equal(await AssertHidden(() => Recover(setup, "SIM-absent")),
            await AssertHidden(() => Recover(setup with { Target = setup.Target with { TenantId = Guid.NewGuid() } }, operation)));
        return;

        async Task<string[]> TraceRecovery(string key)
        {
            var trace = new CreditRecoveryTrace();
            await using var db = Context(setup, trace);
            await using var tx = await db.Database.BeginTransactionAsync();
            await AssertHidden(() => Registry(db).ReadUseInUowAsync(setup.Ledger, setup.Actor, key, default));
            return trace.Commands.ToArray();
        }

        async Task Flip(string permission, bool enabled)
        {
            switch (permission)
            {
                case "whitelist":
                    await authority.Database.ExecuteSqlInterpolatedAsync($"""
                        UPDATE cp6_fin_credit_v1.consumer_rules SET enabled={enabled} WHERE tenant_id={setup.Target.TenantId}
                        """);
                    break;
                case "field":
                    if (enabled) await authority.Sys_RoleFieldPerms.Where(row => row.RoleId == Role).ExecuteDeleteAsync();
                    else
                    {
                        authority.Sys_RoleFieldPerms.Add(new() { RoleId = Role, ResourceKey = Menu, FieldName = "CreditLimit", Access = 3 });
                        await authority.SaveChangesAsync();
                    }
                    break;
                case "scope":
                    if (enabled) await authority.Sys_RoleDataScopes.Where(row => row.RoleId == Role).ExecuteDeleteAsync();
                    else
                    {
                        authority.Sys_RoleDataScopes.Add(new() { RoleId = Role, ResourceKey = Menu, ScopeType = 1 });
                        await authority.SaveChangesAsync();
                    }
                    break;
                case "action":
                    if (enabled)
                    {
                        authority.Sys_RoleActions.Add(new() { RoleId = Role, MenuId = setup.MenuId, ActionCode = "query" });
                        await authority.SaveChangesAsync();
                    }
                    else await authority.Sys_RoleActions.Where(row => row.MenuId == setup.MenuId && row.RoleId == Role).ExecuteDeleteAsync();
                    break;
                case "membership":
                    await authority.Database.ExecuteSqlInterpolatedAsync($"""
                        UPDATE cp6_fin_mfg_v1.members SET enabled={enabled} WHERE tenant_id={setup.Target.TenantId} AND ledger_id={setup.Ledger}
                        """);
                    break;
                case "menu":
                    await authority.Sys_Menus.Where(row => row.MenuId == setup.MenuId).ExecuteUpdateAsync(set => set.SetProperty(row => row.Enable, enabled));
                    break;
            }
            authority.ChangeTracker.Clear();
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1105_effective_policy_uses_committed_interval_and_explicit_missing_zero_unlimited_modes()
    {
        var setup = await Seed();
        await Bind(setup);
        var first = Policy(setup, "BLOCK", "ZERO_LIMIT", EffectiveFrom, EffectiveFrom.AddDays(3));
        foreach (var invalid in new[] {
            first with { MissingLimitMode = null! },
            first with { ExposureRules = [first.ExposureRules[1], .. first.ExposureRules.Skip(1)] },
            first with { ExposureRules = [first.ExposureRules[0] with { Sign = "SUBTRACT" }, .. first.ExposureRules.Skip(1)] },
            first with { ApprovedByOwnerRef = null },
            first with { Version = "01" }
        })
        {
            var candidate = invalid.MissingLimitMode is null ? invalid : invalid with { Digest = CreditPolicyWireV1.DigestOf(invalid) };
            Assert.Equal("POLICY_UNAVAILABLE", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                RegisterPolicy(setup, candidate))).Message);
        }
        await Approve(setup, first);
        await InUow(setup, async db =>
        {
            var service = PolicyOwner(db, setup);
            await service.RegisterInUowAsync(setup.Ledger, setup.Actor, first, default);
            Assert.Null(await service.EffectiveInUowAsync(setup.Ledger, setup.Actor, Action, EffectiveFrom, default));
            return true;
        });
        var loaded = await Effective(setup, EffectiveFrom);
        Assert.NotNull(loaded);
        Assert.Equal(first.Digest, loaded.Digest);
        Assert.Equal(6, loaded.ExposureRules.Length);
        Assert.Equal("BLOCK", CreditPolicyWireV1.ApplyLimit(loaded, null).Disposition);
        Assert.Equal(new CreditLimitResultV1("ZERO", "0", null), CreditPolicyWireV1.ApplyLimit(loaded, "0"));
        Assert.Null(await Effective(setup, EffectiveFrom.AddTicks(-1)));
        Assert.Null(await Effective(setup, EffectiveFrom.AddDays(3)));

        var overlap = Policy(setup, "BLOCK", "ZERO_LIMIT", EffectiveFrom.AddDays(1), EffectiveFrom.AddDays(2));
        await Approve(setup, overlap);
        var conflict = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => RegisterPolicy(setup, overlap));
        Assert.Equal("CREDIT_POLICY_INTERVAL_CONFLICT", conflict.Message);

        var next = Policy(setup, "MANUAL_REVIEW", "EXPLICIT_UNLIMITED", EffectiveFrom.AddDays(3), EffectiveFrom.AddDays(5));
        await Approve(setup, next, allowUnlimited: false);
        Assert.Equal("POLICY_UNAVAILABLE",
            (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => RegisterPolicy(setup, next))).Message);
        Assert.Null(await Effective(setup, EffectiveFrom.AddDays(3)));
        await Approve(setup, next);
        await RegisterPolicy(setup, next);
        loaded = await Effective(setup, EffectiveFrom.AddDays(3));
        Assert.NotNull(loaded);
        Assert.Equal("MANUAL_REVIEW", CreditPolicyWireV1.ApplyLimit(loaded, null).Disposition);
        var unlimited = CreditPolicyWireV1.ApplyLimit(loaded, "0");
        Assert.Equal("EXPLICIT_UNLIMITED", unlimited.Disposition);
        Assert.Equal(next.UnlimitedReasonRef, unlimited.UnlimitedReasonRef);
        Assert.False(unlimited.IsExecutionPermit);

        var all = Policy(setup, "EXPLICIT_UNLIMITED", "BLOCK", EffectiveFrom.AddDays(5), null);
        await Approve(setup, all);
        await RegisterPolicy(setup, all);
        loaded = await Effective(setup, EffectiveFrom.AddDays(5));
        Assert.NotNull(loaded);
        Assert.Equal("EXPLICIT_UNLIMITED", CreditPolicyWireV1.ApplyLimit(loaded, null).Disposition);
        Assert.Equal("BLOCK", CreditPolicyWireV1.ApplyLimit(loaded, "0").Disposition);

        await using var context = Context(setup);
        var view = await PolicyOwner(context, setup).ReadEffectiveAsync(setup.ContextId, setup.Source.LegalEntityId, Action, first.EffectiveFrom, default);
        Assert.Equal(("ACTIVE", first.Digest, true), (view.Status, view.PolicyRef.Digest, view.ModesVisible));
        Assert.Equal("POLICY_UNAVAILABLE", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => PolicyOwner(context, setup)
            .ReadEffectiveAsync(setup.ContextId, null, Action, UtcText(EffectiveFrom.AddDays(-1)), default))).Message);
        Assert.Equal("CREDIT_AS_OF_INVALID", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => PolicyOwner(context, setup)
            .ReadEffectiveAsync(setup.ContextId, null, Action, "2026-02-30T00:00:00.000Z", default))).Message);
        Assert.Equal(400, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => PolicyOwner(context, setup)
            .ReadEffectiveAsync(setup.ContextId, null, Action.ToLowerInvariant(), null, default))).Status);

        await using var connection = await server.LocalCluster.OpenOwnerAsync(TenantManagementPostgresFixture.Database);
        const string exact = "123456789012345678901234567891.12345678";
        var parsed = CreditAmount.Parse(exact, CreditAmountProfile.NonNegative);
        await using var command = new NpgsqlCommand("SELECT @coefficient::numeric(38,0),@scale::smallint", connection);
        command.Parameters.AddRange(ExactValueStorage.CreditParameters(parsed, CreditAmountProfile.NonNegative));
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        var roundTrip = ExactValueStorage.ReadCredit(reader, 0, 1, CreditAmountProfile.NonNegative)!.Value.ToFieldString(CreditAmountProfile.NonNegative);
        Assert.Equal(exact, CreditPolicyWireV1.ApplyLimit(loaded, roundTrip).Limit);
        Assert.Equal(new string('9', 38), CreditPolicyWireV1.ApplyLimit(loaded, new string('9', 38)).Limit);
        foreach (var invalid in new[] { "0.0", "-0", "1e3", new string('9', 39) })
            Assert.Equal(400, Assert.Throws<OrderPriceCorrectionException>(() => CreditPolicyWireV1.ApplyLimit(loaded, invalid)).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1105_recovery_rolls_back_competing_effect_and_recovers_lost_commit_by_original_key()
    {
        var setup = await Seed();
        var scope = await Bind(setup);
        var reference = Reference(scope, "CreditEvaluation");
        await RegisterReference(setup, scope, reference);
        await InUow(setup, db => Registry(db).UseInUowAsync(setup.Ledger, setup.Actor, "SIM-rollback",
            ProofFor(scope), reference.Target, Consumer, InputDigest, default), commit: false);
        await AssertHidden(() => Recover(setup, "SIM-rollback"));

        var operation = Guid.NewGuid().ToString("D");
        await using var first = Context(setup, new LoseCommitReply());
        await using var tx = await first.Database.BeginTransactionAsync();
        var result = await Registry(first).UseInUowAsync(setup.Ledger, setup.Actor, operation,
            ProofFor(scope), reference.Target, Consumer, InputDigest, default);
        var competing = Use(setup, scope, reference, operation);
        Assert.NotSame(competing, await Task.WhenAny(competing, Task.Delay(150)));
        await Assert.ThrowsAsync<IOException>(() => tx.CommitAsync());
        Assert.Equal(Bytes(result), Bytes(await competing.WaitAsync(TimeSpan.FromSeconds(30))));
        Assert.Equal(Bytes(result), Bytes(await Recover(setup, operation)));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1105_actual_credit_http_reads_closed_policy_wire_and_hides_original_use_after_permission_change()
    {
        var setup = await Seed();
        var scope = await Bind(setup);
        var reference = Reference(scope, "CreditEvaluation");
        await RegisterReference(setup, scope, reference);
        var operation = Guid.NewGuid().ToString("D");
        var receipt = await Use(setup, scope, reference, operation);
        var policy = Policy(setup, "BLOCK", "ZERO_LIMIT", EffectiveFrom, null);
        await Approve(setup, policy);
        await RegisterPolicy(setup, policy);
        var exposure = await SeedCreditExposure(setup);

        await using var db = Context(setup);
        var actor = await db.Sys_Users.SingleAsync(row => row.Id == setup.Actor);
        var simulatedSecret = Guid.NewGuid().ToString("N") + "Aa1!";
        actor.Password = BCrypt.Net.BCrypt.HashPassword(simulatedSecret, 4);
        actor.PasswordChangedAt = DateTime.Now;
        await db.SaveChangesAsync();
        await using var host = await AuthenticationApiProcess.Start(db.Database.GetConnectionString()!,
            new Dictionary<string, string> { ["FinanceCosting__EnvironmentId"] = setup.Target.EnvironmentId });
        var range = Environment.GetEnvironmentVariable("CP6_TEST_OWNED_HTTP_PORTS");
        Assert.True(IsCreditHttpOrigin(host.Origin, range), $"信用政策 HTTP 回环地址 {host.Origin} 不符合端口分配：{range}。");
        using var login = await host.Send(new(HttpMethod.Post, "api/auth/login")
        {
            Content = JsonContent.Create(new { actor.UserName, Password = simulatedSecret, TenantCode = setup.Target.TenantId.ToString("N") })
        });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var cookie = login.Headers.GetValues("Set-Cookie").Single(value => value.StartsWith("cp6_at=", StringComparison.Ordinal)).Split(';')[0];
        const string endpoint = "api/fin/credit/v1/policies/effective?action=ORDER_CREATE";
        using var allowed = await Get(endpoint);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        using var json = JsonDocument.Parse(await allowed.Content.ReadAsByteArrayAsync());
        Assert.Equal(new[] { "asOf", "componentKinds", "effectiveFrom", "effectiveTo", "etag", "missingLimitMode", "modesVisible",
                "policyCurrency", "policyRef", "protectedAction", "redactedFields", "reservationTtlSeconds", "scope", "status", "zeroLimitMode" },
            json.RootElement.EnumerateObject().Select(member => member.Name).Order(StringComparer.Ordinal));
        Assert.Equal($"\"{policy.Digest}\"", allowed.Headers.ETag!.Tag);
        Assert.True(allowed.Headers.CacheControl!.NoStore);
        Assert.True(json.RootElement.GetProperty("modesVisible").GetBoolean());
        using var exposureReply = await Get($"api/fin/credit/v1/partners/{exposure.Partner:D}/credit-context?action=ORDER_CREATE");
        Assert.Equal(HttpStatusCode.OK, exposureReply.StatusCode);
        Assert.True(exposureReply.Headers.CacheControl!.NoStore);
        using var exposureBody = JsonDocument.Parse(await exposureReply.Content.ReadAsByteArrayAsync());
        Assert.Equal("UNKNOWN", exposureBody.RootElement.GetProperty("completeness").GetString());
        Assert.Equal(JsonValueKind.Null, exposureBody.RootElement.GetProperty("bookedExposure").GetProperty("value").ValueKind);

        using var unavailable = await Get(endpoint + "&asOf=2026-10-31T23%3A59%3A59.999Z");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unavailable.StatusCode);
        using var invalid = await Get(endpoint + "&asOf=2026-02-30T00%3A00%3A00.000Z");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var invalidBody = JsonDocument.Parse(await invalid.Content.ReadAsByteArrayAsync());
        Assert.Equal("INVALID_FIELD", invalidBody.RootElement.GetProperty("code").GetString());
        Assert.Equal("/asOf", invalidBody.RootElement.GetProperty("fieldPath").GetString());

        var useEndpoint = "api/fin/credit/v1/bindings/uses?operationKey=";
        using var original = await Get(useEndpoint + operation);
        Assert.Equal(HttpStatusCode.OK, original.StatusCode);
        Assert.Equal(Bytes(receipt), Bytes(Read<CreditBindingUseV1>(await original.Content.ReadAsByteArrayAsync())));

        db.Sys_RoleFieldPerms.Add(new() { RoleId = Role, ResourceKey = "erp-business-partner",
            FieldName = BusinessPartnerFinanceReferenceReader.CreditMaster, Access = 3 });
        await db.SaveChangesAsync();
        using var redacted = await Get(endpoint);
        Assert.Equal(HttpStatusCode.OK, redacted.StatusCode);
        using var redactedBody = JsonDocument.Parse(await redacted.Content.ReadAsByteArrayAsync());
        Assert.False(redactedBody.RootElement.GetProperty("modesVisible").GetBoolean());
        Assert.Equal(JsonValueKind.Null, redactedBody.RootElement.GetProperty("zeroLimitMode").ValueKind);
        using var hidden = await Get(useEndpoint + operation);
        using var missing = await Get(useEndpoint + "SIM-absent");
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        Assert.Equal(missing.StatusCode, hidden.StatusCode);
        Assert.Equal(await missing.Content.ReadAsByteArrayAsync(), await hidden.Content.ReadAsByteArrayAsync());

        async Task<HttpResponseMessage> Get(string path)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Add("Cookie", cookie);
            request.Headers.Add("X-Finance-Context", setup.ContextId.ToString("D"));
            return await host.Send(request);
        }
    }

    [Theory]
    [InlineData("55955-55958", "http://127.0.0.1:55955", true)]
    [InlineData("55955-55958", "http://127.0.0.1:55958", true)]
    [InlineData("55955-55958", "http://127.0.0.1:55954", false)]
    [InlineData("55955-55958", "http://127.0.0.1:55959", false)]
    [InlineData("55955-55958", "http://0.0.0.0:55955", false)]
    [InlineData("55955-65536", "http://127.0.0.1:55955", false)]
    [InlineData(null, "http://127.0.0.1:55955", true)]
    [InlineData("", "http://127.0.0.1:0", false)]
    public void WP1105_credit_http_origin_requires_an_assigned_loopback_port(string? range, string url, bool expected)
    {
        Assert.Equal(expected, IsCreditHttpOrigin(new Uri(url), range));
    }

    private static bool IsCreditHttpOrigin(Uri origin, string? range)
    {
        if (origin.Scheme != Uri.UriSchemeHttp || !origin.IsLoopback)
            return false;
        if (string.IsNullOrEmpty(range))
            return origin.Port is >= 1 and <= 65535;

        return range.Split('-') is [var lower, var upper]
            && int.TryParse(lower, out var first) && int.TryParse(upper, out var last)
            && 1024 <= first && first <= origin.Port && origin.Port <= last && last <= 65535;
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1105_scope_retirement_waits_for_shared_use_and_stale_postgresql_snapshot_retries()
    {
        var setup = await Seed();
        var scope = await Bind(setup);
        var reference = Reference(scope, "CreditEvaluation");
        await RegisterReference(setup, scope, reference);
        await using var stale = Context(setup);
        await using var snapshot = await stale.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead);
        _ = await stale.Database.SqlQueryRaw<int>("SELECT 1 AS \"Value\"").SingleAsync();

        await using var used = Context(setup);
        await using var tx = await used.Database.BeginTransactionAsync();
        var result = await Registry(used).UseInUowAsync(setup.Ledger, setup.Actor, "SIM-held",
            ProofFor(scope), reference.Target, Consumer, InputDigest, default);
        var retiring = Bind(setup, scope);
        Assert.NotSame(retiring, await Task.WhenAny(retiring, Task.Delay(150)));
        await tx.CommitAsync();
        await retiring.WaitAsync(TimeSpan.FromSeconds(30));

        var serialization = await Assert.ThrowsAsync<PostgresException>(() => Registry(stale).UseInUowAsync(setup.Ledger,
            setup.Actor, "SIM-stale", ProofFor(scope), reference.Target, Consumer, InputDigest, default));
        Assert.Equal(PostgresErrorCodes.SerializationFailure, serialization.SqlState);
        await snapshot.RollbackAsync();
        Assert.Equal("BINDING_RETIRED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            Use(setup, scope, reference, "SIM-stale"))).Message);
        Assert.Equal(Bytes(result), Bytes(await Recover(setup, "SIM-held")));
    }

    private async Task<Fixture> Seed()
    {
        var tenant = Guid.NewGuid();
        var setup = new Fixture(new($"SIM-{tenant:N}", tenant, "SIM-LE", "SIM-GL", "REAL"),
            new($"SIM-TENANT-{tenant:N}", string.Concat(Enumerable.Repeat("㐀", 199)) + "\u0000",
                "SIM-信用账簿", "SIM-原环境", "PRODUCTION"),
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 0);
        await using var db = Context(setup);
        db.Sys_Tenants.Add(new() { Id = tenant, TenantCode = tenant.ToString("N"), TenantName = "隔离模拟信用租户" });
        db.Sys_Roles.Add(new() { RoleId = Role, RoleName = "隔离模拟信用权限" });
        await db.SaveChangesAsync();

        db.Sys_Users.Add(new() { Id = setup.Actor, UserName = "模拟信用-" + tenant.ToString("N"), RoleId = Role });
        var menu = await db.Sys_Menus.SingleOrDefaultAsync(row => row.MenuKey == Menu);
        if (menu is null)
        {
            menu = new Sys_Menu { MenuId = 32756, MenuKey = Menu, Enable = true, MenuName = "模拟财务政策" };
            db.Sys_Menus.Add(menu);
            await db.SaveChangesAsync();
        }
        db.Sys_MenuActions.Add(new() { MenuId = menu.MenuId, ActionCode = "query", ActionName = "查询" });
        db.Sys_RoleActions.Add(new() { RoleId = Role, MenuId = menu.MenuId, ActionCode = "query" });
        db.Sys_RoleMenus.Add(new() { RoleId = Role, MenuId = menu.MenuId });
        await db.SaveChangesAsync();

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_mfg_v1.ledgers(tenant_id,id,environment_id,mode,legal_entity_key,ledger_key,currency,business_date)
            VALUES ({tenant},{setup.Ledger},{setup.Target.EnvironmentId},'REAL',{setup.Target.LegalEntityKey},{setup.Target.LedgerKey},'CNY',{LedgerDate});
            INSERT INTO cp6_fin_mfg_v1.members(tenant_id,ledger_id,subject_id) VALUES ({tenant},{setup.Ledger},{setup.Actor});
            INSERT INTO cp6_fin_mfg_v1.contexts(token,tenant_id,ledger_id,subject_id,expires_at)
            VALUES ({setup.ContextId},{tenant},{setup.Ledger},{setup.Actor},clock_timestamp()+interval '1 hour');
            INSERT INTO cp6_fin_credit_v1.registrars(tenant_id,ledger_id,actor_id,capability)
            VALUES ({tenant},{setup.Ledger},{setup.Actor},'SCOPE'),({tenant},{setup.Ledger},{setup.Actor},'REFERENCE'),
                   ({tenant},{setup.Ledger},{setup.Actor},'POLICY');
            """);
        return setup with { MenuId = menu.MenuId };
    }

    private async Task<CreditScopeBindingV1> Bind(Fixture setup, CreditScopeBindingV1? prior = null)
    {
        var source = setup.Source;
        var target = setup.Target;
        var scope = new { Source = source, Target = target };
        var body = new CreditScopeBindingBodyV1(prior?.Body.BindingId ?? Guid.NewGuid(), prior is null ? "1" : "2",
            "ACTIVE", source, target,
            [new("TENANT", source.TenantId, target.TenantId.ToString("D"), SimProof("TENANT")),
             new("ENVIRONMENT", source.EnvironmentId, target.EnvironmentId, SimProof("ENV")),
             new("LEGAL_ENTITY", source.LegalEntityId, target.LegalEntityKey, SimProof("LE")),
             new("LEDGER", source.LedgerId, target.LedgerKey, SimProof("GL"))],
            SimProof("CREDIT"), SimProof("GL"), UtcText(EffectiveFrom), prior is null ? null : ProofFor(prior));
        var binding = new CreditScopeBindingV1(body, Digest(ScopeContract, body));
        return await InUow(setup, async db =>
        {
            await Evidence(db, setup, "CREDIT_SCOPE_AUTHORITY", body.SourceAuthority, scope);
            await Evidence(db, setup, "GL_SCOPE_AUTHORITY", body.TargetAuthority, scope);
            foreach (var alias in body.Aliases)
                await Evidence(db, setup, "SCOPE_ALIAS_ASSIGNMENT", alias.Assignment,
                    new { scope, alias.Axis, alias.Source, alias.Target });
            return await Registry(db).RegisterScopeInUowAsync(setup.Ledger, setup.Actor, binding, default);
        });
    }

    private static CreditRefBindingV1 Reference(CreditScopeBindingV1 scope, string type)
    {
        var original = new CreditRefV1("SIMULATED-CREDIT", type,
            string.Concat(Enumerable.Repeat("𠀀", 198)) + "e\u0301", "original-v42", "READ_CREDIT", InputDigest);
        var raw = Encoding.UTF8.GetBytes(" \n" + Encoding.UTF8.GetString(Bytes(original)) + "\r\n");
        var id = Guid.NewGuid();
        var content = SimProof(type) with { Digest = original.Digest };
        var body = new CreditRefBindingBodyV1(id, "1", ProofFor(scope), original, Convert.ToBase64String(raw), Hash(raw),
            content, Consumer, type, original.Purpose, id.ToString("D"), "1", "BOUND_CREDIT_REFERENCE",
            [new("REF_ID", original.Id, id.ToString("D"), SimProof("REF"))]);
        var digest = Digest(RefContract, body);
        return new(body, digest, new(AdapterOwner, body.AdapterId, body.AdapterVersion, digest, body.AdapterPurpose));
    }

    private async Task RegisterReference(Fixture setup, CreditScopeBindingV1 scope, CreditRefBindingV1 binding,
        bool whitelist = true, string? expectedError = null)
    {
        var body = binding.Body;
        await InUow(setup, async db =>
        {
            if (whitelist)
            {
                var rule = Bytes(new CreditRegistryStoreV1.ConsumerRule(body.ConsumerContract, body.Original.Owner, body.Original.Type, body.Original.Purpose));
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_fin_credit_v1.consumer_rules(tenant_id,ledger_id,actor_id,digest,rule)
                    VALUES ({setup.Target.TenantId},{setup.Ledger},{setup.Actor},sha256({rule}),{rule}) ON CONFLICT DO NOTHING
                    """);
            }
            await Evidence(db, setup, "CREDIT_REF_CONTENT", body.OriginalContentProof, new { scope = scope.Body.Source, body.Original });
            foreach (var alias in body.Aliases)
                await Evidence(db, setup, "REF_ALIAS_ASSIGNMENT", alias.Assignment,
                    new { scope = scope.Body.Source, body.Original, body.ConsumerContract, alias.Axis, alias.Source, alias.Target });
            async Task<CreditRefBindingV1> Register() => await Registry(db)
                .RegisterReferenceInUowAsync(setup.Ledger, setup.Actor, binding, default);
            if (expectedError is null) Assert.Equal(Bytes(binding), Bytes(await Register()));
            else Assert.Equal(expectedError, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(Register)).Message);
            return true;
        }, commit: expectedError is null);
    }

    [CurrentPermissionPostgresFact]
    public Task WP1105_effective_policy_requires_committed_approval() =>
        AssertCommittedPolicyEvidence("POLICY_APPROVAL", "MANUAL_REVIEW");

    [CurrentPermissionPostgresFact]
    public Task WP1105_effective_policy_requires_committed_unlimited_reason() =>
        AssertCommittedPolicyEvidence("EXPLICIT_UNLIMITED_REASON", "EXPLICIT_UNLIMITED");

    private async Task AssertCommittedPolicyEvidence(string kind, string missingMode)
    {
        var setup = await Seed();
        await Bind(setup);
        var policy = Policy(setup, missingMode, "ZERO_LIMIT", EffectiveFrom, null);
        await Approve(setup, policy);
        await RegisterPolicy(setup, policy);
        Assert.Equal(policy.Digest, (await Effective(setup, EffectiveFrom))?.Digest);

        await using var db = Context(setup);
        // 保留写连接，提交后通过独立连接核对同一政策。
        await db.Database.OpenConnectionAsync();
        Assert.Equal(1, await SetEnabled(false));
        Assert.Null(await Effective(setup, EffectiveFrom));

        await using (var change = await db.Database.BeginTransactionAsync())
        {
            Assert.Equal(1, await SetEnabled(true));
            Assert.True(await ReadInWriter() is null, $"{kind} 在恢复事务提交前即被有效期读取采用。");
            await change.CommitAsync();
        }
        Assert.Equal(policy.Digest, (await Effective(setup, EffectiveFrom))?.Digest);

        await using (var change = await db.Database.BeginTransactionAsync())
        {
            Assert.Equal(1, await SetEnabled(true));
            Assert.True(await ReadInWriter() is null, $"{kind} 被本事务更新后仍采用了批准。");
            await change.RollbackAsync();
        }
        Assert.Equal(policy.Digest, (await Effective(setup, EffectiveFrom))?.Digest);

        Assert.Equal(1, await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM cp6_fin_credit_v1.authority_evidence
            WHERE (tenant_id,ledger_id,kind)=({setup.Target.TenantId},{setup.Ledger},{kind})
            """));
        Assert.Null(await Effective(setup, EffectiveFrom));
        await using (var change = await db.Database.BeginTransactionAsync())
        {
            var claim = new { policy.Scope, policy.PolicyId, policy.Version, policy.Digest };
            var proof = kind == "POLICY_APPROVAL" ? policy.ApprovedByOwnerRef! : policy.UnlimitedReasonRef!;
            await Evidence(db, setup, kind, proof, claim);
            Assert.True(await ReadInWriter() is null, $"{kind} 在插入事务提交前即被有效期读取采用。");
            await change.CommitAsync();
        }
        Assert.Equal(policy.Digest, (await Effective(setup, EffectiveFrom))?.Digest);

        Task<int> SetEnabled(bool enabled) => db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_fin_credit_v1.authority_evidence SET enabled={enabled}
            WHERE (tenant_id,ledger_id,kind)=({setup.Target.TenantId},{setup.Ledger},{kind})
            """);

        Task<CreditPolicyVersionV1?> ReadInWriter() =>
            PolicyOwner(db, setup).EffectiveInUowAsync(setup.Ledger, setup.Actor, Action, EffectiveFrom, default);
    }

    private static CreditPolicyVersionV1 Policy(Fixture setup, string missing, string zero, DateTimeOffset start, DateTimeOffset? end)
    {
        var version = new CreditPolicyVersionV1(setup.Source, "SIMULATED-" + Guid.NewGuid().ToString("D"), "1", null, "ACTIVE",
            UtcText(start), end is { } until ? UtcText(until) : null, "CNY", missing, zero, "BLOCK",
            [new("POSTED_OPEN_AR", "INCLUDE", "ADD", true, 300), new("PARTIALLY_SETTLED_OPEN_AR", "INCLUDE", "ADD", true, 300),
             new("UNBILLED_CONFIRMED_ORDER", "INCLUDE", "ADD", true, 600), new("ACTIVE_CREDIT_RESERVATION", "INCLUDE", "ADD", true, 120),
             new("EFFECTIVE_CREDIT_MEMO", "EXCLUDE", "SUBTRACT", false, 3600), new("APPLIED_RECEIPT", "INCLUDE", "SUBTRACT", true, 600)],
            [new(Action, true, true)], 300, new(SimRef("EXCEPTION_RULE"), 300, 1, [Action]), SimRef("POLICY_APPROVAL"),
            (missing == "EXPLICIT_UNLIMITED" || zero == "EXPLICIT_UNLIMITED") ? SimRef("UNLIMITED") : null, "");
        return version with { Digest = CreditPolicyWireV1.DigestOf(version) };
    }

    private async Task Approve(Fixture setup, CreditPolicyVersionV1 policy, bool allowUnlimited = true)
        => await InUow(setup, async db =>
        {
            var claim = new { policy.Scope, policy.PolicyId, policy.Version, policy.Digest };
            await Evidence(db, setup, "POLICY_APPROVAL", policy.ApprovedByOwnerRef!, claim);
            if (policy.UnlimitedReasonRef is { } reason && allowUnlimited)
                await Evidence(db, setup, "EXPLICIT_UNLIMITED_REASON", reason, claim);
            return true;
        });

    private Task<CreditPolicyVersionV1> RegisterPolicy(Fixture setup, CreditPolicyVersionV1 policy) =>
        InUow(setup, db => PolicyOwner(db, setup).RegisterInUowAsync(setup.Ledger, setup.Actor, policy, default));

    private Task<CreditPolicyVersionV1?> Effective(Fixture setup, DateTimeOffset date) =>
        InUow(setup, db => PolicyOwner(db, setup).EffectiveInUowAsync(setup.Ledger, setup.Actor, Action, date, default));

    private Task<CreditBindingUseV1> Use(Fixture setup, CreditScopeBindingV1 scope, CreditRefBindingV1 reference,
        string operation, string? digest = null) => InUow(setup, db => Registry(db).UseInUowAsync(setup.Ledger, setup.Actor,
        operation, ProofFor(scope), reference.Target, Consumer, digest ?? InputDigest, default));

    private Task<CreditBindingUseV1> Recover(Fixture setup, string operation) =>
        InUow(setup, db => Registry(db).ReadUseInUowAsync(setup.Ledger, setup.Actor, operation, default));

    private static async Task<byte[]> AssertHidden(Func<Task> action)
    {
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(action);
        Assert.Equal((404, "NOT_FOUND_OR_NOT_VISIBLE"), (error.Status, error.Message));
        return JsonSerializer.SerializeToUtf8Bytes(new { code = error.Status, message = error.Message });
    }

    private static async Task Evidence(CP6Context db, Fixture setup, string kind, object proof, object claim)
    {
        var bytes = Bytes(claim);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_credit_v1.authority_evidence(tenant_id,ledger_id,kind,digest,claim,proof)
            VALUES ({setup.Target.TenantId},{setup.Ledger},{kind},sha256({bytes}),{bytes},{Bytes(proof)})
            ON CONFLICT DO NOTHING
            """);
    }

    private static CreditIdentityProofV1 SimProof(string id) => new("SIMULATED-AUTHORITY", id, "1", InputDigest, "SIMULATED-PROOF/1");
    private static CreditRefV1 SimRef(string type) => new("SIMULATED-CREDIT", type, Guid.NewGuid().ToString("D"), "1", "POLICY", InputDigest);
    private static CreditGlRegistryV1 Registry(CP6Context db) => new(db, TimeProvider.System);

    private static CreditPolicyOwnerV1 PolicyOwner(CP6Context db, Fixture setup)
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new(ClaimTypes.NameIdentifier, setup.Actor.ToString("D")), new("tenant_id", setup.Target.TenantId.ToString("D"))], "SIMULATED"));
        var http = new HttpContextAccessor { HttpContext = new DefaultHttpContext { User = principal } };
        var permissions = new CurrentPermissionContext(http, new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())),
            db, new PermissionAggregator(db));
        var iam = new IamAdministrationV1(db, permissions, new EphemeralDataProtectionProvider());
        var operations = new OperationsOwnerV1(db, http, _ => Task.FromResult(setup.Actor));
        var finance = new ManufacturingFinanceScopeV1(db, setup.Target.EnvironmentId);
        return new(db, iam, http, finance, Registry(db), new BusinessPartnerFinanceReferenceReader(db, operations, finance), TimeProvider.System);
    }

    private CP6Context Context(Fixture fixture, params IInterceptor[] interceptor) =>
        server.Context(new TenantContext { CurrentTenantId = fixture.Target.TenantId }, null, interceptor);

    private async Task<T> InUow<T>(Fixture fixture, Func<CP6Context, Task<T>> body, bool commit = true)
    {
        await using var db = Context(fixture);
        await using var tx = await db.Database.BeginTransactionAsync();
        var result = await body(db);
        if (commit) await tx.CommitAsync();
        else await tx.RollbackAsync();
        return result;
    }

    private sealed record Fixture(FinanceScopeV1 Target, CreditScopeV1 Source, Guid Actor, Guid Ledger, Guid ContextId, int MenuId);

    private sealed class CreditRecoveryTrace : DbCommandInterceptor
    {
        public List<string> Commands { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("cp6_fin_credit_v1.binding_uses", StringComparison.Ordinal)
                || command.CommandText.Contains("cp6_fin_credit_v1.reference_bindings", StringComparison.Ordinal)
                || command.CommandText.Contains("cp6_fin_credit_v1.consumer_rules", StringComparison.Ordinal))
                Commands.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }

    private sealed class LoseCommitReply : DbTransactionInterceptor
    {
        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default) => throw new IOException("模拟已提交后的响应丢失。");
    }
}
