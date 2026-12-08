using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Mes;
using Xunit;

namespace CP6.Tests.Mes;

public sealed class ResourceWriteConditionTests
{
    private static readonly Guid Tenant = Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");
    private static readonly Guid Actor = Guid.Parse("bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb");
    private static readonly Guid Machine = Guid.Parse("20000000-0000-4000-8000-000000000001");
    private static readonly Guid Center = Guid.Parse("10000000-0000-4000-8000-000000000001");
    private static readonly Guid Site = Guid.Parse("11111111-1111-4111-8111-111111111111");

    private static ResourceWriteConditionV1 Condition => new(Tenant, Actor, Machine, "AAAAAAAAAAQ=", "4", "2", "2", "2", "auth-7",
        new("2", 1, "ACTIVE"), new("KNOWN", "2", 0, Center, Site), new("KNOWN", Center, "2", 1, "ACTIVE"));

    // 仅供测试的确定性材料，覆盖轮换前后在同一权威输入上的核签。
    private static ResourceWriteSigningV1 Signer(string active, params string[] trusted)
        => new(active, trusted.ToDictionary(id => id, id => System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes("wp08-01-simulated-" + id))));

    [Fact]
    public void Resource_write_condition_serializes_only_the_fixed_authority_fields()
    {
        using var json = JsonDocument.Parse(Condition.Encode());
        Assert.Equal(new[]
        {
            "schema", "tenantId", "actorId", "actorType", "resourceId", "rowVersionBase64", "masterRevision",
            "capabilityRevision", "assignmentPlanRevision", "effectPlanRevision", "authorizationVersion",
            "resourceEffect", "assignmentAtNow", "workCenterEffect"
        }, json.RootElement.EnumerateObject().Select(item => item.Name));
        Assert.Equal("RES-WRITE-1", json.RootElement.GetProperty("schema").GetString());
        Assert.Equal(Site, json.RootElement.GetProperty("assignmentAtNow").GetProperty("siteId").GetGuid());
    }

    [Fact]
    public void Resource_write_condition_status_distinguishes_missing_malformed_and_changed()
    {
        var signing = Signer("active", "active");
        var signed = signing.Issue(Condition);
        Assert.Matches(@"^rwt1\.active\.[A-Za-z0-9_-]{43}$", signed);
        signing.Require(signed, Condition);

        Assert.Equal(428, Assert.Throws<OrderPriceCorrectionException>(() => signing.Require(null, Condition)).Status);
        Assert.Equal(400, Assert.Throws<OrderPriceCorrectionException>(() => signing.Require("rwt1.active.bad", Condition)).Status);
        Assert.Equal(400, Assert.Throws<OrderPriceCorrectionException>(() => signing.Require($"\"{signed}\"", Condition)).Status);
        Assert.Equal(400, Assert.Throws<OrderPriceCorrectionException>(() => signing.Require(signed + "," + signed, Condition)).Status);
        Assert.Equal(412, Assert.Throws<OrderPriceCorrectionException>(() =>
            signing.Require(signed, Condition with { ResourceId = Center })).Status);
        Assert.Equal(412, Assert.Throws<OrderPriceCorrectionException>(() =>
            signing.Require(signed, Condition with { ActorId = Center })).Status);
        Assert.Equal(412, Assert.Throws<OrderPriceCorrectionException>(() =>
            signing.Require(signed, Condition with { AssignmentAtNow = new("KNOWN", "2", 1, Center, Site) })).Status);
    }

    [Fact]
    public void Resource_write_condition_accepts_still_trusted_key_and_rejects_retired_key()
    {
        var before = Signer("previous", "previous").Issue(Condition);
        var rotation = Signer("current", "current", "previous");
        rotation.Require(before, Condition);
        Assert.NotEqual(before, rotation.Issue(Condition));
        var retired = Signer("current", "current");
        Assert.Equal(412, Assert.Throws<OrderPriceCorrectionException>(() => retired.Require(before, Condition)).Status);
    }
}
