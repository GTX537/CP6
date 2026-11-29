using System.Net;
using System.Text.Json;
using CP6.Core.Services.Plm;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static async Task<JsonElement> AssociationHttp(AuthenticationApiProcess host, Dictionary<string, string> cookies,
        string path, object? command = null, string? etag = null, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using var request = OperationsRequest(cookies, command == null ? HttpMethod.Get : HttpMethod.Post, path, command);
        if (etag != null) request.Headers.TryAddWithoutValidation("If-Match", etag);
        using var response = await host.Send(request);
        Assert.Equal(expected, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.Clone();
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0506_r1_HTTP_history_and_evidence_preserve_each_projection_before_and_after_withdrawal()
    {
        const string engineering = "/api/tool-specifications/owner-v1/instance-association-decisions";
        const string physical = "/api/wms/specials/v1/tools/engineering-link-decisions";
        foreach (var engineeringFirst in new[] { true, false })
        {
            await using var h = await Seed();
            var (proposal, etag, _) = await AssociationSetup(h);
            await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!);
            var cookies = await Login(host, h);
            var path = $"/api/tool-associations/owner-v1/{proposal.ProposalId}";
            async Task<T> Read<T>(string suffix = "") where T : class
            {
                var json = await AssociationHttp(host, cookies, path + suffix);
                return Assert.IsType<T>(json.GetProperty("data").Deserialize<T>(JsonSerializerOptions.Web));
            }
            async Task Decide(bool isEngineering, ToolAssociationViewV1 view, string decision = "CONFIRM")
            {
                await AssociationHttp(host, cookies, isEngineering ? engineering : physical,
                    AssociationDecision(view, decision), ToolAssociationOwnerV1.Etag(view));
            }

            await AssociationHttp(host, cookies, $"/api/wms/specials/v1/tools/{proposal.Physical.Id}/engineering-links", proposal, etag);
            var initial = await Read<ToolAssociationViewV1>();
            var initialEvidence = await Read<ToolAssociationEvidenceHistoryV1>("/evidence");
            Assert.Null(initialEvidence.Application);
            Assert.Empty(initialEvidence.Items);
            await Decide(engineeringFirst, initial);
            var one = await Read<ToolAssociationViewV1>();
            var singleEvidence = await Read<ToolAssociationEvidenceHistoryV1>("/evidence");
            Assert.Null(singleEvidence.Application);
            Assert.Single(singleEvidence.Items);
            Assert.Empty(singleEvidence.HistoricalReceiptIds);
            await Decide(!engineeringFirst, one);
            var confirmed = await Read<ToolAssociationViewV1>();
            Assert.Equal("CONFIRMED", confirmed.State);
            var applied = Assert.IsType<ToolAssociationApplicationV1>(confirmed.Application);
            Assert.True(applied.RoundApplied);
            Assert.Equal("3", applied.ProjectionRevision);
            var both = await Read<ToolAssociationEvidenceHistoryV1>("/evidence");
            Assert.Equal(applied, both.Application);
            Assert.Equal(2, both.Items.Length);
            Assert.Empty(both.HistoricalReceiptIds);

            async Task CheckVersions(bool withdrawn)
            {
                foreach (var saved in new[] { initial, one, confirmed })
                {
                    var history = await Read<ToolAssociationViewV1>("?version=" + saved.Revision);
                    Assert.Equal(saved.LastKnownState, history.LastKnownState);
                    Assert.Equal(saved.Engineering, history.Engineering);
                    Assert.Equal(saved.Physical, history.Physical);
                    Assert.Equal(saved.ControlRevision, history.ControlRevision);
                    Assert.Equal(saved.Generation, history.Generation);
                    var atApplication = saved.Revision == applied.ProjectionRevision;
                    Assert.Equal(atApplication ? applied : null, history.Application);
                    Assert.Equal(atApplication, history.EverConfirmed);
                    Assert.Equal(atApplication && !withdrawn, history.IsCurrent);
                    Assert.Equal(atApplication && !withdrawn ? "CONFIRMED" : "UNKNOWN", history.State);
                }
            }
            await CheckVersions(false);
            await Decide(!engineeringFirst, confirmed, "WITHDRAW");
            var terminal = await Read<ToolAssociationViewV1>();
            Assert.Equal("REVOKED", terminal.State);
            Assert.Equal("2", terminal.ControlRevision);
            Assert.Equal("2", terminal.Generation);
            Assert.Null(terminal.Application);
            await CheckVersions(true);
            var evidence = await Read<ToolAssociationEvidenceHistoryV1>("/evidence");
            Assert.Null(evidence.Application);
            Assert.Equal(3, evidence.Items.Length);
            Assert.Equal(evidence.Items.Select(item => item.Id).Order(), evidence.HistoricalReceiptIds.Order());
            Assert.All(both.Items, original => Assert.Contains(original, evidence.Items));
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0506_r1_HTTP_application_retry_exhaustion_returns_technical_retry_and_rolls_back()
    {
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var h = await SeedForDatabase(database);
        var (proposal, etag, _) = await AssociationSetup(h);
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!);
        var cookies = await Login(host, h);
        var owner = Associations(h);
        await AssociationHttp(host, cookies, $"/api/wms/specials/v1/tools/{proposal.Physical.Id}/engineering-links", proposal, etag);
        var initial = await owner.ReadAsync(proposal.ProposalId);
        await AssociationHttp(host, cookies, "/api/tool-specifications/owner-v1/instance-association-decisions",
            AssociationDecision(initial), ToolAssociationOwnerV1.Etag(initial));
        var before = await owner.ReadAsync(proposal.ProposalId);
        var evidence = await owner.EvidenceAsync(proposal.ProposalId);
        Assert.NotNull(before.Engineering);
        Assert.Null(before.Physical);
        Assert.Single(evidence.Items);

        // 隔离库序列不随事务回滚，用于计数实际到达应用写入点的尝试。
        await h.Db.Database.ExecuteSqlRawAsync("""
            CREATE SEQUENCE public.wp0506_attempt;
            CREATE FUNCTION public.wp0506_fail_application() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
              PERFORM nextval('public.wp0506_attempt');
              RAISE EXCEPTION '合成应用回执重试' USING ERRCODE='40001';
            END $$;
            CREATE TRIGGER wp0506_application_retry BEFORE INSERT ON cp6_tool_association_v1.applications
            FOR EACH ROW EXECUTE FUNCTION public.wp0506_fail_application();
            """);
        var command = AssociationDecision(before);
        var error = await AssociationHttp(host, cookies, "/api/wms/specials/v1/tools/engineering-link-decisions",
            command, ToolAssociationOwnerV1.Etag(before), HttpStatusCode.ServiceUnavailable);
        Assert.Equal("TECHNICAL_RETRY", error.GetProperty("message").GetString());
        Assert.Equal(3L, await h.Db.Database.SqlQueryRaw<long>(
            """SELECT last_value AS "Value" FROM public.wp0506_attempt""").SingleAsync());
        var after = await owner.ReadAsync(proposal.ProposalId);
        Assert.Equal(before.Revision, after.Revision);
        Assert.Equal(before.Engineering, after.Engineering);
        Assert.Null(after.Physical);
        Assert.Null(after.Application);
        Assert.Equal(evidence.Items, (await owner.EvidenceAsync(proposal.ProposalId)).Items);
        Assert.Equal(0, await h.Db.Database.SqlQueryRaw<int>(
            """SELECT count(*)::int AS "Value" FROM cp6_tool_association_v1.applications""").SingleAsync());
        var operation = await AssociationHttp(host, cookies, $"/api/tool-associations/owner-v1/operations/{command.OperationId}");
        Assert.Equal("UNKNOWN", operation.GetProperty("data").GetProperty("state").GetString());
    }
}
