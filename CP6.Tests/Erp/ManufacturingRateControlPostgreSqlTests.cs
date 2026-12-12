using System.Data.Common;
using System.Net;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Fin;
using CP6.Entity.DomainModels.Mes;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private async Task VerifyRegisteredRateReleaseAsync(Harness h, GlActors actors, GlClient maker, GlClient reviewer,
        Guid localCenter, Guid centerRoot, Guid occurrence)
    {
        foreach (var (menu, action) in new[] { ("fin-cost", "view"), ("fin-cost", "rate-draft"), ("fin-cost", "rate-review"),
                     ("fin-cost", "rate-release"), ("erp-product", "query"), ("mes-work-center", "query"),
                     ("mes-process-cost-rate", "query"), ("mes-process-cost-rate", "edit") })
        {
            if (!await (from grant in h.Db.Sys_RoleActions join entry in h.Db.Sys_Menus on grant.MenuId equals entry.MenuId
                where grant.RoleId == 72 && entry.MenuKey == menu && grant.ActionCode == action select grant).AnyAsync())
                await GrantLegacyAuthorityAction(h, menu, action);
        }
        foreach (var resource in new[] { "fin-cost", "product", "mes-work-center", "mes-process-cost-rate" })
        {
            if (!await h.Db.Sys_RoleDataScopes.AnyAsync(row => row.RoleId == 72 && row.ResourceKey == resource))
                h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = resource, ScopeType = 5 });
        }
        await h.Db.SaveChangesAsync();
        var publishedCenter = await maker.Read($"/selection?rootId={centerRoot:D}&purpose=COST_ATTRIBUTION&date={GlBusinessDay:yyyy-MM-dd}");
        var masterVersion = publishedCenter.GetProperty("versionId").GetGuid();
        var centerVersion = Guid.NewGuid();
        var workCenter = new WorkCenter { WgCd = "SIM-WP39", WgName = "隔离模拟工作中心", Creator = "price-owner" };
        h.Db.WorkCenters.Add(workCenter);
        const string productCode = "SIM-WP1139-FM";
        h.Db.ProductMasters.Add(new() { ProductCd = productCode, ItemCd = productCode, Creator = "price-owner" });
        h.Db.ProductProcesses.Add(new() { Id = occurrence, ProductCd = productCode, ProcessCd = "SIM-OP", TaskCd = "1", WgCd = workCenter.WgCd });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();

        var policy = Guid.NewGuid();
        var basis = Guid.NewGuid();
        var until = GlBusinessDay.AddDays(1);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_mfg_v1.center_versions
                (tenant_id,ledger_id,root_id,version_id,version,code,name,valid_from,to_exclusive,approval_id)
            VALUES ({h.Tenant},{actors.Ledger},{localCenter},{centerVersion},1,'SIM-WP39','隔离模拟正式中心',
                {GlBusinessDay},{until},{Guid.NewGuid()});
            INSERT INTO cp6_fin_mfg_v1.rate_center_bindings
                (tenant_id,ledger_id,center_id,center_version_id,master_root_id,master_version_id)
            VALUES ({h.Tenant},{actors.Ledger},{localCenter},{centerVersion},{centerRoot},{masterVersion});
            INSERT INTO cp6_fin_mfg_v1.policies (tenant_id,ledger_id,version_id,approval_id,currency,currency_scale,rounding,
                rate_date_basis,valuation,variance,valid_from)
            VALUES ({h.Tenant},{actors.Ledger},{policy},{Guid.NewGuid()},'CNY',2,'HALF_UP','ACTUAL_INTERVAL_SEGMENTS',
                'STANDARD_OUTPUT_WITH_VARIANCE','VAR_TO_EXPENSE',{GlBusinessDay});
            INSERT INTO cp6_fin_mfg_v1.rate_bases (tenant_id,ledger_id,id,policy_version_id,approval_id,work_center_id,operation_id,valid_from)
            VALUES ({h.Tenant},{actors.Ledger},{basis},{policy},{Guid.NewGuid()},{workCenter.Id},{occurrence},{GlBusinessDay});
            INSERT INTO cp6_fin_mfg_v1.qualifications (tenant_id,ledger_id,subject_id,action,qualification_id,expires_at)
            VALUES ({h.Tenant},{actors.Ledger},{actors.Checker},'rate-review',{Guid.NewGuid()},clock_timestamp()+interval '1 day'),
                   ({h.Tenant},{actors.Ledger},{actors.Checker},'rate-release',{Guid.NewGuid()},clock_timestamp()+interval '1 day');
            INSERT INTO cp6_fin_gl_v1.use_registrations(tenant_id,ledger_id,id,consumer_owner,service_type,purpose,
                journal_prefix,result_contract,revision,enabled)
            VALUES ({h.Tenant},{actors.Ledger},{Guid.NewGuid()},'Finance Costing',{typeof(ManufacturingRateOwnerV1).FullName},'COST_ATTRIBUTION',
                {ManufacturingRateOwnerV1.RateAdoptionJournal},{ManufacturingRateOwnerV1.RateAdoptionContract},1,true);
            """);
        var selection = await maker.Read("api/fin/cost/v1/selections?kind=COST_CENTER");
        var center = ReadLocator(Assert.Single(selection.GetProperty("masters").EnumerateArray()));
        Assert.Equal((localCenter, centerVersion), (center.RootId, center.VersionId));
        const string path = "api/fin/cost/v1/rates";
        var input = new ManufacturingRateDraftV1(workCenter.Id, occurrence, center, policy, basis, "1.25", "2.5", GlBusinessDay, until);
        var command = new ManufacturingRateDraftCommandV1(Guid.NewGuid(), null, "CNY", input);
        var draft = await maker.Write(path, command, HttpStatusCode.Created);
        var id = draft.GetProperty("rateId").GetGuid();
        await maker.Write($"{path}/{id:D}/submit", new ManufacturingRateStepCommandV1(Guid.NewGuid(), 1, "隔离模拟送审"));
        await reviewer.Write($"{path}/{id:D}/review", new ManufacturingRateStepCommandV1(Guid.NewGuid(), 2, "隔离模拟专业批准"));
        var preview = await reviewer.Write($"{path}/{id:D}/release-preview", new ManufacturingRateTransitionV1(3));
        var apply = new ManufacturingRateActionCommandV1(Guid.NewGuid(), "PUBLISH", 3,
            preview.GetProperty("token").GetGuid(), preview.GetProperty("controlRevision").GetInt64(), null);
        var released = await reviewer.Write($"{path}/{id:D}/actions", apply);
        Assert.Equal("RELEASED", released.GetProperty("state").GetString());
        Assert.Equal(new long[] { 1, 1, 1, 1 }, await UseCounts(h));
        Assert.True(await h.Db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT 1 FROM cp6_fin_gl_v1.use_results r
                JOIN cp6_fin_gl_v1.use_receipts receipt USING(tenant_id,ledger_id,id,uow)
                WHERE r.tenant_id={h.Tenant} AND r.ledger_id={actors.Ledger} AND r.operation_id={apply.CommandId}
                  AND r.object_id={id} AND r.journal_owner={ManufacturingRateOwnerV1.RateAdoptionJournal + actors.Ledger.ToString("N")}
                  AND jsonb_array_length(jsonb_extract_path(receipt.body::jsonb,'items','0','dependencyProof','ancestors'))=3) AS "Value"
            """).SingleAsync());
        Assert.True(JsonElement.DeepEquals(released, await reviewer.Write($"{path}/{id:D}/actions", apply)));
        Assert.Equal(new long[] { 1, 1, 1, 1 }, await UseCounts(h));
        Assert.Equal(1, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_fin_mfg_v1.rate_notices
            WHERE tenant_id={h.Tenant} AND ledger_id={actors.Ledger} AND command_id={apply.CommandId}
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public Task WP1139_rate_publication_original_key_controls_and_occurrence_amounts() =>
        ExerciseManufacturingRatePublication();

    private async Task ExerciseManufacturingRatePublication(
        Func<Harness, AuthenticationApiProcess, Guid, Guid, Guid, Guid, Task>? verifyReleasedZero = null)
    {
        var commitFault = new CommitFault();
        var serialization = new RateSerializationFault();
        await using var h = await Seed(commitFault, serialization);
        var number = await SeedNativeCostCollect(h);
        await GrantNativeCostCollect(h);
        foreach (var action in new[] { "view", "rate-draft", "rate-review", "rate-release" })
            await GrantLegacyAuthorityAction(h, "fin-cost", action);
        await GrantLegacyAuthorityAction(h, "mes-production-result", "query");
        await GrantLegacyAuthorityAction(h, "mes-machine", "query");
        foreach (var resource in new[] { OperationsOwnerV1.Mes, OperationsOwnerV1.Production, OperationsOwnerV1.Machine })
        {
            var grant = h.Db.Sys_RoleDataScopes.Where(row => row.RoleId == 72 && row.ResourceKey == resource);
            if (await grant.ExecuteUpdateAsync(update => update.SetProperty(row => row.ScopeType, 5)) == 0)
                h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = resource, ScopeType = 5 });
        }
        await h.Db.SaveChangesAsync();

        var fixtureCredential = "W39!" + Guid.NewGuid().ToString("N");
        var reviewer = NewOperator("wp1139-reviewer");
        var publisher = NewOperator("wp1139-publisher");
        reviewer.Password = publisher.Password = BCrypt.Net.BCrypt.HashPassword(fixtureCredential);
        var center = new CostCenter { Code = "SIM-39", Name = "隔离模拟成本中心", Type = CostCenterType.Process };
        h.Db.Sys_Users.AddRange(reviewer, publisher);
        h.Db.CostCenters.Add(center);
        h.Db.Machines.Add(new Machine { MachineCd = "SIM-39-M", MachineName = "隔离模拟设备", WgCd = "W686-A", Creator = "price-owner" });
        await h.Db.SaveChangesAsync();
        await h.Db.WorkOrderProcesses.Where(row => row.WorkOrderNo == number && row.ProcessCd == "PACK").ExecuteDeleteAsync();
        var order = await h.Db.WorkOrders.AsNoTracking().SingleAsync(row => row.WorkOrderNo == number);
        var print = await h.Db.ProductProcesses.AsNoTracking().SingleAsync(row => row.ProductCd == order.ProductCd && row.ProcessCd == "PRINT");
        var workCenter = await h.Db.WorkCenters.AsNoTracking().SingleAsync(row => row.WgCd == "W686-A");
        await h.Db.WorkCenters.Where(row => row.Id == workCenter.Id)
            .ExecuteUpdateAsync(change => change.SetProperty(row => row.Creator, "sim-wp1139-other-owner"));
        h.Db.ProductionResults.Add(new ProductionResult
        {
            WorkOrderNo = number, ProcessCd = print.ProcessCd, TaskCd = print.TaskCd, ResultNo = "SIM-WP1139-1",
            OperatorCd = "SIM-39-P", MachineCd = "SIM-39-M", Creator = "price-owner", ResultType = 4,
            ActualStartTime = new DateTime(2026, 6, 30, 23, 0, 0), ActualEndTime = new DateTime(2026, 7, 1, 2, 0, 0),
        });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();

        var ledger = Guid.NewGuid();
        var centerVersion = Guid.NewGuid();
        var policy = Guid.NewGuid();
        var basis = Guid.NewGuid();
        var basisWithoutZero = Guid.NewGuid();
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_mfg_v1.ledgers (tenant_id,id,environment_id,mode,legal_entity_key,ledger_key,currency,business_date)
            VALUES ({h.Tenant},{ledger},'wp1139-simulated','REAL','SIM-LE','SIM-BOOK','CNY','2026-06-30');
            INSERT INTO cp6_fin_mfg_v1.members (tenant_id,ledger_id,subject_id)
            VALUES ({h.Tenant},{ledger},{h.User}),({h.Tenant},{ledger},{reviewer.Id}),({h.Tenant},{ledger},{publisher.Id});
            INSERT INTO cp6_fin_mfg_v1.center_versions (tenant_id,ledger_id,root_id,version_id,version,code,name,valid_from,approval_id)
            VALUES ({h.Tenant},{ledger},{center.Id},{centerVersion},1,'SIM-39','隔离模拟批准中心','2026-01-01',{Guid.NewGuid()});
            INSERT INTO cp6_fin_mfg_v1.policies (tenant_id,ledger_id,version_id,approval_id,currency,currency_scale,rounding,
                rate_date_basis,valuation,variance,valid_from,allow_zero_rate)
            VALUES ({h.Tenant},{ledger},{policy},{Guid.NewGuid()},'CNY',2,'HALF_UP','ACTUAL_INTERVAL_SEGMENTS',
                'STANDARD_OUTPUT_WITH_VARIANCE','VAR_TO_EXPENSE','2026-01-01',true);
            INSERT INTO cp6_fin_mfg_v1.rate_bases (tenant_id,ledger_id,id,policy_version_id,approval_id,work_center_id,
                operation_id,valid_from,zero_evidenced)
            VALUES ({h.Tenant},{ledger},{basis},{policy},{Guid.NewGuid()},{workCenter.Id},{print.Id},'2026-01-01',true),
                   ({h.Tenant},{ledger},{basisWithoutZero},{policy},{Guid.NewGuid()},{workCenter.Id},{print.Id},'2026-01-01',false);
            INSERT INTO cp6_fin_mfg_v1.qualifications (tenant_id,ledger_id,subject_id,action,qualification_id,expires_at)
            VALUES ({h.Tenant},{ledger},{reviewer.Id},'rate-review',{Guid.NewGuid()},clock_timestamp()+interval '1 day'),
                   ({h.Tenant},{ledger},{publisher.Id},'rate-release',{Guid.NewGuid()},clock_timestamp()+interval '1 day');
            INSERT INTO cp6_fin_mfg_v1.work_orders (tenant_id,work_order_id,ledger_id)
            VALUES ({h.Tenant},{order.Id},{ledger});
            """);

        var environment = new Dictionary<string, string>(IamUserAssignmentsPostgreSqlTests.IdentityEnvironment(h.Tenant))
        {
            ["FinanceCosting__EnvironmentId"] = "wp1139-simulated",
            ["StockFinBridge__Enabled"] = "false",
        };
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, environment);
        var maker = await Login(host, h);
        var checker = await Login(host, reviewer.UserName, fixtureCredential, h.Tenant.ToString("N"));
        var releaser = await Login(host, publisher.UserName, fixtureCredential, h.Tenant.ToString("N"));
        var makerContext = await SelectContext(maker);
        var checkerContext = await SelectContext(checker);
        var releaserContext = await SelectContext(releaser);
        const string path = "/api/fin/cost/v1/rates";
        using var choices = await Call(maker, HttpMethod.Get, "/api/fin/cost/v1/selections?kind=COST_CENTER", HttpStatusCode.OK, makerContext);
        var centerSelection = ReadLocator(Assert.Single(choices.RootElement.GetProperty("masters").EnumerateArray()));
        using var rateChoices = await Call(maker, HttpMethod.Get, "/api/fin/cost/v1/selections?kind=RATE", HttpStatusCode.OK, makerContext);
        Assert.Contains(rateChoices.RootElement.GetProperty("choices").EnumerateArray(), row =>
            row.GetProperty("operationId").GetGuid() == print.Id && row.GetProperty("id").GetGuid() == basis);
        var firstInput = new ManufacturingRateDraftV1(workCenter.Id, print.Id, centerSelection, policy, basis,
            "12.50", "7", new(2026, 6, 1), new(2026, 7, 1));
        var deniedZero = new ManufacturingRateDraftCommandV1(Guid.NewGuid(), null, "CNY",
            firstInput with { BasisId = basisWithoutZero, LaborRate = "0" });
        using (var invalid = await Call(maker, HttpMethod.Post, path, HttpStatusCode.UnprocessableEntity, makerContext, deniedZero))
            Assert.Contains("APPROVED_RATE_BASIS_REQUIRED", invalid.RootElement.ToString());
        var draft = new ManufacturingRateDraftCommandV1(Guid.NewGuid(), null, "CNY", firstInput);
        var collection = $"/api/fin/cost/{number}/collect";
        var workStep = h.Db.WorkOrderProcesses.Where(row => row.WorkOrderNo == number);
        using (var missing = await Call(maker, HttpMethod.Post, collection, HttpStatusCode.Conflict, body: new { }))
            Assert.Contains("PUBLISHED_RATE_UNAVAILABLE", missing.RootElement.GetRawText());
        await workStep.ExecuteUpdateAsync(change => change.SetProperty(row => row.WgCd, "MISS-1139"));
        var missingCenter = await Send(maker, HttpMethod.Post, collection, HttpStatusCode.NotFound, body: new { });
        await workStep.ExecuteUpdateAsync(change => change.SetProperty(row => row.WgCd, workCenter.WgCd));
        await SetResourceScope(1);
        Assert.Equal(missingCenter, await Send(maker, HttpMethod.Post, collection, HttpStatusCode.NotFound, body: new { }));
        await SetResourceScope(5);
        using (await Call(checker, HttpMethod.Post, path, HttpStatusCode.NotFound, checkerContext, draft)) { }
        using (await Call(maker, HttpMethod.Post, "/api/fin/cost/owner-v1/rates", HttpStatusCode.BadRequest, makerContext, draft)) { }
        var catalog = new AuthorizationCatalogStoreV1();
        foreach (var resource in new[] { OperationsOwnerV1.FinCost, OperationsOwnerV1.ProcessCostRate, OperationsOwnerV1.Product,
                     OperationsOwnerV1.WorkCenter })
        {
            catalog.RegisterScope(resource, resource, [1, 2, 3, 4, 5], 1);
            catalog.RegisterFields(resource, resource == OperationsOwnerV1.ProcessCostRate
                ? [new("LaborRate", "人工费率"), new("OverheadRate", "制造费率")] : []);
        }
        catalog.Seal();
        var native = new OperationsOwnerV1(h.Db, new OperationsHttp { HttpContext = h.Http }, _ => Task.FromResult(h.User), catalog.Capture);
        var rateOwner = new ManufacturingRateOwnerV1(h.Db, native, new ManufacturingFinanceScopeV1(h.Db, "wp1139-simulated"));
        commitFault.Armed = true;
        serialization.Armed = true;
        var unknown = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => rateOwner.CreateVersionAsync(makerContext, null, draft, default));
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN", unknown.Message);
        Assert.Equal(1, serialization.Injected);
        using var reply = await Call(maker, HttpMethod.Post, path, HttpStatusCode.Created, makerContext, draft);
        var first = reply.RootElement.GetProperty("rateId").GetGuid();
        using (var response = await Call(maker, HttpMethod.Get, $"{path}?search={first:D}", HttpStatusCode.OK, makerContext))
        {
            var listed = Assert.Single(response.RootElement.GetProperty("versions").EnumerateArray());
            Assert.Equal(first, listed.GetProperty("rateId").GetGuid());
            Assert.True(listed.GetProperty("managed").GetBoolean());
            Assert.True(listed.GetProperty("isCurrent").GetBoolean());
            Assert.Equal("SUSPENDED", listed.GetProperty("controlState").GetString());
        }
        using (var replay = await Call(maker, HttpMethod.Post, path, HttpStatusCode.Created, makerContext, draft))
            Assert.True(JsonElement.DeepEquals(reply.RootElement, replay.RootElement));
        using (var original = await Call(maker, HttpMethod.Get, $"{path}/commands/{draft.CommandId:D}",
            HttpStatusCode.OK, makerContext))
            Assert.True(JsonElement.DeepEquals(reply.RootElement, original.RootElement));
        h.Db.Sys_RoleFieldPerms.Add(new() { RoleId = 72, ResourceKey = "mes-process-cost-rate", FieldName = "LaborRate", Access = 3 });
        await h.Db.SaveChangesAsync();
        using (var invisible = await Call(maker, HttpMethod.Get, $"{path}/commands/{draft.CommandId:D}",
            HttpStatusCode.NotFound, makerContext))
        using (var absent = await Call(maker, HttpMethod.Get, $"{path}/commands/{Guid.NewGuid():D}",
            HttpStatusCode.NotFound, makerContext))
            Assert.Equal(absent.RootElement.GetRawText(), invisible.RootElement.GetRawText());
        await h.Db.Sys_RoleFieldPerms.Where(row => row.RoleId == 72 && row.ResourceKey == "mes-process-cost-rate"
            && row.FieldName == "LaborRate" && row.Access == 3).ExecuteDeleteAsync();
        h.Db.ChangeTracker.Clear();
        using (var conflict = await Call(maker, HttpMethod.Post, path, HttpStatusCode.Conflict, makerContext,
            draft with { Draft = firstInput with { LaborRate = "12.51" } }))
            Assert.Contains("COMMAND_IDENTITY_CONFLICT", conflict.RootElement.ToString());
        using (var duplicate = await Call(maker, HttpMethod.Post, path, HttpStatusCode.Conflict, makerContext,
            draft with { CommandId = Guid.NewGuid() }))
            Assert.Contains("RATE_ROOT_ALREADY_EXISTS", duplicate.RootElement.ToString());
        Assert.Equal(1, await new ManufacturingRateStoreV1(h.Db).Versions(ledger).CountAsync());

        await Approve(first);
        await Publish(first);
        // 估算参加者以同一真实费率原件和普通读门读取有小数的准确版本。
        var estimateRevision = (await new ManufacturingRateStoreV1(h.Db).RateAsync(ledger, first, default)).Revision;
        Task<ManufacturingRateOwnerV1.EstimateRate> EstimateRead(Guid rateId) =>
            native.ExecuteAsync(OperationsOwnerV1.FinCost, "view", false, (access, token) =>
                rateOwner.ReadForEstimate(access, "SIM-LE", rateId, estimateRevision,
                    new(2026, 6, 30), "PERSON_HOUR", makerContext, true, token));
        var estimateRate = await EstimateRead(first);
        Assert.Equal("12.5", estimateRate.Amount);
        Assert.Equal(estimateRevision.ToString(), estimateRate.Reference.Version);
        Assert.Equal(first.ToString("D"), estimateRate.Reference.Id);
        Assert.Equal("CNY", estimateRate.Currency);
        await SetResourceScope(1);
        var hiddenEstimateRate = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => EstimateRead(first));
        var absentEstimateRate = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => EstimateRead(Guid.NewGuid()));
        Assert.Equal((404, absentEstimateRate.Message), (hiddenEstimateRate.Status, hiddenEstimateRate.Message));
        Assert.Equal(missingCenter, await Send(maker, HttpMethod.Post, collection, HttpStatusCode.NotFound, body: new { }));
        Assert.Equal(
            await Send(maker, HttpMethod.Get, $"{path}/{Guid.NewGuid():D}", HttpStatusCode.NotFound, makerContext),
            await Send(maker, HttpMethod.Get, $"{path}/{first:D}", HttpStatusCode.NotFound, makerContext));
        using (var response = await Call(maker, HttpMethod.Get, $"{path}?search={first:D}", HttpStatusCode.OK, makerContext))
            Assert.Empty(response.RootElement.GetProperty("versions").EnumerateArray());
        await SetResourceScope(5);
        using (var missing = await Call(maker, HttpMethod.Post, collection, HttpStatusCode.Conflict, body: new { laborStd = 123, overheadStd = 456 }))
            Assert.Contains("PUBLISHED_RATE_UNAVAILABLE", missing.RootElement.ToString());
        Assert.False(await h.Db.CostSheets.AnyAsync());
        await h.Db.WorkOrderMaterials.Where(row => row.WorkOrderNo == number).ExecuteDeleteAsync();

        var zeroDraft = new ManufacturingRateDraftCommandV1(Guid.NewGuid(), first, "CNY",
            firstInput with { From = new(2026, 7, 1), ToExclusive = null, LaborRate = "0", OverheadRate = "4.5" });
        using var revised = await Call(maker, HttpMethod.Post, $"{path}/{first:D}/revisions", HttpStatusCode.OK, makerContext, zeroDraft);
        var second = revised.RootElement.GetProperty("rateId").GetGuid();
        await Approve(second);
        await Publish(second);
        if (verifyReleasedZero is not null)
        {
            await verifyReleasedZero(h, host, ledger, policy, basis, second);
            return;
        }
        using (await Call(maker, HttpMethod.Post, collection, HttpStatusCode.OK, body: new { })) { }
        var cost = await h.Db.CostSheets.AsNoTracking().SingleAsync();
        Assert.Equal((12.50m, 16m, 0m, 0m), (cost.LaborActual, cost.OverheadActual, cost.LaborStandard, cost.OverheadStandard));
        var frozen = await ReadW689Basis(h, cost.Id, 1);
        using (var adopted = JsonDocument.Parse(frozen))
        {
            var charges = adopted.RootElement.GetProperty("OccurrenceCharges").EnumerateArray().ToArray();
            Assert.Equal(4, charges.Length);
            Assert.Equal(new[] { 1m, 2m }, charges.Where(row => row.GetProperty("Unit").GetString() == "PERSON_HOUR")
                .Select(row => row.GetProperty("Hours").GetDecimal()));
            Assert.Contains(charges, row => row.GetProperty("RateId").GetGuid() == second && row.GetProperty("Rate").GetDecimal() == 0);
        }

        using var detail = await Call(releaser, HttpMethod.Get, $"{path}/{second:D}", HttpStatusCode.OK, releaserContext);
        var controlRevision = detail.RootElement.GetProperty("controlRevision").GetInt64();
        var suspend = new ManufacturingRateActionCommandV1(Guid.NewGuid(), "SUSPEND", 4, null, controlRevision, "隔离模拟停用");
        using (await Call(releaser, HttpMethod.Post, $"{path}/{second:D}/actions", HttpStatusCode.OK, releaserContext, suspend)) { }
        using (var unavailable = await Call(maker, HttpMethod.Post, collection, HttpStatusCode.Conflict, body: new { }))
            Assert.Contains("PUBLISHED_RATE_UNAVAILABLE", unavailable.RootElement.ToString());
        await SetResourceScope(1);
        Assert.Equal(missingCenter, await Send(maker, HttpMethod.Post, collection, HttpStatusCode.NotFound, body: new { }));
        Assert.Equal(
            await Send(maker, HttpMethod.Get, $"{path}/commands/{Guid.NewGuid():D}", HttpStatusCode.NotFound, makerContext),
            await Send(maker, HttpMethod.Get, $"{path}/commands/{draft.CommandId:D}", HttpStatusCode.NotFound, makerContext));
        await SetResourceScope(5);
        Assert.Equal(frozen, await ReadW689Basis(h, cost.Id, 1));

        var replacement = zeroDraft with { CommandId = Guid.NewGuid(), PreviousRateId = second,
            Draft = zeroDraft.Draft with { LaborRate = "1" } };
        using var replaced = await Call(maker, HttpMethod.Post, $"{path}/{second:D}/revisions", HttpStatusCode.OK, makerContext, replacement);
        var third = replaced.RootElement.GetProperty("rateId").GetGuid();
        await Approve(third);
        await Publish(third);
        Assert.Equal(frozen, await ReadW689Basis(h, cost.Id, 1));
        using var thirdDetail = await Call(releaser, HttpMethod.Get, $"{path}/{third:D}", HttpStatusCode.OK, releaserContext);
        Assert.Equal("SUSPENDED", thirdDetail.RootElement.GetProperty("controlState").GetString());
        var activate = new ManufacturingRateActionCommandV1(Guid.NewGuid(), "ACTIVATE", 4, null,
            thirdDetail.RootElement.GetProperty("controlRevision").GetInt64(), "隔离模拟启用");
        using (await Call(releaser, HttpMethod.Post, $"{path}/{third:D}/actions", HttpStatusCode.OK, releaserContext, activate)) { }
        using (await Call(maker, HttpMethod.Post, collection, HttpStatusCode.OK, body: new { })) { }
        Assert.Equal(14.50m, (await h.Db.CostSheets.AsNoTracking().SingleAsync()).LaborActual);
        Assert.Equal(frozen, await ReadW689Basis(h, cost.Id, 1));

        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_gl_v1.books(tenant_id,ledger_id,scheme,basis_key,roles,currencies,professional_available,policy_from)
            VALUES ({h.Tenant},{ledger},'CN-GAAP','SIM-WP1139',ARRAY['EXPENSE'],ARRAY['CNY'],true,'2026-06-30');
            INSERT INTO cp6_fin_gl_v1.use_registrations(tenant_id,ledger_id,id,consumer_owner,service_type,purpose,
                journal_prefix,result_contract,revision,enabled)
            VALUES ({h.Tenant},{ledger},{Guid.NewGuid()},'Finance Costing',{typeof(ManufacturingRateOwnerV1).FullName},'COST_ATTRIBUTION',
                {ManufacturingRateOwnerV1.RateAdoptionJournal},{ManufacturingRateOwnerV1.RateAdoptionContract},1,true);
            """);
        using (var required = await Call(maker, HttpMethod.Post, collection, HttpStatusCode.Conflict, body: new { }))
            Assert.Contains("COST_CENTER_CONSUMER_COMMAND_REQUIRED", required.RootElement.ToString());
        using (var required = await Call(checker, HttpMethod.Post, collection, HttpStatusCode.Conflict, body: new { }))
            Assert.Contains("COST_CENTER_CONSUMER_COMMAND_REQUIRED", required.RootElement.ToString());
        using var checkerChoices = await Call(checker, HttpMethod.Get, "/api/fin/cost/v1/selections?kind=COST_CENTER",
            HttpStatusCode.OK, checkerContext);
        var checkerCenter = ReadLocator(Assert.Single(checkerChoices.RootElement.GetProperty("masters").EnumerateArray()));
        var hiddenDraft = replacement with
        {
            CommandId = Guid.NewGuid(), PreviousRateId = third, Draft = replacement.Draft with { CostCenter = checkerCenter },
        };
        using var hiddenVersion = await Call(checker, HttpMethod.Post, $"{path}/{third:D}/revisions", HttpStatusCode.OK,
            checkerContext, hiddenDraft);
        var hiddenId = hiddenVersion.RootElement.GetProperty("rateId").GetGuid();
        var granted = h.Db.Sys_RoleDataScopes.Where(row => row.RoleId == 72 && row.ResourceKey == "mes-process-cost-rate");
        Assert.Equal(1, await granted.ExecuteUpdateAsync(update => update.SetProperty(row => row.ScopeType, 1)));
        using (var history = await Call(maker, HttpMethod.Get, $"{path}?search={third:D}", HttpStatusCode.OK, makerContext))
        {
            var listed = Assert.Single(history.RootElement.GetProperty("versions").EnumerateArray());
            Assert.False(listed.GetProperty("managed").GetBoolean());
            Assert.False(listed.GetProperty("isCurrent").GetBoolean());
            Assert.Equal(JsonValueKind.Null, listed.GetProperty("controlState").ValueKind);
            Assert.Equal(JsonValueKind.Null, listed.GetProperty("controlRevision").ValueKind);
        }
        using (var hidden = await Call(maker, HttpMethod.Get, $"{path}?search={hiddenId:D}", HttpStatusCode.OK, makerContext))
            Assert.Empty(hidden.RootElement.GetProperty("versions").EnumerateArray());
        foreach (var actor in new[] { checker, maker })
            Assert.Equal(missingCenter, await Send(actor, HttpMethod.Post, collection, HttpStatusCode.NotFound, body: new { }));
        Assert.Equal(frozen, await ReadW689Basis(h, cost.Id, 1));

        Task<int> SetResourceScope(int type) => h.Db.Sys_RoleDataScopes
            .Where(row => row.RoleId == 72 && row.ResourceKey == "mes-work-center")
            .ExecuteUpdateAsync(change => change.SetProperty(row => row.ScopeType, type));

        async Task<Guid> SelectContext(Dictionary<string, string> cookies)
        {
            using var response = await Call(cookies, HttpMethod.Get,
                "/api/fin/cost/v1/options?legalEntityKey=SIM-LE&ledgerKey=SIM-BOOK", HttpStatusCode.OK);
            return response.RootElement.GetProperty("contextToken").GetGuid();
        }

        async Task Approve(Guid id)
        {
            using (await Call(maker, HttpMethod.Post, $"{path}/{id:D}/submit", HttpStatusCode.OK, makerContext,
                new ManufacturingRateStepCommandV1(Guid.NewGuid(), 1, "隔离模拟送审"))) { }
            using (var self = await Call(maker, HttpMethod.Post, $"{path}/{id:D}/review", HttpStatusCode.Forbidden, makerContext,
                new ManufacturingRateStepCommandV1(Guid.NewGuid(), 2, "隔离模拟同人复核")))
                Assert.Contains("RATE_REVIEW_INDEPENDENCE_REQUIRED", self.RootElement.ToString());
            using (await Call(checker, HttpMethod.Post, $"{path}/{id:D}/review", HttpStatusCode.OK, checkerContext,
                new ManufacturingRateStepCommandV1(Guid.NewGuid(), 2, "隔离模拟专业批准"))) { }
        }

        async Task Publish(Guid id)
        {
            using var preview = await Call(releaser, HttpMethod.Post, $"{path}/{id:D}/release-preview", HttpStatusCode.OK,
                releaserContext, new ManufacturingRateTransitionV1(3));
            var token = preview.RootElement.GetProperty("token").GetGuid();
            var control = preview.RootElement.GetProperty("controlRevision").GetInt64();
            if (id != first)
                Assert.Equal(2, preview.RootElement.GetProperty("after").GetArrayLength());
            var apply = new ManufacturingRateActionCommandV1(Guid.NewGuid(), "PUBLISH", 3, token, control, null);
            using (await Call(releaser, HttpMethod.Post, $"{path}/{id:D}/actions", HttpStatusCode.OK, releaserContext, apply)) { }
        }

        async Task<JsonDocument> Call(Dictionary<string, string> cookies, HttpMethod method, string target,
            HttpStatusCode expected, Guid? context = null, object? body = null)
            => JsonDocument.Parse(await Send(cookies, method, target, expected, context, body));

        async Task<byte[]> Send(Dictionary<string, string> cookies, HttpMethod method, string target,
            HttpStatusCode expected, Guid? context = null, object? body = null)
        {
            using var request = OperationsRequest(cookies, method, target, body);
            if (context is Guid value)
                request.Headers.Add("X-Finance-Context", value.ToString("D"));
            using var response = await host.Send(request);
            var content = await response.Content.ReadAsByteArrayAsync();
            Assert.True(response.StatusCode == expected, $"{target}: {(int)response.StatusCode} {System.Text.Encoding.UTF8.GetString(content)}");
            return content;
        }
    }

    private sealed class RateSerializationFault : DbCommandInterceptor
    {
        internal bool Armed { get; set; }
        internal int Injected { get; private set; }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
        {
            if (!Armed || !command.CommandText.Contains("INSERT INTO cp6_fin_mfg_v1.finance_command_bindings", StringComparison.Ordinal))
                return result;
            Armed = false;
            Injected++;
            await using var failure = command.Connection!.CreateCommand();
            failure.Transaction = command.Transaction;
            failure.CommandText = "DO $$ BEGIN RAISE EXCEPTION '隔离模拟事务冲突' USING ERRCODE='40001'; END $$;";
            await failure.ExecuteNonQueryAsync(ct);
            return result;
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1139_first_rate_root_unique_natural_key_waits_for_other_postgresql_connection()
    {
        await using var h = await Seed();
        var ledger = Guid.NewGuid();
        var center = Guid.NewGuid();
        var version = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var workCenter = Guid.NewGuid();
        var policy = Guid.NewGuid();
        var basis = Guid.NewGuid();
        h.Db.CostCenters.Add(new() { Id = center, Code = "SIM-ROOT-39", Name = "隔离模拟中心", Type = CostCenterType.Process });
        await h.Db.SaveChangesAsync();
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_mfg_v1.ledgers (tenant_id,id,environment_id,mode,legal_entity_key,ledger_key,currency,business_date)
            VALUES ({h.Tenant},{ledger},'wp1139-simulated','REAL','SIM-LE','SIM-BOOK','CNY','2026-06-30');
            INSERT INTO cp6_fin_mfg_v1.center_versions (tenant_id,ledger_id,root_id,version_id,version,code,name,valid_from,approval_id)
            VALUES ({h.Tenant},{ledger},{center},{version},1,'SIM-39','隔离模拟中心','2026-01-01',{Guid.NewGuid()});
            INSERT INTO cp6_fin_mfg_v1.policies (tenant_id,ledger_id,version_id,approval_id,currency,currency_scale,rounding,
                rate_date_basis,valuation,variance,valid_from)
            VALUES ({h.Tenant},{ledger},{policy},{Guid.NewGuid()},'CNY',2,'HALF_UP','ACTUAL_INTERVAL_SEGMENTS',
                'STANDARD_OUTPUT_WITH_VARIANCE','VAR_TO_EXPENSE','2026-01-01');
            INSERT INTO cp6_fin_mfg_v1.rate_bases (tenant_id,ledger_id,id,policy_version_id,approval_id,work_center_id,operation_id,valid_from)
            VALUES ({h.Tenant},{ledger},{basis},{policy},{Guid.NewGuid()},{workCenter},{operation},'2026-01-01');
            """);
        var tenant = new TenantContext { CurrentTenantId = h.Tenant };
        await using var first = server.Context(tenant);
        await using var second = server.Context(tenant);
        await using var firstTx = await first.Database.BeginTransactionAsync();
        await using var secondTx = await second.Database.BeginTransactionAsync();
        var firstPid = ((NpgsqlConnection)first.Database.GetDbConnection()).ProcessID;
        var secondPid = ((NpgsqlConnection)second.Database.GetDbConnection()).ProcessID;
        Assert.NotEqual(firstPid, secondPid);
        var winner = Row();
        Assert.True(await new ManufacturingRateStoreV1(first).ReserveManagedAsync(ledger, winner, null, default));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var blocked = new ManufacturingRateStoreV1(second).ReserveManagedAsync(ledger, Row(), null, timeout.Token);
        while (!await h.Db.Database.SqlQuery<bool>($"SELECT {firstPid}=ANY(pg_blocking_pids({secondPid})) AS \"Value\"")
            .SingleAsync(timeout.Token))
            await Task.Delay(20, timeout.Token);
        Assert.False(blocked.IsCompleted);
        await firstTx.CommitAsync(timeout.Token);
        Assert.False(await blocked);
        await secondTx.CommitAsync(timeout.Token);
        Assert.Equal(winner.Id, await new ManufacturingRateStoreV1(h.Db).ManagedHeadAsync(ledger, winner, default));
        Assert.Equal(1, await new ManufacturingRateStoreV1(h.Db).Versions(ledger).CountAsync());

        ManufacturingRateStoreV1.RateRow Row() => new()
        {
            Id = Guid.NewGuid(), Maker = h.User, WorkCenterId = workCenter, OperationId = operation,
            CenterId = center, CenterVersionId = version, PolicyVersionId = policy, BasisId = basis,
            From = new DateOnly(2026, 6, 1), LaborRate = 1, OverheadRate = 1,
        };
    }
}
