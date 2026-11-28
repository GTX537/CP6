using System.Text.Json;
using static CP6.Core.Services.Plm.EngineeringProductValuesV1;

namespace CP6.Core.Services.Plm;

public sealed partial class RequirementSetService
{
    internal static async Task<bool> RequiresSourceReview(EngineeringRequirementStoreV1 originals,
        EngineeringRequirementSnapshotV1 member, CancellationToken ct)
    {
        var memberRevision = Revision(member.Reference.Version);
        var latest = await originals.Read(member.Reference.Id, null, ct);
        var reviews = (latest.Body.Requirement?.SourceReviews ?? [])
            .Where(r => r.Disposition == "REVIEW_REQUIRED" && r.PreviousRequirement.Owner == member.Reference.Owner
                && r.PreviousRequirement.Id == member.Reference.Id && Revision(r.PreviousRequirement.Version) >= memberRevision)
            .ToLookup(r => Revision(r.PreviousRequirement.Version));
        if (reviews.Count == 0) return false;

        var current = member;
        var retained = AdoptedParts(member.Body.Requirement!).ToHashSet();
        var lastRevision = reviews.Max(group => group.Key);
        for (var revision = memberRevision; ; revision++)
        {
            var definition = current.Body.Requirement!;
            var targets = reviews[revision];
            if (targets.Any(r => r.PreviousRequirement != current.Reference || r.PreviousSource != definition.Source))
                throw Error("REQUIREMENT_SET_MEMBER_SOURCE_UNAVAILABLE", 503);
            if (targets.Any(review => retained.Any(part => part.IsNamedBy(review)))) return true;
            if (revision == lastRevision || retained.Count == 0) return false;

            var next = await originals.Read(member.Reference.Id, revision + 1, ct);
            if (next.ParentVersion != current.Reference.Version || next.Body.Requirement is not { } successor)
                throw Error("REQUIREMENT_SET_MEMBER_SOURCE_UNAVAILABLE", 503);
            if (definition.Source != successor.Source && !await EngineeringIntakeStoreV1.CarriesRequirementSource(
                    originals.Context, next.Reference, definition.Source, successor.Source, ct)) return false;

            // 求逐版交集。曾被替换或移除的采用依据，后来即使出现相同标识、相同内容，也不能回溯到原成员。
            retained.IntersectWith(AdoptedParts(successor));
            current = next;
        }
    }

    private sealed record AdoptedPart(string Area, string Id, string Evidence)
    {
        // 条款与来源差异是 M03 的判定输入；重评交给集合的范围是下面三组已裁定的项目。
        internal bool IsNamedBy(RequirementSourceReviewV1 review) => Area switch
        {
            "CRITERION" => review.CriterionIds.Contains(Id, StringComparer.Ordinal),
            "RELATION" => review.RelationIds.Contains(Id, StringComparer.Ordinal),
            "FIELD" => review.Fields.Contains(Id, StringComparer.Ordinal),
            _ => false
        };
    }

    private static IEnumerable<AdoptedPart> AdoptedParts(RequirementDefinitionV1 definition)
    {
        // 仅规范化内存中的比较依据。准确原件及其摘要保留各版写入时的顺序。
        static string[] TextSet(string[] items) => items.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var selected = TextSet(definition.ClauseIds);
        static string Evidence(object value, string[]? basis = null) =>
            JsonSerializer.Serialize(new { value, basis }, EngineeringProductStoreV1.Json);

        yield return new("FIELD", "interpretation", Evidence(definition.Interpretation, selected));
        yield return new("FIELD", "applicableObject", Evidence(definition.ApplicableObject, selected));
        yield return new("FIELD", "necessity", Evidence(definition.Necessity, selected));
        yield return new("FIELD", "clarificationQuestions", Evidence(TextSet(definition.ClarificationQuestions)));
        if (definition.Decomposition is { } decomposition)
        {
            var children = decomposition.Children.Distinct().OrderBy(c => c.Owner, StringComparer.Ordinal)
                .ThenBy(c => c.Id).ThenBy(c => c.Version, StringComparer.Ordinal).ThenBy(c => c.Digest, StringComparer.Ordinal).ToArray();
            yield return new("FIELD", "decomposition", Evidence(decomposition with { Children = children }));
        }
        foreach (var criterion in definition.Criteria)
        {
            var clauses = criterion.SourceClauseIds is { Length: > 0 } ids ? TextSet(ids) : null;
            yield return new("CRITERION", criterion.Id, Evidence(criterion with { SourceClauseIds = clauses }, clauses is null ? selected : null));
        }
        foreach (var relation in definition.Relations)
        {
            var coverage = relation.Coverage is { Length: > 0 } links
                ? links.Distinct().OrderBy(l => l.ParentClauseId, StringComparer.Ordinal)
                    .ThenBy(l => l.ChildClauseId, StringComparer.Ordinal).ThenBy(l => l.Reason, StringComparer.Ordinal).ToArray()
                : null;
            yield return new("RELATION", relation.Id, Evidence(relation with { Coverage = coverage }, coverage is null ? selected : null));
        }
    }
}
