using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.Persistence;
using CP6.Core.Services.ErpIntegration;
using CP6.Core.Services.Plm;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static CP6.Tests.Erp.CommercialOriginalWireTests;
using static CP6.Core.Services.ErpIntegration.CommercialCanonicalV1;

namespace CP6.Tests.Erp;

public sealed partial class CommercialIntakePostgreSqlTests
{
    private static readonly string[] Sections = ["requirement", "forecast", "stakeholders", "evidenceRefs", "requestedBy", "requestReason"];
    private static readonly IcCandidateQueryV1 Pending = new([], ["RECEIVED", "WAITING"], null, null, 30, null);
    private static readonly DateTimeOffset Start = new(2026, 9, 30, 10, 5, 0, TimeSpan.Zero);

    private sealed class Queue(string connection, Action? onClosed = null) : IDbContextFactory<ErpIntegrationContext>
    {
        public ErpIntegrationContext CreateDbContext()
        {
            var database = new DatabaseOptions(DatabaseProvider.PostgreSql);
            var profile = DatabaseMigrationProfile.For(database, DatabaseContextKind.ErpIntegration);
            var context = new ErpIntegrationContext(DatabaseContextOptions.Configure(new DbContextOptionsBuilder<ErpIntegrationContext>(),
                database, connection, profile.MigrationsAssembly, profile.HistoryTable, profile.HistorySchema).Options);
            if (onClosed != null)
                context.Database.GetDbConnection().StateChange += (_, args) =>
                {
                    if (args.CurrentState == System.Data.ConnectionState.Closed) onClosed();
                };
            return context;
        }
    }

    // 只模拟外部源、登记和签发，权限、原件、执行保护和实际业务使用同一隔离数据库。
    private sealed class Source(CommercialProtectionScenario scenario) : ICommercialIntakeAuthorityV1
    {
        public string[] Visible = Sections;
        public string[] Legal = ["MAIN-CN-01"];
        public string Scope = "scope-1";
        public string Field = "field-1";
        public Func<Task>? BeforeGrant;
        public Func<IcProtectionGrantV1, Task>? AfterGrant;
        public bool FailPublication;
        public Action? OnVerify;
        public bool WrongSigner;
        public bool Complete = true;
        public DateTimeOffset? ObservedAt;
        public string Watermark = "subject-1";
        public IcProtectionReadV1? LastPrepare;
        public string[] InitialMissing = ["DECISION_PATH_DETAIL"];
        public Func<int, Task>? OnDecision;
        public IcExecutionRefV1? Execution;
        public CommercialRouteV1 Route = FixtureRoute("handoff");
        public Task<IcRegistrationV1> HoldAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid tenant, Guid? actor,
            EngineeringIntakeCallerV1? service, string action, CancellationToken ct) =>
            Task.FromResult(new IcRegistrationV1(Legal, Scope, Field, Visible, Start.AddDays(1),
                new("MAIN_INTAKE", "registration", "1", "fixture-registration"), Complete, "fixture-writers-v1", ["FIXTURE_OWNER"]));
        public Task<IcTransportV1> VerifyAsync(NpgsqlConnection db, NpgsqlTransaction tx, EngineeringIntakeCallerV1 caller,
            ReadOnlyMemory<byte> original, CancellationToken ct)
        {
            OnVerify?.Invoke();
            return Task.FromResult(new IcTransportV1(Route, CommercialOriginalV1.Hash(original.Span),
                new("CRM_HO", Route.TenantId, Route.Producer, Route.Contract, Route.Epoch, caller.ClientId, "fixture", scenario.Clock.Utc)));
        }
        public Task<IcQualificationV1> ObserveAsync(CommercialOriginalV1 request, CancellationToken ct)
        {
            var subject = (IcHandoffSubjectV1)CommercialProtectionV1.Subject(request);
            return Task.FromResult(new IcQualificationV1(new(subject.Locator, "KNOWN_ALLOW", subject.Source,
                Watermark, "COMMERCIAL_HANDOFF", false, true, ObservedAt ?? scenario.Clock.Utc, new("CRM_HO", "source", "1", "fixture"), []),
                subject.Source.RequestVersion == "1" ? InitialMissing : [], ["REFUSED"], Start.AddHours(2)));
        }
        public async Task<IcProtectionReadV1> PrepareAsync(IcProtectionPrepareV1 prepare, CancellationToken ct)
        {
            Execution = prepare.Execution;
            if (BeforeGrant != null) await BeforeGrant();
            var result = await scenario.Owner.PrepareAsync(prepare, ct);
            LastPrepare = result;
            if (result.Grant != null && AfterGrant != null) await AfterGrant(result.Grant);
            return result;
        }
        public async Task<IcIssuanceV1> HoldDecisionAsync(NpgsqlConnection db, NpgsqlTransaction tx, IcOperatorV1 actor,
            CommercialOriginalV1 request, IcDecisionV1 decision, DateTimeOffset now, CancellationToken ct)
        {
            var needs = decision.Outcome == "NEEDS_INFO";
            if (OnDecision != null) await OnDecision(db.ProcessID);
            return new IcIssuanceV1(FixtureRoute("intake") with { TenantId = actor.TenantId },
                needs ? "fixture-intake-needs-v1" : "fixture-intake-accepted-v2",
                needs ? "IR-NEEDS-V1" : "IR-ACCEPT-V2", decision.Outcome == "ACCEPTED" ? "INTAKE-SUP-2" : null,
                new("MAIN_INTAKE", needs ? "needs-v1" : "accept-v2", "1", ""));
        }
        public IcEvidenceRefV1 Sign(string domain, ReadOnlyMemory<byte> content, IcEvidenceRefV1 evidence) =>
            evidence with { Authority = WrongSigner ? "OTHER" : evidence.Authority, ProofRef = "fixture-signature-" + evidence.Key };
        public Task<IcProtectionReadV1?> ReadGrantAsync(IcParticipantV1 p, string key, IcExecutionRefV1 e, CancellationToken ct) =>
            scenario.Originals.ReadGrantAsync(p, key, e, ct);
        public Task<IcExecutionTerminalV1?> ReadTerminalAsync(IcExecutionRefV1 e, CancellationToken ct) =>
            scenario.Originals.ReadTerminalAsync(e, ct);
        public async Task HoldCurrentAsync(NpgsqlConnection db, NpgsqlTransaction tx, IcAuthorityRequestV1 r, CancellationToken ct)
        {
            if (r.Action == IcAuthorityActionV1.PublishSource && r.Original?.Route.Contract is
                CommercialOriginalV1.Intake or CommercialOriginalV1.Quote or CommercialOriginalV1.Commercial)
            {
                if (FailPublication) throw new CommercialProtocolException("SIMULATED_ROLLBACK");
                return;
            }
            if (r.Action == IcAuthorityActionV1.Abort)
            {
                var abort = Vector<JsonElement>("F02-N01");
                Assert.Equal(abort.GetProperty("reasonCode").GetString(), r.AbortCode);
                Assert.Equal(abort.GetProperty("sourceDecision").Deserialize<IcEvidenceRefV1>(CommercialCanonicalV1.Json), r.Evidence);
                await using var check = new NpgsqlCommand("""
                    SELECT allowed FROM ic_fixture.authority WHERE tenant_id=@t AND action=@action FOR SHARE
                    """, db, tx);
                check.Parameters.AddWithValue("t", r.TenantId);
                check.Parameters.AddWithValue("action", (int)r.Action);
                Assert.True(await check.ExecuteScalarAsync(ct) is true);
                return;
            }
            await scenario.Gate.HoldCurrentAsync(db, tx, r, ct);
        }
    }

    private sealed record Flow(CommercialProtectionScenario Db, ICommercialIntakeV1 Owner, Source Source,
        EngineeringIntakeCallerV1 Caller, IcOperatorV1 Actor)
    {
        internal async Task<IcContextV1> Open(string name)
        {
            var request = FixtureOriginal(name);
            await Db.PublishAsync(request);
            Assert.Equal("RECEIVED", await Owner.ReceiveAsync(Caller, request.OriginalBytes()));
            var candidate = Assert.Single((await Owner.QueryAsync(Actor, Pending)).Items);
            Assert.Equal(request.BodyHash, candidate.RequestBodyHash);
            var key = candidate.Locator;
            var detail = await Owner.DetailAsync(Actor, new(key.HandoffId, key.RequestVersion, candidate.RequestBodyHash));
            Assert.True(detail.DecisionContentComplete);
            Assert.Equal(key, detail.Locator);
            return await Owner.ContextAsync(Actor, new(key.HandoffId, key.RequestVersion, detail.Reference));
        }
    }

    private static IDataProtectionProvider Protection(CommercialProtectionScenario scenario) =>
        DataProtectionProvider.Create(new DirectoryInfo(scenario.KeyRing),
            options => options.SetApplicationName("CP6.Main.WP02-22.isolated"));

    private async Task<Flow> Seed()
    {
        var db = await CommercialProtectionScenario.CreateAsync(fixture);
        db.Clock.Utc = Start;
        var tenant = FixtureTenant;
        var caller = new EngineeringIntakeCallerV1(tenant, "fixture", "crm", Guid.NewGuid(), DateTimeOffset.UtcNow.AddHours(1));
        await using var core = fixture.Context(tenant, new NpgsqlConnectionStringBuilder(db.Connection).Database!);
        var actor = new IcOperatorV1(tenant, Guid.NewGuid());
        core.Sys_Tenants.Add(new() { Id = tenant, TenantCode = "INTAKE", TenantName = "模拟" });
        core.Sys_Users.Add(new() { Id = actor.Actor, UserName = "intake", RoleId = 72, Password = "模拟凭据" });
        core.Sys_Roles.Add(new() { RoleId = 72, RoleName = "受理" });
        var menu = await core.Sys_Menus.SingleAsync(x => x.MenuKey == "commercial-intake");
        core.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = "commercial-intake", ScopeType = 5 });
        foreach (var action in new[] { "query", "decide", "result" })
        {
            core.Sys_MenuActions.Add(new() { MenuId = menu.MenuId, ActionCode = action, ActionName = action });
            core.Sys_RoleActions.Add(new() { MenuId = menu.MenuId, RoleId = 72, ActionCode = action });
        }
        core.CrmServiceTokenRecords.Add(new()
        {
            TenantId = tenant,
            Issuer = caller.Issuer,
            ClientId = caller.ClientId,
            Jti = caller.TokenId.ToString("D"),
            ExpiresAtUtc = caller.ExpiresAt
        });
        await core.SaveChangesAsync();
        var source = new Source(db);
        var services = new ServiceCollection().AddSingleton<IDbContextFactory<ErpIntegrationContext>>(new Queue(db.Connection))
            .AddSingleton<IDataProtectionProvider>(Protection(db))
            .AddSingleton<TimeProvider>(db.Clock).AddSingleton<ICommercialIntakeAuthorityV1>(source);
        var type = Assert.Single(typeof(ICommercialIntakeV1).Assembly.GetTypes(), t => t.IsClass && typeof(ICommercialIntakeV1).IsAssignableFrom(t));
        var owner = (ICommercialIntakeV1)ActivatorUtilities.CreateInstance(services.BuildServiceProvider(), type);
        return new(db, owner, source, caller, actor);
    }

    private static byte[] Decision(IcContextV1 context, bool needs = false) =>
        Data(new IcDecisionV1(context.ContextId, context.ContextHash, context.SlotVersion, needs ? "NEEDS_INFO" : "ACCEPTED",
            needs ? ["DECISION_PATH_DETAIL"] : [], null, "核对原需求", [new("MAIN_INTAKE", "decision", "1", "fixture")]));

    [CurrentPermissionPostgresFact]
    public async Task S13_S30_waits_without_binding_and_does_not_prove_no_effect()
    {
        var f = await Seed();
        var r = FixtureOriginal("handoff");
        var q = new IcOriginalQueryV1("HO-ORIGINAL-QUERY/1", FixtureTenant, "MAIN_INTAKE", "MAIN-CN-01",
            new("COMMERCIAL", r.Coordinates.Source.HandoffId, "1", r.Coordinates.Source.IntentDigest), null, 100);
        var page = await f.Owner.OriginalsAsync(f.Caller, q);
        Assert.Equal("NOT_OBSERVED", page.Observation);
        Assert.False(page.NoEffectProven);
        f.Db.Clock.Utc = Start.AddMinutes(3);
        Assert.Equal("WAITING_PREDECESSOR", await f.Owner.ReceiveAsync(f.Caller, FixtureBytes("handoff-supplement")));
        Assert.Equal(0, await f.Db.CountAsync("select count(*) from erp_integration.ic_handoff_v1"));
        Assert.Equal(0, await f.Db.CountAsync("select count(*) from erp_integration.ic_decision_v1"));
    }

    [CurrentPermissionPostgresFact]
    public async Task Real_predecessor_detail_context_and_protected_commit_keep_both_results()
    {
        var f = await Seed();
        Assert.Empty((await f.Owner.QueryAsync(f.Actor, Pending)).Items);
        var first = await f.Open("handoff");
        var op = Guid.NewGuid();
        var result = await f.Owner.DecideAsync(f.Actor, op, first.EditEtag, Decision(first, true));
        Assert.Null(result.IntakeId);
        f.Db.Clock.Utc = Start.AddMinutes(3).AddSeconds(5);
        var second = await f.Open("handoff-supplement");
        Assert.Equal("2", second.SlotVersion);
        Assert.Equal("32ac4d8a0cd19aea38c9ac99cc191327b66112eecb835590c44a3603c2f62e44", second.Detail.RequestBodyHash);
        var next = Guid.Parse("f1000000-0000-4000-8000-000000000002");
        f.Db.Clock.Utc = Start.AddMinutes(4);
        var bytes = Decision(second);
        var answers = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => f.Owner.DecideAsync(f.Actor, next, second.EditEtag, bytes)));
        Assert.All(answers, x => Assert.Equal("INTAKE-SUP-2", x.IntakeId));
        Assert.Equal(result, (await f.Owner.ReadAsync(f.Actor, op)).Result);
        Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_intake_v1"));
        Assert.Equal(2, await f.Db.CountAsync("select count(*) from erp_integration.ic_decision_v1"));
        Assert.Equal(2, await f.Db.CountAsync("select count(*) from erp_integration.ic_outbox_v1"));
        Assert.Equal(2, await f.Db.CountAsync("select count(*) from erp_integration.ic_execution_v1 where state='COMMITTED'"));
        Assert.Equal("COMMAND_CONFLICT", (await Assert.ThrowsAsync<CommercialProtocolException>(
            () => f.Owner.DecideAsync(f.Actor, next, second.EditEtag, Decision(second, true)))).Code);
    }
}
