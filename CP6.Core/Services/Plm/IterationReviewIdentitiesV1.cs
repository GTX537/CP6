using System.Text;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Oa;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Plm.EngineeringProductValuesV1;

namespace CP6.Core.Services.Plm;

// 仅从服务端登记的准确原件解析身份。冻结记录持久保存采用的登记 ID，历史回读不采用后来新增的登记。
internal sealed class IterationReviewIdentitiesV1
{
    internal const string AliasOwner = "Main.Plm.IterationReviewAlias.v1";
    internal const string RoundSchema = """{"type":"string","minLength":1}""";
    internal const string ReferenceSchema = """{"type":"object","additionalProperties":false,"required":["owner","id","version"],"properties":{"owner":{"type":"string"},"id":{"type":"string"},"version":{"type":"string"}}}""";
    internal sealed record Entry(Guid Id, string Kind, Guid Registration, Guid LocalId, long Revision,
        string LocalDigest, string SchemaHash, byte[] SchemaBytes, byte[] Original);
    private readonly Dictionary<string, Entry> entries;
    private IterationReviewIdentitiesV1(Entry[] rows) => entries = rows.ToDictionary(row => row.Kind);
    internal Guid[] Ids => entries.Values.OrderBy(x => x.Kind, StringComparer.Ordinal).Select(x => x.Id).ToArray();
    internal static byte[] RegisteredSchema(string kind) => Encoding.UTF8.GetBytes(kind == "ROUND" ? RoundSchema : ReferenceSchema);

    internal static async Task<IterationReviewIdentitiesV1> Read(CP6Context db, IterationReviewRegistrationV1 registration,
        EngineeringSourceRefV1 iteration, EngineeringSourceRefV1 policy, Guid[]? frozen, CancellationToken ct)
    {
        if (frozen is { Length: 0 }) return new([]);
        var lookup = db.Database.SqlQuery<Entry>($"""
            SELECT id AS "Id", kind AS "Kind", registration_id AS "Registration", local_id AS "LocalId",
                   revision AS "Revision", local_digest AS "LocalDigest", schema_hash AS "SchemaHash", schema_bytes AS "SchemaBytes", original AS "Original"
            FROM cp6_iteration_review_v1.native_identities
            WHERE environment_id={registration.EnvironmentId} AND tenant_id={db.CurrentTenantId}
            """);
        var revision = EngineeringProductValuesV1.Revision(iteration.Version);
        var rows = frozen == null
            ? await lookup.Where(x => x.Kind == "POLICY" ? x.LocalId == policy.Id : x.LocalId == iteration.Id && x.Revision == revision).ToArrayAsync(ct)
            : await lookup.Where(x => frozen.Contains(x.Id)).ToArrayAsync(ct);
        if (frozen != null && (rows.Length != frozen.Length || rows.Select(x=>x.Kind).Distinct().Count()!=rows.Length)) throw Error("ITERATION_REVIEW_IDENTITY_UNAVAILABLE", 503);
        foreach (var row in rows)
        {
            var local = row.Kind == "POLICY" ? policy : iteration;
            if (row.Registration != registration.Revision || row.LocalId != local.Id || row.Revision != Revision(local.Version)
                || row.LocalDigest != local.Digest || !row.SchemaBytes.AsSpan().SequenceEqual(RegisteredSchema(row.Kind)))
                throw Error("ITERATION_REVIEW_IDENTITY_NOT_REGISTERED", 422);
            using var doc = JsonDocument.Parse(row.Original);
            var value = doc.RootElement;
            if (!IterationReviewCanonicalV1.Bytes(value).AsSpan().SequenceEqual(row.Original))
                throw Error("ITERATION_REVIEW_IDENTITY_INVALID", 422);
            if (row.Kind == "ROUND")
            {
                if (value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()))
                    throw Error("ITERATION_REVIEW_IDENTITY_INVALID", 422);
            }
            else
            {
                if (value.ValueKind != JsonValueKind.Object || !value.EnumerateObject().Select(p => p.Name).SequenceEqual(new[]{"id","owner","version"})
                    || value.EnumerateObject().Any(p => p.Value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(p.Value.GetString()))
                    || value.GetProperty("owner").GetString() != (row.Kind == "POLICY" ? IterationReviewStoreV1.PolicyOwner : IterationReviewStoreV1.PackageOwner)
                    || row.Kind == "POLICY" && value.GetProperty("version").GetString() != policy.Version)
                    throw Error("ITERATION_REVIEW_IDENTITY_INVALID", 422);
            }
        }
        return new(rows);
    }

    internal string NativeRound(Guid local) => entries.TryGetValue("ROUND", out var entry)
        ? JsonSerializer.Deserialize<string>(entry.Original)! : local.ToString("D");
    internal string WireRound(Guid local)
    {
        var native = NativeRound(local);
        return Fits(native) ? native : entries["ROUND"].Id.ToString("D");
    }
    private static bool Fits(string value) => value.EnumerateRunes().Count() <= 100;
    internal ApprovalRefV2 WireRef(string kind, EngineeringSourceRefV1 local)
    {
        if (!entries.TryGetValue(kind, out var entry)) return new(local.Owner, local.Id.ToString("D"), local.Version);
        var value = JsonSerializer.Deserialize<ApprovalRefV2>(entry.Original, ApprovalBindingOwnerV2.Json)!;
        return Fits(value.Owner) && Fits(value.Id) && Fits(value.Version) ? value : new(AliasOwner, entry.Id.ToString("D"), local.Version);
    }
    internal IterationReviewNativeRefV1 OriginalRef(string kind, EngineeringSourceRefV1 local)
    {
        if (!entries.TryGetValue(kind, out var entry)) return IterationReviewMappingV1.Reference(local);
        return new(new("Main.Plm.IterationReview.registered-reference/1", "1", entry.SchemaHash),
            Convert.ToBase64String(entry.Original), IterationReviewCanonicalV1.Hash(entry.Original), entry.Original.Length);
    }
}
