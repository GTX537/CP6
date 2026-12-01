using System.Data.Common;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Pur;
using CP6.WebApi.Controllers.Pur;
using CP6.WebApi.Controllers.Internal;
using CP6.WebApi.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private sealed class PrMachineHttp : IAsyncDisposable
    {
        private readonly PrPlanningCaller caller;
        private readonly ServiceProvider provider;
        private readonly SymmetricSecurityKey signing = new(RandomNumberGenerator.GetBytes(32));

        internal PrMachineHttp(PrFixture fixture)
        {
            caller = fixture.Caller;
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton(fixture.Owner);
            services.AddScoped<ITenantContext,TenantContext>();
            services.AddSingleton(new CrmOidcOptions { Enabled=true, Issuer=caller.Issuer,
                ServiceClients=[new() {Enabled=true,ClientId=caller.Client,TenantId=caller.Tenant,AllowedScopes=["cp6.services"]}] });
            services.AddAuthentication().AddJwtBearer(CrmIdentityController.Scheme, options =>
            {
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new() { ValidIssuer=caller.Issuer, ValidAudience="CP6.Services",
                    IssuerSigningKey=signing, ClockSkew=TimeSpan.Zero };
            });
            provider = services.BuildServiceProvider();
        }

        internal string Bearer(string tenantClaim,string tokenClaim)
        {
            var jwt = new JwtSecurityToken(caller.Issuer,"CP6.Services",[
                new Claim("sub","service:"+caller.Client),new Claim("client_id",caller.Client),new Claim("scope","cp6.services"),
                new Claim("tenant_id",tenantClaim),new Claim("jti",tokenClaim)],
                DateTime.UtcNow.AddMinutes(-1),caller.Expires.UtcDateTime,new SigningCredentials(signing,SecurityAlgorithms.HmacSha256));
            return "Bearer "+new JwtSecurityTokenHandler().WriteToken(jwt);
        }

        internal async Task<IActionResult> Call(Func<PrSourceController,Task<IActionResult>> action,string? credential=null,Guid? hint=null)
        {
            await using var scope=provider.CreateAsyncScope();
            var context=new DefaultHttpContext {RequestServices=scope.ServiceProvider};
            context.Request.Scheme="https";
            if(credential!=null)context.Request.Headers.Authorization=credential;
            if(hint!=null)context.Request.Headers["tenantid"]=hint.Value.ToString("D");
            return await action(new PrSourceController {ControllerContext=new(){HttpContext=context}});
        }
        public ValueTask DisposeAsync() => provider.DisposeAsync();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_01_machine_endpoints_require_the_named_bearer_trusted_tenant_and_current_token()
    {
        await using var h=await Seed();
        var f=await ConfigurePr(h);
        await using var machine = new PrMachineHttp(f);
        string Bearer(string tenantClaim, string tokenClaim) => machine.Bearer(tenantClaim, tokenClaim);
        Task<IActionResult> Call(Func<PrSourceController,Task<IActionResult>> action,string? credential=null,Guid? hint=null) =>
            machine.Call(action,credential,hint);
        var tenant = h.Tenant.ToString("D");
        var token = f.Caller.Token.ToString("D");
        var bearer = Bearer(tenant,token);
        var command = Guid.Parse(f.Plan.ConvertRequestId);
        var allocation = Element(new { f.Plan.SourceAllocationRef, f.Plan.SourceAllocationRootKey, f.Plan.AllocationGeneration });
        Task<IActionResult> Receive(PrSourceController c)=>c.Receive(Element(f.Plan),default);
        Task<IActionResult> ByRequest(PrSourceController c) => c.PlanOriginal(command,default);
        Task<IActionResult> ByAllocation(PrSourceController c) => c.Allocation(allocation,default);
        Assert.Equal(401,Assert.IsType<ObjectResult>(await Call(Receive)).StatusCode);
        Assert.Equal(403,Assert.IsType<ObjectResult>(await Call(Receive,bearer,Guid.NewGuid())).StatusCode);
        foreach (var (tenantClaim,tokenClaim) in new[]
        {
            (NonCanonical(tenant),token), (h.Tenant.ToString("B"),token), (h.Tenant.ToString("N"),token),
            (tenant,NonCanonical(token)), (tenant,f.Caller.Token.ToString("B")), (tenant,f.Caller.Token.ToString("N"))
        })
        {
            var rejected = Assert.IsType<ObjectResult>(await Call(Receive,Bearer(tenantClaim,tokenClaim)));
            Assert.Equal(403,rejected.StatusCode);
            Assert.Equal("NOT_AUTHORIZED",Element(rejected.Value).GetProperty("code").GetString());
        }

        const string allocationRoute = "/internal/pur/pr/v1/plan-intakes/by-source-allocation";
        AssertUnobserved(await Call(ByRequest,bearer),command,$"/internal/pur/pr/v1/plan-intakes/by-request/{command:D}");
        AssertUnobserved(await Call(ByAllocation,bearer),Guid.Empty,allocationRoute);
        Assert.Equal(0,f.Participant.Calls);
        foreach (var table in new[] { "numbers", "heads", "revisions", "lines", "roots", "shares", "assignments", "slots", "claims", "outbox" })
            Assert.Equal(0,await PrCount(h,table));
        Assert.Equal(0,await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::integer AS "Value" FROM cp6_main_owner_v1.operations WHERE tenant_id={h.Tenant}
            """).SingleAsync());
        Assert.Equal(0,await h.Db.Database.SqlQueryRaw<int>("SELECT count(*)::integer AS \"Value\" FROM pg_temp.plan_use").SingleAsync());

        Assert.Equal(201,Assert.IsType<JsonResult>(await Call(Receive,bearer)).StatusCode);
        Assert.Equal(200,Assert.IsType<JsonResult>(await Call(Receive,bearer)).StatusCode);
        var received = Assert.IsType<JsonResult>(await Call(ByRequest,bearer));
        var receipt = Assert.IsType<JsonElement>(received.Value);
        var derived = Assert.IsType<JsonResult>(await Call(ByAllocation,bearer));
        Assert.Equal(200,derived.StatusCode);
        Assert.True(JsonElement.DeepEquals(receipt,Assert.IsType<JsonElement>(derived.Value)));
        Assert.Equal(command,receipt.GetProperty("convertRequestId").GetGuid());
        Assert.Equal("SUCCEEDED",receipt.GetProperty("outcome").GetString());
        Assert.True(receipt.GetProperty("replayed").GetBoolean());
        var pr = receipt.GetProperty("prId").GetGuid();
        Assert.Equal(200,Assert.IsType<JsonResult>(await Call(c=>c.SourceState(pr,default),bearer)).StatusCode);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE crm_identity.\"ServiceToken\" SET \"RevokedAtUtc\"=clock_timestamp() WHERE \"Jti\"={f.Caller.Token.ToString("D")}");
        Assert.Equal(403,Assert.IsType<ObjectResult>(await Call(c=>c.SourceState(pr,default),bearer)).StatusCode);
        Assert.Equal(403,Assert.IsType<ObjectResult>(await Call(ByAllocation,bearer)).StatusCode);
        Assert.Equal(1,await PrCount(h,"heads"));

        static string NonCanonical(string value)
        {
            var upper = value.ToUpperInvariant();
            // 全数字的 Guid 不区分大小写，用空格构造同一个非规范原值。
            return upper == value ? $" {value} " : upper;
        }

        static void AssertUnobserved(IActionResult action,Guid expectedCommand,string queryRef)
        {
            var result = Assert.IsType<JsonResult>(action);
            Assert.Equal(200,result.StatusCode);
            var body = Assert.IsType<JsonElement>(result.Value);
            Assert.Equal(new[] { "convertRequestId", "observedAt", "outcome", "provesNoEffect", "queryRef", "replayed" },
                body.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
            Assert.Equal(expectedCommand,body.GetProperty("convertRequestId").GetGuid());
            Assert.Equal("NOT_OBSERVED",body.GetProperty("outcome").GetString());
            Assert.False(body.GetProperty("replayed").GetBoolean());
            Assert.False(body.GetProperty("provesNoEffect").GetBoolean());
            Assert.Equal(queryRef,body.GetProperty("queryRef").GetString());
            Assert.Equal(TimeSpan.Zero,body.GetProperty("observedAt").GetDateTimeOffset().Offset);
        }
    }

    private sealed class PrLostAcknowledgment : DbTransactionInterceptor
    {
        internal bool Armed { get; set; }
        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData data, CancellationToken ct = default)
        {
            if (!Armed) return Task.CompletedTask;
            Armed = false;
            throw new IOException("模拟数据库成功提交后连接中断。");
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_01_after_commit_loss_returns_unknown_and_recovers_only_the_original_for_both_sources()
    {
        var fault = new PrLostAcknowledgment();
        await using var h = await Seed(fault);
        var f = await ConfigurePr(h);
        await using var services = new ServiceCollection().AddSingleton(f.Owner).BuildServiceProvider();
        h.Http.RequestServices = services;
        var controller = new PrSourceController { ControllerContext = new() { HttpContext = h.Http } };
        fault.Armed = true;
        var accepted = Assert.IsType<JsonResult>(await controller.Create(Element(f.Manual),default));
        Assert.Equal(202,accepted.StatusCode);
        var manual = Assert.IsType<JsonElement>(accepted.Value);
        Assert.Equal("UNKNOWN",manual.GetProperty("outcome").GetString());
        Assert.Equal(JsonValueKind.Null,manual.GetProperty("resource").ValueKind);
        var key = Guid.Parse(f.Manual.CommandId);
        var recovered = Assert.IsType<JsonResult>(await controller.Original(key,default));
        var saved = Assert.IsType<JsonElement>(recovered.Value).GetProperty("result");
        Assert.Equal("SUCCEEDED",saved.GetProperty("outcome").GetString());
        var replay = Assert.IsType<JsonResult>(await controller.Create(Element(f.Manual),default));
        Assert.Equal(200,replay.StatusCode);
        var conflict = Assert.IsType<ObjectResult>(await controller.Create(Element(f.Manual with { CommandId=Guid.NewGuid().ToString() }),default));
        Assert.Equal(409,conflict.StatusCode);
        var other = Assert.IsType<JsonResult>(await controller.Create(Element(f.Manual with { CommandId=Guid.NewGuid().ToString(),ManualSubmissionKey="独立义务" }),default));
        Assert.Equal(201,other.StatusCode);

        var reversed = Element(f.Plan with { Pegging=f.Plan.Pegging.Reverse().ToArray() });
        fault.Armed = true;
        var unknown = await f.Owner.Receive(f.Caller,reversed,default);
        Assert.Equal("UNKNOWN",unknown.GetProperty("outcome").GetString());
        Assert.False(unknown.GetProperty("provesNoEffect").GetBoolean());
        Assert.Equal(JsonValueKind.Null,unknown.GetProperty("lineMappings").ValueKind);
        var receipt = await f.Owner.ByCommand(Guid.Parse(f.Plan.ConvertRequestId),f.Caller,default);
        Assert.Equal(Digest(Canonical(reversed)).Value,receipt.GetProperty("requestDigest").GetProperty("value").GetString());
        Assert.Equal(receipt.GetProperty("requestDigest").GetRawText(),unknown.GetProperty("requestDigest").GetRawText());
        Assert.Equal(receipt.GetProperty("prId").GetGuid(),(await f.Owner.Receive(f.Caller,Element(f.Plan),default)).GetProperty("prId").GetGuid());
        Assert.Equal(409,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>f.Owner.Receive(f.Caller,
            Element(f.Plan with { ConvertRequestId=Guid.NewGuid().ToString() }),default))).Status);
        Assert.Equal(3,await PrCount(h,"heads"));
    }

    private sealed class PrCommitConflict : DbCommandInterceptor
    {
        internal int Remaining { get; set; }
        internal int Hits { get; private set; }
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Remaining > 0 && command.CommandText.Contains("INSERT INTO cp6_main_owner_v1.operations",StringComparison.Ordinal))
            {
                Remaining--; Hits++;
                command.CommandText = "DO $$ BEGIN RAISE EXCEPTION '模拟事务中止' USING ERRCODE='40001'; END $$";
            }
            return base.NonQueryExecutingAsync(command,eventData,result,cancellationToken);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_01_both_sources_retry_the_whole_transaction_on_40001_and_exhaust_without_partial_rows()
    {
        var collision = new PrCommitConflict();
        await using var h=await Seed(collision); var p=await ConfigurePr(h);
        foreach(var plan in new[]{false,true})
        {
            var before = await PrCount(h,"heads");
            Task<JsonElement> Create() => plan ? p.Owner.Receive(p.Caller,Element(p.Plan),default) : p.Owner.CreateManual(Element(p.Manual),default);
            collision.Remaining=2;
            var exhausted = await Assert.ThrowsAsync<OrderPriceCorrectionException>(Create);
            Assert.Equal(503,exhausted.Status); Assert.Equal("TECHNICAL_RETRY",exhausted.Message);
            Assert.Equal(before,await PrCount(h,"heads"));
            collision.Remaining=1;
            Assert.Equal("SUCCEEDED",(await Create()).GetProperty("outcome").GetString());
            Assert.Equal(before+1,await PrCount(h,"heads")); Assert.True((await Create()).GetProperty("replayed").GetBoolean());
        }
        Assert.Equal(6,collision.Hits);
        Assert.Equal(1,await h.Db.Database.SqlQueryRaw<int>("SELECT count(*)::integer AS \"Value\" FROM pg_temp.plan_use").SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_01_purchasing_enlists_I02_supplier_receipt_and_rolls_back_later_line_rejection()
    {
        await using var h=await Seed();
        await ProvisionWorkspace(h);
        foreach (var field in new[]{"purchaseFractionDiv","purchaseTaxFractionDiv","supplyConsignDiv","purchaseLotSplitDiv"})
        {
            var hash=MainHash(field);
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO main_bp.option_values VALUES({h.Tenant},{UseLegal},{field},'1','模拟采购值',
                  {BusinessPartnerWorkspaceV1.DirectoryOwner},{field},'1',{hash},true)
                """);
        }
        await EnablePartnerUse(h.Db,h.Tenant);
        var protection=new EphemeralDataProtectionProvider();
        var supplier=await CreateUsePartner(h,protection,["Supplier","AccountsPayable","PaymentSchedule","Payment"],
            ["SUPPLIER_AP","AP_SCHEDULE","SCHEDULE_PAYEE"],values:new()
            {
                ["supplierPattern"]="5",["deliveryConfirmFlg"]=true,["purchaseFractionDiv"]="1",["purchaseTaxFractionDiv"]="1",
                ["supplyConsignDiv"]="1",["purchaseLotSplitDiv"]="1",["paymentScheduleDeptCd"]="DEP",["paymentClosingDay1"]=99
            });
        var p=await ConfigurePr(h,new(BusinessPartnerWorkspaceV1.DirectoryOwner,supplier.Id.ToString("D"),"1"),protection);
        var invalid=p.Manual.Lines[1] with{SuggestedSupplierRef=null};
        Assert.Equal("MANUAL_SOURCE_AUTHORITY_UNRESOLVED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>
            p.Owner.CreateManual(Element(p.Manual with{Lines=[p.Manual.Lines[0],invalid]}),default))).Message);
        Assert.Equal(0,await UseReceiptCount(h)); Assert.Equal(0,await PrCount(h,"heads"));
        var result=await p.Owner.CreateManual(Element(p.Manual),default);
        Assert.Equal("SUCCEEDED",result.GetProperty("outcome").GetString());
        Assert.Equal(2,await UseReceiptCount(h));
        Assert.True((await p.Owner.CreateManual(Element(p.Manual),default)).GetProperty("replayed").GetBoolean());
        Assert.Equal(2,await UseReceiptCount(h));
        static string MainHash(string value) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)));
    }
}
