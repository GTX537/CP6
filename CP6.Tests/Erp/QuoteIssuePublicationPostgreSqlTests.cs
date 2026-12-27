using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.Services.Erp;
using CP6.Core.Services.ErpIntegration;
using CP6.Entity.DTOs.Erp;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static CP6.Core.Services.ErpIntegration.CommercialCanonicalV1;
using static CP6.Tests.Erp.CommercialOriginalWireTests;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP0441_Legacy_create_update_copy_and_issue_stay_separate()
    {
        await using var h = await Seed();
        var service = new QuotationService(h.Db);
        var dto = new QuotationDto
        {
            BaseCd = "BPA", StaffCd = "PRICE", CustomerCd = "Q41",
            Details = [new() { DetailNo = 1, ItemName1 = "校准", Quantity = 2, UnitPrice = 3, Amount = 6 }]
        };
        var original = await service.CreateAsync(dto, "隔离验证");
        h.Db.ChangeTracker.Clear();
        dto.Freight = "运费到付";
        await service.UpdateAsync(original, dto, "隔离验证");
        h.Db.ChangeTracker.Clear();
        var copy = await service.CopyAsync(original, "隔离验证");
        h.Db.ChangeTracker.Clear();
        var file = Assert.Single(await service.IssueAsync(copy, new() { IssueQuotation = true, IssueSubmitCalc = false, IssueCalc = false }, "隔离验证"));
        Assert.EndsWith("_" + copy + ".pdf", file);
        var result = await service.GetByNoAsync(copy);
        Assert.Equal("运费到付", result!.Freight);
        Assert.Equal(original, result.RefQtnNo);
        Assert.NotNull(result.QtnIssueDate);
        Assert.Null(result.CustomerAcceptedAtUtc);
        Assert.Equal(6m, result.TotalAmount);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<QuoteCommandV1>("""{"SourceClaim":true}"""));
    }
}

public sealed partial class CommercialIntakePostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP0441_Directory_prelocks_handoff_before_publication_and_rejects_same_version_changed_net()
    {
        var f = await Seed();
        f.Source.InitialMissing = [];
        var first = await f.Open("handoff");
        await f.Owner.DecideAsync(f.Actor, Guid.NewGuid(), first.EditEtag, Decision(first));
        f.Db.Clock.Utc = Start.AddSeconds(30);
        var route = FixtureRoute("quote");
        var body = JsonNode.Parse(FixtureBytes("quote"))!;
        body["ownerRecordedAt"] = "2026-09-30T10:05:20.000Z";
        CommercialOriginalV1 Wire()
        {
            var bytes = Data(body);
            return CommercialOriginalV1.Capture(route, CommercialOriginalV1.Hash(bytes), bytes);
        }
        var original = Wire();
        await using var db = await f.Db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync();
        Task Register(CommercialOriginalV1 result) => f.Owner.RegisterWithinAsync(db, tx, result,
            new(route.Authority, "1", "fixture-writers-v1", result.BodyHash, "MAIN_QUOTE", "scope-1", route.Epoch));
        await Register(original);
        await Register(original);
        body["net"]!["amount"] = "4321.0000";
        Assert.Equal("CONFLICT", (await Assert.ThrowsAsync<CommercialProtocolException>(() => Register(Wire()))).Code);
        body["eventId"] = "quote-changed";
        body["sequence"] = JsonSerializer.SerializeToNode(new
        {
            ordinal = "2", previousOrdinal = "1", previousBusinessDigest = original.Coordinates.BusinessDigest
        });
        Assert.Equal("QTN_SAME_VERSION_CONTENT_CONFLICT",
            (await Assert.ThrowsAsync<CommercialProtocolException>(() => Register(Wire()))).Code);
        await tx.CommitAsync();
        var page = await f.Owner.OriginalsAsync(f.Caller, S13());
        var actual = Assert.Single(page.Results, item => item.Contract == CommercialOriginalV1.Quote);
        Assert.Equal(original.OriginalBytes(), Convert.FromBase64String(actual.OriginalBodyBase64));
    }
    [CurrentPermissionPostgresFact]
    public async Task WP0441_Proof_busy_handoff_rejects_registration_without_preemptive_publication()
    {
        var f = await Seed();
        f.Source.InitialMissing = [];
        var first = await f.Open("handoff");
        await f.Owner.DecideAsync(f.Actor, Guid.NewGuid(), first.EditEtag, Decision(first));
        f.Db.Clock.Utc = Start.AddSeconds(30);
        var route = FixtureRoute("quote");
        var body = JsonNode.Parse(FixtureBytes("quote"))!;
        body["ownerRecordedAt"] = "2026-09-30T10:05:20.000Z";
        var bytes = Data(body);
        var result = CommercialOriginalV1.Capture(route, CommercialOriginalV1.Hash(bytes), bytes);
        await using var writer = await f.Db.OpenAsync();
        await using var other = await f.Db.OpenAsync();
        await using var tx = await writer.BeginTransactionAsync();
        await using var hold = await other.BeginTransactionAsync();
        await CommercialProtectionStoreV1.LockKeyAsync(other, hold, "ic-handoff", route.TenantId,
            "CRM_HO/" + result.Coordinates.Source.HandoffId.ToString("D"), default);
        Task Register() => f.Owner.RegisterWithinAsync(writer, tx, result, new(route.Authority, "1", "fixture-writers-v1",
            result.BodyHash, "MAIN_QUOTE", "scope-1", route.Epoch));
        Assert.Equal("LOCK_PLAN_UNPROVEN", (await Assert.ThrowsAsync<CommercialProtocolException>(Register)).Code);
        await using var count = new NpgsqlCommand("""
            SELECT count(*) FROM erp_integration.ic_source_publication_v1 WHERE participant='MAIN_QUOTE'
            """, writer, tx);
        Assert.Equal(0L, await count.ExecuteScalarAsync());
        await hold.RollbackAsync();
        await tx.SaveAsync("before_first");
        await Register();
        await tx.RollbackAsync("before_first");
        Assert.Equal(0L, await count.ExecuteScalarAsync());
        await Register();
        await Register();
        Assert.Equal(1L, await count.ExecuteScalarAsync());
        await tx.RollbackAsync();
        Assert.Single((await f.Owner.OriginalsAsync(f.Caller, S13())).Results);
    }
}
