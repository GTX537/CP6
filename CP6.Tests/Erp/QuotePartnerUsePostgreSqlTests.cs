using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.Services.ErpIntegration;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Common;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using CP6.Core.Services.Oa;
using CP6.Core.Services.Plm;
using CP6.Entity.DomainModels.Sys;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private const string DirectLegal = "PRICE-L";

    private static QuotePartnerCommandV1 DirectCommand(DirectQuote f, string action = "ISSUE") =>
        new(Guid.NewGuid(), f.Quote.Root, f.Seal.State.VersionNo, f.Seal.State.Version!.Digest, f.Seal.ETag,
            action, Guid.NewGuid(), Guid.NewGuid());

    private static Task<QuotePartnerResultV1> Consume(FormalQuoteOwnerV1 owner, QuotePartnerCommandV1 command) =>
        owner.ConsumePartnerAsync(command, new(command.QuoteId, command.VersionNo, command.SealDigest, command.Action, command.EffectId));

    private static Task<string[]> QuoteEffects(CP6Context db, Guid key) => db.Database.SqlQuery<string>($"""
        SELECT xmin::text AS "Value" FROM main_bp.use_receipts
        WHERE tenant_id={db.CurrentTenantId} AND consumer_owner='Main.QTN' AND use_key={key}
        UNION ALL
        SELECT xmin::text AS "Value" FROM cp6_main_owner_v1.operations
        WHERE tenant_id={db.CurrentTenantId} AND owner={QuotePartnerResultV1.Owner}
          AND object_ids[3]={key} AND state='COMMITTED' AND audit_json->>'receiptHash' IS NOT NULL
        """).ToArrayAsync();

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Core_two_real_uses_commit_together_and_restore_after_freeze()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h);
        var owner = f.Quote.Owner;
        var issue = DirectCommand(f);
        var accept = DirectCommand(f, "ACCEPT");
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await observer.Database.ExecuteSqlRawAsync("CREATE EXTENSION IF NOT EXISTS pg_walinspect SCHEMA public");
        foreach (var cmd in new[] { issue, accept })
        {
            var check = await owner.CheckPartnerAsync(cmd, new(cmd.QuoteId, cmd.VersionNo, cmd.SealDigest, cmd.Action, cmd.EffectId));
            Assert.Equal("NOT_OBSERVED", check.State);
            Assert.Null(check.Original);
            Assert.Empty(await QuoteEffects(observer, cmd.UseKey));
            var before = await observer.Database.SqlQueryRaw<string>("""SELECT pg_current_wal_insert_lsn()::text AS "Value" """).SingleAsync();
            var result = await Consume(owner, cmd);
            Assert.Equal(cmd.Action == "ISSUE" ? "SALES_NEW_SOURCE" : "SALES_CONFIRM", result.Receipt.Purpose);
            Assert.Equal("Main.QTN", result.Receipt.Consumer.Owner);
            Assert.Null(result.Receipt.Mapping);
            Assert.Null(result.Receipt.AccountId);
            Assert.False(result.Receipt.IsReusablePermit);
            Assert.Equal(cmd, result.Command);
            var rows = await QuoteEffects(observer, cmd.UseKey);
            Assert.Equal(2, rows.Length);
            Assert.NotEmpty(await UseOuterCommit(observer, before, rows));
            Assert.Equal(Digest(result), Digest(await owner.RecoverPartnerAsync(cmd.CommandKey)));
            var read = await owner.CheckPartnerAsync(cmd, null);
            Assert.Equal("REGISTERED", read.State);
            Assert.Equal(Digest(result), Digest(read.Original));
            Assert.Equal("CONFLICT", (await owner.CheckPartnerAsync(cmd with { EffectId = Guid.NewGuid() }, null)).State);
        }
        Assert.Equal("SEALED", (await owner.ReadAsync(issue.QuoteId)).State.Phase);
        var workspace = UseWorkspace(h, h.Db, f.Quote.Protection);
        var id = f.Quote.Body.Customer!.Id;
        await ApplyUseStatus(workspace, await PrepareUseStatus(workspace, id, "FROZEN"), Guid.NewGuid());
        var history = UseElement((await workspace.PostAsync("HISTORY", UseElement(new
        {
            legalEntityKey = DirectLegal, bpId = id, kind = "USE", beforeSequence = (string?)null, limit = 10
        }), null, null, null, default)).Body);
        Assert.Equal(2, history.GetProperty("items").GetArrayLength());
        Assert.DoesNotContain(issue.QuoteId.ToString("D"), history.GetRawText());
        foreach (var cmd in new[] { issue, accept })
            Assert.Equal(Digest(await owner.RecoverPartnerAsync(cmd.CommandKey)), Digest(await Consume(owner, cmd)));
        Assert.Equal(2, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Core_missing_continuation_or_unproven_direct_origin_never_consumes()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h);
        var cmd = DirectCommand(f);
        var owner = f.Quote.Owner;
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.ConsumePartnerAsync(cmd, null));
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.ConsumePartnerAsync(cmd,
            new(cmd.QuoteId, cmd.VersionNo, cmd.SealDigest, cmd.Action, Guid.Empty)));
        var origin = f.Quote.Host.Origin!;
        foreach (var bad in new QuotePartnerOriginV1?[] { null, origin with { Kind = "INTAKE" },
            origin with { AccountId = Guid.NewGuid() }, origin with { IntakeId = Guid.NewGuid().ToString("D") },
            origin with { Owner = "Main.Sales" }, origin with { Id = Guid.Empty }, origin with { Version = 0 },
            origin with { Digest = "" }, origin with { Digest = null! }, origin with { Tenant = Guid.NewGuid() },
            origin with { Environment = Guid.NewGuid() }, origin with { Legal = "OTHER" }, origin with { Mode = "DEMO" } })
        {
            f.Quote.Host.Origin = bad;
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(owner, cmd));
            Assert.Empty(await QuoteEffects(h.Db, cmd.UseKey));
        }
    }

    // 只模拟隔离部署的 CRM 传输、资格及发号机构。入站、保护准备、决定、原件与投票均由产品写入。
    private sealed class QuoteIntake(MappingOwnerFixture bridge, HttpClient transport, Guid? mappingAccount = null) : ICommercialIntakeAuthorityV1, IQuoteRouteAuthorityV1
    {
        private readonly CommercialProtectionScenario.OwnerDirectory originals = new();
        internal string IntakeNumber = "INTAKE-QTN-40";
        internal DateTimeOffset? RegistrationUntil;
        internal DateTimeOffset Until { get; init; } = DateTimeOffset.UtcNow.AddHours(1);
        private CommercialOriginalV1 request = null!;
        private string result = "";
        internal string Reason = "";
        internal Guid Account => mappingAccount ?? request.Coordinates.Source.AccountId;
        internal Guid Handoff => request.Coordinates.Source.HandoffId;
        internal string[] Sections = ["requirement", "forecast", "stakeholders", "evidenceRefs", "requestedBy", "requestReason"];
        internal CommercialIntakeService Service = null!;
        internal BusinessPartnerMappingAuthorityV1 Mapping { get; } = bridge.Adapter(transport);
        internal Guid Observation;
        internal string Semantic = "";
        internal bool Reject;
        internal bool PublicationAllowed = true;
        internal CommercialRouteV1? FrozenRoute;
        internal EngineeringIntakeCallerV1 Caller = null!;
        internal CommercialSourceHandoffV1 Source => request.Coordinates.Source;

        public Task<CommercialRouteV1?> HoldFrozenRouteAsync(NpgsqlConnection db, NpgsqlTransaction tx,
            IcRequestLocatorV1 locator, string intakeId, string receiptId, string resultHash, CancellationToken ct)
        {
            Assert.Same(db, tx.Connection);
            Assert.Equal(((IcHandoffSubjectV1)CommercialProtectionV1.Subject(request)).Locator, locator);
            Assert.Equal(IntakeNumber, intakeId);
            Assert.Equal("IR-1", receiptId);
            Assert.Equal(result, resultHash);
            return Task.FromResult(FrozenRoute);
        }
        internal bool Supplement;
        internal bool DelayLink;
        internal bool NeedReplacement;
        internal Func<BusinessPartnerWorkspaceV1, Task>? AfterLink;
        internal (Guid Id, string Code) Replacement;
        internal string AccountStatus = "ACTIVE";
        internal Func<QuotePartnerOriginV1, QuotePartnerOriginV1>? ChangeCreation;

        internal QuotePartnerOriginV1 Bind(QuotePartnerOriginV1 creation)
        {
            var bound = creation with
            {
                Owner = "MAIN_INTAKE", Kind = "INTAKE", Id = Handoff, Version = Supplement ? 2 : 1,
                Digest = QuotePartnerOriginV1.IntakeDigest(creation.Digest, request.BodyHash, result),
                IntakeId = IntakeNumber, AccountId = Account, ValidUntil = Until
            };
            return ChangeCreation?.Invoke(bound) ?? bound;
        }

        internal async Task Prepare(Harness h, EstimateSheetPriceFixture estimate)
        {
            var queue = await PrepareC03Queue(h);
            var protection = estimate.SourceFixture.Protection;
            originals.Owner = new(queue, protection, this, originals);
            Service = new(queue, protection, this);
            var caller = new EngineeringIntakeCallerV1(h.Tenant, "fixture", "crm", Guid.NewGuid(), Until);
            Caller = caller;
            await StageMenuActions(h, "commercial-intake", "query", "result", "decide");
            h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = "commercial-intake", ScopeType = 5 });
            h.Db.CrmServiceTokenRecords.Add(new()
            {
                TenantId = h.Tenant, Issuer = caller.Issuer, ClientId = caller.ClientId,
                Jti = caller.TokenId.ToString("D"), ExpiresAtUtc = caller.ExpiresAt
            });
            await h.Db.SaveChangesAsync();
            h.Db.ChangeTracker.Clear();
            var route = CommercialOriginalWireTests.FixtureRoute("handoff") with { TenantId = h.Tenant, LegalEntityKey = DirectLegal };
            var actor = new IcOperatorV1(h.Tenant, h.User);
            if (Supplement) await Decide("handoff", true);
            await Decide(Supplement ? "handoff-supplement" : "handoff", false);

            async Task Decide(string name, bool needs)
            {
                var envelope = JsonNode.Parse(CommercialOriginalWireTests.FixtureBytes(name))!;
                var intent = envelope["intent"]!;
                envelope["tenantId"] = h.Tenant;
                intent["tenantId"] = h.Tenant;
                intent["targetLegalEntityKey"] = DirectLegal;
                Reason = intent["requestReason"]!.GetValue<string>();
                envelope["intentDigest"] = CommercialCanonicalV1.Digest("OPP-INTENT-CANON-1", JsonSerializer.SerializeToElement(intent));
                if (envelope["supersession"] is { } next)
                {
                    next["tenantId"] = h.Tenant;
                    next["priorIntentDigest"] = request.Coordinates.Source.IntentDigest;
                    next["newIntentDigest"] = envelope["intentDigest"]!.DeepClone();
                    next["priorMainReceiptId"] = "IR-NEEDS";
                    next["priorIntakeBusinessDigest"] = await h.Db.Database.SqlQuery<string>($"""
                        SELECT business_digest AS "Value" FROM erp_integration.ic_decision_v1
                        WHERE tenant_id={h.Tenant} AND h={Handoff} AND v=1 AND outcome='NEEDS_INFO'
                        """).SingleAsync();
                    next["needsInfoEvidence"] = JsonSerializer.SerializeToNode(new IcEvidenceRefV1(
                        "MAIN_INTAKE", "needs-v1", "1", "fixture-signature-needs-v1"), CommercialCanonicalV1.Json);
                    next["recordedAt"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture);
                }
                var bytes = JsonSerializer.SerializeToUtf8Bytes(envelope);
                request = CommercialOriginalV1.Capture(route, CommercialOriginalV1.Hash(bytes), bytes);
                await using (var tx = await h.Db.Database.BeginTransactionAsync())
                {
                    await originals.Owner.PublishWithinAsync((NpgsqlConnection)h.Db.Database.GetDbConnection(),
                        (NpgsqlTransaction)tx.GetDbTransaction(), request, new("CRM_HO", "1", "fixture-writers-v1",
                            "subject-1", "purpose-" + CommercialProtectionV1.MainIntakeNewEffect, "policy-1", null));
                    await tx.CommitAsync();
                }
                Assert.Equal("RECEIVED", await Service.ReceiveAsync(caller, bytes));
                var version = request.Coordinates.Source.RequestVersion;
                var detail = await Service.DetailAsync(actor, new(Handoff, version, request.BodyHash));
                var context = await Service.ContextAsync(actor, new(Handoff, version, detail.Reference));
                var decision = new IcDecisionV1(context.ContextId, context.ContextHash, context.SlotVersion,
                    needs ? "NEEDS_INFO" : Reject ? "REJECTED_FINAL" : "ACCEPTED",
                    needs ? ["DECISION_PATH_DETAIL"] : [], Reject ? "REFUSED" : null, "核实客户要求",
                    [new("MAIN_INTAKE", "decision", "1", "fixture")]);
                var receipt = await Service.DecideAsync(actor, Guid.NewGuid(), context.EditEtag, CommercialCanonicalV1.Data(decision));
                Assert.Equal(Reject || needs ? null : IntakeNumber, receipt.IntakeId);
                result = await h.Db.Database.SqlQuery<string>($"""
                    SELECT body_hash AS "Value" FROM erp_integration.ic_result_v1
                    WHERE tenant_id={h.Tenant} AND h={Handoff} AND v::text={version} AND contract='OPP-INTAKE/1'
                    """).SingleAsync();
            }

            await GrantPartnerActions(h, "mapping", "mapping.read", "mapping.correct", "mapping.reconcile");
            foreach (var purpose in new[] { "ACCOUNT_IDENTITY", "BP_MAPPING_DECISION", "CRM_PROJECTION", "ACC_MAPPING_AUTHORITY" })
                await InstallMappingBinding(h, bridge.Binding(purpose));
            var workspace = MappingService(h, h.Db, protection, Mapping);
            if (NeedReplacement) Replacement = await CreateUsePartner(h, protection, legal: DirectLegal);
            bridge.Account(Account, "00004103", AccountStatus);
            var observed = await workspace.ProbeMappingAccount(UseElement(new { legalEntityKey = DirectLegal, accountId = Account }), default);
            Observation = UseElement(observed.Body).GetProperty("observation").GetProperty("observationId").GetGuid();
            if (DelayLink) return;
            await Link(h, workspace, estimate);
            await Guard(h, true);
            if (AfterLink != null) await AfterLink(workspace);
        }

        internal async Task Link(Harness h, BusinessPartnerWorkspaceV1 workspace, EstimateSheetPriceFixture estimate)
        {
            var link = await Preview(h, workspace, "LINK", estimate.Versions[0].Customer.Id, estimate.SourceFixture.Customer);
            var linked = await Apply(workspace, link);
            Semantic = linked.GetProperty("receipt").GetProperty("mapping").GetProperty("semanticHash").GetString()!;
        }

        internal async Task Guard(Harness h, bool active, long revision = 1)
        {
            // 独立模拟账户签发方的使用守卫，持同一法人排他门，不能在用途事务写入。
            await using var tx = await h.Db.Database.BeginTransactionAsync();
            await BpUseScopeGate.LockAsync(h.Db, DirectLegal, true, default);
            var authority = BusinessPartnerWorkspaceV1.MappingAuthorityHash(bridge.Binding("ACCOUNT_IDENTITY"));
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO main_bp.mapping_use_guards(tenant_id,legal_entity_key,account_id,revision,semantic_hash,account_business_version,authority_hash,active)
                VALUES({h.Tenant},{DirectLegal},{Account},{revision},{Semantic},{"9007199254740993"},{authority},{active})
                ON CONFLICT (tenant_id,legal_entity_key,account_id) DO UPDATE SET revision=EXCLUDED.revision,
                  semantic_hash=EXCLUDED.semantic_hash,active=EXCLUDED.active
                """);
            await tx.CommitAsync();
        }

        internal async Task<BusinessPartnerWorkspaceV1.HttpResult> Preview(Harness h, BusinessPartnerWorkspaceV1 ws,
            string action, Guid? target, string? code, Guid? correction = null, MappingTestRecord? journal = null)
        {
            var input = UseElement(new { legalEntityKey = DirectLegal, accountId = Account, observationId = Observation,
                candidateCriteria = code == null ? null : MappingCriteria(code, "模拟用途伙伴" + code) });
            var context = UseElement((await ws.PrepareMappingContext(input, default)).Body);
            var version = context.GetProperty("head").GetProperty("mappingRevision").GetString();
            var reason = "核实报价客户关系";
            Guid? binding = null;
            MappingTestRef[] evidence = [];
            if (action is "REPLACE" or "UNLINK" or "CORRECT_CURRENT")
            {
                var subject = new { legalEntityKey = DirectLegal, accountId = Account, action, expectedMappingRevision = version,
                    targetBpId = target, correctionContextId = correction, reason };
                var record = journal ?? TestEvidence("Main.ApprovedEvidence", Guid.NewGuid().ToString("D"), "BP_MAPPING_DECISION",
                    new { sourceType = "模拟本次已批准的原决定", subject, originalRef = Guid.NewGuid() });
                bridge.Evidence(record, subject);
                await SetEvidenceGuard(h, bridge, Account, "BP_MAPPING_DECISION", MappingOwnerFixture.EvidenceGuard(Account), "1");
                evidence = [record.Reference];
                var bound = await ws.BindMappingDecision(UseElement(new { subject, evidence }), default);
                binding = UseElement(bound.Body).GetProperty("bindingId").GetGuid();
            }
            var preview = await ws.PrepareMappingPreview(UseElement(new
            {
                context = context.GetProperty("reference"), legalEntityKey = DirectLegal, accountId = Account,
                observationId = Observation, expectedMappingRevision = version, action, targetBpId = target, newPartner = (object?)null,
                correctionContextId = correction, decisionBindingId = binding, candidateSetHash = context.GetProperty("candidates").GetProperty("setHash").GetString(),
                decisionEvidence = evidence, reason
            }), null, default);
            Assert.True(UseElement(preview.Body).GetProperty("canApply").GetBoolean(), UseElement(preview.Body).GetProperty("issues").GetRawText());
            return preview;
        }

        internal static async Task<JsonElement> Apply(BusinessPartnerWorkspaceV1 ws, BusinessPartnerWorkspaceV1.HttpResult preview) =>
            UseElement((await ws.ApplyMapping(UseElement(new { preview = UseElement(preview.Body).GetProperty("reference") }),
                preview.ETag, Guid.NewGuid().ToString("D"), null, default)).Body);

        public Task<IcRegistrationV1> HoldAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid tenant, Guid? actor,
            EngineeringIntakeCallerV1? service, string action, CancellationToken ct)
        {
            Assert.Same(db, tx.Connection);
            Assert.Equal(request.Route.TenantId, tenant);
            return Task.FromResult(new IcRegistrationV1([DirectLegal], "scope-1", "field-1", Sections, RegistrationUntil ?? Until,
                new("MAIN_INTAKE", "registration", "1", "fixture-registration"), true, "fixture-writers-v1", ["FIXTURE_OWNER"]));
        }
        public Task<IcTransportV1> VerifyAsync(NpgsqlConnection db, NpgsqlTransaction tx, EngineeringIntakeCallerV1 caller,
            ReadOnlyMemory<byte> original, CancellationToken ct) => Task.FromResult(new IcTransportV1(request.Route,
                CommercialOriginalV1.Hash(original.Span), new("CRM_HO", caller.TenantId, "CRM_HO", request.Route.Contract,
                    request.Route.Epoch, caller.ClientId, "fixture", DateTimeOffset.UtcNow.AddMilliseconds(-5))));
        public Task<IcQualificationV1> ObserveAsync(CommercialOriginalV1 original, CancellationToken ct)
        {
            var subject = (IcHandoffSubjectV1)CommercialProtectionV1.Subject(original);
            return Task.FromResult(new IcQualificationV1(new(subject.Locator, "KNOWN_ALLOW", subject.Source, "subject-1",
                "COMMERCIAL_HANDOFF", false, true, DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()),
                new("CRM_HO", "source", "1", "fixture"), []),
                Supplement && subject.Source.RequestVersion == "1" ? ["DECISION_PATH_DETAIL"] : [], ["REFUSED"], Until));
        }
        public Task<IcProtectionReadV1> PrepareAsync(IcProtectionPrepareV1 input, CancellationToken ct) =>
            originals.Owner.PrepareAsync(input, ct);
        public Task<IcIssuanceV1> HoldDecisionAsync(NpgsqlConnection db, NpgsqlTransaction tx, IcOperatorV1 actor,
            CommercialOriginalV1 original, IcDecisionV1 decision, DateTimeOffset now, CancellationToken ct)
        {
            if (decision.Outcome == "ACCEPTED")
                FrozenRoute = CommercialOriginalWireTests.FixtureRoute("quote") with
                { TenantId = actor.TenantId, LegalEntityKey = DirectLegal };
            return Task.FromResult(new IcIssuanceV1(CommercialOriginalWireTests.FixtureRoute("intake") with
                { TenantId = actor.TenantId, LegalEntityKey = DirectLegal },
                decision.Outcome == "NEEDS_INFO" ? "fixture-needs" : "fixture-accept",
                decision.Outcome == "NEEDS_INFO" ? "IR-NEEDS" : "IR-1",
                decision.Outcome == "ACCEPTED" ? IntakeNumber : null,
                new("MAIN_INTAKE", decision.Outcome == "NEEDS_INFO" ? "needs-v1" : "accept-v1", "1", "")));
        }
        public IcEvidenceRefV1 Sign(string domain, ReadOnlyMemory<byte> content, IcEvidenceRefV1 evidence) =>
            evidence with { ProofRef = "fixture-signature-" + evidence.Key };
        public Task<IcProtectionReadV1?> ReadGrantAsync(IcParticipantV1 p, string key, IcExecutionRefV1 e, CancellationToken ct) =>
            originals.ReadGrantAsync(p, key, e, ct);
        public Task<IcExecutionTerminalV1?> ReadTerminalAsync(IcExecutionRefV1 e, CancellationToken ct) =>
            originals.ReadTerminalAsync(e, ct);
        public Task HoldCurrentAsync(NpgsqlConnection db, NpgsqlTransaction tx, IcAuthorityRequestV1 r, CancellationToken ct)
        {
            Assert.Same(db, tx.Connection);
            Assert.Equal(request.Route.TenantId, r.TenantId);
            Assert.True(DateTimeOffset.UtcNow < Until);
            if (!PublicationAllowed && r.Action == IcAuthorityActionV1.PublishSource)
                throw new CommercialProtocolException("FORBIDDEN");
            return Task.CompletedTask;
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Source_scalar_intake_number_is_exact_through_both_uses_and_recovery()
    {
        await using var h = await Seed();
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
        using var http = new HttpClient();
        var number = " " + string.Concat(Enumerable.Repeat("\U00020000", 126)) + " ";
        Assert.Equal(128, number.EnumerateRunes().Count());
        Assert.Equal(number, CommercialWireV1.RequireKey(number));
        var source = new QuoteIntake(bridge, http) { IntakeNumber = number };
        var f = await DirectSeal(h, intake: source);
        var origin = f.Quote.Host.Origin!;
        Assert.Equal(number, origin.IntakeId);
        Assert.Equal(number, await h.Db.Database.SqlQuery<string>($"""
            SELECT intake_id AS "Value" FROM erp_integration.ic_intake_v1 WHERE tenant_id={h.Tenant} AND h={source.Handoff}
            """).SingleAsync());
        foreach (var invalid in new[] { null, "", "   ", "a\tb", number + "A" })
        {
            Assert.Throws<CommercialProtocolException>(() => CommercialWireV1.RequireKey(invalid));
            Assert.False((origin with { IntakeId = invalid }).IsIntake);
        }
        Assert.True((origin with { IntakeId = Guid.NewGuid().ToString("D").ToUpperInvariant() }).IsIntake);
        Assert.False((origin with { Owner = "CRM_HO" }).IsIntake);
        foreach (var action in new[] { "ISSUE", "ACCEPT" })
        {
            var cmd = DirectCommand(f, action);
            var saved = await Consume(f.Quote.Owner, cmd);
            var recovered = await f.Quote.Owner.RecoverPartnerAsync(cmd.CommandKey);
            Assert.Equal(Digest(saved), Digest(recovered));
            Assert.Equal(number, recovered.Origin.IntakeId);
            var reference = Assert.Single(recovered.Receipt.DependencyRefs, r => r.Purpose == "OPP-INTAKE/1");
            Assert.Equal(("MAIN_INTAKE", number, "1"), (reference.Owner, reference.Id, reference.Version));
            Assert.True(Hash(reference.Digest));
        }
        Assert.Equal(2, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Source_accepted_mapping_both_uses_commit_and_restore_after_freeze()
    {
        await using var h = await Seed();
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
        using var http = new HttpClient();
        var source = new QuoteIntake(bridge, http);
        var f = await DirectSeal(h, intake: source);
        var q = f.Quote;
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await observer.Database.ExecuteSqlRawAsync("CREATE EXTENSION IF NOT EXISTS pg_walinspect SCHEMA public");
        Task<string[]> SourceFacts() => observer.Database.SqlQuery<string>($"""
            SELECT '受理/'||xmin::text||'/'||body_hash AS "Value" FROM erp_integration.ic_result_v1 WHERE tenant_id={h.Tenant}
            UNION ALL SELECT '投递/'||xmin::text||'/'||event_id FROM erp_integration.ic_outbox_v1 WHERE tenant_id={h.Tenant}
            UNION ALL SELECT '映射/'||xmin::text||'/'||semantic_hash FROM main_bp.mapping_revisions WHERE tenant_id={h.Tenant}
            UNION ALL SELECT '签认/'||xmin::text||'/'||digest FROM main_bp.mapping_owner_decisions WHERE tenant_id={h.Tenant}
            ORDER BY 1
            """).ToArrayAsync();
        var initial = await SourceFacts();
        Assert.Equal(4, initial.Length);
        var results = new List<QuotePartnerResultV1>();
        foreach (var action in new[] { "ISSUE", "ACCEPT" })
        {
            var cmd = DirectCommand(f, action);
            var check = await q.Owner.CheckPartnerAsync(cmd, new(cmd.QuoteId, cmd.VersionNo, cmd.SealDigest, action, cmd.EffectId));
            Assert.Equal("NOT_OBSERVED", check.State);
            Assert.Empty(await QuoteEffects(observer, cmd.UseKey));
            var before = await observer.Database.SqlQueryRaw<string>("""SELECT pg_current_wal_insert_lsn()::text AS "Value" """).SingleAsync();
            var result = await Consume(q.Owner, cmd);
            Assert.Equal(q.Host.Origin, result.Origin);
            Assert.Equal(source.Account, result.Receipt.AccountId);
            Assert.Equal(new BpUseMapping(source.Account, DirectLegal, "1", "LINKED", f.Estimate.SourceFixture.Customer, source.Semantic),
                result.Receipt.Mapping);
            Assert.False(result.Receipt.IsReusablePermit);
            Assert.Equal(cmd.Purpose, result.Receipt.Purpose);
            var rows = await QuoteEffects(observer, cmd.UseKey);
            Assert.Equal(2, rows.Length);
            Assert.NotEmpty(await UseOuterCommit(observer, before, rows));
            results.Add(result);
        }
        var ws = UseWorkspace(h, h.Db, q.Protection);
        await ApplyUseStatus(ws, await PrepareUseStatus(ws, q.Body.Customer!.Id, "FROZEN"), Guid.NewGuid());
        foreach (var saved in results)
        {
            Assert.Equal(Digest(saved), Digest(await q.Owner.RecoverPartnerAsync(saved.Command.CommandKey)));
            Assert.Equal(Digest(saved), Digest(await Consume(q.Owner, saved.Command)));
        }
        Assert.Equal(initial, await SourceFacts());
        Assert.Equal(2, results.Select(x => x.Receipt.ReceiptHash).Distinct().Count());
        Assert.Equal(2, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Source_rejected_wrong_or_unbound_intake_never_becomes_manual()
    {
        foreach (var scenario in new[] { "REJECTED_FINAL", "ACCOUNT", "EMPTY", "VERSION", "DIGEST", "EXPIRED", "INACTIVE" })
        {
            await using var h = await Seed();
            await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
            using var http = new HttpClient();
            var source = new QuoteIntake(bridge, http)
            {
                Reject = scenario == "REJECTED_FINAL", AccountStatus = scenario == "INACTIVE" ? "INACTIVE" : "ACTIVE",
                ChangeCreation = o => scenario switch
                {
                    "ACCOUNT" => o with { AccountId = Guid.NewGuid() },
                    "EMPTY" => o with { AccountId = null },
                    "VERSION" => o with { Version = 9007199254740993 },
                    "DIGEST" => o with { Digest = new string('b', 64) },
                    "EXPIRED" => o with { ValidUntil = DateTimeOffset.UtcNow.AddMinutes(-1) },
                    _ => o
                }
            };
            var f = await DirectSeal(h, intake: source);
            var cmd = DirectCommand(f);
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(f.Quote.Owner, cmd));
            Assert.Equal(503, error.Status);
            Assert.Empty(await QuoteEffects(h.Db, cmd.UseKey));
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Source_missing_slot_and_guard_reject_even_after_late_link()
    {
        await using var h = await Seed();
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
        using var http = new HttpClient();
        var source = new QuoteIntake(bridge, http) { DelayLink = true };
        var f = await DirectSeal(h, intake: source);
        var cmd = DirectCommand(f);
        async Task Denied()
        {
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(f.Quote.Owner, cmd));
            Assert.Equal("OWNER_PARTICIPANT_UNPROVEN", error.Message);
            Assert.Empty(await QuoteEffects(h.Db, cmd.UseKey));
        }
        await Denied();
        var ws = MappingService(h, h.Db, f.Quote.Protection, source.Mapping);
        await source.Link(h, ws, f.Estimate);
        await Denied();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Source_wrong_authority_conflict_missing_decision_and_exact_account_version()
    {
        await using var h = await Seed();
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
        using var http = new HttpClient();
        var source = new QuoteIntake(bridge, http);
        var f = await DirectSeal(h, intake: source);
        var cmd = DirectCommand(f);
        async Task Denied()
        {
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(f.Quote.Owner, cmd));
            Assert.Equal("OWNER_PARTICIPANT_UNPROVEN", error.Message);
            Assert.Empty(await QuoteEffects(h.Db, cmd.UseKey));
        }
        await source.Guard(h, false);
        await Denied();
        await source.Guard(h, true);
        var binding = bridge.Binding("ACC_MAPPING_AUTHORITY");
        await InstallMappingBinding(h, binding with { OrganizationId = Guid.NewGuid() });
        await Denied();
        await InstallMappingBinding(h, binding);
        async Task Change(string accountVersion, bool conflict, long? position)
        {
            await using var tx = await h.Db.Database.BeginTransactionAsync();
            await BpUseScopeGate.LockAsync(h.Db, DirectLegal, true, default);
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE main_bp.mapping_use_guards SET account_business_version={accountVersion}
                 WHERE tenant_id={h.Tenant} AND account_id={source.Account};
                UPDATE main_bp.mapping_slots SET owner_conflict={conflict},decision_position={position}
                 WHERE tenant_id={h.Tenant} AND account_id={source.Account}
                """);
            await tx.CommitAsync();
        }
        await Change("9007199254740992", false, 1);
        await Denied();
        await Change("9007199254740993", true, 1);
        await Denied();
        await Change("9007199254740993", false, null);
        await Denied();
        await Change("9007199254740993", false, 1);
        var prior = await Consume(f.Quote.Owner, cmd);
        Assert.Contains(prior.Receipt.DependencyRefs, x => x.Purpose == "ACCOUNT_IDENTITY" &&
            x.Version == "9007199254740993" && Guid.Parse(x.Id) == source.Account);
        Assert.Contains(prior.Receipt.DependencyRefs, x => x.Purpose == "ACC_MAPPING_AUTHORITY" && x.Version == "1");
        Assert.Contains(prior.Receipt.DependencyRefs, x => x.Purpose == "OPP-INTAKE/1" && x.Version == "1");
        await source.Guard(h, false);
        Assert.Equal(Digest(prior), Digest(await f.Quote.Owner.RecoverPartnerAsync(cmd.CommandKey)));
        cmd = DirectCommand(f, "ACCEPT");
        await Denied();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Source_later_result_blocks_new_use_preserves_old_and_hides_without_read_rights()
    {
        await using var h = await Seed();
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
        using var http = new HttpClient();
        var source = new QuoteIntake(bridge, http);
        var f = await DirectSeal(h, intake: source);
        var owner = f.Quote.Owner;
        var issue = DirectCommand(f);
        var accept = DirectCommand(f, "ACCEPT");
        var prior = await Consume(owner, issue);
        var visible = source.Sections;
        source.Sections = ["forecast"];
        await HiddenQuote(() => owner.RecoverPartnerAsync(issue.CommandKey));
        await HiddenQuote(() => owner.CheckPartnerAsync(issue with { EffectId = Guid.NewGuid() }, null));
        await HiddenQuote(() => owner.RecoverPartnerAsync(Guid.NewGuid()));
        await HiddenQuote(() => Consume(owner, accept));
        source.Sections = visible;
        // 在同根下模拟外部目录出现无法证实的后续结果，不把它当作新的受理决定。
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using (var tx = await observer.Database.BeginTransactionAsync())
        {
            var native = (NpgsqlTransaction)tx.GetDbTransaction();
            await CommercialProtectionStoreV1.LockKeyAsync(native.Connection!, native, "ic-handoff",
                h.Tenant, "CRM_HO/" + source.Handoff.ToString("D"), default);
            Assert.Equal(1, await observer.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO erp_integration.ic_result_v1
                SELECT tenant_id,h,v,contract,producer,epoch,business_key,2,'correction-2',body_hash,business_digest,original_cipher
                FROM erp_integration.ic_result_v1 WHERE tenant_id={h.Tenant} AND h={source.Handoff} AND ordinal=1
                """));
            await tx.CommitAsync();
        }
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(owner, accept));
        Assert.Empty(await QuoteEffects(observer, accept.UseKey));
        Assert.Equal(Digest(prior), Digest(await owner.RecoverPartnerAsync(issue.CommandKey)));
        await h.Db.Sys_RoleActions.Where(a => a.MenuId == 212 && a.ActionCode == "mapping.read").ExecuteDeleteAsync();
        await HiddenQuote(() => owner.RecoverPartnerAsync(issue.CommandKey));
        await HiddenQuote(() => owner.CheckPartnerAsync(issue with { Action = "ACCEPT" }, null));
        Assert.Equal(1, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Source_account_deadline_at_final_check_rolls_back_both_sides()
    {
        var probe = new QuoteWriteProbe();
        await using var h = await Seed(probe);
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
        using var http = new HttpClient();
        var source = new QuoteIntake(bridge, http);
        var f = await DirectSeal(h, intake: source);
        var cmd = DirectCommand(f);
        probe.FinalClock = await h.Db.Database.SqlQuery<DateTimeOffset>($"""
            SELECT expires_at AS "Value" FROM main_bp.mapping_account_observations
             WHERE tenant_id={h.Tenant} AND observation_id={source.Observation}
            """).SingleAsync();
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(f.Quote.Owner, cmd));
        Assert.Equal("OWNER_PARTICIPANT_UNPROVEN", error.Message);
        Assert.Equal(1, probe.ClockReads);
        Assert.Empty(await QuoteEffects(h.Db, cmd.UseKey));
    }

    private sealed record DirectCustomer(Guid Id, string Code, BusinessPartnerIdentityRefV1 Identity, LocalLedger? Finance);

    private sealed class LocalLedger(Harness h, Guid context) : IQuoteFinanceContextV1
    {
        public Task<Guid> CurrentAsync(CP6Context db, NpgsqlTransaction transaction, Guid actor, string legalEntityKey,
            CancellationToken ct) => Task.FromResult(db.CurrentTenantId == h.Tenant && actor == h.User && legalEntityKey == DirectLegal &&
                transaction == db.Database.CurrentTransaction?.GetDbTransaction() ? context : Guid.Empty);
    }

    private static async Task<DirectCustomer> DirectIdentity(Harness h, (Guid Id, string Code) customer, LocalLedger? ledger = null)
    {
        var source = new BusinessPartnerIdentityOwnerV1(h.Db, OwnedUseAuthority(h, h.Db));
        return new(customer.Id, customer.Code, (await source.ReadAsync(customer.Id)).Reference, ledger);
    }

    private async Task<(DirectQuote Quote, Guid Bank, Guid Ledger)> BankQuote(Harness h)
    {
        Guid bank = default, ledger = default;
        var f = await DirectSeal(h, async estimate =>
        {
            var protection = estimate.SourceFixture.Protection;
            await GrantPartnerActions(h, BusinessPartnerFinanceReferenceReader.ReadAction);
            bank = await CreateLegacyFundsBank(h, "0000000000004040");
            ledger = (await SeedGlBoard(h, "quote-use", legal: DirectLegal)).Ledger;
            var environment = ScopeEnvironment.ToString("D");
            var scope = new ManufacturingFinanceScopeV1(h.Db, environment);
            var context = await scope.IssueContextAsync(ledger, h.User, default);
            var partner = await CreateUsePartner(h, protection, legal: DirectLegal);
            // 隔离部署用 20261027230000 的原始回填语句重新采集实际根。档案版本和身份版独立递增。
            await using (var tx = await h.Db.Database.BeginTransactionAsync())
            {
                await BpUseScopeGate.LockAsync(h.Db, DirectLegal, true, default);
                await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                    SELECT cp6_business_partner_identity_v1.capture(to_jsonb(p),true)
                    FROM public."T_WebBusinessPartner" p
                    WHERE p."TenantId"={h.Tenant} AND p."Id"={partner.Id} FOR SHARE OF p
                    """);
                await tx.CommitAsync();
            }
            var reference = await NativeFinanceReference(h, BusinessPartnerFinanceReferenceReader.LegacyBankOwner, bank);
            await RegisterFinanceScope(h, ledger, reference, null);
            await StoreFinanceLink(h, partner.Id, ledger, BusinessPartnerFinanceReferenceReader.ReceiptBank, reference, 2);
            var ws = UseWorkspace(h, h.Db, protection, environment);
            var preview = await ws.PostAsync("PROFILE_PREVIEW", UseElement(new
            {
                bpId = partner.Id, expectedRevision = "1", changes = Array.Empty<object>(), relationChanges = Array.Empty<object>(),
                financeLinkChanges = new[] { new { kind = "RECEIPT_BANK", reference } }, reason = "隔离账套收款引用"
            }), null, null, context, default);
            Assert.True(UseElement(preview.Body).GetProperty("canApply").GetBoolean());
            await ws.PostAsync("PROFILE_APPLY", UseElement(new { preview = UseElement(preview.Body).GetProperty("reference") }),
                preview.ETag, Guid.NewGuid().ToString("D"), context, default);
            return await DirectIdentity(h, partner, new(h, context));
        });
        return (f, bank, ledger);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Gates_real_bank_distinct_identity_and_profile_current_ledger_and_revocation()
    {
        await using var h = await Seed();
        var (f, bank, ledger) = await BankQuote(h);
        var issue = DirectCommand(f);
        var accept = DirectCommand(f, "ACCEPT");
        var owner = f.Quote.Owner;
        var result = await Consume(owner, issue);
        Assert.Equal("2", result.Receipt.Bp.Revision);
        Assert.Equal("3", Assert.Single(result.Receipt.DependencyRefs, x => x.Purpose == "BP_IDENTITY").Version);
        Assert.Contains(result.Receipt.DependencyRefs, x => x.Owner == BusinessPartnerFinanceReferenceReader.LegacyBankOwner);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_fin_mfg_v1.members SET enabled=false WHERE tenant_id={h.Tenant} AND ledger_id={ledger} AND subject_id={h.User}
            """);
        await HiddenQuote(() => owner.RecoverPartnerAsync(issue.CommandKey));
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(owner, accept));
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_fin_mfg_v1.members SET enabled=true WHERE tenant_id={h.Tenant} AND ledger_id={ledger} AND subject_id={h.User}
            """);
        await h.Db.BankAccounts.Where(x => x.Id == bank).ExecuteUpdateAsync(set => set.SetProperty(x => x.IsActive, false));
        Assert.Equal(Digest(result), Digest(await owner.RecoverPartnerAsync(issue.CommandKey)));
        Assert.Equal("OWNER_PARTICIPANT_UNPROVEN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => Consume(owner, accept))).Message);
        Assert.Empty(await QuoteEffects(h.Db, accept.UseKey));
        Assert.Equal(1, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Gates_closure_rechecks_second_partner_and_actual_site()
    {
        await using var h = await Seed();
        Guid dependency = default;
        var f = await DirectSeal(h, async estimate =>
        {
            var protection = estimate.SourceFixture.Protection;
            var ar = await CreateUsePartner(h, protection, ["AccountsReceivable", "Billing", "Receipt"],
                ["AR_BILLING", "BILLING_RECEIPT"], legal: DirectLegal);
            dependency = ar.Id;
            var partner = await CreateUsePartner(h, protection, ["Customer"], [],
                new Dictionary<string, Guid> { ["CUSTOMER_AR"] = ar.Id }, legal: DirectLegal);
            return await DirectIdentity(h, partner);
        });
        var workspace = UseWorkspace(h, h.Db, f.Quote.Protection);
        await ApplyUseStatus(workspace, await PrepareUseStatus(workspace, dependency, "FROZEN"), Guid.NewGuid());
        var cmd = DirectCommand(f);
        var check = await f.Quote.Owner.CheckPartnerAsync(cmd,
            new(cmd.QuoteId, cmd.VersionNo, cmd.SealDigest, cmd.Action, cmd.EffectId));
        Assert.Equal(("REJECTED", "BP_FROZEN"), (check.State, check.Reason));
        Assert.Equal("BP_FROZEN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => Consume(f.Quote.Owner, cmd))).Message);
        await h.Db.MasterBases.Where(x => x.BaseCd == "BPA").ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true));
        await HiddenQuote(() => Consume(f.Quote.Owner, cmd));
        Assert.Empty(await QuoteEffects(h.Db, cmd.UseKey));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Gates_estimate_withdrawn_and_engineering_withdrawn_leave_no_effects()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h);
        var q = f.Quote;
        var version = f.Seal.State.Version!;
        var target = Assert.Single(version.Usages).Version;
        var cmd = DirectCommand(f);
        await f.Estimate.Estimate.WithdrawAsync(target.EstimateId, target.VersionNo, Guid.NewGuid(),
            EstimateVersionRulesV2.Tag(target, 1), new(target, 1, "WITHDRAW", "停止新采用"));
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(q.Owner, cmd));
        await RealEngineering(h, q.Clock).SubmitAsync(new(Guid.NewGuid(), q.Technical.Finding, "撤回工程裁定", Withdraw: true));
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(q.Owner, cmd with { Action = "ACCEPT" }));
        Assert.Empty(await QuoteEffects(h.Db, cmd.UseKey));
        Assert.Equal(Digest(version), Digest((await q.Owner.ReadAsync(q.Root, 1)).State.Version));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Approval_new_sealed_number_uses_actual_predecessor_and_current_voter()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h);
        var q = f.Quote;
        var first = await Consume(q.Owner, DirectCommand(f));
        var draft = await q.Owner.ExecuteAsync(q.Command(f.Seal, "REVISE"));
        var selection = await q.Owner.SelectAsync(q.Root, draft.ETag, q.Body);
        var saved = await q.Owner.ExecuteAsync(q.Command(draft, "SAVE") with { Body = q.Body, Context = selection.Context });
        var next = await f.Approve(await q.Owner.ExecuteAsync(q.Command(saved, "SUBMIT") with { Engineering = q.Technical }));
        Assert.Equal(2, next.State.VersionNo);
        var second = f with { Seal = next };
        Assert.Equal(first.Command, (await q.Owner.RecoverPartnerAsync(first.Command.CommandKey)).Command);
        await Consume(q.Owner, DirectCommand(second));
        var accept = DirectCommand(second, "ACCEPT");
        await h.Db.Sys_Users.Where(u => u.Id == q.Reviewer).ExecuteUpdateAsync(s => s.SetProperty(u => u.Enable, false));
        await HiddenQuote(() => Consume(q.Owner, accept));
        Assert.Empty(await QuoteEffects(h.Db, accept.UseKey));
        Assert.Equal(2, await UseReceiptCount(h));
    }


    private sealed record DirectFx(QuoteFxBasisV1 Basis, LocalLedger Ledger, FxPublicationOwnerV1 Owner);

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Gates_real_quote_rate_is_read_exactly_and_suspension_blocks_new_use()
    {
        await using var h = await Seed();
        var board = await FxSetup(h, "qtn-bp", legal: DirectLegal);
        await using var host = board.Host;
        var root = await FxCreate(board, "SIM-A");
        await FxPublish(board, root);
        var store = new FxPublicationStoreV1(h.Db, board.Ledger);
        var rate = await store.Latest<FxVersion>(root, "RATE", null, default);
        Assert.NotNull(rate);
        var reference = new QuoteRefV1("FIN-FX-01", rate.Id, rate.Sequence,
            MainOwnerOperationJournalV1.Digest(BusinessPartnerWorkspaceV1.Canonical(rate)), "RATE_VERSION");
        var basis = new QuoteFxBasisV1(root, reference, rate.Content.Rate, "CNY", "USD", GlBusinessDay);
        var scope = new ManufacturingFinanceScopeV1(h.Db, ScopeEnvironment.ToString("D"));
        var context = await scope.IssueContextAsync(board.Ledger, h.User, default);
        var f = await DirectSeal(h, fx: new(basis, new(h, context), new(h.Db, null!, scope)));
        var first = await Consume(f.Quote.Owner, DirectCommand(f));
        Assert.Equal(basis, f.Seal.State.Version!.Content.Sources.Fx);
        await board.Maker.Write($"/rates/{root}/control", FxInput(await FxHead(board.Maker, root), new { action = "SUSPEND" }));
        var second = DirectCommand(f, "ACCEPT");
        Assert.Equal("QUOTE_RATE_CHANGED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => Consume(f.Quote.Owner, second))).Message);
        Assert.Empty(await QuoteEffects(h.Db, second.UseKey));
        Assert.Equal(Digest(first), Digest(await f.Quote.Owner.RecoverPartnerAsync(first.Command.CommandKey)));
        Assert.Equal(0L, await UseCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Gates_supplier_only_is_hidden_before_it_can_become_a_sealed_customer()
    {
        await using var h = await Seed();
        Guid supplier = default;
        await HiddenQuote(() => DirectSeal(h, async estimate =>
        {
            foreach (var field in new[] { "purchaseFractionDiv", "purchaseTaxFractionDiv", "supplyConsignDiv", "purchaseLotSplitDiv" })
            {
                var digest = Digest(field);
                await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO main_bp.option_values VALUES({h.Tenant},{DirectLegal},{field},'1','模拟采购选项',
                      {BusinessPartnerWorkspaceV1.DirectoryOwner},{field},'1',{digest},true)
                    """);
            }
            var partner = await CreateUsePartner(h, estimate.SourceFixture.Protection,
                ["Supplier", "AccountsPayable", "PaymentSchedule", "Payment"],
                ["SUPPLIER_AP", "AP_SCHEDULE", "SCHEDULE_PAYEE"], values: new()
                {
                    ["supplierPattern"] = "5", ["deliveryConfirmFlg"] = true, ["purchaseFractionDiv"] = "1",
                    ["purchaseTaxFractionDiv"] = "1", ["supplyConsignDiv"] = "1", ["purchaseLotSplitDiv"] = "1",
                    ["paymentScheduleDeptCd"] = "DEP", ["paymentClosingDay1"] = 99
                }, legal: DirectLegal);
            supplier = partner.Id;
            return await DirectIdentity(h, partner);
        }));
        Assert.NotEqual(Guid.Empty, supplier);
        Assert.False(await h.Db.BusinessPartners.Where(p => p.Id == supplier).Select(p => p.CustomerFlg).SingleAsync());
        Assert.Equal(0, await UseReceiptCount(h));
    }

    private static EngineeringQuoteOwnerV1 RealEngineering(Harness h, QuoteClock clock) =>
        new(h.Db, CandidateAuthority(h), ScopeFence(h), new("REAL"), Baselines(h, new()), Sets(h), clock);

    private sealed record DirectQuote(DemoQuote Quote, EstimateSheetPriceFixture Estimate, QuoteReceiptV1 Seal,
        Func<QuoteReceiptV1, Task<QuoteReceiptV1>> Approve);

    private enum DirectPath { Standard, Legacy, Intake, Deadline, Pending, Rejected, PendingRejected, Returned, Withdrawn, Decided, Revised, Copy }

    private static async Task<Guid> WithdrawDirect(Harness h, DemoQuote quote, QuoteReceiptV1 pending, Guid principal, bool returned)
    {
        var review = pending.State.Review!;
        var id = review.SubmissionId;
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_approval_withdraw_v2.registrations(environment_id,tenant_id,principal_id,owner,fact_owner,revision,enabled,can_query,can_relay,evidence_mode)
            VALUES({ScopeEnvironment},{h.Tenant},{principal},'Main.QTN','Main.QTN',{Guid.NewGuid()},true,true,true,'REAL');
            INSERT INTO cp6_approval_withdraw_v2.subject_grants(environment_id,tenant_id,principal_id,owner,submission_id,revision,enabled,can_query,can_relay)
            VALUES({ScopeEnvironment},{h.Tenant},{principal},'Main.QTN',{id},{Guid.NewGuid()},true,true,true)
            """);
        var workflow = new ApprovalWithdrawalOwnerV2(h.Db, ScopeFence(h),
            new IntakeAuthority(new(ScopeEnvironment, h.Tenant, principal, "SIM-QTN", "CP6.Services", "1", true, "REAL")),
            new(ToolApproval(h), quotes: quote.Approval));
        var context = await workflow.ContextAsync(id);
        Assert.Equal(returned ? "RETURNED" : "RUNNING", context.WorkflowState);
        Assert.True(context.CanRelayWithdraw);
        var result = await workflow.WithdrawAsync(id, "\"" + context.SubmissionRowVersion + "\"",
            ApprovalCanonicalV2.Bytes(review.Withdrawal!));
        Assert.Equal("WITHDRAWN", result.Ack.State);
        return result.Ack.DecisionId!.Value;
    }

    // 仅模拟商业目录、组织输入和部署登记。审批走绑定、入站、工作流、实际任务投票及原件应用。
    private async Task<DirectQuote> DirectSeal(Harness h, Func<EstimateSheetPriceFixture, Task<DirectCustomer>>? customer = null,
        DirectFx? fx = null, DirectPath path = DirectPath.Standard, CP6Context? restricted = null,
        QuoteIntake? intake = null, Func<DemoQuote, Task<QuoteReceiptV1>>? saveOffer = null,
        Func<DemoQuote, QuoteReceiptV1, Task<QuoteReceiptV1>>? sealOffer = null,
        EngineeringQuoteConditionV1[]? conditions = null, Action<DemoQuote>? afterSubmit = null,
        Func<QuoteBodyV1, QuoteSourcesV1, (QuoteBodyV1, QuoteSourcesV1)>? configure = null)
    {
        var (binding, flows, initial) = await PrepareBinding(h);
        var estimate = await PrepareEstimateSheetPrices(h, materialCount: 1);
        var selected = customer == null ? null : await customer(estimate);
        // 映射会推进法人修订，工程选版必须看到已经提交的关系。
        if (intake != null)
        {
            await EnablePartnerUse(h.Db, h.Tenant, DirectLegal);
            await intake.Prepare(h, estimate);
        }
        var policy = await QuoteWithEstimatePolicy(h, realWithRegisteredScope: true, allowsNoEstimate: customer != null,
            overnight: afterSubmit != null);
        if (intake == null) await EnablePartnerUse(h.Db, h.Tenant, DirectLegal);
        var q = await FormalService(h, estimate, policy, real: true, direct: selected, fx: fx, path: path, intake: intake,
            conditions: conditions, overnight: afterSubmit != null, configure: configure);
        if (saveOffer != null || sealOffer != null)
            foreach (var action in new[] { "version.seal", "create", "copy" })
                await EngineeringAction(h, FormalQuoteOwnerV1.Resource, action);
        foreach (var action in new[] { "issue", "customer.decide", "command.read", "price.read", "source.read", "costbasis.read" })
            await EngineeringAction(h, FormalQuoteOwnerV1.Resource, action);
        h.Db.Sys_Roles.Add(new() { RoleId = 73, RoleName = "独立报价审批" });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        await h.Db.Sys_Users.Where(x => x.Id == q.Reviewer).ExecuteUpdateAsync(set => set.SetProperty(x => x.RoleId, 73));
        await TaskPermission(h, q.Reviewer);
        await EngineeringAction(h, "oa-inbox", "query");
        var draft = await flows.CreateNextDraftAsync("binding-flow",
            NextDraftCommand((await flows.ReadHeadAsync("binding-flow")).Version, initial, "direct-next"));
        var edit = await flows.SaveAsync("binding-flow", AuthoringCommand("direct-flow", draft.ResourceVersion, "报价审批", StartSchema));
        var published = await flows.PublishAsync("binding-flow",
            PublicationCommand(await Preview(flows, "binding-flow", edit), "direct-publish"));
        var at = BindingTime();
        var submitter = Guid.NewGuid();
        var profile = ApprovalBusinessProfileV2.For("Main.QTN");
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_approval_binding_v2.registrations(tenant_id,environment_id,biz_type,subject_kind,owner,revision,
                snapshot_schema,snapshot_fields,enabled,service_principal,audience,fixed_route,evidence_mode)
            VALUES ({h.Tenant},{ScopeEnvironment},{profile.BizType},{profile.SubjectKind},{profile.Owner},{Guid.NewGuid()},
                'erp.qtn.review/1.0','[]',true,{submitter},'CP6.Services',{profile.DecisionRoute},'REAL')
            """);
        await binding.SaveAsync(null, null, BindingBytes(BindingInput(published.Result!.Publication!.VersionId, at) with
            { BizType = profile.BizType, SubjectKind = profile.SubjectKind, DetailRoute = "/erp/quotations" }));
        var fence = ScopeFence(h);
        var tool = ToolApproval(h);
        var approvalIntake = new ApprovalIntakeOwnerV2(h.Db, fence,
            new IntakeAuthority(new(ScopeEnvironment, h.Tenant, submitter, "SIM-QTN", "CP6.Services", "1", true, "REAL")),
            tool, flows, new(tool, quotes: q.Approval)) { ReceiveClock = () => at.AddSeconds(1) };
        var reviewer = DecisionActor(h, q.Reviewer);
        var auth = new OperationsOwnerV1(h.Db, new OperationsHttp { HttpContext = reviewer.Http },
            _ => Task.FromResult(reviewer.User), q.Catalog.Capture);
        var participant = new QuoteApprovalParticipantV1(h.Db, fence, auth, q.Protection, new("REAL"),
            new QuoteDecisionSourceV1(new(h.Db, fence)), q.Host);
        var decisions = new ApprovalTaskDecisionOwnerV2(h.Db, fence, TaskAuthority(reviewer), tool, new(tool, quotes: participant));

        var first = true;
        async Task<QuoteReceiptV1> Approve(QuoteReceiptV1 review)
        {
            var step = first ? path : DirectPath.Standard;
            first = false;
            var submission = review.State.Review!.Submission!;
            var accepted = await approvalIntake.SubmitAsync(ApprovalCanonicalV2.Bytes(submission));
            Assert.Equal(submission.SubmissionId, accepted.Ack.SubmissionId);
            Assert.Equal("RUNNING", (await Starter(h).RunAsync(h.Tenant)).State);
            Guid decisionId;
            if (step is DirectPath.Returned or DirectPath.Withdrawn)
            {
                if (step == DirectPath.Returned)
                {
                    await ReturnApprovalToStarter(h, decisions, q.Reviewer);
                    Assert.Equal("REVIEW", (await q.Owner.ReadAsync(q.Root)).State.Phase);
                    Assert.Equal("QUOTE_NOT_EDITABLE", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                        () => q.Owner.SelectAsync(q.Root, review.ETag, q.Body))).Message);
                }
                review = await q.Owner.ExecuteAsync(q.Command(review, "WITHDRAW"));
                decisionId = await WithdrawDirect(h, q, review, submitter, step == DirectPath.Returned);
            }
            else
            {
                var task = await h.Db.Wf_FlowTasks.AsNoTracking().SingleAsync(x => x.AssigneeId == q.Reviewer && x.Status == 0);
                var view = await decisions.ContextAsync(task.Id);
                var vote = step is DirectPath.Rejected or DirectPath.PendingRejected ? "reject" : "approve";
                var decision = await decisions.DecideAsync(task.Id, new(Guid.NewGuid(), vote, "独立审批",
                    view.TaskRowVersion, view.InstanceRowVersion), null, "\"" + view.TaskRowVersion + "\"");
                decisionId = decision.Result.DecisionId!.Value;
                if (step is DirectPath.Pending or DirectPath.PendingRejected)
                {
                    review = await q.Owner.ExecuteAsync(q.Command(review, "WITHDRAW"));
                    Assert.Equal("WITHDRAW_PENDING", review.State.Phase);
                }
            }
            var decided = await q.Owner.ExecuteAsync(q.Command(review, "RECEIVE") with
                { SubmissionId = submission.SubmissionId, DecisionId = decisionId });
            if (step == DirectPath.Decided)
                return await Resubmit(await q.Owner.ExecuteAsync(q.Command(decided, "REVISE")));
            var applied = await q.Apply(decided);
            Assert.NotNull(applied.State.Review!.Application);
            if (step is DirectPath.Returned or DirectPath.Withdrawn or DirectPath.Rejected or DirectPath.PendingRejected)
            {
                Assert.Equal(step is DirectPath.Returned or DirectPath.Withdrawn ? "WITHDRAWN" : "REJECTED", applied.State.Phase);
                Assert.Null(applied.State.Version);
                Assert.Equal("QUOTE_PHASE_CONFLICT", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                    () => q.Owner.ExecuteAsync(q.Command(applied, "SEAL")))).Message);
                return await Resubmit(applied);
            }
            if (step == DirectPath.Revised)
                return await Resubmit(await q.Owner.ExecuteAsync(q.Command(applied, "REVISE")));
            if (restricted != null)
                q = q with { Owner = DirectOwner(h with { Db = restricted }, new(q, estimate, applied, Approve)) };
            return sealOffer != null ? await sealOffer(q, applied) : await q.Owner.ExecuteAsync(q.Command(applied, "SEAL"));
        }

        async Task<QuoteReceiptV1> Resubmit(QuoteReceiptV1 editable)
        {
            var selection = await q.Owner.SelectAsync(q.Root, editable.ETag, q.Body);
            var saved = await q.Owner.ExecuteAsync(q.Command(editable, "SAVE") with { Body = q.Body, Context = selection.Context });
            return await Approve(await q.Owner.ExecuteAsync(q.Command(saved, "SUBMIT") with { Engineering = q.Technical }));
        }

        var submitted = saveOffer == null ? await q.Submit() :
            await q.Owner.ExecuteAsync(q.Command(await saveOffer(q), "SUBMIT") with { Engineering = q.Technical });
        afterSubmit?.Invoke(q);
        var seal = await Approve(submitted);
        if (path == DirectPath.Copy)
        {
            var copy = await q.Owner.ExecuteAsync(new(Guid.NewGuid(), Guid.NewGuid(), "COPY", seal.ETag,
                "原版重新报价", CopyFrom: q.Root, CopyVersion: 1));
            var id = copy.State.Body.Lines.Single().LineId;
            var body = q.Body with { OfferKey = copy.State.Body.OfferKey, EngineeringLineId = id,
                Lines = [q.Body.Lines.Single() with { LineId = id }] };
            var sources = q.Host.Sources with { Lines = [q.Host.Sources.Lines.Single() with { LineId = id }] };
            var host = new DemoQuoteHost(h.Tenant, h.User, q.Reviewer, ScopeEnvironment, copy.State.QuoteId, body, sources, "REAL");
            var approval = new QuoteApprovalParticipantV1(h.Db, fence, q.Authority, q.Protection, new("REAL"),
                new QuoteDecisionSourceV1(new(h.Db, fence)), host);
            var owner = new FormalQuoteOwnerV1(h.Db, q.Authority, fence, new("REAL"), policy.Owner, approval,
                q.Protection, q.Clock, host, estimate.Estimate, partners: UseWorkspace(h, h.Db, q.Protection, ScopeEnvironment.ToString("D")));
            var selection = await owner.SelectAsync(copy.State.QuoteId, copy.ETag, body);
            var proof = await policy.Owner.SubmitAsync(new(Guid.NewGuid(), null, "复制报价工程复核",
                Finding: policy.Command.Finding! with { Subject = selection.Subject }));
            q = q with { Owner = owner, Host = host, Created = copy, Body = body, Approval = approval,
                Technical = new(policy.Query.Policy, proof.Reference) };
            seal = await Resubmit(copy);
        }
        return new(q, estimate, seal, Approve);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Core_committed_seal_combines_customer_engineering_approval_and_estimate()
    {
        await using var h = await Seed();
        var direct = await DirectSeal(h);
        var receipt = await direct.Quote.Owner.ReadAsync(direct.Quote.Root, 1);
        Assert.Equal(direct.Seal.ETag, receipt.ETag);
        Assert.Equal("REAL", receipt.State.EvidenceMode);
        Assert.Equal("SEALED", receipt.State.Phase);
        Assert.Equal(direct.Estimate.Versions[0].Customer.Id, receipt.State.Body.Customer!.Id);
        Assert.Equal(receipt.State.Version!.Digest, Assert.Single(receipt.State.Version.Usages).Consumer.Digest);
        Assert.NotNull(receipt.State.Review!.Application);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Approval_Pending_withdrawal_after_OA_approval_before_RECEIVE()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h, path: DirectPath.Pending);
        Assert.Equal("SEALED", f.Seal.State.Phase);
        Assert.Equal("APPROVED", f.Seal.State.Review!.Decision);
        Assert.NotNull(f.Seal.State.Review.Withdrawal);
        Assert.Equal("APPLIED", f.Seal.State.Review.Application!.Application);
        var q = f.Quote;
        Assert.Equal(f.Seal.ETag, (await q.Owner.ReadAsync(q.Root, 1)).ETag);
        var actions = await h.Db.Database.SqlQuery<string>($"""
            SELECT audit_json->>'action' AS "Value" FROM cp6_main_owner_v1.operations
            WHERE tenant_id={h.Tenant} AND owner={FormalQuoteStoreV1.Journal} AND object_ids[1]={q.Root}
            ORDER BY (audit_json->>'revision')::bigint
            """).ToArrayAsync();
        Assert.Equal(new[] { "CREATE", "SAVE", "SUBMIT", "WITHDRAW", "RECEIVE", "APPLY", "SEAL" }, actions);
        var errors = new List<string>();
        foreach (var action in new[] { "ISSUE", "ACCEPT" })
        {
            var cmd = DirectCommand(f, action);
            try
            {
                var accepted = await Consume(q.Owner, cmd);
                Assert.Equal(cmd, accepted.Command);
                Assert.Equal(2, (await QuoteEffects(h.Db, cmd.UseKey)).Length);
                Assert.Equal(Digest(accepted), Digest(await q.Owner.RecoverPartnerAsync(cmd.CommandKey)));
            }
            catch (OrderPriceCorrectionException e)
            {
                errors.Add($"{action} {e.Status} {e.Message}");
                Assert.Empty(await QuoteEffects(h.Db, cmd.UseKey));
            }
        }
        Assert.Empty(errors);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Gates_Legacy_no_origin_unchanged_bytes_revision_and_no_backfill()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h, path: DirectPath.Legacy);
        var q = f.Quote;
        var store = new FormalQuoteStoreV1(h.Db, ScopeEnvironment, "REAL", q.Protection);
        var op = q.Created.OperationId;
        var creation = (await store.Operation(op, default))!;
        Assert.Null(creation.Origin);
        var old = MainOwnerOperationJournalV1.Encode(new {creation.Actor, creation.Command, creation.Receipt, creation.Authority, creation.At });
        var compatible = MainOwnerOperationJournalV1.Encode(creation);
        Assert.True(old.AsSpan().SequenceEqual(compatible));
        Assert.Equal(MainOwnerOperationJournalV1.Digest(old), MainOwnerOperationJournalV1.Digest(compatible));
        async Task<byte[]> Bytes() => await h.Db.Database.SqlQuery<byte[]>($"""
            SELECT result_bytes AS "Value" FROM cp6_main_owner_v1.operations
            WHERE tenant_id={h.Tenant} AND owner={FormalQuoteStoreV1.Journal} AND operation_id={op}
            """).SingleAsync();
        var before = await Bytes();
        Assert.Equal(q.Created.ETag, (await q.Owner.RecoverAsync(op)).ETag);
        async Task Deny(DirectQuote input)
        {
            var cmd = DirectCommand(input);
            var err = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(q.Owner, cmd));
            var check = await q.Owner.CheckPartnerAsync(cmd, new(cmd.QuoteId, cmd.VersionNo, cmd.SealDigest, cmd.Action, cmd.EffectId));
            Assert.Equal((503, "QUOTE_SOURCE_UNAVAILABLE", "UNKNOWN", err.Message), (err.Status, err.Message, check.State, check.Reason));
            Assert.Empty(await QuoteEffects(h.Db, cmd.UseKey));
        }
        await Deny(f);
        var draft = await q.Owner.ExecuteAsync(q.Command(f.Seal, "REVISE"));
        var selection = await q.Owner.SelectAsync(q.Root, draft.ETag, q.Body);
        var saved = await q.Owner.ExecuteAsync(q.Command(draft, "SAVE") with { Body = q.Body, Context = selection.Context });
        var next = await f.Approve(await q.Owner.ExecuteAsync(q.Command(saved, "SUBMIT") with { Engineering = q.Technical }));
        Assert.Equal(2, next.State.VersionNo);
        Assert.Equal(f.Seal.ETag, (await q.Owner.ReadAsync(q.Root, 1)).ETag);
        await Deny(f with { Seal = next });
        var after = await Bytes();
        Assert.True(before.AsSpan().SequenceEqual(after));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Gates_Engineering_only_withdrawal_keeps_issued_fact_and_rejects_acceptance()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h);
        var q = f.Quote;
        var issued = await Consume(q.Owner, DirectCommand(f));
        await RealEngineering(h, q.Clock).SubmitAsync(new(Guid.NewGuid(), q.Technical.Finding, "工程单独撤回", Withdraw: true));
        var cmd = DirectCommand(f, "ACCEPT");
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(q.Owner, cmd));
        output.WriteLine($"工程单独撤回 {error.Status} {error.Message}");
        Assert.Empty(await QuoteEffects(h.Db, cmd.UseKey));
        Assert.Equal(Digest(issued), Digest(await q.Owner.RecoverPartnerAsync(issued.Command.CommandKey)));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Gates_Estimate_after_issue_recover_on_second_connection_and_hide_after_cost_revocation()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h);
        var issued = await Consume(f.Quote.Owner, DirectCommand(f));
        var v = Assert.Single(f.Seal.State.Version!.Usages).Version;
        await f.Estimate.Estimate.WithdrawAsync(v.EstimateId, v.VersionNo, Guid.NewGuid(),
            EstimateVersionRulesV2.Tag(v, 1), new(v, 1, "WITHDRAW", "停止新采用"));
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var reader = DirectOwner(h with { Db = other }, f);
        Assert.Equal(Digest(issued), Digest(await reader.RecoverPartnerAsync(issued.Command.CommandKey)));
        var accept = DirectCommand(f, "ACCEPT");
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(reader, accept));
        Assert.Empty(await QuoteEffects(h.Db, accept.UseKey));
        var menu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == FormalQuoteOwnerV1.Resource);
        Assert.True(await h.Db.Sys_RoleActions.Where(a => a.MenuId==menu.MenuId && a.ActionCode=="costbasis.read").ExecuteDeleteAsync() > 0);
        async Task<byte[]> FailureBody(Guid key)
        {
            var ex = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reader.RecoverPartnerAsync(key));
            Assert.Equal((404, "OBJECT_FORBIDDEN"), (ex.Status, ex.Message));
            return JsonSerializer.SerializeToUtf8Bytes(new { ex.Status, ex.Message });
        }
        Assert.Equal(await FailureBody(Guid.NewGuid()), await FailureBody(issued.Command.CommandKey));
        await HiddenQuote(() => reader.CheckPartnerAsync(issued.Command with { EffectId = Guid.NewGuid()}, null));
        Assert.Equal(2, (await QuoteEffects(other, issued.Command.UseKey)).Length);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Gates_Different_purposes_may_not_share_effect_or_use()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h);
        var first = await Consume(f.Quote.Owner, DirectCommand(f));
        foreach (var next in new[] { DirectCommand(f, "ACCEPT") with { EffectId = first.Command.EffectId },
                                     DirectCommand(f,"ACCEPT") with { UseKey = first.Command.UseKey } })
        {
            var e = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(f.Quote.Owner, next));
            Assert.Equal("USE_IDEMPOTENCY_CONFLICT", e.Message);
            await HiddenQuote(() => f.Quote.Owner.RecoverPartnerAsync(next.CommandKey));
        }
        Assert.Equal(1, await UseReceiptCount(h));
        var ok = DirectCommand(f, "ACCEPT");
        Assert.Equal(ok, (await Consume(f.Quote.Owner, ok)).Command);
    }

    private sealed class SlowQuoteClock : TimeProvider
    {
        // 模拟应用机与数据库相差三秒，时间持续流逝，来源和报价均不改变。
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddSeconds(-3);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Race_Final_root_wait_crosses_database_deadline()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h, path: DirectPath.Deadline);
        var q = f.Quote;
        var due = q.Host.Origin!.ValidUntil;
        var cmd = DirectCommand(f);
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await other.Database.OpenConnectionAsync();
        await h.Db.Database.OpenConnectionAsync();
        async Task<DateTimeOffset> DbTime() => await observer.Database.SqlQueryRaw<DateTimeOffset>(
            "SELECT clock_timestamp() AS \"Value\"").SingleAsync();
        var appClock = new SlowQuoteClock();
        var owner = new FormalQuoteOwnerV1(h.Db, q.Authority, ScopeFence(h), new("REAL"), RealEngineering(h, q.Clock),
            q.Approval, q.Protection, appClock, q.Host, f.Estimate.Estimate,
            partners:UseWorkspace(h, h.Db, q.Protection, ScopeEnvironment.ToString("D")));
        var delay = due - (await DbTime()) - TimeSpan.FromSeconds(4);
        if (delay > TimeSpan.Zero) await Task.Delay(delay);
        await using var blocked = await other.Database.BeginTransactionAsync();
        var root = new FormalQuoteStoreV1(other, ScopeEnvironment, "REAL", q.Protection);
        await root.Hold("root", q.Root, default);
        var start = await DbTime();
        Assert.True(start < due);
        var pending = Consume(owner, cmd);
        var beforeRelease = start;
        try
        {
            await WaitForQuoteWriter(observer, ((NpgsqlConnection)other.Database.GetDbConnection()).ProcessID,
                ((NpgsqlConnection)h.Db.Database.GetDbConnection()).ProcessID, "advisory");
            Assert.True(await DbTime() < due);
            Assert.Empty(await QuoteEffects(observer, cmd.UseKey));
            while (await DbTime() <= due) await Task.Delay(30);
            beforeRelease = await DbTime();
        }
        finally { await blocked.RollbackAsync(); }
        var error = await Record.ExceptionAsync(async () => {await pending;});
        var effects = await QuoteEffects(observer, cmd.UseKey);
        output.WriteLine($"开始 {start:o}，来源截止 {due:o}，释放前数据库 {beforeRelease:o}，应用 {appClock.GetUtcNow():o}，双方行数 {effects.Length}，错误 {error?.Message??"无"}");
        Assert.True(beforeRelease >= due);
        Assert.Empty(effects);
        Assert.Equal("QUOTE_SOURCE_UNAVAILABLE", Assert.IsType<OrderPriceCorrectionException>(error).Message);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Gates_Bank_reference_past_fact_and_context_expired()
    {
        await using var h = await Seed();
        var (f, _, ledger) = await BankQuote(h);
        var q = f.Quote;
        var sent = await Consume(q.Owner, DirectCommand(f));
        var cmd = DirectCommand(f, "ACCEPT");
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var count = await other.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_fin_mfg_v1.contexts SET expires_at=clock_timestamp()-interval '1 second'
            WHERE tenant_id={h.Tenant} AND ledger_id={ledger} AND subject_id={h.User}
            """);
        Assert.True(count > 0);
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(q.Owner, cmd));
        output.WriteLine($"账套上下文过期后 {error.Status} {error.Message}");
        Assert.Empty(await QuoteEffects(other, cmd.UseKey));
        Assert.Equal(2, (await QuoteEffects(other, sent.Command.UseKey)).Length);
        await HiddenQuote(() => q.Owner.RecoverPartnerAsync(sent.Command.CommandKey));
        await HiddenQuote(() => q.Owner.RecoverPartnerAsync(Guid.NewGuid()));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Gates_Copy_reselect_resubmit_and_trace_without_origin()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h, path: DirectPath.Copy);
        var store = new FormalQuoteStoreV1(h.Db, ScopeEnvironment, "REAL", f.Quote.Protection);
        var seal = (await store.Version(f.Quote.Root, 1, default))!;
        var chain = await store.Trace(seal, default);
        Assert.Equal("COPY", chain.Creation.Command.Action);
        Assert.Equal("SAVE", chain.Draft.Command.Action);
        Assert.NotNull(chain.Creation.Receipt.State.CopiedFrom);
        Assert.Null(chain.Creation.Origin);
        foreach (var action in new[] { "ISSUE", "ACCEPT" })
        {
            var cmd = DirectCommand(f, action);
            var err = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(f.Quote.Owner, cmd));
            Assert.Equal("QUOTE_SOURCE_UNAVAILABLE", err.Message);
            Assert.Empty(await QuoteEffects(h.Db, cmd.UseKey));
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Gates_fx_sealed_business_day_equals_end_exclusive()
    {
        await using var h = await Seed();
        var board = await FxSetup(h, "qtn-bp", legal: DirectLegal);
        await using var host = board.Host;
        var identity = FxIdentity("SIM-A");
        var obs = await board.Maker.Write("/rate-creation-contexts", new { seriesIdentity = identity, policyId = board.Policy });
        var draft = JsonSerializer.SerializeToNode(FxContent(GlBusinessDay, true))!.AsObject();
        draft["toExclusive"] = GlBusinessDay.AddDays(1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var command = FxInput(obs, new { seriesIdentity = identity, draft });
        var root = (await board.Maker.Write("/rates/drafts", command)).GetProperty("seriesId").GetGuid();
        await FxPublish(board, root);
        var store = new FxPublicationStoreV1(h.Db, board.Ledger);
        var rate = await store.Latest<FxVersion>(root, "RATE", null, default);
        Assert.NotNull(rate);
        Assert.Equal(GlBusinessDay.AddDays(1), rate.Content.ToExclusive);
        var reference = new QuoteRefV1("FIN-FX-01", rate.Id, rate.Sequence,
            MainOwnerOperationJournalV1.Digest(BusinessPartnerWorkspaceV1.Canonical(rate)), "RATE_VERSION");
        var basis = new QuoteFxBasisV1(root, reference, rate.Content.Rate, "CNY", "USD", GlBusinessDay.AddDays(1));
        var scope = new ManufacturingFinanceScopeV1(h.Db, ScopeEnvironment.ToString("D"));
        var context = await scope.IssueContextAsync(board.Ledger, h.User, default);
        var f = await DirectSeal(h, fx: new(basis, new(h, context), new(h.Db, null!, scope)));
        Assert.Equal(basis, f.Seal.State.Version!.Content.Sources.Fx);
        foreach (var action in new[] { "ISSUE", "ACCEPT" })
        {
            var cmd = DirectCommand(f, action);
            var err = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(f.Quote.Owner, cmd));
            Assert.Equal((412, "QUOTE_RATE_CHANGED"), (err.Status, err.Message));
            Assert.Empty(await QuoteEffects(h.Db, cmd.UseKey));
        }
        Assert.Equal(0L, await UseCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Gates_consistent_intake_origin_already_present_at_creation()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h, path: DirectPath.Intake);
        var q = f.Quote;
        var store = new FormalQuoteStoreV1(h.Db, ScopeEnvironment, "REAL", q.Protection);
        var creation = await store.Operation(q.Created.OperationId, default);
        Assert.Equal(q.Host.Origin, creation!.Origin);
        Assert.NotNull(creation.Origin!.IntakeId);
        foreach (var action in new[] { "ISSUE", "ACCEPT" })
        {
            var cmd = DirectCommand(f, action);
            var e = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(q.Owner, cmd));
            Assert.Equal((503, "QUOTE_SOURCE_UNAVAILABLE"), (e.Status, e.Message));
            Assert.Empty(await QuoteEffects(h.Db, cmd.UseKey));
        }
    }
}
