using CP6.Core.Services.ErpIntegration;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Erp.EstimateDraftRulesV2;
using static CP6.Core.Services.Erp.EstimateSheetPriceValuesV2;
using static CP6.Core.Services.Erp.EstimateVersionRulesV2;
using static CP6.Core.Services.Erp.SheetPriceOriginalReadV1;

namespace CP6.Core.Services.Erp;

public sealed partial class EstimateSheetPriceOwnerV2
{
    private sealed record HeldVersion(EstimateVersionOriginalV2 Data, EstimateCalculationGuardV2[] Guards);

    private async Task<HeldVersion> GuardAdoption(OperationsAccessV1 access,OperationsAccessV1 read,EstimateVersionRefV2 target,
        long? expected,EstimatePriceBindingRefV2[] accepted,string? disclosure,EstimatePriceSourceRefV2 product,CancellationToken ct)
    {
        var (data,draft,run) = await OpenVersion(access,read,target.EstimateId,target.VersionNo,ct);
        var v = data.Version;
        if (v.Reference != target || expected is null) throw Invalid("EST_VERSION_MISMATCH");
        Confirm(accepted,v.AcknowledgedAssumptions);
        if (disclosure != v.Disclosure.Digest) throw Invalid("DISCLOSURE_ACK_MISMATCH");
        var input = FromRun(draft,run);
        if (input.Resolve(v.Body.Product,"PRODUCT").Source != product) throw Invalid("PRODUCT_REFERENCE_MISMATCH");
        var guards = await GuardCalculationSources(access,input,ct);
        await RequireMainClaim(access,draft,true,ct);
        if (Sources(run,guards) != data.SourceSetDigest) throw Failure("EST_SOURCE_STALE",412);
        return new(data,guards.ToArray());
    }

    // I03 不开启事务。仅从已经核实当前身份、准确产品、版本和决定的消费用例进入。
    private async Task<EstimateUseReceiptV2> EnlistUse(OperationsAccessV1 access,EstimateUseInputV2 input,
        HeldVersion held,CancellationToken ct)
    {
        if (!access.HoldsWriteFence || !access.OwnsContext(db) || db.Database.CurrentTransaction == null ||
            !AdoptionConsumer(input.Consumer) || input.Purpose != input.Consumer.Purpose ||
            input.Decision.Owner != input.Consumer.Owner || input.Version != held.Data.Version.Reference)
            throw Failure("OWNER_PARTICIPANT_UNPROVEN",503);
        var control = await versions.Control(input.Version,ct);
        if (control.State != "AVAILABLE") throw Failure("VERSION_WITHDRAWN");
        if (control.ControlRevision != input.ExpectedControlRevision) throw Failure("EST_CONTROL_STALE",412);
        var guards = held.Guards.Select(g => new EstimateUseGuardV2(g.Binding,g.Source,"ADOPT",input.ConsumerIntentDigest,
            g.ControlVersion,"USABLE",new(g.Source.Owner,g.Source.Id,g.EvidenceDigest),[],null,true)).ToArray();
        var r = new EstimateUseReceiptV2(Guid.NewGuid(),input.UseKey,input.Version,input.Purpose,input.Consumer,
            input.ConsumerIntentDigest,control.ControlRevision,guards,Confirm(input.AcceptedAssumptions,held.Data.Version.AcknowledgedAssumptions),
            input.Decision,Now(clock),"",false);
        r = r with { Digest = HashWithout("EST-USE-1",r,"digest") };
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_estimate_price_v2.usages
              (tenant_id,reference_id,estimate_id,version_no,control_revision,consumer_owner,consumer_id,consumer_version,purpose,use_key,body)
            VALUES({db.CurrentTenantId},{r.ReferenceId},{r.Version.EstimateId},{r.Version.VersionNo},{r.ControlRevision},
              {r.Consumer.Owner},{r.Consumer.Id},{r.Consumer.Version},{r.Purpose},{r.UseKey},{versions.Protect(r)})
            """,ct);
        return r;
    }

    private async Task<EstimateUseReceiptV2> OriginalUse(Guid id,CancellationToken ct)
    {
        var bytes = await db.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_estimate_price_v2.usages
            WHERE tenant_id={db.CurrentTenantId} AND reference_id={id}
            """).SingleOrDefaultAsync(ct) ?? throw Missing();
        var usage = versions.Open<EstimateUseReceiptV2>(bytes);
        if (usage.ReferenceId != id || usage.Digest != HashWithout("EST-USE-1",usage,"digest"))
            throw EstimateVersionStoreV2.Corrupt();
        return usage;
    }

    // I05 仅核旧采用的披露和原证据。已撤回的旧版不得重新进入前向使用门。
    private async Task<EstimateCorrectionReceiptV2> EnlistCorrection(OperationsAccessV1 access,EstimateCorrectionInputV2 input,
        EstimateUseReceiptV2 previous,CancellationToken ct)
    {
        var next = input.SuccessorConsumer;
        if (!access.HoldsWriteFence || !access.OwnsContext(db) || db.Database.CurrentTransaction == null ||
            input.OriginalConsumer != previous.Consumer || input.OriginalReferenceId != previous.ReferenceId ||
            input.ExpectedOriginalReceiptDigest != previous.Digest || next.Owner != previous.Consumer.Owner ||
            next.Id != previous.Consumer.Id || !AdoptionConsumer(next) || next.Purpose != previous.Consumer.Purpose ||
            next.Version == previous.Consumer.Version ||
            input.Decision.Owner != next.Owner || (await OriginalUse(previous.ReferenceId,ct)).Digest != previous.Digest)
            throw Invalid("EST_CORRECTION_MISMATCH");
        if (await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_estimate_price_v2.usage_corrections
              WHERE tenant_id={db.CurrentTenantId} AND consumer_owner={next.Owner}
                AND (reference_id={previous.ReferenceId} OR correction_key={input.CorrectionKey})) AS "Value"
            """).SingleAsync(ct)) throw Failure("KEY_REUSED_WITH_DIFFERENT_INTENT");
        var receipt = new EstimateCorrectionReceiptV2(input.CorrectionKey,previous.ReferenceId,previous.Digest,
            next,"OWNER_CORRECTED",Now(clock),"");
        receipt = receipt with { Digest = HashWithout("EST-USE-CORRECTION-RECEIPT-1",receipt,"digest") };
        var original = new EstimateCorrectionOriginalV2(input,CommercialCanonicalV1.Digest("EST-USE-CORRECTION-1",input),receipt);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_estimate_price_v2.usage_corrections(tenant_id,reference_id,correction_key,consumer_owner,body)
            VALUES({db.CurrentTenantId},{previous.ReferenceId},{input.CorrectionKey},{next.Owner},{versions.Protect(original)})
            """,ct);
        return receipt;
    }
}
