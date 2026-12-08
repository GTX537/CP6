using System.Text.Json;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.RmaFormalStoreV1;

namespace CP6.Core.Services.Wms;

public partial class StockMovementService
{
    internal async Task<ReturnStockResponseV1> ApplyClaimCorrectionWithinOwnerAsync(OperationsAccessV1 parent,
        IStockQuantitySourceV1 provider, StockSourceCanonicalV1 locator, Guid command, CancellationToken ct)
    {
        RequireParentTransaction();
        var reader = await StockPostingDisclosureV1.StockReader(parent, ct);
        var admission = await provider.ReadClaimCorrectionAsync(_db, reader, locator, false, ct)
            ?? throw StockBirthDisclosureV1.Hidden();
        var correction = admission.Intent;
        var original = await ReadSourcePostingWithinOwnerAsync(parent, provider, correction.OriginalPlan, ct);
        var originalPlan = await provider.ReadPlanAsync(_db, reader, correction.OriginalPlan, ct)
            ?? throw StockBirthDisclosureV1.Hidden();
        if (!MatchesClaimCorrection(reader, originalPlan.Scope, admission, correction) ||
            locator != correction.Locator || locator.Producer != provider.Producer ||
            original.Status != "SUCCEEDED" || original.OperationId != correction.OriginalOperation ||
            original.Result?.RelatedMovementIds.Contains(correction.OriginalMovement) != true ||
            originalPlan.Manifest.PostingKind is not ("SHIP" or "CONSUME"))
            throw StockBirthDisclosureV1.Hidden();
        await StockQuantityControlV1.RequireReadablePools(reader, [correction.Pool.PoolId], ct);
        var subjectPools = await StockClaimBalanceV1.AffectedPools(_db, correction.Claim,
            await StockCommittedCutV1.Capture(_db, ct), ct);
        if (subjectPools.Length == 0) throw StockBirthDisclosureV1.Hidden();
        await StockQuantityControlV1.RequireReadablePools(reader, subjectPools, ct);

        if (correction.Command == Guid.Empty || correction.Claim == Guid.Empty || correction.Binding == Guid.Empty ||
            correction.Range.RootId == Guid.Empty || !IsClaimCorrectionProof(correction.Approval) ||
            !IsClaimCorrectionProof(correction.RestoreClaimAuthority) || !IsClaimCorrectionProof(correction.SourceClosure))
            throw Error("STOCK_CORRECTION_CLAIM_RESTORE_UNPROVEN",422);

        var cut = new StockPostingSourceCutV1(locator, locator, "CORRECTION_APPLY", correction.Approval,
            Digest(new { originalPlan.Scope.Environment, originalPlan.Scope.Mode, originalPlan.Scope.Sandbox, originalPlan.Manifest.Scope }),
            Digest(correction), [], [correction.Range.RootId], [correction.Claim]);
        async Task<bool> CanRead(StockPostingOriginalV1 result, CancellationToken token) =>
            await ReadQuantityOriginal(reader, provider, result, token) is not null;
        var previous = await StockPostingSourceLedgerV1.Observe(_db, cut, CanRead, ct);
        if (command != correction.Command) throw Error("STOCK_ORIGINAL_COMMAND_REQUIRED",409);
        if (previous is not null)
            return await ReadQuantityOriginal(reader, provider, previous, ct) ?? throw StockBirthDisclosureV1.Hidden();

        var writer = await parent.ActionAsync(OperationsOwnerV1.Stock, "edit", ct);
        async Task RequireCurrent(CancellationToken token)
        {
            var current = await provider.ReadClaimCorrectionAsync(_db, writer, locator, true, token);
            if (!MatchesClaimCorrection(writer, originalPlan.Scope, current, correction))
                throw Error("STOCK_CORRECTION_CLAIM_RESTORE_UNPROVEN",422);
        }
        var participant = (await StockPostingSourceLedgerV1.Hold(_db, [cut], CanRead, ct)).Single();
        if (participant.Original is { } recovered)
            return await ReadQuantityOriginal(reader, provider, recovered, ct) ?? throw StockBirthDisclosureV1.Hidden();
        if (await TryReadSourceCommand(parent, provider, command, ct) is not null)
            throw Error("COMMAND_BINDING_CONFLICT",409);
        await RequireCurrent(ct);
        if (await StockQuantityControlV1.CurrentRevision(_db, correction.Claim, ct) != correction.ClaimRevision ||
            await StockQuantityControlV1.HasStagedAction(_db, correction.Claim, ct))
            throw Error("STOCK_CLAIM_VERSION_CONFLICT",409);
        var inverse = await StockPostingLegsV1.Reverse(_db, [correction.OriginalMovement],
            new(locator.Producer, locator.ExecutionKey, "CORRECTION_APPLY"), [correction.Range], ct, correction);
        await StockControlRangesV1.CheckPosting(_db, inverse, [], ct);

        var line = await _db.Database.SqlQuery<string>($"""
            SELECT line_key AS "Value" FROM cp6_stock_posting_v1.legs
            JOIN cp6_stock_posting_v1.pool_writes USING(tenant_id,movement_id)
            WHERE tenant_id={_db.CurrentTenantId} AND terminal_owner={QuantityOwner}
              AND terminal_id={correction.OriginalOperation} AND movement_id={correction.OriginalMovement}
              AND pool_id={correction.Pool.PoolId}
            """).SingleOrDefaultAsync(ct);
        if (line is null || await ControlPoolRevision(correction.Pool.PoolId,ct) != correction.Pool.Revision)
            throw Error("STOCK_POOL_VERSION_CONFLICT",409);
        var oldIntent = await _db.Database.SqlQuery<byte[]>($"""
            SELECT original_intent AS "Value" FROM cp6_stock_posting_v1.results
            WHERE tenant_id={_db.CurrentTenantId} AND owner={QuantityOwner} AND terminal_id={correction.OriginalOperation}
            """).SingleAsync(ct);
        using var originalDocument=JsonDocument.Parse(oldIntent);
        var originalLine=originalDocument.RootElement.GetProperty("lines").Deserialize<StockPostingLineAuthorityV1[]>(RmaFormalStoreV1.Json)!
            .Single(f=>f.LineKey==line);
        // 恢复预留份额，原分配或拣货状态仍留在历史原件中。
        StockPostingClaimV1[] restored=[new(correction.Claim,correction.Binding,
            correction.ClaimRevision.ToString(System.Globalization.CultureInfo.InvariantCulture),[correction.Range],"RESERVED")];
        using var inherited=InheritTransactions(writer);
        var id=Guid.NewGuid();
        var movements=await ApplyQuantityLine(writer,"CORRECTION_APPLY",id,inverse,originalLine with { Claims=restored },ct);
        var ledger=await StockMovementSequenceV1.Entries(_db,movements,ct);
        var version=new ReturnStockPoolVersionV1(correction.Pool.PoolId, await ControlPoolRevision(correction.Pool.PoolId,ct));
        var result=new ReturnStockResultV1(new(QuantityOwner,id.ToString("D"),"1"),movements.Single(),correction.Claim,
            null,null,null,movements,null,null,ledger,
            [new(inverse.LineKey,correction.Range.RootId,RmaRangeSetV1.Text(inverse.To.Delta))],[version],cut.BusinessDigest);
        var response=new ReturnStockResponseV1(id,new(locator.Producer,locator.ExecutionKey,command),
            "SUCCEEDED","COMMITTED",result,"APPLIED",false,[],[],"1",[],true,originalPlan.Scope.Mode=="DEMO","STK-QUANTITY-SOURCE/1");
        var terminal=new StockPostingOriginalV1(QuantityOwner,id,Digest(response));
        var intent=correction.OriginalPlan;
        await _db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_stock_posting_v1.results(tenant_id,owner,terminal_id,intent_id,command_id,actor_id,body,original_intent)
            VALUES({_db.CurrentTenantId},{QuantityOwner},{id},{intent.Id},{command},{writer.ActorId},{Encode(response)},
                {Encode(new { intent,originalPlan.Scope.Environment,originalPlan.Scope.Mode,originalPlan.Scope.Sandbox,ClaimCorrection=correction })})
            """,ct);
        await StockPostingLegsV1.Record(_db,terminal,inverse,movements,inverse.Spans,ct);
        await StockControlRangesV1.Spend(_db,terminal,inverse.LineKey,restored,ct,correction.OriginalOperation);
        await participant.Record(terminal,ct);
        await StockClaimBalanceV1.RequireConserved(_db,correction.Claim,ct);
        await participant.BindCommand(command,terminal,ct);
        await participant.Enqueue("STOCK_QUANTITY_POSTED",terminal,Encode(new { correction,result }),ct);
        await StockPostingDisclosureV1.Require(_db,parent,response,ct);
        reader.AtCommit(token=>StockQuantityControlV1.RequireReadablePools(reader,subjectPools,token));
        writer.AtCommit(RequireCurrent);
        return response;
    }

    private bool MatchesClaimCorrection(OperationsAccessV1 access,StockPostingScopeV1 original,
        StockClaimCorrectionAdmissionV1? admitted,StockClaimCorrectionV1 correction)
        => admitted is not null && access.OwnsContext(_db) && admitted.Intent==correction &&
           admitted.Scope.Tenant==_db.CurrentTenantId && admitted.Scope.Actor==access.ActorId &&
           admitted.Scope.Environment==original.Environment && admitted.Scope.Mode==original.Mode &&
           admitted.Scope.Sandbox==original.Sandbox &&
           ReferenceEquals(admitted.Scope.Transaction,_db.Database.CurrentTransaction);

    private static bool IsClaimCorrectionProof(FulfilmentRefV1? proof)
        => proof is { Digest.Length:64 } && proof.Digest.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f') &&
           !string.IsNullOrWhiteSpace(proof.Owner) && !string.IsNullOrWhiteSpace(proof.Id) &&
           !string.IsNullOrWhiteSpace(proof.Version);
}
