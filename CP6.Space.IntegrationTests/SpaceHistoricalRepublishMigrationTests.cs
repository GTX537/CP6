using CP6.Space.Application;
using CP6.Space.Domain;
using CP6.Space.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace CP6.Space.IntegrationTests;

public sealed class SpaceHistoricalRepublishMigrationTests
{
    [Fact]
    public void Historical_republish_evidence_cannot_be_deleted()
    {
        var execution = new TestExecutionContext(
            Guid.NewGuid(),
            Guid.NewGuid());
        var options = new DbContextOptionsBuilder<SpaceContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;
        using var context = new SpaceContext(
            options,
            execution,
            new TestClock());
        var operation = SpaceHistoricalRepublish.Create(
            execution.TenantId,
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            "restore-key",
            new string('a', 64),
            "Restore verified history.",
            approvalReference: null,
            execution.ActorId,
            DateTime.UtcNow,
            Guid.NewGuid());
        operation.BindReservation(Guid.NewGuid(), Guid.NewGuid());
        context.Attach(operation);
        context.Remove(operation);

        var failure = Assert.Throws<InvalidOperationException>(
            () => context.SaveChanges());
        Assert.Contains(
            "immutable",
            failure.Message,
            StringComparison.OrdinalIgnoreCase);
    }

    private sealed record TestExecutionContext(
        Guid TenantId,
        Guid ActorId) : ISpaceExecutionContext;

    private sealed class TestClock : ISpaceClock
    {
        public DateTime UtcNow => DateTime.UtcNow;
    }
}
