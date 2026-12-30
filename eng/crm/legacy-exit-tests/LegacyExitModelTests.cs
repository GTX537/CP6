using CP6.Core.EFDbContext;
using CP6.Entity.DomainModels.Erp;
using CP6.Entity.DomainModels.Sys;
using Microsoft.EntityFrameworkCore;

namespace CP6.Crm.LegacyExit.Tests;

public class LegacyExitModelTests
{
    internal static readonly string[] Tables =
    [
        "Crm_Account", "Crm_Activity", "Crm_Collaborator", "Crm_Contact", "Crm_ErpLink",
        "Crm_IntakeConfig", "Crm_IntakeMember", "Crm_Lead", "Crm_MediaAsset", "Crm_MergeRecord",
        "Crm_Opportunity", "Crm_PageRevision", "Crm_PageTranslation", "Crm_PublicForm", "Crm_PublicRoute",
        "Crm_PublicSubmission", "Crm_Site", "Crm_SitePage", "Crm_SourceTouch", "Crm_StageHistory"
    ];
    internal static CP6Context ModelContext() => new(new DbContextOptionsBuilder<CP6Context>()
        .UseSqlServer("Server=localhost;Database=C04B_ModelOnly;Integrated Security=true;TrustServerCertificate=true").Options);

    [Fact]
    public void RuntimeDoesNotOwnLegacyBusinessTables()
    {
        using var db = ModelContext();
        var runtimeTables = db.Model.GetEntityTypes().Select(e => e.GetTableName()).ToHashSet();
        Assert.Empty(Tables.Intersect(runtimeTables));
    }

    [Fact]
    public void LegacyEntityAndStateMachineTypesAreNotShippedInProductionAssemblies()
    {
        Assert.DoesNotContain(typeof(Sys_BrowserSession).Assembly.GetTypes(),
            t => t.Namespace == "CP6.Entity.DomainModels.Crm");
        Assert.DoesNotContain(typeof(CP6Context).Assembly.GetTypes(),
            t => t.Namespace == "CP6.Core.Services.Crm");
    }

    [Fact]
    public void IdentityAndErpReferencesRemainOwnedByCore()
    {
        using var db = ModelContext();
        foreach (var type in new[] { typeof(Sys_BrowserSession), typeof(CrmIdentitySnapshot),
                     typeof(CrmServiceTokenRecord), typeof(CrmIdentityBootstrapState), typeof(BusinessPartner) })
            Assert.NotNull(db.Model.FindEntityType(type));
        Assert.NotNull(db.Model.FindEntityType(typeof(BusinessPartner))!.FindProperty("CrmAccountId"));
    }
}
