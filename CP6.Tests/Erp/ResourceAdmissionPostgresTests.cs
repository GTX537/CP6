using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Wp0801_postgres_claim_uses_exact_route_and_complete_machine_center_pair_in_owner_transaction()
    {
        await using var h = await Seed();
        var parent = await RoutingParent(h);
        var (capabilities, declaration, outputUnit) = await CapabilitySetup(h);
        var timeUnit = await MakeUnit(Units(h), BaseUnit("SECOND", "TIME", 8));
        var time = new UomTimeBasisOwnerV1(h.Db, RoutingAuthority(h));
        await time.SaveAsync(new(Guid.NewGuid(), "absent", new(timeUnit.Reference, "SECOND", true, "模拟测试时间基准")));
        var timeBasis = await time.ReadAsync(timeUnit.Reference.Id, null);
        await capabilities.SaveAsync("MACHINE", declaration with
        {
            Body = declaration.Body with
            {
                OutputUnit = outputUnit.Reference, TimeUnit = timeUnit.Reference, TimeBasis = timeBasis.Reference,
                Capabilities = [declaration.Body.Capabilities[0] with { ValidTo = null }]
            }
        });
        await EngineeringAction(h, "mes-machine", "capability-approve");
        var machine = declaration.Body.Source;
        var pending = await capabilities.ReadAsync("MACHINE", machine.Id);
        await capabilities.ApproveAsync("MACHINE", new(Guid.NewGuid(), pending.Reference, "模拟测试批准来源"));
        var approved = await capabilities.ReadAsync("MACHINE", machine.Id);

        await GrantCost(h);
        await SeedCost(h);
        await EngineeringAction(h, "mes-machine", "assignment-edit");
        foreach (var controller in new[] { "mes-machine", "mes-work-center" })
            foreach (var action in new[] { "effect-manage", "effect-activate", "effect-deactivate" })
                await EngineeringAction(h, controller, action);

        var authority = ResourceTestAuthority(h);
        var sources = new ResourceSourceOwnerV1(h.Db, authority);
        var center = Assert.Single(await sources.ListAsync("WORK_CENTER")).Reference;
        var assignments = new ResourceAssignmentOwnerV1(h.Db, authority);
        await assignments.SaveAsync(new(Guid.NewGuid(), "absent", new(machine, [new(center, "2026-01-01T00:00:00Z", null)]),
            "模拟测试设备归属"));

        var site = await ResourceTestSite(h, authority);
        var clock = new ResourceGateClock(new(2026, 12, 8, 9, 30, 0, TimeSpan.Zero));
        var minimumWidth = "9999999999999.12345678";
        var gate = new ResourceWriteGateV1(h.Db, authority, TestResourceSigning(), clock, ReadSimulatedAdmission);
        var scope = await ResourceTestScope(h, authority, gate, site, clock.Current.AddDays(-1));
        await RegisterActive(center);
        await RegisterActive(machine);

        var routes = Routings(h);
        var root = RoutingCreate(parent);
        var occurrence = root.Body.Operations[0] with
        {
            Resources = [machine, center],
            ResourceCapabilities = [approved.Reference]
        };
        await routes.CommandAsync(root with { Body = root.Body with { SiteRef = site, Operations = [occurrence] } });
        var route = await routes.ReadAsync(root.RoutingId);
        var intent = route.Reference with { Owner = "SIMULATED.SCHED.BusinessIntent.v1", Id = Guid.NewGuid() };
        var request = new ResourceAdoptionCandidateV1("SIMULATED-ORIGINAL-SCHED-1", "USE_MACHINE", intent, route.Reference,
            occurrence.OccurrenceId, [machine, center], scope.Id, scope.Version, clock.Current.AddMinutes(1), clock.Current.AddMinutes(20),
            clock.Current.AddMinutes(5));
        var withoutEvidence = new ResourceWriteGateV1(h.Db, authority, TestResourceSigning(), clock);
        var missing = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            authority.ExecuteAsync(OperationsOwnerV1.Planning, "arrange", true,
                (access, ct) => withoutEvidence.PrepareAdmissionWithinOwnerAsync(access, request, ct)));
        Assert.Equal("RESOURCE_ADOPTION_EVIDENCE_UNKNOWN", missing.Message);
        var before = await authority.ExecuteAsync(OperationsOwnerV1.Planning, "arrange", true,
            (access, ct) => gate.PrepareAdmissionWithinOwnerAsync(access, request, ct));
        minimumWidth = "9999999999999.12345679";
        var mismatchWidth = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            authority.ExecuteAsync(OperationsOwnerV1.Planning, "arrange", true,
                (access, ct) => gate.PrepareAdmissionWithinOwnerAsync(access, request, ct)));
        Assert.Equal("RESOURCE_CAPABILITY_NO_MATCH", mismatchWidth.Message);
        minimumWidth = "9999999999999.12345678";
        var command = new ResourceClaimCommandV1(Guid.NewGuid(), before.Id, request);
        var mismatch = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            Claim(command with { Candidate = request with { OwnerIntentKey = "SIMULATED-CHANGED-INTENT" } }));
        Assert.Equal("PREFLIGHT_CANDIDATE_CHANGED", mismatch.Message);
        Assert.Equal(0, await ClaimCount());

        // 只在隔离库阻断第二个按序登记的主体，验证第一条主体和 Claim 也随 UoW 中止。
        var secondSubject = new[] { machine.Id, center.Id }.Max();
        await h.Db.Database.ExecuteSqlRawAsync($"""
            ALTER TABLE cp6_resource_control_v1.claim_subjects ADD CONSTRAINT simulated_second_subject_failure
            CHECK (resource_id <> '{secondSubject:D}'::uuid)
            """);
        try
        {
            var partial = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Claim(command));
            Assert.Equal(PostgresErrorCodes.CheckViolation, Assert.IsType<PostgresException>(partial.GetBaseException()).SqlState);
            Assert.Equal(0, await ClaimCount());
            Assert.Equal(0, await h.Db.Database.SqlQuery<int>($"""
                SELECT count(*)::integer AS "Value" FROM cp6_resource_control_v1.claim_subjects WHERE tenant_id={h.Tenant}
                """).SingleAsync());
        }
        finally
        {
            await h.Db.Database.ExecuteSqlRawAsync("""
                ALTER TABLE cp6_resource_control_v1.claim_subjects DROP CONSTRAINT simulated_second_subject_failure
                """);
        }

        // 参加者已经写入两个资源时让外层事务中止，业务记录、归属主体和原结果须同时回滚。
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            authority.ExecuteAsync<bool>(OperationsOwnerV1.Planning, "arrange", true, async (access, ct) =>
            {
                await gate.ClaimWithinOwnerAsync(access, command, ct);
                throw new OrderPriceCorrectionException("SIMULATED_OUTER_ABORT", 503);
            }));
        Assert.Equal(0, await ClaimCount());

        var saved = await Claim(command);
        Assert.Equal("ADMITTED_PENDING_OWNER", saved.State);
        Assert.Equal(new[] { machine.Id, center.Id }.Order(), saved.Subjects.Select(subject => subject.Resource.Id).Order());
        Assert.Equal(1, await ClaimCount());
        Assert.Equal(saved.CandidateDigest, (await Claim(command)).CandidateDigest);

        clock.Current = request.CommitBefore.AddMinutes(1);
        var detail = await gate.ReadAsync("WORK_CENTER", center.Id);
        var rejected = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => gate.PrepareLifecycleAsync(
            "WORK_CENTER", center.Id, new("DEACTIVATE", null, scope.Id, "模拟过期后停用"), detail.WriteToken));
        Assert.Equal("RESOURCE_CLAIM_HELD", rejected.Message);

        var unknown = await Decide("UNKNOWN", "1");
        var noEffect = await Decide("REJECTED_NO_EFFECT", unknown.Revision);
        var release = await Decide("NO_EFFECT_FENCED", noEffect.Revision, noEffect.Proof.Evidence);
        Assert.Equal("RELEASED", release.State);
        await gate.PrepareLifecycleAsync("WORK_CENTER", center.Id, new("DEACTIVATE", null, scope.Id, "模拟有证停用"), detail.WriteToken);
        var late = await Decide("COMMITTED", "1", intent);
        Assert.Equal("OUTCOME_CONFLICT", late.State);
        var blockedAgain = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => gate.PrepareLifecycleAsync(
            "WORK_CENTER", center.Id, new("DEACTIVATE", null, scope.Id, "模拟复核迟到决定"), detail.WriteToken));
        Assert.Equal("RESOURCE_CLAIM_HELD", blockedAgain.Message);
        Assert.Equal(1, await ClaimCount());
        Assert.Equal(saved.CandidateDigest, (await Claim(command)).CandidateDigest);
        await EngineeringAction(h, "mes-planning-board", "query");
        var currentClaim = await authority.ExecuteAsync(OperationsOwnerV1.Planning, "query", false,
            (access, ct) => gate.ReadClaimWithinOwnerAsync(access, request.OwnerIntentKey, request.RelationPurpose, ct));
        Assert.Equal(late.Proof.Evidence, currentClaim.CurrentDecision!.Proof.Evidence);
        Assert.Equal("ADMITTED_PENDING_OWNER", currentClaim.State);
        var execRequest = request with
        {
            OwnerIntentKey = "SIMULATED-ORIGINAL-EXEC-1",
            BusinessIntent = intent with { Owner = "SIMULATED.EXEC.BusinessIntent.v1", Id = Guid.NewGuid() },
            UseFrom = request.UseTo!.Value.AddMinutes(1),
            UseTo = request.UseTo.Value.AddMinutes(10),
            CommitBefore = clock.Current.AddMinutes(5)
        };
        var execPreflight = await authority.ExecuteAsync(OperationsOwnerV1.Mes, "start", true,
            (access, ct) => gate.PrepareAdmissionWithinOwnerAsync(access, execRequest, ct));
        var execClaim = await authority.ExecuteAsync(OperationsOwnerV1.Mes, "start", true,
            (access, ct) => gate.ClaimWithinOwnerAsync(access, new(Guid.NewGuid(), execPreflight.Id, execRequest), ct));
        Assert.Equal("EXEC", execClaim.Owner);
        Assert.Equal(saved.Subjects, execClaim.Subjects);

        Task<ResourceClaimDecisionResultV1> Decide(string action, string revision, EngineeringSourceRefV1? relation = null)
        {
            var proofRef = intent with { Owner = "SIMULATED.SCHED.ClaimOutcome.v1", Id = Guid.NewGuid() };
            var proof = new ResourceClaimProofV1(proofRef.Id, saved.CommandId, saved.OwnerIntentKey, saved.CandidateDigest,
                revision, action, proofRef, relation, action == "COMMITTED" ? request.UseFrom : null,
                action == "COMMITTED" ? 1 : null, saved.Subjects, request.UseFrom, request.UseTo);
            return authority.ExecuteAsync(OperationsOwnerV1.Planning, "arrange", true, (access, ct) =>
                gate.DecideClaimWithinOwnerAsync(access, request.OwnerIntentKey, request.RelationPurpose, proofRef,
                    (_, nativeReference, _) => Task.FromResult<ResourceClaimProofV1?>(nativeReference == proofRef ? proof : null), ct));
        }

        Task<ResourceAdmissionEvidenceV1?> ReadSimulatedAdmission(OperationsAccessV1 access, ResourceAdoptionCandidateV1 candidate,
            CancellationToken ct) =>
            Task.FromResult<ResourceAdmissionEvidenceV1?>(new(access.RequireResourceAdmissionCaller(h.Db), candidate.OwnerIntentKey,
                candidate.RelationPurpose, candidate.BusinessIntent, candidate.Route, candidate.OccurrenceId, candidate.ScopeId,
                candidate.ScopeVersion, candidate.UseFrom, candidate.UseTo, candidate.Resources,
                candidate.BusinessIntent with { Owner = "SIMULATED.MES.Qualification.v1" },
                candidate.BusinessIntent with { Owner = "SIMULATED.MES.SiteReadiness.v1" },
                candidate.BusinessIntent with { Owner = "SIMULATED.MES.ExecutionPermission.v1" },
                new(candidate.BusinessIntent with { Owner = "SIMULATED.MES.RouteRequirements.v1" }, "REQUIREMENTS",
                    [new("WIDTH", "GTE", "LENGTH", outputUnit.Reference, [minimumWidth])])));

        Task<ResourceClaimReceiptV1> Claim(ResourceClaimCommandV1 value) =>
            authority.ExecuteAsync(OperationsOwnerV1.Planning, "arrange", true,
                (access, ct) => gate.ClaimWithinOwnerAsync(access, value, ct));

        Task<int> ClaimCount() => h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::integer AS "Value" FROM cp6_resource_control_v1.claims WHERE tenant_id={h.Tenant}
            """).SingleAsync();

        async Task RegisterActive(ResourceSourceRefV1 target)
        {
            var source = await gate.ReadAsync(target.Kind, target.Id);
            await gate.RegisterDraftAsync(target.Kind, target.Id, Guid.NewGuid(), new(site, "模拟效力登记"), source.WriteToken);
            var draft = await gate.ReadAsync(target.Kind, target.Id);
            var activation = new ResourceLifecycleCandidateV1("ACTIVATE", null, scope.Id, "模拟启用");
            var snapshot = await gate.PrepareLifecycleAsync(target.Kind, target.Id, activation, draft.WriteToken);
            await gate.ChangeLifecycleAsync(target.Kind, target.Id, Guid.NewGuid(), new(activation, snapshot.Id), draft.WriteToken);
        }
    }
}
