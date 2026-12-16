using System.Reflection;
using System.Text.Json;
using CP6.Core.Auth;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Mes;
using CP6.Entity.DomainModels.Fin;
using CP6.WebApi.Controllers.Fin;
using static CP6.Core.Services.Fin.AssetDraftRulesV1;

namespace CP6.Tests.Fin;

public class AssetDraftRulesV1Tests
{
    private readonly AssetCategory category = new() { Id = Guid.NewGuid(), DefaultSalvageRate = .2m, DefaultUsefulLifeMonths = 48 };
    private AssetCardDraftV1 Draft => new() { CategoryId = category.Id, MethodMode = "INHERIT", LifeMode = "INHERIT",
        SalvageMode = "RATE", SalvageRate = "0", Currency = "CNY", OriginalValue = "100", Registration = "NEW_REGISTER",
        AcquisitionDate = new(2026, 1, 31), CalendarId = Guid.NewGuid(), StartPolicyId = Guid.NewGuid(),
        Recognition = new("RECOGNITION_FACT", "original-locator") };
    private AssetOpeningDraftV1 Opening => new(new(2026, 5, 31), "80", 4, "period-04", "book", "review", "fulfillment");

    [Fact]
    public void Only_two_authenticated_prechecks_have_ordinary_view_permissions()
    {
        var routes = PermissionHttpEndpoints.HttpEndpoints(typeof(AssetDraftControllerV1));
        PermissionHttpEndpoints.AssertHttpEndpoints([("POST", "/api/fin/asset-draft/v1/card/precheck"),
            ("POST", "/api/fin/asset-draft/v1/category/precheck")], routes.Select(r => r.Identity));
        foreach (var route in routes)
        {
            Assert.True(route.RequiresAuthorization && !route.AllowsAnonymous);
            var permissions = route.Method.GetCustomAttributes<RequirePermissionAttribute>().ToArray();
            Assert.All(permissions, p => Assert.True(p.HideDeniedResource));
            Assert.Equal(route.Identity.Template.Contains("/card/") ? new[] { "fin-asset-card:view", "fin-asset-category:view" }
                : ["fin-asset-category:view"], permissions.Select(p => p.PermissionKey).Order());
        }
    }

    [Fact]
    public void Parent_walk_rejects_self_deep_cycles_missing_and_wrong_tenant()
    {
        var tenant = Guid.NewGuid();
        var a = new AssetCategory { Id = Guid.NewGuid(), TenantId = tenant };
        var b = new AssetCategory { Id = Guid.NewGuid(), ParentId = a.Id, TenantId = tenant };
        var c = new AssetCategory { Id = Guid.NewGuid(), ParentId = b.Id, TenantId = tenant };
        var tree = new[] { a, b, c }.ToDictionary(n => n.Id);
        Assert.Null(ParentIssue(tenant, null, c.Id, tree));
        Assert.Equal("PARENT_CYCLE", ParentIssue(tenant, a.Id, a.Id, tree));
        Assert.Equal("PARENT_CYCLE", ParentIssue(tenant, a.Id, c.Id, tree));
        a.ParentId = b.Id;
        Assert.Equal("PARENT_CYCLE", ParentIssue(tenant, null, c.Id, tree));
        a.ParentId = Guid.NewGuid();
        Assert.Equal("PARENT_MISSING", ParentIssue(tenant, null, c.Id, tree));
        b.TenantId = Guid.NewGuid();
        Assert.Equal("PARENT_MISSING", ParentIssue(tenant, null, c.Id, tree));
    }

    [Theory]
    [InlineData(1, 1, "0", 503)]
    [InlineData(4, 1200, "1", 503)]
    [InlineData(5, 48, "0.1", 422)]
    [InlineData(2, 1201, "0", 422)]
    [InlineData(3, 0, "0", 422)]
    [InlineData(1, 48, "1.00000001", 422)]
    public void Category_limits(int method, int life, string rate, int status) =>
        Assert.Equal(status, Category(new() { Method = method, LifeMonths = life, SalvageRate = rate }, null).Code);

    [Theory]
    [InlineData("RATE", "0", null, "0", 503)]
    [InlineData("INHERIT", null, null, "0.2", 503)]
    [InlineData("AMOUNT", null, "0", null, 503)]
    [InlineData("AMOUNT", null, "100.00000001", null, 422)]
    [InlineData("INHERIT", "0", null, null, 422)]
    [InlineData("RATE", "0", "0", null, 422)]
    [InlineData("UNSET", null, null, null, 422)]
    [InlineData(null, null, null, null, 422)]
    public void Explicit_zero_has_one_authority_and_unset_never_inherits(string? mode, string? rate, string? amount, string? expected, int code)
    {
        var result = Card(Draft with { SalvageMode = mode, SalvageRate = rate, SalvageAmount = amount }, category);
        Assert.Equal(code, result.Code);
        Assert.Equal(expected, result.SalvageRate);
        if (code == 503) Assert.Equal(amount, result.SalvageAmount);
    }

    [Theory]
    [InlineData(1, null, null, 503)]
    [InlineData(2, null, null, 503)]
    [InlineData(3, null, null, 503)]
    [InlineData(4, "0.00000001", "h", 503)]
    [InlineData(4, "0", "h", 422)]
    [InlineData(4, "1", " ", 422)]
    [InlineData(1, "1", "h", 422)]
    [InlineData(0, null, null, 422)]
    public void Four_methods_require_explicit_override_and_exact_workload(int method, string? total, string? unit, int code)
    {
        var draft = Draft with { MethodMode = "OVERRIDE", Method = method, TotalWorkload = total, WorkloadUnit = unit };
        Assert.Equal(code, Card(draft, category).Code);
        Assert.Equal(422, Card(draft with { MethodMode = "INHERIT" }, category).Code);
        Assert.Equal(422, Card(draft with { LifeMonths = 24 }, category).Code);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1e2")]
    [InlineData("1,0")]
    [InlineData("1.000000001")]
    [InlineData("100000000000000000000")]
    [InlineData(" 1")]
    [InlineData("1.")]
    public void Money_requires_exact_positive_decimal_text(string text) =>
        Assert.Contains("ORIGINAL_VALUE_INVALID", Card(Draft with { OriginalValue = text }, category).Issues);

    [Fact]
    public void No_rounding_at_maximum_precision_or_opening_cap()
    {
        var draft = Draft with { Registration = "OPENING_IMPORT", Recognition = null, Opening = Opening, SalvageRate = "0.2" };
        Assert.Equal(503, Card(draft, category).Code);
        Assert.Contains("OPENING_EXCEEDS_BASIS", Card(draft with { Opening = Opening with { Accumulated = "80.00000001" } }, category).Issues);
        var maximum = draft with { OriginalValue = "99999999999999999999.99999999", SalvageRate = "0.99999999",
            Opening = Opening with { Accumulated = "1000000000000" } };
        Assert.Contains("OPENING_EXCEEDS_BASIS", Card(maximum, category).Issues);
        Assert.Equal(503, Card(maximum with { Opening = Opening with { Accumulated = "999999999999.99999999" } }, category).Code);
        Assert.Contains("OPENING_INCOMPLETE", Card(draft with { Opening = Opening with { Accumulated = null } }, category).Issues);
        Assert.Contains("LAST_PERIOD_REQUIRED", Card(draft with { Opening = Opening with { LastPeriod = null } }, category).Issues);
        Assert.Contains("OPENING_WORKLOAD_REQUIRED", Card(draft with { MethodMode = "OVERRIDE", Method = 4, TotalWorkload = "1", WorkloadUnit = "h" }, category).Issues);
    }

    [Theory]
    [InlineData(true, AssetStatus.Draft, 0, null)]
    [InlineData(false, AssetStatus.InUse, 0, null)]
    [InlineData(false, AssetStatus.Draft, 1, null)]
    [InlineData(false, AssetStatus.Draft, 0, "legacy-voucher")]
    public void Historical_hints_never_prove_approval_or_use(bool imported, AssetStatus status, int accrued, string? voucher)
    {
        var legacy = new AssetCard { Id = Guid.NewGuid(), CategoryId = category.Id, AssetNo = "A", Status = status,
            IsOpeningImport = imported, AccumulatedDepreciation = accrued };
        var check = Card(Draft with { Id = legacy.Id, Registration = "OPENING_IMPORT", Recognition = null,
            Opening = Opening with { LegacyVoucherNo = voucher, ReviewLocator = null, FulfillmentLocator = null } }, category, legacy);
        Assert.Equal("LEGACY_UNPROVEN", check.History);
        Assert.Contains("OPENING_INCOMPLETE", check.Issues);
        Assert.False(check.IsExecutionPermit || check.CanActivate || check.CanPublish);
        var json = JsonSerializer.Serialize(check);
        foreach (var field in new[] { "Approved", "Reviewer", "ReviewedAt", "UseReceipt", "ActivationFact", "StartPeriod", "Accumulated", "legacy-voucher" })
            Assert.DoesNotContain(field, json);
    }

    [Fact]
    public void Metadata_cannot_smuggle_financial_terms_or_reidentify_an_existing_card()
    {
        var legacy = new AssetCard { Id = Guid.NewGuid(), AssetNo = "A", CategoryId = category.Id, Status = AssetStatus.InUse };
        var metadata = new AssetCardDraftV1 { Id = legacy.Id, CategoryId = category.Id, ChangeKind = "METADATA", Location = "库房" };
        Assert.Equal(503, Card(metadata, category, legacy).Code);
        Assert.Contains("FINANCIAL_REVISION_REQUIRED", Card(metadata with { ExpenseAccountId = Guid.NewGuid() }, category, legacy).Issues);
        Assert.Contains("FINANCIAL_REVISION_REQUIRED", Card(Draft with { Id = legacy.Id }, category, legacy).Issues);
        Assert.Contains("IDENTITY_IMMUTABLE", Card(metadata with { AssetNo = "B" }, category, legacy).Issues);
        Assert.Contains("IDENTITY_IMMUTABLE", Card(metadata with { CategoryId = Guid.NewGuid() }, category, legacy).Issues);
    }

    [Fact]
    public void Recognition_policy_and_opening_evidence_do_not_substitute_for_each_other()
    {
        Assert.Contains("RECOGNITION_REQUIRED", Card(Draft with { Recognition = new("RECOGNITION_FACT", "") }, category).Issues);
        Assert.Contains("RECOGNITION_REQUIRED", Card(Draft with { Recognition = new("VOUCHER", "ref") }, category).Issues);
        Assert.Equal(422, Card(Draft with { Opening = Opening }, category).Code);
        Assert.Equal(422, Card(Draft with { Registration = "OPENING_IMPORT", Opening = Opening }, category).Code);
        Assert.Equal(422, Card(Draft with { Registration = "OPENING_IMPORT", Recognition = null }, category).Code);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<AssetCardDraftV1>("""{"OriginalValue":0}"""));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<AssetCardDraftV1>("""{"Approved":true}"""));
    }

    [Fact]
    public void Machine_source_owner_kind_id_revision_and_digest_are_required()
    {
        var id = Guid.NewGuid();
        var valid = new ResourceSourceRefV1("Main.Mes.ResourceSource.v1", "MACHINE", id, "1", new string('a', 64));
        Assert.True(ValidMachine(valid, id));
        foreach (var invalid in new ResourceSourceRefV1?[] { null, valid with { Owner = "Other" }, valid with { Kind = "WORK_CENTER" },
            valid with { Owner = "" }, valid with { Id = Guid.NewGuid() }, valid with { Version = null! },
            valid with { Version = "0" }, valid with { Digest = "" }, valid with { Digest = null! } })
            Assert.False(ValidMachine(invalid, id));
    }

    [Theory]
    [InlineData("Owner")]
    [InlineData("Kind")]
    [InlineData("Id")]
    [InlineData("Version")]
    [InlineData("Digest")]
    public void Missing_machine_reference_fields_are_not_evidence(string field)
    {
        var id = Guid.NewGuid();
        var body = JsonSerializer.SerializeToNode(new ResourceSourceRefV1(
            "Main.Mes.ResourceSource.v1", "MACHINE", id, "1", new string('a', 64)))!.AsObject();
        Assert.True(body.Remove(field));
        Assert.False(ValidMachine(body.Deserialize<ResourceSourceRefV1>(), id));
    }
}
