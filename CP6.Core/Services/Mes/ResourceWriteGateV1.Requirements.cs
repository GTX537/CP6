using System.Globalization;
using System.Numerics;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using static CP6.Core.Services.Mes.ResourceSourceStoreV1;

namespace CP6.Core.Services.Mes;

internal sealed record ResourceRouteRequirementsV1(EngineeringSourceRefV1 Reference, string State, ResourceRouteConditionV1[] Conditions);
internal sealed record ResourceRouteConditionV1(string Key, string Operator, string Dimension, UomProfileRefV1? Unit, string[] Values);

public sealed partial class ResourceWriteGateV1
{
    private static void ValidateRouteRequirements(ResourceRouteRequirementsV1 requirements)
    {
        if (requirements.Reference is null || requirements.Reference.Id == Guid.Empty || requirements.Conditions is null)
            throw Error("RESOURCE_REQUIREMENTS_UNKNOWN", 412);
        if (requirements.Conditions.Length > 100) throw Error("RESOURCE_REQUIREMENTS_LIMIT", 422);
        if (requirements.State != (requirements.Conditions.Length == 0 ? "EMPTY_REQUIREMENTS" : "REQUIREMENTS"))
            throw Error("RESOURCE_REQUIREMENTS_UNKNOWN", 412);
    }

    private async Task RequireCapabilityMatch(OperationsAccessV1 access, ResourceCapabilitySnapshotV1 catalogue,
        ResourceRouteRequirementsV1 requirements, DateTimeOffset from, DateTimeOffset? to, CancellationToken ct)
    {
        var result = true;
        var capabilities = catalogue.Body.Capabilities.ToDictionary(item => item.Key, StringComparer.Ordinal);
        foreach (var condition in requirements.Conditions)
        {
            var match = await Check(condition);
            if (match == false) throw Error("RESOURCE_CAPABILITY_NO_MATCH", 422);
            result &= match == true;
        }
        if (!result) throw Error("RESOURCE_CAPABILITY_UNKNOWN", 412);

        async Task<bool?> Check(ResourceRouteConditionV1 condition)
        {
            if (condition is null || string.IsNullOrEmpty(condition.Key) || condition.Values is null ||
                condition.Values.Length is < 1 or > 100 || condition.Values.Any(string.IsNullOrEmpty) ||
                !capabilities.TryGetValue(condition.Key, out var item) || item.Dimension != condition.Dimension ||
                ResourceCapabilityValuesV1.Time(item.ValidFrom) > from ||
                item.ValidTo is not null && (to is null || ResourceCapabilityValuesV1.Time(item.ValidTo) < to))
                return null;
            if (item.ValueKind == "ENUM" && condition.Unit is null)
                return condition.Operator switch
                {
                    "EQ" when condition.Values.Length == 1 => condition.Values[0] == item.EnumValue,
                    "IN_SET" => condition.Values.Contains(item.EnumValue, StringComparer.Ordinal),
                    _ => null
                };
            if (item.Unit is null || condition.Unit is null ||
                condition.Operator is not ("EQ" or "GTE" or "LTE" or "IN_SET") ||
                condition.Operator != "IN_SET" && condition.Values.Length != 1)
                return null;

            try
            {
                await ResourceGateStoreV1.RequireNoLocalWrites(db,
                    ["cp6_uom_profile_v1.heads", "cp6_uom_profile_v1.versions"], ct);
                var uom = await access.SourceAsync(OperationsOwnerV1.UomProfile, ct);
                var units = new UomProfileStoreV1(db);
                await units.Fence(false, ct);
                var actual = await UomProfileOwnerV1.CurrentExact(uom, units, item.Unit, ct);
                var expected = await UomProfileOwnerV1.CurrentExact(uom, units, condition.Unit, ct);
                if (expected.Profile.DimensionKey != condition.Dimension ||
                    await UomProfileOwnerV1.CurrentBase(uom, units, actual, ct) != await UomProfileOwnerV1.CurrentBase(uom, units, expected, ct))
                    return null;
                var value = UomProfileValuesV1.ConvertExact(item.DecimalValue!, actual.Profile, expected.Profile);
                if (condition.Operator == "IN_SET")
                    return condition.Values.Any(targetValue => Compare(value,
                        UomProfileValuesV1.ConvertExact(targetValue, expected.Profile, expected.Profile)) == 0);
                var target = UomProfileValuesV1.ConvertExact(condition.Values[0], expected.Profile, expected.Profile);
                var comparison = Compare(value, target);
                return condition.Operator switch { "EQ" => comparison == 0, "GTE" => comparison >= 0, _ => comparison <= 0 };
            }
            catch (OrderPriceCorrectionException error) when (error.Status is 400 or 412 or 422)
            {
                return null;
            }
        }

        static int Compare(string left, string right)
        {
            var actual = BigInteger.Parse(left.Replace(".", "", StringComparison.Ordinal), CultureInfo.InvariantCulture);
            var expected = BigInteger.Parse(right.Replace(".", "", StringComparison.Ordinal), CultureInfo.InvariantCulture);
            return actual.CompareTo(expected);
        }
    }
}
