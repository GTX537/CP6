using CP6.Core.Services.Mes;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Wp0807_cross_domain_successor_requires_exact_end_and_registered_share_until_commit()
    {
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync());
        var f = await PrepareExecution(h);
        var owner = f.Owner;
        var before = await h.Db.Stocks.CountAsync();
        var start = await owner.RecordAsync(await f.Next(0, "START"));
        var actual = f.Source.Current!.StableOccurrenceId;
        var forty = await owner.RecordAsync(await f.Next(0, "REPORT", "40"));
        Assert.Equal(actual, f.Source.Current!.StableOccurrenceId);
        var hundred = await owner.RecordAsync(await f.Next(0, "REPORT", "100"));
        Assert.Equal(actual, f.Source.Current!.StableOccurrenceId);
        Assert.Equal(("40", "60"), (forty.AddedGood, hundred.AddedGood));
        f.RegisterTransfer(hundred);
        Assert.Equal("EXEC_PREDECESSOR_REQUIRED", await Denied(() => f.Next(1, "START"), 409));
        await RejectWrite(f.Source.Current!);

        var end = await owner.RecordAsync(await f.Next(0, "COMPLETE"));
        var completed = f.Source.Current!;
        Assert.Equal(actual, completed.StableOccurrenceId);
        Assert.Equal(start.Intent.IdentityDomain, completed.IdentityDomain);
        Assert.Equal(("ENDED", "100"), (end.State, end.Good));
        Assert.Empty(end.Outputs);
        f.RegisterTransfer(end);
        var next = await f.Next(1, "START");
        var second = f.Source.Current!;
        Assert.NotEqual(completed.IdentityDomain, second.IdentityDomain);
        Assert.NotEqual(completed.StableOccurrenceId, second.StableOccurrenceId);
        var link = Assert.Single(second.Transfers!);
        Assert.Equal(end.OperationId, link.CompletionId);
        Assert.Equal(second.IdentityDomain, next.Intent.IdentityDomain);

        async Task RejectWrite(ProductionEvidenceV1 input)
        {
            // 用变更后的现场原件重新计算意图，避免旧摘要先行拦下反例。
            var intent = ProductionExecutionDecisionV1.Intent(input.Scope, input);
            Assert.Equal("EXEC_PREDECESSOR_REQUIRED", await Denied(() => owner.RecordAsync(new(Guid.NewGuid(), intent)), 409));
        }
        async Task Reject(ProductionEvidenceV1 input)
        {
            f.Source.Current = input;
            Assert.Equal("EXEC_PREDECESSOR_REQUIRED", await Denied(() => owner.ContextAsync(f.No), 409));
            await RejectWrite(input);
        }
        await Reject(second with { Transfers = null });
        await Reject(second with { Transfers = [link, link] });
        await Reject(second with { Transfers = [link with { RootId = Guid.NewGuid() }] });
        await Reject(second with { Transfers = [link with { CompletionId = hundred.OperationId }] });
        await Reject(second with { Transfers = [link with { CompletionDigest = MaterialValuesV1.Digest(hundred) }] });
        await Reject(second with { Transfers = [link with { Predecessor = link.Predecessor with { OccurrenceId = f.Operations[1] } }] });
        await Reject(second with { Transfers = [link with { Predecessor = link.Predecessor with { StableOccurrenceId = Guid.NewGuid() } }] });
        await Reject(second with { Transfers = [link with { From = "1", To = "101" }] });
        await Reject(second with { PhysicalFrom = "1", PhysicalTo = "101",
            Transfers = [link with { PhysicalFrom = "1", PhysicalTo = "101" }] });
        await Reject(second with { IdentityDomain = Guid.NewGuid() });
        await Reject(second with { Generation = Guid.NewGuid() });
        await Reject(second with { StableOccurrenceId = Guid.NewGuid() });
        await Reject(second with { Time = FactTime("08:01:00") });
        Assert.Equal(4, await f.Count());

        f.Source.Current = second;
        f.Source.RevokeCompletionAtCommit = completed.Source.Id;
        await Denied(() => owner.RecordAsync(next), 404);
        Assert.Equal(4, await f.Count());
        f.Source.RestoreCompletion();
        await Denied(() => owner.OriginalAsync(f.Root, next.OperationId), 404);
        var admitted = await owner.RecordAsync(next);
        Assert.Equal("RUNNING", admitted.State);
        var report = await f.Next(1, "REPORT", "100");
        var observed = f.Source.Current!;
        Assert.Equal(second.StableOccurrenceId, observed.StableOccurrenceId);
        var switched = observed with { IdentityDomain = Guid.NewGuid() };
        switched = switched with { Transfers = [link with { Successor = link.Successor with { IdentityDomain = switched.IdentityDomain } }] };
        f.Source.Current = switched;
        Assert.Equal("EXEC_BINDING_CHANGED", await Denied(() => owner.ContextAsync(f.No), 409));
        var changed = ProductionExecutionDecisionV1.Intent(switched.Scope, switched, admitted);
        Assert.Equal("EXEC_BINDING_CHANGED", await Denied(() => owner.RecordAsync(new(Guid.NewGuid(), changed)), 409));
        f.Source.Current = observed;
        var reported = await owner.RecordAsync(report);
        Assert.Equal("100", reported.AddedGood);
        Assert.Empty(reported.Outputs);
        var result = await owner.RecordAsync(await f.Next(1, "COMPLETE"));
        Assert.Equal(("ENDED", "100"), (result.State, result.Good));
        var output = Assert.Single(result.Outputs);
        Assert.Equal((f.Operations[1], "100"), (output.OccurrenceId, output.Quantity));
        Assert.Equal(output, await owner.OutputAsync(f.Root, result.OperationId, output.OutputId, output.Basis));
        Assert.All((await owner.ContextAsync(f.No)).Operations, op => Assert.Equal(("ENDED", "100"), (op.State, op.Good)));
        Assert.Equal(7, await f.Count());
        Assert.Equal(100m, await h.Db.Database.SqlQuery<decimal>($"""
            SELECT sum(unit_start) AS "Value" FROM cp6_mes_exec_v1.events WHERE tenant_id={h.Tenant} AND root_id={f.Root}
            """).SingleAsync());
        Assert.Equal(before, await h.Db.Stocks.CountAsync());
        Assert.False(await h.Db.ProductionResults.AnyAsync(r => r.WorkOrderNo == f.No));
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0807_cross_domain_same_code_cannot_claim_unit_start_again_even_with_a_second_grant()
    {
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync());
        var f = await PrepareExecutionTargets(h, [Guid.NewGuid()], sameCode: true, repeatUnitStart: true);
        await f.Owner.RecordAsync(await f.Next(0, "START"));
        await f.Owner.RecordAsync(await f.Next(0, "REPORT", "100"));
        var end = await f.Owner.RecordAsync(await f.Next(0, "COMPLETE"));
        f.RegisterTransfer(end);
        Assert.Equal("EXEC_UNIT_ALREADY_STARTED", await Denied(() => f.Next(1, "START"), 409));
        var input = f.Source.Current!;
        Assert.NotEqual(end.Intent.OccurrenceId, input.Scope.OccurrenceId);
        Assert.NotEqual(end.Intent.IdentityDomain, input.IdentityDomain);
        var intent = ProductionExecutionDecisionV1.Intent(input.Scope, input);
        Assert.Equal("EXEC_UNIT_ALREADY_STARTED", await Denied(() => f.Owner.RecordAsync(new(Guid.NewGuid(), intent)), 409));
        Assert.Equal(3, await f.Count());
    }
}
