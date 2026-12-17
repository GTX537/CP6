using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task PlmReviewFixture_single_original_still_requires_current_quality_access()
    {
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync());
        await using (await ReviewSession.OpenAsync(h))
        {
            var review = await IterationReviewSetup(h, 1);
            var checks = Checks(h, review.Files);
            var id = review.Check.Reference.Id;
            Assert.Equal(review.Check.OriginalJson, (await checks.ReadAsync(id)).OriginalJson);
            Assert.True(await h.Db.Database.SqlQueryRaw<bool>("""
                SELECT EXISTS (SELECT FROM pg_catalog.pg_prepared_statements
                    WHERE NOT from_sql AND generic_plans + custom_plans > 1
                    AND statement LIKE '%WITH field_subject AS MATERIALIZED%') AS "Value"
                """).SingleAsync());
            Assert.Null(h.Db.Database.CurrentTransaction);

            var menu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == "quality-specification");
            Assert.Equal(1, await h.Db.Sys_RoleActions
                .Where(a => a.RoleId == 72 && a.MenuId == menu.MenuId && a.ActionCode == "query").ExecuteDeleteAsync());
            await Denied(() => checks.ReadAsync(id), 403);
            await Denied(() => checks.OperationAsync(review.Check.Original.Command.OperationId, false), 403);
            Assert.Single(review.Files.Bytes);
        }
        Assert.Equal(System.Data.ConnectionState.Closed, h.Db.Database.GetDbConnection().State);
    }

    [CurrentPermissionPostgresFact]
    public async Task PlmReviewFixture_empty_bom_uses_only_its_own_output_specification()
    {
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var h = await SeedForDatabase(database);
        await using var session = await ReviewSession.OpenAsync(h);
        var graph = await OutputSetup(h, singleOperation: true, singleOutput: true);
        var wire = (await OutputQualified(h, graph)).Version.Original.Wire;
        Assert.Empty(wire.Inputs);
        Assert.Single(wire.Outputs);

        // 同库、同角色编号且有本租户产品读权，不能通过另一个租户的工程引用取到产品。
        await using var foreign = await SeedForDatabase(database);
        await using var otherSession = await ReviewSession.OpenAsync(foreign);
        await GrantEngineering(foreign);
        var own = await MakeEngineering(foreign);
        var reader = Engineering(foreign);
        Assert.Equal(own.Reference, (await reader.ReadAsync(own.Reference.Id, null)).Reference);
        var product = graph.Quality.Document.Body.ProductRef;
        Assert.Equal(await Denied(() => reader.ReadAsync(Guid.NewGuid(), null), 403),
            await Denied(() => reader.ReadAsync(product.Id, null), 403));
        var specifications = await h.Db.Database.SqlQuery<Guid>($"""
            SELECT specification_id AS "Value" FROM cp6_quality_specification_v1.heads
            WHERE tenant_id={h.Tenant} AND environment_id={ScopeEnvironment}
            """).ToArrayAsync();
        Assert.Equal(graph.Quality.Create.SpecificationId, Assert.Single(specifications));
    }
}
