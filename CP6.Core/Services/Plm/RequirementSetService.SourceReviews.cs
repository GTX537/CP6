using System.Text.Json;
using static CP6.Core.Services.Plm.EngineeringProductValuesV1;

namespace CP6.Core.Services.Plm;

public sealed partial class RequirementSetService
{
    private static async Task<bool> RequiresSourceReview(EngineeringRequirementStoreV1 originals,
        EngineeringRequirementSnapshotV1 member, CancellationToken ct)
    {
        var memberRevision = Revision(member.Reference.Version);
        var latest = await originals.Read(member.Reference.Id, null, ct);
        var reviews = (latest.Body.Requirement?.SourceReviews ?? [])
            .Where(r => r.Disposition == "REVIEW_REQUIRED" && r.PreviousRequirement.Owner == member.Reference.Owner
                && r.PreviousRequirement.Id == member.Reference.Id && Revision(r.PreviousRequirement.Version) >= memberRevision)
            .ToDictionary(r => Revision(r.PreviousRequirement.Version));
        if (reviews.Count == 0) return false;

        var current = member;
        var retained = AdoptedParts(member.Body.Requirement!).ToHashSet();
        var lastRevision = reviews.Keys.Max();
        for (var revision = memberRevision; ; revision++)
        {
            var definition = current.Body.Requirement!;
            if (reviews.TryGetValue(revision, out var review))
            {
                if (review.PreviousRequirement != current.Reference || review.PreviousSource != definition.Source)
                    throw Error("REQUIREMENT_SET_MEMBER_SOURCE_UNAVAILABLE", 503);
                if (retained.Any(part => part.IsNamedBy(review))) return true;
            }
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
        var selected = definition.ClauseIds.Order(StringComparer.Ordinal).ToArray();
        static string Evidence(object value, string[]? basis = null) =>
            JsonSerializer.Serialize(new { value, basis }, EngineeringProductStoreV1.Json);

        yield return new("FIELD", "interpretation", Evidence(definition.Interpretation, selected));
        yield return new("FIELD", "applicableObject", Evidence(definition.ApplicableObject, selected));
        yield return new("FIELD", "necessity", Evidence(definition.Necessity, selected));
        yield return new("FIELD", "clarificationQuestions", Evidence(definition.ClarificationQuestions));
        if (definition.Decomposition is { } decomposition)
            yield return new("FIELD", "decomposition", Evidence(decomposition));
        foreach (var criterion in definition.Criteria)
            yield return new("CRITERION", criterion.Id, Evidence(criterion, criterion.SourceClauseIds is { Length: > 0 } ? null : selected));
        foreach (var relation in definition.Relations)
            yield return new("RELATION", relation.Id, Evidence(relation, relation.Coverage is { Length: > 0 } ? null : selected));
    }
}
