using System.Security.Cryptography;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Fin;
using CP6.Entity.DomainModels.Sys;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Internal;
using CP6.WebApi.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;

namespace CP6.Tests.Fin;

[Collection("TenantManagementPostgres")]
public sealed class GlSourceApplicationPostgreSqlTests(TenantManagementPostgresFixture server)
{
    private static readonly DateOnly Day = new(2026, 11, 5);
    private const string Costing = "Finance Costing";
    private static readonly CostPolicyRefV1 Rule = new("合成政策", "模拟-WIP", "2", new('a', 64), "LEG_RULE");
    private static readonly CostPolicyRefV1 Policy = new("FinancePolicy", "模拟-政策", "2", new('b', 64), "ACCOUNTING_POLICY");
    private static readonly CostPolicyRefV1 Contract = new("FinancePolicy", "模拟-来源合同", "3", new('c', 64), "SOURCE_CONTRACT");
    private static readonly CostPolicyRefV1 Mapping = new("合成政策", "模拟-映射", "1", new('d', 64), "ACCOUNT_MAPPING");
    private readonly EphemeralDataProtectionProvider protection = new();

    [CurrentPermissionPostgresFact]
    public async Task WP1114_pending_transport_requires_current_original_read_for_lookup_replay_and_conflict()
    {
        var setup = await Seed();
        var source = Envelope(setup.Scope);
        var original = Wire(source);
        var changed = Wire(source with { SourceDocNo = "另一份模拟正文" });
        var resolver = new SimulatedPendingSource(source.SourceDocNo);
        const string client = "gl-simulated-service";
        const string audience = "CP6.Services";
        var tenant = setup.Scope.TenantId;
        var jti = Guid.NewGuid();
        var expires = DateTimeOffset.UtcNow.AddMinutes(5);
        using var rsa = RSA.Create(2048);
        var signingKey = new RsaSecurityKey(rsa.ExportParameters(false)) { KeyId = client };
        var oidc = new CrmOidcOptions
        {
            Enabled = true, Issuer = "https://gl-simulated.example", ActiveKeyId = client,
            Keys = [new() { Kid = client, Pem = rsa.ExportRSAPrivateKeyPem() }],
            ServiceClients = [new() { ClientId = client, TenantId = tenant, Enabled = true, AllowedScopes = ["cp6.services"] }],
        };
        var registry = new GlSourceClientRegistryV1(new()
        {
            Enabled = true, Version = "gl-simulated", EnvironmentId = Guid.Parse(setup.Scope.EnvironmentId),
            Clients = [new()
            {
                ClientId = client, TenantId = tenant, PrincipalId = setup.Actor.UserId, SourceOwner = Costing,
                LegalEntityKey = setup.Scope.LegalEntityKey, LedgerKey = setup.Scope.LedgerKey, CanSubmit = true,
            }],
        }, oidc, development: true);
        await using var db = Context(setup);
        db.CrmServiceTokenRecords.Add(new()
        {
            Issuer = oidc.Issuer, ClientId = client, TenantId = tenant, Jti = jti.ToString("D"), ExpiresAtUtc = expires,
        });
        await db.SaveChangesAsync();
        using var signer = new CrmOidcCrypto(oidc);
        var serviceToken = signer.Sign(audience,
            [new("sub", $"service:{client}"), new("client_id", client), new("tenant_id", tenant.ToString("D")),
                new("jti", jti.ToString("D")), new("scope", "cp6.services")], expires, "at+jwt");

        // 直接执行真实控制器和 MVC 响应格式化，以验证原始响应字节。
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<ITenantContext, TenantContext>();
        builder.Services.AddScoped(sp => server.Context(sp.GetRequiredService<ITenantContext>()));
        builder.Services.AddScoped(sp => new GlSourceApplication(sp.GetRequiredService<CP6Context>(), protection, [resolver]));
        builder.Services.AddAuthentication().AddJwtBearer(CrmIdentityController.Scheme, options =>
        {
            options.MapInboundClaims = false;
            options.TokenValidationParameters = new()
            {
                ValidIssuer = oidc.Issuer, ValidAudience = audience, IssuerSigningKey = signingKey,
                ValidateIssuerSigningKey = true,
            };
        });
        builder.Services.AddControllers();
        await using var host = builder.Build();

        Assert.Equal(202, (await Send(payload: original)).Status);
        Assert.Equal(1L, await db.Database.SqlQuery<long>($"""
            SELECT count(*) AS "Value" FROM cp6_fin_journal_v1.inbox WHERE tenant_id={tenant}
            """).SingleAsync());
        Assert.Equal(0L, await Conflicts());

        resolver.CanRead = false;
        var missing = await Send(Guid.NewGuid());
        Assert.Equal(404, missing.Status);
        using var error = JsonDocument.Parse(missing.Body);
        Assert.Equal("NOT_FOUND_OR_NOT_VISIBLE", error.RootElement.GetProperty("message").GetString());
        var denied = new[] { await Send(source.TransportEventId), await Send(payload: original), await Send(payload: changed) };
        Assert.Equal(0L, await Conflicts());
        foreach (var response in denied)
        {
            Assert.Equal(missing.Status, response.Status);
            Assert.Equal(missing.Body, response.Body);
        }

        resolver.CanRead = true;
        Assert.Equal(202, (await Send(source.TransportEventId)).Status);
        Assert.Equal(202, (await Send(payload: original)).Status);
        var conflict = await Send(payload: changed);
        Assert.Equal(409, conflict.Status);
        using var conflictBody = JsonDocument.Parse(conflict.Body);
        Assert.Equal("SOURCE_EVENT_CONFLICT", conflictBody.RootElement.GetProperty("message").GetString());
        Assert.Equal(1L, await Conflicts());

        Task<long> Conflicts() => db.Database.SqlQuery<long>($"""
            SELECT count(*) AS "Value" FROM cp6_fin_journal_v1.source_conflicts WHERE tenant_id={tenant}
            """).SingleAsync();

        async Task<(int Status, byte[] Body)> Send(Guid? transport = null, byte[]? payload = null)
        {
            await using var scope = host.Services.CreateAsyncScope();
            var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            var accessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
            accessor.HttpContext = http;
            try
            {
                using var requestBody = new MemoryStream(payload ?? []);
                using var responseBody = new MemoryStream();
                http.Request.Scheme = "https";
                http.Request.Method = transport.HasValue ? HttpMethods.Get : HttpMethods.Post;
                http.Request.Headers.Authorization = $"Bearer {serviceToken}";
                http.Request.Body = requestBody;
                http.Response.Body = responseBody;
                var action = new ActionContext(http, new RouteData(), new ControllerActionDescriptor());
                var controller = new GlSourceIntakeControllerV1(registry, oidc, accessor) { ControllerContext = new(action) };
                var result = transport is Guid id ? await controller.Original(id) : await controller.Receive();
                await result.ExecuteResultAsync(action);
                return (http.Response.StatusCode, responseBody.ToArray());
            }
            finally { accessor.HttpContext = null; }
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1114_two_PostgreSql_connections_replay_original_and_alias_without_duplicate_event()
    {
        var setup = await Seed();
        var source = Envelope(setup.Scope);
        var raw = Wire(source);
        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = 0;
        var resolver = new SimulatedSource
        {
            Proof = Original(raw),
            BeforeResolve = async cancellationToken =>
            {
                if (Interlocked.Increment(ref entered) == 2) both.SetResult();
                await both.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken);
            },
        };
        var producer = new GlSourceProducerV1(setup.Actor.UserId, setup.Scope, Costing);
        foreach (var scope in new[] { source.Scope with { Mode = "DEMO" }, source.Scope with { TenantId = Guid.NewGuid() } })
        {
            var inaccessible = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                Receive(setup, producer, Wire(source with { Scope = scope }), resolver));
            Assert.Equal((404, "NOT_FOUND_OR_NOT_VISIBLE"), (inaccessible.Status, inaccessible.Message));
        }
        var results = await Task.WhenAll(Receive(setup, producer, raw, resolver), Receive(setup, producer, raw, resolver));
        Assert.Equal(results[0].EventId, results[1].EventId);
        Assert.Equal(results[0].ReceiptId, results[1].ReceiptId);
        Assert.Single(results, result => result.IsReplay);
        var alias = await Receive(setup, producer, Wire(source with { TransportEventId = Guid.NewGuid() }), resolver);
        Assert.Equal(results[0].EventId, alias.EventId);
        Assert.Equal(results[0].ReceiptId, alias.CanonicalReceiptId);
        Assert.NotEqual(alias.ReceiptId, alias.CanonicalReceiptId);
        var changed = Wire(source with
        {
            SourceLines = [source.SourceLines[0] with { Amount = Known("11.00000000", source.SourceRef) }],
        });
        var conflict = await Receive(setup, producer, changed, resolver);
        Assert.Equal(("CONFLICT", "SOURCE_EVENT_CONFLICT"), (conflict.Kind, conflict.ConflictCode));
        var changedTransport = Wire(source with { TransportEventId = Guid.NewGuid(), SourceDocNo = "模拟-不同显示原件" });
        resolver.Proof = Original(changedTransport);
        var businessConflict = await Receive(setup, producer, changedTransport, resolver);
        Assert.Equal(("CONFLICT", "SOURCE_CONTENT_CONFLICT"), (businessConflict.Kind, businessConflict.ConflictCode));
        await using var db = Context(setup);
        Assert.Equal(1L, await db.Database.SqlQuery<long>($"""
            SELECT count(*) AS "Value" FROM cp6_fin_journal_v1.events WHERE tenant_id={setup.Scope.TenantId}
            """).SingleAsync());
        Assert.Equal(2L, await db.Database.SqlQuery<long>($"""
            SELECT count(*) AS "Value" FROM cp6_fin_journal_v1.inbox WHERE tenant_id={setup.Scope.TenantId}
            """).SingleAsync());
        Assert.Equal(2L, await db.Database.SqlQuery<long>($"""
            SELECT count(*) AS "Value" FROM cp6_fin_journal_v1.source_conflicts WHERE tenant_id={setup.Scope.TenantId}
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1114_pending_receipt_can_validate_original_and_all_approved_zero_legs_have_no_accounting_effect()
    {
        var setup = await Seed();
        var source = Envelope(setup.Scope);
        var raw = Wire(source);
        var resolver = new SimulatedSource();
        var producer = new GlSourceProducerV1(setup.Actor.UserId, setup.Scope, Costing);
        await using (var legacyDb = Context(setup))
        {
            var fiscal = await legacyDb.FiscalPeriods.AsNoTracking().SingleAsync();
            legacyDb.JournalEntries.Add(new JournalEntry { No = "SIMULATED-WP1114-LEGACY",
                TenantId = setup.Scope.TenantId, Source = VoucherSource.Cost, SourceDocNo = source.SourceDocNo,
                Status = JournalStatus.Posted, PeriodId = fiscal.Id, VoucherDate = Day.ToDateTime(TimeOnly.MinValue) });
            await legacyDb.SaveChangesAsync();
            var periodService = new FiscalPeriodService(legacyDb, 1);
            var oldOwner = new JournalEntryService(legacyDb, periodService, new FinSequenceService(legacyDb));
            Assert.Equal("GL_SOURCE_CONTRACT_UNPROVEN",
                (await oldOwner.AutoPostAsync(new JournalEntry { Source = (VoucherSource)999, SourceDocNo = source.SourceDocNo })).Code);
        }
        var pending = await Receive(setup, producer, raw, resolver);
        Assert.Equal("PENDING_VALIDATION", pending.Kind);
        Assert.Null(pending.EventId);

        resolver.Proof = Original(raw, new GlOwnerLegEvidenceV1("WIP", Known("0.00000000", source.SourceRef), [],
            source.SourceRef, [source.SourceRef], []));
        var received = await Receive(setup, producer, raw, resolver);
        Assert.Equal("RECORDED", received.Kind);
        var prepare = new GlPrepareCommandV1(Guid.NewGuid(), 0, received.ReceiptId!.Value, Policy, "模拟审批规则核定零额");
        var applied = await Prepare(setup, resolver, received.EventId!.Value, prepare);
        Assert.Equal("NO_ACCOUNTING_EFFECT", applied.State);
        await using var db = Context(setup);
        await using var tx = await db.Database.BeginTransactionAsync();
        var app = new GlSourceApplication(db, protection, [resolver], policyOwner: resolver);
        var ledger = await app.OpenLedger(setup.Actor, setup.Ledger, setup.Scope.EnvironmentId, default);
        var plan = await app.EventOriginal(ledger, setup.Actor.UserId, received.EventId.Value, default);
        Assert.Equal("READY", plan.Readiness);
        Assert.NotNull(plan.NoEffectReceiptId);
        var leg = Assert.Single(plan.Legs);
        Assert.Equal("NOT_APPLICABLE", leg.Applicability);
        Assert.NotNull(leg.NoEffectReceiptId);
        Assert.Equal(leg.NoEffectReceiptId, await db.Database.SqlQuery<Guid?>($"""
            SELECT id AS "Value" FROM cp6_fin_journal_v1.no_effect_receipts
            WHERE (tenant_id,ledger_id,event_id)=({setup.Scope.TenantId},{setup.Ledger},{received.EventId})
            """).SingleAsync());
        Assert.Equal(applied, await app.CommandOriginal(ledger, setup.Actor, prepare.CommandId, default));
        Assert.Equal(0L, await db.Database.SqlQuery<long>($"""
            SELECT count(*) AS "Value" FROM cp6_fin_journal_v1.journal_revisions WHERE tenant_id={setup.Scope.TenantId}
            """).SingleAsync());
        await tx.CommitAsync();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1114_unresolved_plan_blocks_readiness_then_original_successful_leg_freezes_amount_and_policy()
    {
        var setup = await Seed();
        var source = Envelope(setup.Scope);
        var raw = Wire(source);
        var variance = new GlOwnerLegEvidenceV1("VAR", Known("0.00000000", source.SourceRef), [],
            source.SourceRef, [source.SourceRef], []);
        var resolver = new SimulatedSource { Proof = OriginalWithVariance() };
        var producer = new GlSourceProducerV1(setup.Actor.UserId, setup.Scope, Costing);
        var received = await Receive(setup, producer, raw, resolver);
        var eventId = received.EventId!.Value;
        var prepare = new GlPrepareCommandV1(Guid.NewGuid(), 0, received.ReceiptId!.Value, Policy, "核定完整计划");
        Assert.Equal("PENDING", (await Prepare(setup, resolver, eventId, prepare)).State);
        var unresolved = await Plan(setup, resolver, eventId);
        Assert.Equal("UNRESOLVED", unresolved.Readiness);
        Assert.Equal("UNRESOLVED", unresolved.Legs.Single(leg => leg.LegKey == "WIP").Applicability);
        Assert.NotNull(unresolved.Legs.Single(leg => leg.LegKey == "VAR").NoEffectReceiptId);
        await using (var legacyDb = Context(setup))
        {
            var oldWriter = new JournalEntryService(legacyDb, new FiscalPeriodService(legacyDb, 1), new FinSequenceService(legacyDb));
            var blocked = await Assert.ThrowsAsync<DbUpdateException>(() => oldWriter.CreateDraftAsync(new JournalEntry
            {
                Id = unresolved.Legs[0].JournalId, VoucherDate = Day.ToDateTime(TimeOnly.MinValue), TenantId = setup.Scope.TenantId,
            }, "隔离旧凭证入口"));
            Assert.Equal("GL_NATIVE_JOURNAL_REQUIRES_OWNER", Assert.IsType<Npgsql.PostgresException>(blocked.InnerException).MessageText);
        }

        var allocation = new GlSourceAllocationV1("模拟-分配", source.SourceRef, "LINE-1",
            source.SourceVersion, "1.00000000", "10.00000000", "SOURCE_AMOUNT");
        GlPlannedLineV1 Line(string key, string side) => new(key, Mapping, side, "10.00000000", "10.00000000",
            "CNY", "1.000000000000", source.SourceRef, [allocation], null);
        resolver.Proof = OriginalWithVariance(new GlOwnerLegEvidenceV1("WIP", Known("10.00000000", source.SourceRef), [Mapping],
            null, [], [Line("DEBIT", "DEBIT"), Line("CREDIT", "CREDIT")]));
        await Prepare(setup, resolver, eventId, prepare with { CommandId = Guid.NewGuid(), ExpectedRevision = 1 });
        var ready = await Plan(setup, resolver, eventId);
        var stable = ready.Legs.Single(leg => leg.LegKey == "WIP");
        Assert.Equal("READY", ready.Readiness);
        Assert.Null(ready.NoEffectReceiptId);
        Assert.Equal(unresolved.Legs[0].JournalId, stable.JournalId);
        Assert.Equal(unresolved.Legs[0].ResultId, stable.ResultId);
        await using (var db = Context(setup))
        {
            Assert.Equal(2L, await db.Database.SqlQuery<long>($"""
                SELECT count(*) AS "Value" FROM cp6_fin_journal_v1.allocations WHERE tenant_id={setup.Scope.TenantId}
                """).SingleAsync());
            // 模拟后继采用方已从第 2 版冻结并提交准确腿原件。
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_journal_v1.posted_legs(tenant_id,ledger_id,journal_id,revision,result_id)
                VALUES ({setup.Scope.TenantId},{setup.Ledger},{stable.JournalId},{ready.Revision},{stable.ResultId})
                """);
        }
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Prepare(setup, resolver, eventId,
            prepare with { CommandId = Guid.NewGuid(), ExpectedRevision = 2, PolicyRef = Policy with { Version = "3" } }));
        Assert.Equal((409, "GL_PLAN_FROZEN"), (error.Status, error.Message));
        resolver.Proof = OriginalWithVariance(new GlOwnerLegEvidenceV1("WIP", Known("11.00000000", source.SourceRef), [Mapping],
            null, [], [Line("DEBIT", "DEBIT"), Line("CREDIT", "CREDIT")]));
        var amountConflict = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Prepare(setup, resolver, eventId,
            prepare with { CommandId = Guid.NewGuid(), ExpectedRevision = 2 }));
        Assert.Equal((409, "GL_PLAN_FROZEN"), (amountConflict.Status, amountConflict.Message));
        var final = await Plan(setup, resolver, eventId);
        Assert.Equal(ready.Revision, final.Revision);
        Assert.Equal(ready.Legs[0].Amount!.Value, final.Legs[0].Amount!.Value);
        Assert.Equal(ready.PolicyRef, final.PolicyRef);

        var successor = Wire(source with
        {
            TransportEventId = Guid.NewGuid(), SourceVersion = "2", SourceRef = source.SourceRef with { Version = "2" },
        });
        resolver.Proof = Original(successor);
        var unlinkedVersion = await Receive(setup, producer, successor, resolver);
        Assert.Equal(("CONFLICT", "SOURCE_CONTENT_CONFLICT"), (unlinkedVersion.Kind, unlinkedVersion.ConflictCode));
        Assert.Null(unlinkedVersion.EventId);

        GlSourceOriginalV1 OriginalWithVariance(params GlOwnerLegEvidenceV1[] wip)
        {
            var proof = Original(raw, [.. wip, variance]);
            return proof with
            {
                Policy = proof.Policy with
                {
                    LegRules = [.. proof.Policy.LegRules, new("VAR", ["WIP"], Rule with { Id = "模拟-VAR" }, [], ["SOURCE_FACT"])],
                },
            };
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1114_closed_period_draft_preserves_all_makers_exact_amount_and_original_read_disclosure()
    {
        var setup = await Seed(PeriodStatus.Closed);
        await using var db = Context(setup);
        var nextMaker = Permission(Guid.NewGuid());
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_mfg_v1.members(tenant_id,ledger_id,subject_id)
            VALUES ({setup.Scope.TenantId},{setup.Ledger},{nextMaker.UserId})
            """);
        var amount = "9007199254740993.12345678";
        var command = new GlDraftCommandV1(Guid.NewGuid(), 0,
            new(Day, "CNY", "模拟草稿", [new(Guid.NewGuid(), "DEBIT", amount, null, null)]));
        var first = await Save(setup.Actor, null, command);
        var journalId = first.JournalId!.Value;
        var last = await Save(nextMaker, journalId, command with
        {
            CommandId = Guid.NewGuid(), ExpectedRevision = 1, Draft = command.Draft with { Description = "模拟新修订" },
        });
        Assert.Equal(journalId, last.JournalId);
        Assert.Equal(first.EventId, last.EventId);
        await using var tx = await db.Database.BeginTransactionAsync();
        var app = new GlSourceApplication(db, protection, []);
        var ledger = await app.OpenLedger(setup.Actor, setup.Ledger, setup.Scope.EnvironmentId, default);
        var original = await app.DraftOriginal(ledger, setup.Actor, journalId, 1, default);
        var current = await app.DraftOriginal(ledger, setup.Actor, journalId, null, default);
        Assert.Equal(amount, Assert.Single(original.Draft.Lines).OriginalAmount);
        Assert.Equal("模拟草稿", original.Draft.Description);
        Assert.Equal([setup.Actor.UserId, nextMaker.UserId], current.Makers);
        Assert.Equal(first, await app.CommandOriginal(ledger, setup.Actor, command.CommandId, default));
        var missing = await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => app.CommandOriginal(ledger, setup.Actor, Guid.NewGuid(), default));
        setup.Actor.FieldPerms["fin-journal"] = new() { ["Lines"] = 3 };
        var unreadable = await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => app.OpenLedger(setup.Actor, setup.Ledger, setup.Scope.EnvironmentId, default));
        Assert.Equal((missing.Status, missing.Message), (unreadable.Status, unreadable.Message));
        await tx.CommitAsync();

        async Task<GlCommandResultV1> Save(UserPermissionContext actor, Guid? journal, GlDraftCommandV1 input)
        {
            await using var connection = Context(setup);
            await using var transaction = await connection.Database.BeginTransactionAsync();
            var owner = new GlSourceApplication(connection, protection, []);
            var frame = await owner.OpenLedger(actor, setup.Ledger, setup.Scope.EnvironmentId, default);
            var result = await owner.SaveDraftInUowAsync(frame, actor, journal, input, default);
            await transaction.CommitAsync();
            return result;
        }
    }

    [Fact]
    public void WP1114_closed_wire_rejects_unknown_events_duplicate_fields_and_non_exact_amounts()
    {
        var scope = new FinanceScopeV1("模拟环境", Guid.NewGuid(), "模拟法人", "模拟账套", "DEMO");
        var source = Envelope(scope);
        Assert.Equal(source.TransportEventId, GlSourceWireV1.Envelope(Wire(source)).Envelope.TransportEventId);
        Assert.Equal("SOURCE_EVENT_UNSUPPORTED", Assert.Throws<OrderPriceCorrectionException>(
            () => GlSourceWireV1.Envelope(Wire(source with { EventType = "任意会计事件" }))).Message);
        Assert.Equal("GL_DUPLICATE_PROPERTY", Assert.Throws<OrderPriceCorrectionException>(
            () => GlSourceWireV1.Envelope("""{"schema":"gl.source/1.0","schema":"gl.source/1.0"}"""u8.ToArray())).Message);
        var upper = System.Text.Encoding.UTF8.GetString(Wire(source)).Replace(source.TransportEventId.ToString("D"),
            source.TransportEventId.ToString("D").ToUpperInvariant(), StringComparison.Ordinal);
        Assert.Equal("SOURCE_ENVELOPE_INVALID", Assert.Throws<OrderPriceCorrectionException>(
            () => GlSourceWireV1.Envelope(System.Text.Encoding.UTF8.GetBytes(upper))).Message);
        Assert.Equal("GL_DECIMAL_INVALID", Assert.Throws<OrderPriceCorrectionException>(
            () => GlSourceWireV1.Number("1e-8", 8)).Message);
    }

    private CP6Context Context(Fixture fixture) => server.Context(new TenantContext { CurrentTenantId = fixture.Scope.TenantId });

    private async Task<Fixture> Seed(PeriodStatus status = PeriodStatus.Open)
    {
        var tenant = Guid.NewGuid();
        var environment = Guid.NewGuid().ToString("D");
        var setup = new Fixture(new(environment, tenant, "LE-SIMULATED", "GL-SIMULATED", "REAL"),
            Guid.NewGuid(), Permission(Guid.NewGuid()));
        await using var db = Context(setup);
        db.Sys_Tenants.Add(new Sys_Tenant { Id = tenant, TenantCode = tenant.ToString("N"), TenantName = "隔离模拟租户", Enable = true });
        var journalMenu = await db.Sys_Menus.SingleOrDefaultAsync(menu => menu.MenuKey == "fin-journal");
        if (journalMenu is null)
        {
            journalMenu = new Sys_Menu { MenuId = 602, MenuKey = "fin-journal", MenuName = "记账凭证", Enable = true };
            db.Sys_Menus.Add(journalMenu);
        }
        foreach (var action in new[] { "add", "prepare", "revise" })
            db.Sys_MenuActions.Add(new Sys_MenuAction { TenantId = tenant, MenuId = journalMenu.MenuId, ActionCode = action, ActionName = action });
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_mfg_v1.ledgers(tenant_id,id,environment_id,mode,legal_entity_key,ledger_key,currency,business_date)
            VALUES ({tenant},{setup.Ledger},{environment},'REAL',{setup.Scope.LegalEntityKey},{setup.Scope.LedgerKey},'CNY',{Day});
            INSERT INTO cp6_fin_mfg_v1.members(tenant_id,ledger_id,subject_id) VALUES ({tenant},{setup.Ledger},{setup.Actor.UserId});
            """);
        await SimulatedFiscalCalendar.PrepareAsync(db, Day.ToDateTime(TimeOnly.MinValue), status: status);
        return setup;
    }

    private async Task<GlSourceReceiveResultV1> Receive(Fixture setup, GlSourceProducerV1 producer, byte[] raw, SimulatedSource resolver)
    {
        await using var db = Context(setup);
        await using var tx = await db.Database.BeginTransactionAsync();
        var result = await new GlSourceApplication(db, protection, [resolver], policyOwner: resolver).ReceiveInUowAsync(producer, raw, default);
        await tx.CommitAsync();
        return result;
    }

    private async Task<GlCommandResultV1> Prepare(Fixture setup, SimulatedSource resolver, Guid eventId, GlPrepareCommandV1 input)
    {
        await using var db = Context(setup);
        await using var tx = await db.Database.BeginTransactionAsync();
        var app = new GlSourceApplication(db, protection, [resolver], policyOwner: resolver);
        var ledger = await app.OpenLedger(setup.Actor, setup.Ledger, setup.Scope.EnvironmentId, default);
        var result = await app.PrepareInUowAsync(ledger, setup.Actor, eventId, input, default);
        await tx.CommitAsync();
        return result;
    }

    private async Task<GlEventPlanV1> Plan(Fixture setup, SimulatedSource resolver, Guid eventId)
    {
        await using var db = Context(setup);
        await using var tx = await db.Database.BeginTransactionAsync();
        var app = new GlSourceApplication(db, protection, [resolver], policyOwner: resolver);
        var ledger = await app.OpenLedger(setup.Actor, setup.Ledger, setup.Scope.EnvironmentId, default);
        return await app.EventOriginal(ledger, setup.Actor.UserId, eventId, default);
    }

    private static UserPermissionContext Permission(Guid actor) => new()
    {
        UserId = actor, MenuKeys = ["fin-journal"], ActionKeys = ["fin-journal:add", "fin-journal:prepare", "fin-journal:revise"],
    };

    private static GlSourceEnvelopeV1 Envelope(FinanceScopeV1 scope)
    {
        var root = new CostPolicyRefV1(Costing, "SIMULATED-GL-FACT", "1", new('e', 64), "SOURCE_FACT");
        return new("gl.source/1.0", scope, Guid.NewGuid(), Costing, root.Id, "LINE-1", root.Version, "模拟单据",
            "COST_SETTLEMENT", root,
            [new("LINE-1", root.Version, root, "1.00000000", Known("10.00000000", root), Known("10.00000000", root),
                "ENTERPRISE_OWNED", [root])],
            "COMPLETE", Day, "CNY", Policy, Contract, [new("SOURCE_FACT", root)], [], null, null, "");
    }

    private static GlSourceAmountV1 Known(string amount, CostPolicyRefV1 source) => new("KNOWN", "CNY", amount, [source]);

    private static byte[] Wire(GlSourceEnvelopeV1 envelope)
    {
        var source = JsonSerializer.SerializeToElement(envelope, GlSourceWireV1.Json);
        var payload = source.EnumerateObject().Where(prop => prop.Name != "payloadDigest").ToDictionary(prop => prop.Name, prop => prop.Value);
        return GlSourceWireV1.Bytes(envelope with { PayloadDigest = GlSourceWireV1.Hash(GlSourceWireV1.Bytes(payload)) });
    }

    private static GlSourceOriginalV1 Original(byte[] bytes, params GlOwnerLegEvidenceV1[] legs)
    {
        var (_, core) = GlSourceWireV1.Envelope(bytes);
        var interval = new FinancePolicyIntervalV1(Day, null);
        return new(core, Policy, Contract, new(["COST_SETTLEMENT"], interval, "SIMULATED", "SIMULATED",
            8, "CNY", 8, 12, "HALF_UP", "LINE", "NO_EFFECT", "OA_DECISION",
            new(new("模拟 OA", "模拟审批政策", "1"), "1", new("sha256", "oa.app.canonical/2.0", new('a',64))),
            [new("WIP", [], Rule, [Mapping], ["SOURCE_FACT"])], [], Contract, Rule),
            new(Costing, "COST-GL-SOURCE-1", ["COST_SETTLEMENT"], interval, ["SOURCE_FACT"]), legs);
    }

    private sealed record Fixture(FinanceScopeV1 Scope, Guid Ledger, UserPermissionContext Actor);

    private sealed class SimulatedPendingSource(string readableDocument) : IGlSourceOriginalOwnerV1
    {
        public string Owner => Costing;
        internal bool CanRead { get; set; } = true;

        public Task<GlSourceOriginalV1?> ResolveInUowAsync(CP6Context context, GlSourceEnvelopeV1 envelope, CancellationToken ct)
            => Task.FromResult<GlSourceOriginalV1?>(null);

        public Task<bool> CanReadInUowAsync(CP6Context context, GlSourceEnvelopeV1 envelope, Guid actor, CancellationToken ct)
            => Task.FromResult(CanRead && envelope.SourceDocNo == readableDocument);
    }

    private sealed class SimulatedSource : IGlSourceOriginalOwnerV1, IGlAccountingPolicyOwnerV1
    {
        public string Owner => Costing;
        internal GlSourceOriginalV1? Proof { get; set; }
        internal Func<CancellationToken, Task>? BeforeResolve { get; init; }

        public async Task<GlSourceOriginalV1?> ResolveInUowAsync(CP6Context context, GlSourceEnvelopeV1 envelope, CancellationToken ct)
        {
            Assert.NotNull(context.Database.CurrentTransaction);
            if (BeforeResolve is not null) await BeforeResolve(ct);
            return Proof;
        }

        public Task<bool> CanReadInUowAsync(CP6Context context, GlSourceEnvelopeV1 envelope, Guid actor, CancellationToken ct)
            => Task.FromResult(true);

        public Task<GlPolicyAdoptionV1?> PinInUowAsync(CP6Context context, Guid ledger, GlSourceEnvelopeV1 envelope,
            GlSourceOriginalV1 original, CancellationToken ct) => Task.FromResult(
                original == Proof ? new GlPolicyAdoptionV1(_ => Task.FromResult(true)) : null);
    }
}
