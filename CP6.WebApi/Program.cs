using System.Text;
using CP6.Core.BaseProvider;
using CP6.Core.EFDbContext;
using CP6.Core.Persistence;
using CP6.Core.Services;
using CP6.Entity.DomainModels;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Tokens;
using System.Data;
using CP6.Core.Utilities;
using CP6.WebApi.Filters;
using CP6.WebApi.BackgroundServices;
using CP6.WebApi.Hubs;
using Prometheus;
using CP6.Core.Services.Space.Compatibility;
using CP6.Core.Services.Space.Observability;
using CP6.Space.Application;
using CP6.Space.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

// 本地凭证覆盖（appsettings.Local.json 在 .gitignore，绝不入仓库）。
// 优先级（低→高）：appsettings.json → appsettings.{Env}.json → appsettings.Local.json → env vars → 命令行。
CP6.WebApi.Configuration.LocalJsonConfiguration.Add(builder.Configuration);

var database = DatabaseOptions.FromConfiguration(builder.Configuration);
var databaseInitializationOnly = string.Equals(builder.Configuration["Startup:Mode"],
    "DatabaseInit", StringComparison.OrdinalIgnoreCase);
CP6.WebApi.Configuration.DatabaseRuntimeSupport.EnsureSupported(database, databaseInitializationOnly);
var databaseConnection = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("ConnectionStrings:DefaultConnection is required.");
builder.Services.AddSingleton(database);
builder.Services.AddSingleton(new DatabaseConnectionFactory(database));

// 1. 注册控制器（全局注册 OperLogFilter）
if (builder.Environment.IsProduction())
    CP6.WebApi.Configuration.ProductionConfigurationValidator.Validate(builder.Configuration, database);

builder.Services.AddScoped<OperLogFilter>();
builder.Services.AddScoped<SpaceAuditActionFilter>();
builder.Services.AddScoped<SpaceDesignControlPlaneSubjectFilter>();
builder.Services.AddControllers(options =>
{
    options.Filters.AddService<OperLogFilter>();
    options.Filters.AddService<SpaceAuditActionFilter>();
    options.Filters.AddService<SpaceDesignControlPlaneSubjectFilter>(
        SpaceDesignControlPlaneSubjectFilter.OrderValue);
});
builder.Services.Configure<Microsoft.AspNetCore.Mvc.ApiBehaviorOptions>(
    options =>
    {
        var legacyFactory = options.InvalidModelStateResponseFactory;
        options.InvalidModelStateResponseFactory = context =>
        {
            if (!context.HttpContext.Request.Path.StartsWithSegments(
                    "/api/space/design/v1"))
            {
                return legacyFactory(context);
            }

            var detail = string.Join(
                "; ",
                context.ModelState
                    .SelectMany(entry => entry.Value?.Errors
                        .Select(error =>
                            $"{entry.Key}: {error.ErrorMessage}")
                        ?? [])
                    .Where(value => !string.IsNullOrWhiteSpace(value)));
            return CP6.WebApi.Middleware
                .SpaceDesignProblemDetailsMiddleware.CreateResult(
                    context.HttpContext,
                    StatusCodes.Status400BadRequest,
                    CP6.Space.Contracts.SpaceErrorCodes.RequestInvalid,
                    "The request is invalid.",
                    detail,
                    "correct-request");
        };
    });
builder.Services.AddSingleton(TimeProvider.System);
var crmOidc = builder.Configuration.GetSection("CrmOidc").Get<CP6.WebApi.Services.CrmOidcOptions>()
    ?? new CP6.WebApi.Services.CrmOidcOptions();
crmOidc.Validate(builder.Environment.IsDevelopment());
builder.Services.AddSingleton(crmOidc);
CP6.WebApi.Configuration.CrmIdentityConfiguration.AddCrmIdentityEvents(builder.Services, builder.Configuration, crmOidc, database);
CP6.WebApi.Configuration.ErpIntegrationConfiguration.AddErpIntegration(builder.Services, builder.Configuration, crmOidc, database);
builder.Services.AddSingleton<CP6.WebApi.Services.CrmOidcCrypto>();
CP6.WebApi.Configuration.ContactHistoryExportConfiguration.AddContactHistoryExport(builder.Services, builder.Configuration, crmOidc, database.Provider);
CP6.WebApi.Configuration.ActFileReferenceConfigurationV1.Register(builder.Services, builder.Configuration, crmOidc, database.Provider);
var inquirySigning = builder.Configuration.GetSection("InquiryPermissionSigning").Get<CP6.WebApi.Services.InquiryPermissionSigningOptionsV1>()
    ?? new CP6.WebApi.Services.InquiryPermissionSigningOptionsV1();
builder.Services.AddSingleton(new CP6.WebApi.Services.InquiryPermissionSigningKeyV1(inquirySigning, crmOidc));
builder.Services.AddScoped<CP6.WebApi.Services.InquiryPermissionIssuerV1>();
var inquiryServices = builder.Configuration.GetSection("InquiryServicePrincipals").Get<CP6.WebApi.Services.InquiryServicePrincipalOptionsV1>()
    ?? new CP6.WebApi.Services.InquiryServicePrincipalOptionsV1();
var inquiryRegistry = new CP6.WebApi.Services.InquiryServicePrincipalRegistryV1(inquiryServices, crmOidc);
builder.Services.AddSingleton(inquiryRegistry);
var leadMaintenance = builder.Configuration.GetSection("LeadMaintenanceContext").Get<CP6.WebApi.Services.LeadMaintenanceOptionsV1>()
    ?? new CP6.WebApi.Services.LeadMaintenanceOptionsV1();
if (leadMaintenance.Enabled && (!inquiryServices.Enabled || !inquiryServices.IdentityPublicationEnabled || !inquirySigning.Enabled))
    throw new InvalidOperationException("LEAD_MAINTENANCE_REQUIRES_CURRENT_SERVICE_IDENTITY_AND_SIGNING");
builder.Services.AddSingleton(new CP6.WebApi.Services.LeadMaintenanceTrustV1(leadMaintenance));
builder.Services.AddScoped<CP6.WebApi.Services.LeadMaintenanceContextIssuerV1>();
var accountServices = builder.Configuration.GetSection("AccountC03ServicePrincipals").Get<CP6.WebApi.Services.InquiryServicePrincipalOptionsV1>()
    ?? new CP6.WebApi.Services.InquiryServicePrincipalOptionsV1();
var accountRegistry = new CP6.WebApi.Services.AccountC03ServicePrincipalRegistryV1(accountServices, crmOidc, inquiryRegistry);
builder.Services.AddSingleton(accountRegistry);
builder.Services.AddScoped<CP6.WebApi.Services.InquiryServicePermissionIssuerV1>();
if (inquiryServices.IdentityPublicationEnabled || accountServices.IdentityPublicationEnabled)
{
    if (!CP6.WebApi.Configuration.CrmIdentityConfiguration.BindOptions(builder.Configuration).Enabled
        || database.Provider != CP6.Core.Persistence.DatabaseProvider.PostgreSql)
        throw new InvalidOperationException("C02_SERVICE_SOURCE_REQUIRES_POSTGRESQL_IDENTITY");
    if (inquiryServices.IdentityPublicationEnabled)
    {
        builder.Services.AddScoped<CP6.WebApi.Services.InquiryServiceIdentityPublisherV1>();
        builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.InquiryServiceIdentityWorkerV1>();
    }
    if (accountServices.IdentityPublicationEnabled)
    {
        builder.Services.AddScoped<CP6.WebApi.Services.AccountC03ServiceIdentityPublisher>();
        builder.Services.AddScoped<CP6.WebApi.Services.AccountC03ServiceIdentityIssuer>();
        builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.AccountC03ServiceIdentityWorker>();
    }
}
builder.Services.AddScoped<CP6.WebApi.Services.CrmOidcDirectory>();
builder.Services.AddScoped<CP6.WebApi.Services.ICrmOidcServiceDirectory>(services =>
    services.GetRequiredService<CP6.WebApi.Services.CrmOidcDirectory>());
builder.Services.AddScoped<CP6.WebApi.Services.CrmOidcServiceTokens>();
builder.Services.AddScoped<CP6.WebApi.Services.ICrmOidcGrantStore>(services =>
{
    var identity = services.GetService<CP6.Core.Services.CrmIdentity.CrmIdentityRuntime>();
    var fence = services.GetService<CP6.Core.Services.Platform.CrmInquiryTenantPauseV1>();
    var seal = identity is not null && fence is not null ? new CP6.WebApi.Services.CrmOidcFamilySealV1(database, identity, fence) : null;
    return new CP6.WebApi.Services.SqlCrmOidcGrantStore(database, databaseConnection, identity, fence, seal,
        services.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>());
});
if (database.Provider == DatabaseProvider.PostgreSql && crmOidc.Enabled &&
    builder.Configuration.GetSection("CrmInquiryTenantPause:Tenants").GetChildren().Any())
    builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.CrmOidcFamilyLogoutRecoveryWorkerV1>();
builder.Services.AddHealthChecks()
    .AddCheck(
        "self",
        () => Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Healthy(),
        tags: ["live"])
    .AddCheck<CP6.WebApi.Health.DatabaseReadinessHealthCheck>(
        "sqlserver",
        failureStatus: Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Unhealthy,
        tags: ["ready"])
    .AddCheck<CP6.WebApi.Health.DistributedCacheReadinessHealthCheck>(
        "redis",
        failureStatus: Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Unhealthy,
        tags: ["ready"]);

// 1.1 SignalR. Production Redis uses TLS through the validated connection string.
var redisConn = builder.Configuration.GetConnectionString("Redis");
var signalR = builder.Services.AddSignalR();
if (!string.IsNullOrWhiteSpace(redisConn))
{
    signalR.AddStackExchangeRedis(redisConn, options =>
    {
        options.Configuration.ChannelPrefix =
            StackExchange.Redis.RedisChannel.Literal("CP6:SignalR");
    });
}

// 2. 注册 Swagger
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    CP6.WebApi.OpenApi.SpaceDesignV1OpenApi.Configure(c);
    c.AddSecurityDefinition("Bearer", new Microsoft.OpenApi.Models.OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = Microsoft.OpenApi.Models.SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = Microsoft.OpenApi.Models.ParameterLocation.Header,
        Description = "原生客户端使用 Authorization: Bearer {accessToken}"
    });
    c.AddSecurityRequirement(new Microsoft.OpenApi.Models.OpenApiSecurityRequirement
    {
        [new Microsoft.OpenApi.Models.OpenApiSecurityScheme
        {
            Reference = new Microsoft.OpenApi.Models.OpenApiReference
            {
                Type = Microsoft.OpenApi.Models.ReferenceType.SecurityScheme,
                Id = "Bearer"
            }
        }] = Array.Empty<string>()
    });
});

// 3. 注册数据库上下文
// Space E00: configuration-backed Tenant+Site compatibility gate.
// E01 replaces only the resolver with SpaceContext; the legacy write guard remains.
builder.Services.AddSingleton<
    Microsoft.Extensions.Options.IValidateOptions<SpaceCompatibilityOptions>,
    SpaceCompatibilityOptionsValidator>();
builder.Services.AddOptions<SpaceCompatibilityOptions>()
    .Bind(builder.Configuration.GetSection(SpaceCompatibilityOptions.SectionName))
    .ValidateOnStart();
builder.Services.AddScoped<ISpaceCompatibilityGate, SpaceCompatibilityGate>();
builder.Services.AddScoped<LegacySpaceWriteGuardInterceptor>();
builder.Services.Configure<SpaceObservabilityOptions>(
    builder.Configuration.GetSection(
        SpaceObservabilityOptions.SectionName));

var coreMigrations = DatabaseMigrationProfile.For(database, DatabaseContextKind.Core);
builder.Services.AddDbContext<CP6Context>((services, options) =>
    DatabaseContextOptions.Configure(options, database, databaseConnection,
        coreMigrations.MigrationsAssembly, coreMigrations.HistoryTable, coreMigrations.HistorySchema)
        .AddInterceptors(services.GetRequiredService<LegacySpaceWriteGuardInterceptor>()));
builder.Services.AddSingleton(
    new SpaceUnderlayCalibrationOptions
    {
        MinimumValidationErrorMillimeters =
            builder.Configuration.GetValue<decimal?>(
                "Space:UnderlayCalibration:MinimumValidationErrorMillimeters")
            ?? 50m,
        RelativeValidationErrorTolerance =
            builder.Configuration.GetValue<decimal?>(
                "Space:UnderlayCalibration:RelativeValidationErrorTolerance")
            ?? 0.002m,
    });
builder.Services.AddSpaceDesignV1Persistence(
    databaseConnection, database);
builder.Services.AddScoped<ISpaceDesignWriteAuthority, CP6.WebApi.Services.SpaceDesignWriteAuthority>();
builder.Services.AddScoped<CP6.Core.Services.Space.SpacePublicationParticipant>();
builder.Services.TryAddScoped<CP6.Core.Services.Space.IPublicationApprovalSource, CP6.Core.Services.Space.UnavailablePublicationApprovalSource>();
builder.Services.AddScoped<SpacePublicationFreezeService>();
builder.Services.AddScoped<ISpaceArtifactWriteAuthority, CP6.WebApi.Services.SpaceArtifactWriteAuthority>();
var remoteCadWorker = builder.Configuration
    .GetSection(SpaceCadRemoteWorkerOptions.SectionName)
    .Get<SpaceCadRemoteWorkerOptions>();
if (remoteCadWorker?.Enabled == true)
{
    if (!Path.IsPathRooted(remoteCadWorker.ApprovalManifestPath))
    {
        remoteCadWorker.ApprovalManifestPath = Path.Combine(
            builder.Environment.ContentRootPath,
            remoteCadWorker.ApprovalManifestPath);
    }

    builder.Services.AddSpaceCadRemoteWorkerProvider(remoteCadWorker);
}

var spaceFileRoot = builder.Configuration["Space:Files:RootPath"];
if (string.IsNullOrWhiteSpace(spaceFileRoot))
{
    throw new InvalidOperationException(
        "Space:Files:RootPath is required for quarantined Space files.");
}
builder.Services.AddSpaceFileSystemStorage(
    Path.IsPathRooted(spaceFileRoot)
        ? spaceFileRoot
        : Path.Combine(builder.Environment.ContentRootPath, spaceFileRoot));

// 3.1 注册 Dapper 用的 IDbConnection（每次请求新建连接）
builder.Services.AddScoped<IDbConnection>(services =>
    services.GetRequiredService<DatabaseConnectionFactory>().Create(databaseConnection));

// 3.2 分布式缓存：生产 Redis 供权限、认证和跨副本失效共用；开发使用进程内实现。
if (!string.IsNullOrEmpty(redisConn))
{
    // 生产模式：Redis（配置了连接字符串就用 Redis）
    builder.Services.AddStackExchangeRedisCache(options =>
    {
        options.Configuration = redisConn;
        options.InstanceName = "CP6:";  // Key 前缀，区分不同应用
    });
    builder.Services.AddSingleton<CP6.WebApi.Services.INativeSsoGrantCache>(
        _ => new CP6.WebApi.Services.RedisNativeSsoGrantCache(
            redisConn,
            "CP6:"));
}
else
{
    // 开发模式：内存缓存（零配置，行为和 Redis 一致）
    builder.Services.AddDistributedMemoryCache();
    builder.Services.AddSingleton<
        CP6.WebApi.Services.INativeSsoGrantCache,
        CP6.WebApi.Services.MemoryNativeSsoGrantCache>();
}
builder.Services.AddSingleton<CacheService>();

// 3.2.1 i18n 优化 P1：DB 支持的本地化（IStringLocalizer 读 Sys_Lang，复用 CacheService）。
//  - DbStringLocalizer 可 Singleton（缓存未命中时经 IServiceScopeFactory 取 scoped DbContext）。
//  - 同时覆盖 IStringLocalizerFactory，使 IStringLocalizer<T> 也复用同一张 Sys_Lang。
builder.Services.AddLocalization();
builder.Services.AddSingleton<CP6.WebApi.Localization.DbStringLocalizer>();
builder.Services.AddSingleton<Microsoft.Extensions.Localization.IStringLocalizerFactory, CP6.WebApi.Localization.DbStringLocalizerFactory>();
builder.Services.AddSingleton<Microsoft.Extensions.Localization.IStringLocalizer>(
    sp => sp.GetRequiredService<CP6.WebApi.Localization.DbStringLocalizer>());

// 3.2.2 i18n 优化 P4：发布模式（版本化静态包导出 + manifest）。
builder.Services.AddSingleton<CP6.WebApi.Services.LangPublishService>();
builder.Services.AddScoped<CP6.WebApi.Services.LanguageEntriesV1>();
builder.Services.AddScoped<CP6.WebApi.Services.DictionaryCommandsV1>();
builder.Services.AddScoped<CP6.WebApi.Services.LanguagePublicationV1>();

// 3.3 操作日志 = Kafka 专任（高吞吐・append-only・可保留可回放的审计流）
//  - 生产者 KafkaProducerService 实现 IOperLogTransport；OperLogFilter 注入单一通道。
//  - Kafka 消费者是唯一落库担当；不可用时 Filter 降级直接写 DB。
builder.Services.AddSingleton<KafkaProducerService>();
builder.Services.AddSingleton<IOperLogTransport>(sp => sp.GetRequiredService<KafkaProducerService>());
builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.KafkaOperLogConsumer>();

// 审计清理按租户和保留类的已批准策略执行。
builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.OperLogCleanupService>();
builder.Services.AddSingleton(builder.Configuration.GetSection("JobRetention").Get<CP6.Core.Services.Sys.JobRetentionSourceV1>() ?? new());
builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.WmsScanRetentionCleanupService>();

// 3.4 RabbitMQ = 业务事件通知/告警 专任（低频・确实配信・可路由可重试）
//  - RabbitMQService 实现 INotificationPublisher（出荷完了・棚卸差異 等业务事件）。
//  - NotificationConsumer 消费 cp6.notification → SignalR(NotifyHub) fanout，可扩展邮件/Webhook。
builder.Services.AddSingleton<RabbitMQService>();
builder.Services.AddSingleton<INotificationPublisher>(sp => sp.GetRequiredService<RabbitMQService>());
builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.NotificationConsumer>();

// 4. 注册仓储和服务（依赖注入）
builder.Services.AddScoped(typeof(IRepository<>), typeof(RepositoryBase<>));

// 4.0 PUB 章00 组织模型
builder.Services.AddScoped<CP6.Core.Services.Sys.IDeptService, CP6.Core.Services.Sys.DeptService>();

// 4.0a OA(Wf) 阶段1 运行时
builder.Services.AddScoped<CP6.Core.Services.Wf.IApproverResolver, CP6.Core.Services.Wf.ApproverResolver>(); // 章01 审批人解析（消费 PUB 组织）
builder.Services.AddScoped<CP6.Core.Services.Wf.IApprovalStagePlanner, CP6.Core.Services.Wf.ApprovalStagePlanner>(); // 串簽 T2 档展平服务
builder.Services.AddScoped<CP6.Core.Services.Wf.IApproverMapService, CP6.Core.Services.Wf.ApproverMapService>(); // ②b 审批人映射维护
builder.Services.AddScoped<CP6.Core.Services.Wf.IFormService, CP6.Core.Services.Wf.FormService>();           // 章02 表单引擎（JSON 列 + 服务端 schema 复核）
builder.Services.AddScoped<CP6.Core.Services.Wf.IDefinitionVersionResolver, CP6.Core.Services.Wf.DefinitionVersionResolver>();
builder.Services.AddScoped<CP6.Core.Services.Wf.IFlowFormCompatibilityValidator, CP6.Core.Services.Wf.FlowFormCompatibilityValidator>();
builder.Services.Configure<CP6.Core.Services.Oa.OaConnectorControlOptionsV1>(builder.Configuration.GetSection("OaConnectorControl"));
builder.Services.AddScoped(sp => new CP6.Core.Services.Oa.ConnectorVersionControlService(
    sp.GetRequiredService<CP6Context>(), sp.GetRequiredService<IHttpContextAccessor>(),
    sp.GetRequiredService<CP6.Core.Services.Sys.ScopeAuthorizationFenceV1>(),
    sp.GetRequiredService<CP6.Core.Services.Wf.FlowAuthoringOwnerV2>(),
    async ct =>
    {
        try { return await CP6.WebApi.Services.IamAdministrationHttpV1.CurrentActor(sp.GetRequiredService<IHttpContextAccessor>().HttpContext!, ct); }
        catch (CP6.Core.Services.Sys.IamAdministrationExceptionV1 e)
        { throw new CP6.Core.Services.Sys.ScopeAuthorizationExceptionV1(e.Message,e.Status,e); }
    },sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<CP6.Core.Services.Oa.OaConnectorControlOptionsV1>>(),
    sp.GetServices<CP6.Core.Services.Oa.IConnectorDispatchAdmissionV1>(),sp.GetServices<CP6.Core.Services.Oa.ITriggerRegistrationAuthorityV1>()));
builder.Services.AddScoped<CP6.Core.Services.Wf.FlowEngine>();                                                // 章03 流程引擎状态机（会签/条件/幂等）；WfServiceJobService ctor 注入具体类型（internal Resume/FailServiceTokenAsync 不在接口上）
builder.Services.AddScoped<CP6.Core.Services.Wf.IFlowEngine>(sp => sp.GetRequiredService<CP6.Core.Services.Wf.FlowEngine>()); // 接口与具体类共享同一 scoped 实例
builder.Services.AddScoped<CP6.Core.Services.Wf.IFlowTriggerService, CP6.Core.Services.Wf.FlowTriggerService>(); // 事件触发 start：三入口单一出口（D2）
builder.Services.AddScoped<CP6.Core.Services.Wf.IFlowTriggerAdminService, CP6.Core.Services.Wf.FlowTriggerAdminService>(); // E-T1 触发器管理后端（CRUD/启停/手动试发/流水/key 重置/cron 预览）
builder.Services.AddScoped<CP6.Core.Services.Wf.INodeHandler, CP6.Core.Services.Wf.StartNodeHandler>();      // WFS T4 节点处理器：开始
builder.Services.AddScoped<CP6.Core.Services.Wf.INodeHandler, CP6.Core.Services.Wf.ApprovalNodeHandler>();   // WFS T4 节点处理器：审批
builder.Services.AddScoped<CP6.Core.Services.Wf.INodeHandler, CP6.Core.Services.Wf.EndNodeHandler>();        // WFS T4 节点处理器：结束
builder.Services.AddScoped<CP6.Core.Services.Wf.INodeHandler, CP6.Core.Services.Wf.ParallelSplitNodeHandler>(); // WFS T5 节点处理器：并行分叉
builder.Services.AddScoped<CP6.Core.Services.Wf.INodeHandler, CP6.Core.Services.Wf.ParallelJoinNodeHandler>();  // WFS T5 节点处理器：并行汇聚
builder.Services.AddScoped<CP6.Core.Services.Wf.INodeHandler, CP6.Core.Services.Wf.ServiceTaskNodeHandler>();    // WFS A-T6 节点处理器：服务任务（注入 IEnumerable<IServiceTaskExecutor>，未注册时为空）
builder.Services.AddScoped<CP6.Core.Services.Wf.INodeHandler, CP6.Core.Services.Wf.InclusiveSplitNodeHandler>();  // hardening A-T3 节点处理器：包容分叉
builder.Services.AddScoped<CP6.Core.Services.Wf.INodeHandler, CP6.Core.Services.Wf.InclusiveJoinNodeHandler>();   // hardening A-T3 节点处理器：包容汇聚
builder.Services.AddScoped<CP6.Core.Services.Wf.INodeHandler>(sp => new CP6.Core.Services.Wf.SubFlowNodeHandler(
    sp.GetRequiredService<IConfiguration>().GetValue<int?>("Wfs:SubFlowMaxInstances")));   // 子流程 B-T1 节点处理器（N 上限可配，缺省 100）
builder.Services.AddScoped<CP6.Core.Services.Wf.IFlowDefService, CP6.Core.Services.Wf.FlowDefService>();     // 章03/04 流程定义 + 实例详情查询
builder.Services.AddScoped<CP6.Core.Services.Wf.FlowDraftOwnerV1>();
builder.Services.AddScoped(sp => new CP6.Core.Services.Oa.ApprovalBindingOwnerV2(
    sp.GetRequiredService<CP6Context>(), sp.GetRequiredService<IHttpContextAccessor>(),
    sp.GetRequiredService<CP6.Core.Services.Sys.ScopeAuthorizationFenceV1>(), async ct =>
    {
        try { return await CP6.WebApi.Services.IamAdministrationHttpV1.CurrentActor(sp.GetRequiredService<IHttpContextAccessor>().HttpContext!, ct); }
        catch (CP6.Core.Services.Sys.IamAdministrationExceptionV1 e)
        { throw new CP6.Core.Services.Sys.ScopeAuthorizationExceptionV1(e.Message, e.Status, e); }
    }, sp.GetRequiredService<CP6.Core.Services.Wf.FlowAuthoringOwnerV2>()));
builder.Services.AddScoped(sp => new CP6.Core.Services.Wf.FlowAuthoringOwnerV2(
    sp.GetRequiredService<CP6Context>(), sp.GetRequiredService<IHttpContextAccessor>(),
    sp.GetRequiredService<CP6.Core.Services.Sys.ScopeAuthorizationFenceV1>(), async ct =>
    {
        try { return await CP6.WebApi.Services.IamAdministrationHttpV1.CurrentActor(sp.GetRequiredService<IHttpContextAccessor>().HttpContext!, ct); }
        catch (CP6.Core.Services.Sys.IamAdministrationExceptionV1 e)
        { throw new CP6.Core.Services.Sys.ScopeAuthorizationExceptionV1(e.Message, e.Status, e); }
    }, sp.GetServices<CP6.Core.Services.Wf.IServiceTaskExecutor>(), sp.GetServices<CP6.Core.Services.Wf.IWfConnector>()));
builder.Services.AddScoped(sp => new CP6.Core.Services.Wf.FormAuthoringOwnerV2(
    sp.GetRequiredService<CP6Context>(), sp.GetRequiredService<IHttpContextAccessor>(),
    sp.GetRequiredService<CP6.Core.Services.Sys.ScopeAuthorizationFenceV1>(), async ct =>
    {
        try { return await CP6.WebApi.Services.IamAdministrationHttpV1.CurrentActor(sp.GetRequiredService<IHttpContextAccessor>().HttpContext!, ct); }
        catch (CP6.Core.Services.Sys.IamAdministrationExceptionV1 e)
        { throw new CP6.Core.Services.Sys.ScopeAuthorizationExceptionV1(e.Message, e.Status, e); }
    }));
builder.Services.AddScoped<CP6.Core.Services.Wf.IWfNotifier, CP6.WebApi.Services.PersistentWfNotifier>();     // 事务内仅写通知 outbox；提交后由 worker 定向推送/发邮件
builder.Services.AddScoped(sp => new CP6.Core.Services.Oa.PersonalFormOwnerV2(
    sp.GetRequiredService<CP6Context>(), sp.GetRequiredService<IHttpContextAccessor>(),
    sp.GetRequiredService<CP6.Core.Services.Sys.ScopeAuthorizationFenceV1>(), async ct =>
    {
        try { return await CP6.WebApi.Services.IamAdministrationHttpV1.CurrentActor(sp.GetRequiredService<IHttpContextAccessor>().HttpContext!, ct); }
        catch (CP6.Core.Services.Sys.IamAdministrationExceptionV1 e)
        { throw new CP6.Core.Services.Sys.ScopeAuthorizationExceptionV1(e.Message, e.Status, e); }
    }, sp.GetRequiredService<CP6.Core.Services.Wf.FlowAuthoringOwnerV2>(),sp.GetRequiredService<CP6.Core.Services.Pub.FormFileContentV2>()));
builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.WfNotificationDispatchWorker>();
builder.Services.AddScoped<CP6.Core.Services.Oa.FormFieldDispositionOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Wf.ITaskCenterService, CP6.Core.Services.Wf.TaskCenterService>(); // 章04 待办中心（待办/我的申请/撤回）

// 4.0b OA(Wf) 阶段2 集成（章05 ★）：业务接入 OA 的同步回调
builder.Services.AddScoped<CP6.Core.Services.Wf.IApprovalService, CP6.Core.Services.Wf.ApprovalService>();      // 章05 §2 业务侧入口（按绑定起流程/防重/状态）
builder.Services.AddScoped<CP6.Core.Services.Wf.ApprovalDispatcher>();                                          // 章05 §4 终态分发（注入所有 IApprovalCallback）
builder.Services.AddScoped<CP6.Core.Services.Wf.IApprovalCallback, CP6.Core.Services.Fin.JournalApprovalCallback>(); // 章05 §7 财务凭证示范回调（兑现 MVP）
builder.Services.AddScoped<CP6.Core.Services.Wf.IApprovalCallback, CP6.Core.Services.Fin.BudgetApprovalCallback>(); // A5 §8 预算版本审批回调（通过→自动激活/驳回→可重编）
builder.Services.AddScoped<CP6.Core.Services.Wf.IApprovalCallback, CP6.Core.Services.Pur.PoApprovalCallback>(); // 采购 PO 审批回调（通过→Confirmed/驳回→Draft）
builder.Services.AddScoped<CP6.Core.Services.Wf.IApprovalCallback, CP6.Core.Services.Pur.PrApprovalCallback>(); // 采购 PR 审批回调（通过→Approved/驳回→Draft）
builder.Services.AddScoped<CP6.Core.Services.Wf.IApprovalCallback, CP6.Core.Services.Wms.WmsFeatureFlagApprovalCallback>();
builder.Services.AddScoped<CP6.Core.Services.Fin.IBudgetService, CP6.Core.Services.Fin.BudgetService>();            // A5 预算方案/版本 CRUD + 送审 + OA 回调
builder.Services.AddScoped<CP6.Core.Services.Fin.BudgetDraftOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Fin.IBudgetLineService, CP6.Core.Services.Fin.BudgetLineService>();    // A5 预算行 Upsert/Delete + Excel 导入
builder.Services.AddScoped<CP6.Core.Services.Fin.IBudgetReportService, CP6.Core.Services.Fin.BudgetReportService>(); // A5 预算 vs 实际报告 + 预控预检
builder.Services.AddScoped<CP6.Core.Services.Fin.FinSequenceService>();                                             // A5 BudgetService ctor 注入具体类型（已注册接口；此处补具体类使 DI 可直接解析）

// 4.0c OA(Wf) 阶段3 高级流程（章07）：超时扫描 + Worker（退回/加签/委派为 FlowEngine 自带方法）
builder.Services.AddScoped<CP6.Core.Services.Wf.IWfTimeoutService, CP6.Core.Services.Wf.WfTimeoutService>();    // 章07 §4 超时扫描（remind/approve/reject/escalate）
builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.WfTimeoutScanWorker>();                         // 章07 §4 超时扫描 Worker（周期扫到期待办，v1 单实例）
builder.Services.AddScoped<CP6.Core.Services.Wf.IWfServiceJobService, CP6.Core.Services.Wf.WfServiceJobService>();  // B-T2 服务任务异步底座扫描服务（spec §4.1）
builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.WfServiceJobScanWorker>();                          // B-T2 服务任务扫描 Worker（20s 周期，lease 抢占，v1 单实例）
builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.WfTriggerWorker>();                                 // B-T3 事件触发 start：timer 扫描（30s 周期，RowVersion+占坑抢占，无 lease）
builder.Services.AddScoped<CP6.Core.Services.Wf.IWfCleanupService, CP6.Core.Services.Wf.WfCleanupService>();        // C-T1 终态 job/流水清理服务（保留期 180 天硬删终态，在途/占坑永不清，老化告警）
builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.WfServiceJobCleanupWorker>();                       // C-T1 终态清理 Worker（每日 03:00 UTC 一轮，逐租户，幂等窗口=保留期）
// C-T1 服务任务执行器 + 连接器（IHttpClientFactory 已由下方 AddHttpClient("sso") 注册，真连接器可直接注入）
// D-T1 解析改造：WebApiExecutor 注入 TenantConnectorResolver（先租户表 Wf_Connector Enabled 行 → DbWfConnector，
//   未命中回落 app 级 IWfConnector 字典）。app 级注册（EchoConnector 等）零改动，进 resolver 兜底字典。
builder.Services.AddScoped<CP6.Core.Services.Oa.ConnectorControlRuntimeV1>();
builder.Services.AddScoped<CP6.Core.Services.Wf.Executors.TenantConnectorResolver>(sp =>
    new CP6.Core.Services.Wf.Executors.TenantConnectorResolver(
        sp.GetRequiredService<CP6.Core.EFDbContext.CP6Context>(),
        sp.GetServices<CP6.Core.Services.Wf.IWfConnector>(),           // app 级注册（EchoConnector 等）
        sp.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>(),
        sp.GetRequiredService<System.Net.Http.IHttpClientFactory>()));
builder.Services.AddScoped<CP6.Core.Services.Wf.IServiceTaskExecutor>(sp =>
    new CP6.Core.Services.Wf.Executors.WebApiExecutor(
        sp.GetRequiredService<CP6.Core.Services.Wf.Executors.TenantConnectorResolver>(),
        sp.GetRequiredService<CP6.Core.Services.Oa.ConnectorControlRuntimeV1>()));
builder.Services.AddScoped<CP6.Core.Services.Wf.IWfConnector, CP6.Core.Services.Wf.Executors.EchoConnector>();          // C-T1 样例 erpEcho 连接器（QA/demo echo，真实 HTTP 连接器按需追加）
// D-T1 连接器管理服务（DataProtection 加密写 purpose="Wfs.Connector.Auth" + 掩码读 + E-WF-028；租约与 WfServiceJobService 同源）
builder.Services.AddScoped<CP6.Core.Services.Wf.IWfConnectorService>(sp =>
    new CP6.Core.Services.Wf.WfConnectorService(
        sp.GetRequiredService<CP6.Core.EFDbContext.CP6Context>(),
        sp.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>(),
        sp.GetRequiredService<CP6.Core.Services.Wf.WfsInfraOptions>(),
        (int)CP6.Core.Services.Wf.WfServiceJobService.LeaseDuration.TotalSeconds));
builder.Services.AddScoped<CP6.Core.Services.Wf.IServiceTaskExecutor, CP6.Core.Services.Wf.Executors.SampleDataWritebackExecutor>(); // C-T2 样例 dataWriteback 执行器（设计器可见，黄金模板；纯计算回写，不落库）
// A-T2 引擎基建①：工作日历纯查询服务 + WFS infra 配置（绑 Wfs 段，FireHour/保留期/时区）
builder.Services.AddSingleton(builder.Configuration.GetSection("Wfs").Get<CP6.Core.Services.Wf.WfsInfraOptions>()
    ?? new CP6.Core.Services.Wf.WfsInfraOptions());
builder.Services.AddScoped<CP6.Core.Services.Wf.IWorkdayCalculator, CP6.Core.Services.Wf.WorkdayCalculator>();
builder.Services.AddScoped<CP6.Core.Services.Wf.ITenantClock, CP6.Core.Services.Wf.TenantClock>(); // E-T2 租户时区源（workdays/untilDate 本地时刻解释；Sys_Tenant.TimeZoneId→Wfs:DefaultTimeZone→服务器本地）
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<CP6.Core.Services.Wf.IWorkCalendarService, CP6.Core.Services.Wf.WorkCalendarService>(); // A-T4 年历管理页后端（例外表 CRUD/空态导入日本假日）
builder.Services.AddScoped<CP6.Core.Services.Oa.VersionedWorkCalendarV1>();

// 4.0d OA 电子表单信箱（Phase B，消费 Wf 引擎）
builder.Services.AddScoped<CP6.Core.Services.Oa.IForecastService, CP6.Core.Services.Oa.ForecastService>();
builder.Services.AddScoped<CP6.Core.Services.Oa.IInboxService, CP6.Core.Services.Oa.InboxService>();
builder.Services.AddScoped<CP6.Core.Services.Oa.IOaInstanceAccessService, CP6.Core.Services.Oa.OaInstanceAccessService>();
builder.Services.AddScoped<CP6.Core.Services.Oa.IFormFieldProjectionService, CP6.Core.Services.Oa.FormFieldProjectionService>();
builder.Services.AddScoped<CP6.Core.Services.Oa.ITaskDecisionService, CP6.Core.Services.Oa.TaskDecisionService>();
builder.Services.AddScoped<CP6.Core.Services.Oa.IApprovalPanelService, CP6.Core.Services.Oa.ApprovalPanelService>();
builder.Services.AddScoped<CP6.Core.Services.Oa.IApprovalBusinessAccessAuthorizer, CP6.Core.Services.Pur.PurchaseRequestApprovalAccessAuthorizer>();
builder.Services.AddScoped<CP6.Core.Services.Oa.IOaP0MigrationService, CP6.Core.Services.Oa.OaP0MigrationService>();
builder.Services.AddScoped<CP6.Core.Services.Oa.IFlowAdminService, CP6.Core.Services.Oa.FlowAdminService>();

// 4.0e OA 信箱进阶（Phase C）
builder.Services.AddScoped<CP6.Core.Services.Oa.IDelegateService, CP6.Core.Services.Oa.DelegateService>();
builder.Services.AddScoped<CP6.Core.Services.Oa.IFavoriteService, CP6.Core.Services.Oa.FavoriteService>();
builder.Services.AddScoped<CP6.Core.Services.Oa.ICatalogService, CP6.Core.Services.Oa.CatalogService>();
builder.Services.AddScoped<CP6.Core.Services.Oa.IPrefService, CP6.Core.Services.Oa.PrefService>();
builder.Services.AddScoped<CP6.Core.Services.Oa.WorkflowNotificationPreferencesV1>();
builder.Services.AddScoped<CP6.Core.Services.Oa.WorkflowNotificationInboxV1>();
builder.Services.AddScoped<CP6.Core.Services.Oa.INotificationService, CP6.Core.Services.Oa.NotificationService>(); // Phase D-1 N-T2 站内通知服务（PersistentWfNotifier + NotificationController 依赖）

// 4.0f OA 流程设计器（Phase C′）
builder.Services.AddScoped<CP6.Core.Services.Oa.IDesignerService, CP6.Core.Services.Oa.DesignerService>();

// 4.0.2 财务（Fin）章01 总账内核
builder.Services.AddScoped<CP6.Core.Services.Fin.IGlAccountService, CP6.Core.Services.Fin.GlAccountService>(); // 章01 §3 会计科目 + 多国别模板包
builder.Services.AddScoped<CP6.Core.Services.Fin.IFinSequenceService, CP6.Core.Services.Fin.FinSequenceService>(); // 章01 §4 凭证采番（GL-yyyy-MM-NNNNN）
builder.Services.AddScoped<CP6.Core.Services.Fin.IFiscalPeriodService, CP6.Core.Services.Fin.FiscalPeriodService>(); // 章02 §1 会计期间（财年起始月可配）
builder.Services.AddScoped<CP6.Core.Services.Fin.IJournalEntryService, CP6.Core.Services.Fin.JournalEntryService>(); // 章01 §5/§6 凭证：借贷恒等+maker-checker+红冲
builder.Services.AddScoped<CP6.Core.Services.Fin.GlSourceApplication>();
builder.Services.AddScoped<CP6.Core.Services.Fin.ArSourceReader>();
builder.Services.AddScoped<CP6.Core.Services.Fin.IArSourceReader>(sp => sp.GetRequiredService<CP6.Core.Services.Fin.ArSourceReader>());
builder.Services.AddScoped<CP6.Core.Services.Fin.IGlSourceOriginalOwnerV1>(sp => sp.GetRequiredService<CP6.Core.Services.Fin.ArSourceReader>());
builder.Services.AddScoped<CP6.Core.Services.Fin.ITrialBalanceService, CP6.Core.Services.Fin.TrialBalanceService>(); // 章02 §2 三栏试算平衡表
builder.Services.AddScoped<CP6.Core.Services.Fin.IBalanceSheetService, CP6.Core.Services.Fin.BalanceSheetService>(); // 章08 §2 资产负债表（期末余额重组,复用试算表）
builder.Services.AddScoped<CP6.Core.Services.Fin.IIncomeStatementService, CP6.Core.Services.Fin.IncomeStatementService>(); // 章08 §3 损益表（本期发生）
builder.Services.AddScoped<CP6.Core.Services.Fin.IFxRevaluationService, CP6.Core.Services.Fin.FxRevaluationService>(); // 章07 §4 期末未实现汇兑重估（结账前跑+下期初冲回）
builder.Services.AddSingleton<CP6.Core.Services.Fin.IDepreciationCalculator, CP6.Core.Services.Fin.DepreciationCalculator>(); // A3 §3.1 折旧引擎纯函数四法
builder.Services.AddScoped<CP6.Core.Services.Fin.IAssetDepreciationService, CP6.Core.Services.Fin.AssetDepreciationService>(); // A3 §3.2 资产折旧服务（三路：手动/Worker/结账钩子）
builder.Services.AddScoped<CP6.Core.Services.Fin.IAssetDisposalService, CP6.Core.Services.Fin.AssetDisposalService>(); // A3 §4 资产处置服务（出售/报废/转让/盘亏，经清理科目结转）
builder.Services.AddScoped<CP6.Core.Services.Fin.IBankStatementImporter, CP6.Core.Services.Fin.BankStatementImporter>(); // A4 §3.6 CSV/Excel 导入解析器
builder.Services.AddScoped<CP6.Core.Services.Fin.IBankStatementService, CP6.Core.Services.Fin.BankStatementService>(); // A4 §2.5/§3.6 对账会话+导入+Profile CRUD
builder.Services.AddScoped<CP6.Core.Services.Fin.IBankReconService, CP6.Core.Services.Fin.BankReconService>(); // A4 §4.2/§4.6 候选来源+撮合引擎
CP6.Core.Services.Fin.FundsEvidenceAdapters.BankFundsVerificationV1.Register(builder.Services);
CP6.WebApi.Seed.FundsEvidencePermissionSeed.RegisterCatalog();
builder.Services.AddScoped<CP6.Core.Services.Fin.IPeriodCloseService, CP6.Core.Services.Fin.PeriodCloseService>(); // 章02 §3 月结/锁期/反结账（结账前调用汇兑重估）
builder.Services.AddScoped<CP6.Core.Services.Fin.IAutoVoucherEngine, CP6.Core.Services.Fin.AutoVoucherEngine>(); // 章05 自动凭证引擎（规则即数据→AutoPost）
builder.Services.AddScoped<CP6.Core.Services.Fin.IApInvoiceService, CP6.Core.Services.Fin.ApInvoiceService>(); // 章03 §3① 应付发票录入+过账
builder.Services.AddScoped<CP6.Core.Services.Fin.IPaymentService, CP6.Core.Services.Fin.PaymentService>(); // 章03 §3② 付款+预付+撤销
builder.Services.AddScoped<CP6.Core.Services.Fin.IApSettlementService, CP6.Core.Services.Fin.ApSettlementService>(); // 章03 §3③/§4 核销+尾差+汇差
builder.Services.AddScoped<CP6.Core.Services.Fin.IApReconcileService, CP6.Core.Services.Fin.ApReconcileService>(); // 章03 §4 子账↔GL 勾稽
builder.Services.AddScoped<CP6.Core.Services.Fin.IApAgingService, CP6.Core.Services.Fin.ApAgingService>(); // 章03 §5 应付账龄
builder.Services.AddScoped<CP6.Core.Services.Fin.IApMasterService, CP6.Core.Services.Fin.ApMasterService>(); // 章03 银行账户/税码主数据
builder.Services.AddScoped<CP6.Core.Services.Fin.IArInvoiceService, CP6.Core.Services.Fin.ArInvoiceService>(); // 章04 §2 应收发票+出货自动开票+双凭证+销售红字
builder.Services.AddScoped<CP6.Core.Services.Fin.IReceiptService, CP6.Core.Services.Fin.ReceiptService>(); // 章04 §3 收款+预收+撤销
builder.Services.AddScoped<CP6.Core.Services.Fin.IArSettlementService, CP6.Core.Services.Fin.ArSettlementService>(); // 章04 §3 应收核销+尾差+汇差
builder.Services.AddScoped<CP6.Core.Services.Fin.IArReconcileService, CP6.Core.Services.Fin.ArReconcileService>(); // 章04 §3 子账↔GL 勾稽
builder.Services.AddScoped(sp => new CP6.Core.Services.Fin.ManufacturingFinanceScopeV1(sp.GetRequiredService<CP6Context>(),
    builder.Configuration["FinanceCosting:EnvironmentId"]));
builder.Services.AddScoped<CP6.Core.Services.Fin.GlAccountWorkflowOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Fin.FxPublicationOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Fin.ManufacturingRateOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Fin.ManufacturingQualificationOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Fin.ManufacturingCostCenterOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Fin.ManufacturingStandardBasisOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Fin.ManufacturingStandardDocumentOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Fin.ManufacturingCostMasterOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Fin.CostPolicySourcesV1>();
builder.Services.AddScoped<CP6.Core.Services.Fin.FinancePolicyOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Fin.ICostPolicyExternalSourceV1>(provider => provider.GetRequiredService<CP6.Core.Services.Fin.FinancePolicyOwnerV1>());
builder.Services.AddScoped<CP6.Core.Services.Fin.IGlAccountingPolicyOwnerV1>(provider => provider.GetRequiredService<CP6.Core.Services.Fin.FinancePolicyOwnerV1>());
builder.Services.AddScoped<CP6.Core.Services.Fin.FinanceCostCommandQueryOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Fin.ManufacturingCostMaintenanceV1>();
builder.Services.AddScoped<CP6.Core.Services.Fin.ICostCollectService, CP6.Core.Services.Fin.CostCollectService>(); // 章06 成本归集（料吃MES真实消耗×BOM单价+工费标准估算）
builder.Services.AddScoped<CP6.Core.Services.Fin.ICostSettleService, CP6.Core.Services.Fin.CostSettleService>(); // 章06 完工结转（料工费→WIP→FG凭证+FG单位成本）
builder.Services.AddScoped<CP6.Core.Services.Fin.IFinReconciliationService, CP6.Core.Services.Fin.FinReconciliationService>(); // 章10 §5 每日对账（AP/AR子账↔GL+试算平衡）
builder.Services.AddScoped<CP6.Core.Services.Fin.IArAgingService, CP6.Core.Services.Fin.ArAgingService>(); // 章04 §3 应收账龄
builder.Services.AddScoped<CP6.Core.Services.Fin.ICreditControlService, CP6.Core.Services.Fin.CreditControlService>(); // 章04 §3 信用控制（出货前反向约束）
builder.Services.AddScoped<CP6.Core.Services.Fin.CreditGlRegistryV1>();
builder.Services.AddScoped<CP6.Core.Services.Fin.CreditPolicyOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Fin.CreditExposureOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Fin.SalesCreditParticipant>();
builder.Services.AddScoped<CP6.Core.Services.Fin.SalesExposureReductionParticipant>();
builder.Services.AddScoped<CP6.Core.Services.Fin.FinArFinalPostParticipant>();
builder.Services.AddScoped<CP6.Core.Services.Integration.IFinBridgeHook, CP6.Core.Services.Fin.FinBridgeHook>(); // F2-D4 出货→AR 自动开票/红冲（Phase6 桥，WMS|FIN 路由）
// F1 波0 Task 0.2：库存移动→Fin 自动过账桥（采购入库/盘盈亏/报废，VoucherSource.Inventory）。
// appsettings.json の StockFinBridge:Enabled で切替（既定 true）。false の場合は no-op に置換。
var stockFinBridgeEnabled = builder.Configuration.GetValue<bool?>("StockFinBridge:Enabled") ?? true;
if (stockFinBridgeEnabled)
{
    builder.Services.AddScoped<CP6.Core.Services.Integration.IStockFinBridge, CP6.Core.Services.Fin.StockFinBridge>();
}
else
{
    builder.Services.AddScoped<CP6.Core.Services.Integration.IStockFinBridge, CP6.Core.Services.Integration.NoOpStockFinBridge>();
}
builder.Services.AddScoped<CP6.Core.Services.Fin.IFinAp>(sp => (CP6.Core.Services.Fin.IFinAp)sp.GetRequiredService<CP6.Core.Services.Fin.IApInvoiceService>()); // F2-D3 采购对外契约（同一 ApInvoiceService 实例）

// 4.0.3 采购（Pur）MVP 章01~04：主数据→PO→收货→三单匹配→自动建应付（补全财务 AP 前置）
builder.Services.AddScoped<CP6.Core.Services.Pur.ISupplierPriceService, CP6.Core.Services.Pur.SupplierPriceService>(); // 章01 §3/§4 采购价表 + 阶梯带价
builder.Services.AddScoped<CP6.Core.Services.Pur.Contracts.IApprovalService, CP6.Core.Services.Pur.Contracts.ApprovalServiceAdapter>(); // P-D1 审批适配器（真实；PR/PO 经 Wf.IApprovalService 起 OA 流程，无绑定兜底自动放行）
builder.Services.AddScoped<CP6.Core.Services.Pur.IPurchaseOrderService, CP6.Core.Services.Pur.PurchaseOrderService>(); // 章02 PO 建单带出 + 派生状态机 + 送审
builder.Services.AddScoped<CP6.Core.Services.Pur.Contracts.IWmsReceiveService, CP6.Core.Services.Pur.Contracts.WmsReceiveServiceAdapter>(); // P-D1 WMS 入库适配器（真实；GR 收货委托 InboundService 完整入库流程，库存真增加，PoNo 钩子）
builder.Services.AddScoped<CP6.Core.Services.Pur.Contracts.IWmsQcQuery, CP6.Core.Services.Pur.Contracts.WmsQcQueryAdapter>(); // P-D1 WMS 检收适配器（真实；按 InboundNo 查 QcInspection 判定，无记录→全合格保持桩语义）
builder.Services.AddScoped<CP6.Core.Services.Pur.IGoodsReceiptService, CP6.Core.Services.Pur.GoodsReceiptService>(); // 章03 双基准收货 + 委托入库 + 回写三累计锚
CP6.Core.Services.Pur.GoodsReceiptProviderV1.Register(builder.Services);
builder.Services.Configure<CP6.Core.Services.Pur.GrResumeOptionsV1>(builder.Configuration.GetSection("GoodsReceiptResume"));
builder.Services.AddScoped<CP6.Core.Services.Pur.Contracts.IFinApService, CP6.Core.Services.Pur.Contracts.FinApServiceAdapter>(); // 章04 建应付适配器（委托财务 IFinAp，借方按 GL 角色 INVENTORY）
builder.Services.AddScoped<CP6.Core.Services.Pur.IThreeWayMatchService, CP6.Core.Services.Pur.ThreeWayMatchService>(); // 章04 ★三单匹配→自动建应付/挂起
builder.Services.AddScoped<CP6.Core.Services.Pur.IPrGenerationService, CP6.Core.Services.Pur.PrGenerationService>(); // 章05 采购申请 PR 需求驱动生成（缺料反流/工单 BOM 缺料）
builder.Services.AddScoped<CP6.Core.Services.Pur.PurchaseRequestSourceOwner>();
builder.Services.AddScoped<CP6.Core.Services.Pur.RfqRevisionOwner>();
builder.Services.AddScoped<CP6.Core.Services.Pur.PurchaseOrderCommercialOwner>();
builder.Services.AddScoped<Func<CP6.Core.Services.Pur.PurchaseOrderCommercialOwner>>(sp =>
    () => sp.GetRequiredService<CP6.Core.Services.Pur.PurchaseOrderCommercialOwner>());
builder.Services.AddScoped<CP6.Core.Services.Pur.IPurchaseRequestService, CP6.Core.Services.Pur.PurchaseRequestService>(); // 章05 §4/§5 PR 手工建单 + 送审 + PR→PO 按建议供应商分组转单
builder.Services.AddScoped<CP6.Core.Services.Pur.IRfqService, CP6.Core.Services.Pur.RfqService>(); // 章06 §2/§3 询价 RFQ 从 PR 发起 + 邀供应商 + 收报价
builder.Services.AddScoped<CP6.Core.Services.Pur.Contracts.IWmsIssueService, CP6.Core.Services.Pur.Contracts.WmsIssueServiceAdapter>(); // P2-D3 WMS 出库适配器（真实；外注支給材委托 IStockMovementService OUT 扣减，RelatedType=SUBCONTRACT，库存不足→E-PUR-080）
builder.Services.AddScoped<CP6.Core.Services.Pur.Contracts.IFinCostService, CP6.Core.Services.Pur.Contracts.FinCostServiceAdapter>(); // P2-D2 财务成本入账适配器（真实；外注成品成本经 IAutoVoucherEngine 规则 Subcontract.CostPosted 借FG贷INVENTORY，零重复应付）
builder.Services.AddScoped<CP6.Core.Services.Pur.ISubcontractService, CP6.Core.Services.Pur.SubcontractService>(); // 章07 §2/§4/§5 外注加工：登记支給材 + 发料追踪 IssuedQty + 成品成本核算（加工费+支給材并入）
builder.Services.AddScoped<CP6.Core.Services.Pur.IPurReconcileService, CP6.Core.Services.Pur.PurReconcileService>(); // 章08/09 采购对账：PO↔GR↔AP 三方核对 + 堵三个漏（虚开/超收·重复收货/外协吞料）
// ── 章08 四同步接口落地说明（采购→外部模块单向委托，DI 按配置切真实/桩；跨模块同步走直线，不走 Phase6 事件[事件仅模块内]）──
//   ① IWmsReceiveService → StubWmsReceiveService（桩；WMS 入库委托，落地后换适配器，已留 PoNo 钩子）
//   ② IWmsQcQuery        → StubWmsQcQuery（桩=全合格；WMS 检收查询，落地后委托真实 QcInspectionService）
//   ③ IWmsIssueService   → StubWmsIssueService（桩；外注支給材出库 Purpose=subcontract，落地后委托真实 OutboundService）
//   ④ IFinApService      → FinApServiceAdapter（★真实；委托财务 IFinAp 建并过账应付，借方按 GL 角色 INVENTORY）
//   ⑤ IApprovalService(Pur.Contracts) → StubApprovalService（桩=即时通过；PO/PR 送审，OA 引擎接真实流程后换适配器）

// 4.0.1 PUB 章01 权限引擎地基（多角色聚合 + 请求级上下文缓存）
builder.Services.AddMemoryCache();                 // 其余仅需本机生命周期的缓存。
builder.Services.AddHttpContextAccessor();          // 解析当前请求登录用户
builder.Services.AddScoped<CP6.Core.Services.Common.ITenantContext, CP6.Core.Services.Common.TenantContext>(); // 章10 当前租户上下文（TenantMiddleware 写入，CP6Context 过滤/盖章读取）
builder.Services.AddScoped<CP6.Core.Services.Common.ITenantEnumerator, CP6.Core.Services.Common.TenantEnumerator>(); // 章10 活跃租户枚举（后台 Worker 按租户循环用）
builder.Services.AddScoped<CP6.Core.Services.Space.Observability.SpaceExecutionContextAccessor>();
builder.Services.AddScoped<CP6.Core.Services.Space.Observability.ISpaceExecutionContextAccessor>(
    sp => sp.GetRequiredService<CP6.Core.Services.Space.Observability.SpaceExecutionContextAccessor>());
builder.Services.AddScoped<CP6.Core.Services.Space.Observability.ISpaceExecutionContextManager>(
    sp => sp.GetRequiredService<CP6.Core.Services.Space.Observability.SpaceExecutionContextAccessor>());
builder.Services.AddScoped<
    CP6.Space.Application.ISpaceExecutionContext,
    CP6.WebApi.Services.HttpSpaceApplicationExecutionContext>();
builder.Services.AddScoped<CP6.Space.Application.ISpaceCorrelationContext>(
    sp => (CP6.Space.Application.ISpaceCorrelationContext)sp
        .GetRequiredService<CP6.Space.Application.ISpaceExecutionContext>());
builder.Services.AddScoped<
    ISpaceDesignAccessEvaluator,
    CP6.WebApi.Services.CompatibilitySpaceDesignAccessEvaluator>();
builder.Services.AddScoped<
    ISpaceCursorCodec,
    CP6.WebApi.Services.DataProtectionSpaceCursorCodec>();
builder.Services.AddScoped<ISpaceAuditDbContextFactory, SpaceAuditDbContextFactory>();
builder.Services.AddScoped<ISpaceAuditWriter, SpaceAuditWriter>();
builder.Services.AddScoped<
    ISpaceAccessEvaluator,
    CP6.WebApi.Services.AuditedSpaceAccessEvaluator>();
builder.Services.AddScoped<CP6.Space.Infrastructure.ISpaceS5Authority, CP6.WebApi.Services.SpaceS5CurrentAuthority>();
builder.Services.AddScoped<CP6.Space.Infrastructure.SpaceS5AuthorizationBindingService>();
builder.Services.AddScoped<ISpaceRetryFinalizer, SpaceRetryFinalizer>();
builder.Services.AddScoped<ISpaceAuditQueryService, SpaceAuditQueryService>();
builder.Services.AddScoped<
    ISpaceAuditMetricsSnapshotProvider,
    SpaceAuditMetricsSnapshotProvider>();
builder.Services.AddScoped<CP6.Core.Services.Sys.IPermissionAggregator, CP6.Core.Services.Sys.PermissionAggregator>();
builder.Services.AddScoped<CP6.Core.Services.Sys.ICurrentPermissionContext, CP6.Core.Services.Sys.CurrentPermissionContext>();
builder.Services.AddScoped<CP6.Core.Services.Sys.IUserRoleService, CP6.Core.Services.Sys.UserRoleService>();
builder.Services.AddScoped<CP6.Core.Services.Sys.IDictService, CP6.Core.Services.Sys.DictService>();   // PUB 章05 字典缓存翻译
builder.Services.AddScoped<CP6.Core.Services.Pub.ISeqService, CP6.Core.Services.Pub.SeqService>();     // PUB 章05 富采番
builder.Services.AddScoped<CP6.Core.Services.Pub.IExcelService, CP6.Core.Services.Pub.ExcelService>(); // PUB 章07 Excel 导入导出
builder.Services.AddSingleton<CP6.Core.Services.Pub.CodeGenService>();                                 // PUB 章08 代码生成（无状态）
// Shared object storage keeps API replicas stateless in production.
builder.Services.AddSingleton<CP6.Core.Services.Pub.IFileStore>(_ =>
{
    var provider = builder.Configuration["Storage:Provider"] ?? "Local";
    if (provider.Equals("S3", StringComparison.OrdinalIgnoreCase))
    {
        var endpoint = builder.Configuration["Storage:S3:Endpoint"]
                       ?? throw new InvalidOperationException("Storage:S3:Endpoint is required");
        var accessKey = builder.Configuration["Storage:S3:AccessKey"]
                        ?? throw new InvalidOperationException("Storage:S3:AccessKey is required");
        var secretKey = builder.Configuration["Storage:S3:SecretKey"]
                        ?? throw new InvalidOperationException("Storage:S3:SecretKey is required");
        var bucket = builder.Configuration["Storage:S3:Bucket"]
                     ?? throw new InvalidOperationException("Storage:S3:Bucket is required");
        var client = new Amazon.S3.AmazonS3Client(
            new Amazon.Runtime.BasicAWSCredentials(accessKey, secretKey),
            new Amazon.S3.AmazonS3Config
            {
                ServiceURL = endpoint,
                ForcePathStyle = builder.Configuration.GetValue(
                    "Storage:S3:ForcePathStyle",
                    true),
            });
        return new CP6.Core.Services.Pub.S3FileStore(
            client,
            bucket,
            builder.Configuration["Storage:S3:Prefix"],
            builder.Configuration["Storage:S3:ServerSideEncryption"] ?? "AES256",
            builder.Configuration["Storage:S3:KmsKeyId"]);
    }

    var root = builder.Configuration["Storage:LocalRoot"]
        ?? Path.Combine(builder.Environment.ContentRootPath, "App_Data", "uploads");
    return new CP6.Core.Services.Pub.LocalFileStore(root);
});
builder.Services.AddScoped<CP6.Core.Services.Pub.IAttachmentService>(sp =>
{
    var maxMb = builder.Configuration.GetValue<int?>("Attachment:MaxSizeMb") ?? 20;
    var exts = builder.Configuration.GetSection("Attachment:AllowedExt").Get<string[]>();
    return new CP6.Core.Services.Pub.AttachmentService(
        sp.GetRequiredService<CP6.Core.EFDbContext.CP6Context>(),
        sp.GetRequiredService<CP6.Core.Services.Pub.IFileStore>(),
        maxMb, exts);
});
builder.Services.AddScoped<CP6.Core.Services.Sys.IPermissionService, CP6.Core.Services.Sys.PermissionService>();
builder.Services.AddScoped<CP6.Core.Services.Sys.IRolePermService, CP6.Core.Services.Sys.RolePermService>();
builder.Services.AddScoped<CP6.Core.Services.Sys.IDataScopeFilter, CP6.Core.Services.Sys.DataScopeFilter>();
builder.Services.AddScoped<CP6.Core.Services.Sys.IFieldPermService, CP6.Core.Services.Sys.FieldPermService>();
CP6.Space.Infrastructure.SpaceS5FieldMap.Register();
// 章03 数据权限资源注册（业务实体接 IDataScoped 后即生效；范围 1本人/2本部门/3及下级/4自定义/5全部）
CP6.Core.Services.Sys.DataScopeRegistry.Register("order", "受注", new[] { 1, 2, 3, 4, 5 }, 2);
CP6.Core.Services.Sys.DataScopeRegistry.Register(CP6.Core.Services.Oa.ApprovalBindingOwnerV2.Resource, "审批业务绑定", new[] { 1, 2, 3, 4, 5 }, 1);
CP6.Core.Services.Sys.FieldRegistry.Register(CP6.Core.Services.Oa.ApprovalBindingOwnerV2.Resource,
    CP6.Core.Services.Oa.ApprovalBindingOwnerV2.Fields.Select(f => new CP6.Core.Services.Sys.FieldRegistry.Field(f, f)).ToArray());
CP6.Core.Services.Sys.DataScopeRegistry.Register(CP6.Core.Services.Wf.FlowAuthoringOwnerV2.Resource, "流程定义草稿", new[] { 1, 2, 3, 4, 5 }, 1);
CP6.Core.Services.Sys.FieldRegistry.Register(CP6.Core.Services.Wf.FlowAuthoringOwnerV2.Resource,
    CP6.Core.Services.Wf.FlowAuthoringOwnerV2.Fields.Select(f => new CP6.Core.Services.Sys.FieldRegistry.Field(f, f)).ToArray());
CP6.Core.Services.Sys.DataScopeRegistry.Register(CP6.Core.Services.Wf.FormAuthoringOwnerV2.Resource, "表单定义草稿", new[] { 1, 2, 3, 4, 5 }, 1);
CP6.Core.Services.Sys.FieldRegistry.Register(CP6.Core.Services.Wf.FormAuthoringOwnerV2.Resource,
    CP6.Core.Services.Wf.FormAuthoringOwnerV2.Fields.Select(f => new CP6.Core.Services.Sys.FieldRegistry.Field(f, f)).ToArray());
CP6.Core.Services.Sys.DataScopeRegistry.Register(CP6.Core.Services.Oa.PersonalFormOwnerV2.Resource, "个人表单", new[] { 1 }, 1);
CP6.Core.Services.Sys.FieldRegistry.Register(CP6.Core.Services.Oa.PersonalFormOwnerV2.Resource,
    CP6.Core.Services.Oa.PersonalFormOwnerV2.Fields.Select(f => new CP6.Core.Services.Sys.FieldRegistry.Field(f, f)).ToArray());
CP6.Core.Services.Sys.DataScopeRegistry.Register("product", "製品", new[] { 1, 2, 3, 4, 5 }, 5);
// Native identity source exposes no price or customer fields. Existing scope semantics are retained.
CP6.Core.Services.Sys.FieldRegistry.Register("lang", CP6.WebApi.Services.LanguageEntryRulesV1.Fields);
CP6.Core.Services.Fin.GlAccountWorkflowOwnerV1.RegisterMasterFields();
CP6.Core.Services.Sys.FieldRegistry.Register(CP6.Core.Services.Fin.FxPublicationOwnerV1.Resource,
    CP6.Core.Services.Fin.FxPublicationOwnerV1.Fields);
CP6.Core.Services.Sys.FieldRegistry.Register("product");
CP6.Core.Services.Sys.DataScopeRegistry.Register("erp-business-partner", "客户原身份来源", new[] { 1, 2, 3, 4, 5 }, 1);
CP6.Core.Services.Sys.FieldRegistry.Register("erp-business-partner", CP6.Core.Services.Erp.BusinessPartnerWorkspaceV1.PermissionFields.ToArray());
CP6.Core.Services.Sys.DataScopeRegistry.Register("uom-profile", "单位配置", new[] { 1, 2, 3, 4, 5 }, 5);
CP6.Core.Services.Sys.FieldRegistry.Register("uom-profile");
CP6.Core.Services.Sys.DataScopeRegistry.Register("wms-location-rule", "库位规则候选", new[] { 1, 2, 3, 4, 5 }, 1);
CP6.Core.Services.Sys.FieldRegistry.Register("wms-location-rule", new[] { "AllowedOperations", "AllowedProductTypes", "Capacity", "IsPickable", "Selector", "Validity" }.Select(f => new CP6.Core.Services.Sys.FieldRegistry.Field(f, f)).ToArray());
CP6.Core.Services.Sys.DataScopeRegistry.Register("wms-inventory-identity", "库存身份", new[] { 1, 2, 3, 4, 5 }, 5);
CP6.Core.Services.Sys.FieldRegistry.Register("wms-inventory-identity");
// Tenant-wide registration; product/object scopes remain enforced by the actual source Owners.
CP6.Core.Services.Sys.DataScopeRegistry.Register("wms-transfer-environment", "调拨来源环境", new[] { 5 }, 5);
CP6.Core.Services.Sys.FieldRegistry.Register("wms-transfer-environment");
CP6.Core.Services.Sys.DataScopeRegistry.Register("wms-transfer-source", "调拨来源读取", new[] { 5 }, 5);
CP6.Core.Services.Sys.FieldRegistry.Register("wms-transfer-source");
CP6.Core.Services.Sys.DataScopeRegistry.Register("wms-transfer-request", "调拨请求", new[] { 1, 2, 3, 4, 5 }, 5);
CP6.Core.Services.Sys.FieldRegistry.Register("wms-transfer-request");
CP6.Core.Services.Sys.DataScopeRegistry.Register("erp-plate-mold", "版型工具原来源", new[] { 1, 2, 3, 4, 5 }, 5);
CP6.Core.Services.Sys.FieldRegistry.Register("erp-plate-mold");
CP6.Core.Services.Sys.DataScopeRegistry.Register("currency-policy", "币种政策", new[] { 1, 2, 3, 4, 5 }, 5);
CP6.Core.Services.Sys.FieldRegistry.Register("currency-policy");
CP6.Core.Services.Sys.DataScopeRegistry.Register("integration-ops", "集成原结果", new[] { 5 }, 5);
CP6.Core.Services.Sys.FieldRegistry.Register("integration-ops",
    new CP6.Core.Services.Sys.FieldRegistry.Field("NativeEvidence", "原生记录、版本与摘要"));
CP6.Core.Services.Sys.DataScopeRegistry.Register("plm-configuration-rule", "工程选项规则", new[] { 1, 2, 3, 4, 5 }, 5);
CP6.Core.Services.Sys.FieldRegistry.Register("plm-configuration-rule");
CP6.Core.Services.Sys.DataScopeRegistry.Register("plm-engineering-requirement", "工程需求与来源", new[] { 1, 2, 3, 4, 5 }, 5);
CP6.Core.Services.Sys.FieldRegistry.Register("plm-engineering-requirement", new CP6.Core.Services.Sys.FieldRegistry.Field("Definition", "需求定义"), new CP6.Core.Services.Sys.FieldRegistry.Field("Source", "需求来源"));
CP6.Core.Services.Plm.EngineeringDeviationPolicyService.RegisterPermissions();
CP6.Core.Services.Plm.ReleaseUseAuthorizationService.RegisterPermissions();
CP6.Core.Services.Sys.DataScopeRegistry.Register("plm-engineering-iteration", "工程项目与迭代", new[] {1,2,3,4,5},5);
CP6.Core.Services.Sys.FieldRegistry.Register("plm-engineering-iteration",new CP6.Core.Services.Sys.FieldRegistry.Field("Metadata","项目计划"),new CP6.Core.Services.Sys.FieldRegistry.Field("Inputs","准确输入"),new CP6.Core.Services.Sys.FieldRegistry.Field("Tasks","任务交付"));
CP6.Core.Services.Sys.DataScopeRegistry.Register("plm-requirement-set", "需求集评审与批准", new[] { 1, 2, 3, 4, 5 }, 5);
CP6.Core.Services.Sys.FieldRegistry.Register("plm-requirement-set", new CP6.Core.Services.Sys.FieldRegistry.Field("Scope", "适用范围"), new CP6.Core.Services.Sys.FieldRegistry.Field("Members", "准确成员"));
CP6.Core.Services.Sys.DataScopeRegistry.Register("plm-engineering-revision", "工程修订工作稿", new[] { 1, 2, 3, 4, 5 }, 5);
CP6.Core.Services.Sys.FieldRegistry.Register("plm-engineering-revision");
CP6.Core.Services.Sys.DataScopeRegistry.Register("quality-specification", "独立质量规格", new[] { 1, 2, 3, 4, 5 }, 1);
CP6.Core.Services.Sys.FieldRegistry.Register("quality-specification", new CP6.Core.Services.Sys.FieldRegistry.Field("Metadata", "规格资料"), new CP6.Core.Services.Sys.FieldRegistry.Field("Requirements", "完整质量要求"));
CP6.Core.Services.Sys.DataScopeRegistry.Register("plm-controlled-document", "受控技术文档", new[] { 1, 2, 3, 4, 5 }, 1);
CP6.Core.Services.Sys.FieldRegistry.Register("plm-controlled-document", new CP6.Core.Services.Sys.FieldRegistry.Field("Content", "文档内容"), new CP6.Core.Services.Sys.FieldRegistry.Field("Metadata", "文档资料"));
CP6.Core.Services.Sys.DataScopeRegistry.Register("file-content", "受控文件内容", new[] { 1, 2, 3, 4, 5 }, 1);
CP6.Core.Services.Sys.FieldRegistry.Register("file-content", new CP6.Core.Services.Sys.FieldRegistry.Field("Content", "文件内容"), new CP6.Core.Services.Sys.FieldRegistry.Field("FileName", "文件名称"));
CP6.Core.Services.Sys.DataScopeRegistry.Register("plm-engineering-manufacturing", "制造映射与产出", new[] { 1, 2, 3, 4, 5 }, 5);
CP6.Core.Services.Sys.FieldRegistry.Register("plm-engineering-manufacturing");
CP6.Core.Services.Sys.DataScopeRegistry.Register("plm-engineering-output-relations", "工程输出关系", new[] { 1, 2, 3, 4, 5 }, 5);
CP6.Core.Services.Sys.FieldRegistry.Register("plm-engineering-output-relations");
CP6.Core.Services.Sys.DataScopeRegistry.Register("plm-engineering-baseline", "工程基线", new[] { 1, 2, 3, 4, 5 }, 5);
CP6.Core.Services.Sys.FieldRegistry.Register("plm-engineering-baseline");
CP6.Core.Services.Sys.DataScopeRegistry.Register("plm-engineering-bom", "版本化BOM", new[] { 1, 2, 3, 4, 5 }, 5);
CP6.Core.Services.Sys.FieldRegistry.Register("plm-engineering-bom");
CP6.Core.Services.Sys.DataScopeRegistry.Register("plm-engineering-routing", "版本化工艺", new[] { 1, 2, 3, 4, 5 }, 5);
CP6.Core.Services.Sys.FieldRegistry.Register("plm-engineering-routing");
CP6.Core.Services.Sys.DataScopeRegistry.Register("plm-tool-specification", "工具技术规格草稿", new[] { 1, 2, 3, 4, 5 }, 5);
CP6.Core.Services.Sys.FieldRegistry.Register("plm-tool-specification");
CP6.Core.Services.Sys.DataScopeRegistry.Register("plm-engineering-product", "工程产品身份", new[] { 1, 2, 3, 4, 5 }, 5);
CP6.Core.Services.Sys.FieldRegistry.Register("plm-engineering-product");
CP6.Core.Services.Sys.DataScopeRegistry.Register("space-site", "物理站点准确来源", new[] { 5 }, 5);
CP6.Core.Services.Sys.FieldRegistry.Register("space-site");
CP6.Core.Services.Sys.DataScopeRegistry.Register("pur-pr", "采购申请", new[] { 1, 2, 3, 4, 5 }, 1);
CP6.Core.Services.Sys.FieldRegistry.Register("pur-pr", CP6.Core.Services.Pur.PurchaseRequestSourceOwner.PermissionFields);
CP6.Core.Services.Sys.DataScopeRegistry.Register("pur-rfq", "询价比价", new[] { 1, 2, 3, 4, 5 }, 1);
CP6.Core.Services.Sys.FieldRegistry.Register("pur-rfq", CP6.Core.Services.Pur.RfqRevisionOwner.PermissionFields);
CP6.Core.Services.Sys.DataScopeRegistry.Register("pur-po", "采购订单", new[] { 1, 2, 3, 4, 5 }, 1);
CP6.Core.Services.Sys.FieldRegistry.Register("pur-po", CP6.Core.Services.Pur.PurchaseOrderCommercialOwner.PermissionFields);
CP6.Core.Services.Sys.DataScopeRegistry.Register("crm-privacy", "CRM 隐私", new[] { 1, 2, 3, 4, 5 }, 1);
CP6.Core.Services.Sys.DataScopeRegistry.Register("crm-lead", "CRM 线索", new[] { 1, 2, 3, 4, 5 }, 1);
CP6.Core.Services.Sys.DataScopeRegistry.Register("crm-account", "CRM 企业与联系人", new[] { 1, 2, 3, 4, 5 }, 1);
CP6.Core.Services.Sys.DataScopeRegistry.Register("crm-opportunity", "CRM 商机", new[] { 1, 2, 3, 4, 5 }, 1);
// 章04 字段权限资源/字段注册（业务返回 DTO 贴 [FieldMask] 后即生效）
// Inquiry source fields have their own explicit wire mapping; registration alone grants no action or resource scope.
CP6.Core.Services.Sys.FieldRegistry.Register(CP6.WebApi.Services.InquiryIntakePermissionSourceV1.Resource,
    CP6.WebApi.Services.InquiryIntakePermissionSourceV1.Fields.Select(x => new CP6.Core.Services.Sys.FieldRegistry.Field(x, x)).ToArray());
CP6.Core.Services.Sys.FieldRegistry.Register(CP6.WebApi.Services.InquiryPrivacyFieldCatalogV1.Resource,
    CP6.WebApi.Services.InquiryPrivacyFieldCatalogV1.Fields.Select(x => new CP6.Core.Services.Sys.FieldRegistry.Field(x, x)).ToArray());
CP6.Core.Services.Sys.FieldRegistry.Register("order",
    new CP6.Core.Services.Sys.FieldRegistry.Field("UnitPrice", "単価"),
    new CP6.Core.Services.Sys.FieldRegistry.Field("Amount", "金額"));
CP6.Core.Services.Sys.DataScopeRegistry.Register("mes-work-order", "製造指図", new[] { 1, 2, 3, 4, 5 }, 1);
CP6.Core.Services.Sys.DataScopeRegistry.Register("wms-outbound-order", "出庫指示", new[] { 1, 2, 3, 4, 5 }, 1);
CP6.Core.Services.Sys.FieldRegistry.Register("mes-work-order");
CP6.Core.Services.Sys.DataScopeRegistry.Register("fin-cost", "财务成本单", new[] { 5 }, 5);
// 期间是全租户共用的会计日历主数据，没有部门或制单人归属。
builder.Services.AddScoped<CP6.Core.Services.Fin.FiscalPeriodReadGateV1>();
builder.Services.AddScoped<CP6.Core.Services.Fin.FiscalPeriodOperationV1>();
CP6.Core.Services.Sys.DataScopeRegistry.Register(CP6.Core.Services.Fin.FiscalPeriodReadGateV1.Resource, "会计期间",
    [CP6.Core.Services.Fin.FiscalPeriodReadGateV1.TenantScope], CP6.Core.Services.Fin.FiscalPeriodReadGateV1.TenantScope);
CP6.Core.Services.Sys.DataScopeRegistry.Register(CP6.Core.Services.Fin.GlSourceApplication.Resource, "记账凭证", [5], 5);
CP6.Core.Services.Sys.FieldRegistry.Register(CP6.Core.Services.Fin.GlSourceApplication.Resource,
    new CP6.Core.Services.Sys.FieldRegistry.Field("Description", "凭证摘要"),
    new CP6.Core.Services.Sys.FieldRegistry.Field("Lines", "凭证分录"),
    new CP6.Core.Services.Sys.FieldRegistry.Field("Source", "来源及会计计划"));
CP6.Core.Services.Sys.FieldRegistry.Register("fin-cost");
foreach(var resource in new[]{"mes-production-result","wms-inbound-order","wms-inbound-receipt"})
{
    CP6.Core.Services.Sys.DataScopeRegistry.Register(resource,resource,new[]{1,2,3,4,5},1);
    if(resource=="mes-production-result")CP6.Core.Services.Sys.FieldRegistry.Register(resource);
    else CP6.Core.Services.Sys.FieldRegistry.Register(resource,new CP6.Core.Services.Sys.FieldRegistry.Field("UnitPrice","単価"));
}
CP6.Core.Services.Sys.FieldRegistry.Register("wms-outbound-order", new CP6.Core.Services.Sys.FieldRegistry.Field("UnitPrice", "単価"));
foreach(var resource in new[]{"wms-stock","wms-stocktake","wms-dashboard","mes-dashboard","mes-defect","wms-stock-qc","wms-qc-inspection","mes-quality-inspection","mes-machine","mes-oee","mes-planning-board","mes-plan-achievement","mes-work-center","mes-process-cost-rate","wms-stock-dwell","wms-expiry"})
{
    CP6.Core.Services.Sys.DataScopeRegistry.Register(resource,resource,new[]{1,2,3,4,5},1);
    var fields=resource=="wms-stock-dwell"?new[]{"Amount","CustomerName"}:resource=="wms-expiry"?new[]{"Amount","UnitPrice"}:resource=="wms-stock"?new[]{"UnitPrice"}:resource=="wms-stocktake"?new[]{"Amount","UnitPrice"}:
        resource=="wms-dashboard"?new[]{"Amount"}:resource=="mes-process-cost-rate"?new[]{"LaborRate","OverheadRate"}:Array.Empty<string>();
    CP6.Core.Services.Sys.FieldRegistry.Register(resource,fields.Select(f=>new CP6.Core.Services.Sys.FieldRegistry.Field(f,f)).ToArray());
}

CP6.Core.Services.Sys.DataScopeRegistry.Register("wms-rma", "返品管理", new[] { 1, 2, 3, 4, 5 }, 1);
CP6.Core.Services.Sys.FieldRegistry.Register("wms-rma", new[] { "CustomerName", "OperatorCd", "Remarks", "ReturnReason" }
    .Select(f => new CP6.Core.Services.Sys.FieldRegistry.Field(f, f)).ToArray());
CP6.Core.Services.Sys.DataScopeRegistry.Register("wms-replenish", "補充指示", new[] { 1, 2, 3, 4, 5 }, 1);
CP6.Core.Services.Sys.DataScopeRegistry.Register("wms-warehouse", "仓库原对象", new[] { 1, 2, 3, 4, 5 }, 1);
CP6.Core.Services.Sys.FieldRegistry.Register("wms-warehouse", new[] { "AddressText", "ManagerCd", "Remarks", "WarehouseName" }.Select(f => new CP6.Core.Services.Sys.FieldRegistry.Field(f, f)).ToArray());
CP6.Core.Services.Sys.DataScopeRegistry.Register("wms-location", "库位原对象", new[] { 1, 2, 3, 4, 5 }, 1);
CP6.Core.Services.Sys.FieldRegistry.Register("wms-location", new[] { "Barcode", "LocationName" }.Select(f => new CP6.Core.Services.Sys.FieldRegistry.Field(f, f)).ToArray());
builder.Services.AddScoped<CP6.Core.Services.Wms.WarehouseOwnerServiceV1>();
builder.Services.AddScoped<CP6.Core.Services.Wms.WarehouseDraftOwnerV1>();
CP6.WebApi.Configuration.RmaReadTenancyConfiguration.Add(builder.Services, builder.Configuration, database, databaseConnection);
builder.Services.AddScoped<CP6.Core.Services.Wms.RmaFormalOwnerV1>();
CP6.Core.Services.Sys.DataScopeRegistry.Register("quality-return-inspection", "退货质量判定", new[] { 1, 2, 3, 4, 5 }, 1);
CP6.Core.Services.Sys.FieldRegistry.Register("quality-return-inspection", Array.Empty<CP6.Core.Services.Sys.FieldRegistry.Field>());
builder.Services.Configure<CP6.Core.Services.Mes.ReturnQualitySimulationOptionsV1>(builder.Configuration.GetSection("ReturnQualitySimulation"));
builder.Services.AddScoped<CP6.Core.Services.Mes.ReturnQualityPolicySourceV1>();
builder.Services.AddScoped<CP6.Core.Services.Mes.ReturnQualityOwnerV1>();
foreach (var definition in CP6.Core.Services.Wms.ReturnDispositionOwnersV2.All)
{
    CP6.Core.Services.Sys.DataScopeRegistry.Register(definition.Resource,definition.Kind,new[] { 1,2,3,4,5 },1);
    CP6.Core.Services.Sys.FieldRegistry.Register(definition.Resource,Array.Empty<CP6.Core.Services.Sys.FieldRegistry.Field>());
}
builder.Services.Configure<CP6.Core.Services.Wms.ReturnDispositionSimulationOptionsV2>(builder.Configuration.GetSection("ReturnDispositionSimulation"));
builder.Services.AddScoped<CP6.Core.Services.Wms.ReturnDispositionPolicyV2>();
builder.Services.Configure<CP6.Core.Services.Wms.ReturnCorrectionSimulationOptionsV1>(builder.Configuration.GetSection("ReturnCorrectionSimulation"));
builder.Services.AddScoped<CP6.Core.Services.Wms.ReturnCorrectionApprovalSourceV1>();
builder.Services.AddScoped<CP6.Core.Services.Wms.ReturnCorrectionOwnerV1>();
CP6.Core.Services.Sys.DataScopeRegistry.Register("wms-return-correction","退货纠错冲正",new[] { 1,2,3,4,5 },1);
CP6.Core.Services.Sys.FieldRegistry.Register("wms-return-correction",Array.Empty<CP6.Core.Services.Sys.FieldRegistry.Field>());
builder.Services.AddScoped<CP6.Core.Services.Wms.StockMovementService>(sp => (CP6.Core.Services.Wms.StockMovementService)sp.GetRequiredService<CP6.Core.Services.Wms.IStockMovementService>());
builder.Services.AddScoped<CP6.Core.Services.Wms.StockQcService>(sp => (CP6.Core.Services.Wms.StockQcService)sp.GetRequiredService<CP6.Core.Services.Wms.IStockQcService>());
builder.Services.AddScoped<CP6.Core.Services.Wms.ReturnResaleOwnerV2>();
builder.Services.AddScoped<CP6.Core.Services.Wms.ReturnRepairTransferOwnerV2>();
builder.Services.AddScoped<CP6.Core.Services.Wms.ReturnScrapOwnerV2>();
builder.Services.AddScoped<CP6.Core.Services.Wms.SupplierReturnShipmentOwnerV2>();
builder.Services.AddScoped<CP6.Core.Services.Wms.CustomerReturnShipmentOwnerV2>();
builder.Services.Configure<CP6.Core.Services.Wms.RmaReturnSimulationOptionsV1>(builder.Configuration.GetSection("RmaReturnSimulation"));
builder.Services.AddSingleton<CP6.Core.Services.Wms.IRmaReturnSourcesV1, CP6.Core.Services.Wms.RmaSimulatedReturnSourcesV1>();
builder.Services.Configure<CP6.Core.Services.Wms.RmaInboundSimulationOptionsV1>(builder.Configuration.GetSection("RmaInboundSimulation"));
builder.Services.AddScoped<CP6.Core.Services.Wms.IRmaInboundSourcesV1, CP6.Core.Services.Wms.RmaSimulatedInboundSourcesV1>();
builder.Services.AddScoped<CP6.Core.Services.Wms.RmaInboundAdapterV1>();
builder.Services.AddScoped<CP6.Core.Services.Mes.IQualityConsumerResultSourceV1, CP6.Core.Services.Wms.StockKernel.StockReceiptQualityV1>();
builder.Services.Configure<CP6.Core.Services.Wms.RmaCommercialGatewayOptionsV1>(builder.Configuration.GetSection("RmaCommercialOwner"));
builder.Services.AddHttpClient<CP6.Core.Services.Wms.IRmaCommercialGatewayV1,CP6.Core.Services.Wms.RmaCommercialHttpGatewayV1>(client => client.Timeout=TimeSpan.FromSeconds(20));
builder.Services.AddScoped<CP6.Core.Services.Erp.SalesReturnSourceReaderV1>();
builder.Services.AddOptions<CP6.Core.Services.Wms.RmaApplicationOptionsV1>().Bind(builder.Configuration.GetSection("RmaApplication"))
    .Validate(x => x.IsValid(), "RmaApplication warehouse/site coordinates must be unique and nonempty.").ValidateOnStart();
builder.Services.AddScoped<CP6.Core.Services.Wms.LocationHierarchyOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Wms.LocationDraftOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Wms.SpaceTargetDefinitionService>();
builder.Services.AddScoped<CP6.Core.Services.Wms.SpaceTargetAdoptionService>();
builder.Services.AddScoped<CP6.Core.Services.Wms.LocationControlOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Wms.LocationRuleOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Wms.LocationRuleReferencesOwnerV1>();
var operationalCatalogueSource = builder.Configuration["OperationalCatalogue:Source"];
builder.Services.AddScoped(sp => new CP6.Core.Services.Wms.OperationalCatalogueEvidenceAdapter(sp.GetRequiredService<CP6Context>(),
    sp.GetRequiredService<OperationsOwnerV1>(), operationalCatalogueSource));
builder.Services.Configure<CP6.Core.Services.Wms.WarehouseClockOptionsV1>(builder.Configuration.GetSection("WarehouseClock"));
builder.Services.AddScoped(sp=>new CP6.Core.Services.Wms.WarehouseClockRuntimeV1(sp.GetRequiredService<CP6Context>(),
    sp.GetRequiredService<CP6.Core.Services.Sys.ScopeAuthorizationFenceV1>(),sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<CP6.Core.Services.Wms.WarehouseClockOptionsV1>>(),builder.Environment.IsDevelopment()));
builder.Services.AddScoped<CP6.Core.Services.Wms.WarehouseClockOwnerV1>();
CP6.Core.Services.Sys.DataScopeRegistry.Register("wms-packaging", "出货包装原记录", new[] { 1, 2, 3, 4, 5 }, 1);
CP6.Core.Services.Sys.FieldRegistry.Register("wms-packaging", new[] { "CarrierCd", "Remarks", "TrackingNo" }.Select(f => new CP6.Core.Services.Sys.FieldRegistry.Field(f, f)).ToArray());
builder.Services.AddScoped<CP6.Core.Services.Wms.PackagingOwnerV1>();
CP6.Core.Services.Sys.DataScopeRegistry.Register("wms-sample-stock", "样品历史记录", new[] { 1, 2, 3, 4, 5 }, 1);
CP6.Core.Services.Sys.FieldRegistry.Register("wms-sample-stock", new[] { "CustomerCd", "CustomerName", "LentTo", "ProductCd", "ProductName", "Remarks" }.Select(f => new CP6.Core.Services.Sys.FieldRegistry.Field(f, f)).ToArray());
builder.Services.AddScoped<CP6.Core.Services.Wms.SampleOwnerV1>();
CP6.Core.Services.Sys.DataScopeRegistry.Register("wms-plate-mold", "实物版模", new[] { 1, 2, 3, 4, 5 }, 1);
CP6.Core.Services.Sys.FieldRegistry.Register("wms-plate-mold", new[] { "CustomerCd", "CustomerName", "MadeCost", "ProductCd", "ProductName", "Remarks" }.Select(f => new CP6.Core.Services.Sys.FieldRegistry.Field(f, f)).ToArray());
builder.Services.AddScoped<CP6.Core.Services.Wms.ToolInstanceOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Wms.ToolMaintenanceOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Wms.ToolDispositionOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Wms.ToolDispositionApprovalOwnerV1>();
builder.Services.AddSingleton<CP6.Core.Services.Wms.IToolWithdrawalTransportV1>(sp=>new CP6.WebApi.Services.ToolWithdrawalTransportV1(
    builder.Configuration.GetSection("ToolApprovalWithdrawalDelivery").Get<CP6.WebApi.Services.ToolApprovalDeliveryOptionsV1>()??new(),crmOidc,
    sp.GetRequiredService<CP6.WebApi.Services.ApprovalIntakeRegistryV2>(),builder.Environment.IsDevelopment()));
builder.Services.AddScoped<CP6.Core.Services.Wms.ToolWithdrawalDeliveryV1>();
builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.ToolWithdrawalDeliveryWorkerV1>();
builder.Services.AddSingleton(new CP6.WebApi.Services.ApprovalIntakeRegistryV2(
    builder.Configuration.GetSection("ApprovalIntake").Get<CP6.WebApi.Services.ApprovalIntakeOptionsV2>()??new(),crmOidc,builder.Environment.IsDevelopment()));
builder.Services.AddSingleton(new CP6.WebApi.Controllers.Internal.GlSourceClientRegistryV1(
    builder.Configuration.GetSection("GlSourceIntake").Get<CP6.WebApi.Controllers.Internal.GlSourceIntakeOptionsV1>() ?? new(),
    crmOidc, builder.Environment.IsDevelopment()));
builder.Services.AddScoped<CP6.Core.Services.Oa.IApprovalServiceAuthorityV2,CP6.WebApi.Services.ApprovalIntakeServiceAuthorityV2>();
builder.Services.AddScoped<CP6.Core.Services.Oa.ApprovalIntakeOwnerV2>();
builder.Services.AddScoped<CP6.Core.Services.Oa.ApprovalWithdrawalOwnerV2>();
builder.Services.AddScoped<CP6.Core.Services.Oa.ApprovalReceiptIngestionV2>();
builder.Services.AddScoped<CP6.Core.Services.Oa.ApprovalStartOwnerV2>();
builder.Services.AddScoped(sp => new CP6.Core.Services.Oa.ApprovalTaskAuthorityV2(
    sp.GetRequiredService<CP6Context>(), sp.GetRequiredService<IHttpContextAccessor>(),
    sp.GetRequiredService<CP6.Core.Services.Sys.ScopeAuthorizationFenceV1>(), async ct =>
    {
        try { return await CP6.WebApi.Services.IamAdministrationHttpV1.CurrentActor(sp.GetRequiredService<IHttpContextAccessor>().HttpContext!, ct); }
        catch (CP6.Core.Services.Sys.IamAdministrationExceptionV1 e)
        { throw new CP6.Core.Services.Sys.ScopeAuthorizationExceptionV1(e.Message, e.Status, e); }
    }));
builder.Services.AddScoped<CP6.Core.Services.Oa.ApprovalTaskDecisionOwnerV2>();
builder.Services.AddScoped<CP6.Core.Services.Oa.NativeTaskBatchOwnerV2>();
builder.Services.AddSingleton(builder.Configuration.GetSection("NativeTimeout").Get<CP6.Core.Services.Oa.NativeTimeoutOptionsV2>()??new());
builder.Services.AddScoped<CP6.Core.Services.Oa.NativeTimeoutOwnerV2>();
builder.Services.AddSingleton<CP6.Core.Services.Oa.NativeTimeoutHostRegistrationV2>();
builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.NativeTimeoutWorkerV2>();
builder.Services.AddSingleton(new CP6.WebApi.Services.ApprovalFactReceiverRegistryV2(
    builder.Configuration.GetSection("ApprovalFactReceiver").Get<CP6.WebApi.Services.ApprovalFactReceiverOptionsV2>() ?? new(), crmOidc, builder.Environment.IsDevelopment()));
builder.Services.AddScoped<CP6.WebApi.Services.ApprovalFactReceiverServiceAuthorityV2>();
builder.Services.AddScoped<CP6.Core.Services.Oa.ApprovalDecisionSourceV2>();
builder.Services.AddScoped<CP6.Core.Services.Fin.GlApprovalEvidenceV1>();
builder.Services.AddScoped(sp => new CP6.Core.Services.Fin.GlApprovalFactReceiverV1(sp.GetRequiredService<CP6Context>(),
    sp.GetRequiredService<CP6.Core.Services.Sys.ScopeAuthorizationFenceV1>(),
    sp.GetRequiredService<CP6.WebApi.Services.ApprovalFactReceiverServiceAuthorityV2>(),
    sp.GetRequiredService<CP6.Core.Services.Oa.ApprovalDecisionSourceV2>(),
    sp.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>()));
builder.Services.AddSingleton<CP6.WebApi.BackgroundServices.GlApprovalTransportsV1>();
if (new[] { "GlApprovalSubmissionDelivery", "GlApprovalDecisionDelivery", "GlApprovalReceiptDelivery", "GlApprovalReceiptRecovery",
        "GlApprovalWithdrawalDelivery" }
    .Any(section => builder.Configuration.GetValue<bool>($"{section}:Enabled")))
    builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.GlApprovalWorkerV1>();
builder.Services.AddScoped<CP6.Core.Services.Fin.BudgetApprovalEvidenceV1>();
builder.Services.AddScoped(sp => new CP6.Core.Services.Fin.BudgetApprovalFactReceiverV1(sp.GetRequiredService<CP6Context>(),
    sp.GetRequiredService<CP6.Core.Services.Sys.ScopeAuthorizationFenceV1>(),
    sp.GetRequiredService<CP6.WebApi.Services.ApprovalFactReceiverServiceAuthorityV2>(),
    sp.GetRequiredService<CP6.Core.Services.Oa.ApprovalDecisionSourceV2>(),
    sp.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>()));
builder.Services.AddSingleton<CP6.WebApi.BackgroundServices.BudgetApprovalTransportsV1>();
if (new[] { "BudgetApprovalSubmissionDelivery", "BudgetApprovalDecisionDelivery", "BudgetApprovalReceiptDelivery", "BudgetApprovalReceiptRecovery",
        "BudgetApprovalWithdrawalDelivery" }
    .Any(section => builder.Configuration.GetValue<bool>($"{section}:Enabled")))
    builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.BudgetApprovalWorkerV1>();
builder.Services.AddScoped<CP6.Core.Services.Fin.AssetControlOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Fin.AssetApprovalEvidenceV1>();
builder.Services.AddScoped(sp => new CP6.Core.Services.Fin.AssetApprovalFactReceiverV1(sp.GetRequiredService<CP6Context>(),
    sp.GetRequiredService<CP6.Core.Services.Sys.ScopeAuthorizationFenceV1>(),
    sp.GetRequiredService<CP6.WebApi.Services.ApprovalFactReceiverServiceAuthorityV2>(),
    sp.GetRequiredService<CP6.Core.Services.Oa.ApprovalDecisionSourceV2>(),
    sp.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>()));
builder.Services.AddSingleton<CP6.WebApi.BackgroundServices.AssetApprovalTransportsV1>();
if (new[] { "AssetApprovalSubmissionDelivery", "AssetApprovalDecisionDelivery", "AssetApprovalReceiptDelivery", "AssetApprovalReceiptRecovery",
        "AssetApprovalWithdrawalDelivery" }
    .Any(section => builder.Configuration.GetValue<bool>($"{section}:Enabled")))
    builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.AssetApprovalWorkerV1>();
builder.Services.AddScoped(sp => new CP6.Core.Services.Wms.ToolApprovalFactReceiverV2(sp.GetRequiredService<CP6Context>(),
    sp.GetRequiredService<CP6.Core.Services.Sys.ScopeAuthorizationFenceV1>(),
    sp.GetRequiredService<CP6.WebApi.Services.ApprovalFactReceiverServiceAuthorityV2>(), sp.GetRequiredService<CP6.Core.Services.Oa.ApprovalDecisionSourceV2>(),
    sp.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>()));
builder.Services.AddScoped<CP6.Core.Services.Wms.ToolApplicationOwnerV2>();
builder.Services.AddSingleton<CP6.Core.Services.Wms.IToolApplicationTransportV2>(sp => new CP6.WebApi.Services.ToolApplicationDeliveryTransportV2(
    builder.Configuration.GetSection("ToolApplicationDelivery").Get<CP6.WebApi.Services.ToolApprovalDeliveryOptionsV1>() ?? new(), crmOidc,
    sp.GetRequiredService<CP6.WebApi.Services.ApprovalIntakeRegistryV2>(), builder.Environment.IsDevelopment()));
builder.Services.AddScoped<CP6.Core.Services.Wms.ToolApplicationDeliveryV2>();
builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.ToolApplicationDeliveryWorkerV2>();
builder.Services.AddSingleton(sp => new CP6.WebApi.Services.ApprovalDecisionDeliveryRegistryV2(
    builder.Configuration.GetSection("ApprovalDecisionDelivery").Get<CP6.WebApi.Services.ApprovalDecisionDeliveryOptionsV2>() ?? new(), crmOidc,
    sp.GetRequiredService<CP6.WebApi.Services.ApprovalFactReceiverRegistryV2>(), builder.Environment.IsDevelopment()));
builder.Services.AddSingleton<CP6.Core.Services.Oa.IApprovalDecisionTransportV2, CP6.WebApi.Services.ApprovalDecisionDeliveryTransportV2>();
builder.Services.AddScoped<CP6.Core.Services.Oa.ApprovalDecisionDeliveryV2>();
builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.ApprovalDecisionDeliveryWorkerV2>();
builder.Services.AddSingleton<CP6.Core.Services.Oa.IApprovalReceiptChainTransportV2>(sp => new CP6.WebApi.Services.ApprovalReceiptChainTransportV2(
    builder.Configuration.GetSection("ApprovalReceiptRecovery").Get<CP6.WebApi.Services.ApprovalDecisionDeliveryOptionsV2>() ?? new(), crmOidc,
    sp.GetRequiredService<CP6.WebApi.Services.ApprovalFactReceiverRegistryV2>(), builder.Environment.IsDevelopment()));
builder.Services.AddScoped<CP6.Core.Services.Oa.ApprovalReceiptRecoveryV2>();
builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.ApprovalReceiptRecoveryWorkerV2>();
builder.Services.AddSingleton(builder.Configuration.GetSection("ApprovalStart").Get<CP6.WebApi.BackgroundServices.ApprovalStartOptionsV2>()??new());
builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.ApprovalStartWorkerV2>();
builder.Services.AddSingleton(sp=>new CP6.WebApi.Services.ToolApprovalDeliveryRegistryV1(
    builder.Configuration.GetSection("ToolApprovalDelivery").Get<CP6.WebApi.Services.ToolApprovalDeliveryOptionsV1>()??new(),crmOidc,
    sp.GetRequiredService<CP6.WebApi.Services.ApprovalIntakeRegistryV2>(),builder.Environment.IsDevelopment()));
builder.Services.AddSingleton<CP6.Core.Services.Wms.IToolApprovalDeliveryTransportV1,CP6.WebApi.Services.ToolApprovalDeliveryTransportV1>();
builder.Services.AddScoped<CP6.Core.Services.Wms.ToolApprovalDeliveryV1>();
builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.ToolApprovalDeliveryWorkerV1>();
builder.Services.AddSingleton<CP6.Core.Services.Plm.IDocumentReviewSubmissionTransportV1>(sp=>new CP6.WebApi.Services.DocumentReviewSubmissionTransportV1(
    builder.Configuration.GetSection("DocumentReviewSubmissionDelivery").Get<CP6.WebApi.Services.ToolApprovalDeliveryOptionsV1>()??new(),crmOidc,
    sp.GetRequiredService<CP6.WebApi.Services.ApprovalIntakeRegistryV2>(),builder.Environment.IsDevelopment()));
builder.Services.AddScoped<CP6.Core.Services.Plm.DocumentReviewDeliveryV1>();
builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.DocumentReviewSubmissionWorkerV1>();
builder.Services.AddScoped(sp=>new CP6.Core.Services.Plm.DocumentReviewFactReceiverV1(sp.GetRequiredService<CP6Context>(),
    sp.GetRequiredService<CP6.Core.Services.Sys.ScopeAuthorizationFenceV1>(),sp.GetRequiredService<CP6.WebApi.Services.ApprovalFactReceiverServiceAuthorityV2>(),
    sp.GetRequiredService<CP6.Core.Services.Oa.ApprovalDecisionSourceV2>(),sp.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>()));
builder.Services.AddSingleton<CP6.Core.Services.Plm.IDocumentDecisionTransportV1>(sp=>new CP6.WebApi.Services.DocumentDecisionTransportV1(
    builder.Configuration.GetSection("DocumentReviewDecisionDelivery").Get<CP6.WebApi.Services.ApprovalDecisionDeliveryOptionsV2>()??new(),crmOidc,
    sp.GetRequiredService<CP6.WebApi.Services.ApprovalFactReceiverRegistryV2>(),builder.Environment.IsDevelopment()));
builder.Services.AddSingleton<CP6.Core.Services.Plm.IDocumentApplicationTransportV1>(sp=>new CP6.WebApi.Services.DocumentApplicationTransportV1(
    builder.Configuration.GetSection("DocumentReviewReceiptDelivery").Get<CP6.WebApi.Services.ToolApprovalDeliveryOptionsV1>()??new(),crmOidc,
    sp.GetRequiredService<CP6.WebApi.Services.ApprovalIntakeRegistryV2>(),builder.Environment.IsDevelopment()));
builder.Services.AddSingleton<CP6.Core.Services.Plm.IDocumentReceiptChainTransportV1>(sp=>new CP6.WebApi.Services.DocumentReceiptChainTransportV1(
    builder.Configuration.GetSection("DocumentReviewReceiptRecovery").Get<CP6.WebApi.Services.ApprovalDecisionDeliveryOptionsV2>()??new(),crmOidc,
    sp.GetRequiredService<CP6.WebApi.Services.ApprovalFactReceiverRegistryV2>(),builder.Environment.IsDevelopment()));
builder.Services.AddScoped<CP6.Core.Services.Plm.DocumentDecisionDeliveryV1>();
builder.Services.AddSingleton<CP6.Core.Services.Plm.IDocumentWithdrawalTransportV1>(sp=>new CP6.WebApi.Services.DocumentWithdrawalTransportV1(
    builder.Configuration.GetSection("DocumentReviewWithdrawalDelivery").Get<CP6.WebApi.Services.ToolApprovalDeliveryOptionsV1>()??new(),crmOidc,
    sp.GetRequiredService<CP6.WebApi.Services.ApprovalIntakeRegistryV2>(),builder.Environment.IsDevelopment()));
builder.Services.AddScoped<CP6.Core.Services.Plm.DocumentWithdrawalDeliveryV1>();
builder.Services.AddScoped<CP6.Core.Services.Plm.DocumentApplicationDeliveryV1>();
builder.Services.AddScoped<CP6.Core.Services.Plm.DocumentReceiptRecoveryV1>();
builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.DocumentReviewPipelineWorkerV1>();
builder.Services.AddSingleton<CP6.Core.Services.Plm.IRequirementSetReviewSubmissionTransportV1>(sp=>new CP6.WebApi.Services.RequirementSetReviewSubmissionTransportV1(
    builder.Configuration.GetSection("RequirementSetReviewSubmissionDelivery").Get<CP6.WebApi.Services.ToolApprovalDeliveryOptionsV1>()??new(),crmOidc,
    sp.GetRequiredService<CP6.WebApi.Services.ApprovalIntakeRegistryV2>(),builder.Environment.IsDevelopment()));
builder.Services.AddScoped<CP6.Core.Services.Plm.RequirementSetReviewDeliveryV1>();
builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.RequirementSetReviewSubmissionWorkerV1>();
builder.Services.AddSingleton<CP6.Core.Services.Plm.IIterationReviewSubmissionTransportV1>(sp=>new CP6.WebApi.Services.IterationReviewSubmissionTransportV1(
    builder.Configuration.GetSection("IterationReviewSubmissionDelivery").Get<CP6.WebApi.Services.ToolApprovalDeliveryOptionsV1>()??new(),crmOidc,
    sp.GetRequiredService<CP6.WebApi.Services.ApprovalIntakeRegistryV2>(),builder.Environment.IsDevelopment()));
builder.Services.AddScoped<CP6.Core.Services.Plm.IterationReviewDeliveryV1>();
builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.IterationReviewSubmissionWorkerV1>();
builder.Services.AddScoped(sp=>new CP6.Core.Services.Plm.RequirementSetReviewFactReceiverV1(sp.GetRequiredService<CP6Context>(),
    sp.GetRequiredService<CP6.Core.Services.Sys.ScopeAuthorizationFenceV1>(),sp.GetRequiredService<CP6.WebApi.Services.ApprovalFactReceiverServiceAuthorityV2>(),
    sp.GetRequiredService<CP6.Core.Services.Oa.ApprovalDecisionSourceV2>(),sp.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>()));
builder.Services.AddSingleton<CP6.Core.Services.Plm.IRequirementSetDecisionTransportV1>(sp=>new CP6.WebApi.Services.RequirementSetDecisionTransportV1(
    builder.Configuration.GetSection("RequirementSetReviewDecisionDelivery").Get<CP6.WebApi.Services.ApprovalDecisionDeliveryOptionsV2>()??new(),crmOidc,
    sp.GetRequiredService<CP6.WebApi.Services.ApprovalFactReceiverRegistryV2>(),builder.Environment.IsDevelopment()));
builder.Services.AddSingleton<CP6.Core.Services.Plm.IRequirementSetApplicationTransportV1>(sp=>new CP6.WebApi.Services.RequirementSetApplicationTransportV1(
    builder.Configuration.GetSection("RequirementSetReviewReceiptDelivery").Get<CP6.WebApi.Services.ToolApprovalDeliveryOptionsV1>()??new(),crmOidc,
    sp.GetRequiredService<CP6.WebApi.Services.ApprovalIntakeRegistryV2>(),builder.Environment.IsDevelopment()));
builder.Services.AddSingleton<CP6.Core.Services.Plm.IRequirementSetReceiptChainTransportV1>(sp=>new CP6.WebApi.Services.RequirementSetReceiptChainTransportV1(
    builder.Configuration.GetSection("RequirementSetReviewReceiptRecovery").Get<CP6.WebApi.Services.ApprovalDecisionDeliveryOptionsV2>()??new(),crmOidc,
    sp.GetRequiredService<CP6.WebApi.Services.ApprovalFactReceiverRegistryV2>(),builder.Environment.IsDevelopment()));
builder.Services.AddScoped<CP6.Core.Services.Plm.RequirementSetDecisionDeliveryV1>();
builder.Services.AddSingleton<CP6.Core.Services.Plm.IRequirementSetWithdrawalTransportV1>(sp=>new CP6.WebApi.Services.RequirementSetWithdrawalTransportV1(
    builder.Configuration.GetSection("RequirementSetReviewWithdrawalDelivery").Get<CP6.WebApi.Services.ToolApprovalDeliveryOptionsV1>()??new(),crmOidc,
    sp.GetRequiredService<CP6.WebApi.Services.ApprovalIntakeRegistryV2>(),builder.Environment.IsDevelopment()));
builder.Services.AddScoped<CP6.Core.Services.Plm.RequirementSetWithdrawalDeliveryV1>();
builder.Services.AddScoped<CP6.Core.Services.Plm.RequirementSetApplicationDeliveryV1>();
builder.Services.AddScoped<CP6.Core.Services.Plm.RequirementSetReceiptRecoveryV1>();
builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.RequirementSetReviewPipelineWorkerV1>();
builder.Services.AddSingleton<CP6.Core.Services.Wms.ILocationRuleReviewSubmissionTransportV1>(sp=>new CP6.WebApi.Services.LocationRuleReviewSubmissionTransportV1(
    builder.Configuration.GetSection("LocationRuleReviewSubmissionDelivery").Get<CP6.WebApi.Services.ToolApprovalDeliveryOptionsV1>()??new(),crmOidc,
    sp.GetRequiredService<CP6.WebApi.Services.ApprovalIntakeRegistryV2>(),builder.Environment.IsDevelopment()));
builder.Services.AddScoped<CP6.Core.Services.Wms.LocationRuleReviewDeliveryV1>();
builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.LocationRuleReviewSubmissionWorkerV1>();
builder.Services.AddScoped(sp=>new CP6.Core.Services.Wms.LocationRuleReviewFactReceiverV1(sp.GetRequiredService<CP6Context>(),
    sp.GetRequiredService<CP6.Core.Services.Sys.ScopeAuthorizationFenceV1>(),sp.GetRequiredService<CP6.WebApi.Services.ApprovalFactReceiverServiceAuthorityV2>(),
    sp.GetRequiredService<CP6.Core.Services.Oa.ApprovalDecisionSourceV2>(),sp.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>()));
builder.Services.AddSingleton<CP6.Core.Services.Wms.ILocationRuleDecisionTransportV1>(sp=>new CP6.WebApi.Services.LocationRuleDecisionTransportV1(
    builder.Configuration.GetSection("LocationRuleReviewDecisionDelivery").Get<CP6.WebApi.Services.ApprovalDecisionDeliveryOptionsV2>()??new(),crmOidc,
    sp.GetRequiredService<CP6.WebApi.Services.ApprovalFactReceiverRegistryV2>(),builder.Environment.IsDevelopment()));
builder.Services.AddSingleton<CP6.Core.Services.Wms.ILocationRuleApplicationTransportV1>(sp=>new CP6.WebApi.Services.LocationRuleApplicationTransportV1(
    builder.Configuration.GetSection("LocationRuleReviewReceiptDelivery").Get<CP6.WebApi.Services.ToolApprovalDeliveryOptionsV1>()??new(),crmOidc,
    sp.GetRequiredService<CP6.WebApi.Services.ApprovalIntakeRegistryV2>(),builder.Environment.IsDevelopment()));
builder.Services.AddSingleton<CP6.Core.Services.Wms.ILocationRuleReceiptChainTransportV1>(sp=>new CP6.WebApi.Services.LocationRuleReceiptChainTransportV1(
    builder.Configuration.GetSection("LocationRuleReviewReceiptRecovery").Get<CP6.WebApi.Services.ApprovalDecisionDeliveryOptionsV2>()??new(),crmOidc,
    sp.GetRequiredService<CP6.WebApi.Services.ApprovalFactReceiverRegistryV2>(),builder.Environment.IsDevelopment()));
builder.Services.AddScoped<CP6.Core.Services.Wms.LocationRuleDecisionDeliveryV1>();
builder.Services.AddSingleton<CP6.Core.Services.Wms.ILocationRuleWithdrawalTransportV1>(sp=>new CP6.WebApi.Services.LocationRuleWithdrawalTransportV1(
    builder.Configuration.GetSection("LocationRuleReviewWithdrawalDelivery").Get<CP6.WebApi.Services.ToolApprovalDeliveryOptionsV1>()??new(),crmOidc,
    sp.GetRequiredService<CP6.WebApi.Services.ApprovalIntakeRegistryV2>(),builder.Environment.IsDevelopment()));
builder.Services.AddScoped<CP6.Core.Services.Wms.LocationRuleWithdrawalDeliveryV1>();
builder.Services.AddScoped<CP6.Core.Services.Wms.LocationRuleApplicationDeliveryV1>();
builder.Services.AddScoped<CP6.Core.Services.Wms.LocationRuleReceiptRecoveryV1>();
builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.LocationRuleReviewPipelineWorkerV1>();
builder.Services.AddScoped(sp=>new CP6.Core.Services.Plm.IterationReviewFactReceiverV1(sp.GetRequiredService<CP6Context>(),
    sp.GetRequiredService<CP6.Core.Services.Sys.ScopeAuthorizationFenceV1>(),sp.GetRequiredService<CP6.WebApi.Services.ApprovalFactReceiverServiceAuthorityV2>(),
    sp.GetRequiredService<CP6.Core.Services.Oa.ApprovalDecisionSourceV2>(),sp.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>()));
builder.Services.AddSingleton<CP6.Core.Services.Plm.IIterationDecisionTransportV1>(sp=>new CP6.WebApi.Services.IterationDecisionTransportV1(
    builder.Configuration.GetSection("IterationReviewDecisionDelivery").Get<CP6.WebApi.Services.ApprovalDecisionDeliveryOptionsV2>()??new(),crmOidc,
    sp.GetRequiredService<CP6.WebApi.Services.ApprovalFactReceiverRegistryV2>(),builder.Environment.IsDevelopment()));
builder.Services.AddSingleton<CP6.Core.Services.Plm.IIterationApplicationTransportV1>(sp=>new CP6.WebApi.Services.IterationApplicationTransportV1(
    builder.Configuration.GetSection("IterationReviewReceiptDelivery").Get<CP6.WebApi.Services.ToolApprovalDeliveryOptionsV1>()??new(),crmOidc,
    sp.GetRequiredService<CP6.WebApi.Services.ApprovalIntakeRegistryV2>(),builder.Environment.IsDevelopment()));
builder.Services.AddSingleton<CP6.Core.Services.Plm.IIterationReceiptChainTransportV1>(sp=>new CP6.WebApi.Services.IterationReceiptChainTransportV1(
    builder.Configuration.GetSection("IterationReviewReceiptRecovery").Get<CP6.WebApi.Services.ApprovalDecisionDeliveryOptionsV2>()??new(),crmOidc,
    sp.GetRequiredService<CP6.WebApi.Services.ApprovalFactReceiverRegistryV2>(),builder.Environment.IsDevelopment()));
builder.Services.AddScoped<CP6.Core.Services.Plm.IterationDecisionDeliveryV1>();
builder.Services.AddSingleton<CP6.Core.Services.Plm.IIterationWithdrawalTransportV1>(sp=>new CP6.WebApi.Services.IterationWithdrawalTransportV1(
    builder.Configuration.GetSection("IterationReviewWithdrawalDelivery").Get<CP6.WebApi.Services.ToolApprovalDeliveryOptionsV1>()??new(),crmOidc,
    sp.GetRequiredService<CP6.WebApi.Services.ApprovalIntakeRegistryV2>(),builder.Environment.IsDevelopment()));
builder.Services.AddScoped<CP6.Core.Services.Plm.IterationWithdrawalDeliveryV1>();
builder.Services.AddScoped<CP6.Core.Services.Plm.IterationApplicationDeliveryV1>();
builder.Services.AddScoped<CP6.Core.Services.Plm.IterationReceiptRecoveryV1>();
builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.IterationReviewPipelineWorkerV1>();
builder.Services.AddScoped<CP6.Core.Services.Wms.ToolMaintenanceMasterOwnerV1>();
builder.Services.AddSingleton(_ => new CP6.Core.Services.Wms.ToolActualRuntimeV1(
    Guid.TryParse(builder.Configuration["Wms:ToolActual:EnvironmentId"], out var toolActualEnvironment) ? toolActualEnvironment : Guid.Empty,
    builder.Configuration["Wms:ToolActual:Mode"] ?? ""));
builder.Services.AddScoped<CP6.Core.Services.Wms.ToolActualUsageOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Wms.ToolRegistrationOwnerV1>();
CP6.Core.Services.Sys.DataScopeRegistry.Register("wms-outbound-routing", "出库路由原记录", new[] { 1, 2, 3, 4, 5 }, 1);
CP6.Core.Services.Sys.FieldRegistry.Register("wms-outbound-routing", new[] { "CustomerCd", "ProductCdPrefix", "Remarks", "RuleName" }.Select(f => new CP6.Core.Services.Sys.FieldRegistry.Field(f, f)).ToArray());
builder.Services.AddScoped(sp => new CP6.Core.Services.Wms.OutboundRoutingOwnerV1(sp.GetRequiredService<CP6.Core.EFDbContext.CP6Context>(), sp.GetRequiredService<CP6.Core.Services.Integration.OperationsOwnerV1>(), builder.Configuration.GetValue<bool>("OutboundRouting:Enabled")));
CP6.Core.Services.Sys.DataScopeRegistry.Register("wms-report-center", "当前库存及原流水观察", new[] { 1, 2, 3, 4, 5 }, 1);
CP6.Core.Services.Sys.FieldRegistry.Register("wms-report-center", new[] { "OperatorCd", "OwnerCd", "Remark" }.Select(f => new CP6.Core.Services.Sys.FieldRegistry.Field(f, f)).ToArray());
CP6.Core.Services.Sys.DataScopeRegistry.Register("wms-kitting", "套件主数据及历史订单", new[] { 1, 2, 3, 4, 5 }, 1);
CP6.Core.Services.Sys.FieldRegistry.Register("wms-kitting", new[] { "ComponentName", "ExecutedTxnNos", "KitName", "OperatorCd", "Remarks" }.Select(f => new CP6.Core.Services.Sys.FieldRegistry.Field(f, f)).ToArray());
CP6.Core.Services.Sys.DataScopeRegistry.Register("wms-vmi", "VMI当前观察与历史估算", new[] { 1, 2, 3, 4, 5 }, 1);
CP6.Core.Services.Sys.FieldRegistry.Register("wms-vmi", new[] { "BillingAmount", "CustomerName", "DailyStorageRate", "Remarks" }.Select(f => new CP6.Core.Services.Sys.FieldRegistry.Field(f, f)).ToArray());
CP6.Core.Services.Sys.DataScopeRegistry.Register("wms-slotting", "库位优化历史观察", new[] { 1, 2, 3, 4, 5 }, 1);
CP6.Core.Services.Sys.FieldRegistry.Register("wms-slotting", new[] { "ApproverCd", "RecommendationsJson", "Remarks" }.Select(f => new CP6.Core.Services.Sys.FieldRegistry.Field(f, f)).ToArray());
CP6.Core.Services.Sys.DataScopeRegistry.Register("wms-cross-dock", "越库历史观察", new[] { 1, 2, 3, 4, 5 }, 1);
CP6.Core.Services.Sys.FieldRegistry.Register("wms-cross-dock", new[] { "CustomerCd", "OperatorCd", "Remarks", "SupplierCd" }.Select(f => new CP6.Core.Services.Sys.FieldRegistry.Field(f, f)).ToArray());
CP6.Core.Services.Sys.DataScopeRegistry.Register("wms-lot-trace", "批次追溯与召回标记", new[] { 1, 2, 3, 4, 5 }, 1);
CP6.Core.Services.Sys.FieldRegistry.Register("wms-lot-trace", new[] { "OperatorCd", "Remark", "CustomerName", "SupplierName" }.Select(f => new CP6.Core.Services.Sys.FieldRegistry.Field(f, f)).ToArray());
CP6.Core.Services.Sys.DataScopeRegistry.Register("wms-material-shortage", "材料缺料跟进", new[] { 1, 2, 3, 4, 5 }, 1);
CP6.Core.Services.Sys.FieldRegistry.Register("wms-material-shortage", new[] { new CP6.Core.Services.Sys.FieldRegistry.Field("Remark", "跟进备注") });
CP6.Core.Services.Sys.FieldRegistry.Register("wms-replenish", new[] { "OperatorCd", "Remarks" }
    .Select(f => new CP6.Core.Services.Sys.FieldRegistry.Field(f, f)).ToArray());
CP6.Core.Services.Sys.DataScopeRegistry.Register("wms-mobile", "Mobile tasks", new[] { 1, 2, 3, 4, 5 }, 1);
CP6.Core.Services.Sys.FieldRegistry.Register("wms-mobile", new[] { "AssignedTo", "ExceptionDescription", "Instruction", "Remarks" }
    .Select(f => new CP6.Core.Services.Sys.FieldRegistry.Field(f, f)).ToArray());
CP6.Core.Services.Sys.DataScopeRegistry.Register(CP6.Core.Services.Erp.FormalQuoteOwnerV1.Resource, "正式报价", [1, 2, 3, 4, 5], 1);
CP6.Core.Services.Sys.FieldRegistry.Register(CP6.Core.Services.Erp.FormalQuoteOwnerV1.Resource,
    new CP6.Core.Services.Sys.FieldRegistry.Field("Amount", "报价金额"),
    new CP6.Core.Services.Sys.FieldRegistry.Field("UnitPrice", "报价单价"));
CP6.Core.Services.Sys.DataScopeRegistry.Register(CP6.Core.Services.Erp.SheetPricePreflightV1.Resource, "板纸价格原件预检", [5], 5);
CP6.Core.Services.Sys.FieldRegistry.Register(CP6.Core.Services.Erp.SheetPricePreflightV1.Resource, new CP6.Core.Services.Sys.FieldRegistry.Field("UnitPrice", "板纸单价"));
CP6.Core.Services.Sys.DataScopeRegistry.Register(CP6.Core.Services.Erp.EstimateSheetPriceOwnerV2.Resource, "估算板纸成本", [1, 2, 3, 4, 5], 1);
CP6.Core.Services.Sys.FieldRegistry.Register(CP6.Core.Services.Erp.EstimateSheetPriceOwnerV2.Resource,
    new CP6.Core.Services.Sys.FieldRegistry.Field("Amount", "材料金额"),
    new CP6.Core.Services.Sys.FieldRegistry.Field("UnitPrice", "材料单价"));
CP6.Core.Services.Sys.DataScopeRegistry.Register(CP6.Core.Services.Plan.ItemPlanningPolicyOwnerV1.Resource, "品目计划策略", [5], 5);
CP6.Core.Services.Sys.FieldRegistry.Register(CP6.Core.Services.Plan.ItemPlanningPolicyOwnerV1.Resource, CP6.Core.Services.Plan.ItemPlanningPolicyOwnerV1.Fields);
CP6.Core.Services.Sys.AuthorizationCatalogV1.Seal();

// 共享用量内核（見積与 MRP 共消费，spec §4）
builder.Services.AddScoped<CP6.Core.Services.Common.IMaterialUsageCalculator, CP6.Core.Services.Common.MaterialUsageCalculator>();

// 计划中台（Plan）P1 MRP 净需求地基
builder.Services.AddScoped<CP6.Core.Services.Plan.IItemPlanningPolicyService, CP6.Core.Services.Plan.ItemPlanningPolicyService>();
builder.Services.AddScoped<CP6.Core.Services.Plan.ItemPlanningPolicyOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Plan.ILowLevelCodeService, CP6.Core.Services.Plan.LowLevelCodeService>();
builder.Services.AddScoped<CP6.Core.Services.Plan.ISupplyService, CP6.Core.Services.Plan.SupplyService>();
builder.Services.AddScoped<CP6.Core.Services.Plan.IMrpEngine, CP6.Core.Services.Plan.MrpEngine>();
builder.Services.AddScoped<CP6.Core.Services.Plan.IPlanConvertService, CP6.Core.Services.Plan.PlanConvertService>();
// 转单契约：P1 桩（采购 PR / MES 工单 真实落地后替换实现，DI 按配置切真实/桩 — MP-D4）
builder.Services.AddScoped<CP6.Core.Services.Plan.Contracts.IPlanToPrService, CP6.Core.Services.Plan.Contracts.PlanToPrServiceStub>();
builder.Services.AddScoped<CP6.Core.Services.Plan.Contracts.IPlanToWorkOrderService, CP6.Core.Services.Plan.Contracts.PlanToWorkOrderServiceStub>();
// 工艺路线/成本（A2）：工作中心主数据
builder.Services.AddScoped<CP6.Core.Services.Mes.IWorkCenterService, CP6.Core.Services.Mes.WorkCenterService>();
builder.Services.AddScoped<CP6.Core.Services.Mes.IProcessCostRateService, CP6.Core.Services.Mes.ProcessCostRateService>();

// 4.1 MSBBPA010 見積計算書 相关服务
builder.Services.AddScoped<IEstimateCalcService, EstimateCalcService>();
builder.Services.AddScoped<IMasterDataService, MasterDataService>();

// 4.2 MSBBPA030/040 御見積書 相关服务
builder.Services.AddScoped<IQuotationService, QuotationService>();
builder.Services.AddScoped<CP6.Core.Services.Erp.FormalQuoteOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Erp.QuoteApprovalParticipantV1>();
builder.Services.AddScoped<CP6.Core.Services.Erp.IQuoteDecisionSourceV1, CP6.Core.Services.Erp.QuoteDecisionSourceV1>();
builder.Services.AddScoped<CP6.Core.Services.ErpIntegration.ErpCommerceAuthority>();

// 4.3 MSBBPA050/060 Web 製品マスタ 相关服务
builder.Services.AddScoped<IProductService, ProductService>();
builder.Services.AddScoped<CommercialProductIdentityReader>();
builder.Services.AddScoped<CP6.Core.Services.Mes.ResourceSourceOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Mes.ResourceCapabilityOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Mes.ResourceAssignmentOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Mes.ResourceWriteGateV1>();
builder.Services.AddScoped<CP6.Core.Services.Mes.ResourceFactOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Wms.InventoryIdentityOwnerV1>();
builder.Services.Configure<CP6.Core.Services.Wms.Transfer.TransferEnvironmentOptionsV1>(builder.Configuration.GetSection("TransferEnvironment"));
builder.Services.AddScoped<CP6.Core.Services.Wms.Transfer.TransferEnvironmentOwnerV1>();
CP6.Core.Services.Wms.Reservations.ReservationRegistrationV1.AddReservationRosterV1(builder.Services);
builder.Services.AddScoped<CP6.Core.Services.Wms.Transfer.TransferProductSourcesV1>();
builder.Services.Configure<CP6.Core.Services.Wms.Transfer.TransferRequestOptionsV1>(builder.Configuration.GetSection("TransferRequests"));
builder.Services.AddScoped<CP6.Core.Services.Wms.Transfer.TransferRequestOwnerV1>();
builder.Services.AddScoped<UomProfileOwnerV1>();
builder.Services.AddScoped<UomTimeBasisOwnerV1>();
builder.Services.AddScoped<PlateMoldSourceOwnerV1>();
builder.Services.AddScoped<ToolOrderLinkOwnerV1>();
builder.Services.AddScoped<PlateMoldWriteOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Mes.ResourceTimeOwnerV1>();
builder.Services.AddScoped<CurrencyPolicyOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Plm.EngineeringProductOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Plm.EngineeringRevisionOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Plm.EngineeringRequirementService>();
builder.Services.AddScoped<CP6.Core.Services.Plm.EngineeringIntakeOriginalsV1>();
builder.Services.AddScoped<CP6.Core.Services.Plm.EngineeringIntakeContextService>();
builder.Services.AddScoped<CP6.Core.Services.Plm.RequirementSetService>();
builder.Services.AddScoped<CP6.Core.Services.Plm.EngineeringIterationService>();
builder.Services.AddScoped<CP6.Core.Services.Plm.EngineeringDeviationPolicyService>();
builder.Services.AddScoped<CP6.Core.Services.Plm.DeviationClaimService>();
builder.Services.AddScoped<CP6.Core.Services.Plm.ReleaseUseAuthorizationService>();
builder.Services.AddScoped<CP6.Core.Services.Plm.TechnicalReleaseDeliveryService>();
builder.Services.AddScoped<CP6.Core.Services.Plm.TechnicalDeliveryWorkerV1>();
builder.Services.AddScoped<CP6.Core.Services.Plm.IEngineeringReleaseReceiptSourceV1>(sp =>
    new CP6.Core.Services.Plm.TechnicalReleaseLinkV1(sp.GetRequiredService<OperationsOwnerV1>(),
        sp.GetRequiredService<CP6.Core.Services.Sys.ScopeAuthorizationFenceV1>(),
        () => sp.GetRequiredService<CP6.Core.Services.Plm.TechnicalReleaseDeliveryService>()));
builder.Services.AddScoped<CP6.Core.Services.Mes.ExecutionIntentService>();
builder.Services.AddScoped<CP6.Core.Services.Plm.ReleaseReservationService>();
builder.Services.AddScoped<CP6.Core.Services.Plm.IterationCandidateService>();
builder.Services.AddScoped<CP6.Core.Services.Plm.IterationReviewOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Plm.RequirementSetReviewOwnerV1>();
builder.Services.AddScoped(sp=>new CP6.Core.Services.Wms.LocationRuleReviewSourceV1(sp.GetRequiredService<CP6Context>(),builder.Configuration["LocationRuleReview:EvidenceMode"]??""));
builder.Services.AddScoped<CP6.Core.Services.Wms.LocationRuleReviewOwnerV1>();
builder.Services.AddSingleton(new CP6.Core.Services.Plm.RequirementEvaluationRuntimeV1(builder.Configuration["RequirementEvaluation:EvidenceMode"] ?? ""));
builder.Services.AddScoped<CP6.Core.Services.Plm.RequirementEvaluationService>();
builder.Services.AddScoped<CP6.Core.Services.Plm.EngineeringSourceCheckService>();
builder.Services.AddScoped<CP6.Core.Services.Plm.EngineeringRoutingOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Plm.EngineeringBomOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Plm.ConfigurationSubstitutionService>();
builder.Services.AddScoped<CP6.Core.Services.Plm.EngineeringManufacturingOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Plm.EngineeringOutputRelationsOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Plm.EngineeringBaselineOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Plm.EngineeringQuoteOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Plm.IEngineeringQuoteOwnerV1>(services =>
    services.GetRequiredService<CP6.Core.Services.Plm.EngineeringQuoteOwnerV1>());
builder.Services.AddSingleton<CP6.Core.Services.Pub.IFileContentInspectorV1, CP6.Core.Services.Pub.DefenderFileContentInspectorV1>();
builder.Services.Configure<CP6.Core.Services.Pub.FileDispositionOptionsV1>(builder.Configuration.GetSection("FileContent:Disposition"));
builder.Services.AddScoped<CP6.Core.Services.Pub.FileContentOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Pub.FormFileContentV2>();
builder.Services.AddScoped<CP6.Core.Services.Plm.ControlledDocumentOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Plm.ControlledDocumentReviewOwnerV1>();
builder.Services.AddSingleton(new CP6.Core.Services.Mes.QualitySpecificationRuntimeV1(builder.Configuration["QualitySpecification:EvidenceMode"] ?? ""));
builder.Services.AddScoped<CP6.Core.Services.Mes.QualitySpecificationAuthorityService>();
builder.Services.AddScoped<CP6.Core.Services.Mes.QualityPolicyOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Mes.IpqcParticipantV1>();
builder.Services.AddScoped<CP6.Core.Services.Mes.IQualityPolicyEvidenceSourceV1, CP6.Core.Services.Mes.IpqcSnapshotReaderV1>();
builder.Services.AddScoped<CP6.Core.Services.Mes.IQualityPolicyPopulationSourceV1>(sp => sp.GetRequiredService<CP6.Core.Services.Mes.IpqcParticipantV1>());
builder.Services.AddScoped<CP6.Core.Services.Mes.IQualityPolicyEvidenceSourceV1>(sp => sp.GetRequiredService<CP6.Core.Services.Mes.IpqcParticipantV1>());
builder.Services.AddScoped<CP6.Core.Services.Mes.IQualityFamilyChangeSourceV1>(sp => sp.GetRequiredService<CP6.Core.Services.Mes.IpqcParticipantV1>());
builder.Services.AddScoped<CP6.Core.Services.Mes.IQualityConsumerResultSourceV1>(sp => sp.GetRequiredService<CP6.Core.Services.Mes.IpqcParticipantV1>());
builder.Services.AddScoped<CP6.Core.Services.Mes.IOutputInspectionSourceV1, CP6.Core.Services.Mes.IpqcOutputPolicyV1>();
builder.Services.AddScoped<CP6.Core.Services.Mes.IpqcOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Mes.IpqcApprovalV1>();
builder.Services.AddScoped<CP6.Core.Services.Oa.ApprovalBusinessEvidenceV2>();
builder.Services.AddScoped<CP6.Core.Services.Wms.FeatureApproval>();
builder.Services.AddScoped<CP6.Core.Services.Oa.NativeInboxOwnerV2>();
builder.Services.AddScoped<CP6.Core.Services.Oa.TaskDelegationOwnerV2>();
builder.Services.AddScoped<CP6.Core.Services.Plm.ToolSpecificationOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Plm.ToolAssociationOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Plm.ToolAssociationEngineeringOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Plm.ToolAssociationPhysicalOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Plm.ConfigurationRuleOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Plm.EngineeringProductMappingService>();
builder.Services.AddScoped<CommercialProductUnitOwnerV1>();
// 仕掛チェック：mcframe7 連携無し時は NoOp 実装（Phase 3 で実装差替え）
builder.Services.AddScoped<IWipCheckService, NoOpWipCheckService>();

// 4.4 MSBBPA070/080/090 Web 受注 相关服务
builder.Services.AddScoped<IOrderService, OrderService>();
builder.Services.AddScoped(sp => new OrderPriceCorrectionOwnerV1(sp.GetRequiredService<CP6Context>(),
    sp.GetRequiredService<IHttpContextAccessor>(), ct => CP6.WebApi.Services.OrderPriceCorrectionAuthenticationV1
        .CurrentActor(sp.GetRequiredService<IHttpContextAccessor>().HttpContext, ct)));
builder.Services.AddScoped(sp => new OrderReadOwnerV1(sp.GetRequiredService<CP6Context>(),
    sp.GetRequiredService<IHttpContextAccessor>(), ct => CP6.WebApi.Services.OrderPriceCorrectionAuthenticationV1
        .CurrentActor(sp.GetRequiredService<IHttpContextAccessor>().HttpContext, ct)));
builder.Services.AddScoped<OrderSourceReader>();
builder.Services.AddScoped<SalesOrderDraftSourcesV1>();
builder.Services.AddScoped<SalesOrderDraftOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Plan.DemandSourceIntake>();
builder.Services.AddScoped(sp => new OrderWriteOwnerV1(sp.GetRequiredService<CP6Context>(),
    sp.GetRequiredService<IHttpContextAccessor>(), ct => CP6.WebApi.Services.OrderPriceCorrectionAuthenticationV1
        .CurrentActor(sp.GetRequiredService<IHttpContextAccessor>().HttpContext, ct)));
builder.Services.AddScoped(sp => sp.GetRequiredService<CP6.Core.Services.Pur.GrResumeIdentityV1>()
    .Owner(sp.GetRequiredService<CP6Context>(), CP6.Core.Services.Sys.AuthorizationCatalogV1.Capture) ??
    new CP6.Core.Services.Integration.OperationsOwnerV1(sp.GetRequiredService<CP6Context>(),
    sp.GetRequiredService<IHttpContextAccessor>(), ct => CP6.WebApi.Services.OrderPriceCorrectionAuthenticationV1
        .CurrentActor(sp.GetRequiredService<IHttpContextAccessor>().HttpContext, ct),
    CP6.Core.Services.Sys.AuthorizationCatalogV1.Capture, new CP6.WebApi.Services.MesCompletionSessionAuthorityV1(sp)));
builder.Services.AddScoped<IUnshippedOrderService, UnshippedOrderService>();
builder.Services.AddScoped<CP6.Core.Services.Sys.WorkspaceMetricsV1>();
builder.Services.AddScoped<CP6.Core.Services.Sys.WorkspacePreferencesV1>();
builder.Services.AddScoped<CP6.Core.Services.Sys.WorkspaceNavigationV1>();
builder.Services.AddScoped<CP6.Core.Services.Sys.DictionaryMutationOwnerV1>(sp =>
{
    var http = sp.GetRequiredService<IHttpContextAccessor>().HttpContext;
    return new CP6.Core.Services.Sys.DictionaryMutationOwnerV1(sp.GetRequiredService<CP6.Core.EFDbContext.CP6Context>(),
        sp.GetRequiredService<CP6.Core.Services.Sys.IamAdministrationV1>(),
        http == null ? null : CP6.WebApi.Services.TenantAdministrationHttpV1.Session(http, sp),
        http?.RequestAborted ?? CancellationToken.None);
});
builder.Services.AddScoped<CP6.Core.Services.Sys.OperationLogOwnerV1>(sp =>
{
    var http = sp.GetRequiredService<IHttpContextAccessor>().HttpContext;
    return new CP6.Core.Services.Sys.OperationLogOwnerV1(sp.GetRequiredService<CP6.Core.EFDbContext.CP6Context>(),
        sp.GetRequiredService<CP6.Core.Services.Sys.IamAdministrationV1>(),
        http == null ? null : CP6.WebApi.Services.TenantAdministrationHttpV1.Session(http, sp),
        http?.RequestAborted ?? CancellationToken.None,
        Guid.TryParse(http?.User.FindFirst("impersonator_id")?.Value, out var actual) ? actual : null);
});
builder.Services.AddScoped<CP6.Core.Services.Sys.AuditBrowseV1>();
builder.Services.AddScoped<CP6.Core.Services.Sys.PlatformAuditReadV1>();
builder.Services.AddScoped<CP6.Core.Services.Sys.FieldAuditReadOwnerV1>();
builder.Services.AddScoped<ICreditNoteService, CreditNoteService>();
builder.Services.AddScoped<IBridgeHealthService, BridgeHealthService>();
builder.Services.AddScoped<IOrderTraceService, OrderTraceService>();
builder.Services.AddScoped<IBackorderService, BackorderService>();
builder.Services.AddScoped<IOtdReportService, OtdReportService>();
// Gap 4.3 多通貨 — 為替レート（受注時凍結 + マスタ CRUD）
builder.Services.AddScoped<IFxRateService, FxRateService>();
// PA090 POWER EGG WF 起票：実環境では HTTP 実装に差し替え
builder.Services.AddScoped<IPowerEggWorkflowService, NoOpPowerEggWorkflowService>();

// 4.5 MSBBPA100/110/120 FSC・取引先マスタ
builder.Services.AddScoped<IBusinessPartnerService, BusinessPartnerService>();
builder.Services.AddScoped<CP6.Core.Services.Erp.BusinessPartnerIdentityOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Erp.BusinessPartnerWorkspaceV1>();
if (builder.Configuration.GetValue<bool>("BusinessPartnerMapping:WorkerEnabled"))
    builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.BusinessPartnerMappingWorkerV1>();
builder.Services.AddScoped<CP6.Core.Services.Fin.BusinessPartnerFinanceReferenceReader>();
builder.Services.AddScoped<IFscChecklistService, FscChecklistService>();

// 4.6 MSBBPA130/140/150 シート単価・版型/木型マスタ
builder.Services.AddScoped<ISheetUnitPriceService, SheetUnitPriceService>();
builder.Services.AddScoped<CP6.Core.Services.Erp.SheetPricePreflightV1>();
builder.Services.AddScoped<CP6.Core.Services.Erp.SheetPricePublicationV1>();
builder.Services.AddScoped<CP6.Core.Services.Erp.EstimateSheetPriceOwnerV2>();
builder.Services.AddScoped<IPlateMoldService, PlateMoldService>();
// PA140 §8 PE API 版型発注書連携：実環境では HTTP 実装に差し替え
builder.Services.AddScoped<IPlateMoldPeApiService, NoOpPlateMoldPeApiService>();

// 4.7 MSBBME010〜090 MES 製造執行 相关服务
builder.Services.AddScoped<CP6.Core.Services.Mes.IMesSequenceService, CP6.Core.Services.Mes.MesSequenceService>();
builder.Services.AddScoped<CP6.Core.Services.Mes.IWorkOrderService, CP6.Core.Services.Mes.WorkOrderService>();
builder.Services.AddScoped<CP6.Core.Services.Mes.WorkOrderReleaseOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Mes.WorkOrderTechnicalInboxV1>();
builder.Services.AddScoped<CP6.Core.Services.Mes.ProductionExecutionOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Mes.FinalOutputOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Mes.IProductionBasisProviderV1>(services =>
    services.GetRequiredService<CP6.Core.Services.Mes.ProductionExecutionOwnerV1>());
builder.Services.AddScoped<CP6.Core.Services.Mes.MaterialObligationOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Mes.IMaterialResidualReaderV1>(
    sp => sp.GetRequiredService<CP6.Core.Services.Mes.MaterialObligationOwnerV1>());
builder.Services.AddScoped<CP6.Core.Services.Mes.IBackflushService, CP6.Core.Services.Mes.BackflushService>();
builder.Services.AddScoped<CP6.Core.Services.Mes.IProductionResultService, CP6.Core.Services.Mes.ProductionResultService>();
builder.Services.AddScoped<CP6.Core.Services.Mes.QualityInspectionService>();
builder.Services.AddScoped<CP6.Core.Services.Mes.IQualityInspectionService>(sp => sp.GetRequiredService<CP6.Core.Services.Mes.QualityInspectionService>());
builder.Services.AddScoped<CP6.Core.Services.Mes.IDefectRecordService, CP6.Core.Services.Mes.DefectRecordService>();
builder.Services.AddScoped<CP6.Core.Services.Mes.IPlanningBoardService, CP6.Core.Services.Mes.PlanningBoardService>();
builder.Services.AddScoped<CP6.Core.Services.Mes.MesDashboardService>();
builder.Services.AddScoped<CP6.Core.Services.Mes.IMesDashboardService>(sp=>sp.GetRequiredService<CP6.Core.Services.Mes.MesDashboardService>());
builder.Services.AddScoped<CP6.Core.Services.Mes.IMachineService, CP6.Core.Services.Mes.MachineService>();
builder.Services.AddScoped<CP6.Core.Services.Mes.OeeService>();
builder.Services.AddScoped<CP6.Core.Services.Mes.IOeeService>(sp => sp.GetRequiredService<CP6.Core.Services.Mes.OeeService>());
builder.Services.AddScoped<CP6.Core.Services.Integration.IOeeWorkerV1>(sp => sp.GetRequiredService<CP6.Core.Services.Mes.OeeService>());
builder.Services.AddScoped<CP6.Core.Services.Mes.MesDashboardDapperService>();
// Gap 3.3 生産計画達成率レポート
builder.Services.AddScoped<CP6.Core.Services.Mes.IPlanAchievementService, CP6.Core.Services.Mes.PlanAchievementService>();

// 4.8 MSBBWM010〜090 WMS 倉庫管理 Phase 1 コア
builder.Services.AddScoped<CP6.Core.Services.Wms.IWmsSequenceService, CP6.Core.Services.Wms.WmsSequenceService>();
builder.Services.AddScoped<CP6.Core.Services.Wms.IStockMovementService>(sp => new CP6.Core.Services.Wms.StockMovementService(
    sp.GetRequiredService<CP6Context>(), sp.GetRequiredService<CP6.Core.Services.Wms.IWmsSequenceService>(),
    sp.GetService<CP6.Core.Services.Wms.IWmsNotifier>(), sp.GetService<CP6.Core.Services.Integration.IStockFinBridge>(),
    sp.GetRequiredService<CP6.Core.Services.Integration.OperationsOwnerV1>(),
    sp.GetService<CP6.Core.Persistence.Tenancy.TenantStockReadStore>()));
builder.Services.AddScoped<CP6.Core.Services.Wms.IStockQcService, CP6.Core.Services.Wms.StockQcService>();
builder.Services.AddScoped<CP6.Core.Services.Wms.IStockDwellService, CP6.Core.Services.Wms.StockDwellService>();
builder.Services.AddScoped<CP6.Core.Services.Wms.IMaterialShortageService, CP6.Core.Services.Wms.MaterialShortageService>();
builder.Services.AddScoped<CP6.Core.Services.Wms.IMaterialShortageNotifier, CP6.Core.Services.Wms.MaterialShortageNotifier>();

// 4.9 MSBBWM030/040 WMS Phase 2 入庫
builder.Services.AddScoped<CP6.Core.Services.Wms.IInboundService, CP6.Core.Services.Wms.InboundService>();

// 4.10 MSBBWM050/070/080 WMS Phase 3 出庫・出荷
builder.Services.AddScoped<CP6.Core.Services.Wms.IOutboundService, CP6.Core.Services.Wms.OutboundService>();

// 4.10.1 Gap 4.2 / T14 — 多倉庫ルーティング（出庫引当の倉庫候補解決）
// appsettings.json の OutboundRouting:Enabled で切替（既定 false＝従来の単一倉庫引当を維持）。
// 無効時は NoOp 実装でヘッダ倉庫のみを返すため、既存挙動・テストに影響なし。
var outboundRoutingEnabled = builder.Configuration.GetValue<bool?>("OutboundRouting:Enabled") ?? false;
if (outboundRoutingEnabled)
{
    builder.Services.AddScoped<CP6.Core.Services.Wms.IOutboundRoutingService, CP6.Core.Services.Wms.OutboundRoutingService>();
}
else
{
    builder.Services.AddScoped<CP6.Core.Services.Wms.IOutboundRoutingService, CP6.Core.Services.Wms.NoOpOutboundRoutingService>();
}

// 4.11 MSBBWM090 + WM-DASH WMS Phase 4 棚卸・ダッシュボード
CP6.WebApi.Configuration.StockReadTenancyConfiguration.Add(
    builder.Services, builder.Configuration, database, databaseConnection);
builder.Services.AddScoped<CP6.Core.Services.Wms.IStockTakeService, CP6.Core.Services.Wms.StockTakeService>();
builder.Services.AddScoped<CP6.Core.Services.Wms.IWmsDashboardService, CP6.Core.Services.Wms.WmsDashboardService>();

// 4.13 MSBBWM100/150/170 WMS Phase 5 拡張（QC検品 + RMA + FEFO期限）
builder.Services.AddScoped<CP6.Core.Services.Wms.IExpiryService, CP6.Core.Services.Wms.ExpiryService>();
builder.Services.AddScoped<CP6.Core.Services.Wms.IQcInspectionService, CP6.Core.Services.Wms.QcInspectionService>();
CP6.Core.Services.Wms.IqcInspectionOwnerV1.Register(builder.Services);
CP6.Core.Services.Fin.InventoryValuation.InventoryValuationOwnerV1.Register(builder.Services);
builder.Services.AddScoped<CP6.Core.Services.Wms.IRmaService, CP6.Core.Services.Wms.RmaService>();

// 4.14 WMS SignalR 通知（依存逆転 — Core は IWmsNotifier のみ依存、SignalR 実装は WebApi 層）
builder.Services.AddScoped<CP6.Core.Services.Wms.IWmsNotifier, CP6.WebApi.Services.SignalRWmsNotifier>();

// 4.15 MSBBWM160 ロット追溯（純クエリ、新規テーブルなし）
builder.Services.AddScoped<CP6.Core.Services.Wms.ILotTraceService, CP6.Core.Services.Wms.LotTraceService>();

// 4.16 MSBBWM140 キッティング・組立
builder.Services.AddScoped<CP6.Core.Services.Wms.IKittingService, CP6.Core.Services.Wms.KittingService>();
builder.Services.AddScoped<CP6.Core.Services.Wms.KitPlanningOwnerV1>();

// 4.17 MSBBWM110/120/130 Logistics（スロッティング + 補充 + クロスドック）
builder.Services.AddScoped<CP6.Core.Services.Wms.ICrossDockService, CP6.Core.Services.Wms.CrossDockService>();
builder.Services.AddScoped<CP6.Core.Services.Wms.IReplenishService, CP6.Core.Services.Wms.ReplenishService>();
builder.Services.AddScoped<CP6.Core.Services.Wms.Replenish.ReplenishPlanningOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Mes.Scheduling.SchedulingOwnerV1>();
builder.Services.Configure<CP6.Core.Services.Mes.Scheduling.SchedulingSimulationOptionsV1>(builder.Configuration.GetSection("SchedulingSimulation"));
builder.Services.Configure<CP6.Core.Services.Wms.Replenish.ReplenishSimulationOptionsV1>(builder.Configuration.GetSection("ReplenishSimulation"));
builder.Services.AddScoped<CP6.Core.Services.Wms.ISlottingService, CP6.Core.Services.Wms.SlottingService>();

// 4.18 MSBBWM200/230/240/250 紙器業特化（原紙ロール + インキ + パレット + VMI）
builder.Services.AddScoped<CP6.Core.Services.Wms.IPaperRollService>(sp =>
{
    var http = sp.GetRequiredService<IHttpContextAccessor>().HttpContext;
    return new CP6.Core.Services.Wms.PaperRollService(sp.GetRequiredService<CP6.Core.EFDbContext.CP6Context>(),
        sp.GetRequiredService<CP6.Core.Services.Wms.IWmsSequenceService>(),
        sp.GetRequiredService<CP6.Core.Services.Sys.IamAdministrationV1>(),
        http == null ? null : CP6.WebApi.Services.TenantAdministrationHttpV1.Session(http, sp),
        http?.RequestAborted ?? CancellationToken.None);
});
builder.Services.AddScoped<CP6.Core.Services.Wms.IInkService, CP6.Core.Services.Wms.InkService>();
builder.Services.AddScoped<CP6.Core.Services.Wms.IPalletService>(sp =>
{
    var http = sp.GetRequiredService<IHttpContextAccessor>().HttpContext;
    return new CP6.Core.Services.Wms.PalletService(sp.GetRequiredService<CP6.Core.EFDbContext.CP6Context>(),
        sp.GetRequiredService<CP6.Core.Services.Wms.IWmsSequenceService>(),
        sp.GetRequiredService<CP6.Core.Services.Sys.IamAdministrationV1>(),
        http == null ? null : CP6.WebApi.Services.TenantAdministrationHttpV1.Session(http, sp),
        http?.RequestAborted ?? CancellationToken.None);
});
builder.Services.AddScoped<CP6.Core.Services.Wms.IVmiService, CP6.Core.Services.Wms.VmiService>();

// 4.19 MSBBWM210/220/260 紙器業特化 第2弾（残材 + 印版・木型 + サンプル）
builder.Services.AddScoped<CP6.Core.Services.Wms.IRemnantService>(sp =>
{
    var http = sp.GetRequiredService<IHttpContextAccessor>().HttpContext;
    return new CP6.Core.Services.Wms.RemnantService(sp.GetRequiredService<CP6.Core.EFDbContext.CP6Context>(),
        sp.GetRequiredService<CP6.Core.Services.Wms.IWmsSequenceService>(),
        sp.GetRequiredService<CP6.Core.Services.Sys.IamAdministrationV1>(),
        http == null ? null : CP6.WebApi.Services.TenantAdministrationHttpV1.Session(http, sp),
        http?.RequestAborted ?? CancellationToken.None);
});
builder.Services.AddScoped<CP6.Core.Services.Wms.IPlateMoldService, CP6.Core.Services.Wms.PlateMoldService>();
builder.Services.AddScoped<CP6.Core.Services.Wms.ISampleStockService, CP6.Core.Services.Wms.SampleStockService>();

// 4.20 MSBBWM900 帳票センター
builder.Services.AddScoped<CP6.Core.Services.Wms.IReportCenterService, CP6.Core.Services.Wms.ReportCenterService>();
builder.Services.AddScoped<CP6.Core.Services.Wms.ReportAnalyticsOwnerV1>();
builder.Services.Configure<CP6.Core.Services.Wms.AnalyticsCalendarsV1>(builder.Configuration.GetSection("WmsAnalyticsCalendars"));

// 4.x Space 空间数字底座 P1（ch00）
// ITenantContext / TenantMiddleware 已全局注册（S 类合规），Space 不再注册任何租户上下文。
builder.Services.AddScoped<CP6.Core.Services.Space.LocationGeometryService>();
builder.Services.AddScoped<CP6.Core.Services.Space.ISpaceMasterService>(sp =>
{
    var http = sp.GetRequiredService<IHttpContextAccessor>().HttpContext;
    return new CP6.Core.Services.Space.SpaceMasterService(sp.GetRequiredService<CP6.Core.EFDbContext.CP6Context>(),
        sp.GetRequiredService<CP6.Core.Services.Space.LocationGeometryService>(),
        sp.GetRequiredService<CP6.Core.Services.Space.LocationPublishService>(),
        sp.GetRequiredService<CP6.Core.Services.Sys.IamAdministrationV1>(),
        http == null ? null : CP6.WebApi.Services.TenantAdministrationHttpV1.Session(http, sp),
        http?.RequestAborted ?? CancellationToken.None);
});
builder.Services.AddScoped<CP6.Core.Services.Space.ISpaceAnalyticsService, CP6.Core.Services.Space.SpaceAnalyticsService>();
builder.Services.AddScoped<CP6.Core.Services.Space.ICodeEngineService>(sp =>
{
    var http = sp.GetRequiredService<IHttpContextAccessor>().HttpContext;
    return new CP6.Core.Services.Space.CodeEngineService(sp.GetRequiredService<CP6.Core.EFDbContext.CP6Context>(),
        sp.GetRequiredService<CP6.Core.Services.Sys.IamAdministrationV1>(),
        http == null ? null : CP6.WebApi.Services.TenantAdministrationHttpV1.Session(http, sp),
        http?.RequestAborted ?? CancellationToken.None);
});
// 4.x.2 Space ch01 编辑器配套后端（F-1/G-1/G-3/I-1）
builder.Services.AddScoped<CP6.Core.Services.Space.ITemplateService, CP6.Core.Services.Space.TemplateService>();
builder.Services.AddScoped<CP6.Core.Services.Space.SceneGeometryAuthorityV1>(sp =>
{
    var http = sp.GetRequiredService<IHttpContextAccessor>().HttpContext;
    return new CP6.Core.Services.Space.SceneGeometryAuthorityV1(sp.GetRequiredService<CP6.Core.EFDbContext.CP6Context>(),
        sp.GetRequiredService<CP6.Core.Services.Sys.IamAdministrationV1>(),
        http == null ? null : CP6.WebApi.Services.TenantAdministrationHttpV1.Session(http, sp),
        http?.RequestAborted ?? CancellationToken.None);
});
builder.Services.AddScoped<CP6.Core.Services.Space.ISceneService, CP6.Core.Services.Space.SceneService>();
builder.Services.AddScoped<CP6.Core.Services.Space.ISceneIoService, CP6.Core.Services.Space.SceneIoService>();
builder.Services.AddScoped<CP6.Core.Services.Space.IConnectorService, CP6.Core.Services.Space.ConnectorService>();
// 4.x.3 Space ch06 viewer 定位查询（locate/search/detail）
builder.Services.AddScoped<CP6.Core.Services.Space.ISpaceLocateService, CP6.Core.Services.Space.SpaceLocateService>();
// 4.x.1 Space ch04 — 库位发布 + WMS 桩（SpaceBridgeHook 需同时注册具体类和接口，Dispatcher 注入接口）
builder.Services.AddScoped<CP6.Core.Services.Integration.SpaceBridgeHook>();
builder.Services.AddScoped<CP6.Core.Services.Integration.ISpaceBridgeHook, CP6.Core.Services.Integration.SpaceBridgeHook>();
builder.Services.AddScoped<CP6.Core.Services.Space.LocationPublishAuthorityV1>(sp =>
{
    var http = sp.GetRequiredService<IHttpContextAccessor>().HttpContext;
    return new CP6.Core.Services.Space.LocationPublishAuthorityV1(sp.GetRequiredService<CP6.Core.EFDbContext.CP6Context>(),
        sp.GetRequiredService<CP6.Core.Services.Sys.IamAdministrationV1>(),
        http == null ? null : CP6.WebApi.Services.TenantAdministrationHttpV1.Session(http, sp),
        http?.RequestAborted ?? CancellationToken.None);
});
builder.Services.AddScoped<CP6.Core.Services.Space.LocationPublishService>();
builder.Services.AddScoped<CP6.Core.Services.Space.ILocationPublishService>(
    sp => sp.GetRequiredService<CP6.Core.Services.Space.LocationPublishService>());
builder.Services.AddScoped<CP6.Core.Services.Integration.ISpaceNotifier, CP6.WebApi.Services.SignalRSpaceNotifier>(); // 库位発布/停用 SignalR プッシュ（SpaceHub 全播）
// ch04 v1.1 §5.3：真消费端（T_WmsBin 幂等 upsert，方案A 2026-07-05）。回滚开关：换回 NoOpWmsLocationConsumer 即断开。
builder.Services.AddScoped<CP6.Core.Services.Integration.IWmsLocationConsumer, CP6.Core.Services.Wms.WmsBinConsumer>();
builder.Services.AddScoped<CP6.Core.Services.Integration.IWmsBinDeactivator, CP6.Core.Services.Wms.WmsBinDeactivator>(); // ch04 §6 v1.1 停用同步 RPC 真实现（TOCTOU 权威库存判定 + T_WmsBin 停用/墓碑）
builder.Services.AddScoped<CP6.Core.Services.Integration.IWmsStockQuery, CP6.Core.Services.Wms.WmsStockQuery>();
builder.Services.AddScoped<CP6.Core.Services.Integration.IWmsAnalyticsQuery, CP6.Core.Services.Wms.WmsAnalyticsQuery>();
builder.Services.AddScoped<CP6.Core.Services.Integration.IWmsPickTaskQuery, CP6.Core.Services.Wms.WmsPickTaskQuery>();
builder.Services.AddScoped<CP6.Core.Services.Integration.IWmsWorkloadQuery, CP6.Core.Services.Wms.WmsWorkloadQuery>();
builder.Services.AddScoped<CP6.Core.Services.Integration.IWmsDeviceQuery, CP6.Core.Services.Wms.WmsDeviceQuery>();

// 4.21 MSBBWM310/320/330 連携・モバイル・IoT
builder.Services.AddScoped<CP6.Core.Services.Wms.IWcsService>(sp =>
{
    var http = sp.GetRequiredService<IHttpContextAccessor>().HttpContext;
    return new CP6.Core.Services.Wms.WcsService(sp.GetRequiredService<CP6.Core.EFDbContext.CP6Context>(),
        sp.GetRequiredService<CP6.Core.Services.Wms.IWmsSequenceService>(),
        sp.GetRequiredService<CP6.Core.Services.Sys.IamAdministrationV1>(),
        http == null ? null : CP6.WebApi.Services.TenantAdministrationHttpV1.Session(http, sp),
        http?.RequestAborted ?? CancellationToken.None);
});
builder.Services.AddScoped<CP6.Core.Services.Wms.ICarrierService>(sp =>
{
    var http = sp.GetRequiredService<IHttpContextAccessor>().HttpContext;
    return new CP6.Core.Services.Wms.CarrierService(sp.GetRequiredService<CP6.Core.EFDbContext.CP6Context>(),
        sp.GetRequiredService<CP6.Core.Services.Wms.IWmsSequenceService>(),
        sp.GetRequiredService<CP6.Core.Services.Sys.IamAdministrationV1>(),
        http == null ? null : CP6.WebApi.Services.TenantAdministrationHttpV1.Session(http, sp),
        http?.RequestAborted ?? CancellationToken.None);
});
builder.Services.AddSingleton(new CP6.WebApi.Services.TelemetryAuthorityV1(
    new CP6.WebApi.Services.ApprovalIntakeRegistryV2(
        builder.Configuration.GetSection("TelemetryAdapters").Get<CP6.WebApi.Services.ApprovalIntakeOptionsV2>() ?? new(),
        crmOidc, builder.Environment.IsDevelopment()), crmOidc));
builder.Services.AddScoped(sp => sp.GetRequiredService<CP6.WebApi.Services.TelemetryAuthorityV1>().Owner(sp));
builder.Services.AddScoped<CP6.Core.Services.Wms.IIotService>(sp =>
{
    var http = sp.GetRequiredService<IHttpContextAccessor>().HttpContext;
    return new CP6.Core.Services.Wms.IotService(sp.GetRequiredService<CP6.Core.EFDbContext.CP6Context>(),
        sp.GetRequiredService<CP6.Core.Services.Wms.IWmsSequenceService>(),
        sp.GetRequiredService<CP6.Core.Services.Sys.IamAdministrationV1>(),
        http == null ? null : CP6.WebApi.Services.TenantAdministrationHttpV1.Session(http, sp),
        http?.RequestAborted ?? CancellationToken.None);
});

// 4.22 MSBBWM300 モバイル作業指示（RFハンディ）
builder.Services.AddScoped<CP6.Core.Services.Wms.IMobileService, CP6.Core.Services.Wms.MobileService>();
builder.Services.AddScoped<CP6.Core.Services.Wms.IMobileTaskV1Service, CP6.Core.Services.Wms.MobileTaskV1Service>();
builder.Services.AddScoped<CP6.Core.Services.Wms.IWmsAccessScopeProvider, CP6.Core.Services.Wms.WmsAccessScopeProvider>();
builder.Services.AddScoped<CP6.Core.Services.Wms.IWmsRoleScopeService>(sp =>
{
    var http = sp.GetRequiredService<IHttpContextAccessor>().HttpContext;
    return new CP6.Core.Services.Wms.WmsRoleScopeService(sp.GetRequiredService<CP6.Core.EFDbContext.CP6Context>(),
        sp.GetRequiredService<CP6.Core.Services.Sys.IamAdministrationV1>(),
        http == null ? null : CP6.WebApi.Services.TenantAdministrationHttpV1.Session(http, sp),
        http?.RequestAborted ?? CancellationToken.None);
});
builder.Services.AddScoped<CP6.Core.Services.Wms.IWmsFeatureFlagChangeService>(sp =>
{
    var http = sp.GetRequiredService<IHttpContextAccessor>().HttpContext;
    return new CP6.Core.Services.Wms.WmsFeatureFlagChangeService(sp.GetRequiredService<CP6.Core.EFDbContext.CP6Context>(),
        sp.GetRequiredService<CP6.Core.Services.Wf.IApprovalService>(),
        sp.GetRequiredService<CP6.Core.Services.Wf.ITaskCenterService>(),
        sp.GetRequiredService<CP6.Core.Services.Sys.IamAdministrationV1>(),
        http == null ? null : CP6.WebApi.Services.TenantAdministrationHttpV1.Session(http, sp),
        http?.RequestAborted ?? CancellationToken.None, sp.GetRequiredService<CP6.Core.Services.Sys.ScopeAuthorizationFenceV1>());
});
builder.Services.AddScoped<CP6.Core.Services.Wms.IMobileTaskV2Service, CP6.Core.Services.Wms.MobileTaskV2Service>();
builder.Services.AddScoped<CP6.Core.Services.Wms.IBarcodeAliasService>(sp =>
{
    var http = sp.GetRequiredService<IHttpContextAccessor>().HttpContext;
    return new CP6.Core.Services.Wms.BarcodeAliasService(sp.GetRequiredService<CP6.Core.EFDbContext.CP6Context>(),
        sp.GetRequiredService<CP6.Core.Services.Sys.IamAdministrationV1>(),
        http == null ? null : CP6.WebApi.Services.TenantAdministrationHttpV1.Session(http, sp));
});
builder.Services.AddScoped<CP6.Core.Services.Wms.IClientDeviceService>(sp => new CP6.Core.Services.Wms.ClientDeviceService(
    sp.GetRequiredService<CP6Context>(), sp.GetRequiredService<CP6.Core.Services.Common.ITenantContext>(),
    sp.GetRequiredService<CP6.Core.Services.Sys.IRefreshTokenService>(), sp.GetRequiredService<Microsoft.Extensions.Caching.Distributed.IDistributedCache>(),
    sp.GetRequiredService<CP6.Core.Services.Sys.IamAdministrationV1>(),
    sp.GetRequiredService<IHttpContextAccessor>().HttpContext is { } deviceHttp ? CP6.WebApi.Services.TenantAdministrationHttpV1.Session(deviceHttp, sp) : null,
    sp.GetRequiredService<CP6.Core.Services.Sys.IPasswordHasher>()));
builder.Services.AddScoped<CP6.Core.Services.Wms.ISerialInventoryService, CP6.Core.Services.Wms.SerialInventoryService>();
builder.Services.AddScoped<CP6.Core.Services.Wms.ILpnService, CP6.Core.Services.Wms.LpnService>();
builder.Services.AddScoped<CP6.Core.Services.Wms.IBarcodeProfileService>(sp =>
{
    var http = sp.GetRequiredService<IHttpContextAccessor>().HttpContext;
    return new CP6.Core.Services.Wms.BarcodeProfileService(sp.GetRequiredService<CP6.Core.EFDbContext.CP6Context>(),
        sp.GetRequiredService<CP6.Core.Services.Sys.IamAdministrationV1>(),
        http == null ? null : CP6.WebApi.Services.TenantAdministrationHttpV1.Session(http, sp));
});
builder.Services.AddScoped<CP6.Core.Services.Wms.ILabelJobService>(sp =>
{
    var http = sp.GetRequiredService<IHttpContextAccessor>().HttpContext;
    return new CP6.Core.Services.Wms.LabelJobService(sp.GetRequiredService<CP6.Core.EFDbContext.CP6Context>(),
        sp.GetRequiredService<CP6.Core.Services.Sys.IamAdministrationV1>(),
        http == null ? null : CP6.WebApi.Services.TenantAdministrationHttpV1.Session(http, sp));
});
builder.Services.AddScoped<CP6.Core.Services.Wms.IMobileTaskNotifier, CP6.WebApi.Services.SignalRMobileTaskNotifier>();

// 4.12 WM-3.5 WMS 自動展開フック（MES IssueAsync / PA CreateAsync 後に自動発火）
// appsettings.json の WmsBridge:Enabled で切替（既定 true）。false の場合は no-op に置換。
var wmsBridgeEnabled = builder.Configuration.GetValue<bool?>("WmsBridge:Enabled") ?? true;
if (wmsBridgeEnabled)
{
    builder.Services.AddScoped<CP6.Core.Services.Integration.IWmsBridgeHook, CP6.Core.Services.Wms.WmsBridgeHook>();
}
else
{
    builder.Services.AddScoped<CP6.Core.Services.Integration.IWmsBridgeHook, CP6.Core.Services.Integration.NoOpWmsBridgeHook>();
}

// 4.13 WMS→ERP 逆方向フック（OutboundService.ShipAsync 後に受注へ出荷実績を回写）
// appsettings.json の ErpBridge:Enabled で切替（既定 true）。false の場合は no-op に置換。
var erpBridgeEnabled = builder.Configuration.GetValue<bool?>("ErpBridge:Enabled") ?? true;
if (erpBridgeEnabled)
{
    builder.Services.AddScoped<CP6.Core.Services.Integration.IErpBridgeHook, CP6.Core.Services.Wms.ErpBridgeHook>();
}
else
{
    builder.Services.AddScoped<CP6.Core.Services.Integration.IErpBridgeHook, CP6.Core.Services.Integration.NoOpErpBridgeHook>();
}

// 4.14 ERP→MES 前方向フック（OrderService.CreateAsync 後に受注を製造指図へ自動展開）
// appsettings.json の MesBridge:Enabled で切替（既定 false＝手動展開を既定動作として維持）。
var mesBridgeEnabled = builder.Configuration.GetValue<bool?>("MesBridge:Enabled") ?? false;
if (mesBridgeEnabled)
{
    builder.Services.AddScoped<CP6.Core.Services.Integration.IMesBridgeHook, CP6.Core.Services.Mes.MesBridgeHook>();
}
else
{
    builder.Services.AddScoped<CP6.Core.Services.Integration.IMesBridgeHook, CP6.Core.Services.Integration.NoOpMesBridgeHook>();
}

// 事件触发 start：WF 触发器桥接 hook（BridgeHook 家族，D4；NoOpWfTriggerBridgeHook 备配置停用切换）
builder.Services.AddScoped<CP6.Core.Services.Integration.IWfTriggerBridgeHook, CP6.Core.Services.Wf.WfTriggerBridgeHook>();

// MES 実時間通知（SignalR 実装）
builder.Services.AddScoped<CP6.Core.Services.Mes.IMesNotifier, CP6.WebApi.Services.SignalRMesNotifier>();

// MES BackgroundService（多線程）
builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.OeeCalculationService>();
builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.MachineStatusMonitor>();

// ─────────────────────────────────────────────────────────────
// 4.15 Phase 6 — 受注取消連動 + IntegrationEvent 持久化 + 自動リトライ
// ─────────────────────────────────────────────────────────────

// 4.15.1 受注取消 Bridge Hook（OrderService.CancelAsync の反向級联）
// appsettings.json の OrderCancelBridge:Enabled で切替（既定 true）。false の場合は no-op に置換。
var orderCancelBridgeEnabled = builder.Configuration.GetValue<bool?>("OrderCancelBridge:Enabled") ?? true;
if (orderCancelBridgeEnabled)
{
    builder.Services.AddScoped<CP6.Core.Services.Integration.IOrderCancelBridgeHook, CP6.Core.Services.Integration.OrderCancelBridgeHook>();
}
else
{
    builder.Services.AddScoped<CP6.Core.Services.Integration.IOrderCancelBridgeHook, CP6.Core.Services.Integration.NoOpOrderCancelBridgeHook>();
}

// 4.15.2 IntegrationEvent 配置（appsettings.json の IntegrationEvent 段から）
builder.Services.Configure<CP6.Core.Options.IntegrationEventOptions>(
    builder.Configuration.GetSection("IntegrationEvent"));

// 4.15.3 IntegrationEvent Dispatcher（HookName → 元 hook 経路）
builder.Services.AddScoped<CP6.Core.Services.Integration.IIntegrationEventDispatcher, CP6.Core.Services.Integration.IntegrationEventDispatcher>();

// 4.15.4 DeadLetter 通知（SignalR + Sys_OperLog 双通知）
builder.Services.AddScoped<CP6.Core.Services.Integration.DeadLetterNotifier>();
builder.Services.AddScoped<CP6.Core.Services.Integration.IDeadLetterNotifier>(
    sp => sp.GetRequiredService<CP6.Core.Services.Integration.DeadLetterNotifier>());
builder.Services.AddScoped<CP6.Core.Services.Integration.ISpaceDeadLetterNotifier>(
    sp => sp.GetRequiredService<CP6.Core.Services.Integration.DeadLetterNotifier>());

// 4.15.5 Retry Worker — 60s ごとに Failed + NextRetryAt 到期 のイベントをリトライ
builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.IntegrationEventRetryWorker>();

// New keyed stock originals only. Registration is deployment-owned and must be explicit.
var stockOutboxHost = builder.Configuration.GetSection("StockOutboxHost")
    .Get<CP6.Core.Services.Integration.StockOutbox.StockOutboxHostOptionsV1>() ?? new();
builder.Services.AddSingleton(stockOutboxHost);
if (stockOutboxHost.Enabled)
{
    stockOutboxHost.Validate();
    if (database.Provider != DatabaseProvider.PostgreSql)
        throw new InvalidOperationException("STOCK_OUTBOX_POSTGRESQL_REQUIRED");
    builder.Services.AddScoped<CP6.WebApi.Services.StockOutboxSignalRPublisherV1>();
    builder.Services.AddScoped(sp =>
    {
        var restore = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<CP6.Core.Services.Platform.PrivacyRestoreOptionsV1>>().Value;
        return new CP6.Core.Services.Integration.StockOutbox.StockOutboxWorkerV1(
            sp.GetRequiredService<CP6Context>(), stockOutboxHost, sp.GetRequiredService<CP6.WebApi.Services.StockOutboxSignalRPublisherV1>(),
            privacyRestoreConfigured: !string.IsNullOrWhiteSpace(restore.ControlConnectionString));
    });
    builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.StockOutboxDispatchWorkerV1>();
}

// 财务每日对账 worker（章10 §5）：每日跑 AP/AR 子账↔GL + 试算平衡勾稽，不一致告警
builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.FinReconciliationWorker>();
// Space 库位对账 worker（波5）：每日扫已发布库位(Status=1)↔WMS bin 停用漂移，只读告警不自愈
builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.SpaceBinReconciliationWorker>();
builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.SpaceAbcSnapshotWorker>();
builder.Services.AddSpaceJobWorkers();
builder.Services.AddHostedService<CP6.WebApi.BackgroundServices.AssetDepreciationWorker>(); // A3 §6.2 月末折旧 Worker（备草稿不过账）

// 4.15.6 T15 / Gap 2.3 — Prometheus /metrics（ブリッジ業務指標）
//  - Snapshot Provider は T_IntegrationEvent を scrape 毎に集計（DB が単一の真実・再起動で値が消えない）。
//  - Collector は prometheus-net BeforeCollect への薄いアダプタ（Singleton）。
builder.Services.AddScoped<CP6.Core.Services.Integration.IBridgeMetricsSnapshotProvider, CP6.Core.Services.Integration.BridgeMetricsSnapshotProvider>();
builder.Services.AddSingleton<CP6.WebApi.Observability.BridgeMetricsCollector>();
builder.Services.AddSingleton<
    CP6.WebApi.Observability.SpaceAuditMetricsCollector>();
builder.Services.AddSingleton<
    CP6.WebApi.Observability.SpacePublishRecoveryMetricsCollector>();

// S 类认证加固（T1）：Security 配置 + BCrypt 密码哈希服务
builder.Services.Configure<CP6.Core.Services.Sys.SecurityOptions>(builder.Configuration.GetSection("Security"));
builder.Services.AddScoped<CP6.WebApi.Services.IAuthSessionService, CP6.WebApi.Services.AuthSessionService>();
builder.Services.AddScoped<CP6.Core.Services.Sys.AuthenticationPolicyServiceV1>();
builder.Services.AddScoped<CP6.Core.Services.Sys.AuthenticationCompletionGateV1>();
builder.Services.AddScoped<CP6.Core.Services.Sys.AuthenticationInteractionStoreV1>();
builder.Services.AddScoped<CP6.WebApi.Services.AuthenticationEntryServiceV1>();
builder.Services.AddScoped<CP6.WebApi.Services.INativeSsoGrantStore, CP6.WebApi.Services.NativeSsoGrantStore>();
// 工厂注册显式选 IOptions 构造器：BCryptPasswordHasher 有 (int=11) 与 (IOptions) 两个公共构造器，
// 内置容器无法择一（Development 下 ValidateOnBuild + EF 设计时构建都会报 ambiguous）。工厂绕开构造器选择。
builder.Services.AddScoped<CP6.Core.Services.Sys.IPasswordHasher>(sp =>
    new CP6.Core.Services.Sys.BCryptPasswordHasher(
        sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<CP6.Core.Services.Sys.SecurityOptions>>()));
// S 类认证加固（T2）：密码策略（复杂度/历史不可重用/有效期）
builder.Services.AddScoped<CP6.Core.Services.Sys.IPasswordPolicyService, CP6.Core.Services.Sys.PasswordPolicyService>();
// S 类认证加固（T3）：登录锁定（防暴破）+ 安全事件审计
builder.Services.AddScoped<CP6.Core.Services.Sys.ILoginSecurityService, CP6.Core.Services.Sys.LoginSecurityService>();
builder.Services.AddScoped<CP6.Core.Services.Sys.ISecurityAuditService, CP6.Core.Services.Sys.SecurityAuditService>();
// S 类认证加固（T4）：刷新令牌轮换 + 重用检测
builder.Services.AddScoped<CP6.Core.Services.Sys.IRefreshTokenService, CP6.Core.Services.Sys.RefreshTokenService>();
// S 类认证加固（T5）：登出 jti 黑名单（基于 IDistributedCache）
builder.Services.AddScoped<CP6.Core.Services.Sys.ITokenBlacklistService, CP6.Core.Services.Sys.CacheTokenBlacklistService>();
// S 类认证加固（T6）：三认证 Cookie 写入器（httpOnly access/refresh + 双提交 CSRF）
builder.Services.AddScoped<CP6.Core.Services.Sys.IAuthCookieWriter, CP6.Core.Services.Sys.AuthCookieWriter>();
// S 类 #3 SSO（T2）：DataProtection（ClientSecret 加密，spec R7：全仓首次显式注册）+ 租户 SSO 配置服务
// P0-T1：密钥环持久化到 DB（EF）——SSO/2FA/CSRF 密文重启存活；SetApplicationName 保证多副本/重装后仍能解密旧密文。
builder.Services.AddDataProtection()
    .PersistKeysToDbContext<CP6.Core.EFDbContext.CP6Context>()
    .SetApplicationName("CP6");
builder.Services.AddScoped<CP6.Core.Services.Sys.ITenantSsoConfigService, CP6.Core.Services.Sys.TenantSsoConfigService>();
builder.Services.AddScoped<CP6.Core.Services.Sys.SsoConfigurationAdminV1>();
builder.Services.AddScoped<CP6.Core.Services.Sys.IamAdministrationV1>();
builder.Services.Configure<CP6.Core.Services.Sys.ScopeAuthorizationOptionsV1>(builder.Configuration.GetSection("ScopeAuthorization"));
builder.Services.AddScoped<CP6.Core.Services.Sys.ScopeAuthorizationFenceV1>();
builder.Services.AddScoped(sp => new CP6.Core.Services.Sys.ScopeAuthorizationAdministrationV1(
    sp.GetRequiredService<CP6Context>(), sp.GetRequiredService<IHttpContextAccessor>(),
    sp.GetRequiredService<CP6.Core.Services.Sys.ScopeAuthorizationFenceV1>(), async ct =>
    {
        try { return await CP6.WebApi.Services.IamAdministrationHttpV1.CurrentActor(
            sp.GetRequiredService<IHttpContextAccessor>().HttpContext!, ct); }
        catch (CP6.Core.Services.Sys.IamAdministrationExceptionV1 e)
        { throw new CP6.Core.Services.Sys.ScopeAuthorizationExceptionV1(e.Message, e.Status, e); }
    }));
builder.Services.AddScoped<CP6.Core.Services.Sys.IamUserAdministrationV1>();
builder.Services.AddScoped<CP6.Core.Services.Sys.IamDepartmentAdministrationV1>();
builder.Services.AddScoped<CP6.Core.Services.Sys.IamOrderDepartmentMappingV1>();
builder.Services.AddScoped<CP6.Core.Services.Sys.IamStandaloneDepartmentMappingV1>();
builder.Services.AddScoped<CP6.Core.Services.Sys.IamRoleAdministrationV1>();
builder.Services.AddScoped<CP6.Core.Services.Sys.IamRolePolicyAdministrationV1>();
builder.Services.AddScoped<CP6.Core.Services.Sys.IamInquiryScopeAdministrationV1>();
// S 类 #3 SSO（T3）：state/nonce/PKCE 一次性暂态（IDistributedCache）
builder.Services.AddScoped<CP6.Core.Services.Sys.ISsoStateStore, CP6.Core.Services.Sys.SsoStateStore>();
// S 类 #3 SSO（T4/T5/T6）：discovery seam（OidcDiscovery 内部 static ConcurrentDictionary 缓存 ConfigurationManager，
//   故 Scoped 注册不影响跨请求缓存）+ 换码 seam + 编排服务。换码走命名 HttpClient "sso"（超时取 Sso.HttpTimeoutSeconds）。
builder.Services.AddScoped<CP6.Core.Services.Sys.IOidcDiscovery, CP6.Core.Services.Sys.OidcDiscovery>();
builder.Services.AddScoped<CP6.Core.Services.Sys.ISsoTokenClient, CP6.Core.Services.Sys.SsoTokenClient>();
builder.Services.AddScoped<CP6.Core.Services.Sys.ISsoService, CP6.Core.Services.Sys.SsoService>();
var ssoOpts = builder.Configuration.GetSection("Security:Sso").Get<CP6.Core.Services.Sys.SsoOptions>()
              ?? new CP6.Core.Services.Sys.SsoOptions();
builder.Services.AddHttpClient("sso", c => c.Timeout = TimeSpan.FromSeconds(ssoOpts.HttpTimeoutSeconds));

// S 类 #2 2FA（T1/T4）：TOTP + Pending 暂态 + 编排服务。
builder.Services.AddScoped<CP6.Core.Services.Sys.ITotpService, CP6.Core.Services.Sys.TotpService>();
builder.Services.AddScoped<CP6.Core.Services.Sys.IPendingTokenStore, CP6.Core.Services.Sys.PendingTokenStore>();
builder.Services.AddScoped<CP6.Core.Services.Sys.ITwoFactorService, CP6.Core.Services.Sys.TwoFactorService>();

// S 类 #4 字段审计（T2）：从 JWT claims 读取当前用户（EF Core 自动构造注入到 CP6Context 第三参）。
builder.Services.AddScoped<CP6.Core.Services.Sys.ICurrentUserAccessor, CP6.Core.Services.Sys.CurrentUserAccessor>();
// S 类 #5 多租户合规（T3）：块① 平台租户管理（建租户原子开通首个 admin + 一次性临时密码 + 审计落平台租户）
if (database.Provider == DatabaseProvider.PostgreSql)
    CP6.WebApi.Configuration.CrmInquiryTenantPauseConfigurationV1.Register(builder.Services, builder.Configuration);
builder.Services.AddScoped<CP6.Core.Services.Platform.ITenantAdminService, CP6.Core.Services.Platform.TenantAdminService>();
// S 类 #5 多租户合规（T4）：块② 平台超管授撤（grant/revoke + 防自锁死 E-SEC-037 + 审计落平台租户）
builder.Services.AddScoped<CP6.Core.Services.Platform.IPlatformAdminService, CP6.Core.Services.Platform.PlatformAdminService>();
// S 类 #5 多租户合规（T5）：块② 完整 impersonation（start/end + R2 双向 jti 黑名单 + R3 imp 令牌 mustChange 恒 false + R5 审计落平台租户 + R9-c 真身已撤销拒）
builder.Services.AddScoped<CP6.Core.Services.Platform.IImpersonationService, CP6.Core.Services.Platform.ImpersonationService>();
// S 类 #5 多租户合规（T7）：块③ GDPR 双粒度导出（剔密钥）+ 被遗忘权擦除（主体匿名化 RevokeAll / 整租户 anonymize·purge R6 拓扑 + 防护 E-SEC-036/037/038）
builder.Services.AddScoped<CP6.Core.Services.Platform.IGdprService, CP6.Core.Services.Platform.GdprService>();
builder.Services.AddScoped<CP6.Core.Services.Platform.PrivacyExportOwnerV1>();
builder.Services.AddScoped<CP6.Core.Services.Platform.PrivacyDispositionOwnerV1>();
var privacyRestore=CP6.WebApi.Configuration.PrivacyRestoreConfigurationV1.Bind(builder.Configuration);
builder.Services.Configure<CP6.Core.Services.Platform.PrivacyRestoreOptionsV1>(o=>{o.ControlConnectionString=privacyRestore.ControlConnectionString;o.Candidates=privacyRestore.Candidates;});

// S 类 #2 2FA（T3）：邮件发送器工厂。
//   - 配 Email:Smtp:Host → 真发（SmtpEmailSender）。
//   - 未配 + Dev → 走 LogEmailSender（OTP 写日志，便于本地 QA）。
//   - 未配 + 非 Dev + 邮件回退启用 → 启动期抛错，防生产把 OTP 泄到日志。
//   - 未配 + 非 Dev + EmailFallbackEnabled=false → 仍返 LogEmailSender 但永不会被 TwoFactorService 调用。
builder.Services.AddScoped<CP6.Core.Services.Sys.IEmailSender>(sp =>
{
    var cfg = sp.GetRequiredService<IConfiguration>();
    var env = sp.GetRequiredService<IWebHostEnvironment>();
    var host = cfg["Email:Smtp:Host"];
    if (!string.IsNullOrWhiteSpace(host))
        return new CP6.Core.Services.Sys.SmtpEmailSender(cfg);
    if (env.IsDevelopment())
        return new CP6.Core.Services.Sys.LogEmailSender(
            sp.GetRequiredService<ILogger<CP6.Core.Services.Sys.LogEmailSender>>());
    var twoFa = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<CP6.Core.Services.Sys.SecurityOptions>>().Value.TwoFactor;
    if (twoFa.EmailFallbackEnabled)
        throw new InvalidOperationException("生产环境启用邮件OTP回退但未配置 Email:Smtp:Host——拒绝以日志兜底(防OTP泄露)；配置SMTP或设 Security:TwoFactor:EmailFallbackEnabled=false");
    return new CP6.Core.Services.Sys.LogEmailSender(
        sp.GetRequiredService<ILogger<CP6.Core.Services.Sys.LogEmailSender>>()); // 仅当显式关闭邮件回退（永不被调用）
});

// 5. 配置 JWT 认证
var jwt = builder.Configuration.GetSection("JWT");
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = jwt["Issuer"],
            ValidAudience = jwt["Audience"],
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt["Secret"]!))
        };
        // S 类认证加固（T5/T6）：JWT 事件。
        // T6 OnMessageReceived：从 httpOnly cookie cp6_at 读 access（Authorization 头优先，留兼容）。
        // T5 OnTokenValidated：jti 黑名单校验——登出后即使签名/有效期仍合法的 access 也被拒。
        options.Events = new Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerEvents
        {
            OnMessageReceived = ctx =>
            {
                if (string.IsNullOrEmpty(ctx.Token))
                {
                    var c = ctx.Request.Cookies[CP6.Core.Services.Sys.AuthCookieWriter.AccessCookie];
                    if (!string.IsNullOrEmpty(c)) ctx.Token = c;
                }
                return Task.CompletedTask;
            },
            OnTokenValidated = CP6.WebApi.Services.AccessTokenAuthentication.ValidateAsync
        };
    });
builder.Services.AddAuthorization();
CP6.WebApi.Configuration.PlatformHostIdentityConfiguration.AddPlatformHostIdentity(
    builder.Services, builder.Configuration);

// 6. 注册 CORS（T6 收紧：Cookie 化后凭证随浏览器自动带，反射任意源 + AllowCredentials 是 CSRF/凭证泄露面）。
//    改为显式 origin allowlist（Cors:AllowedOrigins，默认前端 dev http://localhost:5173）。
//    AllowCredentials 与 WithOrigins 配合（SignalR WebSocket 亦需，且带凭证时本就不允许通配源）。
var corsOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
                  ?? new[] { "http://localhost:5173" };
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowAll", policy =>
        policy.WithOrigins(corsOrigins)
              .AllowAnyMethod()
              .AllowAnyHeader()
              .AllowCredentials());
});

// OpenAPI/contract CI can build the complete HTTP pipeline without starting
// database-backed workers or requiring external infrastructure.
if (builder.Configuration.GetValue<bool>("Startup:SkipHostedServices"))
{
    var hosted = builder.Services
        .Where(x => x.ServiceType == typeof(IHostedService))
        .ToList();
    foreach (var descriptor in hosted) builder.Services.Remove(descriptor);
}

var app = builder.Build();

if (args.Contains("--oa-p0-preflight", StringComparer.OrdinalIgnoreCase) ||
    args.Contains("--oa-p0-backfill", StringComparer.OrdinalIgnoreCase))
{
    using var oaP0Scope = app.Services.CreateScope();
    var migration = oaP0Scope.ServiceProvider.GetRequiredService<CP6.Core.Services.Oa.IOaP0MigrationService>();
    if (args.Contains("--oa-p0-preflight", StringComparer.OrdinalIgnoreCase))
    {
        var report = await migration.PreflightAsync();
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(report));
        Environment.ExitCode = report.SafeToBackfill ? 0 : 2;
    }
    else
    {
        var report = await migration.BackfillAsync();
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(report));
        Environment.ExitCode = 0;
    }
    return;
}

// 票3：启动期校验已注册连接器的单次调用上界 < 服务任务租约（防长调用被 reaper 重投→重复外呼）。
using (var _leaseScope = app.Services.CreateScope())
{
    CP6.Core.Services.Wf.WfConnectorLeaseGuard.Validate(
        _leaseScope.ServiceProvider.GetServices<CP6.Core.Services.Wf.IWfConnector>());
}

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// 7. 初始化种子数据（首次启动时自动创建）
var runDatabaseInitialization = databaseInitializationOnly
                                || !app.Configuration.GetValue<bool>(
                                    "Startup:SkipDatabaseInitialization");
if (runDatabaseInitialization)
{
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<CP6Context>();

    // Docker 环境下自动创建数据库并应用所有迁移
    db.Database.Migrate();
    var spaceDb = scope.ServiceProvider
        .GetRequiredService<CP6.Space.Infrastructure.SpaceContext>();
    spaceDb.Database.Migrate();

    // SQL's immutable Core history already installs both queue schemas. PostgreSQL
    // owns their separate baseline chains, even when dispatch features are disabled.
    var identityProfile = DatabaseMigrationProfile.For(database, DatabaseContextKind.IdentityPriority);
    using (var identityDb = new CP6.Core.Services.CrmIdentity.IdentityMessagingContext(
        DatabaseContextOptions.Configure(new DbContextOptionsBuilder<CP6.Core.Services.CrmIdentity.IdentityMessagingContext>(),
            database, databaseConnection, identityProfile.MigrationsAssembly, identityProfile.HistoryTable,
            identityProfile.HistorySchema).Options))
        if (identityProfile.MigrationOwner == DatabaseContextKind.IdentityPriority)
            identityDb.Database.Migrate();
    var erpProfile = DatabaseMigrationProfile.For(database, DatabaseContextKind.ErpIntegration);
    using (var erpDb = new CP6.Core.Services.ErpIntegration.ErpIntegrationContext(
        DatabaseContextOptions.Configure(new DbContextOptionsBuilder<CP6.Core.Services.ErpIntegration.ErpIntegrationContext>(),
            database, databaseConnection, erpProfile.MigrationsAssembly, erpProfile.HistoryTable,
            erpProfile.HistorySchema).Options))
        if (erpProfile.MigrationOwner == DatabaseContextKind.ErpIntegration)
            erpDb.Database.Migrate();

    // SPACE observability must have one canonical UTC ordering column before
    // any seed, background worker, or request can query integration history.
    // Historical server-local rows require an explicit deployment time zone.
    var spaceObservabilityOptions = scope.ServiceProvider
        .GetRequiredService<
            Microsoft.Extensions.Options.IOptions<
                SpaceObservabilityOptions>>()
        .Value;
    var occurredAtBackfillLogger = scope.ServiceProvider
        .GetRequiredService<ILoggerFactory>()
        .CreateLogger(
            "SpaceIntegrationEventOccurredAtUtcBackfill");
    await CP6.WebApi.BackgroundServices
        .SpaceIntegrationEventOccurredAtUtcBackfill
        .RunAsync(
            db,
            spaceObservabilityOptions,
            occurredAtBackfillLogger);

    // 章10 默认租户种子（幂等，按 Id 判存）——登记进 Sys_Tenant 注册表供枚举/登录/管理用
    CP6.Core.Services.Common.TenantSeed.EnsureSeeded(db);

    // 章05 自动凭证记账规则种子（幂等，按 EventType 判存；只引用 Role 锚点，与 COA 模板包解耦）
    CP6.Core.Services.Fin.PostingRuleSeed.EnsureSeeded(db);

    // A3 §9 固定资产科目对账（既有库补 Role/新增 4 科目；空库由模板导入负责）
    await CP6.WebApi.Seed.A3AccountSeed.EnsureAsync(db);

    // F1 波G G.1：存量租户 COA 缺行逐租户回填（波A GRNI/盘盈亏 + 波G INTL 本年利润 3103），
    // 只对已导入该 scheme 的租户按模板补插缺失行（只插不改不删）。空库由模板导入负责。幂等。
    CP6.WebApi.Seed.FinCoaBackfillSeed.EnsureSeeded(db);

    const string initialAdministratorPassword = "123456";
    var startupPasswordHasher = scope.ServiceProvider.GetRequiredService<CP6.Core.Services.Sys.IPasswordHasher>();
    if (database.Provider == DatabaseProvider.PostgreSql)
    {
        await CP6.WebApi.Seed.InitialAdministratorSeed.EnsurePostgreSqlAsync(
            db, startupPasswordHasher, initialAdministratorPassword, app.Lifetime.ApplicationStopping);
    }
    else if (!db.Sys_Menus.Any())
    {
        CP6.WebApi.Seed.InitialAdministratorSeed.AddNavigationForNewRole(db, db.CurrentTenantId);
        db.Sys_Roles.Add(CP6.WebApi.Seed.InitialAdministratorSeed.CreateRole(db.CurrentTenantId));
        if (!db.Sys_Users.Any())
            db.Sys_Users.Add(CP6.WebApi.Seed.InitialAdministratorSeed.CreateAccount(db.CurrentTenantId, initialAdministratorPassword));
        db.SaveChanges();
    }

    if (!db.Sys_Tenants.Any(t => t.Id == TenantContext.DefaultTenant))
    {
        db.Sys_Tenants.Add(new Sys_Tenant
        {
            Id = TenantContext.DefaultTenant,
            TenantCode = "DEFAULT",
            TenantName = "默认租户",
            Enable = true
        });
        db.SaveChanges();
    }

    // A-T2 引擎基建①：默认租户日本法定假日植入（2026–2027 共 35 日期，全 IsWorkday=false）。
    // 每启动跑、幂等（按 (TenantId,Date) Any 去重）；置于默认租户 seed 之后，确保租户已落库。
    {
        foreach (var row in CP6.WebApi.Seed.JapaneseHolidaySeed.For(TenantContext.DefaultTenant))
        {
            if (!db.Sys_WorkCalendars.Any(c => c.TenantId == row.TenantId && c.Date == row.Date))
                db.Sys_WorkCalendars.Add(row);
        }
        db.SaveChanges();
    }

    // P0-T3：Sys_Role 已租户化（复合主键 (TenantId,RoleId)）→ 确保每个启用租户都拥有默认管理员角色（RoleId=1）。
    // 迁移已对存量库逐租户回填；本块为启动幂等安全网（覆盖迁移后新建/遗漏的租户，照逐租户种子先例）。
    {
        var enabledTenantIds = db.Sys_Tenants.Where(t => t.Enable).Select(t => t.Id).ToList();
        var tenantsWithAdminRole = db.Sys_Roles.IgnoreQueryFilters()
            .Where(r => r.RoleId == 1).Select(r => r.TenantId).ToHashSet();
        var missing = enabledTenantIds.Where(id => !tenantsWithAdminRole.Contains(id)).ToList();
        if (missing.Count > 0)
        {
            foreach (var tid in missing)
                db.Sys_Roles.Add(CP6.WebApi.Seed.InitialAdministratorSeed.CreateRole(tid));

            // P0-T3 补口 + P0 终审 #2：管理员菜单集**只随「首次补建管理员角色」一起播种**（missing 即从无到有
            // 的租户）。不得以「RoleId=1 菜单行数==0」判缺失后整套补——那样会把租户管理员**刻意清空**的菜单集
            // 在下次启动复活（终审 CONFIRMED）。已有管理员角色的租户其菜单集属租户自主配置，安全网一律不碰。
            var defaultAdminMenus = db.Sys_RoleMenus.IgnoreQueryFilters()
                .Where(rm => rm.TenantId == TenantContext.DefaultTenant && rm.RoleId == 1)
                .Select(rm => rm.MenuId).Distinct().ToList();
            foreach (var tid in missing.Where(id => id != TenantContext.DefaultTenant))
                foreach (var mid in defaultAdminMenus)
                    db.Sys_RoleMenus.Add(new Sys_RoleMenu { TenantId = tid, RoleId = 1, MenuId = mid });

            db.SaveChanges();
        }
    }

    if (database.Provider != DatabaseProvider.PostgreSql)
    {
        // Preserve the legacy default administrator adoption on the historical provider.
        var seedAdmin = db.Sys_Users.IgnoreQueryFilters()
            .FirstOrDefault(u => u.UserName == "admin" && u.TenantId == TenantContext.DefaultTenant);
        if (seedAdmin != null && !seedAdmin.IsPlatformAdmin)
        {
            seedAdmin.IsPlatformAdmin = true;
            db.SaveChanges();
        }
    }

    // Upgrade historical plaintext credentials. A newly seeded PostgreSQL account is already hashed.
    CP6.WebApi.Seed.PasswordHashMigrationSeed.EnsureHashed(db, startupPasswordHasher);

    // A5 §8 预算审批流程 + OA 绑定种子（幂等；FlowKey="budget-approve"，BizType="A5_Budget"）
    // 置于 admin 账号 seed 之后，确保首次启动时 admin 已落库，seed 内部可解析到真实 UserId。
    CP6.WebApi.Seed.A5BudgetFlowSeed.Seed(db);
    CP6.WebApi.Seed.PurApprovalFlowSeed.Seed(db);   // 采购 PR/PO 审批流程 + 绑定（PUR_PR/PUR_PO）
    CP6.WebApi.Seed.WmsFeatureApprovalFlowSeed.Seed(db);
    CP6.WebApi.Seed.SpaceDispatchApprovalFlowSeed.Seed(db);
    CP6.WebApi.Seed.OaLeaveFormSeed.Seed(db);        // OA 请假演示表单 + 流程（填單→审批闭环 out-of-box）
    await CP6.WebApi.Seed.WfTokenBackfillSeed.EnsureAsync(db);   // WFS P1：在途实例 token 回填（每启动幂等）

    // Space E00-S04：900/906 菜单 + space-audit:read 按租户仅授管理员。
    // TenantSeed 和基础菜单块均已完成；显式 TenantId + IgnoreQueryFilters 保证跨租户幂等。
    await CP6.WebApi.Seed.SpaceAuditPermissionSeed.EnsureSeededAsync(db);

    // M-WMS 横切接线 Task 2：WMS 400 段菜单启动幂等种子（洁净部署自动可达）+ 30 权限键锚定行显式 MenuKey。
    // ★须置于下方「无 MenuKey 菜单 RoutePath 自动回填」块之前：同一启动内非锚定 WMS 内容页(null key)获派生键，
    //   而锚定行 MenuKey 非 null 不受回填影响（详见 WmsMenuSeed 注释）。
    CP6.WebApi.Seed.WmsMenuSeed.EnsureSeeded(db);

    // M-ERP 横切接线 Task 2：ERP 200 段菜单锚定 MenuKey（erp-*）+ 5 孤儿路由收编（216–220）。
    // ★同样须置于下方「无 MenuKey 菜单 RoutePath 自动回填」块之前：既有 201–215 裸路径（/order…）
    //   若被回填成 order/product… 无 erp- 前缀会与真相源 erp-* 键全体失配 → 全 ERP fail-closed 403。
    //   本种子对 9 有菜单键 + 5 孤儿键各锚定一行显式设 erp-* MenuKey（一域两页仅锚定登録页，
    //   一覧页留 null 由回填派生——因 MenuKey 有 IS NOT NULL 唯一索引，禁两行共键）。
    CP6.WebApi.Seed.ErpMenuSeed.EnsureSeeded(db);

    // M-ERP 横切接线 Task 3b：ERP 权限点（Sys_MenuAction + Sys_RoleAction）逐租户启动幂等种子。
    // Task 3a 给 10 控制器 35 写端点贴了 [RequirePermission] 但 PermissionService 无 admin 旁路——不种 RoleAction 则 admin 也 403。
    // 须置于 ErpMenuSeed 之后（RoleAction 挂锚定 MenuId 202/204/206/208/209/210/212/213/215/218/220，菜单行须先在）。
    // 逐租户显式 TenantId + IgnoreQueryFilters 幂等。30 去重元组（35 写端点去重）覆盖 11 有写端点 menu-key。
    CP6.WebApi.Seed.ErpPermissionSeed.EnsureSeeded(db);

    // M-WMS 横切接线 Task 3b：WMS 权限点（Sys_MenuAction + Sys_RoleAction）逐租户启动幂等种子。
    // Task 3a 贴了 [RequirePermission] 但 PermissionService 无 admin 旁路——不种 RoleAction 则 admin 也 403。
    // 须置于 WmsMenuSeed 之后（RoleAction 挂锚定 MenuId，菜单行须先在）。逐租户显式 TenantId + IgnoreQueryFilters 幂等。
    CP6.WebApi.Seed.WmsPermissionSeed.EnsureSeeded(db);
    CP6.WebApi.Seed.WmsStandardRoleSeed.EnsureSeeded(db);

    // M-MES 横切接线 Task 2：MES 300 段菜单锚定 MenuKey（mes-*）。
    // ★须置于下方「无 MenuKey 菜单 RoutePath 自动回填」块（:894）之前：既有 300–315 由 Program.cs（本文件 :1511+）
    //   在回填块之后 Add 且未设 MenuKey → 洁净首启 MenuKey=null 被 PermissionAggregator 过滤 → MES 全 403。
    //   本种子在回填前对 10 有菜单键各锚定一行显式设 mes-* MenuKey（含缺行补建），并防御矫正历史回填错配
    //   （尤其 310 /mes/machine-list 回填得 mes-machine-list ≠ 真相源 mes-machine）。MES 无孤儿路由，纯锚定。
    CP6.WebApi.Seed.MesMenuSeed.EnsureSeeded(db);

    // M-MES 横切接线 Task 3b：MES 权限点（Sys_MenuAction + Sys_RoleAction）逐租户启动幂等种子。
    // Task 3a 给 9 控制器 28 写端点贴了 [RequirePermission] 但 PermissionService 无 admin 旁路——不种 RoleAction 则 admin 也 403。
    // 须置于 MesMenuSeed 之后（RoleAction 挂锚定 MenuId 301/302/304/306/308/310/311/314/315，菜单行须先在）。
    // 逐租户显式 TenantId + IgnoreQueryFilters 幂等。25 去重元组（28 写端点去重）覆盖 9 有写端点 menu-key（plan-achievement 仅 view 不种）。
    CP6.WebApi.Seed.MesPermissionSeed.EnsureSeeded(db);

    // M-OA/WF 横切接线 Task 2：OA/WF 菜单锚定 MenuKey（oa-*，真相源 §二 7 键）。紧随 MesPermissionSeed 之后执行。
    // ★须置于下方「无 MenuKey 菜单 RoutePath 自动回填」（全局回填块）之前：OA 菜单 733–740 由本文件下方 OA 菜单插入块
    //   在全局回填块之后 Add 且未设 MenuKey → 洁净首启 MenuKey=null 被 PermissionAggregator 过滤 → OA/WF 全 403
    //   （真相源 §六头号命门）。本种子在回填前对 733–739 各显式设 oa-* MenuKey（含缺行补建）；740 父行留 null。
    //   OA 派生键与真相源逐字一致（零错配，不同于 MES machine-list），命门纯为时序；矫正块严限 7 锚定行按 MenuId 定位。
    CP6.WebApi.Seed.OawfMenuSeed.EnsureSeeded(db);

    // M-OA/WF 横切接线 Task 3b：OA/WF 权限点（Sys_MenuAction + Sys_RoleAction）逐租户启动幂等种子。
    // Task 3a 给 16 控制器 31 真写端点贴了 [RequirePermission] 但 PermissionService 无 admin 旁路——不种 RoleAction 则 admin 也 403。
    // 须置于 OawfMenuSeed 之后（RoleAction 挂锚定 MenuId 733/734/735/737/738/739，菜单行须先在）。
    // 逐租户显式 TenantId + IgnoreQueryFilters 幂等。20 去重元组（31 写端点去重）覆盖 6 有写端点 menu-key
    // （oa-form-search(736) 仅 Query search 只读豁免→view，不种）。
    CP6.WebApi.Seed.OawfPermissionSeed.EnsureSeeded(db);
    CP6.WebApi.Seed.ApprovalBindingPermissionSeed.EnsureSeeded(db);

    // WFS 波③ 事件触发 F-T2：流程触发器权限点 FlowTrigger.View/Edit（菜单 734 oa-flow-admin）逐租户幂等种子。
    // 须置于 OawfPermissionSeed（及 OawfMenuSeed 的 734 MenuKey 回填）之后。「贴点⊆种子」互锁。
    CP6.WebApi.Seed.FlowTriggerPermissionSeed.EnsureSeeded(db);

    // WFS 波④ 信箱体验 B-T2：OA 信箱批量改派权限点 batch-transfer（菜单 733 oa-inbox）逐租户幂等种子。
    // 须置于 OawfPermissionSeed（及 OawfMenuSeed 的 733 MenuKey 回填）之后。「贴点⊆种子」互锁。
    CP6.WebApi.Seed.InboxBatchTransferPermissionSeed.EnsureSeeded(db);

    // WFS 波⑤ 引擎基建 F-T1：年历管理页新菜单 743(oa-work-calendar，插入时显式赋 MenuKey) + 逐租户
    // Calendar.View/Edit（743）+ Connector.View/Edit（挂既有 734 oa-flow-admin）权限点幂等种子。
    // 须置于 OawfPermissionSeed（及 OawfMenuSeed 的 734 锚定）之后、:1005 回填块之前。「贴点⊆种子」互锁。
    CP6.WebApi.Seed.WorkCalendarConnectorPermissionSeed.EnsureSeeded(db);
    CP6.WebApi.Seed.FormDispositionPermissionSeed.EnsureSeeded(db);

    // CRM foundation：先播种禁用菜单目录和逐租户管理员权限；页面交付后再显式启用，避免出现死链接。
    CP6.WebApi.Seed.CrmMenuPermissionSeed.EnsureSeeded(db);

    // 普通角色授权放开波 T1：逐租户预置「一般用户」(RoleId=10) + OA 办理最小键集（4 菜单 740/733/735/737 + 8 操作点）。
    // 洁净部署下各波仅授 admin(RoleId=1)，普通员工无角色可用致 OA 全 403；本种子给每租户开箱即用的办理角色。
    // 须置于 OawfPermissionSeed（及其三附加种子）之后：依赖菜单 740/733/735/737 与 MenuActions 目录已播种，
    // RoleAction 挂锚定 MenuId（菜单行须先在）。幂等 insert-only（行存即跳过，admin 经 RolePermView 手工调整不被重置）。
    CP6.WebApi.Seed.StandardRoleSeed.EnsureSeeded(db);

    // 补充：如果已有菜单数据但缺少用户管理菜单，追加插入
    if (!db.Sys_Menus.Any(m => m.MenuId == 107))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 107, MenuName = "操作日志", RoutePath = "/operlog", Icon = "Notebook", ParentId = 100, OrderNo = 107, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 107 });
        db.SaveChanges();
    }
    // PUB 章00 组织模型：部门管理菜单
    if (!db.Sys_Menus.Any(m => m.MenuId == 108))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 108, MenuName = "部门管理", RoutePath = "/pub/dept", Icon = "OfficeBuilding", ParentId = 100, OrderNo = 108, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 108 });
        db.SaveChanges();
    }
    // PUB 章02 功能权限：角色功能权限菜单
    if (!db.Sys_Menus.Any(m => m.MenuId == 109))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 109, MenuName = "功能权限", RoutePath = "/pub/role-perm", Icon = "Key", ParentId = 100, OrderNo = 109, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 109 });
        db.SaveChanges();
    }
    // PUB 章03 数据权限：数据权限菜单
    if (!db.Sys_Menus.Any(m => m.MenuId == 110))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 110, MenuName = "数据权限", RoutePath = "/pub/data-scope", Icon = "Files", ParentId = 100, OrderNo = 110, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 110 });
        db.SaveChanges();
    }
    // PUB 章04 字段权限：字段权限菜单
    if (!db.Sys_Menus.Any(m => m.MenuId == 111))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 111, MenuName = "字段权限", RoutePath = "/pub/field-perm", Icon = "Lock", ParentId = 100, OrderNo = 111, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 111 });
        db.SaveChanges();
    }
    // PUB 章05 公共模组：采番规则菜单
    if (!db.Sys_Menus.Any(m => m.MenuId == 112))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 112, MenuName = "采番规则", RoutePath = "/pub/seq", Icon = "Ticket", ParentId = 100, OrderNo = 112, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 112 });
        db.SaveChanges();
    }
    // PUB 章08 代码生成菜单
    if (!db.Sys_Menus.Any(m => m.MenuId == 113))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 113, MenuName = "代码生成", RoutePath = "/pub/codegen", Icon = "MagicStick", ParentId = 100, OrderNo = 113, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 113 });
        db.SaveChanges();
    }
    // PUB 章02 资源键回填（B1-D2）：给现有菜单按 RoutePath 派生稳定 MenuKey（权限资源键前缀）
    var menusNoKey = db.Sys_Menus.Where(m => m.MenuKey == null && m.RoutePath != null).ToList();
    if (menusNoKey.Count > 0)
    {
        foreach (var m in menusNoKey)
            m.MenuKey = m.RoutePath!.Trim('/').Replace('/', '-');   // "/pub/dept" → "pub-dept"
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 106))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 106, MenuName = "数据字典", RoutePath = "/dict", Icon = "Collection", ParentId = 100, OrderNo = 106, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 106 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 105))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 105, MenuName = "多语言管理", RoutePath = "/lang", Icon = "ChatLineSquare", ParentId = 100, OrderNo = 105, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 105 });
        db.SaveChanges();
    }
    // i18n 优化 ③：激活 lang 管理页功能权限（首次启用 action 权限子系统）。
    // ActionKeys 计算过滤 MenuKey==null，故菜单105必须有 MenuKey（既有库无 key 需补）。幂等。
    {
        var langMenu = db.Sys_Menus.FirstOrDefault(m => m.MenuId == 105);
        if (langMenu != null && string.IsNullOrEmpty(langMenu.MenuKey))
        {
            langMenu.MenuKey = "lang";
            db.SaveChanges();
        }
        var langActions = new[]
        {
            new { Code = "update", Name = "编辑" },
            new { Code = "delete", Name = "删除" },
            new { Code = "review", Name = "审校" },
            new { Code = "publish", Name = "发布" },
        };
        foreach (var a in langActions)
        {
            if (!db.Sys_MenuActions.Any(x => x.MenuId == 105 && x.ActionCode == a.Code))
                db.Sys_MenuActions.Add(new Sys_MenuAction { MenuId = 105, ActionCode = a.Code, ActionName = a.Name, Sort = 0 });
            if (!db.Sys_RoleActions.Any(x => x.RoleId == 1 && x.MenuId == 105 && x.ActionCode == a.Code))
                db.Sys_RoleActions.Add(new Sys_RoleAction { RoleId = 1, MenuId = 105, ActionCode = a.Code });
        }
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 104))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 104, MenuName = "用户管理", RoutePath = "/user", Icon = "User", ParentId = 100, OrderNo = 104, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 104 });
        db.SaveChanges();
    }
    // MSBBPA010 販売管理 菜单（父）+ 見積計算書 照会/登録（子）
    if (!db.Sys_Menus.Any(m => m.MenuId == 200))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 200, MenuName = "販売管理(ERP)", Icon = "ShoppingBag", OrderNo = 200, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 200 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 201))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 201, MenuName = "見積計算書 照会", RoutePath = "/estimate-calc-list", Icon = "List", ParentId = 200, OrderNo = 201, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 201 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 202))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 202, MenuName = "見積計算書 登録", RoutePath = "/estimate-calc", Icon = "Money", ParentId = 200, OrderNo = 202, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 202 });
        db.SaveChanges();
    }
    // MSBBPA030 / MSBBPA040 御見積書 一覧 / 登録
    if (!db.Sys_Menus.Any(m => m.MenuId == 203))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 203, MenuName = "御見積書 一覧", RoutePath = "/quotation-list", Icon = "Tickets", ParentId = 200, OrderNo = 203, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 203 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 204))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 204, MenuName = "御見積書 登録", RoutePath = "/quotation", Icon = "EditPen", ParentId = 200, OrderNo = 204, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 204 });
        db.SaveChanges();
    }
    // MSBBPA050 / MSBBPA060 製品マスタ 登録 / 一覧
    if (!db.Sys_Menus.Any(m => m.MenuId == 205))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 205, MenuName = "製品マスタ 一覧", RoutePath = "/product-list", Icon = "Goods", ParentId = 200, OrderNo = 205, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 205 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 206))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 206, MenuName = "製品マスタ 登録", RoutePath = "/product", Icon = "Box", ParentId = 200, OrderNo = 206, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 206 });
        db.SaveChanges();
    }
    // MSBBPA070 / 080 / 090 受注入力 / 一覧 / 単価訂正
    if (!db.Sys_Menus.Any(m => m.MenuId == 207))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 207, MenuName = "受注一覧照会", RoutePath = "/order-list", Icon = "Files", ParentId = 200, OrderNo = 207, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 207 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 208))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 208, MenuName = "受注入力", RoutePath = "/order", Icon = "DocumentAdd", ParentId = 200, OrderNo = 208, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 208 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 209))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 209, MenuName = "単価訂正", RoutePath = "/order-price-correction", Icon = "PriceTag", ParentId = 200, OrderNo = 209, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 209 });
        db.SaveChanges();
    }
    // MSBBPA100 / 110 / 120 FSC・取引先マスタ
    if (!db.Sys_Menus.Any(m => m.MenuId == 210))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 210, MenuName = "FSC チェックシート", RoutePath = "/fsc-checklist", Icon = "Document", ParentId = 200, OrderNo = 210, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 210 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 211))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 211, MenuName = "取引先マスタ 一覧", RoutePath = "/business-partner-list", Icon = "OfficeBuilding", ParentId = 200, OrderNo = 211, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 211 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 212))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 212, MenuName = "取引先マスタ 登録", RoutePath = "/business-partner", Icon = "User", ParentId = 200, OrderNo = 212, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 212 });
        db.SaveChanges();
    }
    // MSBBPA130 / 140 / 150 シート単価・版型/木型マスタ
    if (!db.Sys_Menus.Any(m => m.MenuId == 213))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 213, MenuName = "シート単価マスタ", RoutePath = "/sheet-unit-price", Icon = "Coin", ParentId = 200, OrderNo = 213, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 213 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 214))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 214, MenuName = "版型/木型 一覧", RoutePath = "/plate-mold-list", Icon = "Tools", ParentId = 200, OrderNo = 214, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 214 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 215))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 215, MenuName = "版型/木型 登録", RoutePath = "/plate-mold", Icon = "Stamp", ParentId = 200, OrderNo = 215, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 215 });
        db.SaveChanges();
    }

    // ═══════════════════════════════════════════════════════════
    //  财务（Fin）总账内核 菜单（章01+02）
    // ═══════════════════════════════════════════════════════════
    if (!db.Sys_Menus.Any(m => m.MenuId == 600))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 600, MenuName = "财务管理(Fin)", Icon = "Money", OrderNo = 250, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 600 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 601))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 601, MenuName = "会计科目", RoutePath = "/fin/account", Icon = "Collection", ParentId = 600, OrderNo = 251, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 601 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 602))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 602, MenuName = "记账凭证", RoutePath = "/fin/journal", Icon = "Document", ParentId = 600, OrderNo = 252, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 602 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 603))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 603, MenuName = "试算平衡表", RoutePath = "/fin/trial-balance", Icon = "Histogram", ParentId = 600, OrderNo = 253, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 603 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 604))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 604, MenuName = "会计期间/月结", RoutePath = "/fin/period", Icon = "Calendar", ParentId = 600, OrderNo = 254, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 604 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 605))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 605, MenuName = "应付发票", RoutePath = "/fin/ap-invoice", Icon = "Tickets", ParentId = 600, OrderNo = 255, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 605 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 606))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 606, MenuName = "付款/核销", RoutePath = "/fin/ap-payment", Icon = "Wallet", ParentId = 600, OrderNo = 256, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 606 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 607))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 607, MenuName = "应付账龄", RoutePath = "/fin/ap-aging", Icon = "Histogram", ParentId = 600, OrderNo = 257, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 607 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 608))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 608, MenuName = "应收发票", RoutePath = "/fin/ar-invoice", Icon = "Tickets", ParentId = 600, OrderNo = 258, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 608 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 609))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 609, MenuName = "收款/核销", RoutePath = "/fin/ar-receipt", Icon = "Wallet", ParentId = 600, OrderNo = 259, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 609 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 610))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 610, MenuName = "应收账龄", RoutePath = "/fin/ar-aging", Icon = "Histogram", ParentId = 600, OrderNo = 260, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 610 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 611))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 611, MenuName = "资产负债表", RoutePath = "/fin/balance-sheet", Icon = "Coin", ParentId = 600, OrderNo = 261, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 611 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 612))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 612, MenuName = "损益表", RoutePath = "/fin/income-statement", Icon = "TrendCharts", ParentId = 600, OrderNo = 262, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 612 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 613))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 613, MenuName = "成本核算", RoutePath = "/fin/cost", Icon = "ScaleToOriginal", ParentId = 600, OrderNo = 263, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 613 });
        db.SaveChanges();
    }
    // A4 §9：银行对账菜单 614（撮合台）+ 619 对账会话 + 620 导入模板。
    // 路由为菜单驱动注册（router/index.ts addDynamicRoutes 仅给有 Sys_Menu 的 routePath 注册路由）——
    // 3 个视图须各有菜单，否则会话/模板视图路由不注册 → 白屏不可达。
    if (!db.Sys_Menus.Any(m => m.MenuId == 614))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 614, MenuName = "银行对账", RoutePath = "/fin/bank-reconciliation", Icon = "Money", ParentId = 600, OrderNo = 270, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 614 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 619))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 619, MenuName = "对账会话", RoutePath = "/fin/bank-statement", Icon = "Tickets", ParentId = 600, OrderNo = 271, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 619 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 620))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 620, MenuName = "导入模板", RoutePath = "/fin/bank-import-profile", Icon = "Postcard", ParentId = 600, OrderNo = 272, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 620 });
        db.SaveChanges();
    }
    // A5 §10：预算管理菜单 621（父）+ 622 预算编制 + 623 执行分析。
    // 路由为菜单驱动注册（router/index.ts addDynamicRoutes 仅给有 Sys_Menu 的 routePath 注册路由）——
    // 2 个视图须各有菜单，否则路由不注册 → 白屏不可达（A4 H-3 教训）。
    if (!db.Sys_Menus.Any(m => m.MenuId == 621))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 621, MenuName = "预算管理", Icon = "DataAnalysis", ParentId = 600, OrderNo = 290, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 621 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 622))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 622, MenuName = "预算编制", RoutePath = "/fin/budget", Icon = "EditPen", ParentId = 621, OrderNo = 291, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 622 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 623))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 623, MenuName = "执行分析", RoutePath = "/fin/budget/vs-actual", Icon = "TrendCharts", ParentId = 621, OrderNo = 292, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 623 });
        db.SaveChanges();
    }
    // A3 §10：固定资产 4 菜单（615~618）+ admin 授权
    if (!db.Sys_Menus.Any(m => m.MenuId == 615))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 615, MenuName = "资产分类", RoutePath = "/fin/asset-category", Icon = "Postcard", ParentId = 600, OrderNo = 280, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 615 });
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 616))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 616, MenuName = "资产卡片", RoutePath = "/fin/asset-card", Icon = "Tickets", ParentId = 600, OrderNo = 281, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 616 });
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 617))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 617, MenuName = "折旧计提", RoutePath = "/fin/asset-deprec", Icon = "Money", ParentId = 600, OrderNo = 282, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 617 });
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 618))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 618, MenuName = "资产处置", RoutePath = "/fin/asset-disposal", Icon = "Sell", ParentId = 600, OrderNo = 283, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 618 });
    }
    db.SaveChanges();
    // 财务（Fin）功能权限点（D-2）：GL/AP/AR 变更端点的操作点 seed + 授权 admin(RoleId=1)。
    // 资源键 = Sys_Menu.MenuKey（由 RoutePath 派生，如 /fin/ar-invoice → fin-ar-invoice）。
    // PermissionService.HasActionAsync 无 admin 旁路：贴 [RequirePermission] 的端点必须在此 seed+授权，否则 admin 也 403。幂等。
    {
        // 确保 Fin 菜单的 MenuKey 已就位（全新库首启时这些菜单在上方 §545 回填之后才创建，故此处补一次，与全局回填同算法）
        foreach (var fm in db.Sys_Menus.Where(m => m.MenuKey == null && m.RoutePath != null && m.MenuId >= 601 && m.MenuId <= 623).ToList())
            fm.MenuKey = fm.RoutePath!.Trim('/').Replace('/', '-');
        db.SaveChanges();

        // (MenuId, ActionCode, ActionName) —— 与各控制器 [RequirePermission(menuKey, action)] 一一对应
        var finActions = new (int MenuId, string Code, string Name)[]
        {
            (601, "add", "新建"), (601, "edit", "编辑"), (601, "deactivate", "停用"), (601, "import", "导入"),
            (602, "add", "新建"), (602, "submit", "提交复核"), (602, "post", "过账"), (602, "reject", "驳回"), (602, "reverse", "红冲"),
            (604, "close", "结账"), (604, "reopen", "反结账"),
            (605, "add", "新建"), (605, "post", "过账"),
            (606, "add", "新建"), (606, "settle", "核销"), (606, "reverse", "撤销"), (606, "bank", "银行账户"), (606, "tax", "税码"),
            (608, "add", "新建"), (608, "post", "过账"), (608, "credit-memo", "销售红字"), (608, "reverse", "红冲"),
            (609, "add", "新建"), (609, "settle", "核销"), (609, "reverse", "撤销"),
            (613, "collect", "归集"), (613, "settle", "结转"),
            // A3 §7 固定资产 4 菜单（615~618）操作权限点（view 为读端点权限点，控制器 GET 强校验）
            (615, "view", "查看"), (615, "add", "新建"), (615, "edit", "编辑"), (615, "delete", "删除"),
            (616, "view", "查看"), (616, "add", "新建"), (616, "edit", "编辑"), (616, "activate", "启用"),
            (617, "view", "查看"), (617, "run", "计提"), (617, "post", "过账"), (617, "reverse", "反冲"),
            (618, "view", "查看"), (618, "add", "新建"), (618, "confirm", "确认"), (618, "reverse", "反冲"),
            // A4 §11 银行对账（614）操作权限点
            (614, "view", "查看"), (614, "import", "导入"), (614, "match", "撮合"),
            (614, "generate-voucher", "生成凭证"), (614, "mark-pending", "标记未达"),
            (614, "lock", "锁定"), (614, "unlock", "解锁"), (614, "profile-manage", "模板维护"),
            // A5 §12 预算编制（622）操作权限点——所有预算控制器均用 fin-budget 资源键（MenuKey 622="/fin/budget"→"fin-budget"）
            (622, "view", "查看"), (622, "add", "新建"), (622, "edit", "编辑"), (622, "delete", "删除"),
            (622, "submit", "送审"), (622, "activate", "激活"), (622, "import", "导入"), (622, "copy", "复制"),
        };
        foreach (var (menuId, code, name) in finActions)
        {
            if (!db.Sys_MenuActions.Any(x => x.MenuId == menuId && x.ActionCode == code))
                db.Sys_MenuActions.Add(new Sys_MenuAction { MenuId = menuId, ActionCode = code, ActionName = name, Sort = 0 });
            if (!db.Sys_RoleActions.Any(x => x.RoleId == 1 && x.MenuId == menuId && x.ActionCode == code))
                db.Sys_RoleActions.Add(new Sys_RoleAction { RoleId = 1, MenuId = menuId, ActionCode = code });
        }
        db.SaveChanges();
    }

    // F1 波G G.1：年结高危端点（PeriodController year-close/reopen-year）权限点逐租户种子。
    // 上方 D-2 finActions 块仅默认租户（.Any 受行级过滤）；本块照 M-WMS T3b 逐租户显式 TenantId + IgnoreQueryFilters，
    // 覆盖全部租户 admin（否则非默认租户 admin 年结 403）。须置于 Fin 权限块之后（MenuKey 604 已回填、菜单行已在）。幂等。
    CP6.WebApi.Seed.FinPeriodPermissionSeed.EnsureSeeded(db);
    CP6.WebApi.Seed.FundsEvidencePermissionSeed.EnsureSeeded(db);
    if (db.Database.IsNpgsql())
    {
        CP6.WebApi.Seed.FinCostViewSeed.EnsureSeeded(db);
        CP6.Persistence.PostgreSql.GlJournalPermissionSeedV1.EnsureDeclared(db);
        CP6.Persistence.PostgreSql.BudgetReportPermissionSeedV1.EnsureDeclared(db);
        CP6.Persistence.PostgreSql.AssetPermissionSeedV1.EnsureDeclared(db);
    }

    // S 类认证加固（T8）：安全审计日志菜单（114，挂"系统管理"100 组）+ admin 授权 + query 操作权限点。
    // 菜单驱动路由注册（无 Sys_Menu 则前端路由不注册 → 白屏不可达，A4 H-3 教训）。
    if (!db.Sys_Menus.Any(m => m.MenuId == 114))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 114, MenuName = "安全日志", RoutePath = "/sys/security-log", Icon = "Lock", ParentId = 100, OrderNo = 114, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 114 });
        db.SaveChanges();
    }
    // 安全日志权限点：PermissionService.HasActionAsync 无 admin 旁路，[RequirePermission("sys-security-log","query")]
    // 须在此 seed + 授权 admin，否则 admin 也 403。幂等。MenuKey 本地回填（全局回填 §684 早于本菜单创建）。
    {
        var secMenu = db.Sys_Menus.FirstOrDefault(m => m.MenuId == 114);
        if (secMenu != null && string.IsNullOrEmpty(secMenu.MenuKey))
        {
            secMenu.MenuKey = secMenu.RoutePath!.Trim('/').Replace('/', '-');   // → sys-security-log
            db.SaveChanges();
        }
        var secActions = new (int MenuId, string Code, string Name)[] { (114, "query", "查看") };
        foreach (var (menuId, code, name) in secActions)
        {
            if (!db.Sys_MenuActions.Any(x => x.MenuId == menuId && x.ActionCode == code))
                db.Sys_MenuActions.Add(new Sys_MenuAction { MenuId = menuId, ActionCode = code, ActionName = name, Sort = 0 });
            if (!db.Sys_RoleActions.Any(x => x.RoleId == 1 && x.MenuId == menuId && x.ActionCode == code))
                db.Sys_RoleActions.Add(new Sys_RoleAction { RoleId = 1, MenuId = menuId, ActionCode = code });
        }
        db.SaveChanges();
    }

    // #4 字段审计（T5）：字段审计菜单（115，挂"系统管理"100 组）+ admin 授权 + query 操作权限点。
    // 菜单驱动前端路由注册（无 Sys_Menu 则路由不注册 → 不可达，A4 H-3 教训）。
    if (!db.Sys_Menus.Any(m => m.MenuId == 115))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 115, MenuName = "字段审计", RoutePath = "/sys/field-audit", Icon = "Document", ParentId = 100, OrderNo = 115, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 115 });
        db.SaveChanges();
    }
    // 字段审计权限点：PermissionService.HasActionAsync 无 admin 旁路，[RequirePermission("sys-field-audit","query")]
    // 须在此 seed + 授权 admin，否则 admin 也 403。幂等。MenuKey 本地回填（全局回填早于本菜单创建）。
    {
        var faMenu = db.Sys_Menus.FirstOrDefault(m => m.MenuId == 115);
        if (faMenu != null && string.IsNullOrEmpty(faMenu.MenuKey))
        {
            faMenu.MenuKey = faMenu.RoutePath!.Trim('/').Replace('/', '-');   // → sys-field-audit
            db.SaveChanges();
        }
        var faActions = new (int MenuId, string Code, string Name)[] { (115, "query", "查看") };
        foreach (var (menuId, code, name) in faActions)
        {
            if (!db.Sys_MenuActions.Any(x => x.MenuId == menuId && x.ActionCode == code))
                db.Sys_MenuActions.Add(new Sys_MenuAction { MenuId = menuId, ActionCode = code, ActionName = name, Sort = 0 });
            if (!db.Sys_RoleActions.Any(x => x.RoleId == 1 && x.MenuId == menuId && x.ActionCode == code))
                db.Sys_RoleActions.Add(new Sys_RoleAction { RoleId = 1, MenuId = menuId, ActionCode = code });
        }
        db.SaveChanges();
    }

    // S 类 #3 SSO（T7）：租户 SSO 配置菜单（116，挂"系统管理"100 组）+ admin 授权 + query/edit 操作权限点。
    // 菜单驱动前端路由注册（无 Sys_Menu 则路由不注册）。MenuKey 本地回填（全局回填 §684 早于本菜单创建）。幂等。
    if (!db.Sys_Menus.Any(m => m.MenuId == 116))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 116, MenuName = "SSO配置", RoutePath = "/sys/sso-config", Icon = "Key", ParentId = 100, OrderNo = 116, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 116 });
        db.SaveChanges();
    }
    {
        var ssoMenu = db.Sys_Menus.FirstOrDefault(m => m.MenuId == 116);
        if (ssoMenu != null && string.IsNullOrEmpty(ssoMenu.MenuKey))
        {
            ssoMenu.MenuKey = ssoMenu.RoutePath!.Trim('/').Replace('/', '-');   // → sys-sso-config
            db.SaveChanges();
        }
        var ssoActions = new (int MenuId, string Code, string Name)[] { (116, "query", "查看"), (116, "edit", "编辑") };
        foreach (var (menuId, code, name) in ssoActions)
        {
            if (!db.Sys_MenuActions.Any(x => x.MenuId == menuId && x.ActionCode == code))
                db.Sys_MenuActions.Add(new Sys_MenuAction { MenuId = menuId, ActionCode = code, ActionName = name, Sort = 0 });
            if (!db.Sys_RoleActions.Any(x => x.RoleId == 1 && x.MenuId == menuId && x.ActionCode == code))
                db.Sys_RoleActions.Add(new Sys_RoleAction { RoleId = 1, MenuId = menuId, ActionCode = code });
        }
        db.SaveChanges();
    }

    // S 类授权加固(2026-06-22)：9 Sys 控制器细粒度权限点授 admin。
    // PermissionService.HasActionAsync 无 admin 旁路：贴 [RequirePermission] 的 Sys 端点必须在此 seed+授权 RoleId=1，否则 admin 也 403。幂等。
    // 菜单 MenuKey（101~113）由全局回填 §684（RoutePath 派生）已覆盖，无需本地补。
    {
        var sysActions = new (int MenuId, string Code, string Name)[]
        {
            (101, "query", "查看"), (101, "add", "新建"), (101, "edit", "编辑"), (101, "delete", "删除"),  // role
            (102, "add", "新建"), (102, "edit", "编辑"), (102, "delete", "删除"),                          // menu
            (104, "query", "查看"), (104, "add", "新建"), (104, "edit", "编辑"), (104, "delete", "删除"),  // user
            (106, "add", "新建"), (106, "edit", "编辑"), (106, "delete", "删除"),                          // dict
            (107, "query", "查看"), (107, "delete", "清空"),                                              // operlog
            (108, "add", "新建"), (108, "edit", "编辑"), (108, "delete", "删除"),                          // pub-dept
            (109, "query", "查看"), (109, "edit", "编辑"),                                                // pub-role-perm
            (110, "query", "查看"), (110, "edit", "编辑"),                                                // pub-data-scope
            (111, "query", "查看"), (111, "edit", "编辑"),                                                // pub-field-perm
        };
        foreach (var (menuId, code, name) in sysActions)
        {
            if (!db.Sys_MenuActions.Any(x => x.MenuId == menuId && x.ActionCode == code))
                db.Sys_MenuActions.Add(new Sys_MenuAction { MenuId = menuId, ActionCode = code, ActionName = name, Sort = 0 });
            if (!db.Sys_RoleActions.Any(x => x.RoleId == 1 && x.MenuId == menuId && x.ActionCode == code))
                db.Sys_RoleActions.Add(new Sys_RoleAction { RoleId = 1, MenuId = menuId, ActionCode = code });
        }
        db.SaveChanges();
    }

    // ═══════════════════════════════════════════════════════════
    //  采购（Pur）MVP 章01~04 菜单（700 组）+ 功能权限点
    // ═══════════════════════════════════════════════════════════
    if (!db.Sys_Menus.Any(m => m.MenuId == 700))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 700, MenuName = "采购管理(Pur)", Icon = "ShoppingCart", OrderNo = 245, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 700 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 701))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 701, MenuName = "供应商价表", RoutePath = "/pur/supplier-price", Icon = "PriceTag", ParentId = 700, OrderNo = 701, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 701 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 702))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 702, MenuName = "采购订单", RoutePath = "/pur/po", Icon = "Document", ParentId = 700, OrderNo = 702, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 702 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 703))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 703, MenuName = "采购收货", RoutePath = "/pur/gr", Icon = "Box", ParentId = 700, OrderNo = 703, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 703 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 704))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 704, MenuName = "三单匹配", RoutePath = "/pur/match", Icon = "Connection", ParentId = 700, OrderNo = 704, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 704 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 705))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 705, MenuName = "询价比价", RoutePath = "/pur/rfq", MenuKey = "pur-rfq", Icon = "Histogram", ParentId = 700, OrderNo = 705, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 705 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 706))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 706, MenuName = "采购申请", RoutePath = "/pur/pr", MenuKey = "pur-pr", Icon = "Tickets", ParentId = 700, OrderNo = 706, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 706 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 707))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 707, MenuName = "外注加工", RoutePath = "/pur/subcontract", MenuKey = "pur-subcontract", Icon = "SetUp", ParentId = 700, OrderNo = 707, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 707 });
        db.SaveChanges();
    }
    CP6.WebApi.Seed.PurReconcileMenuSeed.EnsureSeeded(db);
    // 计划中台（Plan）P1 MRP 菜单（730 组）—— 置于采购之后（OrderNo 246）
    if (!db.Sys_Menus.Any(m => m.MenuId == 730))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 730, MenuName = "计划中台(Plan)", Icon = "DataLine", OrderNo = 246, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 730 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 731))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 731, MenuName = "MRP运算看板", RoutePath = "/plan/mrp", MenuKey = "plan-mrp", Icon = "Histogram", ParentId = 730, OrderNo = 731, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 731 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 732))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 732, MenuName = "计划主数据", RoutePath = "/plan/item-policy", MenuKey = "plan-item-policy", Icon = "Setting", ParentId = 730, OrderNo = 732, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 732 });
        db.SaveChanges();
    }
    // OA 电子表单信箱（Phase B）菜单（740 父组 + 733/734 子项）—— 置于计划中台之后（OrderNo 249~）
    // 幂等：每项按 MenuId 独立守卫，**置于 `if (!db.Sys_Menus.Any())` 块外**，既有库同样会被追加。
    if (!db.Sys_Menus.Any(m => m.MenuId == 740))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 740, MenuName = "OA工作流", Icon = "MessageBox", OrderNo = 249, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 740 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 733))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 733, MenuName = "电子表单信箱", RoutePath = "/oa/inbox", Icon = "Inbox", ParentId = 740, OrderNo = 733, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 733 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 734))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 734, MenuName = "流程管理", RoutePath = "/oa/flow-admin", Icon = "Operation", ParentId = 740, OrderNo = 734, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 734 });
        db.SaveChanges();
    }
    // OA Phase C 菜单（735/736/737）—— 幂等，置于 Phase B 734 之后
    if (!db.Sys_Menus.Any(m => m.MenuId == 735))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 735, MenuName = "填單", RoutePath = "/oa/form-catalog", Icon = "EditPen", ParentId = 740, OrderNo = 735, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 735 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 736))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 736, MenuName = "表单查询", RoutePath = "/oa/form-search", Icon = "Search", ParentId = 740, OrderNo = 736, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 736 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 737))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 737, MenuName = "设定", RoutePath = "/oa/settings", Icon = "Setting", ParentId = 740, OrderNo = 737, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 737 });
        db.SaveChanges();
    }
    // OA Phase C′ 菜单（738 流程设计器）—— 幂等，置于 Phase C 737 之后
    if (!db.Sys_Menus.Any(m => m.MenuId == 738))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 738, MenuName = "流程设计器", RoutePath = "/oa/designer", Icon = "Edit", ParentId = 740, OrderNo = 738, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 738 });
        db.SaveChanges();
    }
    // WFS 审批人解析：审批人映射维护菜单（739）—— 幂等，置于 C′ 738 之后
    if (!db.Sys_Menus.Any(m => m.MenuId == 739))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 739, MenuName = "approverMap", RoutePath = "/oa/approver-map", Icon = "Edit", ParentId = 740, OrderNo = 739, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 739 });
        db.SaveChanges();
    }
    // 采购功能权限点：701–704 MenuKey 回填（705/706/707 已在菜单插入时显式赋值，首启即就位，不依赖 :922 全局回填）。
    {
        foreach (var pm in db.Sys_Menus.Where(m => m.MenuKey == null && m.RoutePath != null && m.MenuId >= 701 && m.MenuId <= 704).ToList())
            pm.MenuKey = pm.RoutePath!.Trim('/').Replace('/', '-');
        db.SaveChanges();
    }
    // 逐租户播 Pur 全 24 权限键（既有 10 + 新 14，含 subcontract:view）+ 授 admin(RoleId=1)。
    // 取代原仅默认租户的内联块（真相源 docs/seeds/pur-permission-keys.md §六 硬前置②）；须置于 Pur 菜单 + 705/706/707 MenuKey 之后（RoleAction 挂锚定 MenuId 701–707）。
    CP6.WebApi.Seed.PurPermissionSeed.EnsureSeeded(db);
    CP6.WebApi.Seed.PurPermissionSeed.EnsureRfqRevisionActions(db);
    CP6.WebApi.Seed.PurPermissionSeed.EnsureGoodsReceiptProviderActions(db);

    // 逐租户登记 Plan/Pub 动作并授权管理员角色，含独立的计划策略冻结动作。
    // 真相源 docs/seeds/planpub-permission-keys.md §六 次硬前置②；须置于 Plan 菜单 + 731/732 MenuKey 之后（RoleAction 挂锚定 MenuId 731/732/113/112，Pub 112/113 :1008 全局回填已就位）。Attachment 三端点组件豁免不入种子。
    CP6.WebApi.Seed.PlanPubPermissionSeed.EnsureSeeded(db);

    // ═══════════════════════════════════════════════════════════
    //  MSBBME010〜090 MES 製造執行 菜单
    // ═══════════════════════════════════════════════════════════
    if (!db.Sys_Menus.Any(m => m.MenuId == 300))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 300, MenuName = "製造執行(MES)", Icon = "SetUp", OrderNo = 300, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 300 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 302))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 302, MenuName = "製造指図 入力", RoutePath = "/mes/work-order", Icon = "DocumentAdd", ParentId = 300, OrderNo = 302, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 302 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 303))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 303, MenuName = "製造指図 一覧", RoutePath = "/mes/work-order-list", Icon = "Files", ParentId = 300, OrderNo = 303, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 303 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 304))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 304, MenuName = "製造実績 入力", RoutePath = "/mes/production-result", Icon = "EditPen", ParentId = 300, OrderNo = 304, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 304 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 305))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 305, MenuName = "製造実績 一覧", RoutePath = "/mes/production-result-list", Icon = "DataLine", ParentId = 300, OrderNo = 305, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 305 });
        db.SaveChanges();
    }
    // ME060 / 070 / 080
    if (!db.Sys_Menus.Any(m => m.MenuId == 306))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 306, MenuName = "品質検査 入力", RoutePath = "/mes/quality-inspection", Icon = "Operation", ParentId = 300, OrderNo = 306, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 306 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 307))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 307, MenuName = "品質検査 一覧", RoutePath = "/mes/quality-inspection-list", Icon = "Histogram", ParentId = 300, OrderNo = 307, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 307 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 308))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 308, MenuName = "不良品管理", RoutePath = "/mes/defect", Icon = "Warning", ParentId = 300, OrderNo = 308, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 308 });
        db.SaveChanges();
    }
    // ME010 / ME090
    if (!db.Sys_Menus.Any(m => m.MenuId == 301))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 301, MenuName = "生産計画ボード", RoutePath = "/mes/planning-board", Icon = "Calendar", ParentId = 300, OrderNo = 301, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 301 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 309))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 309, MenuName = "MESダッシュボード", RoutePath = "/mes/dashboard", Icon = "PieChart", ParentId = 300, OrderNo = 309, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 309 });
        db.SaveChanges();
    }
    // MES Phase 4：設備管理 / OEE / Control Tower
    if (!db.Sys_Menus.Any(m => m.MenuId == 310))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 310, MenuName = "設備管理", RoutePath = "/mes/machine-list", Icon = "Monitor", ParentId = 300, OrderNo = 310, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 310 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 311))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 311, MenuName = "OEE 分析", RoutePath = "/mes/oee", Icon = "TrendCharts", ParentId = 300, OrderNo = 311, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 311 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 312))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 312, MenuName = "Control Tower 大屏", RoutePath = "/mes/control-tower", Icon = "Aim", ParentId = 300, OrderNo = 312, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 312 });
        db.SaveChanges();
    }
    // Gap 3.3 生産計画達成率レポート
    if (!db.Sys_Menus.Any(m => m.MenuId == 313))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 313, MenuName = "生産計画達成率", RoutePath = "/mes/plan-achievement", Icon = "DataLine", ParentId = 300, OrderNo = 313, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 313 });
        db.SaveChanges();
    }
    // A2 工艺路线完善：工作中心 + 工序费率 主数据（MES 组 300 子项 314/315）。幂等。
    if (!db.Sys_Menus.Any(m => m.MenuId == 314))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 314, MenuName = "工作中心", RoutePath = "/mes/work-center", Icon = "Setting", ParentId = 300, OrderNo = 314, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 314 });
        db.SaveChanges();
    }
    if (!db.Sys_Menus.Any(m => m.MenuId == 315))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 315, MenuName = "工序费率", RoutePath = "/mes/process-cost-rate", Icon = "Money", ParentId = 300, OrderNo = 315, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 315 });
        db.SaveChanges();
    }

    // ─────────────────────────────────────────────────────────────
    //  設備マスタ サンプル seed
    // ─────────────────────────────────────────────────────────────
    if (!db.Machines.Any())
    {
        var now = DateTime.Now;
        var seedMachines = new (string Cd, string Name, string Type, string Process, string Wg, decimal CapPerHour, decimal CycleSec)[]
        {
            ("M001", "印刷機 4色 #1",  "PRINT",  "P01", "WG-PRINT", 6000m, 0.6m),
            ("M002", "印刷機 4色 #2",  "PRINT",  "P01", "WG-PRINT", 6000m, 0.6m),
            ("M003", "貼合機 #1",      "LAMINAT","P02", "WG-LAMI",  3000m, 1.2m),
            ("M004", "トムソン #1",    "DIECUT", "P03", "WG-DIE",   2400m, 1.5m),
            ("M005", "トムソン #2",    "DIECUT", "P03", "WG-DIE",   2400m, 1.5m),
            ("M006", "グルア #1",      "GLUE",   "P04", "WG-GLUE",  1800m, 2.0m),
        };
        foreach (var (cd, name, type, proc, wg, cap, cycle) in seedMachines)
        {
            db.Machines.Add(new CP6.Entity.DomainModels.Mes.Machine
            {
                MachineCd = cd,
                MachineName = name,
                MachineType = type,
                ProcessCd = proc,
                WgCd = wg,
                Status = 0,
                PlannedRunMinutesPerDay = 480,
                CapacityPerHour = cap,
                StandardCycleSec = cycle,
                ActiveFlg = true,
                InstallDate = DateTime.Today.AddYears(-3),
                Creator = "system",
                CreateDate = now,
            });
        }
        db.SaveChanges();
    }

    // ─────────────────────────────────────────────────────────────
    //  不良分類マスタ (M_DefectCategory / ME-M002) seed 数据 — 仕様書 §7.1
    // ─────────────────────────────────────────────────────────────
    if (!db.DefectCategories.Any())
    {
        var now = DateTime.Now;
        var seedDefects = new (string Cat, string CatName, string Detail, string DetailName)[]
        {
            // D01 寸法不良
            ("D01", "寸法不良", "01", "巾寸法外れ"),
            ("D01", "寸法不良", "02", "流れ寸法外れ"),
            ("D01", "寸法不良", "03", "型ズレ"),
            // D02 印刷不良
            ("D02", "印刷不良", "01", "色差"),
            ("D02", "印刷不良", "02", "見当ズレ"),
            ("D02", "印刷不良", "03", "インキ飛び"),
            ("D02", "印刷不良", "04", "汚れ"),
            ("D02", "印刷不良", "05", "抜け"),
            // D03 貼合不良
            ("D03", "貼合不良", "01", "段つぶれ"),
            ("D03", "貼合不良", "02", "接着不良"),
            ("D03", "貼合不良", "03", "反り"),
            ("D03", "貼合不良", "04", "ブリスター"),
            // D04 トムソン不良
            ("D04", "トムソン不良", "01", "抜きズレ"),
            ("D04", "トムソン不良", "02", "罫線割れ"),
            ("D04", "トムソン不良", "03", "バリ"),
            ("D04", "トムソン不良", "04", "角切れ"),
            // D05 グルア不良
            ("D05", "グルア不良", "01", "接着不良"),
            ("D05", "グルア不良", "02", "位置ズレ"),
            ("D05", "グルア不良", "03", "糊はみ出し"),
            // D06 材料不良
            ("D06", "材料不良", "01", "原紙不良"),
            ("D06", "材料不良", "02", "インキ不良"),
            ("D06", "材料不良", "03", "糊不良"),
            // D07 その他
            ("D07", "その他", "01", "作業ミス"),
            ("D07", "その他", "02", "設備故障"),
            ("D07", "その他", "99", "その他"),
        };

        int sort = 1;
        foreach (var (cat, catName, detail, detailName) in seedDefects)
        {
            db.DefectCategories.Add(new CP6.Entity.DomainModels.Mes.DefectCategory
            {
                CategoryCd = cat,
                DetailCd = detail,
                CategoryName = catName,
                DetailName = detailName,
                SortOrder = sort++,
                ActiveFlg = true,
                Creator = "system",
                CreateDate = now,
            });
        }
        db.SaveChanges();
    }

    // （原此处有第二处 admin 明文 seed——无 RoleId 的 legacy 残留，且位于 EnsureHashed 之后会落明文；
    //   规范 admin 已在上方 menu seed 块以 RoleId=1 建立并被 EnsureHashed 哈希，故删除该重复块。S 类 T1 review I2）

    // [fresh-deploy fix] Sys_Lang 种子幂等助手：过滤掉 DB 已存在的 LangKey + 批内重复后再插，
    // 避免全新库首跑时「补充」块与主块的重叠键撞 UX_Sys_Lang_Tenant_Key(2601)。所有词条种子块改走此助手。
    void SeedLangs(params Sys_Lang[] items)
    {
        var existing = db.Sys_Langs.AsNoTracking().Select(l => l.LangKey).ToHashSet();
        var seen = new HashSet<string>();
        var toInsert = items.Where(i => !existing.Contains(i.LangKey) && seen.Add(i.LangKey)).ToList();
        if (toInsert.Count > 0) db.Sys_Langs.AddRange(toInsert);
    }

    string? dashboardNavigationKey = "nav.2";
    if (database.Provider == DatabaseProvider.PostgreSql)
    {
        var dashboardMenuId = db.Sys_Menus.Where(menu => menu.RoutePath == "/dashboard" && menu.MenuKey == "dashboard")
            .Select(menu => (int?)menu.MenuId).SingleOrDefault();
        dashboardNavigationKey = dashboardMenuId is int id ? $"nav.{id}" : null;
    }
    if (dashboardNavigationKey is not null)
        SeedLangs(new Sys_Lang { LangKey = dashboardNavigationKey, ZhCN = "仪表盘", ZhTW = "儀表盤", En = "Dashboard", Ja = "ダッシュボード", Ko = "대시보드" });

    // 多语言词条种子数据（幂等走上方 SeedLangs；合并 main 后统一用 SeedLangs，删去 Space 侧重复的 AddLangs）
    // [restored-db fix] 原 if (!db.Sys_Langs.Any()) 全空守卫会让"恢复旧库"场景跳过本块后续新增词条；
    // SeedLangs 逐键幂等（见上方助手），与其余 11 个种子块保持一致，无需全空守卫。保留裸块只为最小 diff。
    {
        SeedLangs(
            new Sys_Lang { LangKey = "app.title", ZhCN = "CP6 管理系统", ZhTW = "CP6 管理系統", En = "CP6 Admin", Ja = "CP6 管理システム", Ko = "CP6 관리 시스템" },
            new Sys_Lang { LangKey = "login.title", ZhCN = "CP6 管理系统", ZhTW = "CP6 管理系統", En = "CP6 Admin", Ja = "CP6 管理システム", Ko = "CP6 관리 시스템" },
            new Sys_Lang { LangKey = "login.username", ZhCN = "请输入用户名", ZhTW = "請輸入使用者名稱", En = "Enter username", Ja = "ユーザー名を入力", Ko = "사용자명 입력" },
            new Sys_Lang { LangKey = "login.password", ZhCN = "请输入密码", ZhTW = "請輸入密碼", En = "Enter password", Ja = "パスワードを入力", Ko = "비밀번호 입력" },
            new Sys_Lang { LangKey = "login.button", ZhCN = "登 录", ZhTW = "登 入", En = "Login", Ja = "ログイン", Ko = "로그인" },
            new Sys_Lang { LangKey = "login.success", ZhCN = "登录成功", ZhTW = "登入成功", En = "Login successful", Ja = "ログイン成功", Ko = "로그인 성공" },
            new Sys_Lang { LangKey = "login.usernameRequired", ZhCN = "请输入用户名", ZhTW = "請輸入使用者名稱", En = "Please enter username", Ja = "ユーザー名を入力してください", Ko = "사용자명을 입력하세요" },
            new Sys_Lang { LangKey = "login.passwordRequired", ZhCN = "请输入密码", ZhTW = "請輸入密碼", En = "Please enter password", Ja = "パスワードを入力してください", Ko = "비밀번호를 입력하세요" },
            new Sys_Lang { LangKey = "login.tenantCode", ZhCN = "租户编码", ZhTW = "租戶編碼", En = "Tenant code", Ja = "テナントコード", Ko = "테넌트 코드" },
            new Sys_Lang { LangKey = "login.specifyTenant", ZhCN = "指定租户", ZhTW = "指定租戶", En = "Specify tenant", Ja = "テナントを指定", Ko = "테넌트 지정" },
            new Sys_Lang { LangKey = "layout.logout", ZhCN = "退出登录", ZhTW = "登出", En = "Logout", Ja = "ログアウト", Ko = "로그아웃" },
            new Sys_Lang { LangKey = "table.search", ZhCN = "请输入关键词搜索", ZhTW = "請輸入關鍵詞搜尋", En = "Search by keyword", Ja = "キーワードで検索", Ko = "키워드로 검색" },
            new Sys_Lang { LangKey = "table.add", ZhCN = "新增", ZhTW = "新增", En = "Add", Ja = "追加", Ko = "추가" },
            new Sys_Lang { LangKey = "table.delete", ZhCN = "删除", ZhTW = "刪除", En = "Delete", Ja = "削除", Ko = "삭제" },
            new Sys_Lang { LangKey = "table.edit", ZhCN = "编辑", ZhTW = "編輯", En = "Edit", Ja = "編集", Ko = "편집" },
            new Sys_Lang { LangKey = "table.operation", ZhCN = "操作", ZhTW = "操作", En = "Action", Ja = "操作", Ko = "작업" },
            new Sys_Lang { LangKey = "table.confirmDelete", ZhCN = "确定删除吗？", ZhTW = "確定刪除嗎？", En = "Are you sure to delete?", Ja = "削除してもよろしいですか？", Ko = "삭제하시겠습니까?" },
            new Sys_Lang { LangKey = "table.confirmBatchDelete", ZhCN = "确定删除选中的 {count} 条数据吗？", ZhTW = "確定刪除選中的 {count} 筆資料嗎？", En = "Are you sure to delete {count} selected items?", Ja = "選択した {count} 件のデータを削除しますか？", Ko = "선택한 {count}개 항목을 삭제하시겠습니까?" },
            new Sys_Lang { LangKey = "table.tip", ZhCN = "提示", ZhTW = "提示", En = "Tip", Ja = "確認", Ko = "확인" },
            new Sys_Lang { LangKey = "table.addSuccess", ZhCN = "新增成功", ZhTW = "新增成功", En = "Added successfully", Ja = "追加しました", Ko = "추가되었습니다" },
            new Sys_Lang { LangKey = "table.editSuccess", ZhCN = "修改成功", ZhTW = "修改成功", En = "Updated successfully", Ja = "更新しました", Ko = "수정되었습니다" },
            new Sys_Lang { LangKey = "table.deleteSuccess", ZhCN = "删除成功", ZhTW = "刪除成功", En = "Deleted successfully", Ja = "削除しました", Ko = "삭제되었습니다" },
            new Sys_Lang { LangKey = "table.selectFirst", ZhCN = "请先选择要删除的数据", ZhTW = "請先選擇要刪除的資料", En = "Please select data to delete first", Ja = "削除するデータを選択してください", Ko = "삭제할 데이터를 먼저 선택하세요" },
            new Sys_Lang { LangKey = "table.cancel", ZhCN = "取消", ZhTW = "取消", En = "Cancel", Ja = "キャンセル", Ko = "취소" },
            new Sys_Lang { LangKey = "table.confirm", ZhCN = "确定", ZhTW = "確定", En = "OK", Ja = "確定", Ko = "확인" },
            new Sys_Lang { LangKey = "table.select", ZhCN = "请选择", ZhTW = "請選擇", En = "Select", Ja = "選択してください", Ko = "선택하세요" },
            new Sys_Lang { LangKey = "article.title", ZhCN = "标题", ZhTW = "標題", En = "Title", Ja = "タイトル", Ko = "제목" },
            new Sys_Lang { LangKey = "article.author", ZhCN = "作者", ZhTW = "作者", En = "Author", Ja = "著者", Ko = "작성자" },
            new Sys_Lang { LangKey = "article.content", ZhCN = "内容", ZhTW = "內容", En = "Content", Ja = "内容", Ko = "내용" },
            new Sys_Lang { LangKey = "article.isPublished", ZhCN = "是否发布", ZhTW = "是否發佈", En = "Published", Ja = "公開済み", Ko = "게시 여부" },
            new Sys_Lang { LangKey = "article.createDate", ZhCN = "创建时间", ZhTW = "建立時間", En = "Created At", Ja = "作成日時", Ko = "생성일" },
            new Sys_Lang { LangKey = "user.userName", ZhCN = "用户名", ZhTW = "使用者名稱", En = "Username", Ja = "ユーザー名", Ko = "사용자명" },
            new Sys_Lang { LangKey = "user.password", ZhCN = "密码", ZhTW = "密碼", En = "Password", Ja = "パスワード", Ko = "비밀번호" },
            new Sys_Lang { LangKey = "user.nickName", ZhCN = "昵称", ZhTW = "暱稱", En = "Nickname", Ja = "ニックネーム", Ko = "닉네임" },
            new Sys_Lang { LangKey = "user.role", ZhCN = "角色", ZhTW = "角色", En = "Role", Ja = "役割", Ko = "역할" },
            new Sys_Lang { LangKey = "user.enable", ZhCN = "启用", ZhTW = "啟用", En = "Enabled", Ja = "有効", Ko = "활성화" },
            new Sys_Lang { LangKey = "user.createDate", ZhCN = "创建时间", ZhTW = "建立時間", En = "Created At", Ja = "作成日時", Ko = "생성일" },
            new Sys_Lang { LangKey = "role.roleId", ZhCN = "角色ID", ZhTW = "角色ID", En = "Role ID", Ja = "役割ID", Ko = "역할 ID" },
            new Sys_Lang { LangKey = "role.roleName", ZhCN = "角色名称", ZhTW = "角色名稱", En = "Role Name", Ja = "役割名", Ko = "역할명" },
            new Sys_Lang { LangKey = "role.description", ZhCN = "描述", ZhTW = "描述", En = "Description", Ja = "説明", Ko = "설명" },
            new Sys_Lang { LangKey = "role.orderNo", ZhCN = "排序", ZhTW = "排序", En = "Order", Ja = "順序", Ko = "순서" },
            new Sys_Lang { LangKey = "role.enable", ZhCN = "是否启用", ZhTW = "是否啟用", En = "Enabled", Ja = "有効", Ko = "활성화" },
            new Sys_Lang { LangKey = "role.createDate", ZhCN = "创建时间", ZhTW = "建立時間", En = "Created At", Ja = "作成日時", Ko = "생성일" },
            new Sys_Lang { LangKey = "menu.title", ZhCN = "菜单管理", ZhTW = "選單管理", En = "Menu Management", Ja = "メニュー管理", Ko = "메뉴 관리" },
            new Sys_Lang { LangKey = "menu.addTop", ZhCN = "新增顶级菜单", ZhTW = "新增頂級選單", En = "Add Top Menu", Ja = "トップメニュー追加", Ko = "최상위 메뉴 추가" },
            new Sys_Lang { LangKey = "menu.addChild", ZhCN = "添加子菜单", ZhTW = "新增子選單", En = "Add Sub Menu", Ja = "サブメニュー追加", Ko = "하위 메뉴 추가" },
            new Sys_Lang { LangKey = "menu.editMenu", ZhCN = "编辑菜单", ZhTW = "編輯選單", En = "Edit Menu", Ja = "メニュー編集", Ko = "메뉴 편집" },
            new Sys_Lang { LangKey = "menu.addTopMenu", ZhCN = "新增顶级菜单", ZhTW = "新增頂級選單", En = "Add Top Menu", Ja = "トップメニュー追加", Ko = "최상위 메뉴 추가" },
            new Sys_Lang { LangKey = "menu.addSubMenu", ZhCN = "新增子菜单", ZhTW = "新增子選單", En = "Add Sub Menu", Ja = "サブメニュー追加", Ko = "하위 메뉴 추가" },
            new Sys_Lang { LangKey = "menu.menuId", ZhCN = "菜单ID", ZhTW = "選單ID", En = "Menu ID", Ja = "メニューID", Ko = "메뉴 ID" },
            new Sys_Lang { LangKey = "menu.menuName", ZhCN = "菜单名称", ZhTW = "選單名稱", En = "Menu Name", Ja = "メニュー名", Ko = "메뉴명" },
            new Sys_Lang { LangKey = "menu.routePath", ZhCN = "路由路径", ZhTW = "路由路徑", En = "Route Path", Ja = "ルートパス", Ko = "라우트 경로" },
            new Sys_Lang { LangKey = "menu.icon", ZhCN = "图标", ZhTW = "圖示", En = "Icon", Ja = "アイコン", Ko = "아이콘" },
            new Sys_Lang { LangKey = "menu.orderNo", ZhCN = "排序", ZhTW = "排序", En = "Order", Ja = "順序", Ko = "순서" },
            new Sys_Lang { LangKey = "menu.status", ZhCN = "状态", ZhTW = "狀態", En = "Status", Ja = "ステータス", Ko = "상태" },
            new Sys_Lang { LangKey = "menu.enabled", ZhCN = "启用", ZhTW = "啟用", En = "Enabled", Ja = "有効", Ko = "활성화" },
            new Sys_Lang { LangKey = "menu.disabled", ZhCN = "禁用", ZhTW = "停用", En = "Disabled", Ja = "無効", Ko = "비활성화" },
            new Sys_Lang { LangKey = "menu.operation", ZhCN = "操作", ZhTW = "操作", En = "Action", Ja = "操作", Ko = "작업" },
            new Sys_Lang { LangKey = "menu.confirmDelete", ZhCN = "确定删除该菜单吗？", ZhTW = "確定刪除該選單嗎？", En = "Are you sure to delete this menu?", Ja = "このメニューを削除しますか？", Ko = "이 메뉴를 삭제하시겠습니까?" },
            new Sys_Lang { LangKey = "menu.menuIdRequired", ZhCN = "请输入菜单ID", ZhTW = "請輸入選單ID", En = "Please enter menu ID", Ja = "メニューIDを入力してください", Ko = "메뉴 ID를 입력하세요" },
            new Sys_Lang { LangKey = "menu.menuNameRequired", ZhCN = "请输入菜单名称", ZhTW = "請輸入選單名稱", En = "Please enter menu name", Ja = "メニュー名を入力してください", Ko = "메뉴명을 입력하세요" },
            new Sys_Lang { LangKey = "menu.routePathPlaceholder", ZhCN = "如 /article", ZhTW = "如 /article", En = "e.g. /article", Ja = "例: /article", Ko = "예: /article" },
            new Sys_Lang { LangKey = "menu.iconPlaceholder", ZhCN = "如 Document, Setting", ZhTW = "如 Document, Setting", En = "e.g. Document, Setting", Ja = "例: Document, Setting", Ko = "예: Document, Setting" },
            new Sys_Lang { LangKey = "permission.title", ZhCN = "权限分配", ZhTW = "權限分配", En = "Permission Assignment", Ja = "権限設定", Ko = "권한 설정" },
            new Sys_Lang { LangKey = "permission.selectRole", ZhCN = "选择角色", ZhTW = "選擇角色", En = "Select Role", Ja = "役割を選択", Ko = "역할 선택" },
            new Sys_Lang { LangKey = "permission.menuPermission", ZhCN = "菜单权限", ZhTW = "選單權限", En = "Menu Permissions", Ja = "メニュー権限", Ko = "메뉴 권한" },
            new Sys_Lang { LangKey = "permission.save", ZhCN = "保存", ZhTW = "儲存", En = "Save", Ja = "保存", Ko = "저장" },
            new Sys_Lang { LangKey = "permission.saveSuccess", ZhCN = "权限保存成功", ZhTW = "權限儲存成功", En = "Permissions saved successfully", Ja = "権限を保存しました", Ko = "권한이 저장되었습니다" },
            new Sys_Lang { LangKey = "common.yes", ZhCN = "是", ZhTW = "是", En = "Yes", Ja = "はい", Ko = "예" },
            new Sys_Lang { LangKey = "common.no", ZhCN = "否", ZhTW = "否", En = "No", Ja = "いいえ", Ko = "아니오" },
            new Sys_Lang { LangKey = "lang.title", ZhCN = "多语言管理", ZhTW = "多語言管理", En = "Language Management", Ja = "多言語管理", Ko = "다국어 관리" },
            new Sys_Lang { LangKey = "lang.langKey", ZhCN = "词条Key", ZhTW = "詞條Key", En = "Lang Key", Ja = "キー", Ko = "키" },
            new Sys_Lang { LangKey = "lang.zhCN", ZhCN = "简体中文", ZhTW = "簡體中文", En = "Chinese (Simplified)", Ja = "簡体中国語", Ko = "중국어(간체)" },
            new Sys_Lang { LangKey = "lang.zhTW", ZhCN = "繁体中文", ZhTW = "繁體中文", En = "Chinese (Traditional)", Ja = "繁体中国語", Ko = "중국어(번체)" },
            new Sys_Lang { LangKey = "lang.en", ZhCN = "英语", ZhTW = "英語", En = "English", Ja = "英語", Ko = "영어" },
            new Sys_Lang { LangKey = "lang.ja", ZhCN = "日语", ZhTW = "日語", En = "Japanese", Ja = "日本語", Ko = "일본어" },
            new Sys_Lang { LangKey = "lang.ko", ZhCN = "韩语", ZhTW = "韓語", En = "Korean", Ja = "韓国語", Ko = "한국어" },
            // 导航菜单翻译 nav.{menuId}
            new Sys_Lang { LangKey = "nav.100", ZhCN = "系统管理", ZhTW = "系統管理", En = "System", Ja = "システム管理", Ko = "시스템 관리" },
            new Sys_Lang { LangKey = "nav.101", ZhCN = "角色管理", ZhTW = "角色管理", En = "Roles", Ja = "役割管理", Ko = "역할 관리" },
            new Sys_Lang { LangKey = "nav.102", ZhCN = "菜单管理", ZhTW = "選單管理", En = "Menus", Ja = "メニュー管理", Ko = "메뉴 관리" },
            new Sys_Lang { LangKey = "nav.103", ZhCN = "权限分配", ZhTW = "權限分配", En = "Permissions", Ja = "権限設定", Ko = "권한 설정" },
            new Sys_Lang { LangKey = "nav.104", ZhCN = "用户管理", ZhTW = "使用者管理", En = "Users", Ja = "ユーザー管理", Ko = "사용자 관리" },
            new Sys_Lang { LangKey = "nav.105", ZhCN = "多语言管理", ZhTW = "多語言管理", En = "Languages", Ja = "多言語管理", Ko = "다국어 관리" },
            // 販売管理 (PA010〜PA150)
            new Sys_Lang { LangKey = "nav.200", ZhCN = "销售管理(ERP)",      ZhTW = "銷售管理(ERP)",      En = "Sales (ERP)",            Ja = "販売管理(ERP)",           Ko = "판매 관리(ERP)" },
            new Sys_Lang { LangKey = "nav.201", ZhCN = "报价计算单 照会",    ZhTW = "報價計算單 照會",    En = "Estimate Calc Inquiry",  Ja = "見積計算書 照会",         Ko = "견적계산서 조회" },
            new Sys_Lang { LangKey = "nav.202", ZhCN = "报价计算单 登记",    ZhTW = "報價計算單 登記",    En = "Estimate Calc Entry",    Ja = "見積計算書 登録",         Ko = "견적계산서 등록" },
            new Sys_Lang { LangKey = "nav.203", ZhCN = "正式报价单 一览",    ZhTW = "正式報價單 一覽",    En = "Quotation List",         Ja = "御見積書 一覧",           Ko = "견적서 목록" },
            new Sys_Lang { LangKey = "nav.204", ZhCN = "正式报价单 登记",    ZhTW = "正式報價單 登記",    En = "Quotation Entry",        Ja = "御見積書 登録",           Ko = "견적서 등록" },
            new Sys_Lang { LangKey = "nav.205", ZhCN = "产品主数据 一览",    ZhTW = "產品主資料 一覽",    En = "Product Master List",    Ja = "製品マスタ 一覧",         Ko = "제품 마스터 목록" },
            new Sys_Lang { LangKey = "nav.206", ZhCN = "产品主数据 登记",    ZhTW = "產品主資料 登記",    En = "Product Master Entry",   Ja = "製品マスタ 登録",         Ko = "제품 마스터 등록" },
            new Sys_Lang { LangKey = "nav.207", ZhCN = "订单一览查询",       ZhTW = "訂單一覽查詢",       En = "Order Inquiry",          Ja = "受注一覧照会",            Ko = "수주 일람 조회" },
            new Sys_Lang { LangKey = "nav.208", ZhCN = "订单录入",           ZhTW = "訂單錄入",           En = "Order Entry",            Ja = "受注入力",                Ko = "수주 입력" },
            new Sys_Lang { LangKey = "nav.209", ZhCN = "单价订正",           ZhTW = "單價訂正",           En = "Price Correction",       Ja = "単価訂正",                Ko = "단가 수정" },
            new Sys_Lang { LangKey = "nav.210", ZhCN = "FSC 检查清单",       ZhTW = "FSC 檢查清單",       En = "FSC Checklist",          Ja = "FSC チェックシート",      Ko = "FSC 체크시트" },
            new Sys_Lang { LangKey = "nav.211", ZhCN = "交易先主数据 一览",  ZhTW = "交易夥伴主資料 一覽", En = "Business Partner List",  Ja = "取引先マスタ 一覧",       Ko = "거래처 마스터 목록" },
            new Sys_Lang { LangKey = "nav.212", ZhCN = "交易先主数据 登记",  ZhTW = "交易夥伴主資料 登記", En = "Business Partner Entry", Ja = "取引先マスタ 登録",       Ko = "거래처 마스터 등록" },
            new Sys_Lang { LangKey = "nav.213", ZhCN = "纸板单价主数据",     ZhTW = "紙板單價主資料",     En = "Sheet Unit Price",       Ja = "シート単価マスタ",        Ko = "시트 단가 마스터" },
            new Sys_Lang { LangKey = "nav.214", ZhCN = "版型/木型 一览",     ZhTW = "版型/木型 一覽",     En = "Plate/Mold List",        Ja = "版型/木型 一覧",          Ko = "판형/목형 목록" },
            new Sys_Lang { LangKey = "nav.215", ZhCN = "版型/木型 登记",     ZhTW = "版型/木型 登記",     En = "Plate/Mold Entry",       Ja = "版型/木型 登録",          Ko = "판형/목형 등록" },
            new Sys_Lang { LangKey = "dashboard.title", ZhCN = "仪表盘", ZhTW = "儀表盤", En = "Dashboard", Ja = "ダッシュボード", Ko = "대시보드" },
            new Sys_Lang { LangKey = "dashboard.todayOps", ZhCN = "今日操作", ZhTW = "今日操作", En = "Today Ops", Ja = "本日の操作", Ko = "오늘 작업" },
            new Sys_Lang { LangKey = "dashboard.weekOps", ZhCN = "本周操作", ZhTW = "本週操作", En = "Week Ops", Ja = "今週の操作", Ko = "이번주 작업" },
            new Sys_Lang { LangKey = "dashboard.totalOps", ZhCN = "总操作数", ZhTW = "總操作數", En = "Total Ops", Ja = "総操作数", Ko = "총 작업수" },
            new Sys_Lang { LangKey = "dashboard.totalUsers", ZhCN = "用户数", ZhTW = "使用者數", En = "Users", Ja = "ユーザー数", Ko = "사용자수" },
            new Sys_Lang { LangKey = "dashboard.topControllers", ZhCN = "操作排行", ZhTW = "操作排行", En = "Top Controllers", Ja = "操作ランキング", Ko = "작업 순위" },
            new Sys_Lang { LangKey = "dashboard.trend", ZhCN = "7日趋势", ZhTW = "7日趨勢", En = "7-Day Trend", Ja = "7日間推移", Ko = "7일 추이" },
            new Sys_Lang { LangKey = "dashboard.methodDist", ZhCN = "方法分布", ZhTW = "方法分佈", En = "Method Distribution", Ja = "メソッド分布", Ko = "메서드 분포" },
            new Sys_Lang { LangKey = "dashboard.noData", ZhCN = "暂无数据", ZhTW = "暫無資料", En = "No data", Ja = "データなし", Ko = "데이터 없음" },
            new Sys_Lang { LangKey = "dashboard.count", ZhCN = "次数", ZhTW = "次數", En = "Count", Ja = "回数", Ko = "횟수" }
        );
        db.SaveChanges();
    }

    // ERP/MES 画面ラベルの多言語シード（日文原文＝キー）。既存キーはスキップして冪等にアップサート。
    {
        // ログイン画面など、追加の UI 文言（ドット区切りキー、5 言語）
        var extraUi = new[]
        {
            new Sys_Lang { LangKey = "login.subtitle", ZhCN = "输入账号信息后进入系统工作台。", ZhTW = "輸入帳號資訊後進入系統工作台。", En = "Enter your credentials to access the workspace.", Ja = "アカウント情報を入力してワークスペースへ進みます。", Ko = "계정 정보를 입력하여 워크스페이스로 들어갑니다." },
            new Sys_Lang { LangKey = "login.welcomeBack", ZhCN = "欢迎回来", ZhTW = "歡迎回來", En = "Welcome Back", Ja = "おかえりなさい", Ko = "다시 오신 것을 환영합니다" },
            new Sys_Lang { LangKey = "login.entering", ZhCN = "正在进入工作台…", ZhTW = "正在進入工作台…", En = "Entering Workspace...", Ja = "ワークスペースへ移動中…", Ko = "워크스페이스로 이동 중…" },
            new Sys_Lang { LangKey = "login.language", ZhCN = "语言", ZhTW = "語言", En = "Language", Ja = "言語", Ko = "언어" },
            new Sys_Lang { LangKey = "login.selectLanguage", ZhCN = "选择语言", ZhTW = "選擇語言", En = "Select language", Ja = "言語を選択", Ko = "언어 선택" },
            // i18n 优化 P1：后端错误码（DbStringLocalizer / BizException 用，无前缀的纯码）
            new Sys_Lang { LangKey = "E10022", ZhCN = "必填项未输入", ZhTW = "必填項未輸入", En = "Required field is empty", Ja = "必須項目に値が指定されていません", Ko = "필수 항목이 입력되지 않았습니다" },
            new Sys_Lang { LangKey = "lang.keyExists", ZhCN = "词条 Key 已存在", ZhTW = "詞條 Key 已存在", En = "Language key already exists", Ja = "ラベルキーは既に存在します", Ko = "라벨 키가 이미 존재합니다" },
            // i18n 优化 P2：CI 缺 key 校验抓出的真实缺失 key（补齐 5 语）
            new Sys_Lang { LangKey = "table.selectAll", ZhCN = "全选", ZhTW = "全選", En = "Select All", Ja = "全選択", Ko = "전체 선택" },
            new Sys_Lang { LangKey = "table.noData", ZhCN = "暂无数据", ZhTW = "暫無資料", En = "No Data", Ja = "データがありません", Ko = "데이터 없음" },
            new Sys_Lang { LangKey = "table.batchSelect", ZhCN = "批量选择", ZhTW = "批量選擇", En = "Batch Select", Ja = "一括選択", Ko = "일괄 선택" },
            new Sys_Lang { LangKey = "wms.common.close", ZhCN = "关闭", ZhTW = "關閉", En = "Close", Ja = "閉じる", Ko = "닫기" },
            new Sys_Lang { LangKey = "通貨", ZhCN = "货币", ZhTW = "貨幣", En = "Currency", Ja = "通貨", Ko = "통화" },
            // i18n 优化 P4：LangView 发布模式管理条
            new Sys_Lang { LangKey = "lang.currentVersion", ZhCN = "当前发布版本", ZhTW = "目前發佈版本", En = "Current Version", Ja = "現在の公開版", Ko = "현재 게시 버전" },
            new Sys_Lang { LangKey = "lang.notPublished", ZhCN = "未发布", ZhTW = "未發佈", En = "Not Published", Ja = "未公開", Ko = "미게시" },
            new Sys_Lang { LangKey = "lang.publish", ZhCN = "发布", ZhTW = "發佈", En = "Publish", Ja = "公開", Ko = "게시" },
            new Sys_Lang { LangKey = "lang.publishSuccess", ZhCN = "发布成功", ZhTW = "發佈成功", En = "Published", Ja = "公開しました", Ko = "게시되었습니다" },
            new Sys_Lang { LangKey = "lang.publishFailed", ZhCN = "发布失败", ZhTW = "發佈失敗", En = "Publish failed", Ja = "公開に失敗しました", Ko = "게시 실패" },
            // i18n 优化 P5：审校工作流
            new Sys_Lang { LangKey = "lang.status", ZhCN = "状态", ZhTW = "狀態", En = "Status", Ja = "状態", Ko = "상태" },
            new Sys_Lang { LangKey = "lang.reviewDrafts", ZhCN = "审校草稿", ZhTW = "審校草稿", En = "Review Drafts", Ja = "下書きを審査", Ko = "초안 검수" },
            new Sys_Lang { LangKey = "lang.reviewDone", ZhCN = "已审校 {n} 条", ZhTW = "已審校 {n} 筆", En = "Reviewed {n} entries", Ja = "{n} 件を審査済みにしました", Ko = "{n}건 검수 완료" },
            new Sys_Lang { LangKey = "lang.reviewFailed", ZhCN = "审校失败", ZhTW = "審校失敗", En = "Review failed", Ja = "審査に失敗しました", Ko = "검수 실패" },
        };

        var existingKeys = db.Sys_Langs.Select(l => l.LangKey).ToHashSet();
        var toAdd = CP6.WebApi.Seed.I18nLabelSeed.Items
            .Concat(extraUi)
            .Concat(CP6.WebApi.Seed.I18nErpScreenSeed.Items)   // 遗留① ERP 旧画面词条
            .Concat(CP6.WebApi.Seed.I18nMesScreenSeed.Items)   // 遗留① MES 画面词条
            .Concat(CP6.WebApi.Seed.I18nErpScreen2Seed.Items)  // 遗留① ERP 画面词条(第2批)
            .Concat(CP6.WebApi.Seed.I18nMiscScreenSeed.Items)  // 遗留① 组件/WMS/MES步骤 杂项词条
            .Concat(CP6.WebApi.Seed.I18nCnScreenSeed.Items)    // 遗留⑦ PMS/wf/Pub 中文画面词条
            .Concat(CP6.WebApi.Seed.I18nBackendMsgSeed.Items)  // 后端控制器 return 型响应文案
            .Concat(CP6.WebApi.Seed.I18nFinScreenSeed.Items)   // 财务 GL 内核 4 视图 + nav.6xx + E-FIN-* 错误码
            .Concat(CP6.WebApi.Seed.I18nA3ScreenSeed.Items)    // A3 固定资产 4 视图 nav.615-618 + 枚举 + 字段 + FA001-012
            .Concat(CP6.WebApi.Seed.I18nPurScreenSeed.Items)   // 采购 MVP 4 视图 + nav.70x + E-PUR-* 错误码
            .Concat(CP6.WebApi.Seed.I18nPlanScreenSeed.Items)  // 计划中台 MRP 看板 + 主数据 + nav.73x + E-PLAN-* 错误码
            .Concat(CP6.WebApi.Seed.I18nA2ScreenSeed.Items)    // A2 工艺路线 工作中心+工序费率 视图 + nav.31x + E-A2-* 错误码
            .Concat(CP6.WebApi.Seed.I18nBankReconScreenSeed.Items)   // A4 银行对账 + nav.614 + E-A4-*/W-A4-*
            .Concat(CP6.WebApi.Seed.I18nA5BudgetScreenSeed.Items)   // A5 预算管理 + nav.621-623 + E-A5-*
            .Concat(CP6.WebApi.Seed.I18nWfDesignerSeed.Items)  // OA 阶段4 自研设计器（表单/流程）画面词条
            .Concat(CP6.WebApi.Seed.I18nSecScreenSeed.Items)   // S 类认证加固 E-SEC-001~010 + 事件枚举 + 改密/安全日志页
            .Concat(CP6.WebApi.Seed.I18nSec2faScreenSeed.Items)   // S 类 #2 2FA E-SEC-011~019(含012非法策略) + 事件 9~14 + sec.2fa.* 画面词条
            .Concat(CP6.WebApi.Seed.I18nSecSsoScreenSeed.Items)   // S 类 #3 SSO E-SEC-020~029 + 事件 15~18 + 登录/落地/配置页 + nav.116
            .Concat(CP6.WebApi.Seed.I18nSecAuditScreenSeed.Items) // S 类 #4 字段审计 sec.audit.* 画面词条（只读模块，无错误码）
            .Concat(CP6.WebApi.Seed.I18nTenantComplianceSeed.Items) // S 类 #5 多租户合规 E-SEC-031~038 + 事件 19~30 + platform.* 画面词条（带外平台区）
            .Concat(CP6.WebApi.Seed.I18nOaInboxScreenSeed.Items)   // OA Phase B 电子表单信箱 oa.*/E-WF-001~008/nav.733/734/740
            .Concat(CP6.WebApi.Seed.I18nOaAdvancedScreenSeed.Items) // OA Phase C 填單/查詢/設定/轉交 oa.catalog.*/oa.initiate.*/oa.settings.*/oa.transfer.*/nav.735/736/737
            .Concat(CP6.WebApi.Seed.I18nOaDesignerScreenSeed.Items) // OA Phase C′ 流程设计器 oa.designer.*/nav.738
            .Concat(CP6.WebApi.Seed.I18nOaNotifyScreenSeed.Items)  // OA Phase D-1 通知中心 oa.notify.*/oa.notify.settings.*
            .Concat(CP6.WebApi.Seed.I18nOaSerialSignScreenSeed.Items)  // WFS 串簽 退回选择器 oa.detail.sendback.* + oa.sendback.* + oa.timeline.sentBack + 设计器档位 oa.designer.stage.* + E-WF-011/012/013
            .Concat(CP6.WebApi.Seed.I18nOaApproverScreenSeed.Items)  // 审批人解析高级策略 oa.designer.strategy.*/oa.approverMap.*/nav.739/E-WF-014/015
            .Concat(CP6.WebApi.Seed.I18nOaServiceTaskScreenSeed.Items)  // WFS 服务任务 oa.designer.svc.* + oa.designer.errServiceConfig + E-WF-016/017/018
            .Concat(CP6.WebApi.Seed.I18nOaKernelHardeningScreenSeed.Items)  // 内核 hardening oa.designer.gw.* + errInclusive*/errBranchReject + E-WF-019/020/021
            .Concat(CP6.WebApi.Seed.I18nOaFlowTriggerScreenSeed.Items)  // WFS 波③ 事件触发 oa.flowtrigger.* + oa.flowadmin.tab.flows + E-WF-022/023/024
            .Concat(CP6.WebApi.Seed.I18nSpaceScreenSeed.Items)   // Space 波4 E-SPACE-*/W-SPACE-* 错误码
            .Concat(CP6.WebApi.Seed.I18nSpaceAiAdminSeed.Items) // Space E13-S16 AI 策略与用量管理
            .Concat(CP6.WebApi.Seed.I18nSpacePlanningScenarioSeed.Items) // Space E12-S01 生产隔离规划分支
            .Concat(CP6.WebApi.Seed.I18nSpacePlanningDatasetSeed.Items) // Space E12-S02 脱敏历史任务与回放时钟
            .Concat(CP6.WebApi.Seed.I18nSpacePlanningSimulationSeed.Items) // Space E12-S03 距离/拥堵/容量/吞吐/成本仿真
            .Concat(CP6.WebApi.Seed.I18nSpacePlanningComparisonSeed.Items) // Space E12-S04 多场景比较与决策记录
            .Concat(CP6.WebApi.Seed.I18nSpaceOperationsDiagnosticsSeed.Items) // Space E11-S01 运营诊断
            .Concat(CP6.WebApi.Seed.I18nSpacePutawayRecommendationSeed.Items) // Space E11-S02 上架推荐
            .Concat(CP6.WebApi.Seed.I18nSpaceDispatchRecommendationSeed.Items) // Space E11-S03 人员/任务调度建议
            .Concat(CP6.WebApi.Seed.I18nOaInboxUxScreenSeed.Items)  // WFS 波④ 信箱体验：通知矩阵/批量改派/rowMode/移动端 oa.notify.matrix.*/oa.notify.type.*/oa.bt.*/oa.inbox.rowMode.*/oa.inbox.mobileFilter/oa.pref.errBadJson
            .Concat(CP6.WebApi.Seed.I18nOaEngineInfraScreenSeed.Items)  // WFS 波⑤ 引擎基建：年历 oa.workcal.*+nav.743 / 连接器 oa.connector.* / 设计器新键 oa.designer.svc.httpMethod|timeoutSec|delayMode.workdays·timeout.errorEdge·err* / E-WF-027/028
            .Concat(CP6.WebApi.Seed.I18nOaSubFlowScreenSeed.Items)  // WFS 波⑥ 子流程 oa.designer.subflow.* + oa.designer.errSubFlowConfig + oa.detail.parentFlow/subFlows + E-WF-025/026
            .Where(i => !existingKeys.Contains(i.LangKey))
            .GroupBy(i => i.LangKey).Select(g => g.First())     // 跨/内部 seed 去重，防 UX_Sys_Lang_Tenant_Key 唯一键冲突
            .ToList();
        if (toAdd.Count > 0)
        {
            SeedLangs(toAdd.ToArray());
            db.SaveChanges();
        }

        // vue-i18n の特殊文字（@ | { }）はメッセージ編集でコンパイル失敗→画面/タブが空白になる。
        // 該当キーは転義済みシード値へ強制同期して歴史的な未転義データを修正（対象は極少数）。
        var specialChars = new[] { '@', '|', '{', '}' };
        foreach (var it in CP6.WebApi.Seed.I18nLabelSeed.Items)
        {
            if (it.LangKey.IndexOfAny(specialChars) < 0) continue;
            var row = db.Sys_Langs.FirstOrDefault(l => l.LangKey == it.LangKey);
            if (row != null)
            {
                row.ZhCN = it.ZhCN; row.ZhTW = it.ZhTW; row.En = it.En; row.Ja = it.Ja; row.Ko = it.Ko;
            }
        }
        db.SaveChanges();

        // 新增/修正词条后清除 Redis 语言缓存（lang:*），否则旧缓存（TTL 1h）会让新词条迟迟不显示。
        try
        {
            var cache = scope.ServiceProvider.GetRequiredService<CacheService>();
            foreach (var code in CP6.WebApi.Localization.LangColumn.Codes)
            {
                cache.RemoveAsync(CacheService.LangKeyPrefix + code).GetAwaiter().GetResult();
                cache.RemoveAsync($"{CacheService.LangKeyPrefix}ns:_core:{code}").GetAwaiter().GetResult();
                foreach (var ns in CP6.WebApi.Localization.LangColumn.LazyNamespaces)
                    cache.RemoveAsync($"{CacheService.LangKeyPrefix}ns:{ns}:{code}").GetAwaiter().GetResult();
            }
        }
        catch { /* 缓存清理失败不应阻断启动 */ }
    }

    // 补充：已有数据库追加导航菜单词条
    if (!db.Sys_Langs.Any(l => l.LangKey == "nav.100"))
    {
        SeedLangs(
            new Sys_Lang { LangKey = "nav.100", ZhCN = "系统管理", ZhTW = "系統管理", En = "System", Ja = "システム管理", Ko = "시스템 관리" },
            new Sys_Lang { LangKey = "nav.101", ZhCN = "角色管理", ZhTW = "角色管理", En = "Roles", Ja = "役割管理", Ko = "역할 관리" },
            new Sys_Lang { LangKey = "nav.102", ZhCN = "菜单管理", ZhTW = "選單管理", En = "Menus", Ja = "メニュー管理", Ko = "메뉴 관리" },
            new Sys_Lang { LangKey = "nav.103", ZhCN = "权限分配", ZhTW = "權限分配", En = "Permissions", Ja = "権限設定", Ko = "권한 설정" },
            new Sys_Lang { LangKey = "nav.104", ZhCN = "用户管理", ZhTW = "使用者管理", En = "Users", Ja = "ユーザー管理", Ko = "사용자 관리" },
            new Sys_Lang { LangKey = "nav.105", ZhCN = "多语言管理", ZhTW = "多語言管理", En = "Languages", Ja = "多言語管理", Ko = "다국어 관리" },
            new Sys_Lang { LangKey = "nav.106", ZhCN = "数据字典", ZhTW = "資料字典", En = "Dictionary", Ja = "データ辞書", Ko = "데이터 사전" },
            // 字典管理页面词条
            new Sys_Lang { LangKey = "dict.typeCode", ZhCN = "类型编码", ZhTW = "類型編碼", En = "Type Code", Ja = "タイプコード", Ko = "유형 코드" },
            new Sys_Lang { LangKey = "dict.typeName", ZhCN = "类型名称", ZhTW = "類型名稱", En = "Type Name", Ja = "タイプ名", Ko = "유형명" },
            new Sys_Lang { LangKey = "dict.value", ZhCN = "字典值", ZhTW = "字典值", En = "Value", Ja = "値", Ko = "값" },
            new Sys_Lang { LangKey = "dict.label", ZhCN = "显示文本", ZhTW = "顯示文字", En = "Label", Ja = "ラベル", Ko = "라벨" },
            new Sys_Lang { LangKey = "dict.orderNo", ZhCN = "排序", ZhTW = "排序", En = "Order", Ja = "順序", Ko = "순서" },
            new Sys_Lang { LangKey = "dict.enable", ZhCN = "启用", ZhTW = "啟用", En = "Enabled", Ja = "有効", Ko = "활성화" },
            new Sys_Lang { LangKey = "dict.backToTypes", ZhCN = "返回类型列表", ZhTW = "返回類型列表", En = "Back to types", Ja = "タイプ一覧に戻る", Ko = "유형 목록으로" },
            new Sys_Lang { LangKey = "dict.manageData", ZhCN = "管理字典项", ZhTW = "管理字典項", En = "Manage Items", Ja = "項目管理", Ko = "항목 관리" },
            // 操作日志词条
            new Sys_Lang { LangKey = "nav.107", ZhCN = "操作日志", ZhTW = "操作日誌", En = "Operation Log", Ja = "操作ログ", Ko = "작업 로그" },
            new Sys_Lang { LangKey = "operlog.user", ZhCN = "操作人", ZhTW = "操作人", En = "User", Ja = "操作者", Ko = "사용자" },
            new Sys_Lang { LangKey = "operlog.method", ZhCN = "方法", ZhTW = "方法", En = "Method", Ja = "メソッド", Ko = "메서드" },
            new Sys_Lang { LangKey = "operlog.url", ZhCN = "请求路径", ZhTW = "請求路徑", En = "URL", Ja = "URL", Ko = "URL" },
            new Sys_Lang { LangKey = "operlog.controller", ZhCN = "控制器", ZhTW = "控制器", En = "Controller", Ja = "コントローラー", Ko = "컨트롤러" },
            new Sys_Lang { LangKey = "operlog.status", ZhCN = "状态码", ZhTW = "狀態碼", En = "Status", Ja = "ステータス", Ko = "상태" },
            new Sys_Lang { LangKey = "operlog.elapsed", ZhCN = "耗时", ZhTW = "耗時", En = "Elapsed", Ja = "所要時間", Ko = "소요시간" },
            new Sys_Lang { LangKey = "operlog.time", ZhCN = "操作时间", ZhTW = "操作時間", En = "Time", Ja = "操作時間", Ko = "시간" },
            new Sys_Lang { LangKey = "operlog.detail", ZhCN = "详情", ZhTW = "詳情", En = "Detail", Ja = "詳細", Ko = "상세" },
            new Sys_Lang { LangKey = "operlog.requestBody", ZhCN = "请求参数", ZhTW = "請求參數", En = "Request Body", Ja = "リクエスト", Ko = "요청 본문" }
        );
        db.SaveChanges();
    }

    // 販売管理 i18n 扩展 Phase 3（PA010/030/100/130/140/150 等）— sentinel: sales.fsc.format
    if (!db.Sys_Langs.Any(l => l.LangKey == "sales.fsc.format"))
    {
        SeedLangs(
            // 见积计算书 / 御见积书 ────
            new Sys_Lang { LangKey = "sales.qtn.calcInquiry",   ZhCN = "见积计算书 照会", ZhTW = "見積計算書 照會",  En = "Estimate Calc Inquiry",Ja = "見積計算書 照会", Ko = "견적계산서 조회" },
            new Sys_Lang { LangKey = "sales.qtn.calcEntry",     ZhCN = "见积计算书 登录", ZhTW = "見積計算書 登錄",  En = "Estimate Calc Entry", Ja = "見積計算書 登録",  Ko = "견적계산서 등록" },
            new Sys_Lang { LangKey = "sales.qtn.qtnList",       ZhCN = "御见积书 一览",  ZhTW = "御見積書 一覽",   En = "Quotation List",      Ja = "御見積書 一覧",   Ko = "견적서 목록" },
            new Sys_Lang { LangKey = "sales.qtn.qtnEntry",      ZhCN = "御见积书 登录",  ZhTW = "御見積書 登錄",   En = "Quotation Entry",     Ja = "御見積書 登録",   Ko = "견적서 등록" },
            new Sys_Lang { LangKey = "sales.qtn.qtnDate",       ZhCN = "见积日",         ZhTW = "見積日",          En = "Quotation Date",      Ja = "見積日",          Ko = "견적일" },
            new Sys_Lang { LangKey = "sales.qtn.issueDate",     ZhCN = "发行日",         ZhTW = "發行日",          En = "Issue Date",          Ja = "発行日",          Ko = "발행일" },
            new Sys_Lang { LangKey = "sales.qtn.relatedCalcs",  ZhCN = "关联见积计算书", ZhTW = "關聯見積計算書",  En = "Related Calcs",       Ja = "関連見積書",      Ko = "관련 계산서" },
            new Sys_Lang { LangKey = "sales.qtn.headerCase",    ZhCN = "抬头/案件",     ZhTW = "抬頭/案件",       En = "Header / Case",       Ja = "ヘッダー/案件",   Ko = "머리글/사안" },
            new Sys_Lang { LangKey = "sales.qtn.printDetail",   ZhCN = "打印明细",      ZhTW = "列印明細",        En = "Print Detail",        Ja = "印字明細",        Ko = "인쇄 명세" },
            new Sys_Lang { LangKey = "sales.qtn.calcAdd",       ZhCN = "添加计算书",    ZhTW = "新增計算書",      En = "Add Calc",            Ja = "計算書追加",      Ko = "계산서 추가" },

            // FSC ────
            new Sys_Lang { LangKey = "sales.fsc.title",         ZhCN = "FSC 检查清单",   ZhTW = "FSC 檢查清單",   En = "FSC Checklist",       Ja = "FSC チェックシート", Ko = "FSC 체크시트" },
            new Sys_Lang { LangKey = "sales.fsc.format",        ZhCN = "输出格式",       ZhTW = "輸出格式",       En = "Output Format",       Ja = "出力フォーマット", Ko = "출력 형식" },
            new Sys_Lang { LangKey = "sales.fsc.unissued",      ZhCN = "未发行",         ZhTW = "未發行",         En = "Unissued",            Ja = "未発行",          Ko = "미발행" },
            new Sys_Lang { LangKey = "sales.fsc.issued",        ZhCN = "已发行",         ZhTW = "已發行",         En = "Issued",              Ja = "発行済",          Ko = "발행 완료" },
            new Sys_Lang { LangKey = "sales.fsc.mgmtNo",        ZhCN = "FSC 管理 NO",   ZhTW = "FSC 管理 NO",   En = "FSC Management NO",   Ja = "FSC 管理 NO",     Ko = "FSC 관리 NO" },
            new Sys_Lang { LangKey = "sales.fsc.case",          ZhCN = "案件 NO",       ZhTW = "案件 NO",       En = "Case NO",             Ja = "案件 No",         Ko = "사안 NO" },
            new Sys_Lang { LangKey = "sales.fsc.itemName1",     ZhCN = "客户品名 1",    ZhTW = "客戶品名 1",    En = "Customer Item 1",     Ja = "顧客品名 1",      Ko = "고객 품명 1" },
            new Sys_Lang { LangKey = "sales.fsc.itemName2",     ZhCN = "客户品名 2",    ZhTW = "客戶品名 2",    En = "Customer Item 2",     Ja = "顧客品名 2",      Ko = "고객 품명 2" },
            new Sys_Lang { LangKey = "sales.fsc.totalAmount",   ZhCN = "合计金额",      ZhTW = "合計金額",      En = "Total Amount",        Ja = "合計金額",        Ko = "합계 금액" },
            new Sys_Lang { LangKey = "sales.fsc.estimateQty",   ZhCN = "见积数",        ZhTW = "見積數",        En = "Estimate Qty",        Ja = "見積数",          Ko = "견적 수량" },
            new Sys_Lang { LangKey = "sales.fsc.confirmed",     ZhCN = "已确认",        ZhTW = "已確認",        En = "Confirmed",           Ja = "確定",            Ko = "확정됨" },
            new Sys_Lang { LangKey = "sales.fsc.notConfirmed",  ZhCN = "未确认",        ZhTW = "未確認",        En = "Not Confirmed",       Ja = "未",              Ko = "미확정" },

            // シート単価 ────
            new Sys_Lang { LangKey = "sales.sup.title",         ZhCN = "纸板单价主数据", ZhTW = "紙板單價主資料",En = "Sheet Unit Price",    Ja = "シート単価マスタ", Ko = "시트 단가 마스터" },
            new Sys_Lang { LangKey = "sales.sup.baseDate",      ZhCN = "基准日",         ZhTW = "基準日",        En = "Base Date",           Ja = "基準日",          Ko = "기준일" },
            new Sys_Lang { LangKey = "sales.sup.importDiv",     ZhCN = "导入区分",       ZhTW = "匯入區分",      En = "Import Div",          Ja = "取込区分",        Ko = "가져오기 구분" },
            new Sys_Lang { LangKey = "sales.sup.divStandard",   ZhCN = "纸板单价",       ZhTW = "紙板單價",      En = "Sheet Unit Price",    Ja = "シート単価",      Ko = "시트 단가" },
            new Sys_Lang { LangKey = "sales.sup.divEstimate",   ZhCN = "纸板单价(见积用)",ZhTW = "紙板單價(見積用)",En = "Sheet Unit Price (Est.)",Ja = "シート単価(見積用)",Ko = "시트 단가(견적용)" },
            new Sys_Lang { LangKey = "sales.sup.opType",        ZhCN = "操作类型",       ZhTW = "操作類型",      En = "Operation",           Ja = "操作種別",        Ko = "작업 종류" },
            new Sys_Lang { LangKey = "sales.sup.import",        ZhCN = "导入",           ZhTW = "匯入",          En = "Import",              Ja = "登録",            Ko = "가져오기" },
            new Sys_Lang { LangKey = "sales.sup.refer",         ZhCN = "查看",           ZhTW = "檢視",          En = "Refer",               Ja = "参照",            Ko = "조회" },
            new Sys_Lang { LangKey = "sales.sup.filePath",      ZhCN = "文件路径",       ZhTW = "檔案路徑",      En = "File Path",           Ja = "ファイルパス",    Ko = "파일 경로" },
            new Sys_Lang { LangKey = "sales.sup.selectExcel",   ZhCN = "选择 Excel",    ZhTW = "選擇 Excel",   En = "Select Excel",        Ja = "Excel 選択",      Ko = "Excel 선택" },
            new Sys_Lang { LangKey = "sales.sup.flute",         ZhCN = "段",             ZhTW = "段",            En = "Flute",               Ja = "段",              Ko = "단" },
            new Sys_Lang { LangKey = "sales.sup.front",         ZhCN = "表",             ZhTW = "表",            En = "Front",               Ja = "表",              Ko = "표" },
            new Sys_Lang { LangKey = "sales.sup.middle",        ZhCN = "中",             ZhTW = "中",            En = "Middle",              Ja = "中",              Ko = "중" },
            new Sys_Lang { LangKey = "sales.sup.back",          ZhCN = "裏",             ZhTW = "裏",            En = "Back",                Ja = "裏",              Ko = "이" },
            new Sys_Lang { LangKey = "sales.sup.paper",         ZhCN = "原纸",           ZhTW = "原紙",          En = "Paper",               Ja = "原紙",            Ko = "원지" },
            new Sys_Lang { LangKey = "sales.sup.print",         ZhCN = "印刷",           ZhTW = "印刷",          En = "Print",               Ja = "印刷",            Ko = "인쇄" },
            new Sys_Lang { LangKey = "sales.sup.emboss",        ZhCN = "压花",           ZhTW = "壓花",          En = "Emboss",              Ja = "エンボス",        Ko = "엠보싱" },
            new Sys_Lang { LangKey = "sales.sup.revisionDate",  ZhCN = "改定日",         ZhTW = "改定日",        En = "Revision Date",       Ja = "改定日",          Ko = "개정일" },
            new Sys_Lang { LangKey = "sales.sup.allSelect",     ZhCN = "全选/全否",      ZhTW = "全選/全否",     En = "Select / Clear All",  Ja = "全選択/全解除",   Ko = "전체 선택/해제" },

            // 版型 / 木型 ────
            new Sys_Lang { LangKey = "sales.pm.title",          ZhCN = "版型/木型",     ZhTW = "版型/木型",     En = "Plate / Mold",        Ja = "版型/木型",       Ko = "판형/목형" },
            new Sys_Lang { LangKey = "sales.pm.list",           ZhCN = "版型/木型 一览", ZhTW = "版型/木型 一覽",En = "Plate/Mold List",     Ja = "版型/木型 一覧",  Ko = "판형/목형 목록" },
            new Sys_Lang { LangKey = "sales.pm.entry",          ZhCN = "版型/木型 登录", ZhTW = "版型/木型 登錄",En = "Plate/Mold Entry",    Ja = "版型/木型 登録",  Ko = "판형/목형 등록" },
            new Sys_Lang { LangKey = "sales.pm.no",             ZhCN = "版型 NO",       ZhTW = "版型 NO",       En = "Plate NO",            Ja = "版型 NO",         Ko = "판형 NO" },
            new Sys_Lang { LangKey = "sales.pm.name",           ZhCN = "版型名",        ZhTW = "版型名",        En = "Plate Name",          Ja = "版型名",          Ko = "판형명" },
            new Sys_Lang { LangKey = "sales.pm.class",          ZhCN = "版型分类",      ZhTW = "版型分類",      En = "Plate Class",         Ja = "版型分類",        Ko = "판형 분류" },
            new Sys_Lang { LangKey = "sales.pm.newVersion",     ZhCN = "新版区分",      ZhTW = "新版區分",      En = "New Ver. Div",        Ja = "新版区分",        Ko = "신판 구분" },
            new Sys_Lang { LangKey = "sales.pm.process",        ZhCN = "工程",          ZhTW = "工程",          En = "Process",             Ja = "工程",            Ko = "공정" },
            new Sys_Lang { LangKey = "sales.pm.location",       ZhCN = "场所",          ZhTW = "場所",          En = "Location",            Ja = "場所",            Ko = "위치" },
            new Sys_Lang { LangKey = "sales.pm.shelfLine",      ZhCN = "棚位",          ZhTW = "棚位",          En = "Shelf Line",          Ja = "棚・ライン",      Ko = "선반 라인" },
            new Sys_Lang { LangKey = "sales.pm.passCount",      ZhCN = "通过次数",      ZhTW = "通過次數",      En = "Pass Count",          Ja = "通し数",          Ko = "통과 횟수" },
            new Sys_Lang { LangKey = "sales.pm.limitPass",      ZhCN = "极限通过次数",  ZhTW = "極限通過次數",  En = "Limit Pass",          Ja = "限界通し数",      Ko = "한계 통과" },
            new Sys_Lang { LangKey = "sales.pm.lastUsedDate",   ZhCN = "最后使用日",    ZhTW = "最後使用日",    En = "Last Used Date",      Ja = "最終使用実績日",  Ko = "마지막 사용일" },
            new Sys_Lang { LangKey = "sales.pm.arrivalDate",    ZhCN = "入货日",        ZhTW = "入貨日",        En = "Arrival Date",        Ja = "入荷日",          Ko = "입고일" },
            new Sys_Lang { LangKey = "sales.pm.dispScheduled",  ZhCN = "废弃预定日",    ZhTW = "廢棄預定日",    En = "Disposal Date",       Ja = "廃棄予定日",      Ko = "폐기 예정일" },
            new Sys_Lang { LangKey = "sales.pm.returnScheduled",ZhCN = "退还预定日",    ZhTW = "退還預定日",    En = "Return Sched. Date",  Ja = "返却予定日",      Ko = "반환 예정일" },
            new Sys_Lang { LangKey = "sales.pm.returnDate",     ZhCN = "退还日",        ZhTW = "退還日",        En = "Return Date",         Ja = "返却日",          Ko = "반환일" },
            new Sys_Lang { LangKey = "sales.pm.applyStartDate", ZhCN = "适用开始日",    ZhTW = "適用開始日",    En = "Apply Start Date",    Ja = "適用開始日",      Ko = "적용 시작일" },
            new Sys_Lang { LangKey = "sales.pm.applyEndDate",   ZhCN = "适用结束日",    ZhTW = "適用結束日",    En = "Apply End Date",      Ja = "適用終了日",      Ko = "적용 종료일" },
            new Sys_Lang { LangKey = "sales.pm.onlyLatestRev",  ZhCN = "仅最新 Rev",   ZhTW = "僅最新 Rev",   En = "Latest Rev Only",     Ja = "最新Revのみ",     Ko = "최신 Rev만" },
            new Sys_Lang { LangKey = "sales.pm.estimateNo",     ZhCN = "决定见积 NO",   ZhTW = "決定見積 NO",   En = "Decision Estimate NO",Ja = "決定見積 NO",     Ko = "확정 견적 NO" },
            new Sys_Lang { LangKey = "sales.pm.repProductCd",   ZhCN = "代表产品 CD",   ZhTW = "代表產品 CD",   En = "Repr. Product CD",    Ja = "代表製品 CD",     Ko = "대표 제품 CD" },
            new Sys_Lang { LangKey = "sales.pm.salesAvailable", ZhCN = "销售可否区分",  ZhTW = "銷售可否區分",  En = "Sales Available",     Ja = "売上可否区分",    Ko = "매출 가능 여부" },
            new Sys_Lang { LangKey = "sales.pm.endProcessLoc",  ZhCN = "最终加工场所",  ZhTW = "最終加工場所",  En = "Final Process Loc.",  Ja = "最終加工場所",    Ko = "최종 가공 장소" },
            new Sys_Lang { LangKey = "sales.pm.lastUsedActual", ZhCN = "实际日(最后使用)",ZhTW = "實際日(最後使用)",En = "Actual (Last Used)",Ja = "実績日(最終使用)",Ko = "실적일(마지막 사용)" }
        );
        db.SaveChanges();
    }

    // 販売管理 i18n 扩展（Phase 2 追加 keys）— sentinel: sales.role.customer
    if (!db.Sys_Langs.Any(l => l.LangKey == "sales.role.customer"))
    {
        SeedLangs(
            // Step 标题
            new Sys_Lang { LangKey = "sales.step.partsSelect",   ZhCN = "部材选择",     ZhTW = "部材選擇",     En = "Parts Select",       Ja = "部材選択",     Ko = "부재 선택" },
            new Sys_Lang { LangKey = "sales.step.detail",        ZhCN = "明细",         ZhTW = "明細",         En = "Detail",             Ja = "明細",         Ko = "명세" },
            // List 通用
            new Sys_Lang { LangKey = "sales.list.totalCount",    ZhCN = "合计 {n} 件",  ZhTW = "合計 {n} 件",  En = "Total {n} items",    Ja = "合計 {n} 件",  Ko = "합계 {n} 건" },
            new Sys_Lang { LangKey = "sales.list.no",            ZhCN = "序号",         ZhTW = "序號",         En = "No",                 Ja = "No",           Ko = "번호" },
            new Sys_Lang { LangKey = "sales.list.action",        ZhCN = "操作",         ZhTW = "操作",         En = "Action",             Ja = "操作",         Ko = "작업" },
            new Sys_Lang { LangKey = "sales.list.detail",        ZhCN = "详情",         ZhTW = "詳情",         En = "Detail",             Ja = "詳細",         Ko = "상세" },
            new Sys_Lang { LangKey = "sales.list.openDetail",    ZhCN = "打开详情",     ZhTW = "開啟詳情",     En = "Open Detail",        Ja = "詳細を開く",   Ko = "상세 열기" },
            // 搜索条件
            new Sys_Lang { LangKey = "sales.search.dateFrom",    ZhCN = "起始日期",     ZhTW = "起始日期",     En = "Date From",          Ja = "日付 FROM",    Ko = "시작일" },
            new Sys_Lang { LangKey = "sales.search.dateTo",      ZhCN = "结束日期",     ZhTW = "結束日期",     En = "Date To",            Ja = "日付 TO",      Ko = "종료일" },
            new Sys_Lang { LangKey = "sales.search.from",        ZhCN = "FROM",         ZhTW = "FROM",         En = "From",               Ja = "FROM",         Ko = "FROM" },
            new Sys_Lang { LangKey = "sales.search.to",          ZhCN = "TO",           ZhTW = "TO",           En = "To",                 Ja = "TO",           Ko = "TO" },
            new Sys_Lang { LangKey = "sales.search.required",    ZhCN = "必填",         ZhTW = "必填",         En = "Required",           Ja = "必須",         Ko = "필수" },
            // 业务角色
            new Sys_Lang { LangKey = "sales.role.customer",      ZhCN = "客户",         ZhTW = "客戶",         En = "Customer",           Ja = "得意先",       Ko = "거래처" },
            new Sys_Lang { LangKey = "sales.role.ar",            ZhCN = "应收",         ZhTW = "應收",         En = "Accounts Rec.",      Ja = "売掛先",       Ko = "외상매출처" },
            new Sys_Lang { LangKey = "sales.role.billing",       ZhCN = "请款",         ZhTW = "請款",         En = "Billing",            Ja = "請求先",       Ko = "청구처" },
            new Sys_Lang { LangKey = "sales.role.receipt",       ZhCN = "收款",         ZhTW = "收款",         En = "Receipt",            Ja = "入金先",       Ko = "입금처" },
            new Sys_Lang { LangKey = "sales.role.delivery",      ZhCN = "纳品",         ZhTW = "納品",         En = "Delivery",           Ja = "納品先",       Ko = "납품처" },
            new Sys_Lang { LangKey = "sales.role.creditMgmt",    ZhCN = "信用管理",     ZhTW = "信用管理",     En = "Credit Mgmt",        Ja = "与信管理",     Ko = "신용 관리" },
            new Sys_Lang { LangKey = "sales.role.supplier",      ZhCN = "供应商",       ZhTW = "供應商",       En = "Supplier",           Ja = "発注先",       Ko = "공급사" },
            new Sys_Lang { LangKey = "sales.role.ap",            ZhCN = "应付",         ZhTW = "應付",         En = "Accounts Pay.",      Ja = "買掛先",       Ko = "외상매입처" },
            new Sys_Lang { LangKey = "sales.role.paymentSch",    ZhCN = "付款计划",     ZhTW = "付款計劃",     En = "Payment Sched.",     Ja = "支払予定管理先",Ko = "지급 예정" },
            new Sys_Lang { LangKey = "sales.role.payment",       ZhCN = "付款",         ZhTW = "付款",         En = "Payment",            Ja = "支払先",       Ko = "지급처" },
            new Sys_Lang { LangKey = "sales.role.maker",         ZhCN = "厂商",         ZhTW = "廠商",         En = "Maker",              Ja = "メーカ",       Ko = "제조사" },
            // 单价订正
            new Sys_Lang { LangKey = "sales.pc.before",          ZhCN = "变更前",       ZhTW = "變更前",       En = "Before",             Ja = "変更前",       Ko = "변경 전" },
            new Sys_Lang { LangKey = "sales.pc.after",           ZhCN = "变更后",       ZhTW = "變更後",       En = "After",              Ja = "変更後",       Ko = "변경 후" },
            new Sys_Lang { LangKey = "sales.pc.reason",          ZhCN = "变更理由",     ZhTW = "變更理由",     En = "Change Reason",      Ja = "単価変更理由", Ko = "변경 사유" },
            new Sys_Lang { LangKey = "sales.pc.provisional",     ZhCN = "暂定价",       ZhTW = "暫定價",       En = "Provisional",        Ja = "仮単価",       Ko = "잠정가" },
            new Sys_Lang { LangKey = "sales.pc.updateSelected",  ZhCN = "更新选中行",   ZhTW = "更新選取行",   En = "Update Selected",    Ja = "選択行を更新", Ko = "선택 행 업데이트" },
            // 受注一览
            new Sys_Lang { LangKey = "sales.order.consignedSale",ZhCN = "代销",         ZhTW = "代銷",         En = "Consigned",          Ja = "預り売上",     Ko = "위탁 매출" },
            new Sys_Lang { LangKey = "sales.order.mcUntransferred",ZhCN = "未转送",     ZhTW = "未轉送",       En = "Not Transferred",    Ja = "mc未転送",     Ko = "미전송" }
        );
        db.SaveChanges();
    }

    // 补充：已有数据库追加字典相关词条
    if (!db.Sys_Langs.Any(l => l.LangKey == "nav.106"))
    {
        SeedLangs(
            new Sys_Lang { LangKey = "nav.106", ZhCN = "数据字典", ZhTW = "資料字典", En = "Dictionary", Ja = "データ辞書", Ko = "데이터 사전" },
            new Sys_Lang { LangKey = "dict.typeCode", ZhCN = "类型编码", ZhTW = "類型編碼", En = "Type Code", Ja = "タイプコード", Ko = "유형 코드" },
            new Sys_Lang { LangKey = "dict.typeName", ZhCN = "类型名称", ZhTW = "類型名稱", En = "Type Name", Ja = "タイプ名", Ko = "유형명" },
            new Sys_Lang { LangKey = "dict.value", ZhCN = "字典值", ZhTW = "字典值", En = "Value", Ja = "値", Ko = "값" },
            new Sys_Lang { LangKey = "dict.label", ZhCN = "显示文本", ZhTW = "顯示文字", En = "Label", Ja = "ラベル", Ko = "라벨" },
            new Sys_Lang { LangKey = "dict.orderNo", ZhCN = "排序", ZhTW = "排序", En = "Order", Ja = "順序", Ko = "순서" },
            new Sys_Lang { LangKey = "dict.enable", ZhCN = "启用", ZhTW = "啟用", En = "Enabled", Ja = "有効", Ko = "활성화" },
            new Sys_Lang { LangKey = "dict.backToTypes", ZhCN = "返回类型列表", ZhTW = "返回類型列表", En = "Back to types", Ja = "タイプ一覧に戻る", Ko = "유형 목록으로" },
            new Sys_Lang { LangKey = "dict.manageData", ZhCN = "管理字典项", ZhTW = "管理字典項", En = "Manage Items", Ja = "項目管理", Ko = "항목 관리" }
        );
        db.SaveChanges();
    }

    // 补充：操作日志相关词条
    if (!db.Sys_Langs.Any(l => l.LangKey == "nav.107"))
    {
        SeedLangs(
            new Sys_Lang { LangKey = "nav.107", ZhCN = "操作日志", ZhTW = "操作日誌", En = "Operation Log", Ja = "操作ログ", Ko = "작업 로그" },
            new Sys_Lang { LangKey = "operlog.user", ZhCN = "操作人", ZhTW = "操作人", En = "User", Ja = "操作者", Ko = "사용자" },
            new Sys_Lang { LangKey = "operlog.method", ZhCN = "方法", ZhTW = "方法", En = "Method", Ja = "メソッド", Ko = "메서드" },
            new Sys_Lang { LangKey = "operlog.url", ZhCN = "请求路径", ZhTW = "請求路徑", En = "URL", Ja = "URL", Ko = "URL" },
            new Sys_Lang { LangKey = "operlog.controller", ZhCN = "控制器", ZhTW = "控制器", En = "Controller", Ja = "コントローラー", Ko = "컨트롤러" },
            new Sys_Lang { LangKey = "operlog.status", ZhCN = "状态码", ZhTW = "狀態碼", En = "Status", Ja = "ステータス", Ko = "상태" },
            new Sys_Lang { LangKey = "operlog.elapsed", ZhCN = "耗时", ZhTW = "耗時", En = "Elapsed", Ja = "所要時間", Ko = "소요시간" },
            new Sys_Lang { LangKey = "operlog.time", ZhCN = "操作时间", ZhTW = "操作時間", En = "Time", Ja = "操作時間", Ko = "시간" },
            new Sys_Lang { LangKey = "operlog.detail", ZhCN = "详情", ZhTW = "詳情", En = "Detail", Ja = "詳細", Ko = "상세" },
            new Sys_Lang { LangKey = "operlog.requestBody", ZhCN = "请求参数", ZhTW = "請求參數", En = "Request Body", Ja = "リクエスト", Ko = "요청 본문" }
        );
        db.SaveChanges();
    }

    // 补充：仪表盘菜单和词条
    if (database.Provider != DatabaseProvider.PostgreSql && !db.Sys_Menus.Any(m => m.MenuId == 2))
    {
        db.Sys_Menus.Add(new Sys_Menu { MenuId = 2, MenuName = "仪表盘", RoutePath = "/dashboard", Icon = "Odometer", OrderNo = 0, Enable = true });
        db.Sys_RoleMenus.Add(new Sys_RoleMenu { RoleId = 1, MenuId = 2 });
        db.SaveChanges();
    }
    if (dashboardNavigationKey is not null && !db.Sys_Langs.Any(l => l.LangKey == dashboardNavigationKey))
    {
        SeedLangs(
            new Sys_Lang { LangKey = dashboardNavigationKey, ZhCN = "仪表盘", ZhTW = "儀表盤", En = "Dashboard", Ja = "ダッシュボード", Ko = "대시보드" },
            new Sys_Lang { LangKey = "dashboard.title", ZhCN = "仪表盘", ZhTW = "儀表盤", En = "Dashboard", Ja = "ダッシュボード", Ko = "대시보드" },
            new Sys_Lang { LangKey = "dashboard.todayOps", ZhCN = "今日操作", ZhTW = "今日操作", En = "Today Ops", Ja = "本日の操作", Ko = "오늘 작업" },
            new Sys_Lang { LangKey = "dashboard.weekOps", ZhCN = "本周操作", ZhTW = "本週操作", En = "Week Ops", Ja = "今週の操作", Ko = "이번주 작업" },
            new Sys_Lang { LangKey = "dashboard.totalOps", ZhCN = "总操作数", ZhTW = "總操作數", En = "Total Ops", Ja = "総操作数", Ko = "총 작업수" },
            new Sys_Lang { LangKey = "dashboard.totalUsers", ZhCN = "用户数", ZhTW = "使用者數", En = "Users", Ja = "ユーザー数", Ko = "사용자수" },
            new Sys_Lang { LangKey = "dashboard.topControllers", ZhCN = "操作排行", ZhTW = "操作排行", En = "Top Controllers", Ja = "操作ランキング", Ko = "작업 순위" },
            new Sys_Lang { LangKey = "dashboard.trend", ZhCN = "7日趋势", ZhTW = "7日趨勢", En = "7-Day Trend", Ja = "7日間推移", Ko = "7일 추이" },
            new Sys_Lang { LangKey = "dashboard.methodDist", ZhCN = "方法分布", ZhTW = "方法分佈", En = "Method Distribution", Ja = "メソッド分布", Ko = "메서드 분포" },
            new Sys_Lang { LangKey = "dashboard.noData", ZhCN = "暂无数据", ZhTW = "暫無資料", En = "No data", Ja = "データなし", Ko = "데이터 없음" },
            new Sys_Lang { LangKey = "dashboard.count", ZhCN = "次数", ZhTW = "次數", En = "Count", Ja = "回数", Ko = "횟수" }
        );
        db.SaveChanges();
    }

    // 业务经营总览 仪表盘 i18n（幂等：以 dashboard.todayOrders 为哨兵）
    if (!db.Sys_Langs.Any(l => l.LangKey == "dashboard.todayOrders"))
    {
        SeedLangs(
            // ── KPI 卡 ──
            new Sys_Lang { LangKey = "dashboard.overview",        ZhCN = "业务经营总览", ZhTW = "業務經營總覽", En = "Business Overview", Ja = "業務経営総覧", Ko = "비즈니스 개요" },
            new Sys_Lang { LangKey = "dashboard.todayOrders",     ZhCN = "今日受注",   ZhTW = "今日受注",   En = "Today Orders",    Ja = "今日の受注",   Ko = "오늘 수주" },
            new Sys_Lang { LangKey = "dashboard.monthOrders",     ZhCN = "本月受注",   ZhTW = "本月受注",   En = "Month Orders",    Ja = "今月の受注",   Ko = "당월 수주" },
            new Sys_Lang { LangKey = "dashboard.activeWorkOrders",ZhCN = "在制指令",   ZhTW = "在製指令",   En = "Active WO",       Ja = "製造中指図",   Ko = "제조중 지시" },
            new Sys_Lang { LangKey = "dashboard.monthCompleted",  ZhCN = "本月完工",   ZhTW = "本月完工",   En = "Completed (M)",   Ja = "今月完成",     Ko = "당월 완성" },
            new Sys_Lang { LangKey = "dashboard.pendingOutbound", ZhCN = "待出货",     ZhTW = "待出貨",     En = "Pending Ship",    Ja = "出荷待ち",     Ko = "출하 대기" },
            new Sys_Lang { LangKey = "dashboard.stockWarnings",   ZhCN = "库存预警",   ZhTW = "庫存預警",   En = "Stock Alerts",    Ja = "在庫警告",     Ko = "재고 경고" },
            new Sys_Lang { LangKey = "dashboard.pendingApprovals",ZhCN = "待审批",     ZhTW = "待審批",     En = "Pending Approval",Ja = "承認待ち",     Ko = "승인 대기" },
            new Sys_Lang { LangKey = "dashboard.totalProducts",   ZhCN = "产品总数",   ZhTW = "產品總數",   En = "Products",        Ja = "製品マスタ数", Ko = "제품 수" },
            // ── 快捷入口 ──
            new Sys_Lang { LangKey = "dashboard.quickEntry",      ZhCN = "快捷入口",   ZhTW = "快捷入口",   En = "Quick Entry",     Ja = "クイック入力", Ko = "빠른 입력" },
            new Sys_Lang { LangKey = "dashboard.qOrder",          ZhCN = "受注入力",   ZhTW = "受注入力",   En = "New Order",       Ja = "受注入力",     Ko = "수주 입력" },
            new Sys_Lang { LangKey = "dashboard.qWorkOrder",      ZhCN = "制造指令",   ZhTW = "製造指令",   En = "Work Order",      Ja = "製造指図",     Ko = "제조 지시" },
            new Sys_Lang { LangKey = "dashboard.qInbound",        ZhCN = "入库实绩",   ZhTW = "入庫實績",   En = "Inbound",         Ja = "入庫実績",     Ko = "입고 실적" },
            new Sys_Lang { LangKey = "dashboard.qOutbound",       ZhCN = "出库指示",   ZhTW = "出庫指示",   En = "Outbound",        Ja = "出庫指示",     Ko = "출고 지시" },
            new Sys_Lang { LangKey = "dashboard.qStock",          ZhCN = "库存照会",   ZhTW = "庫存照會",   En = "Stock Query",     Ja = "在庫照会",     Ko = "재고 조회" },
            new Sys_Lang { LangKey = "dashboard.qStockTake",      ZhCN = "盘点",       ZhTW = "盤點",       En = "Stock Take",      Ja = "棚卸",         Ko = "재고 실사" },
            // ── 面板标题 ──
            new Sys_Lang { LangKey = "dashboard.recentOrders",    ZhCN = "最近受注",   ZhTW = "最近受注",   En = "Recent Orders",   Ja = "最近の受注",   Ko = "최근 수주" },
            new Sys_Lang { LangKey = "dashboard.workOrderStatus", ZhCN = "制造进度",   ZhTW = "製造進度",   En = "WO Status",       Ja = "製造ステータス",Ko = "제조 상태" },
            new Sys_Lang { LangKey = "dashboard.liveFeed",        ZhCN = "实时业务通知", ZhTW = "即時業務通知", En = "Live Notifications", Ja = "リアルタイム通知", Ko = "실시간 알림" },
            new Sys_Lang { LangKey = "dashboard.waitingFeed",     ZhCN = "等待业务通知…", ZhTW = "等待業務通知…", En = "Waiting for activity…", Ja = "業務通知を待機中…", Ko = "알림 대기 중…" },
            // ── 表格列 ──
            new Sys_Lang { LangKey = "dashboard.orderNo",         ZhCN = "受注NO",     ZhTW = "受注NO",     En = "Order No",        Ja = "受注NO",       Ko = "수주 NO" },
            new Sys_Lang { LangKey = "dashboard.customer",        ZhCN = "得意先",     ZhTW = "得意先",     En = "Customer",        Ja = "得意先",       Ko = "거래처" },
            new Sys_Lang { LangKey = "dashboard.qty",             ZhCN = "数量",       ZhTW = "數量",       En = "Qty",             Ja = "数量",         Ko = "수량" },
            new Sys_Lang { LangKey = "dashboard.shipStatus",      ZhCN = "出货状态",   ZhTW = "出貨狀態",   En = "Ship Status",     Ja = "出荷状態",     Ko = "출하 상태" },
            // ── 出荷ステータス ──
            new Sys_Lang { LangKey = "dashboard.ship0",           ZhCN = "未出货",     ZhTW = "未出貨",     En = "Unshipped",       Ja = "未出荷",       Ko = "미출하" },
            new Sys_Lang { LangKey = "dashboard.ship5",           ZhCN = "部分出货",   ZhTW = "部分出貨",   En = "Partial",         Ja = "一部出荷",     Ko = "일부 출하" },
            new Sys_Lang { LangKey = "dashboard.ship9",           ZhCN = "已出货",     ZhTW = "已出貨",     En = "Shipped",         Ja = "出荷済",       Ko = "출하 완료" },
            // ── 製造指図ステータス ──
            new Sys_Lang { LangKey = "dashboard.wo0",             ZhCN = "草稿",       ZhTW = "草稿",       En = "Draft",           Ja = "下書き",       Ko = "초안" },
            new Sys_Lang { LangKey = "dashboard.wo1",             ZhCN = "已确定",     ZhTW = "已確定",     En = "Confirmed",       Ja = "確定済",       Ko = "확정" },
            new Sys_Lang { LangKey = "dashboard.wo2",             ZhCN = "已发行",     ZhTW = "已發行",     En = "Issued",          Ja = "発行済",       Ko = "발행" },
            new Sys_Lang { LangKey = "dashboard.wo3",             ZhCN = "进行中",     ZhTW = "進行中",     En = "In Progress",     Ja = "着手中",       Ko = "진행중" },
            new Sys_Lang { LangKey = "dashboard.wo4",             ZhCN = "已完成",     ZhTW = "已完成",     En = "Completed",       Ja = "完了",         Ko = "완료" },
            new Sys_Lang { LangKey = "dashboard.wo5",             ZhCN = "中断中",     ZhTW = "中斷中",     En = "Suspended",       Ja = "中断中",       Ko = "중단중" },
            new Sys_Lang { LangKey = "dashboard.wo6",             ZhCN = "已检验",     ZhTW = "已檢驗",     En = "Inspected",       Ja = "検査済",       Ko = "검사완료" },
            new Sys_Lang { LangKey = "dashboard.wo9",             ZhCN = "已取消",     ZhTW = "已取消",     En = "Cancelled",       Ja = "取消",         Ko = "취소" }
        );
        db.SaveChanges();
    }

    // 販売管理 通用 i18n（操作模式 / 按钮 / Section / 错误消息 / 业务术语）
    if (!db.Sys_Langs.Any(l => l.LangKey == "sales.op.register"))
    {
        SeedLangs(
            // 操作模式 ────────────────────
            new Sys_Lang { LangKey = "sales.op.register",     ZhCN = "登记",     ZhTW = "登記",     En = "New",          Ja = "登録",       Ko = "등록" },
            new Sys_Lang { LangKey = "sales.op.edit",         ZhCN = "修正",     ZhTW = "修正",     En = "Edit",         Ja = "訂正",       Ko = "수정" },
            new Sys_Lang { LangKey = "sales.op.copy",         ZhCN = "复制",     ZhTW = "複製",     En = "Copy",         Ja = "流用",       Ko = "복사" },
            new Sys_Lang { LangKey = "sales.op.view",         ZhCN = "查看",     ZhTW = "檢視",     En = "View",         Ja = "参照",       Ko = "조회" },
            new Sys_Lang { LangKey = "sales.op.delete",       ZhCN = "删除",     ZhTW = "刪除",     En = "Delete",       Ja = "削除",       Ko = "삭제" },
            new Sys_Lang { LangKey = "sales.op.revise",       ZhCN = "改定",     ZhTW = "改定",     En = "Revise",       Ja = "改定",       Ko = "개정" },
            new Sys_Lang { LangKey = "sales.op.preregister",  ZhCN = "事前登记", ZhTW = "事前登記", En = "Pre-Register", Ja = "事前登録",   Ko = "사전등록" },

            // 通用按钮 ────────────────────
            new Sys_Lang { LangKey = "sales.btn.new",         ZhCN = "新建",     ZhTW = "新建",     En = "New",          Ja = "新規",       Ko = "신규" },
            new Sys_Lang { LangKey = "sales.btn.save",        ZhCN = "保存",     ZhTW = "儲存",     En = "Save",         Ja = "保存",       Ko = "저장" },
            new Sys_Lang { LangKey = "sales.btn.register",    ZhCN = "登记",     ZhTW = "登記",     En = "Register",     Ja = "登録",       Ko = "등록" },
            new Sys_Lang { LangKey = "sales.btn.delete",      ZhCN = "删除执行", ZhTW = "刪除執行", En = "Delete",       Ja = "削除実行",   Ko = "삭제 실행" },
            new Sys_Lang { LangKey = "sales.btn.cancel",      ZhCN = "取消",     ZhTW = "取消",     En = "Cancel",       Ja = "キャンセル", Ko = "취소" },
            new Sys_Lang { LangKey = "sales.btn.clear",       ZhCN = "清空",     ZhTW = "清空",     En = "Clear",        Ja = "クリア",     Ko = "지우기" },
            new Sys_Lang { LangKey = "sales.btn.search",      ZhCN = "检索",     ZhTW = "檢索",     En = "Search",       Ja = "検索",       Ko = "검색" },
            new Sys_Lang { LangKey = "sales.btn.show",        ZhCN = "显示",     ZhTW = "顯示",     En = "Show",         Ja = "表示",       Ko = "표시" },
            new Sys_Lang { LangKey = "sales.btn.load",        ZhCN = "读取",     ZhTW = "讀取",     En = "Load",         Ja = "読込",       Ko = "불러오기" },
            new Sys_Lang { LangKey = "sales.btn.import",      ZhCN = "导入",     ZhTW = "匯入",     En = "Import",       Ja = "引入",       Ko = "가져오기" },
            new Sys_Lang { LangKey = "sales.btn.export",      ZhCN = "导出",     ZhTW = "匯出",     En = "Export",       Ja = "出力",       Ko = "내보내기" },
            new Sys_Lang { LangKey = "sales.btn.exportCsv",   ZhCN = "CSV 导出", ZhTW = "CSV 匯出", En = "CSV Export",   Ja = "CSV 出力",   Ko = "CSV 내보내기" },
            new Sys_Lang { LangKey = "sales.btn.issue",       ZhCN = "发行",     ZhTW = "發行",     En = "Issue",        Ja = "発行",       Ko = "발행" },
            new Sys_Lang { LangKey = "sales.btn.confirm",     ZhCN = "确认",     ZhTW = "確認",     En = "Confirm",      Ja = "確認",       Ko = "확인" },
            new Sys_Lang { LangKey = "sales.btn.confirmReg",  ZhCN = "确认登记", ZhTW = "確認登記", En = "Confirm",      Ja = "確認登録",   Ko = "확정 등록" },
            new Sys_Lang { LangKey = "sales.btn.confirmCancel",ZhCN = "取消确认",ZhTW = "取消確認", En = "Unconfirm",    Ja = "確認取消",   Ko = "확정 취소" },
            new Sys_Lang { LangKey = "sales.btn.next",        ZhCN = "下一步",   ZhTW = "下一步",   En = "Next",         Ja = "次へ",       Ko = "다음" },
            new Sys_Lang { LangKey = "sales.btn.prev",        ZhCN = "上一步",   ZhTW = "上一步",   En = "Previous",     Ja = "前へ",       Ko = "이전" },
            new Sys_Lang { LangKey = "sales.btn.addRow",      ZhCN = "添加行",   ZhTW = "新增行",   En = "Add Row",      Ja = "行追加",     Ko = "행 추가" },
            new Sys_Lang { LangKey = "sales.btn.delRow",      ZhCN = "删除行",   ZhTW = "刪除行",   En = "Delete Row",   Ja = "行削除",     Ko = "행 삭제" },
            new Sys_Lang { LangKey = "sales.btn.copyRow",     ZhCN = "复制行",   ZhTW = "複製行",   En = "Copy Row",     Ja = "行コピー",   Ko = "행 복사" },
            new Sys_Lang { LangKey = "sales.btn.label",       ZhCN = "标签发行", ZhTW = "標籤發行", En = "Label",        Ja = "ラベル発行", Ko = "라벨 발행" },
            new Sys_Lang { LangKey = "sales.btn.purchaseOrder",ZhCN = "采购订单",ZhTW = "採購訂單", En = "Purchase Order",Ja = "版型発注書",Ko = "구매 주문서" },
            new Sys_Lang { LangKey = "sales.btn.update",      ZhCN = "更新",     ZhTW = "更新",     En = "Update",       Ja = "更新",       Ko = "업데이트" },
            new Sys_Lang { LangKey = "sales.btn.selectReturn", ZhCN = "选择并返回", ZhTW = "選擇並返回", En = "Select & Return", Ja = "選択して戻る", Ko = "선택 후 돌아가기" },
            new Sys_Lang { LangKey = "sales.btn.openView",    ZhCN = "以查看模式打开", ZhTW = "以檢視模式開啟", En = "Open in View Mode", Ja = "参照モードで開く", Ko = "조회 모드로 열기" },

            // 业务通用术语 ────────────────────
            new Sys_Lang { LangKey = "sales.term.base",       ZhCN = "据点",     ZhTW = "據點",     En = "Base",         Ja = "拠点",       Ko = "거점" },
            new Sys_Lang { LangKey = "sales.term.staff",      ZhCN = "担当者",   ZhTW = "擔當者",   En = "Staff",        Ja = "担当者",     Ko = "담당자" },
            new Sys_Lang { LangKey = "sales.term.customer",   ZhCN = "客户",     ZhTW = "客戶",     En = "Customer",     Ja = "得意先",     Ko = "거래처" },
            new Sys_Lang { LangKey = "sales.term.customerCd", ZhCN = "客户 CD",  ZhTW = "客戶 CD",  En = "Customer CD",  Ja = "得意先 CD",  Ko = "거래처 CD" },
            new Sys_Lang { LangKey = "sales.term.supplier",   ZhCN = "供应商",   ZhTW = "供應商",   En = "Supplier",     Ja = "発注先",     Ko = "공급사" },
            new Sys_Lang { LangKey = "sales.term.deliveryTo", ZhCN = "纳品先",   ZhTW = "納品先",   En = "Delivery To",  Ja = "納品先",     Ko = "납품처" },
            new Sys_Lang { LangKey = "sales.term.salesStaff", ZhCN = "营业担当", ZhTW = "業務擔當", En = "Sales Staff",  Ja = "営業担当",   Ko = "영업 담당" },
            new Sys_Lang { LangKey = "sales.term.businessStaff",ZhCN = "业务担当",ZhTW = "業務擔當",En = "Business Staff",Ja = "業務担当",  Ko = "업무 담당" },
            new Sys_Lang { LangKey = "sales.term.product",    ZhCN = "产品",     ZhTW = "產品",     En = "Product",      Ja = "製品",       Ko = "제품" },
            new Sys_Lang { LangKey = "sales.term.productCd",  ZhCN = "产品 CD",  ZhTW = "產品 CD",  En = "Product CD",   Ja = "製品 CD",    Ko = "제품 CD" },
            new Sys_Lang { LangKey = "sales.term.itemCd",     ZhCN = "品目 CD",  ZhTW = "品目 CD",  En = "Item CD",      Ja = "品目 CD",    Ko = "품목 CD" },
            new Sys_Lang { LangKey = "sales.term.orderType",  ZhCN = "受注区分", ZhTW = "受注區分", En = "Order Type",   Ja = "受注区分",   Ko = "수주 구분" },
            new Sys_Lang { LangKey = "sales.term.orderDate",  ZhCN = "受注日",   ZhTW = "受注日",   En = "Order Date",   Ja = "受注日",     Ko = "수주일" },
            new Sys_Lang { LangKey = "sales.term.deliveryDate",ZhCN = "客户纳期",ZhTW = "客戶納期", En = "Delivery Date",Ja = "客先納期",   Ko = "납기일" },
            new Sys_Lang { LangKey = "sales.term.orderSheet", ZhCN = "订单 NO",  ZhTW = "訂單 NO",  En = "Order Sheet NO",Ja = "注文書 NO", Ko = "주문서 NO" },
            new Sys_Lang { LangKey = "sales.term.haibaiNo",   ZhCN = "手配 NO",  ZhTW = "手配 NO",  En = "Arrange NO",   Ja = "手配 NO",    Ko = "수배 NO" },
            new Sys_Lang { LangKey = "sales.term.amount",     ZhCN = "金额",     ZhTW = "金額",     En = "Amount",       Ja = "金額",       Ko = "금액" },
            new Sys_Lang { LangKey = "sales.term.qty",        ZhCN = "数量",     ZhTW = "數量",     En = "Quantity",     Ja = "数量",       Ko = "수량" },
            new Sys_Lang { LangKey = "sales.term.unit",       ZhCN = "单位",     ZhTW = "單位",     En = "Unit",         Ja = "単位",       Ko = "단위" },
            new Sys_Lang { LangKey = "sales.term.unitPrice",  ZhCN = "单价",     ZhTW = "單價",     En = "Unit Price",   Ja = "単価",       Ko = "단가" },
            new Sys_Lang { LangKey = "sales.term.indPrice",   ZhCN = "个别单价", ZhTW = "個別單價", En = "Ind. Price",   Ja = "個別単価",   Ko = "개별 단가" },
            new Sys_Lang { LangKey = "sales.term.setPrice",   ZhCN = "套装单价", ZhTW = "套裝單價", En = "Set Price",    Ja = "セット単価", Ko = "세트 단가" },
            new Sys_Lang { LangKey = "sales.term.special",    ZhCN = "特价",     ZhTW = "特價",     En = "Special",      Ja = "特値",       Ko = "특가" },
            new Sys_Lang { LangKey = "sales.term.status",     ZhCN = "状态",     ZhTW = "狀態",     En = "Status",       Ja = "ステータス", Ko = "상태" },
            new Sys_Lang { LangKey = "sales.term.qtnNo",      ZhCN = "见积NO",   ZhTW = "見積NO",   En = "Quotation NO", Ja = "御見積書 NO",Ko = "견적서 NO" },
            new Sys_Lang { LangKey = "sales.term.calcNo",     ZhCN = "计算书NO", ZhTW = "計算書NO", En = "Calc NO",      Ja = "見積計算書 NO",Ko = "계산서 NO" },
            new Sys_Lang { LangKey = "sales.term.fsc",        ZhCN = "FSC",      ZhTW = "FSC",      En = "FSC",          Ja = "FSC",        Ko = "FSC" },
            new Sys_Lang { LangKey = "sales.term.rev",        ZhCN = "Rev",      ZhTW = "Rev",      En = "Rev",          Ja = "Rev",        Ko = "Rev" },
            new Sys_Lang { LangKey = "sales.term.bp",         ZhCN = "交易先",   ZhTW = "交易夥伴", En = "Partner",      Ja = "取引先",     Ko = "거래처" },
            new Sys_Lang { LangKey = "sales.term.bpCd",       ZhCN = "交易先 CD",ZhTW = "交易夥伴 CD",En = "Partner CD", Ja = "取引先 CD",  Ko = "거래처 CD" },
            new Sys_Lang { LangKey = "sales.term.bpName",     ZhCN = "交易先名", ZhTW = "交易夥伴名稱",En = "Partner Name",Ja = "取引先名",  Ko = "거래처명" },

            // Section / Step 名 ────────────────────
            new Sys_Lang { LangKey = "sales.section.basicInfo",  ZhCN = "基本信息",     ZhTW = "基本資訊",     En = "Basic Info",         Ja = "基本情報",     Ko = "기본 정보" },
            new Sys_Lang { LangKey = "sales.section.composition",ZhCN = "构成信息",     ZhTW = "構成資訊",     En = "Composition",        Ja = "構成情報",     Ko = "구성 정보" },
            new Sys_Lang { LangKey = "sales.section.process",    ZhCN = "工程信息",     ZhTW = "工程資訊",     En = "Process Info",       Ja = "工程情報",     Ko = "공정 정보" },
            new Sys_Lang { LangKey = "sales.section.material",   ZhCN = "材料设定",     ZhTW = "材料設定",     En = "Material Setup",     Ja = "材料設定",     Ko = "재료 설정" },
            new Sys_Lang { LangKey = "sales.section.lotPrice",   ZhCN = "批量单价",     ZhTW = "批量單價",     En = "Lot Pricing",        Ja = "ロット単価",   Ko = "로트 단가" },
            new Sys_Lang { LangKey = "sales.section.notes",      ZhCN = "备注",         ZhTW = "備註",         En = "Notes",              Ja = "備考",         Ko = "비고" },
            new Sys_Lang { LangKey = "sales.section.purchase",   ZhCN = "采购信息",     ZhTW = "採購資訊",     En = "Purchase Info",      Ja = "仕入情報",     Ko = "매입 정보" },
            new Sys_Lang { LangKey = "sales.section.attachment", ZhCN = "附带信息",     ZhTW = "附帶資訊",     En = "Attachments",        Ja = "添付情報",     Ko = "첨부 정보" },
            new Sys_Lang { LangKey = "sales.section.required",   ZhCN = "必要件",       ZhTW = "必要件",       En = "Required Items",     Ja = "必要物",       Ko = "필수 항목" },
            new Sys_Lang { LangKey = "sales.section.history",    ZhCN = "历史记录",     ZhTW = "歷史記錄",     En = "History",            Ja = "過去履歴",     Ko = "이력" },
            new Sys_Lang { LangKey = "sales.section.partsList",  ZhCN = "部材一览",     ZhTW = "部材一覽",     En = "Parts List",         Ja = "部材一覧",     Ko = "부재 목록" },
            new Sys_Lang { LangKey = "sales.section.orderDetail",ZhCN = "受注明细",     ZhTW = "受注明細",     En = "Order Detail",       Ja = "受注明細",     Ko = "수주 명세" },
            new Sys_Lang { LangKey = "sales.section.searchCond", ZhCN = "检索条件",     ZhTW = "檢索條件",     En = "Search",             Ja = "検索条件",     Ko = "검색 조건" },
            new Sys_Lang { LangKey = "sales.section.advSearch",  ZhCN = "详细检索",     ZhTW = "詳細檢索",     En = "Advanced Search",    Ja = "詳細検索",     Ko = "고급 검색" },

            // 通用消息 ────────────────────
            new Sys_Lang { LangKey = "sales.msg.saveSuccess",    ZhCN = "保存成功",     ZhTW = "儲存成功",     En = "Saved successfully", Ja = "保存しました", Ko = "저장되었습니다" },
            new Sys_Lang { LangKey = "sales.msg.deleteSuccess",  ZhCN = "删除成功",     ZhTW = "刪除成功",     En = "Deleted successfully",Ja = "削除しました",Ko = "삭제되었습니다" },
            new Sys_Lang { LangKey = "sales.msg.deleteConfirm",  ZhCN = "确认删除？",   ZhTW = "確認刪除？",   En = "Confirm delete?",    Ja = "削除しますか？",Ko = "삭제하시겠습니까?" },
            new Sys_Lang { LangKey = "sales.msg.unsavedChanges", ZhCN = "存在未保存的修改，是否舍弃？",ZhTW = "存在未儲存的修改，是否捨棄？",En = "Unsaved changes. Discard?", Ja = "未保存の変更があります。破棄しますか？",Ko = "저장되지 않은 변경사항이 있습니다. 폐기할까요?" },
            new Sys_Lang { LangKey = "sales.msg.loadSuccess",    ZhCN = "读取成功",     ZhTW = "讀取成功",     En = "Loaded",             Ja = "読込みました", Ko = "불러왔습니다" },
            new Sys_Lang { LangKey = "sales.msg.confirmTitle",   ZhCN = "确认",         ZhTW = "確認",         En = "Confirm",            Ja = "確認",         Ko = "확인" },

            // 通用错误 ────────────────────
            new Sys_Lang { LangKey = "sales.err.E10008",         ZhCN = "无检索结果",   ZhTW = "無檢索結果",   En = "No results found",   Ja = "検索結果がありません", Ko = "검색 결과가 없습니다" },
            new Sys_Lang { LangKey = "sales.err.E10009",         ZhCN = "未选择行",     ZhTW = "未選擇行",     En = "No row selected",    Ja = "選択行がありません",   Ko = "선택된 행이 없습니다" },
            new Sys_Lang { LangKey = "sales.err.E10010",         ZhCN = "无发行对象",   ZhTW = "無發行對象",   En = "No issue target",    Ja = "発行対象がありません", Ko = "발행 대상이 없습니다" },
            new Sys_Lang { LangKey = "sales.err.E10022",         ZhCN = "必填项未输入", ZhTW = "必填項未輸入", En = "Required field empty",Ja = "必須項目に値が指定されていません", Ko = "필수 항목이 입력되지 않았습니다" },
            new Sys_Lang { LangKey = "sales.err.E10023",         ZhCN = "数据已被更新", ZhTW = "資料已被更新", En = "Already updated",    Ja = "すでに更新済みです", Ko = "이미 업데이트되었습니다" },
            new Sys_Lang { LangKey = "sales.err.E10030",         ZhCN = "请至少选择一项",ZhTW = "請至少選擇一項",En = "Select at least one",Ja = "いずれかを選択してください", Ko = "하나 이상 선택하세요" },
            new Sys_Lang { LangKey = "sales.err.E10036",         ZhCN = "请按 FROM≦TO 输入",ZhTW = "請按 FROM≦TO 輸入",En = "FROM must be ≤ TO",Ja = "FROM≦TO の関係で指定してください", Ko = "FROM ≤ TO 관계로 입력하세요" },
            new Sys_Lang { LangKey = "sales.err.W10002",         ZhCN = "其他用户已更新该数据，请重新读取",ZhTW = "其他用戶已更新該資料，請重新讀取",En = "Modified by another user, please reload", Ja = "他の処理によって更新されています(W10002)", Ko = "다른 사용자가 업데이트했습니다. 다시 불러오세요" },

            // 状态 ────────────────────
            new Sys_Lang { LangKey = "sales.status.draft",       ZhCN = "草稿",         ZhTW = "草稿",         En = "Draft",              Ja = "未確認",       Ko = "초안" },
            new Sys_Lang { LangKey = "sales.status.confirmed",   ZhCN = "已确认",       ZhTW = "已確認",       En = "Confirmed",          Ja = "確認済",       Ko = "확정됨" },
            new Sys_Lang { LangKey = "sales.status.pendingApproval",ZhCN = "审批中",    ZhTW = "審批中",       En = "Pending Approval",   Ja = "承認待ち",     Ko = "승인 대기" },
            new Sys_Lang { LangKey = "sales.status.approved",    ZhCN = "已审批",       ZhTW = "已審批",       En = "Approved",           Ja = "承認済",       Ko = "승인됨" },
            new Sys_Lang { LangKey = "sales.status.transferred", ZhCN = "已转送",       ZhTW = "已轉送",       En = "Transferred",        Ja = "mc転送済",     Ko = "전송됨" },
            new Sys_Lang { LangKey = "sales.status.notRegistered",ZhCN = "未登记",      ZhTW = "未登記",       En = "Not Registered",     Ja = "未作成",       Ko = "미등록" },
            new Sys_Lang { LangKey = "sales.status.autoNumber",  ZhCN = "等待自动编号", ZhTW = "等待自動編號", En = "Awaiting auto-number",Ja = "自動採番待ち", Ko = "자동 채번 대기" },

            // Step 标题（PA050 5 步 / PA070 3 步）────
            new Sys_Lang { LangKey = "sales.step.partsSelect",   ZhCN = "部材选择",     ZhTW = "部材選擇",     En = "Parts Select",       Ja = "部材選択",     Ko = "부재 선택" },
            new Sys_Lang { LangKey = "sales.step.detail",        ZhCN = "明细",         ZhTW = "明細",         En = "Detail",             Ja = "明細",         Ko = "명세" },

            // 一览页通用 ────
            new Sys_Lang { LangKey = "sales.list.totalCount",    ZhCN = "合计 {n} 件",  ZhTW = "合計 {n} 件",  En = "Total {n} items",    Ja = "合計 {n} 件",  Ko = "합계 {n} 건" },
            new Sys_Lang { LangKey = "sales.list.no",            ZhCN = "序号",         ZhTW = "序號",         En = "No",                 Ja = "No",           Ko = "번호" },
            new Sys_Lang { LangKey = "sales.list.action",        ZhCN = "操作",         ZhTW = "操作",         En = "Action",             Ja = "操作",         Ko = "작업" },
            new Sys_Lang { LangKey = "sales.list.detail",        ZhCN = "详情",         ZhTW = "詳情",         En = "Detail",             Ja = "詳細",         Ko = "상세" },
            new Sys_Lang { LangKey = "sales.list.openDetail",    ZhCN = "打开详情",     ZhTW = "開啟詳情",     En = "Open Detail",        Ja = "詳細を開く",   Ko = "상세 열기" },

            // 检索条件常用 ────
            new Sys_Lang { LangKey = "sales.search.dateFrom",    ZhCN = "起始日期",     ZhTW = "起始日期",     En = "Date From",          Ja = "日付 FROM",    Ko = "시작일" },
            new Sys_Lang { LangKey = "sales.search.dateTo",      ZhCN = "结束日期",     ZhTW = "結束日期",     En = "Date To",            Ja = "日付 TO",      Ko = "종료일" },
            new Sys_Lang { LangKey = "sales.search.from",        ZhCN = "FROM",         ZhTW = "FROM",         En = "From",               Ja = "FROM",         Ko = "FROM" },
            new Sys_Lang { LangKey = "sales.search.to",          ZhCN = "TO",           ZhTW = "TO",           En = "To",                 Ja = "TO",           Ko = "TO" },
            new Sys_Lang { LangKey = "sales.search.required",    ZhCN = "必填",         ZhTW = "必填",         En = "Required",           Ja = "必須",         Ko = "필수" },

            // 业务角色 / 属性 ────
            new Sys_Lang { LangKey = "sales.role.customer",      ZhCN = "客户",         ZhTW = "客戶",         En = "Customer",           Ja = "得意先",       Ko = "거래처" },
            new Sys_Lang { LangKey = "sales.role.ar",            ZhCN = "应收",         ZhTW = "應收",         En = "Accounts Rec.",      Ja = "売掛先",       Ko = "외상매출처" },
            new Sys_Lang { LangKey = "sales.role.billing",       ZhCN = "请款",         ZhTW = "請款",         En = "Billing",            Ja = "請求先",       Ko = "청구처" },
            new Sys_Lang { LangKey = "sales.role.receipt",       ZhCN = "收款",         ZhTW = "收款",         En = "Receipt",            Ja = "入金先",       Ko = "입금처" },
            new Sys_Lang { LangKey = "sales.role.delivery",      ZhCN = "纳品",         ZhTW = "納品",         En = "Delivery",           Ja = "納品先",       Ko = "납품처" },
            new Sys_Lang { LangKey = "sales.role.creditMgmt",    ZhCN = "信用管理",     ZhTW = "信用管理",     En = "Credit Mgmt",        Ja = "与信管理",     Ko = "신용 관리" },
            new Sys_Lang { LangKey = "sales.role.supplier",      ZhCN = "供应商",       ZhTW = "供應商",       En = "Supplier",           Ja = "発注先",       Ko = "공급사" },
            new Sys_Lang { LangKey = "sales.role.ap",            ZhCN = "应付",         ZhTW = "應付",         En = "Accounts Pay.",      Ja = "買掛先",       Ko = "외상매입처" },
            new Sys_Lang { LangKey = "sales.role.paymentSch",    ZhCN = "付款计划",     ZhTW = "付款計劃",     En = "Payment Sched.",     Ja = "支払予定管理先",Ko = "지급 예정" },
            new Sys_Lang { LangKey = "sales.role.payment",       ZhCN = "付款",         ZhTW = "付款",         En = "Payment",            Ja = "支払先",       Ko = "지급처" },
            new Sys_Lang { LangKey = "sales.role.maker",         ZhCN = "厂商",         ZhTW = "廠商",         En = "Maker",              Ja = "メーカ",       Ko = "제조사" },

            // 单价订正专用 ────
            new Sys_Lang { LangKey = "sales.pc.before",          ZhCN = "变更前",       ZhTW = "變更前",       En = "Before",             Ja = "変更前",       Ko = "변경 전" },
            new Sys_Lang { LangKey = "sales.pc.after",           ZhCN = "变更后",       ZhTW = "變更後",       En = "After",              Ja = "変更後",       Ko = "변경 후" },
            new Sys_Lang { LangKey = "sales.pc.reason",          ZhCN = "变更理由",     ZhTW = "變更理由",     En = "Change Reason",      Ja = "単価変更理由", Ko = "변경 사유" },
            new Sys_Lang { LangKey = "sales.pc.provisional",     ZhCN = "暂定价",       ZhTW = "暫定價",       En = "Provisional",        Ja = "仮単価",       Ko = "잠정가" },
            new Sys_Lang { LangKey = "sales.pc.updateSelected",  ZhCN = "更新选中行",   ZhTW = "更新選取行",   En = "Update Selected",    Ja = "選択行を更新", Ko = "선택 행 업데이트" },

            // 受注一览专用 ────
            new Sys_Lang { LangKey = "sales.order.consignedSale",ZhCN = "代销",         ZhTW = "代銷",         En = "Consigned",          Ja = "預り売上",     Ko = "위탁 매출" },
            new Sys_Lang { LangKey = "sales.order.mcUntransferred",ZhCN = "未转送",     ZhTW = "未轉送",       En = "Not Transferred",    Ja = "mc未転送",     Ko = "미전송" }
        );
        db.SaveChanges();
    }

    // 販売管理菜单 i18n（PA010〜PA150） — 已存在 DB 的补充
    if (!db.Sys_Langs.Any(l => l.LangKey == "nav.200"))
    {
        SeedLangs(
            new Sys_Lang { LangKey = "nav.200", ZhCN = "销售管理(ERP)",      ZhTW = "銷售管理(ERP)",      En = "Sales (ERP)",            Ja = "販売管理(ERP)",           Ko = "판매 관리(ERP)" },
            new Sys_Lang { LangKey = "nav.201", ZhCN = "报价计算单 照会",    ZhTW = "報價計算單 照會",    En = "Estimate Calc Inquiry",  Ja = "見積計算書 照会",         Ko = "견적계산서 조회" },
            new Sys_Lang { LangKey = "nav.202", ZhCN = "报价计算单 登记",    ZhTW = "報價計算單 登記",    En = "Estimate Calc Entry",    Ja = "見積計算書 登録",         Ko = "견적계산서 등록" },
            new Sys_Lang { LangKey = "nav.203", ZhCN = "正式报价单 一览",    ZhTW = "正式報價單 一覽",    En = "Quotation List",         Ja = "御見積書 一覧",           Ko = "견적서 목록" },
            new Sys_Lang { LangKey = "nav.204", ZhCN = "正式报价单 登记",    ZhTW = "正式報價單 登記",    En = "Quotation Entry",        Ja = "御見積書 登録",           Ko = "견적서 등록" },
            new Sys_Lang { LangKey = "nav.205", ZhCN = "产品主数据 一览",    ZhTW = "產品主資料 一覽",    En = "Product Master List",    Ja = "製品マスタ 一覧",         Ko = "제품 마스터 목록" },
            new Sys_Lang { LangKey = "nav.206", ZhCN = "产品主数据 登记",    ZhTW = "產品主資料 登記",    En = "Product Master Entry",   Ja = "製品マスタ 登録",         Ko = "제품 마스터 등록" },
            new Sys_Lang { LangKey = "nav.207", ZhCN = "订单一览查询",       ZhTW = "訂單一覽查詢",       En = "Order Inquiry",          Ja = "受注一覧照会",            Ko = "수주 일람 조회" },
            new Sys_Lang { LangKey = "nav.208", ZhCN = "订单录入",           ZhTW = "訂單錄入",           En = "Order Entry",            Ja = "受注入力",                Ko = "수주 입력" },
            new Sys_Lang { LangKey = "nav.209", ZhCN = "单价订正",           ZhTW = "單價訂正",           En = "Price Correction",       Ja = "単価訂正",                Ko = "단가 수정" },
            new Sys_Lang { LangKey = "nav.210", ZhCN = "FSC 检查清单",       ZhTW = "FSC 檢查清單",       En = "FSC Checklist",          Ja = "FSC チェックシート",      Ko = "FSC 체크시트" },
            new Sys_Lang { LangKey = "nav.211", ZhCN = "交易先主数据 一览",  ZhTW = "交易夥伴主資料 一覽", En = "Business Partner List",  Ja = "取引先マスタ 一覧",       Ko = "거래처 마스터 목록" },
            new Sys_Lang { LangKey = "nav.212", ZhCN = "交易先主数据 登记",  ZhTW = "交易夥伴主資料 登記", En = "Business Partner Entry", Ja = "取引先マスタ 登録",       Ko = "거래처 마스터 등록" },
            new Sys_Lang { LangKey = "nav.213", ZhCN = "纸板单价主数据",     ZhTW = "紙板單價主資料",     En = "Sheet Unit Price",       Ja = "シート単価マスタ",        Ko = "시트 단가 마스터" },
            new Sys_Lang { LangKey = "nav.214", ZhCN = "版型/木型 一览",     ZhTW = "版型/木型 一覽",     En = "Plate/Mold List",        Ja = "版型/木型 一覧",          Ko = "판형/목형 목록" },
            new Sys_Lang { LangKey = "nav.215", ZhCN = "版型/木型 登记",     ZhTW = "版型/木型 登記",     En = "Plate/Mold Entry",       Ja = "版型/木型 登録",          Ko = "판형/목형 등록" }
        );
        db.SaveChanges();
    }

    // 示例字典数据
    if (!db.Sys_DictTypes.Any())
    {
        db.Sys_DictTypes.AddRange(
            new Sys_DictType { TypeCode = "gender", TypeName = "性别", OrderNo = 1 },
            new Sys_DictType { TypeCode = "article_type", TypeName = "文章类型", OrderNo = 2 }
        );
        db.Sys_DictDatas.AddRange(
            new Sys_DictData { TypeCode = "gender", Value = "1", Label = "男", OrderNo = 1 },
            new Sys_DictData { TypeCode = "gender", Value = "2", Label = "女", OrderNo = 2 },
            new Sys_DictData { TypeCode = "article_type", Value = "news", Label = "新闻", OrderNo = 1 },
            new Sys_DictData { TypeCode = "article_type", Value = "tech", Label = "技术", OrderNo = 2 },
            new Sys_DictData { TypeCode = "article_type", Value = "life", Label = "生活", OrderNo = 3 }
        );
        db.SaveChanges();
    }

    // ===== MSBBPA010 見積計算書 主数据种子 =====
    if (!db.MasterBases.Any())
    {
        db.MasterBases.AddRange(
            new MasterBase { BaseCd = "01", BaseName = "岐阜事業所", IsAdminBase = true,  DiscountThreshold = 0.15m, SortOrder = 1 },
            new MasterBase { BaseCd = "02", BaseName = "東京営業所",  IsAdminBase = false, DiscountThreshold = 0.10m, SortOrder = 2 },
            new MasterBase { BaseCd = "03", BaseName = "大阪営業所",  IsAdminBase = false, DiscountThreshold = 0.10m, SortOrder = 3 }
        );
        db.SaveChanges();
    }

    if (!db.MasterStaffs.Any())
    {
        db.MasterStaffs.AddRange(
            new MasterStaff { StaffCd = "1001", StaffName = "山田 太郎",  BaseCd = "01", SortOrder = 1 },
            new MasterStaff { StaffCd = "1002", StaffName = "佐藤 花子",  BaseCd = "01", SortOrder = 2 },
            new MasterStaff { StaffCd = "2001", StaffName = "鈴木 一郎",  BaseCd = "02", SortOrder = 1 },
            new MasterStaff { StaffCd = "3001", StaffName = "田中 美咲",  BaseCd = "03", SortOrder = 1 }
        );
        db.SaveChanges();
    }

    if (!db.MasterGenericCodes.Any())
    {
        db.MasterGenericCodes.AddRange(
            // 受注区分
            new MasterGenericCode { GroupCode = "OrderType", Code = "10", Name = "通常受注", SortOrder = 1 },
            new MasterGenericCode { GroupCode = "OrderType", Code = "20", Name = "サンプル", SortOrder = 2 },
            new MasterGenericCode { GroupCode = "OrderType", Code = "30", Name = "商品",     SortOrder = 3 },

            // 親子区分
            new MasterGenericCode { GroupCode = "ParentChildDiv", Code = "1", Name = "親",     SortOrder = 1 },
            new MasterGenericCode { GroupCode = "ParentChildDiv", Code = "2", Name = "子",     SortOrder = 2 },
            new MasterGenericCode { GroupCode = "ParentChildDiv", Code = "3", Name = "部材",   SortOrder = 3 },

            // FSC 区分
            new MasterGenericCode { GroupCode = "FscDiv", Code = "0", Name = "非対象",           SortOrder = 0 },
            new MasterGenericCode { GroupCode = "FscDiv", Code = "1", Name = "FSC 100%",         SortOrder = 1 },
            new MasterGenericCode { GroupCode = "FscDiv", Code = "2", Name = "FSC MIX",          SortOrder = 2 },

            // 製品区分（大/中/小）
            // ProductCategoryBig = 大分類（独立）
            new MasterGenericCode { GroupCode = "ProductCategoryBig", Code = "A", Name = "段ボール箱", SortOrder = 1 },
            new MasterGenericCode { GroupCode = "ProductCategoryBig", Code = "B", Name = "紙箱",       SortOrder = 2 },
            new MasterGenericCode { GroupCode = "ProductCategoryBig", Code = "C", Name = "トレー",     SortOrder = 3 },

            // ProductCategoryMid = 中分類（Attr1 = 親=大分類 Code）
            new MasterGenericCode { GroupCode = "ProductCategoryMid", Code = "A01", Name = "A式箱",     Attr1 = "A", SortOrder = 1 },
            new MasterGenericCode { GroupCode = "ProductCategoryMid", Code = "A02", Name = "B式箱",     Attr1 = "A", SortOrder = 2 },
            new MasterGenericCode { GroupCode = "ProductCategoryMid", Code = "A03", Name = "ワンタッチ", Attr1 = "A", SortOrder = 3 },
            new MasterGenericCode { GroupCode = "ProductCategoryMid", Code = "B01", Name = "化粧箱",     Attr1 = "B", SortOrder = 1 },
            new MasterGenericCode { GroupCode = "ProductCategoryMid", Code = "B02", Name = "贈答箱",     Attr1 = "B", SortOrder = 2 },
            new MasterGenericCode { GroupCode = "ProductCategoryMid", Code = "C01", Name = "食品トレー", Attr1 = "C", SortOrder = 1 },
            new MasterGenericCode { GroupCode = "ProductCategoryMid", Code = "C02", Name = "工業トレー", Attr1 = "C", SortOrder = 2 },

            // ProductCategorySml = 小分類（Attr1 = 親=中分類 Code）
            new MasterGenericCode { GroupCode = "ProductCategorySml", Code = "A0101", Name = "標準A式",     Attr1 = "A01", SortOrder = 1 },
            new MasterGenericCode { GroupCode = "ProductCategorySml", Code = "A0102", Name = "半差し込み", Attr1 = "A01", SortOrder = 2 },
            new MasterGenericCode { GroupCode = "ProductCategorySml", Code = "A0201", Name = "標準B式",     Attr1 = "A02", SortOrder = 1 },
            new MasterGenericCode { GroupCode = "ProductCategorySml", Code = "A0301", Name = "ワンタッチ底", Attr1 = "A03", SortOrder = 1 },
            new MasterGenericCode { GroupCode = "ProductCategorySml", Code = "B0101", Name = "白色化粧箱", Attr1 = "B01", SortOrder = 1 },
            new MasterGenericCode { GroupCode = "ProductCategorySml", Code = "B0102", Name = "色付化粧箱", Attr1 = "B01", SortOrder = 2 },
            new MasterGenericCode { GroupCode = "ProductCategorySml", Code = "B0201", Name = "贈答化粧箱", Attr1 = "B02", SortOrder = 1 },
            new MasterGenericCode { GroupCode = "ProductCategorySml", Code = "C0101", Name = "浅型トレー", Attr1 = "C01", SortOrder = 1 },
            new MasterGenericCode { GroupCode = "ProductCategorySml", Code = "C0102", Name = "深型トレー", Attr1 = "C01", SortOrder = 2 },
            new MasterGenericCode { GroupCode = "ProductCategorySml", Code = "C0201", Name = "工業標準",   Attr1 = "C02", SortOrder = 1 },

            // シート段
            new MasterGenericCode { GroupCode = "SheetFlute", Code = "E",  Name = "E 段", SortOrder = 1 },
            new MasterGenericCode { GroupCode = "SheetFlute", Code = "B",  Name = "B 段", SortOrder = 2 },
            new MasterGenericCode { GroupCode = "SheetFlute", Code = "C",  Name = "C 段", SortOrder = 3 },
            new MasterGenericCode { GroupCode = "SheetFlute", Code = "BC", Name = "BC 段", SortOrder = 4 },
            new MasterGenericCode { GroupCode = "SheetFlute", Code = "EB", Name = "EB 段", SortOrder = 5 },

            // 単位
            new MasterGenericCode { GroupCode = "Unit", Code = "PCS", Name = "枚", SortOrder = 1 },
            new MasterGenericCode { GroupCode = "Unit", Code = "SET", Name = "セット", SortOrder = 2 },

            // 製品形状1/2
            new MasterGenericCode { GroupCode = "ProductShape1", Code = "01", Name = "A 式", SortOrder = 1 },
            new MasterGenericCode { GroupCode = "ProductShape1", Code = "02", Name = "B 式", SortOrder = 2 },
            new MasterGenericCode { GroupCode = "ProductShape2", Code = "01", Name = "通常",   SortOrder = 1 },
            new MasterGenericCode { GroupCode = "ProductShape2", Code = "02", Name = "効率形状", SortOrder = 2 },

            // 物流区分
            new MasterGenericCode { GroupCode = "DistDiv", Code = "1", Name = "直送", SortOrder = 1 },
            new MasterGenericCode { GroupCode = "DistDiv", Code = "2", Name = "倉庫経由", SortOrder = 2 },

            // M014 印刷（Attr1 = インキ性質区分：0=水性/1=油性）
            new MasterGenericCode { GroupCode = "M014", Code = "0000", Name = "なし",    Attr1 = "0", SortOrder = 0 },
            new MasterGenericCode { GroupCode = "M014", Code = "I001", Name = "オフセット", Attr1 = "1", SortOrder = 1 },
            new MasterGenericCode { GroupCode = "M014", Code = "I002", Name = "グラビア",   Attr1 = "1", SortOrder = 2 },
            new MasterGenericCode { GroupCode = "M014", Code = "I003", Name = "フレマル",   Attr1 = "0", SortOrder = 3 },

            // M038 工程
            new MasterGenericCode { GroupCode = "M038", Code = "0020", Name = "輪転（グラビア）1", SortOrder = 1 },
            new MasterGenericCode { GroupCode = "M038", Code = "0021", Name = "輪転（グラビア）2", SortOrder = 2 },
            new MasterGenericCode { GroupCode = "M038", Code = "0030", Name = "輪転（フレマル）1", SortOrder = 3 },
            new MasterGenericCode { GroupCode = "M038", Code = "0031", Name = "輪転（フレマル）2", SortOrder = 4 },
            new MasterGenericCode { GroupCode = "M038", Code = "0050", Name = "トムソン",          SortOrder = 5 },
            new MasterGenericCode { GroupCode = "M038", Code = "0060", Name = "貼合",              SortOrder = 6 },

            // M067 段成率（%，Num1）
            new MasterGenericCode { GroupCode = "M067", Code = "E",  Name = "E 段成率", Num1 = 1.35m, SortOrder = 1 },
            new MasterGenericCode { GroupCode = "M067", Code = "B",  Name = "B 段成率", Num1 = 1.40m, SortOrder = 2 },
            new MasterGenericCode { GroupCode = "M067", Code = "C",  Name = "C 段成率", Num1 = 1.50m, SortOrder = 3 },
            new MasterGenericCode { GroupCode = "M067", Code = "BC", Name = "BC 段成率", Num1 = 1.45m, SortOrder = 4 },

            // 原紙（示意，Attr1 = 段原紙区分 1/其他；Attr2 = 坪量 g/m²）
            // Paper 原紙（Num1 = 円/m² 単価；Attr2 = 坪量 g/m²）
            new MasterGenericCode { GroupCode = "Paper", Code = "P001", Name = "K220",    Attr1 = "0", Attr2 = "220", Num1 = 32.5m, SortOrder = 1 },
            new MasterGenericCode { GroupCode = "Paper", Code = "P002", Name = "K280",    Attr1 = "0", Attr2 = "280", Num1 = 38.0m, SortOrder = 2 },
            new MasterGenericCode { GroupCode = "Paper", Code = "C001", Name = "中芯 120", Attr1 = "1", Attr2 = "120", Num1 = 22.0m, SortOrder = 3 }
        );
        db.SaveChanges();
    }

    // 幂等补种：如果存在旧的 "ProductCategory" 单层数据，迁移到 3 层级联
    if (db.MasterGenericCodes.Any(x => x.GroupCode == "ProductCategory")
        && !db.MasterGenericCodes.Any(x => x.GroupCode == "ProductCategoryBig"))
    {
        // 删除旧单层
        var legacy = db.MasterGenericCodes.Where(x => x.GroupCode == "ProductCategory").ToList();
        db.MasterGenericCodes.RemoveRange(legacy);

        // 追加 3 层级联
        db.MasterGenericCodes.AddRange(
            new MasterGenericCode { GroupCode = "ProductCategoryBig", Code = "A", Name = "段ボール箱", SortOrder = 1 },
            new MasterGenericCode { GroupCode = "ProductCategoryBig", Code = "B", Name = "紙箱",       SortOrder = 2 },
            new MasterGenericCode { GroupCode = "ProductCategoryBig", Code = "C", Name = "トレー",     SortOrder = 3 },

            new MasterGenericCode { GroupCode = "ProductCategoryMid", Code = "A01", Name = "A式箱",     Attr1 = "A", SortOrder = 1 },
            new MasterGenericCode { GroupCode = "ProductCategoryMid", Code = "A02", Name = "B式箱",     Attr1 = "A", SortOrder = 2 },
            new MasterGenericCode { GroupCode = "ProductCategoryMid", Code = "A03", Name = "ワンタッチ", Attr1 = "A", SortOrder = 3 },
            new MasterGenericCode { GroupCode = "ProductCategoryMid", Code = "B01", Name = "化粧箱",     Attr1 = "B", SortOrder = 1 },
            new MasterGenericCode { GroupCode = "ProductCategoryMid", Code = "B02", Name = "贈答箱",     Attr1 = "B", SortOrder = 2 },
            new MasterGenericCode { GroupCode = "ProductCategoryMid", Code = "C01", Name = "食品トレー", Attr1 = "C", SortOrder = 1 },
            new MasterGenericCode { GroupCode = "ProductCategoryMid", Code = "C02", Name = "工業トレー", Attr1 = "C", SortOrder = 2 },

            new MasterGenericCode { GroupCode = "ProductCategorySml", Code = "A0101", Name = "標準A式",     Attr1 = "A01", SortOrder = 1 },
            new MasterGenericCode { GroupCode = "ProductCategorySml", Code = "A0102", Name = "半差し込み", Attr1 = "A01", SortOrder = 2 },
            new MasterGenericCode { GroupCode = "ProductCategorySml", Code = "A0201", Name = "標準B式",     Attr1 = "A02", SortOrder = 1 },
            new MasterGenericCode { GroupCode = "ProductCategorySml", Code = "A0301", Name = "ワンタッチ底", Attr1 = "A03", SortOrder = 1 },
            new MasterGenericCode { GroupCode = "ProductCategorySml", Code = "B0101", Name = "白色化粧箱", Attr1 = "B01", SortOrder = 1 },
            new MasterGenericCode { GroupCode = "ProductCategorySml", Code = "B0102", Name = "色付化粧箱", Attr1 = "B01", SortOrder = 2 },
            new MasterGenericCode { GroupCode = "ProductCategorySml", Code = "B0201", Name = "贈答化粧箱", Attr1 = "B02", SortOrder = 1 },
            new MasterGenericCode { GroupCode = "ProductCategorySml", Code = "C0101", Name = "浅型トレー", Attr1 = "C01", SortOrder = 1 },
            new MasterGenericCode { GroupCode = "ProductCategorySml", Code = "C0102", Name = "深型トレー", Attr1 = "C01", SortOrder = 2 },
            new MasterGenericCode { GroupCode = "ProductCategorySml", Code = "C0201", Name = "工業標準",   Attr1 = "C02", SortOrder = 1 }
        );
        db.SaveChanges();
    }
}
}

if (databaseInitializationOnly)
{
    app.Logger.LogInformation(
        "Database initialization completed; the one-shot process will exit.");
    return;
}

CP6.WebApi.Health.PlatformHostIdentityEndpoint.MapPlatformHostIdentity(app);
app.UseCors("AllowAll");

// T15 / Gap 2.3 — HTTP リクエスト指標を収集（http_request_duration_seconds 等）。
// UseRouting 後・エンドポイント前に挿入。
app.UseHttpMetrics();

// Process liveness remains available before database admission and tenant authentication.
app.UseHealthChecks(
    "/health/live",
    new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
    {
        Predicate = registration => registration.Tags.Contains("live"),
        ResponseWriter = CP6.WebApi.Health.HealthResponseWriter.WriteAsync
    });

// 路由已匹配。认证、请求校验和授权可能在 MVC 之前结束请求，此时结果过滤器不会执行。
app.Use(static (context, next) =>
{
    if (context.GetEndpoint()?.Metadata.GetMetadata<CP6.WebApi.Controllers.Mes.WorkOrderCandidateNoStoreAttribute>() is not null
        || context.GetEndpoint()?.Metadata.GetMetadata<CP6.WebApi.Controllers.Wms.SpaceAdoptionNoStoreAttribute>() is not null)
    {
        context.Response.OnStarting(static state =>
        {
            ((HttpResponse)state).Headers.CacheControl = "no-store";
            return Task.CompletedTask;
        }, context.Response);
    }
    return next(context);
});

app.UseMiddleware<CP6.WebApi.Middleware.PrivacyRestoreAdmissionMiddlewareV1>();
app.UseAuthentication();

// 章10 多租户：从 JWT tenant_id 解析当前租户写入 ITenantContext（须在 UseAuthentication 之后，User 已解析）。
app.UseMiddleware<CP6.WebApi.Middleware.TenantMiddleware>();

// i18n 优化 P1：请求本地化。culture 来源优先级 = 用户偏好(JWT 'lang' claim) > ?culture= > Cookie > Accept-Language > 默认 ja。
// 必须在 UseAuthentication 之后（读 claim 需 User 已认证），且在 BizExceptionMiddleware 之外（更早），
// 以保证异常上抛被捕获时 culture 仍然有效。
{
    var supportedCultures = new[] { "ja", "zh-CN", "zh-TW", "en", "ko" };
    var locOptions = new Microsoft.AspNetCore.Builder.RequestLocalizationOptions()
        .SetDefaultCulture("ja")
        .AddSupportedCultures(supportedCultures)
        .AddSupportedUICultures(supportedCultures);
    locOptions.RequestCultureProviders.Insert(0, new Microsoft.AspNetCore.Localization.CustomRequestCultureProvider(ctx =>
    {
        var lang = ctx.User?.FindFirst("lang")?.Value;
        return Task.FromResult<Microsoft.AspNetCore.Localization.ProviderCultureResult?>(
            string.IsNullOrEmpty(lang) ? null : new Microsoft.AspNetCore.Localization.ProviderCultureResult(lang));
    }));
    app.UseRequestLocalization(locOptions);
}

// i18n 优化 P1：BizException → 本地化消息（须在 UseRequestLocalization 之后）。
app.UseMiddleware<CP6.WebApi.Middleware.BizExceptionMiddleware>();
app.UseMiddleware<
    CP6.WebApi.Middleware.SpaceDesignProblemDetailsMiddleware>();
app.UseMiddleware<CP6.WebApi.Middleware.SpaceExecutionContextMiddleware>();

// S 类认证加固（T6）：CSRF 双提交校验 + 强制改密拦截。须在 BizExceptionMiddleware 下游
// （抛 BizException 被其捕获本地化）、UseAuthorization 上游、UseAuthentication 已在更上游（User 已填充）。
app.UseMiddleware<CP6.WebApi.Middleware.CsrfMiddleware>();
app.UseMiddleware<CP6.WebApi.Middleware.MustChangePasswordMiddleware>();

app.UseAuthorization();
app.MapControllers();
CP6.WebApi.Configuration.ErpIntegrationConfiguration.MapErpIntegrationEvents(app);
app.MapHealthChecks(
        "/health/ready",
        new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
        {
            Predicate = registration => registration.Tags.Contains("ready"),
            ResponseWriter = CP6.WebApi.Health.HealthResponseWriter.WriteAsync
        })
    .AllowAnonymous();

// SignalR Hub 路由
app.MapGet(
        "/health/release",
        async (
            HttpContext http,
            CP6.Core.EFDbContext.CP6Context db,
            IConfiguration configuration) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var migrations = await db.Database.GetAppliedMigrationsAsync(
                http.RequestAborted);
            var assembly = System.Reflection.Assembly.GetEntryAssembly();
            return Results.Ok(new
            {
                version = configuration["Release:Version"]
                          ?? assembly?.GetName().Version?.ToString()
                          ?? "unknown",
                gitSha = configuration["Release:GitSha"] ?? "unknown",
                apiImageDigest = configuration["Release:ApiImageDigest"] ?? "unknown",
                webImageDigest = configuration["Release:WebImageDigest"] ?? "unknown",
                latestMigration = migrations.LastOrDefault(),
            });
        })
    .AllowAnonymous();

app.MapHub<NotifyHub>("/hubs/notify");
app.MapHub<CP6.WebApi.Hubs.MesHub>("/hubs/mes");
app.MapHub<CP6.WebApi.Hubs.WmsHub>("/hubs/wms");
app.MapHub<CP6.WebApi.Hubs.SpaceHub>("/hubs/space");

// T15 / Gap 2.3 — Prometheus 公開エンドポイント /metrics ＋ ブリッジ業務指標コレクタ起動
app.MapMetrics();   // GET /metrics（Prometheus テキスト形式）
app.Services.GetRequiredService<CP6.WebApi.Observability.BridgeMetricsCollector>().Register();
CP6.WebApi.Observability.SpaceAuditMetricsRegistration.RegisterIfEnabled(
    app.Configuration.GetValue<bool?>(
        "SpaceObservability:MetricsEnabled") ?? true,
    app.Services);
CP6.WebApi.Observability.SpacePublishRecoveryMetricsRegistration
    .RegisterIfEnabled(
        app.Configuration.GetValue<bool?>(
            "SpaceObservability:MetricsEnabled") ?? true,
        app.Services);

app.Run();
