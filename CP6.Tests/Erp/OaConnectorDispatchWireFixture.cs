using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Oa;
using CP6.Core.Services.Sys;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace CP6.Tests.Erp;

internal sealed class OaConnectorDispatchWireFixture : IAsyncDisposable
{
    private WebApplication app = null!;
    private readonly ConcurrentDictionary<string, Call> effects = new();
    internal readonly ConcurrentQueue<Call> Sends = new();
    internal readonly ConcurrentQueue<Call> Queries = new();
    internal readonly TaskCompletionSource<Call> Arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Func<Call, Task>? BeforeEffect { get; set; }
    internal Task? HoldReply { get; set; }
    internal Task? HoldQueryReply { get; set; }
    internal byte[]? ResultPayload { get; set; }
    internal byte[]? QueryResultPayload { get; set; }
    internal string ResultSchema { get; set; } = "response-v1";
    internal string ResultService { get; set; } = "simulated-service/1";
    internal bool LoseReply { get; set; }
    internal bool FirstQueryNotObserved { get; set; }
    internal bool SecondQueryWrongDigest { get; set; }
    internal string? FailureObservation { get; set; }
    internal string? QueryFailureObservation { get; set; }
    internal bool ReportContradictoryResult { get; set; }
    internal int Effects => effects.Count;
    internal Uri Origin => new(app.Urls.Single());
    internal sealed record Call(string Effect, string Transport, string Digest, byte[] Body);

    internal static async Task<OaConnectorDispatchWireFixture> StartAsync()
    {
        var fixture = new OaConnectorDispatchWireFixture();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls(OwnedHttpPort.Url());
        fixture.app = builder.Build();
        fixture.app.MapPost("/operations", fixture.Send);
        fixture.app.MapGet("/operations/{key}", fixture.Query);
        await fixture.app.StartAsync();
        return fixture;
    }

    private async Task Send(HttpContext context)
    {
        var request = context.Request;
        using var stream = new MemoryStream();
        await request.Body.CopyToAsync(stream, context.RequestAborted);
        var call = Read(request, stream.ToArray());
        Sends.Enqueue(call);
        try
        {
            if (BeforeEffect != null) await BeforeEffect(call);
            Assert.Equal(call.Digest, Convert.ToHexString(SHA256.HashData(call.Body)).ToLowerInvariant());
            if (FailureObservation is null or "provider-failed" or "simulated-effect-occurred/1")
                Assert.Equal(call.Body, effects.GetOrAdd(call.Effect, call).Body);
            Arrived.TrySetResult(call);
        }
        catch (Exception error)
        {
            Arrived.TrySetException(error);
            throw;
        }
        if (HoldReply != null) await HoldReply.WaitAsync(context.RequestAborted);
        if (LoseReply) { context.Abort(); return; }
        await context.Response.WriteAsJsonAsync(FailureObservation == null
            ? Reply(call, "ACK", payload: ResultPayload)
            : Reply(call, "FAILED", FailureObservation));
    }

    private async Task Query(HttpContext context)
    {
        var call = Read(context.Request, []);
        Assert.Equal(call.Effect, context.Request.RouteValues["key"]);
        Queries.Enqueue(call);
        if (QueryFailureObservation != null)
        {
            await context.Response.WriteAsJsonAsync(Reply(call, "FAILED", QueryFailureObservation));
            return;
        }
        effects.TryGetValue(call.Effect, out var original);
        if (FirstQueryNotObserved && Queries.Count == 1 || original == null && !ReportContradictoryResult)
        {
            await context.Response.WriteAsJsonAsync(Reply(call, "NOT_OBSERVED"));
            return;
        }
        original ??= call;
        Assert.Equal((original.Effect, original.Transport, original.Digest), (call.Effect, call.Transport, call.Digest));
        if (SecondQueryWrongDigest && Queries.Count == 2)
            original = original with { Digest = new string('0', 64) };
        if (HoldQueryReply != null) await HoldQueryReply.WaitAsync(context.RequestAborted);
        await context.Response.WriteAsJsonAsync(Reply(original, "ORIGINAL", "simulated-provider-receipt/1", QueryResultPayload ?? ResultPayload));
    }

    private static Call Read(HttpRequest request, byte[] body) =>
        new(request.Headers["CP6-Effect-Key"].ToString(), request.Headers["Idempotency-Key"].ToString(),
            request.Headers["CP6-Input-SHA256"].ToString(), body);

    private object Reply(Call call, string state, string? proof = null, byte[]? payload = null) =>
        new
        {
            state, effectKey = call.Effect, transportKey = call.Transport, inputSha256 = call.Digest, originalProofRef = proof,
            result = payload == null ? null : new
            {
                payload, schema = ResultSchema, service = ResultService,
                fingerprint = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant()
            }
        };

    public async ValueTask DisposeAsync()
    {
        await app.StopAsync();
        await app.DisposeAsync();
    }
}

internal class OaConnectorDispatchHttpParticipant(Guid tenant, Guid environment, ConnectorPinV1 pin, Uri origin, HttpClient client)
    : IConnectorDispatchAdmissionV1
{
    internal int Preparations { get; private set; }
    internal TimeSpan? RetryRetention { get; set; }
    public bool IsSimulation => true;
    public bool Matches(RegisteredConnectorVersionV1 v) => v.TenantId == tenant && v.EnvironmentId == environment &&
        v.Pin == pin && v.Implementation == "wp1216-http-fixture" && v.ImplementationVersion == "1.0" &&
        v.DestinationPolicy == "local-read-policy-v1" && v.EndpointProfile == "isolated-test-v1" &&
        v.ParameterMapping == "params-v1" && v.ResponseMapping == "result-v1" &&
        v.InputSchema == "request-v1" && v.OutputSchema == "response-v1" &&
        v.DisclosurePolicy == "scope-v1" && v.CredentialLocator == "opaque-binding" &&
        v.CredentialGeneration == "generation-1" && v.AdoptionEvidence == "isolated-contract-fixture";

    public ConnectorOperationGuaranteesV1 Guarantees(RegisteredConnectorVersionV1 v) =>
        new(v.IdempotencyContract == "simulated-idempotency/1" ? RetryRetention ?? TimeSpan.FromMinutes(30) : null,
            v.ResultQueryContract == "simulated-original-query/1" ? TimeSpan.FromMinutes(30) : null, false);

    public async Task<ConnectorDispatchQualificationV1?> PrepareAsync(CP6Context db, RegisteredConnectorVersionV1 version,
        ConnectorDispatchSourceV1 source, CancellationToken ct)
    {
        Preparations++;
        var access = await PostgreSqlPermissionReader.ReadAsync(db, source.StarterId, ct);
        if (!access.ActionKeys.Contains("oa-flow-admin:conn.connector.activate") ||
            version.AdmissionBasis != "simulated-owner-admission/1") return null;
        using var vars = JsonDocument.Parse(source.VarsJson);
        var subject = vars.RootElement.TryGetProperty("subject", out var value) ? value.GetString()!
            : vars.RootElement.GetProperty("purpose").GetString()!;
        return new("simulated-service/1", "simulated-disclosure/1", "simulated-owner/1", true,
            JsonSerializer.SerializeToUtf8Bytes(new { subject }));
    }

    public async Task<bool> MayQueryOriginalAsync(CP6Context db, RegisteredConnectorVersionV1 version, ConnectorOriginalOperationV1 o,
        ScopeAuthorizationSnapshotV1 authority, CancellationToken ct) =>
        (await PostgreSqlPermissionReader.ReadAsync(db, o.StarterId, ct)).ActionKeys.Contains("oa-flow-admin:conn.read");

    public Task<ConnectorTransportObservationV1> SendAsync(RegisteredConnectorVersionV1 version, ConnectorDispatchRequestV1 request,
        CancellationToken ct) => Call(HttpMethod.Post, "operations", request.Original, request.FrozenInput.ToArray(), ct);

    public Task<ConnectorTransportObservationV1> QueryOriginalAsync(RegisteredConnectorVersionV1 version,
        ConnectorOriginalOperationV1 original, CancellationToken ct) =>
        Call(HttpMethod.Get, "operations/" + original.EffectKey, original, null, ct);

    private sealed record WireResult(byte[] Payload, string Schema, string Service, string Fingerprint);
    private sealed record WireObservation(string State, string EffectKey, string TransportKey, string InputSha256,
        string? OriginalProofRef, WireResult? Result);

    private async Task<ConnectorTransportObservationV1> Call(HttpMethod method, string path, ConnectorOriginalOperationV1 o,
        byte[]? body, CancellationToken ct)
    {
        Assert.True(origin.IsLoopback);
        using var request = new HttpRequestMessage(method, new Uri(origin, path));
        request.Headers.Add("CP6-Effect-Key", o.EffectKey);
        request.Headers.Add("Idempotency-Key", o.TransportKey);
        request.Headers.Add("CP6-Input-SHA256", o.InputSha256);
        if (body != null)
        {
            request.Content = new ByteArrayContent(body);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }
        using var response = await client.SendAsync(request, ct);
        if (response.StatusCode != HttpStatusCode.OK) return new(ConnectorTransportStateV1.Unknown);
        var observed = (await response.Content.ReadFromJsonAsync<WireObservation>(ct))!;
        var state = observed.State switch
        {
            "ACK" => ConnectorTransportStateV1.Acknowledged,
            "NOT_OBSERVED" => ConnectorTransportStateV1.NotObserved,
            "ORIGINAL" => ConnectorTransportStateV1.OriginalOperationObserved,
            _ => ConnectorTransportStateV1.Unknown,
        };
        return new(state, observed.EffectKey, observed.TransportKey, observed.InputSha256, observed.OriginalProofRef)
        {
            SuccessfulResult = observed.Result is { } result
                ? new(o, result.Service, result.Schema, result.Fingerprint, "simulated-original-result/1", result.Payload)
                : null,
            FailureAssessment = this is IConnectorFailureApplicationV1 && observed.State == "FAILED" ? observed.OriginalProofRef switch
            {
                "simulated-no-effect-denied/1" => new(o, "simulated-service/1", observed.OriginalProofRef,
                    ConnectorEffectKnowledgeV1.NoEffectProven, ConnectorRetryabilityV1.DoNotRetry),
                "simulated-no-effect-retry/1" => new(o, "simulated-service/1", observed.OriginalProofRef,
                    ConnectorEffectKnowledgeV1.NoEffectProven, ConnectorRetryabilityV1.RetryAllowed),
                "simulated-effect-occurred/1" => new(o, "simulated-service/1", observed.OriginalProofRef,
                    ConnectorEffectKnowledgeV1.EffectOccurred, ConnectorRetryabilityV1.Hold),
                _ => null
            } : null
        };
    }
}

internal sealed class OaConnectorResultHttpParticipant(Guid tenant, Guid environment, ConnectorPinV1 pin, Uri origin, HttpClient client)
    : OaConnectorDispatchHttpParticipant(tenant, environment, pin, origin, client), IConnectorResultApplicationV1,
        IConnectorFailureApplicationV1
{
    internal Func<CancellationToken, Task>? BeforeApply { get; init; }
    internal int MaxMessageLength { get; set; } = 60;
    internal bool AllowApply { get; set; } = true;

    public IReadOnlyList<ConnectorOutputFieldV1> OutputMapping(RegisteredConnectorVersionV1 version) =>
        [new("message", "connectorMessage", ConnectorOutputKindV1.Text, MaxLength: MaxMessageLength),
         new("amount", "connectorAmount", ConnectorOutputKindV1.Decimal, Precision: 12, Scale: 2)];

    public async Task<bool> MayApplyAsync(CP6Context db, RegisteredConnectorVersionV1 version,
        ConnectorOriginalOperationV1 original, ScopeAuthorizationSnapshotV1 authority, CancellationToken ct)
    {
        if (BeforeApply != null) await BeforeApply(ct);
        return AllowApply && (await PostgreSqlPermissionReader.ReadAsync(db, original.StarterId, ct))
            .ActionKeys.Contains("oa-flow-admin:conn.connector.activate");
    }

    public Task<bool> MayApplyFailureAsync(CP6Context db, RegisteredConnectorVersionV1 version,
        ConnectorOriginalOperationV1 original, ScopeAuthorizationSnapshotV1 authority, CancellationToken ct) =>
        MayApplyAsync(db, version, original, authority, ct);

    public async Task<bool> MayRetryAsync(CP6Context db, RegisteredConnectorVersionV1 version,
        ConnectorDispatchRequestV1 request, string proofRef, CancellationToken ct) =>
        proofRef == "simulated-no-effect-retry/1" && (await PostgreSqlPermissionReader.ReadAsync(db, request.Original.StarterId, ct))
            .ActionKeys.Contains("oa-flow-admin:conn.connector.activate");
}
