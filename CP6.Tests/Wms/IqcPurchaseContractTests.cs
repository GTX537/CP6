using System.Text;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.WebApi.Controllers.Wms;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CP6.Tests.Wms;

public sealed class IqcPurchaseContractTests
{
    [Theory]
    [InlineData("""{"observationSnapshotRef":"原快照","measurementRefs":[]}""")]
    [InlineData("""{"observationSnapshotRef":"第一原件","observationSnapshotRef":"第二原件"}""")]
    [InlineData("""{"ObservationSnapshotRef":"原快照"}""")]
    [InlineData("""{}""")]
    [InlineData("""{"observationSnapshotRef":"é"}""")]
    public async Task Wp0903_Submit_snapshot_rejects_subset_duplicate_missing_and_noncanonical_fields(string json)
    {
        using var document = JsonDocument.Parse(json);
        var context = new DefaultHttpContext();
        context.Request.Headers["Idempotency-Key"] = Guid.NewGuid().ToString("D");
        var controller = new QcInspectionController(null!) { ControllerContext = new() { HttpContext = context } };
        var response = Assert.IsType<ObjectResult>(
            await controller.SubmitPurchaseSnapshot(null!, Guid.NewGuid(), document.RootElement, default));
        Assert.Equal(400, response.StatusCode);
        Assert.Equal("""{"code":"IQC_REQUEST_INVALID"}""", JsonSerializer.Serialize(response.Value));
    }

    [Theory]
    [InlineData("""{"schema":"IQC-DEMO-REFERENCE-1","id":"DIGEST-É","meaning":"槽/slot","mode":"DEMO"}""",
        "b6d4103b7ddb52c1553ae8d00c42e6e328ece227310bfdcf48a1a06b8e241307")]
    [InlineData("""{"mode":"DEMO","meaning":"槽/slot","id":"DIGEST-É","schema":"IQC-DEMO-REFERENCE-1"}""",
        "b6d4103b7ddb52c1553ae8d00c42e6e328ece227310bfdcf48a1a06b8e241307")]
    [InlineData("""{"items":["A","B"],"nullable":null,"valid":true}""",
        "3cff0ab092f61e1ec74dd18ba906582cc8d82aaa191ec10cb42300701488e373")]
    [InlineData("""{"items":["B","A"],"nullable":null,"valid":true}""",
        "566efa97e49ba94d986fdc7216170130e1bdf1b5103841a9c3e8aa00bf6f357a")]
    public void Wp0903_Iqc_evidence_matches_published_digest_vectors(string input, string digest)
    {
        using var document = JsonDocument.Parse(input);
        Assert.Equal(digest, MainOwnerOperationJournalV1.Digest(IqcEvidenceV1.CanonicalBody(document.RootElement)));
    }

    [Theory]
    [InlineData("""{"id":"e\u0301"}""", "STRING_NOT_NFC")]
    [InlineData("""{"revision":1}""", "JSON_NUMBER_FORBIDDEN")]
    [InlineData("""{"id":"A","id":"B"}""", "DUPLICATE_KEY")]
    public void Wp0903_Iqc_evidence_rejects_published_invalid_json_vectors(string input, string code)
    {
        using var document = JsonDocument.Parse(input);
        Assert.Equal(code, Assert.Throws<OrderPriceCorrectionException>(() =>
            IqcEvidenceV1.CanonicalBody(document.RootElement)).Message);
    }

    [Fact]
    public void Wp0903_Iqc_evidence_preserves_unicode_scalar_order_and_exact_utc_and_revision()
    {
        using var document = JsonDocument.Parse("""{"\uD800\uDC00":"槽","\uE000":"前"}""");
        Assert.Equal("{\"\uE000\":\"前\",\"\U00010000\":\"槽\"}",
            Encoding.UTF8.GetString(IqcEvidenceV1.CanonicalBody(document.RootElement)));
        var at = new DateTimeOffset(2026, 12, 10, 10, 30, 0, TimeSpan.FromHours(-5)).AddTicks(1005000);
        Assert.Equal("""{"at":"2026-12-10T15:30:00.1005Z","revision":"7"}""",
            Encoding.UTF8.GetString(IqcEvidenceV1.Encode(new { at, revision = 7 })));
    }
}
