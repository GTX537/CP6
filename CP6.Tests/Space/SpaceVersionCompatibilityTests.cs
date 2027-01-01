using System.Reflection;
using System.Text.Json;
using CP6.Space.Contracts;
using CP6.Space.Domain;
using CP6.Space.Infrastructure;

namespace CP6.Tests.Space;

public sealed class SpaceVersionCompatibilityTests
{
    [Fact]
    public void Legacy_sources_round_trip_without_inferring_publication_or_editability_from_a_missing_head()
    {
        var tenant = Guid.NewGuid();
        var model = SpaceModel.Create(tenant, Guid.NewGuid());
        var versions = new[]
        {
            SpaceModelVersion.CreateDraft(tenant, model.Id, 1, "空白"),
            SpaceModelVersion.CreateDraft(tenant, model.Id, 2, "已发布来源", Guid.NewGuid()),
            SpaceModelVersion.CreateBlankDraft(tenant, model.Id, 3, "系统模板", Guid.NewGuid(),
                SpaceVersionCreationSource.SystemTemplate, Guid.NewGuid(), Guid.NewGuid(), new string('a', 64)),
            SpaceModelVersion.CreateBlankDraft(tenant, model.Id, 4, "租户模板", Guid.NewGuid(),
                SpaceVersionCreationSource.TenantTemplate, Guid.NewGuid(), Guid.NewGuid(), new string('b', 64))
        };
        foreach (var version in versions)
        {
            model.ReserveDraft(version);
            var view = Project(version, model, "Unfrozen");
            Assert.Null(view.CurrentPublishedVersionId);
            Assert.Equal(version.Id, view.ActiveDraftVersionId);
            Assert.Equal(version.CreationSource.ToString(), view.CreationSource);
            Assert.Equal("EDITABLE", view.CompatibilityCode);
            Assert.Equal(view, JsonSerializer.Deserialize<SpaceVersionCompatibilityDto>(
                JsonSerializer.Serialize(view, JsonSerializerOptions.Web), JsonSerializerOptions.Web));
            Assert.Equal("FREEZE_UNKNOWN", Project(version, model, "Unknown").CompatibilityCode);
            Assert.Equal("FREEZE_CONFLICT", Project(version, model, "Conflict").CompatibilityCode);
            model.ReleaseDraft(version.Id);
            Assert.Equal("NOT_ACTIVE_DRAFT", Project(version, model, "Unfrozen").CompatibilityCode);
        }
    }

    [Fact]
    public void Unknown_source_keeps_the_version_visible_without_substituting_blank()
    {
        var tenant = Guid.NewGuid();
        var model = SpaceModel.Create(tenant, Guid.NewGuid());
        var version = SpaceModelVersion.CreateDraft(tenant, model.Id, 1, "历史设计");
        model.ReserveDraft(version);
        // 仅构造无法持久化的合同样本，不改变来源枚举或数据库约束。
        typeof(SpaceModelVersion).GetProperty(nameof(version.CreationSource))!
            .SetValue(version, (SpaceVersionCreationSource)short.MaxValue);
        var view = Project(version, model, "Unfrozen");
        Assert.Equal("Unknown", view.CreationSource);
        Assert.Equal("UNKNOWN_SOURCE", view.CompatibilityCode);
        var dto = (SpaceVersionDto)typeof(SpaceDesignV1Service).GetMethod("ToDto",
            BindingFlags.Static | BindingFlags.NonPublic, [typeof(SpaceModelVersion), typeof(Guid), typeof(int)])!
            .Invoke(null, [version, model.SiteId, 0])!;
        Assert.Equal("历史设计", dto.Name);
        Assert.Equal(view.CreationSource, dto.CreationSource);
    }

    private static SpaceVersionCompatibilityDto Project(SpaceModelVersion version, SpaceModel model, string state) =>
        (SpaceVersionCompatibilityDto)typeof(SpaceDesignV1Service)
            .GetMethod("ProjectCompatibility", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, [version, model, state, null])!;
}
