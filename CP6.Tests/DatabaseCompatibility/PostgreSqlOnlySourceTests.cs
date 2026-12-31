using System.Text.RegularExpressions;

namespace CP6.Tests.DatabaseCompatibility;

public sealed class PostgreSqlOnlySourceTests
{
    // 按已迁出的范围扩充。整目录完成后可将逐文件清单换为目录。
    private static readonly string[] Sources =
    [
        "CP6.Core/Services/Mes/MesDashboardDapperService.cs",
        "CP6.WebApi/Controllers/Sys/DashboardController.cs",
        "CP6.Core/Services/Platform/GdprService.cs",
        "CP6.Core/Services/Wf/WfServiceJobService.cs",
        "CP6.Entity/DomainModels/Wf/Wf_ApprovalBinding.cs",
        "CP6.Entity/DomainModels/Wf/Wf_Connector.cs",
        "CP6.Entity/DomainModels/Wf/Wf_FlowData.cs",
        "CP6.Entity/DomainModels/Wf/Wf_FlowDef.cs",
        "CP6.Entity/DomainModels/Wf/Wf_FlowDefVersion.cs",
        "CP6.Entity/DomainModels/Wf/Wf_FlowInstance.cs",
        "CP6.Entity/DomainModels/Wf/Wf_FlowTrigger.cs",
        "CP6.Entity/DomainModels/Wf/Wf_FormData.cs",
        "CP6.Entity/DomainModels/Wf/Wf_FormDef.cs",
        "CP6.Entity/DomainModels/Wf/Wf_FormDefVersion.cs",
        "CP6.Entity/DomainModels/Wf/Wf_FormDraft.cs",
        "CP6.Entity/DomainModels/Wf/Wf_InboxPref.cs",
        "CP6.Entity/DomainModels/Wf/Wf_Notification.cs",
        "CP6.Core/Services/Integration/DeadLetterNotifier.cs",
        "CP6.Core/Services/Sys/SecurityAuditService.cs",
        "CP6.Core/Services/CrmIdentity/CrmServiceTokenRecordStore.cs",
        "CP6.Core/Services/CrmIdentity/IdentityBootstrapService.cs",
        "CP6.WebApi/Services/CrmOidcGrantStore.cs",
        "CP6.WebApi/Services/CrmOidcGrantStore.FamilyLogout.cs",
        "CP6.WebApi/Services/CrmOidcGrantStore.SourceRetirement.cs",
        "CP6.WebApi/Services/CrmOidcGrantStore.WebFamilyLogout.cs",
        "CP6.Core/Services/Sys/RefreshTokenService.PostgreSql.cs",
        "CP6.Core/Services/Sys/RefreshTokenService.cs",
        "CP6.Core/Services/Space/Observability/SpaceAuditQueryService.cs",
        "CP6.Tests/Space/SpaceAuditLedgerTests.cs",
        "CP6.Tests/Space/SpaceAuditQueryServiceTests.cs",
        "CP6.WebApi/BackgroundServices/SpaceIntegrationEventOccurredAtUtcBackfill.cs",
        "CP6.Tests/Space/SpaceIntegrationEventOccurredAtUtcPostgreSqlTests.cs",
        "CP6.WebApi/Seed/SpaceAuditPermissionSeed.cs",
        "CP6.Space.Infrastructure/EfSpaceAiCapacityLedger.cs",
        "CP6.Space.Infrastructure/SpaceAiRunRecoveryService.cs",
        "CP6.Space.Infrastructure/SpaceAiWorkSlotQueries.cs",
        "CP6.Space.Infrastructure/EfSpaceFileSafety.cs",
        "CP6.Space.Infrastructure/EfSpaceVersionClone.cs",
        "CP6.Space.Infrastructure/SpaceCadParseService.cs",
        "CP6.Space.Infrastructure/SpaceDesignV1Service.cs",
        "CP6.Space.Infrastructure/SpaceEditLeaseService.cs",
        "CP6.Space.Infrastructure/SpaceExcelCadApplyJobStepExecutor.cs",
        "CP6.Space.Infrastructure/SpaceExcelCadApplyService.cs",
        "CP6.Space.Infrastructure/SpaceGenerationApplyStepExecutor.cs",
        "CP6.Space.Infrastructure/SpaceUnderlayHistory.cs",
        "CP6.Space.Infrastructure/SpaceResourceLocks.cs",
        "CP6.Core/Services/ErpIntegration/ErpDeliveryReplayService.cs",
        "CP6.Core/Services/ErpIntegration/ErpInboxReplayService.cs",
        "CP6.Core/Services/ErpIntegration/ErpSqlLock.cs",
        "CP6.Core/Services/ErpIntegration/ErpRequestHandler.cs",
        "CP6.WebApi/BackgroundServices/ErpOrderBridgeWorker.cs",
        "eng/crm/erp-integration-tests/ErpHandlerRelationalTests.cs",
        "eng/crm/erp-integration-tests/ErpReplaySerializationRelationalTests.cs",
        "eng/crm/erp-integration-tests/ErpReplayPostgreSqlSetup.cs",
        "CP6.Tests/ErpIntegration/ErpHttpAuthorizationTests.cs",
        "CP6.Tests/ErpIntegration/ErpBusinessPartnerOriginalPostgreSqlTests.cs",
        "CP6.Tests/ErpIntegration/IntegrationOpsPostgreSqlTests.cs",
        "CP6.Tests/ErpIntegration/ErpLegacyReplayPostgreSqlTests.cs",
        "CP6.WebApi/Controllers/Integration/ErpReplayController.cs",
        "CP6.WebApi/Controllers/Integration/ErpDeliveryReplayController.cs",
        "CP6.WebApi/Configuration/CrmIdentityConfiguration.cs",
        "CP6.WebApi/Configuration/ErpIntegrationConfiguration.cs",
        "CP6.Tests/Persistence/DatabaseModelCompatibilityTests.cs",
        "CP6.Tests/Persistence/DatabaseModelCompatibilityTests.Frozen.cs",
        "CP6.Tests/Persistence/OrderModelForeignKeyRepairTests.cs",
        "CP6.Tests/Persistence/OrderModelIndexRepairTests.cs",
        "CP6.Tests/Persistence/QuotationAuditColumnCapacityRepairTests.cs",
        "CP6.Tests/Persistence/OrderCatalogPostgreSqlTests.cs",
        "CP6.Core/Persistence/PostgreSqlManagedTextV1.cs",
        "CP6.Core/Persistence/PostgreSqlModelConfiguration.cs",
        "CP6.Core/Persistence/PostgreSqlModelExpressions.cs",
        "CP6.Persistence.PostgreSql/PostgreSqlRestoredOrderDefaultsV1.cs",
        "CP6.Core/Services/Pur/PurchaseRequestService.cs",
        "CP6.Tests/DatabaseCompatibility/PurchaseRequestRelationalTests.cs",
        "CP6.Tests/Pur/PurchaseRequestApprovalPostgreSqlTests.cs",
        "CP6.Core/Services/Wms/WmsBinConsumer.cs",
        "CP6.Tests/WmsBinConsumerRetryFenceTests.cs",
        "CP6.Space.IntegrationTests/SpaceAiCapacityPersistenceTests.cs",
        "CP6.Space.IntegrationTests/SpaceAiRetentionTests.cs",
        "CP6.Space.IntegrationTests/SpaceAiAtomicApplyPostgreSqlTests.cs",
        "CP6.Space.IntegrationTests/SpaceAiCallerPendingPostgreSqlTests.cs",
        "CP6.Space.IntegrationTests/SpaceFileSafetyPostgreSqlTests.cs",
        "CP6.Space.IntegrationTests/SpaceVersionCloneRelationalEdgeTests.cs",
        "CP6.Space.IntegrationTests/SpaceVersionClonePostgreSqlTests.FloorRecoveryTests.cs",
        "CP6.Space.IntegrationTests/SpaceVersionClonePostgreSqlTests.cs",
        "CP6.Space.IntegrationTests/SpaceCadMappingProfilePostgreSqlTests.cs",
        "CP6.Space.IntegrationTests/SpaceCadParsePostgreSqlTests.cs",
        "CP6.Space.IntegrationTests/SpaceCadProviderPostgreSqlTests.RecoveryTests.cs",
        "CP6.Space.IntegrationTests/SpaceCadProviderPostgreSqlTests.cs",
        "CP6.Space.IntegrationTests/SpaceEditLeasePostgreSqlTests.cs",
        "CP6.Space.IntegrationTests/SpaceDesignScenePostgreSqlTests.cs",
        "CP6.Space.IntegrationTests/SpaceDesignV1PostgreSqlTests.cs",
        "CP6.Space.IntegrationTests/SpaceValidationPostgreSqlTests.cs",
        "CP6.Space.IntegrationTests/SpaceExcelCadCompensationPostgreSqlTests.cs",
        "CP6.Space.IntegrationTests/SpaceExcelMappingPostgreSqlTests.cs",
        "CP6.Space.IntegrationTests/SpaceExcelPreflightPostgreSqlTests.cs",
        "CP6.Space.IntegrationTests/SpaceGenerationPersistenceTests.cs",
        "CP6.Space.IntegrationTests/SpaceRackGenerationProfilePostgreSqlTests.cs",
        "CP6.Space.IntegrationTests/SpaceExternalGrantPostgreSqlTests.cs",
        "CP6.Space.IntegrationTests/SpaceExternalOrganizationPostgreSqlTests.cs",
        "CP6.Space.IntegrationTests/SpaceExternalTenantIsolationTests.cs",
        "CP6.Space.IntegrationTests/SpaceFieldPolicyPostgreSqlTests.cs",
        "CP6.Space.IntegrationTests/SpaceJobProcessorPersistenceTests.cs",
        "CP6.Space.IntegrationTests/SpaceJobPostgreSqlTests.ClaimRecoveryTests.cs",
        "CP6.Space.IntegrationTests/SpaceJobPostgreSqlTests.cs",
        "CP6.Space.IntegrationTests/SpacePublishOrchestratorPostgreSqlTests.cs",
        "CP6.Space.IntegrationTests/SpacePublishPreviewPostgreSqlTests.cs",
        "CP6.Space.IntegrationTests/Cp6SpaceWmsAdapterPostgreSqlTests.cs",
        "CP6.Space.IntegrationTests/SpaceWmsAdoptionServiceTests.cs",
        "CP6.Tests/SpaceSqlIntegrationTests.cs",
        "CP6.Space.IntegrationTests/SpaceAssetLibraryPostgreSqlTests.cs",
        "CP6.Space.IntegrationTests/SpacePostgreSqlFactAttribute.cs",
        "CP6.Space.IntegrationTests/SpaceWorkerWriteAuthority.cs",
    ];

    [Fact]
    public void Migrated_runtime_sources_do_not_use_legacy_database()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "CP6.slnx")))
            root = root.Parent;
        Assert.NotNull(root);

        var forbidden = new Regex(
            @"\b(SqlConnection|UseSqlServer|IsSqlServer|SqlServer|Microsoft\.Data\.SqlClient|StoredProcedure|usp_GetMes\w*|SqlException|DataLength|sp_getapplock|sp_releaseapplock|" +
            @"UPDLOCK|HOLDLOCK|READPAST|ROWLOCK|NOLOCK|XLOCK|TABLOCKX?|PAGLOCK|GETDATE|GETUTCDATE|SYSDATETIME|SYSDATETIMEOFFSET|SYSUTCDATETIME|nvarchar)\b|" +
            @"\bdbo\.|\[dbo\]\.|@@SPID\b|\bsys\.(dm_exec_requests|check_constraints)\b|\bMultipleActiveResultSets\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var violations = new List<string>();
        foreach (var name in new[] { "OrderModelForeignKeyRepairSql", "OrderModelIndexRepairSql", "QuotationAuditColumnCapacityRepairSql" })
            if (File.Exists(Path.Combine(root.FullName, "CP6.Core", "Persistence", name + ".cs")))
                violations.Add($"旧修复脚本仍存在：{name}");
        foreach (var source in Sources)
        {
            var path = Path.Combine(root.FullName, source);
            var files = Directory.Exists(path) ? Directory.GetFiles(path, "*.cs", SearchOption.AllDirectories) : new[] { path };
            foreach (var file in files)
            {
                var line = 0;
                foreach (var text in File.ReadLines(file))
                {
                    line++;
                    // 仅允许宿主拒绝测试显式构造已退役的选项。
                    if (source == "CP6.Tests/ErpIntegration/ErpHttpAuthorizationTests.cs" &&
                        text.Trim() == "var retired = new DatabaseOptions(DatabaseProvider.SqlServer);") continue;
                    var match = forbidden.Match(ExcludeHistoricalInputs(source, text));
                    if (match.Success)
                        violations.Add($"{Path.GetRelativePath(root.FullName, file)}:{line} {match.Value}");
                    if (source.StartsWith("CP6.WebApi/Controllers/Integration/Erp", StringComparison.Ordinal) &&
                        Regex.IsMatch(text, @"\bSchedule(?:Result|Bridge)?Async\s*\(|if\s*\(ops is not null\)"))
                        violations.Add($"{source}:{line} 重放不可绕过运维授权");
                }
            }
        }
        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    private static string ExcludeHistoricalInputs(string source, string text)
    {
        // 仅扣除指定路径上的历史输入字面量，继续检查同一行的其他内容。
        if (source == "CP6.Tests/Persistence/DatabaseModelCompatibilityTests.cs" &&
            (text.Contains("Assert.DoesNotMatch(") || text.TrimStart().StartsWith("@\"(?i)^", StringComparison.Ordinal)))
            return text.Replace("nvarchar|nchar|datetime2|datetimeoffset|uniqueidentifier|rowversion|varbinary|bit", "")
                .Replace("LEN|ISJSON|YEAR|MONTH|ISNULL|GETDATE|SYSUTCDATETIME", "");
        if (source == "CP6.Core/Persistence/PostgreSqlModelConfiguration.cs")
            return text.Replace("\"SqlServer:Clustered\"", "").Replace("\"SqlServer:\"", "")
                .Replace("\"nvarchar\"", "").Replace("(nvarchar|varchar|nchar|char|binary|varbinary|decimal|numeric)", "");
        if (source == "CP6.Persistence.PostgreSql/PostgreSqlRestoredOrderDefaultsV1.cs")
            return text.Replace("\"CreateDate\", \"GETDATE()\", true, \"timestamp without time zone\"", "")
                .Replace("rule.Literal != \"GETDATE()\"", "").Replace("// GETDATE is evaluated", "");
        return text;
    }
}
