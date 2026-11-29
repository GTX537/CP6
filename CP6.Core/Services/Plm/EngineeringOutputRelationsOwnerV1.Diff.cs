using System.Text.Json;

namespace CP6.Core.Services.Plm;

public sealed partial class EngineeringOutputRelationsOwnerV1
{
    private static OutputRelationsChangeV1[] Changes(OutputRelationsOriginalV1 before, OutputRelationsOriginalV1 after,
        string[] readActions, bool occurrencesOnly)
    {
        var result = new List<OutputRelationsChangeV1>();
        void Compare(string path, object? left, object? right)
        {
            JsonElement? Element(object? value) => value == null ? null : JsonSerializer.SerializeToElement(value, EngineeringProductStoreV1.Json);
            var first = Element(left);
            var last = Element(right);
            if (first.HasValue && last.HasValue && JsonElement.DeepEquals(first.Value, last.Value)) return;
            if (first.HasValue || last.HasValue) result.Add(new(path, first, last, readActions));
        }
        void Members<T>(string path, T[] first, T[] last, Func<T, string> identity) where T : class
        {
            var left = first.ToDictionary(identity, StringComparer.Ordinal);
            var right = last.ToDictionary(identity, StringComparer.Ordinal);
            foreach (var id in left.Keys.Union(right.Keys).Order(StringComparer.Ordinal))
                Compare(path + "/" + id, left.GetValueOrDefault(id), right.GetValueOrDefault(id));
        }

        if (!occurrencesOnly)
        {
            Compare("definition", before.Body, after.Body);
            Compare("relations", before.Wire, after.Wire);
            Compare("sourceProofs", before.Sources, after.Sources);
        }
        Compare("bodyDigest", before.Wire.BodyDigest, after.Wire.BodyDigest);
        Compare("name", before.Body.Name, after.Body.Name);
        Compare("manufacturing", before.Body.Manufacturing, after.Body.Manufacturing);
        Compare("configuration", before.Wire.ConfigurationRef, after.Wire.ConfigurationRef);
        Members("inputs", before.Wire.Inputs, after.Wire.Inputs, row => row.InputOccurrenceId);
        Members("operations", before.Wire.Operations, after.Wire.Operations, row => row.OperationOccurrenceId);
        Members("outputs", before.Wire.Outputs, after.Wire.Outputs, row => row.OutputOccurrenceId);
        Members("sourceProofs", before.Sources, after.Sources, row => row.Path);

        // 数量、角色、工厂映射属于制造原件，关系 wire 只容纳已注册字段。
        static EngineeringManufacturingBodyV1 Manufacturing(OutputRelationsOriginalV1 original) =>
            JsonSerializer.Deserialize<EngineeringManufacturingStoredV1>(original.ManufacturingOriginal, EngineeringProductStoreV1.Json)!.Body;
        var oldManufacturing = Manufacturing(before);
        var newManufacturing = Manufacturing(after);
        Members("manufacturing/outputs", oldManufacturing.Outputs, newManufacturing.Outputs, row => row.OutputOccurrenceId.ToString("D"));
        Members("manufacturing/mappings", oldManufacturing.Mappings, newManufacturing.Mappings, row => row.MapId.ToString("D"));
        return result.ToArray();
    }
}
