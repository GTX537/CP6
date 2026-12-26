using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.MaterialValuesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    // 只替换专业来源的当前头，原版本仍可读，避免用撤权代替策略变更。
    private sealed class ReplacedOutputPolicy : IOutputInspectionSourceV1
    {
        private readonly OutputPolicyFixture original = new();
        private readonly OutputPolicyFixture successor = new();
        internal bool Replaced;

        public Task<OutputInspectionProofV1?> HoldAsync(CP6Context db, Guid actor, OutputInspectionBindingV1 binding, CancellationToken ct)
            => (Replaced ? successor : original).HoldAsync(db, actor, binding, ct);

        public async Task<bool> CanReadAsync(CP6Context db, Guid actor, OutputInspectionProofV1 proof, CancellationToken ct)
            => await original.CanReadAsync(db, actor, proof, ct) || await successor.CanReadAsync(db, actor, proof, ct);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0905_replaced_policy_preserves_output_and_blocks_new_grant()
    {
        await using var h = await SeedPolicy(new ReleasePlans());
        var f = await PrepareExecution(h);
        f.Source.Mapping = SiteMapping();
        var policy = new ReplacedOutputPolicy();
        var output = new FinalOutputOwnerV1(h.Db, f.Owner, [policy]);
        var command = await PrepareOutput(h, f, output);
        var original = await output.DeclareAsync(command);
        Assert.NotNull(original.Output.Quality.Policy);
        policy.Replaced = true;
        var request = await RequestOutput(await OutputInbound(h), original.Output, "0", "40");
        Assert.Equal("QUALITY_POLICY_UNKNOWN", await Denied(() => output.GrantAsync(request), 409));
        Assert.Equal(Bytes(original), Bytes(await output.DeclareAsync(command)));
        Assert.Equal(Bytes(original), Bytes(await output.OriginalAsync(f.Root, command.OperationId)));
        Assert.Equal(1, await OutputCount(h));
    }

    [CurrentPermissionPostgresFact]
    public Task Wp0905_output_policy_without_permit() => UnprovenOutput(b => b with
        { DispatchId = null, UseAuthorization = null });

    [CurrentPermissionPostgresFact]
    public Task Wp0905_output_policy_other_dispatch() => UnprovenOutput(b => b with
        { DispatchId = Guid.NewGuid() });

    [CurrentPermissionPostgresFact]
    public Task Wp0905_output_policy_restricted_domain() => UnprovenOutput(b => b with
        { Scope = b.Scope with { Domains = [new(b.Scope.Site, [new("0", "100")])] } });

    [CurrentPermissionPostgresFact]
    public Task Wp0905_output_policy_partial_range() => UnprovenOutput(b => b with
    {
        Scope = b.Scope with
        {
            Domains = [new(new(IpqcParticipantV1.Issuer, Guid.NewGuid(), "1", MaterialValuesV1.Digest("模拟域")),
                [new("0", "40")])]
        }
    });

    [CurrentPermissionPostgresFact]
    public Task Wp0905_output_policy_multiple_unrelated_releases() => UnprovenOutput(
        b => b with { DispatchId = Guid.NewGuid() },
        b => b with { UseAuthorization = b.UseAuthorization! with { Id = Guid.NewGuid() } });

    [CurrentPermissionPostgresFact]
    public Task Wp0905_output_policy_ambiguous_release() => UnprovenOutput(b => b, b => b);

    [CurrentPermissionPostgresFact]
    public Task Wp0905_output_policy_time_cannot_disambiguate_release() => UnprovenOutput(
        b => b with { Scope = b.Scope with { From = b.Scope.Until.AddMinutes(-1) } }, b => b);

    // 同范围的两份技术不适用依据走真实审批。验历史读门时只传签发时保存的字段。
    [CurrentPermissionPostgresFact]
    public async Task Wp0905_output_policy_multiple_bindings_readable_after_suspension()
    {
        await using var h = await SeedPolicy(new ReleasePlans());
        var (f, fixture, _, active) = await RevisionPolicy(h, "FQC");
        f.Source.Mapping = SiteMapping();
        await OutputActions(h);
        var end = (await OutputEnds(f))[1];
        var first = Assert.Single(fixture.Plan.Bindings);
        var na = await PublishedQualitySource(h, "MASTER", "QAP-REQ-TECHNICAL-NA-1", fixture.Source);
        var other = first with { TechnicalNa = na, TechnicalNaControl = NaControl(na, 1, true) };
        var input = fixture.Plan with { Bindings = [first, other] };
        var plan = await PolicyStep(fixture.Author,
            await PolicyApproved(fixture, "PLAN", input, verifyCreateReplay: false), "FREEZE");
        var policy = await PolicyStep(fixture.Author, await PolicyApproved(fixture, "POLICY",
            input with { ProfessionalTerms = null, Characteristics = null, Plan = plan.Reference }, active, false), "ACTIVATE");
        var s = first.Scope;
        var e = end.Event.Evidence;
        var output = Assert.Single(end.Event.Receipt.Outputs);
        var binding = new OutputInspectionBindingV1(h.Tenant, ScopeEnvironment, "DEMO", h.User, f.Root, e.Generation,
            e.IdentityDomain, e.StableOccurrenceId, output.OutputId, output.Basis, s.Product, s.Site,
            first.Baseline!, s.Configuration!, s.Purpose, s.Stage, s.PopulationUnit, new("0", "100"), MaterialValuesV1.Digest(e));
        var proof = new OutputInspectionProofV1(binding, QualityPolicyOwnerV1.IpqcReference("QA-POL", policy.Reference),
            QualityPolicyOwnerV1.IpqcReference("QA-PLAN", plan.Reference), "REQUIRED", "DISCRETE");
        var authority = ExecutionAuthority(h);
        var reader = new IpqcOutputPolicyV1(h.Db, authority, ScopeFence(h), new("DEMO"), fixture.Author);
        Task<bool> Read(OutputInspectionProofV1 value) => authority.ExecuteAsync(OperationsOwnerV1.Quality, "query", true,
            (_, ct) => reader.CanReadAsync(h.Db, h.User, value, ct));
        var bytes = Bytes(policy.Original);
        Assert.True(await Read(proof));
        Assert.Equal("SUSPENDED", (await PolicyStep(fixture.Author, policy, "SUSPEND")).Original.State);
        Assert.True(await Read(proof));
        var saved = await fixture.Author.ReadAsync(policy.Reference.Id, policy.Reference.Version, policy.Reference.Revision, default);
        Assert.Equal(bytes, Bytes(saved.Original));
        await Denied(() => Read(proof with { Binding = binding with { Purpose = "TRIAL" } }), 404);
    }

    // 模拟下达与目录候选，不模拟声明、策略筛选、解析或收货。候选本应在查专业原件之前排除。
    private async Task UnprovenOutput(params Func<QualityTechnicalBindingV1, QualityTechnicalBindingV1>[] changes)
    {
        await using var h = await SeedPolicy(new ReleasePlans());
        var (f, fixture, plan, active) = await RevisionPolicy(h, "FQC");
        f.Source.Mapping = SiteMapping();
        await OutputActions(h);
        await EngineeringAction(h, OperationsOwnerV1.Quality, "ipqc.resolve");
        var end = (await OutputEnds(f))[1];
        var execution = end.Event.Receipt.OperationId;
        var source = await f.Owner.RunWorkOrder(false, (a, ct) => f.Owner.OutputSource(a, f.Root, execution, ct), default);
        var snapshot = source.Snapshot;
        var technical = source.Technical!;
        var template = (await fixture.Author.ReadAsync(active.Id, active.Version, null, default)).Original;
        var binding = Assert.Single(template.Input.Bindings);
        var scope = binding.Scope with
        {
            Stage = "TRIAL_INSPECTION", SourceKind = "TRIAL_OUTPUT", Purpose = snapshot.Source.Purpose,
            Product = technical.ProductRef!, Site = snapshot.Source.Site, PopulationUnit = technical.UnitRef!,
            Configuration = snapshot.Configuration, From = FactTime("08:00:00").Instant()
        };
        var permit = snapshot.Reservation.Authorization;
        var exact = new QualityTechnicalBindingV1(scope, binding.Specification, binding.SpecificationControl,
            snapshot.Source.Baseline, null, snapshot.Source.DispatchId, permit);
        Assert.True(QualityPolicyOwnerV1.MatchesIpqcRelease(exact, snapshot));
        Assert.False(QualityPolicyOwnerV1.MatchesIpqcRelease(exact with
            { UseAuthorization = permit with { Id = Guid.NewGuid() } }, snapshot));
        var input = template.Input with { Bindings = changes.Select(change => change(exact)).ToArray(), Plan = plan };
        QualityPolicyRules.Input("POLICY", input);
        var head = template with { Id = Guid.NewGuid(), OperationId = Guid.NewGuid(), Input = input };
        var authority = ExecutionAuthority(h);
        await authority.ExecuteAsync(OperationsOwnerV1.Quality, "query", true, async (_, ct) =>
        {
            const string simulated = "WP09-05.SimulatedPolicy";
            await new MainOwnerOperationJournalV1(h.Db).Store(simulated, simulated, head.OperationId, h.User,
                Bytes(input), head, [head.Id], new { simulation = true }, ct);
            return await new QualityPolicyStoreV1(h.Db, ScopeEnvironment, "DEMO").Append(head, simulated, ct);
        });

        var fence = ScopeFence(h);
        var service = new FinalOutputOwnerV1(h.Db, f.Owner,
            [new IpqcOutputPolicyV1(h.Db, authority, fence, new("DEMO"), fixture.Author)]);
        var command = ConfirmOutput(await service.PrepareAsync(new(Guid.NewGuid(), f.Root, execution)));
        var declared = await service.DeclareAsync(command);
        var output = declared.Output;
        Assert.Null(output.Quality.Policy);
        Assert.Equal(Bytes(declared), Bytes(await service.OriginalAsync(f.Root, command.OperationId)));
        var ipqc = new IpqcOwnerV1(h.Db, authority, fence, new("DEMO"), f.Owner, fixture.Author, new(h.Db));
        Assert.Equal("QUALITY_POLICY_UNKNOWN", await Denied(() => ipqc.ResolveAsync(
            new(Guid.NewGuid(), new(f.Root, "OUTPUT", output.Id, "1"))), 409));
        var request = await RequestOutput(await OutputInbound(h), output, "0", "40");
        Assert.Equal("QUALITY_POLICY_UNKNOWN", await Denied(() => service.GrantAsync(request), 409));
        Assert.True(await h.Db.Database.SqlQueryRaw<bool>("""
            SELECT NOT EXISTS (SELECT FROM cp6_mes_output_v1.grants)
               AND NOT EXISTS (SELECT FROM cp6_ipqc_v1.sources)
               AND NOT EXISTS (SELECT FROM cp6_ipqc_v1.commands)
               AND NOT EXISTS (SELECT FROM cp6_ipqc_v1.tasks)
               AND NOT EXISTS (SELECT FROM cp6_ipqc_v1.slots) AS "Value"
            """).SingleAsync());
    }
}
