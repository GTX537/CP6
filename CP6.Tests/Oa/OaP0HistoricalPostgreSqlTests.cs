using CP6.Core.EFDbContext;
using CP6.Core.Services.Wf;
using CP6.Tests.DatabaseCompatibility;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Oa;

[Collection(CoreBusinessRelationalCollection.Name)]
public sealed class OaP0HistoricalPostgreSqlTests(CoreBusinessRelationalFixture fixture)
{

    private static string Schema(Guid approver) =>
        $$"""
        {
          "start": "start",
          "nodes": [
            { "id": "start", "type": "start" },
            {
              "id": "approve",
              "type": "approval",
              "approverStrategy": "Specified",
              "approverUserId": "{{approver}}"
            },
            { "id": "end", "type": "end" }
          ],
          "edges": [
            { "from": "start", "to": "approve" },
            { "from": "approve", "to": "end" }
          ]
        }
        """;

    [CoreBusinessFact]
    public async Task Historical_stage_keeps_v1_pin_and_supports_feature_rollback_without_downgrade()
    {
        var tenant = Guid.NewGuid();
        await using var db = fixture.CreateContext(tenant);
        Assert.True(db.Database.IsNpgsql());
        var migrations = db.Database.GetMigrations().ToArray();
        Assert.NotEmpty(migrations);
        Assert.Equal(migrations, await db.Database.GetAppliedMigrationsAsync());
        db.Sys_Tenants.Add(new() { Id = tenant, TenantCode = "oa-" + tenant.ToString("N"), TenantName = "流程版本回退测试" });
        await db.SaveChangesAsync();
        var flowKey = $"oa-p0-pin-{Guid.NewGuid():N}";
        var v1Approver = Guid.NewGuid();
        var v2Approver = Guid.NewGuid();
        var definitions = new FlowDefService(db);

        var v1Draft = await CP6.Tests.Wf.LegacyDefinitionFixture.FlowDraft(db,
            flowKey, "OA P0 pin v1", null, Schema(v1Approver), null, "oa-p0-pin-drill");
        var v1 = await CP6.Tests.Wf.LegacyDefinitionFixture.FlowPublished(db, flowKey, v1Draft.RowVersion, Guid.NewGuid());
        var engine = new FlowEngine(db, new ApproverResolver(db));
        var v1InstanceId = await engine.SubmitAsync(flowKey, Guid.NewGuid(), "{}");

        var v2Draft = await CP6.Tests.Wf.LegacyDefinitionFixture.FlowDraft(db,
            flowKey, "OA P0 pin v2", null, Schema(v2Approver), null, "oa-p0-pin-drill");
        var v2 = await CP6.Tests.Wf.LegacyDefinitionFixture.FlowPublished(db, flowKey, v2Draft.RowVersion, Guid.NewGuid());
        var v2InstanceId = await engine.SubmitAsync(flowKey, Guid.NewGuid(), "{}");

        var v1Instance = await db.Wf_FlowInstances.SingleAsync(x => x.Id == v1InstanceId);
        var v2Instance = await db.Wf_FlowInstances.SingleAsync(x => x.Id == v2InstanceId);
        Assert.Equal(v1.VersionId, v1Instance.FlowDefVersionId);
        Assert.Equal(v2.VersionId, v2Instance.FlowDefVersionId);
        Assert.Equal(v1Approver,
            (await db.Wf_FlowTasks.SingleAsync(x => x.InstanceId == v1InstanceId)).AssigneeId);
        Assert.Equal(v2Approver,
            (await db.Wf_FlowTasks.SingleAsync(x => x.InstanceId == v2InstanceId)).AssigneeId);

        // 停用新发起入口，已绑定的版本和旧版读取合同仍然有效。
        var head = await db.Wf_FlowDefs.SingleAsync(x => x.FlowKey == flowKey);
        head.Enable = false;
        await db.SaveChangesAsync();
        var blocked = await Assert.ThrowsAsync<InvalidOperationException>(
            () => engine.SubmitAsync(flowKey, Guid.NewGuid(), "{}"));
        Assert.Equal("E-WF-029", blocked.Message);

        var v1Task = await db.Wf_FlowTasks.SingleAsync(x => x.InstanceId == v1InstanceId);
        await engine.ActAsync(v1Task.Id, v1Approver, true);
        db.ChangeTracker.Clear();

        var legacyRead = await definitions.GetDefAsync(flowKey);
        Assert.NotNull(legacyRead);
        Assert.Equal(2, legacyRead!.Version);
        Assert.False(legacyRead.Enable);
        Assert.False(string.IsNullOrWhiteSpace(legacyRead.SchemaJson));

        var completedV1 = await db.Wf_FlowInstances.SingleAsync(x => x.Id == v1InstanceId);
        var runningV2 = await db.Wf_FlowInstances.SingleAsync(x => x.Id == v2InstanceId);
        Assert.Equal(FlowInstanceStatus.Approved, completedV1.Status);
        Assert.Equal(v1.VersionId, completedV1.FlowDefVersionId);
        Assert.Equal(FlowInstanceStatus.Running, runningV2.Status);
        Assert.Equal(v2.VersionId, runningV2.FlowDefVersionId);
        Assert.Equal(2, await db.Wf_FlowDefVersions.CountAsync(x => x.FlowDefId == v1.DefinitionId));
        // 原阶段末项 20260724000423_OaP0DraftAccess 已归档。功能回退不得改变当前完整迁移链。
        Assert.Equal(migrations, await db.Database.GetAppliedMigrationsAsync());
    }
}
