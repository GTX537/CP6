using System.Globalization;
using CP6.Core.Services.ErpIntegration;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Erp.EstimateDraftRulesV2;
using static CP6.Core.Services.Erp.EstimateSheetPriceValuesV2;
using static CP6.Core.Services.Erp.EstimateVersionRulesV2;
using static CP6.Core.Services.Erp.SheetPriceOriginalReadV1;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Erp;

public sealed partial class EstimateSheetPriceOwnerV2
{
    private const string ProductReferenceOwner = "Main.Product";
    private const string ProductJournal = "Main.Erp.Product.EstimateReference.v2";
    private const string ProductPurpose = "PRODUCT_REFERENCE";

    private static string ProductKey(Guid id) => id.ToString("D");

    // 产品参考是独立、可追溯的产品业务修订。仅限已绑定的准确产品，不修改产品主档或工程发布资格。
    public Task<ProductEstimateResultV2> AdoptForProductAsync(ProductEstimateCommandV2 command,CancellationToken ct = default)
    {
        var intent = OperationsOwnerV1.Freeze(command);
        if (intent?.Correction is { } fix)
        {
            if (fix.OriginalConsumer == null || !Guid.TryParse(fix.OriginalConsumer.Id,out var originalId) || originalId == Guid.Empty)
                throw Invalid("EST_CORRECTION_MISMATCH");
            intent = intent with { Correction = fix with { OriginalConsumer = fix.OriginalConsumer with { Id = ProductKey(originalId) } } };
        }
        if (intent == null || intent.CommandKey == Guid.Empty || intent.ProductId == Guid.Empty ||
            !SheetPriceProfileCatalogV1.Revision(intent.ProductVersion) || intent.ExpectedRevision is < 0 or >= MaximumRevision ||
            !SheetPriceProfileCatalogV1.Code(intent.Reason,1000) || intent.AcceptedAssumptions == null ||
            intent.Correction?.CorrectionKey == Guid.Empty || intent.Version == null &&
            (intent.Correction == null || intent.ExpectedControlRevision != null || intent.AcceptedAssumptions.Length != 0 || intent.DisclosureDigest != null))
            throw Failure("PRODUCT_REFERENCE_INVALID",400);
        var fingerprint = Encode(new { digest = CommercialCanonicalV1.Digest("PRODUCT-ESTIMATE-REQUEST-2",intent) });
        return Retry(() => prices.WriteForProductReference(async (productRead,access,token) =>
        {
            var read = await RequireEstimateRead(access,token);
            await store.RequireFullCatalog(token);
            await prices.LockProductReferenceCommand(intent.CommandKey,intent.Correction?.CorrectionKey,token);
            var product = await CommercialProductIdentityReader.ReadOwnedAsync(db,productRead,intent.ProductId,null,token);
            if (await journal.ReadCommitted(ProductJournal,intent.CommandKey,token) is { } entry)
            {
                if (entry.Actor != access.ActorId || entry.State != "COMMITTED" || entry.Contract != "PRODUCT-ESTIMATE/2" ||
                    entry.Objects.FirstOrDefault() != intent.ProductId) throw Missing();
                var history = await ProductReference(intent.ProductId,intent.CommandKey,token) ?? throw EstimateVersionStoreV2.Corrupt();
                await DiscloseProductReferences(access,read,history,token);
                if (!Matches(entry,fingerprint)) throw Failure("KEY_REUSED_WITH_DIFFERENT_INTENT");
                if (!Encode(history.Result).AsSpan().SequenceEqual(entry.Result)) throw EstimateVersionStoreV2.Corrupt();
                return history.Result;
            }

            var edit = await access.ActionAsync(OperationsOwnerV1.Product,"edit",token);
            if (!await edit.Products().AnyAsync(p => p.Id == intent.ProductId,token)) throw Missing();
            edit.AtCommit(async last =>
            {
                if (!await edit.Products().AnyAsync(p => p.Id == intent.ProductId,last)) throw Missing();
            });
            if (product.Version != intent.ProductVersion || product.Source.GetProperty("isDeleted").GetBoolean())
                throw Failure("PRODUCT_REFERENCE_STALE",412);
            var native = new EstimatePriceSourceRefV2(product.Reference.Owner,ProductKey(product.ProductId),
                product.Version,product.Digest,"PRODUCT");
            var prior = await ProductReference(intent.ProductId,null,token);
            if (prior != null) await DiscloseProductReferences(access,read,prior,token);
            if ((prior?.Result.Revision ?? 0) != intent.ExpectedRevision) throw Failure("PRODUCT_REFERENCE_STALE",412);
            var original = prior?.Result.Usage;
            if ((original == null) != (intent.Correction == null)) throw Invalid("EST_CORRECTION_REQUIRED");
            var revision = intent.ExpectedRevision + 1;
            var decidedAt = Now(clock);
            var content = new { product = native,revision,previous = prior?.Result.Consumer,intent,access.ActorId,decidedAt };
            var consumer = new EstimatePriceSourceRefV2(ProductReferenceOwner,native.Id,revision.ToString(CultureInfo.InvariantCulture),
                CommercialCanonicalV1.Digest("PRODUCT-ESTIMATE-REFERENCE-2",content),ProductPurpose);
            var decision = new EstimatePriceEvidenceRefV2(ProductReferenceOwner,intent.CommandKey.ToString("D"),
                CommercialCanonicalV1.Digest("PRODUCT-ESTIMATE-DECISION-2",new { content,consumer,access.ReadScopeVersion }));
            var enabled = intent.Version is { } target
                ? await GuardAdoption(access,read,target,intent.ExpectedControlRevision,intent.AcceptedAssumptions,
                    intent.DisclosureDigest,native,token) : null;
            // 当前保护先于估算根；按标识排序，最后才取得消费侧业务头。
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                SELECT 1 FROM public."T_ProductMaster" WHERE "TenantId"={db.CurrentTenantId} AND "Id"={intent.ProductId} FOR SHARE
                """,token);
            if ((await CommercialProductIdentityReader.ReadOwnedAsync(db,productRead,intent.ProductId,null,token)).Reference != product.Reference)
                throw Failure("PRODUCT_REFERENCE_STALE",412);
            foreach (var id in new[] { intent.Version?.EstimateId, original?.Version.EstimateId }.OfType<Guid>().Distinct().Order())
                await prices.LockEstimateDraft(id,token);
            await prices.LockProductReference(intent.ProductId,token);
            if ((await ProductReference(intent.ProductId,null,token))?.Result.Consumer != prior?.Result.Consumer)
                throw Failure("PRODUCT_REFERENCE_STALE",412);
            await CaptureCalculationCut(db,token);
            EstimateUseReceiptV2? usage = null;
            if (enabled != null)
            {
                var input = new EstimateUseInputV2(intent.Version!,intent.ExpectedControlRevision!.Value,ProductPurpose,consumer,
                    CommercialCanonicalV1.Digest("PRODUCT-ESTIMATE-INTENT-2",content),intent.CommandKey,intent.AcceptedAssumptions,decision);
                usage = await EnlistUse(access,input,enabled,token);
            }
            EstimateCorrectionReceiptV2? correction = null;
            if (intent.Correction is { } c)
                correction = await EnlistCorrection(access,new(c.CorrectionKey,c.OriginalReferenceId,c.ExpectedOriginalReceiptDigest,
                    c.OriginalConsumer,consumer,decision,intent.Reason),original!,token);
            var result = new ProductEstimateResultV2(intent.CommandKey,revision,consumer,usage,correction);
            var saved = new ProductEstimateReferenceV2(intent,access.ActorId,decidedAt,native,prior?.Result.Consumer,result);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_estimate_price_v2.product_references
                  (tenant_id,product_id,revision,command_key,reference_id,corrected_id,body)
                VALUES({db.CurrentTenantId},{intent.ProductId},{revision},{intent.CommandKey},{usage?.ReferenceId},
                  {correction?.OriginalReferenceId},{versions.Protect(saved)})
                """,token);
            await journal.Store(ProductJournal,"PRODUCT-ESTIMATE/2",intent.CommandKey,access.ActorId,fingerprint,result,
                [intent.ProductId],new { access.ActorId,access.ReadScopeVersion,consumer,decision,intent.Reason },token);
            return result;
        },ct),ct);
    }

    private async Task<ProductEstimateReferenceV2?> ProductReference(Guid id,Guid? key,CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_estimate_price_v2.product_references
            WHERE tenant_id={db.CurrentTenantId} AND product_id={id} AND command_key=coalesce({key}::uuid,command_key)
            ORDER BY revision DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);
        if (row == null) return null;
        var saved = versions.Open<ProductEstimateReferenceV2>(row);
        if (saved.Intent.ProductId != id || key.HasValue && saved.Result.CommandKey != key) throw EstimateVersionStoreV2.Corrupt();
        return saved;
    }

    private async Task DiscloseProductReferences(OperationsAccessV1 access,OperationsAccessV1 read,
        ProductEstimateReferenceV2 history,CancellationToken ct)
    {
        if (history.Result.Usage is { } usage)
        {
            var (data,_,_) = await OpenVersion(access,read,usage.Version.EstimateId,usage.Version.VersionNo,ct);
            if (data.Version.Reference != usage.Version || usage.Consumer != history.Result.Consumer)
                throw EstimateVersionStoreV2.Corrupt();
        }
        if (history.Result.Correction is { } correction)
        {
            var prior = await OriginalUse(correction.OriginalReferenceId,ct);
            if (prior.Digest != correction.OriginalReceiptDigest) throw EstimateVersionStoreV2.Corrupt();
            await OpenVersion(access,read,prior.Version.EstimateId,prior.Version.VersionNo,ct);
        }
    }
}

public sealed partial class SheetPricePublicationV1
{
    // 由产品权限入口控制真实外层事务。EST、价格与产品编辑权限都登记到同一次最终复核。
    internal async Task<T> WriteForProductReference<T>(
        Func<OperationsAccessV1,OperationsAccessV1,CancellationToken,Task<T>> body,CancellationToken ct)
    {
        try
        {
            return await owner.ExecuteAsync(OperationsOwnerV1.Product,"query",true,async (product,token) =>
            {
                var access = await product.SourceAsync(SheetPricePreflightV1.Resource,token);
                await RequireReadScope(access,token);
                return await body(product,access,token);
            },ct);
        }
        catch (OrderPriceCorrectionException ex) when (ex.Message == "OPERATIONS_OUTCOME_UNKNOWN")
        { throw Error("COMMIT_UNKNOWN",503,ex); }
        catch (OrderPriceCorrectionException ex) when (HideOwnerFailure(ex,true)) { throw Missing(); }
    }

    internal Task LockProductReference(Guid id,CancellationToken ct) =>
        store.Lock("product-estimate-reference",[id.ToString("D")],ct);

    internal Task LockProductReferenceCommand(Guid key,Guid? correction,CancellationToken ct) =>
        store.Lock("product-estimate-command",new[] { (Guid?)key,correction }.OfType<Guid>().Distinct().Order()
            .Select(x => x.ToString("D")).ToArray(),ct);
}
