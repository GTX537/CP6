using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Plm;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact(Timeout = 880_000)]
    public async Task Wp0534_engineering_link_missing_documents_ready_then_revoked_keeps_original()
    {
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync(), [new ReleasePlans()]);
        await h.Db.Database.OpenConnectionAsync();
        var f = await SignedReservationSource(h, () => GrantTechnicalRelease(h), TimeSpan.FromHours(4));
        var intent = await RegisterIntake(h, f);
        var reservation = await ReserveIntake(h, f, intent);
        var work = IntakeOwner(h, f);
        var root = await work.CreateFromIntentAsync(new(intent, reservation.Reservation!,
            (await work.CreationContextAsync()).AuthorityVersion, null), default);
        var rel = TechnicalRelease(h, f, work);
        var inbox = TechnicalInbox(h, f, work);
        var worker = new TechnicalDeliveryWorkerV1(rel, inbox);
        var controller = new TechnicalReleaseDeliveryController(rel, worker);
        var command = TechnicalIssue(f, root);
        var publication = Assert.IsType<OkObjectResult>(await controller.Issue(command, default));
        var revision = Assert.IsType<TechnicalReleaseRevisionV1>(publication.Value!.GetType().GetProperty("data")!.GetValue(publication.Value));
        var link = new TechnicalReleaseLinkV1(ReleaseAuthority(h, includeWorkOrder: true), ScopeFence(h), () => rel);
        var acknowledged = await Baselines(h, f.Files, link).ReconcileReleaseAsync(f.Scope.DispatchId);
        Assert.Equal(revision.ReleaseId, acknowledged.Link!.Release.Id);
        Assert.Equal(revision.OperationId, acknowledged.Link.Receipt.Id);
        Assert.Equal(f.Scope.DispatchDigest, acknowledged.Link.DispatchDigest);
        var received = (await worker.RunAsync(Attempt(revision, 0), default)).Receipt!;
        var accept = new WorkOrderTechnicalResponseV1(Guid.NewGuid(), root.WorkOrderId, received.DeliveryId,
            received.PayloadDigest, 1, "ACCEPT", "承担本工单技术资料核实");
        var decision = await inbox.RespondAsync(accept, default);
        var missing = await inbox.RespondAsync(accept with { OperationId = Guid.NewGuid(), ExpectedVersion = 2,
            Action = "REPORT_MISSING", Reason = "工单责任人待核对工艺资料" }, default);
        Assert.Equal("BLOCKED", missing.State);
        var check = await inbox.RespondAsync(accept with { OperationId = Guid.NewGuid(), ExpectedVersion = 3,
            Action = "CHECK", Reason = "复核工单原工艺与文档依据" }, default);
        Assert.Equal("READY", check.State);
        await PermitOwner(h, f.Files, f.Clock).Command(new(Guid.NewGuid(), f.Scope.DispatchId, 3, "REVOKE",
            "隔离验证撤销后历史准备与当前准备分列"), default);
        var after = await rel.ReadAsync(revision.ReleaseId, 1, default);
        var original = Assert.Single(after.Targets).Original!;
        Assert.Equal([received, decision, missing, check], original.History);
        Assert.Equal(("ACCEPTED", "BLOCKED"), (original.Response, original.Readiness));
        Assert.Equal("REL_REVOKED", original.Blocker);
        Assert.Equal("UNKNOWN", after.Targets[0].Adoption);
    }
}
