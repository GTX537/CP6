using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Entity.Contracts.FinInventory;
using CP6.Entity.Contracts.Wire;

namespace CP6.Core.Services.Fin.InventoryValuation;

public sealed record InventoryPreparationV1(Guid LedgerId, Guid ReceiptId, Guid PartId, Guid MovementId,
    Guid StockRoot, string Item, string Quantity, string Uom, DateTimeOffset OccurredAt, DateTimeOffset KnowledgeAt,
    string State, string? Reason, string? Operation, JsonElement? Request, string? BindingDigest, Guid? EffectId,
    FulfilmentRefV1 SourceFactRef, FulfilmentRefV1 OwnershipSnapshotRef, FulfilmentRefV1 PortionRef,
    JsonElement Portion, JsonElement Ownership, InventoryReceiptHistoryV1? History = null);

public sealed record InventoryReceiptHistoryV1(string Operation, string BindingDigest, JsonElement Request,
    FulfilmentRefV1 OwnershipSnapshotRef, JsonElement Outcome, JsonElement? GrniCandidate);

internal sealed record ReceiptEvidenceTargetV1(Guid Tenant, Guid Environment, Guid Ledger, Guid Receipt, Guid Part,
    Guid PoRevision, Guid PoLine, Guid Schedule, Guid Portion, Guid StockOperation, Guid StockRoot,
    FulfilmentRefV1 Inbound, FulfilmentRefV1 Domain, string SourceQuantity, string Unit, string BaseQuantity);
internal sealed record TitleTransferV1(DateTimeOffset OccurredAt, string LegalOwner, string InventoryOwner, string Risk, bool Revoked);
internal sealed record ReceiptPolicyV1(string Id, string Version, string Currency, int Scale, string Rounding, string Approval,
    string Method, string AllocationBasis);
internal sealed record ReceiptPriceV1(string Id, string Version, string Approval, string UnitValue, string Unit, string Currency);
internal sealed record InventoryEvidenceV1(ReceiptEvidenceTargetV1 Target, long Revision, long CurrentRevision,
    DateTimeOffset RecordedAt, DateTimeOffset EffectiveFrom, DateTimeOffset ExpiresAt, string Qualification,
    TitleTransferV1[] Transfers, ReceiptPolicyV1 Policy, ReceiptPriceV1? Price,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MissingCostV1? Missing = null)
{
    internal ReceiptPriceV1? EffectivePrice(string unit, DateTimeOffset at) =>
        Missing == null ? Price : Missing.Resolve(this, unit, at);
}
internal sealed record InventoryScopeV1(string TenantKey, string CompanyKey, string LedgerKey, string SiteKey);
internal sealed record InventoryMoneyV1(string Amount, string Currency, int Scale);

internal static class InventoryWireV1
{
    internal const string Prefix = "/api/fin/inventory/v1/";
    internal const string QueryPath = Prefix + "commands/query";
    internal const string Owner = "FIN-INV";
    internal static readonly JsonSerializerOptions WireOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        NumberHandling = JsonNumberHandling.Strict
    };

    internal static byte[] Bytes(object value) => JsonSerializer.SerializeToUtf8Bytes(value, WireOptions);
    internal static JsonElement Element(object value) => JsonSerializer.SerializeToElement(value, WireOptions);
    internal static string Hash(object value) => MainOwnerOperationJournalV1.Digest(FinanceCostCommandCanonicalV1.Bytes(value));
    internal static FulfilmentRefV1 Ref(string owner, string id, string version, object body) => new(owner, id, version, Hash(body));
    internal static string Id(Guid id) => id.ToString("D");
    internal static bool IsId(string? value) => value is { Length: > 0 and <= 240 } && !string.IsNullOrWhiteSpace(value);
    internal static Guid Uuid(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var raw) &&
        raw.ValueKind == JsonValueKind.String && raw.TryGetGuid(out var id) && id != Guid.Empty && raw.GetString() == Id(id)
            ? id : throw Invalid();
    internal static OrderPriceCorrectionException Invalid() => new("INV_REQUEST_INVALID", 400);
    internal static OrderPriceCorrectionException Hidden() => new("NOT_FOUND_OR_NOT_VISIBLE", 404);
    internal static OrderPriceCorrectionException Stale(string code = "INV_GATE_EXPECTED_VECTOR_CAS_MISMATCH") => new(code, 409);
    internal static OrderPriceCorrectionException Corrupt() => new("CORRUPT_STORED_FAILURE", 503);

    internal static JsonElement Sealed(object body, string digestField = "digest")
    {
        var node = JsonSerializer.SerializeToNode(body, WireOptions)!.AsObject();
        node.Add(digestField, Hash(body));
        return Element(node);
    }

    internal static JsonElement Command(string operation, InventoryScopeV1 scope, Guid actor, Guid command,
        DateTimeOffset at, object data)
    {
        var body = Element(data);
        var route = Prefix + (operation == "INV-C01" ? "valuation-sources" : "receipt-valuations");
        var binding = new
        {
            scope, commandId = command, principal = actor, method = "POST", route,
            bodyDigest = Hash(new { operation, bodyWithoutBinding = body }),
            expectedDigest = Hash(body.GetProperty("expected")), createdAt = at
        };
        var request = JsonSerializer.SerializeToNode(body)!.AsObject();
        request.Add("binding", JsonSerializer.SerializeToNode(binding, WireOptions));
        return Element(request);
    }

    internal static JsonElement Parse(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) throw Invalid();
        try { return StrictJson.Deserialize<JsonElement>(System.Text.Encoding.UTF8.GetBytes(value.GetRawText()), WireOptions); }
        catch (JsonException) { throw Invalid(); }
    }

    internal static InventoryDecimalValue Decimal(string wire) =>
        InventoryDecimal.Parse(wire, InventoryDecimalProfile.Decimal18).Value;

    internal static (string Digits, int Scale) Parts(string wire)
    {
        var point = wire.IndexOf('.');
        return (wire.Replace(".", "", StringComparison.Ordinal), point < 0 ? 0 : wire.Length - point - 1);
    }

    internal static string Amount(InventoryDecimalValue raw, int scale, string mode)
    {
        var divisor = BigInteger.Pow(10, Math.Max(0, raw.Scale - scale));
        var units = BigInteger.DivRem(raw.Coefficient * BigInteger.Pow(10, Math.Max(0, scale - raw.Scale)), divisor, out var remainder);
        if (2 * remainder > divisor || 2 * remainder == divisor && (mode == "HALF_UP" || !units.IsEven)) units++;
        var digits = units.ToString(CultureInfo.InvariantCulture).PadLeft(scale + 1, '0');
        return scale == 0 ? digits : digits.Insert(digits.Length - scale, ".");
    }
}
