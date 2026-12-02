using System.Net;
using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Erp;
using CP6.Tests.Platform;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Fx_use_selection_preserves_exact_rate_without_creating_a_use()
    {
        await using var harness = await Seed();
        var board = await FxSetup(harness, "fx-use-selection");
        await using var host = board.Host;
        await FxPublish(board, await FxCreate(board, "SIM-A"));

        var selection = await board.Maker.Write("/use-selections", new
        {
            policyId = board.Policy,
            baseCurrency = "CNY",
            quoteCurrency = "USD",
            purpose = "QUOTE_ESTIMATE",
            rateType = "SIM-RATE",
            businessDate = GlBusinessDay,
            path = "DIRECT"
        });

        Assert.Equal("EXACT_RATE", selection.GetProperty("kind").GetString());
        Assert.Equal("1234567890123456.123456789012", selection.GetProperty("rateValue").GetString());
        Assert.False(selection.GetProperty("isExecutionPermit").GetBoolean());
        Assert.NotEqual(Guid.Empty, selection.GetProperty("resolutionId").GetGuid());
        Assert.Equal(0L, await UseCount(harness));
    }

    [CurrentPermissionPostgresFact]
    public async Task Fx_use_order_keeps_frozen_original_replays_and_rejects_stale_selection()
    {
        await using var harness = await Seed();
        await GrantOrderWrites(harness);
        var board = await FxSetup(harness, "fx-use-order", transactionPurpose: true);
        await using var host = board.Host;
        const string department = "SIM-SALES";
        const string firstRate = "1234567890123456.123456789012";
        const string purpose = "TRANSACTION_FREEZE";
        harness.Db.BusinessPartners.Add(new BusinessPartner { BpCd = "C", BpName = "模拟客户", CurrencyCd = "USD", BaseCd = department });
        await harness.Db.SaveChangesAsync();
        await harness.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_fx_v1.consumer_registrations VALUES ({harness.Tenant},{board.Ledger},{Guid.NewGuid()},
              'order-create',{department},{board.Policy},{purpose},1,true)
            """);
        var root = await FxCreate(board, "SIM-A", purpose: purpose);
        await FxPublish(board, root);
        await FxPublish(board, await FxCreate(board, "SIM-B"));
        var lookup = new
        {
            policyId = board.Policy, baseCurrency = "CNY", quoteCurrency = "USD", purpose,
            rateType = "SIM-RATE", businessDate = GlBusinessDay, path = "DIRECT"
        };
        var selection = await board.Maker.Write("/use-selections", lookup);
        var selectionId = selection.GetProperty("resolutionId").GetGuid();
        var quoteSelection = (await board.Maker.Write("/use-selections", lookup with { purpose = "QUOTE_ESTIMATE" }))
            .GetProperty("resolutionId").GetGuid();
        var cookies = await Login(host, harness);
        var body = NewOrder(department);
        body.OrderDate = GlBusinessDay.ToDateTime(TimeOnly.MinValue);
        var command = Guid.NewGuid();
        var effect = Guid.NewGuid();

        Task<HttpResponseMessage> Save(Guid key, Guid effectKey, bool attach = true, Guid? selected = null)
        {
            var request = OperationsRequest(cookies, HttpMethod.Post, "api/orders", body);
            if (attach)
            {
                request.Headers.Add("X-Finance-Context", board.Maker.Context.ToString("D"));
                request.Headers.Add("X-Fx-Selection", (selected ?? selectionId).ToString("D"));
                request.Headers.Add("X-Operation-Key", key.ToString("D"));
                request.Headers.Add("X-Fx-Effect-Key", effectKey.ToString("D"));
            }
            return host.Send(request);
        }
        async Task Reject(Task<HttpResponseMessage> response, HttpStatusCode status, string code)
        {
            using var actual = await response;
            Assert.Equal(status, actual.StatusCode);
            Assert.Contains(code, await actual.Content.ReadAsStringAsync());
        }

        await Reject(Save(command, effect, false), HttpStatusCode.Conflict, "FX_USE_INTENT_REQUIRED");
        await Reject(Save(command, effect, selected: quoteSelection), HttpStatusCode.UnprocessableEntity, "USE_PURPOSE_DENIED");
        using (var response = await Save(command, effect))
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        using (var response = await Save(Guid.NewGuid(), effect))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(command.ToString("D"), Assert.Single(response.Headers.GetValues("X-Fx-Original-Key")));
        }
        var original = await board.Maker.Read($"/order-uses/{command:D}");
        using (var hidden = await board.Reviewer.Send(HttpMethod.Get, $"/order-uses/{command:D}"))
        using (var missing = await board.Reviewer.Send(HttpMethod.Get, $"/order-uses/{Guid.NewGuid():D}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
            Assert.Equal(hidden.StatusCode, missing.StatusCode);
            Assert.Equal(await hidden.Content.ReadAsStringAsync(), await missing.Content.ReadAsStringAsync());
        }
        Assert.Equal("USED", original.GetProperty("kind").GetString());
        var receipt = original.GetProperty("receipt");
        Assert.Equal("REFERENCE_ONLY", receipt.GetProperty("amountUsage").GetString());
        Assert.Equal(firstRate, receipt.GetProperty("rate").GetString());
        var number = receipt.GetProperty("result").GetProperty("businessKey").GetString();
        Assert.Equal(1L, await UseCount(harness));

        body.Memo1 = "异体";
        await Reject(Save(command, effect), HttpStatusCode.Conflict, "OPERATION_INPUT_CONFLICT");
        body.Memo1 = null;
        await board.Maker.Write($"/rates/{root}/revisions", FxInput(await FxHead(board.Maker, root),
            new { draft = FxContent(GlBusinessDay, false, "0.000000000001", purpose) }));
        await FxPublish(board, root);
        await Reject(Save(Guid.NewGuid(), Guid.NewGuid()), HttpStatusCode.PreconditionFailed, "RATE_SELECTION_STALE");
        using (var response = await Save(command, effect))
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        Assert.Equal(original.GetRawText(), (await board.Maker.Read($"/order-uses/{command:D}")).GetRawText());
        var rate = await harness.Db.Orders.AsNoTracking().Where(row => row.WebOrderNo == number).Select(row => row.FxRate).SingleAsync();
        Assert.Equal(1234567890123456.123456789012m, rate);
        Assert.Equal(1L, await UseCount(harness));

        var next = (await board.Maker.Write("/use-selections", lookup)).GetProperty("resolutionId").GetGuid();
        await Reject(Save(Guid.NewGuid(), effect, selected: next), HttpStatusCode.Conflict, "OPERATION_INPUT_CONFLICT");
        await harness.Db.Database.ExecuteSqlRawAsync("""
            CREATE SEQUENCE cp6_fin_fx_v1.sim_order_attempts;
            CREATE FUNCTION cp6_fin_fx_v1.sim_order_fault() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
              IF NEW."Memo1"='SIM-ROLLBACK' THEN RAISE check_violation; END IF;
              IF NEW."Memo1"='SIM-ABORT' OR NEW."Memo1"='SIM-RETRY'
                AND pg_catalog.nextval('cp6_fin_fx_v1.sim_order_attempts')<=2 THEN RAISE serialization_failure; END IF;
              RETURN NEW;
            END $$;
            CREATE TRIGGER sim_order_fault BEFORE INSERT ON public."T_Order" FOR EACH ROW EXECUTE FUNCTION cp6_fin_fx_v1.sim_order_fault();
            """);
        var rejected = Guid.NewGuid();
        body.Memo1 = "SIM-ROLLBACK";
        await Reject(Save(rejected, Guid.NewGuid(), selected: next), HttpStatusCode.ServiceUnavailable, "AUTHORITY_FENCE_UNAVAILABLE");
        await Reject(board.Maker.Send(HttpMethod.Get, $"/order-uses/{rejected:D}"), HttpStatusCode.NotFound, "NOT_FOUND_OR_NOT_VISIBLE");
        Assert.Equal(1L, await UseCount(harness));

        body.Memo1 = "SIM-ABORT";
        await Reject(Save(Guid.NewGuid(), Guid.NewGuid(), selected: next), HttpStatusCode.ServiceUnavailable, "TECHNICAL_RETRY");
        Assert.Equal(1L, await UseCount(harness));
        body.Memo1 = "SIM-RETRY";
        var retryKey = Guid.NewGuid();
        using (var response = await Save(retryKey, Guid.NewGuid(), selected: next))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("USED", (await board.Maker.Read($"/order-uses/{retryKey:D}")).GetProperty("kind").GetString());
        Assert.Equal(2L, await UseCount(harness));

        var incomplete = Guid.NewGuid();
        await using (var transaction = await harness.Db.Database.BeginTransactionAsync())
        {
            await harness.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_fx_v1.consumer_intents
                   (tenant_id,ledger_id,id,owner,route_key,actor_id,command_id,effect_key,purpose,selection_id,result_id,body,digest)
                VALUES ({harness.Tenant},{board.Ledger},{Guid.NewGuid()},'ERP-ORD-01','order-create',
                    {harness.User},{incomplete},{Guid.NewGuid()},{purpose},{next},{Guid.NewGuid()},''::bytea,'模拟不完整原件')
                """);
            Assert.Equal("23503", (await Assert.ThrowsAsync<PostgresException>(() => transaction.CommitAsync())).SqlState);
        }
        await Reject(board.Maker.Send(HttpMethod.Get, $"/order-uses/{incomplete:D}"), HttpStatusCode.NotFound, "NOT_FOUND_OR_NOT_VISIBLE");
        Assert.Equal(2L, await UseCount(harness));
    }

    [CurrentPermissionPostgresFact]
    public async Task Fx_use_recovers_same_order_and_rate_after_committed_acknowledgement_is_lost()
    {
        var fault = new CommitFault();
        await using var harness = await Seed(fault);
        await GrantOrderWrites(harness);
        var board = await FxSetup(harness, "fx-use-lost-commit", transactionPurpose: true);
        await using var host = board.Host;
        const string department = "SIM-SALES";
        const string purpose = "TRANSACTION_FREEZE";
        const string rate = "1234567890123456.123456789012";
        harness.Db.BusinessPartners.Add(new BusinessPartner { BpCd = "C", BpName = "模拟客户", CurrencyCd = "USD", BaseCd = department });
        await harness.Db.SaveChangesAsync();
        await harness.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_fx_v1.consumer_registrations VALUES ({harness.Tenant},{board.Ledger},{Guid.NewGuid()},
              'order-create',{department},{board.Policy},{purpose},1,true)
            """);
        await FxPublish(board, await FxCreate(board, "SIM-A", purpose: purpose));
        var selection = await board.Maker.Write("/use-selections", new
        {
            policyId = board.Policy, baseCurrency = "CNY", quoteCurrency = "USD", purpose,
            rateType = "SIM-RATE", businessDate = GlBusinessDay, path = "DIRECT"
        });
        var command = new FxUseCommandV1(board.Maker.Context, selection.GetProperty("resolutionId").GetGuid(),
            Guid.NewGuid(), Guid.NewGuid());
        var body = NewOrder(department);
        body.OrderDate = GlBusinessDay.ToDateTime(TimeOnly.MinValue);
        var cookies = await Login(host, harness);

        harness.Db.ChangeTracker.Clear();
        var http = new HttpContextAccessor { HttpContext = harness.Http };
        var permissions = new CurrentPermissionContext(http, new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())),
            harness.Db, new PermissionAggregator(harness.Db));
        var iam = new IamAdministrationV1(harness.Db, permissions, new EphemeralDataProtectionProvider());
        var fx = new FxPublicationOwnerV1(harness.Db, iam, new ManufacturingFinanceScopeV1(harness.Db, ScopeEnvironment.ToString("D")));
        var writeOwner = new OrderWriteOwnerV1(harness.Db, http, _ => Task.FromResult(harness.User), harness.Catalog.Capture);
        var orders = new OrderService(harness.Db, harness.Workflow, new NoOpWmsBridgeHook(), writeOwner: writeOwner, fxUse: fx);
        await using var observer = server.Context(new TenantContext { CurrentTenantId = harness.Tenant });
        var before = await observer.Orders.CountAsync();
        Assert.Equal(0L, await UseCount(harness));

        // PostgreSQL 完成提交后，在 EF 回包抵达订单写入 Owner 前抛出异常。
        fault.Armed = true;
        var unknown = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => orders.CreateWithFxAsync(body, command, default));
        Assert.Equal(503, unknown.Status);
        Assert.Equal("ORDER_WRITE_OUTCOME_UNKNOWN", unknown.Message);
        Assert.False(fault.Armed);

        // 在重试前，由另一连接读回已提交的完整 Use 和真实订单。
        var path = $"/order-uses/{command.CommandId:D}";
        var original = await board.Maker.Read(path);
        Assert.Equal("USED", original.GetProperty("kind").GetString());
        var receipt = original.GetProperty("receipt");
        Assert.Equal(command.CommandId, receipt.GetProperty("originalCommandId").GetGuid());
        Assert.Equal("REFERENCE_ONLY", receipt.GetProperty("amountUsage").GetString());
        Assert.Equal(rate, receipt.GetProperty("rate").GetString());
        var useId = receipt.GetProperty("useRef").GetProperty("id").GetGuid();
        Assert.NotEqual(Guid.Empty, useId);
        var result = receipt.GetProperty("result");
        var orderId = result.GetProperty("id").GetGuid();
        var orderNo = result.GetProperty("businessKey").GetString();
        var frozen = await observer.Orders.AsNoTracking().SingleAsync(row => row.Id == orderId);
        Assert.Equal(orderNo, frozen.WebOrderNo);
        Assert.Equal(1234567890123456.123456789012m, frozen.FxRate);
        Assert.Equal(before + 1, await observer.Orders.CountAsync());
        Assert.Equal(1L, await UseCount(harness));

        using var retry = OperationsRequest(cookies, HttpMethod.Post, "api/orders", body);
        retry.Headers.Add("X-Finance-Context", command.ContextToken.ToString("D"));
        retry.Headers.Add("X-Fx-Selection", command.SelectionId.ToString("D"));
        retry.Headers.Add("X-Operation-Key", command.CommandId.ToString("D"));
        retry.Headers.Add("X-Fx-Effect-Key", command.EffectKey.ToString("D"));
        using var response = await host.Send(retry);
        var responseBody = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, responseBody);
        Assert.Equal(command.CommandId.ToString("D"), Assert.Single(response.Headers.GetValues("X-Fx-Original-Key")));
        using var completed = JsonDocument.Parse(responseBody);
        Assert.Equal(orderNo, completed.RootElement.GetProperty("webOrderNo").GetString());
        Assert.Equal(original.GetRawText(), (await board.Maker.Read(path)).GetRawText());
        Assert.Equal(frozen.FxRate, await observer.Orders.Where(row => row.Id == orderId).Select(row => row.FxRate).SingleAsync());
        Assert.Equal(before + 1, await observer.Orders.CountAsync());
        Assert.Equal(1L, await UseCount(harness));
    }

    [CurrentPermissionPostgresFact]
    public async Task Fx_use_retries_original_command_after_three_confirmed_serialization_aborts()
    {
        await using var harness = await Seed();
        await GrantOrderWrites(harness);
        var board = await FxSetup(harness, "fx-use-confirmed-retry", transactionPurpose: true);
        await using var host = board.Host;
        const string department = "SIM-SALES";
        const string purpose = "TRANSACTION_FREEZE";
        harness.Db.BusinessPartners.Add(new BusinessPartner
        {
            BpCd = "C", BpName = "模拟客户", CurrencyCd = "USD", BaseCd = department
        });
        await harness.Db.SaveChangesAsync();
        await harness.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_fx_v1.consumer_registrations VALUES ({harness.Tenant},{board.Ledger},{Guid.NewGuid()},
              'order-create',{department},{board.Policy},{purpose},1,true)
            """);
        await FxPublish(board, await FxCreate(board, "SIM-A", purpose: purpose));
        var selection = await board.Maker.Write("/use-selections", new
        {
            policyId = board.Policy, baseCurrency = "CNY", quoteCurrency = "USD", purpose,
            rateType = "SIM-RATE", businessDate = GlBusinessDay, path = "DIRECT"
        });
        var command = new FxUseCommandV1(board.Maker.Context, selection.GetProperty("resolutionId").GetGuid(),
            Guid.NewGuid(), Guid.NewGuid());
        var body = NewOrder(department);
        body.OrderDate = GlBusinessDay.ToDateTime(TimeOnly.MinValue);
        body.Memo1 = "SIM-R2-CONFIRMED-RETRY";
        var cookies = await Login(host, harness);
        var baseline = await harness.Db.Orders.CountAsync();

        // 序列跨实际事务回滚计数，只使该用例的前三次订单写入触发 PostgreSQL 40001。
        await harness.Db.Database.ExecuteSqlRawAsync("""
            CREATE SEQUENCE cp6_fin_fx_v1.sim_r2_retry_attempts;
            CREATE FUNCTION cp6_fin_fx_v1.sim_r2_retry_fault() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
              IF pg_catalog.nextval('cp6_fin_fx_v1.sim_r2_retry_attempts') <= 3 THEN RAISE serialization_failure; END IF;
              RETURN NEW;
            END $$;
            CREATE TRIGGER sim_r2_retry_fault BEFORE INSERT ON public."T_Order" FOR EACH ROW
              WHEN (NEW."Memo1" = 'SIM-R2-CONFIRMED-RETRY') EXECUTE FUNCTION cp6_fin_fx_v1.sim_r2_retry_fault();
            """);
        try
        {
            async Task<HttpResponseMessage> Save()
            {
                using var request = OperationsRequest(cookies, HttpMethod.Post, "api/orders", body);
                request.Headers.Add("X-Finance-Context", command.ContextToken.ToString("D"));
                request.Headers.Add("X-Fx-Selection", command.SelectionId.ToString("D"));
                request.Headers.Add("X-Operation-Key", command.CommandId.ToString("D"));
                request.Headers.Add("X-Fx-Effect-Key", command.EffectKey.ToString("D"));
                return await host.Send(request);
            }

            using (var aborted = await Save())
            {
                Assert.Equal(HttpStatusCode.ServiceUnavailable, aborted.StatusCode);
                Assert.Contains("TECHNICAL_RETRY", await aborted.Content.ReadAsStringAsync());
            }
            var attempts = await harness.Db.Database.SqlQueryRaw<long>("""
                SELECT last_value AS "Value" FROM cp6_fin_fx_v1.sim_r2_retry_attempts
                """).SingleAsync();
            Assert.Equal(3L, attempts);
            var originalPath = $"/order-uses/{command.CommandId:D}";
            using (var missing = await board.Maker.Send(HttpMethod.Get, originalPath))
                Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            Assert.Equal(0L, await UseCount(harness));
            Assert.Equal(baseline, await harness.Db.Orders.CountAsync());

            using var retry = await Save();
            Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
            Assert.Equal(command.CommandId.ToString("D"), Assert.Single(retry.Headers.GetValues("X-Fx-Original-Key")));
            using var completed = JsonDocument.Parse(await retry.Content.ReadAsStringAsync());
            var original = await board.Maker.Read(originalPath);
            Assert.Equal("USED", original.GetProperty("kind").GetString());
            var receipt = original.GetProperty("receipt");
            Assert.Equal(command.CommandId, receipt.GetProperty("originalCommandId").GetGuid());
            var result = receipt.GetProperty("result");
            var saved = await harness.Db.Orders.AsNoTracking().SingleAsync(row => row.Id == result.GetProperty("id").GetGuid());
            Assert.Equal(completed.RootElement.GetProperty("webOrderNo").GetString(), saved.WebOrderNo);
            Assert.Equal(body.Memo1, saved.Memo1);
            Assert.Equal(baseline + 1, await harness.Db.Orders.CountAsync());
            Assert.Equal(1L, await UseCount(harness));
        }
        finally
        {
            await harness.Db.Database.ExecuteSqlRawAsync("""
                DROP TRIGGER sim_r2_retry_fault ON public."T_Order";
                DROP FUNCTION cp6_fin_fx_v1.sim_r2_retry_fault();
                DROP SEQUENCE cp6_fin_fx_v1.sim_r2_retry_attempts;
                """);
        }
    }

    private static Task<long> UseCount(Harness harness) => harness.Db.Database.SqlQuery<long>($"""
        SELECT count(*) AS "Value" FROM cp6_fin_fx_v1.business_uses WHERE tenant_id={harness.Tenant}
        """).SingleAsync();

    [CurrentPermissionPostgresFact]
    public async Task Fx_use_forward_preserves_raw_orders_and_grants_only_use_operations_to_business_login()
    {
        var database = await server.CreateIsolatedDatabaseAsync(FxBaselineMigration);
        await using var harness = await SeedForDatabase(database);
        var runtime = await FxForwardLogin(harness);
        Task<string> RateText() => harness.Db.Database.SqlQuery<string>($"""
            SELECT "FxRate"::text AS "Value" FROM public."T_Order"
            WHERE "TenantId"={harness.Tenant} AND "WebOrderNo"={harness.Number}
            """).SingleAsync();
        var oldRate = await RateText();
        await harness.Db.GetService<IMigrator>().MigrateAsync();
        Assert.Equal(oldRate, await RateText());
        Assert.Equal(0L, await UseCount(harness));

        await using var connection = new NpgsqlConnection(runtime);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var rights = new NpgsqlCommand("""
            SELECT cp6_fin_fx_v1.use_gate(@tenant);
            SELECT has_function_privilege('cp6_fin_fx_v1.use_gate(uuid)','EXECUTE')
             AND NOT has_function_privilege('cp6_fin_fx_v1.advance_use_gate()','EXECUTE')
             AND NOT has_function_privilege('cp6_fin_fx_v1.require_use_transaction()','EXECUTE')
             AND has_table_privilege('cp6_fin_fx_v1.consumer_registrations','SELECT')
             AND NOT has_table_privilege('cp6_fin_fx_v1.consumer_registrations','INSERT')
             AND NOT has_table_privilege('cp6_fin_fx_v1.policies','UPDATE')
             AND has_table_privilege('cp6_fin_fx_v1.business_uses','INSERT')
             AND NOT has_table_privilege('cp6_fin_fx_v1.business_uses','UPDATE')
             AND NOT has_table_privilege('cp6_fin_fx_v1.use_fences','UPDATE');
            """, connection, transaction);
        rights.Parameters.AddWithValue("tenant", harness.Tenant);
        await using var results = await rights.ExecuteReaderAsync();
        Assert.True(await results.NextResultAsync());
        Assert.True(await results.ReadAsync());
        Assert.True(results.GetBoolean(0));
    }
}
