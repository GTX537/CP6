using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Fm15_unregistered_ap_keeps_closed_request_contract_after_ar_registration()
    {
        await using var h = await Seed();
        var (board, maker, _, host, command) = await SetupInvoiceUse(h);
        await using var lifetime = host;
        await RegisterInvoiceUse(h, board.Ledger, "ar");
        var before = await h.Db.ApInvoices.AsNoTracking().CountAsync();

        using var originalRequest = JsonContent.Create<object>(command);
        var requestBody = await originalRequest.ReadAsStringAsync();
        using var response = await maker.Send(HttpMethod.Post, InvoiceDrafts, command);
        var responseBody = await response.Content.ReadAsStringAsync();
        var contentType = response.Content.Headers.ContentType?.ToString();
        if (Environment.GetEnvironmentVariable("CP6_COORD_EVIDENCE") is { Length: > 0 } evidence)
        {
            await File.WriteAllTextAsync(Path.Combine(evidence, "r1-ap-unregistered-request.json"), requestBody);
            if (response.StatusCode == HttpStatusCode.BadRequest && response.Content.Headers.ContentType?.MediaType == "application/problem+json")
                await File.WriteAllTextAsync(Path.Combine(evidence, "r1-ap-unregistered-response.json"), responseBody);
            await File.WriteAllTextAsync(Path.Combine(evidence, "r1-ap-unregistered-meta.json"), JsonSerializer.Serialize(new
            {
                status = (int)response.StatusCode, contentType
            }));
        }
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(before, await h.Db.ApInvoices.AsNoTracking().CountAsync());
        Assert.Equal(new long[4], await UseCounts(h));

        // 只替换等长字段名，让旧 DTO 的普通未知字段路径作为同一字节位置的响应对照。
        const string unexpectedField = "legacyUnexpectedX";
        using var control = JsonDocument.Parse(requestBody.Replace("\"businessEffectKey\"", $"\"{unexpectedField}\"", StringComparison.Ordinal));
        using var controlResponse = await maker.Send(HttpMethod.Post, InvoiceDrafts, control.RootElement);
        Assert.Equal(HttpStatusCode.BadRequest, controlResponse.StatusCode);
        Assert.Equal(contentType, controlResponse.Content.Headers.ContentType?.ToString());
        var expected = (await controlResponse.Content.ReadAsStringAsync()).Replace(unexpectedField, "businessEffectKey", StringComparison.Ordinal);
        Assert.Equal(ComparableProblem(expected), ComparableProblem(responseBody));
        var problem = JsonNode.Parse(responseBody)!;
        Assert.NotNull(problem["errors"]?["$.businessEffectKey"]);
        Assert.NotNull(problem["errors"]?["command"]);
        var unmappedFieldMessage = problem["errors"]!["$.businessEffectKey"]![0]!.GetValue<string>().Split(" | ")[0];

        var malformed = JsonNode.Parse(requestBody)!.AsObject();
        foreach (var extension in new[] { null, "非 UUID" })
        {
            malformed["businessEffectKey"] = extension;
            using var rejected = await maker.Send(HttpMethod.Post, InvoiceDrafts, malformed);
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            var rejection = JsonNode.Parse(await rejected.Content.ReadAsStringAsync())!;
            Assert.StartsWith(unmappedFieldMessage, rejection["errors"]!["$.businessEffectKey"]![0]!.GetValue<string>());
        }
        Assert.Equal(before, await h.Db.ApInvoices.AsNoTracking().CountAsync());
        Assert.Equal(new long[4], await UseCounts(h));

        var legacy = command with { BusinessEffectKey = null };
        var saved = await maker.Write(InvoiceDrafts, legacy);
        Assert.Equal("135.80", saved.GetProperty("grossAmount").GetString());
        Assert.False(saved.TryGetProperty("masterUseReceipts", out _));
        Assert.Equal(saved.GetRawText(), (await maker.Write(InvoiceDrafts, legacy)).GetRawText());
        Assert.Equal(before + 1, await h.Db.ApInvoices.AsNoTracking().CountAsync());
        Assert.Equal(new long[4], await UseCounts(h));
    }

    private static string ComparableProblem(string body)
    {
        var problem = JsonNode.Parse(body)!.AsObject();
        Assert.True(problem.Remove("traceId"));
        return problem.ToJsonString();
    }
}
