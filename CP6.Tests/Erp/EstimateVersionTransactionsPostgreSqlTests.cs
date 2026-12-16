using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static async Task<EstimateSealV2> PrepareSeal(EstimateSheetPriceOwnerV2 owner, EstimateFullDraftV2 draft,
        EstimateCalculationRunV2 run, string purpose)
    {
        var view = await owner.PreviewSealAsync(draft.EstimateId, new(draft.DraftRevision, run.Reference, purpose));
        return new(draft.DraftRevision, view.Plan, view.RequiredAssumptionAcknowledgements, view.Disclosure.Digest, "隔离核对");
    }

    [CurrentPermissionPostgresFact]
    public async Task EstimateVersion_WP0409_journal_savepoints_never_recover_uncommitted_receipt()
    {
        await using var h = await Seed();
        var f = await PrepareEstimateSheetPrices(h,materialCount: 1);
        var (draft,run) = await SealSource(f);
        var input = await PrepareSeal(f.Estimate,draft,run,"原键查回");
        var actual = (await f.Estimate.SealAsync(draft.EstimateId,Guid.NewGuid(),draft.ETag,input)).Receipt;
        var key = Guid.NewGuid();
        var staged = actual with { CommandKey = key };
        staged = staged with { ReceiptHash = EstimateVersionRulesV2.HashWithout("EST-CMD-2",staged,"receiptHash") };
        const string owner = "Main.Erp.EstimateVersion.v2";
        var journal = new MainOwnerOperationJournalV1(h.Db);
        await using var reader = server.ContextForDatabase(TenantManagementPostgresFixture.Database,
            new TenantContext { CurrentTenantId = h.Tenant });
        var peer = new EstimateSheetPriceOwnerV2(reader,f.SourceFixture.Owner(reader),f.SourceFixture.Protection,TimeProvider.System);
        Assert.Equal(actual,(await peer.RecoverDraftOrCalculationAsync(actual.CommandKey)).Receipt);
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            var source = Assert.IsType<MainOwnerOperationJournalV1.Original>(await journal.Read(owner,actual.CommandKey,default));
            Task Stage() => journal.Store(owner,source.Contract,key,source.Actor,source.Input,staged,source.Objects,new { key },default);
            await tx.CreateSavepointAsync("before_receipt");
            await Stage();
            await Check(true);
            await tx.RollbackToSavepointAsync("before_receipt");
            await Check(false);
            await Stage();
            await tx.ReleaseSavepointAsync("before_receipt");
            await Check(true);
            await tx.RollbackAsync();
        }
        await Missing(f.Estimate);
        await Missing(peer);

        async Task Check(bool exists)
        {
            // 同连接原始行可见不等于已提交。公开恢复入口必须拒绝嵌套调用，独立连接只能看到缺失。
            Assert.Equal(exists,await journal.Read(owner,key,default) != null);
            Assert.Equal("AUTHORITY_FENCE_UNAVAILABLE",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                f.Estimate.RecoverDraftOrCalculationAsync(key))).Message);
            // 此时跨连接 A19 会等待授权根的共享锁。直接在第二个读事务核对日志快照，外层结束后再查 A19。
            await using var observation = await reader.Database.BeginTransactionAsync();
            var observed = new MainOwnerOperationJournalV1(reader);
            Assert.NotNull(await observed.ReadCommitted(owner,actual.CommandKey,default));
            Assert.Null(await observed.ReadCommitted(owner,key,default));
        }
        async Task Missing(EstimateSheetPriceOwnerV2 service) => Assert.Equal(404,
            (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.RecoverDraftOrCalculationAsync(key))).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task EstimateVersion_WP0409_plan_expiry_commit_loss_parent_and_outbox()
    {
        await using var h = await Seed();
        var f = await PrepareEstimateSheetPrices(h, materialCount: 1);
        var (draft, run) = await SealSource(f);
        var id = draft.EstimateId;
        var owner = f.Estimate;
        var input = await PrepareSeal(owner,draft,run,"依据一");
        var expiry = new SalesControlClock(input.Plan.ExpiresAt);
        var late = new EstimateSheetPriceOwnerV2(h.Db, f.Price, f.SourceFixture.Protection, expiry);
        Assert.Equal("CONTEXT_STALE", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            late.SealAsync(id,Guid.NewGuid(),draft.ETag,input))).Message);
        var key = Guid.NewGuid();
        var lost = new SheetPriceCommitProbe { LoseReply = true };
        await using (var writer = server.ContextForDatabase(TenantManagementPostgresFixture.Database,
            new TenantContext { CurrentTenantId = h.Tenant }, null, [lost]))
        {
            var peer = new EstimateSheetPriceOwnerV2(writer,f.SourceFixture.Owner(writer),f.SourceFixture.Protection,TimeProvider.System);
            Assert.Equal("COMMIT_UNKNOWN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                peer.SealAsync(id,key,draft.ETag,input))).Message);
        }
        var first = (await late.SealAsync(id,key,draft.ETag,input)).Receipt;
        Assert.Equal(1,first.Version.VersionNo);
        Assert.Equal(first, (await owner.RecoverDraftOrCalculationAsync(key)).Receipt);
        await owner.WithdrawAsync(id,1,Guid.NewGuid(),first.Control.ETag,new(first.Version,1,"WITHDRAW","保留原件"));
        var same = (await owner.SealAsync(id,Guid.NewGuid(),draft.ETag,input)).Receipt;
        Assert.Equal("NO_CHANGE",same.Outcome);
        Assert.Equal("WITHDRAWN",same.Control.State);
        var second = (await owner.SealAsync(id,Guid.NewGuid(),draft.ETag,await PrepareSeal(owner,draft,run,"依据二"))).Receipt;
        Assert.Equal(2,second.Version.VersionNo);
        Assert.Equal(first.Version,(await owner.ReadVersionAsync(id,2)).Version.ParentVersion);
        await owner.WithdrawAsync(id,2,Guid.NewGuid(),second.Control.ETag,new(second.Version,1,"WITHDRAW","停止引用"));
        Assert.Equal(4,await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_estimate_price_v2.version_outbox
            WHERE tenant_id={h.Tenant} AND estimate_id={id} AND version_no IN (1,2)
              AND ((aggregate_kind='VERSION' AND aggregate_version=version_no)
                OR (aggregate_kind='CONTROL' AND aggregate_version=2))
            """).SingleAsync());
        await owner.SaveFullDraftAsync(id,Guid.NewGuid(),draft.ETag,draft.Body with { Title = "修改调查内容" });
        Assert.Equal("RUN_NOT_CURRENT",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.SealAsync(id,Guid.NewGuid(),draft.ETag,input))).Message);
        Assert.Equal(second.Version,(await owner.ReadVersionAsync(id,2)).Version.Reference);
    }

    [CurrentPermissionPostgresFact]
    public async Task EstimateVersion_WP0409_product_adoption_replacement_rollback_recovery_and_correction()
    {
        await using var h = await Seed();
        var f = await PrepareEstimateSheetPrices(h,materialCount: 1);
        await EngineeringAction(h,"erp-product","edit");
        var owner = f.Estimate;
        var product = f.Policies[0].Material with { Purpose = "PRODUCT" };
        var (draft,run) = await SealSource(f,product);
        var id = draft.EstimateId;
        var first = (await owner.SealAsync(id,Guid.NewGuid(),draft.ETag,await PrepareSeal(owner,draft,run,"产品参考"))).Receipt;
        var second = (await owner.SealAsync(id,Guid.NewGuid(),draft.ETag,await PrepareSeal(owner,draft,run,"修订参考"))).Receipt;
        var original = new ProductEstimateCommandV2(Guid.NewGuid(),Guid.Parse(product.Id),product.Version,0,
            first.Version,1,run.Result.AssumptionBindings,first.DisclosureDigest!,null,"成本参考");
        var abort = new CalculationJournalFault("23514","回滚产品与采用");
        await using (var writer = server.ContextForDatabase(TenantManagementPostgresFixture.Database,
            new TenantContext { CurrentTenantId = h.Tenant }, null, [abort]))
        {
            var peer = new EstimateSheetPriceOwnerV2(writer,f.SourceFixture.Owner(writer),f.SourceFixture.Protection,TimeProvider.System);
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => peer.AdoptForProductAsync(original));
            Assert.Equal(1,abort.Attempts);
            await Counts(0,0);
        }
        var retry = new CalculationJournalFault("40001","整笔重试产品参考");
        await using (var writer = server.ContextForDatabase(TenantManagementPostgresFixture.Database,
            new TenantContext { CurrentTenantId = h.Tenant }, null, [retry]))
        {
            var peer = new EstimateSheetPriceOwnerV2(writer,f.SourceFixture.Owner(writer),f.SourceFixture.Protection,TimeProvider.System);
            await peer.AdoptForProductAsync(original);
            Assert.Equal(2,retry.Attempts);
        }
        var prior = await owner.AdoptForProductAsync(original);
        Assert.Equal("PRODUCT_REFERENCE",prior.Usage!.Purpose);
        Assert.False(prior.Usage.IsReusablePermit);
        Assert.Equal("KEY_REUSED_WITH_DIFFERENT_INTENT",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.AdoptForProductAsync(original with { Reason = "替换意图" }))).Message);
        await owner.WithdrawAsync(id,1,Guid.NewGuid(),first.Control.ETag,new(first.Version,1,"WITHDRAW","停止新参考"));
        Assert.Equal(prior.Usage.ReferenceId,(await owner.AdoptForProductAsync(original)).Usage!.ReferenceId);
        var correction = new EstimateCorrectionV2(Guid.NewGuid(),prior.Usage.ReferenceId,prior.Usage.Digest,prior.Consumer);
        var next = original with { CommandKey = Guid.NewGuid(), ExpectedRevision = 1, Correction = correction };
        Assert.Equal("VERSION_WITHDRAWN",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.AdoptForProductAsync(next))).Message);
        next = next with { Version = second.Version };
        Assert.Equal("Main.Product",prior.Consumer.Owner);
        var c = prior.Consumer;
        var missingOwner = JsonSerializer.Deserialize<EstimatePriceSourceRefV2>(
            JsonSerializer.Serialize(new { c.Id,c.Version,c.Digest,c.Purpose }))!;
        foreach (var wrong in new[] { correction with { OriginalReferenceId = Guid.NewGuid() },
            correction with { ExpectedOriginalReceiptDigest = new string('0',64) },
            correction with { OriginalConsumer = null! }, correction with { OriginalConsumer = missingOwner },
            correction with { OriginalConsumer = c with { Id = "" } },
            correction with { OriginalConsumer = c with { Id = Guid.NewGuid().ToString("D") } },
            correction with { OriginalConsumer = c with { Version = null! } },
            correction with { OriginalConsumer = c with { Version = c.Version + "0" } },
            correction with { OriginalConsumer = c with { Digest = "" } },
            correction with { OriginalConsumer = c with { Digest = new string('0',64) } },
            correction with { OriginalConsumer = c with { Owner = "Main.QTN" } } })
        {
            Assert.Equal("EST_CORRECTION_MISMATCH",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                owner.AdoptForProductAsync(next with { Correction = wrong }))).Message);
            await Counts(1,0);
        }
        var success = await owner.AdoptForProductAsync(next with
        {
            Correction = correction with { OriginalConsumer = prior.Consumer with { Id = prior.Consumer.Id.ToUpperInvariant() } }
        });
        Assert.Equal(success.Correction,(await owner.AdoptForProductAsync(next)).Correction);
        Assert.Equal("OWNER_CORRECTED",success.Correction!.State);
        Assert.Equal(2,success.Revision);
        Assert.Equal(second.Version,success.Usage!.Version);
        await Counts(2,1);
        await owner.WithdrawAsync(id,2,Guid.NewGuid(),second.Control.ETag,new(second.Version,1,"WITHDRAW","停止新参考"));
        var end = next with { CommandKey = Guid.NewGuid(), ExpectedRevision = 2, Version = null, ExpectedControlRevision = null,
            AcceptedAssumptions = [], DisclosureDigest = null, Correction = new(Guid.NewGuid(),success.Usage.ReferenceId,
                success.Usage.Digest,success.Consumer), Reason = "停止参考" };
        Assert.Null((await owner.AdoptForProductAsync(end)).Usage);
        await Counts(2,2,3);

        async Task Counts(int usages,int corrections,int? effects = null)
        {
            var totals = await h.Db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_estimate_price_v2.usages WHERE tenant_id={h.Tenant} AND estimate_id={id}
                UNION ALL SELECT count(*)::int FROM cp6_estimate_price_v2.usage_corrections WHERE tenant_id={h.Tenant}
                UNION ALL SELECT count(*)::int FROM cp6_estimate_price_v2.product_references WHERE tenant_id={h.Tenant}
                """).ToArrayAsync();
            Assert.Equal(new[] { usages,corrections,effects ?? usages },totals);
        }
    }
}
