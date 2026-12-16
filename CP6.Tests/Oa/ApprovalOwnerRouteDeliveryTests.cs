using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.Services.Common;
using CP6.Core.Services.Oa;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using CP6.Tests.Platform;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Wp1212_r1_non_iteration_post_with_pause_code_stays_conflict()
    {
        await using var harness = await Seed();
        var fixture = await IntakeSetup(harness);
        var transport = new DeliveryTransport(DeliveryRoute(harness, fixture), (_, _, query, _) =>
            Task.FromResult(query ? new ToolApprovalDeliveryResponseV1(404, []) :
                new(409, """{"code":"ITERATION_REVIEW_ROUTE_PAUSED"}"""u8.ToArray())));
        var worker = new ToolApprovalDeliveryV1(harness.Db, ScopeFence(harness), transport);
        Assert.Equal("CONFLICT", (await worker.RunAsync(harness.Tenant)).State);
        Assert.Equal("IDLE_OR_DISABLED", (await worker.RunAsync(harness.Tenant)).State);
        var row = await ToolApprovalDeliveryV1.ReadAsync(harness.Db, ScopeEnvironment, IntakeBody(fixture).SubmissionId, default);
        Assert.Equal("CONFLICT", row!.State);
        Assert.Equal("RECEIVER_HTTP_409", row.ErrorCode);
        Assert.Equal((1, 1), (transport.Queries, transport.Posts));
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp1212_r1_pause_code_on_query_is_not_a_retryable_post()
    {
        await using var harness = await Seed();
        var fixture = await IterationReviewSetup(harness, 1);
        await PrepareIterationFlow(harness, fixture);
        var reviews = IterationReviews(harness, fixture.Files);
        fixture = fixture with { Context = await reviews.ContextAsync(fixture.Context.IterationId) };
        await reviews.SubmitAsync(fixture.Context.IterationId, fixture.Context.Etag, IterationSubmit(fixture));
        var transport = new DeliveryTransport(new(ScopeEnvironment, harness.Tenant, fixture.Principal, "iteration-owner",
            "https://issuer.example", "https://main.example", "SIMULATED", "DEMO"), (_, _, _, _) =>
            Task.FromResult(new ToolApprovalDeliveryResponseV1(409, """{"code":"ITERATION_REVIEW_ROUTE_PAUSED"}"""u8.ToArray())));
        var worker = new ToolApprovalDeliveryV1(harness.Db, ScopeFence(harness), transport, ApprovalBusinessProfileV2.IterationOwner);
        Assert.Equal("CONFLICT", (await worker.RunAsync(harness.Tenant)).State);
        Assert.Equal((1, 0), (transport.Queries, transport.Posts));
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp1212_r1_original_receipt_requires_exact_owner_id_version_and_digest()
    {
        await using var harness = await Seed();
        var fixture = await IterationDecisionSetup(harness);
        var frozen = await harness.Db.Database.SqlQuery<byte[]>($"""
            SELECT payload AS "Value" FROM cp6_iteration_review_v1.outbox WHERE tenant_id={harness.Tenant} AND submission_id={fixture.Submission}
            """).SingleAsync();
        var envelope = ApprovalSubmissionWireV2.Parse(frozen).Value;
        var reviews = IterationReviews(harness, fixture.Source.Files);
        var intake = new ApprovalIntakeOwnerV2(harness.Db, ScopeFence(harness), fixture.Service, ToolApproval(harness),
            Authoring(harness), new(ToolApproval(harness), null, null, reviews));
        var bytes = ApprovalCanonicalV2.Bytes((await intake.SubmitAsync(frozen)).Ack);
        Assert.Equal(ApprovalBusinessProfileV2.IterationOwner, ToolApprovalDeliveryV1.Receipt(bytes, envelope).Subject.BusinessOwner);
        foreach (var field in new[] { "businessOwner", "subjectId", "businessRevision", "contentDigest" })
        foreach (var value in new[] { "missing", "", null, "Main.Wms.ToolDisposition.v1" })
        {
            var body = JsonNode.Parse(bytes)!.AsObject();
            var subject = body["subject"]!.AsObject();
            if (value == "missing") Assert.True(subject.Remove(field));
            else if (field == "contentDigest" && !string.IsNullOrEmpty(value)) subject[field]!["value"] = new string('0', 64);
            else subject[field] = value;
            var error = Assert.Throws<ScopeAuthorizationExceptionV1>(() =>
                ToolApprovalDeliveryV1.Receipt(JsonSerializer.SerializeToUtf8Bytes(body), envelope));
            Assert.Equal("DELIVERY_RECEIPT_INVALID", error.Message);
        }
    }

    private sealed class IterationPostProbe(IIterationReviewSubmissionTransportV1 transport, ApprovalSubmitCommandV2 command,
        byte[] frozen, bool conflict) : IIterationReviewSubmissionTransportV1
    {
        internal readonly List<(bool Query, int Status)> Calls = [];
        internal string? Rejection;
        public ToolApprovalDeliveryRouteV1? Route(Guid tenant) => transport.Route(tenant);

        public async Task<ToolApprovalDeliveryResponseV1> SendAsync(ToolApprovalDeliveryRouteV1 route, Guid key,
            byte[] original, bool query, CancellationToken ct)
        {
            Assert.Equal(command.CommandId, key);
            Assert.Equal(frozen, original);
            if (conflict && !query)
            {
                Assert.Equal(201, (await transport.SendAsync(route, key, original, false, ct)).Status);
                original = ApprovalCanonicalV2.Bytes(command with { Reason = "同键异体" });
            }
            var response = await transport.SendAsync(route, key, original, query, ct);
            Calls.Add((query, response.Status));
            if (response.Status == 409)
                Rejection = JsonSerializer.Deserialize<JsonElement>(response.Body).GetProperty("code").GetString();
            return response;
        }
    }

    [CurrentPermissionPostgresFact]
    public Task Wp1212_r1_pause_after_post_before_intake_resumes_original_once() => IterationPostRace(false);

    [CurrentPermissionPostgresFact]
    public Task Wp1212_r1_real_command_payload_conflict_stays_terminal() => IterationPostRace(true);

    private async Task IterationPostRace(bool conflict)
    {
        await using var harness = await Seed();
        var (fixture, _, _) = await PrepareIterationDecision(harness);
        await using var other = server.Context(new TenantContext { CurrentTenantId = harness.Tenant });
        await harness.Db.Database.OpenConnectionAsync();
        await other.Database.OpenConnectionAsync();
        Assert.NotEqual(await harness.Db.Database.SqlQueryRaw<int>("SELECT pg_backend_pid() AS \"Value\"").SingleAsync(),
            await other.Database.SqlQueryRaw<int>("SELECT pg_backend_pid() AS \"Value\"").SingleAsync());
        var (owner, binding) = await IterationRoute(harness with { Db = other });
        async Task Change(string action) => await owner.ChangeOwnerRouteAsync(binding.BindingId,
            (await owner.OwnerRouteAsync(binding.BindingId)).Etag, RouteCommand(action));
        await Change("PREPARE");
        await Change("ACTIVATE");
        var reviews = IterationReviews(harness, fixture.Files);
        var iteration = fixture.Context.IterationId;
        fixture = fixture with { Context = await reviews.ContextAsync(iteration) };
        var submit = IterationSubmit(fixture);
        var saved = await reviews.SubmitAsync(iteration, fixture.Context.Etag, submit);
        var submission = saved.Submission!.SubmissionId;
        var frozen = await harness.Db.Database.SqlQuery<byte[]>($"""
            SELECT payload AS "Value" FROM cp6_iteration_review_v1.outbox WHERE tenant_id={harness.Tenant} AND submission_id={submission}
            """).SingleAsync();
        var posts = 0;
        await WithIterationSubmissionHost(harness, fixture, app => app.Use(async (context, next) =>
        {
            if (context.Request.Path == "/internal/oa/app/v2/submissions" && ++posts == 1 && !conflict)
            {
                Assert.Null(harness.Db.Database.CurrentTransaction);
                Assert.Equal("OUTCOME_UNKNOWN", (await Delivery()).State);
                await Change("PAUSE");
            }
            await next(context);
        }), async (transport, _, envelope) =>
        {
            Assert.Equal(submit.OperationId, envelope.CommandId);
            var probe = new IterationPostProbe(transport, envelope, frozen, conflict);
            var worker = new IterationReviewDeliveryV1(harness.Db, ScopeFence(harness), probe);
            var first = await worker.RunAsync(harness.Tenant);
            Assert.Equal([(true, 404), (false, 409)], probe.Calls);
            Assert.Equal(conflict ? "COMMAND_PAYLOAD_CONFLICT" : "ITERATION_REVIEW_ROUTE_PAUSED", probe.Rejection);
            var delivery = await Delivery();
            Assert.Equal(conflict ? "CONFLICT" : "OUTCOME_UNKNOWN", delivery.State);
            Assert.Equal(delivery.State, first.State);
            Assert.Equal(conflict ? "RECEIVER_HTTP_409" : "ITERATION_REVIEW_ROUTE_PAUSED", delivery.ErrorCode);
            Assert.Null(delivery.Receipt);
            Assert.Equal(1, delivery.Attempts);
            Assert.Equal(delivery.State + ":" + delivery.ErrorCode, await other.Database.SqlQuery<string>($"""
                SELECT state || ':' || error_code AS "Value" FROM cp6_iteration_review_v1.delivery_results
                WHERE tenant_id={harness.Tenant} AND outbox_id={delivery.OutboxId} AND epoch=1
                """).SingleAsync());
            if (conflict)
            {
                Assert.Equal("IDLE_OR_DISABLED", (await worker.RunAsync(harness.Tenant)).State);
                Assert.Equal(2, probe.Calls.Count);
                Assert.Equal(frozen, await Original());
                return;
            }
            Assert.Null(await Original());
            Assert.Equal(0, (await owner.OwnerRouteAsync(binding.BindingId)).PinnedSubmissions);
            await other.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cp6_iteration_review_v1.delivery SET next_attempt=clock_timestamp()-interval '1 second'
                WHERE tenant_id={harness.Tenant} AND outbox_id={delivery.OutboxId}
                """);
            Assert.Equal("IDLE_OR_DISABLED", (await worker.RunAsync(harness.Tenant)).State);
            Assert.Equal(2, probe.Calls.Count);
            await Change("PREPARE");
            await Change("ACTIVATE");
            Assert.Equal("RECEIVED", (await worker.RunAsync(harness.Tenant)).State);
            Assert.Equal("IDLE_OR_DISABLED", (await worker.RunAsync(harness.Tenant)).State);
            Assert.Equal([(true, 404), (false, 409), (true, 404), (false, 201)], probe.Calls);
            Assert.Equal(2, posts);
            Assert.Equal(2, (await Delivery()).Attempts);
            Assert.Equal(frozen, await Original());
            Assert.Equal(1, (await owner.OwnerRouteAsync(binding.BindingId)).PinnedSubmissions);
            Assert.Equal(saved, (await reviews.OperationAsync(submit.OperationId, false)).Result);
            Assert.Equal("RUNNING", (await Starter(harness).RunAsync(harness.Tenant)).State);
            Assert.Equal("IDLE", (await Starter(harness).RunAsync(harness.Tenant)).State);
            harness.Db.ChangeTracker.Clear();
            var decision = new IterationDecisionFixture(fixture, submission, new(new(ScopeEnvironment, harness.Tenant,
                fixture.Principal, "fixture-service", "CP6.Services", "http-fixture", true, "DEMO")));
            await IterationVote(harness, decision);
            var receiver = await IterationReceiver(harness, decision);
            FactAck(await receiver.Receiver.ReceiveAsync(receiver.Payload));
            var context = await reviews.ApplicationAsync(iteration, submission);
            var apply = new IterationApplicationCommandV1(Guid.NewGuid(), submission, null, "恢复后核对原始决定");
            var applied = await reviews.ApplyAsync(iteration, context.Etag, apply);
            Assert.Equal("APPLIED", applied.Receipt.Application);
            Assert.Equal(200, (await receiver.Receiver.ReceiveAsync(receiver.Payload)).Status);
            Assert.Equal(applied, await reviews.ApplyAsync(iteration, context.Etag, apply));
            Assert.Equal("REVIEW_APPROVED", (await Iterations(harness, fixture.Files).ReadAsync(iteration)).Body.Iteration!.Stage);
            Assert.Equal(applied.Receipt.ReceiptId, await other.Database.SqlQuery<Guid>($"""
                SELECT receipt_id AS "Value" FROM cp6_iteration_review_application_v1.applications
                WHERE tenant_id={harness.Tenant} AND submission_id={submission}
                """).SingleAsync());
        });

        async Task<ToolApprovalDeliveryViewV1> Delivery() => (await ToolApprovalDeliveryV1.ReadAsync(other,
            ScopeEnvironment, submission, default, ApprovalBusinessProfileV2.IterationOwner))!;
        Task<byte[]?> Original() => other.Database.SqlQuery<byte[]>($"""
            SELECT raw_body AS "Value" FROM cp6_approval_intake_v2.commands WHERE tenant_id={harness.Tenant}
              AND command_id={submit.OperationId} AND owner={ApprovalBusinessProfileV2.IterationOwner}
            """).SingleOrDefaultAsync();
    }
}
