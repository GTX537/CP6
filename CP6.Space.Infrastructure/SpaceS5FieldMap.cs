using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.Services.Sys;
using CP6.Space.Application;
using CP6.Space.Contracts;

namespace CP6.Space.Infrastructure;

public enum SpaceS5Use { Read, Search, Sort, Aggregate, Export }

public sealed record SpaceS5Field(string Name, IReadOnlyList<string> Paths);

// 三类路径在批准的 1.0.0 中逐项相等。校验后共享同一份不可变路径表。
public static class SpaceS5FieldMap
{
    public const string Version = "1.0.0";
    public const string Digest = "965f8b27c609c608df7adb36ed401344fa798babf155012091ce95827569a5df";
    private static readonly IReadOnlyDictionary<SpaceResourceType, IReadOnlyList<SpaceS5Field>> Mapping = Load();

    public static string Resource(SpaceResourceType type) => "SPACE.PORTAL." + type;
    public static IReadOnlyList<SpaceS5Field> Fields(SpaceResourceType type) => Mapping[type];
    public static FieldRegistry.Field[] Definitions(SpaceResourceType type) =>
        Fields(type).Select(f => new FieldRegistry.Field(f.Name, f.Name)).OrderBy(f => f.Name, StringComparer.Ordinal).ToArray();

    public static void Register()
    {
        foreach (var type in Mapping.Keys)
            FieldRegistry.Register(Resource(type), Definitions(type));
    }

    private static Dictionary<SpaceResourceType, IReadOnlyList<SpaceS5Field>> Load()
    {
        using var stream = typeof(SpaceS5FieldMap).Assembly.GetManifestResourceStream("SpacePortalFields.v1.json")!;
        Require(Convert.ToHexStringLower(SHA256.HashData(stream)) == Digest);
        stream.Position = 0;
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;
        Require(root.GetProperty("mapping_version").GetString() == Version);
        var mapping = new Dictionary<SpaceResourceType, IReadOnlyList<SpaceS5Field>>();
        foreach (var (resource, dto) in new[]
        {
            (SpaceResourceType.PublishedScene, typeof(SpacePortalPublishedSceneDto)),
            (SpaceResourceType.Stock, typeof(SpacePortalStockResponse)),
            (SpaceResourceType.Task, typeof(SpacePortalTaskResponse))
        })
        {
            var members = new Dictionary<string, bool>(StringComparer.Ordinal);
            Visit(dto, "", members);
            foreach (var path in Paths(root.GetProperty("structural_allowlist"), resource.ToString()))
                Require(members.Remove(path));
            var fields = new List<SpaceS5Field>();
            foreach (var entry in root.GetProperty("fields").EnumerateArray().Where(
                e => e.GetProperty("resource").GetString() == resource.ToString()))
            {
                var name = entry.GetProperty("space_field").GetString()!;
                var field = SpacePortalFieldCatalog.Find(resource, name);
                Require(field?.FieldName == name && field.Kind.ToString() == entry.GetProperty("kind").GetString()
                    && entry.GetProperty("s5_resource").GetString() == Resource(resource)
                    && entry.GetProperty("s5_field").GetString() == name);
                var paths = Paths(entry, "dto_paths");
                Require(paths.Length > 0 && paths.SequenceEqual(Paths(entry, "export_paths"))
                    && paths.SequenceEqual(Paths(entry, "derived_search_sort_aggregate_dependencies")));
                foreach (var path in paths)
                    Require(members.Remove(path, out var omittable) && omittable);
                fields.Add(new(name, Array.AsReadOnly(paths)));
            }
            Require(members.Count == 0 && fields.Select(f => f.Name).Order(StringComparer.Ordinal)
                .SequenceEqual(SpacePortalFieldCatalog.All.Where(f => f.ResourceType == resource)
                    .Select(f => f.FieldName).Order(StringComparer.Ordinal)));
            mapping.Add(resource, fields.AsReadOnly());
        }
        return mapping;
    }

    private static string[] Paths(JsonElement obj, string name) =>
        obj.GetProperty(name).EnumerateArray().Select(p => p.GetString()!).ToArray();

    private static void Visit(Type type, string prefix, Dictionary<string, bool> paths)
    {
        foreach (var property in JsonSerializerOptions.Web.GetTypeInfo(type).Properties)
        {
            var path = prefix + property.Name;
            var child = property.PropertyType;
            if (child.IsGenericType && child.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
                Visit(child.GetGenericArguments()[0], path + "[*].", paths);
            else if (child == typeof(SpacePortalRuntimeSourceDto))
                Visit(child, path + ".", paths);
            else
                paths.Add(path, (child == typeof(string) || Nullable.GetUnderlyingType(child) is not null)
                    && (property.AttributeProvider as PropertyInfo)?.GetCustomAttribute<JsonIgnoreAttribute>()?.Condition
                        == JsonIgnoreCondition.WhenWritingNull);
        }
    }

    private static void Require(bool valid)
    {
        if (!valid) throw new InvalidOperationException("三维门户字段登记与输出合同不一致。");
    }
}
