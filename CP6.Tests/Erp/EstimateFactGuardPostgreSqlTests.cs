using CP6.Core.Services.Erp;
using CP6.Core.Services.Common;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task EstimateVersion_WP0409_fsc_current_disclosure_without_usage_and_exact_quote_decode()
    {
        await using var h = await Seed();
        var f = await PrepareEstimateSheetPrices(h,materialCount: 1);
        var owner = f.Estimate;
        var (draft,run) = await SealSource(f);
        var id = draft.EstimateId;
        var input = await PrepareSeal(owner,draft,run,"文档来源");
        var receipt = (await owner.SealAsync(id,Guid.NewGuid(),draft.ETag,input)).Receipt;
        var target = receipt.Version;
        await EngineeringAction(h,"erp-quotation","edit");
        await EngineeringAction(h,"erp-fsc-checklist","issue");
        var projection = await f.Price.ReadForEstimate((a,t) => owner.QuoteBasis(a,target,t),default,true);
        Assert.Equal("EST-GENERAL/2",projection.Model.SchemaVersion);
        Assert.Equal(run.FormulaDigest,projection.Model.FormulaDigest);
        Assert.Equal(run.Result.Tiers.Select(x => x.UnitCost),projection.Basis.Tiers.Select(x => x.EstimatedUnitCost));
        Assert.All(projection.Basis.Tiers,x => Assert.Null(x.ProposedUnitPrice));
        var fields = new[] { "body.title","result.currency","result.outputUnit" };
        var factDigest = EstimateSheetPriceOwnerV2.FactDigest(projection.Original,fields);
        // 仅模拟下游选择上下文。本探针既不签发文件，也不签发报价关系证明。
        EstimatePriceSourceRefV2 Source(string role) => new("SIMULATED",Guid.NewGuid().ToString("D"),"1",target.Digest,role);
        var subject = new EstimateFactSubjectV2(h.Tenant,draft.LegalEntityKey,draft.BaseCd,new(Guid.NewGuid(),"1",target.Digest),
            new(Guid.NewGuid(),"SIMULATED-QTN",1,"SIMULATED-QTN/v1",target.Digest),Source("RELATION"),Source("DETAIL"),target);
        var request = await f.Price.WriteForEstimate((a,_) => Task.FromResult(new EstimateFactRequestV2(
            "ERPFSC-X1-R2-FG1",Guid.NewGuid(),"EST_FACT_READ",Guid.NewGuid(),Guid.NewGuid(),target.Digest,
            target.Digest,a.ReadScopeVersion,subject,1,projection.Basis.SourceSetDigest,factDigest,fields,
            Source("HEAD"),"FSC_DOCUMENT_SNAPSHOT_READ")),default,true);
        var held = await Hold(request);
        Assert.Equal("HELD",held.Status);
        Assert.Equal(subject,held.SubjectEcho);
        Assert.Equal(fields,held.AllowedFieldPaths);
        Assert.True(held.HeldUntilTransactionEnd);
        await using (var db = server.ContextForDatabase(TenantManagementPostgresFixture.Database,
            new TenantContext { CurrentTenantId = h.Tenant },null,[new VersionLockCounter()]))
        {
            var peerPrice = f.SourceFixture.Owner(db);
            var peer = new EstimateSheetPriceOwnerV2(db,peerPrice,f.SourceFixture.Protection,TimeProvider.System);
            await peerPrice.WriteForEstimate(async (access,token) =>
            {
                var tx = db.Database.CurrentTransaction!;
                await tx.CreateSavepointAsync("without_version",token);
                // 产品采用与撤回共用的根门先行，再由事实守卫触达同根。回滚后交换次序。
                await peerPrice.LockEstimateDraft(id,token);
                Assert.Equal(1,await Calls());
                await peer.HoldEstimateFacts(access,request,token);
                await peer.HoldEstimateFacts(access,request with { GuardRequestId = Guid.NewGuid() },token);
                Assert.Equal(1,await Calls());
                await tx.RollbackToSavepointAsync("without_version",token);
                Assert.Equal(0,await Calls());
                await peer.HoldEstimateFacts(access,request with { GuardRequestId = Guid.NewGuid() },token);
                Assert.Equal(1,await Calls());
                await peerPrice.LockEstimateDraft(id,token);
                Assert.Equal(1,await Calls());
                return true;

                Task<int> Calls() => db.Database.SqlQueryRaw<int>("""
                    SELECT coalesce(nullif(current_setting('wp0409.physical_locks',true),''),'0')::int AS "Value"
                    """).SingleAsync(token);
            },default,true);
        }
        var selfWrite = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            f.Price.WriteForEstimate(async (access,token) =>
            {
                await h.Db.Database.CurrentTransaction!.CreateSavepointAsync("evidence",token);
                await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_estimate_price_v2.seal_plans(tenant_id,estimate_id,plan_id,run_id,actor_id,digest,body)
                    VALUES({h.Tenant},{id},{Guid.NewGuid()},{run.Reference.RunId},{h.User},{target.Digest},'abc')
                    """,token);
                return await owner.HoldEstimateFacts(access,request,token);
            },default,true));
        Assert.Equal("EST_CALCULATION_SOURCE_UNCOMMITTED",selfWrite.Message);
        var menu = await h.Db.Sys_Menus.SingleAsync(x => x.MenuKey == "erp-fsc-checklist");
        menu.Enable = false;
        await h.Db.SaveChangesAsync();
        Assert.Equal(404,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Hold(request))).Status);
        Assert.Equal(target,(await owner.ReadVersionAsync(id,1)).Version.Reference);
        menu.Enable = true;
        await h.Db.SaveChangesAsync();
        // 恢复菜单已形成新授权代次。先证旧选择失效，再以当前授权分别测量其他轴。
        Assert.Equal("EST_FACT_REQUEST_INVALID",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Hold(request))).Message);
        request = await f.Price.WriteForEstimate((a,_) => Task.FromResult(request with
            { ActorPolicyRef = a.ReadScopeVersion, GuardRequestId = Guid.NewGuid() }),default,true);
        Assert.Equal("HELD",(await Hold(request)).Status);
        foreach (var bad in new[] { request with { Purpose = "QUOTE_BASIS" },
            request with { ExpectedQtnHead = null! },
            request with { ExpectedQtnHead = request.ExpectedQtnHead with { Owner = "" } },
            request with { ExpectedQtnHead = request.ExpectedQtnHead with { Id = null! } },
            request with { ExpectedQtnHead = request.ExpectedQtnHead with { Version = "" } },
            request with { ExpectedQtnHead = request.ExpectedQtnHead with { Digest = "" } },
            request with { Subject = subject with { QuoteRef = subject.QuoteRef with { QuoteVersion = "" } } },
            request with { Subject = subject with { FormatRef = subject.FormatRef with { Revision = "" } } },
            request with { Purpose = "PRODUCT_REFERENCE" },request with { RequiredFieldPaths = [] },
            request with { ExpectedEstimateControlRevision = 2 },request with { CapturedFactDigest = new string('f',64) },
            request with { ActorPolicyRef = "旧策略" },request with { Subject = subject with { Tenant = Guid.NewGuid() } } })
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Hold(bad));
        await owner.WithdrawAsync(id,1,Guid.NewGuid(),receipt.Control.ETag,new(target,1,"WITHDRAW","停止参考"));
        Assert.Equal("EST_FACT_CHANGED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Hold(request))).Message);
        Assert.Equal(0,await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_estimate_price_v2.usages WHERE tenant_id={h.Tenant} AND estimate_id={id}
            """).SingleAsync());

        Task<EstimateFactResultV2> Hold(EstimateFactRequestV2 r) =>
            f.Price.WriteForEstimate((a,t) => owner.HoldEstimateFacts(a,r,t),default,true);
    }

    // 只在真正穿过 pg_locks 去重条件的行上计数，事务局部设置随保存点回滚，不向事实表写探针。
    private sealed class VersionLockCounter : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,CommandEventData eventData,
            InterceptionResult<int> result,CancellationToken cancellationToken = default)
        {
            const string acquire = "pg_catalog.pg_advisory_xact_lock(locks.id)";
            command.CommandText = command.CommandText.Replace(acquire,acquire + """
                , pg_catalog.set_config('wp0409.physical_locks',
                    (coalesce(nullif(pg_catalog.current_setting('wp0409.physical_locks',true),''),'0')::int + 1)::text,true)
                """,StringComparison.Ordinal);
            return ValueTask.FromResult(result);
        }
    }
}
