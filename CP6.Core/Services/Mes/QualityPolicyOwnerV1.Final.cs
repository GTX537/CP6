using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static CP6.Core.Services.Mes.QualityPolicyRules;
using static CP6.Core.Services.Mes.QualityEffectCoordinatesV1;

namespace CP6.Core.Services.Mes;

public sealed partial class QualityPolicyOwnerV1
{
    internal const string InspectionConsumer = "MES_QUALITY_INSPECTION";

    internal sealed class FinalGuard
    {
        internal required NpgsqlTransaction Transaction { get; init; }
        internal required Guid Actor { get; init; }
        internal required QualityEffectIdentityV1 Effect { get; init; }
        internal required string BusinessDigest { get; init; }
        internal required Mapped Decision { get; init; }
        internal required QualityGuardOriginalV1 Original { get; init; }
        internal EngineeringSourceRefV1[]? StockOriginals { get; init; }
        internal QualityUseFactV1? ExpectedUse { get; set; }
    }

    internal async Task<QualityUseFactV1?> OriginalUseAsync(CP6Context transaction, OperationsAccessV1 caller,
        QualityEffectIdentityV1 effect,CancellationToken ct)
    {
        try { return await ReadOriginalUse(transaction,caller,effect,ct); }
        catch (OrderPriceCorrectionException e) when (OriginalNotVisible(e)) { return null; }
        catch (CP6.Core.Services.Sys.ScopeAuthorizationExceptionV1 e) when (e.Status is 403 or 404) { return null; }
    }

    private async Task<QualityUseFactV1?> ReadOriginalUse(CP6Context transaction, OperationsAccessV1 caller,
        QualityEffectIdentityV1 effect, CancellationToken ct)
    {
        RequireParticipant(transaction, caller);
        var qa = await caller.SourceAsync(OperationsOwnerV1.Quality, ct);
        var lease=await fence.AcquireAsync(ct);
        caller.AtCommit(t=>fence.ValidateAsync(lease,t));
        var reader=effect.Consumer==InspectionConsumer ? null : ResultReader(effect.Consumer);
        var key=QualityCurrentStoreV1.UseKey(effect);
        // 一个消费者、同一来源和 part 先逐份走普通业务结果读门，再取原意图键。
        foreach (var row in await CurrentStore().UsesForSource(effect,ct))
        {
            var fact=QualityPolicyStoreV1.Decode<QualityUseFactV1>(row.Body,row.Digest);
            if (fact.Effect.Consumer!=effect.Consumer || fact.Effect.Source!=effect.Source || fact.Effect.PartKey!=effect.PartKey ||
                Digest(fact.Guard)!=fact.GuardDigest || fact.Guard.UseKey!=QualityCurrentStoreV1.UseKey(fact.Effect))
                throw Error("QAP_ORIGINAL_UNAVAILABLE",503);
            try { await ReadUseEvidence(caller,qa,reader,fact,ct); }
            catch (OrderPriceCorrectionException e) when (OriginalNotVisible(e)) { continue; }
            catch (CP6.Core.Services.Sys.ScopeAuthorizationExceptionV1 e) when (e.Status is 403 or 404) { continue; }
            catch (OrderPriceCorrectionException e) when (fact.Guard.UseKey!=key && e.Status==503) { continue; }
            if (fact.Guard.UseKey!=key) continue;
            if (effect!=fact.Effect) throw Error("SAME_KEY_DIFFERENT_PAYLOAD",409);
            return fact;
        }
        return null;
    }

    private async Task ReadUseEvidence(OperationsAccessV1 caller,OperationsAccessV1 qa,IQualityConsumerResultSourceV1? reader,
        QualityUseFactV1 fact,CancellationToken ct)
    {
        var effect=fact.Effect;
        var proof=reader==null ? null : await RegisteredResult(caller,effect,ct,reader) ?? throw Hidden();
        await ReadTaskEvidence(qa, fact.TaskContext, ct);
        if (fact.StockOriginals != null) await ReadEvidence(qa,Store(),fact.StockOriginals,ct);
        foreach (var r in new[] { fact.Resolution.Policy, fact.Resolution.Plan, fact.Resolution.Ground }.OfType<QualityPolicyRefV1>())
            if ((await Read(qa, Store(), r.Id, r.Version, r.Revision, ct)).Reference != r) throw Hidden();
        await ReadSamplingEvidence(qa, Store(), fact.Resolution, ct);
        if (effect.Consumer == InspectionConsumer)
        {
            var result = fact.Result.OriginalResults.Single();
            var entry = await db.QualityInspections.AsNoTracking().Where(q => q.Id == result.Id)
                .Select(q => q.WorkOrderNo).SingleOrDefaultAsync(ct) ?? throw Hidden();
            if (await OriginalInspection(caller, entry, Guid.ParseExact(result.Version,"D"), null, ct) == null) throw Hidden();
        }
        else
        {
            if (Digest(proof) != Digest(fact.Result)) throw Hidden();
            await ReadEvidence(qa,Store(),proof!.OriginalResults.Where(r=>r.Owner!=effect.Consumer),ct);
        }
    }

    private async Task<FinalGuard> BeginGuard(OperationsAccessV1 access, Mapped selected, QualityEffectIdentityV1 effect,
        string businessDigest, CancellationToken ct,QualityStockAdmissionV1? admission=null, bool iqcCurrent=false)
    {
        var context = selected.Context ?? throw Error(selected.Resolution.Reason ?? "FAMILY_CURRENT_UNAVAILABLE");
        if (!EngineeringProductValuesV1.ValidDigest(businessDigest) || !EngineeringProductValuesV1.ValidText(effect.OwnerIntentKey, 256) ||
            context.Mapping.Source != effect.Source || context.Mapping.PartKey != effect.PartKey) throw Error("QAP_SOURCE_MISMATCH");
        bool allowed = effect.Kind switch
        {
            "TASK_CONTEXT_BIND" => selected.Resolution.Mode == "REQUIRED" && context.FamilyId != null,
            "PHYSICAL_RECEIPT" => selected.Resolution.Mode is "REQUIRED" or "NONE" or "EXEMPT",
            "QUALITY_SKIP_APPLICATION" => selected.Resolution.Mode is "NONE" or "EXEMPT" && selected.Resolution.Ground != null,
            // IQC 后继的普通库存应用需要专业当前处置，由登记消费者的完整成功结果证明。
            "ORDINARY_STOCK_USE" => selected.Resolution.Mode == "REQUIRED" && context.FamilyId != null,
            "QUALITY_APPLY" => iqcCurrent && admission != null && selected.Resolution.Mode == "REQUIRED" && context.FamilyId != null,
            _ => false
        };
        if (!allowed) throw Error("QAP_EFFECT_NOT_AUTHORIZED");
        if (effect.Kind == "ORDINARY_STOCK_USE")
        {
            var cut = await ReadDirectory(access,new(context.Mapping.Domain,context.Mapping.Stage), context.DirectoryRevision, ct);
            if (admission == null || admission.Disposition.Owner == Wms.IqcQualityNoticeV1.Owner && !iqcCurrent ||
                !AllowsOrdinaryUse(cut, context.FamilyId, admission.Disposition, context.CanonicalRanges, iqcCurrent))
                throw Error("FAMILY_OBLIGATION_OPEN");
        }
        if (await CurrentStore().Use(effect,ct)!=null)
        {
            var original=await OriginalUseAsync(db,access,effect,ct) ?? throw Hidden();
            if (original.Effect!=effect || original.BusinessDigest!=businessDigest ||
                !original.TaskContext.LocalRanges.SequenceEqual(context.LocalRanges)) throw Error("SAME_KEY_DIFFERENT_PAYLOAD",409);
            throw Error("QAP_ORIGINAL_COMMAND_REQUIRED",409);
        }
        var guard = new FinalGuard { Transaction = CurrentStore().Transaction(), Actor = access.ActorId,
            Effect = effect, BusinessDigest = businessDigest, Decision = selected,
            Original=new(db.CurrentTenantId,fence.EnvironmentId,runtime.EvidenceMode,access.ActorId,QualityCurrentStoreV1.UseKey(effect),
                Digest(context),Digest(new {context,resolution=selected.Resolution}),context.DirectoryDigest,businessDigest,
                selected.Resolution.Mode=="REQUIRED"?"REQUIRES_INSPECTION":"EXPLICIT_SKIP"),
            StockOriginals=admission?.Evidence.Append(admission.Disposition).Distinct().ToArray() };
        access.AtCommit(async t =>
        {
            var store = CurrentStore();
            if (!ReferenceEquals(guard.Transaction, store.Transaction()) || guard.ExpectedUse is not { } use ||
                use.Guard != guard.Original || use.GuardDigest != Digest(guard.Original) ||
                !await store.MatchesUse(use, guard.Actor, t))
                throw Error("CONSUMER_RESULT_REQUIRED");
            if (iqcCurrent && (await RegisteredResult(access, effect, t) is not { } result || Digest(result) != Digest(use.Result)))
                throw Error("CONSUMER_RESULT_REQUIRED");
        });
        return guard;
    }

    internal async Task<FinalGuard> PolicyFinalGuardAsync(CP6Context transaction, OperationsAccessV1 caller,
        EngineeringSourceRefV1 source, EngineeringSourceRefV1 expectedControl, QualityEffectIdentityV1 effect,
        QualityRangeV1[] local, string expectedContext, QualityPolicyRefV1 expectedPolicy, long expectedCatalog,
        string businessDigest, CancellationToken ct)
    {
        RequireParticipant(transaction,caller);
        CurrentStore().RequireSourcePrefix();
        var lease=await fence.AcquireAsync(ct);
        caller.AtCommit(t=>fence.ValidateAsync(lease,t));
        await EngineeringBaselineSourceFenceV1.Begin(db,ct);
        await RequireResultWriter(caller,effect,ct);
        if (!EngineeringProductValuesV1.ValidDigest(expectedContext)) throw Error("EXPECTED_MISMATCH",409);
        var admission=await HoldStockAdmission(caller,effect,local,ct);
        var selected = await ResolveMappedSourceAsync(transaction, caller, source, expectedControl, effect.PartKey,
            local, expectedContext, true, ct);
        if (selected.Resolution.Policy != expectedPolicy || selected.Resolution.Catalog != expectedCatalog)
            throw Error(selected.Resolution.Reason ?? "EXPECTED_MISMATCH",409);
        return await BeginGuard(caller, selected, effect, businessDigest, ct,admission);
    }

    internal static bool AllowsOrdinaryUse(QualityFamilyCutV1 cut, string? family, EngineeringSourceRefV1 disposition,
        QualityRangeV1[] ranges, bool iqcCurrent) =>
        cut.Heads.Any(h => h.FamilyId == family && (h.State == "DISPOSED" || iqcCurrent && h.State == "OPEN") &&
            h.Disposition == disposition && Covers(h.Ranges, ranges)) && !HasOpen(cut, ranges);

    private async Task RequireResultWriter(OperationsAccessV1 caller,QualityEffectIdentityV1 effect,CancellationToken ct)
    {
        var readers = resultReaders.Where(r => r.Consumer == effect.Consumer).Take(2).ToArray();
        if (effect.Consumer == InspectionConsumer || readers.Length != 1 ||
            readers[0].EffectContract is not ("QA-POL-01/R1" or "QA-IQC-01/R5") ||
            effect.Kind is "ORDINARY_STOCK_USE" or "QUALITY_APPLY" &&
            (readers[0].EffectContract != "QA-IQC-01/R5" || readers[0] is not IQualityOrdinaryStockCurrentV1))
            throw Error("OWNER_PROTOCOL_NOT_READY");
        async Task Check(CancellationToken token)
        {
            if (!await readers[0].HoldEffectWriterAsync(db,caller.ActorId,fence.EnvironmentId,runtime.EvidenceMode,effect,token))
                throw Hidden();
        }
        await Check(ct);
        caller.AtCommit(Check);
    }

    private async Task<QualityStockAdmissionV1?> HoldStockAdmission(OperationsAccessV1 caller,QualityEffectIdentityV1 effect,
        QualityRangeV1[] local,CancellationToken ct, bool iqcApplication = false)
    {
        if (iqcApplication)
        {
            if (effect.Kind != "QUALITY_APPLY" || effect.StockAction != null) throw Error("QAP_EFFECT_NOT_AUTHORIZED");
        }
        else if (effect.Kind != "ORDINARY_STOCK_USE")
        {
            if (effect.StockAction != null) throw Error("QAP_COMMAND_INVALID",400);
            return null;
        }
        else if (effect.StockAction is not ("RESERVE" or "ALLOCATE" or "PICK" or "SHIP" or "CONSUME" or "MOVE_OUT"))
            throw Error("QAP_EFFECT_NOT_AUTHORIZED");
        var producer=resultReaders.OfType<IQualityOrdinaryStockCurrentV1>().Single(r=>r.Consumer==effect.Consumer);
        var cut=await producer.HoldStockAdmissionAsync(db,caller.ActorId,fence.EnvironmentId,runtime.EvidenceMode,effect,local,ct);
        if (cut == null || !ReferenceEquals(cut.Transaction,db.Database.CurrentTransaction) || cut.Effect!=effect ||
            !Normalize(cut.Local).SequenceEqual(Normalize(local)) || !Evidence(cut.Disposition) ||
            cut.Evidence is not {Length:>0} || cut.Evidence.Any(r=>!Evidence(r))) throw Error("QAP_EFFECT_NOT_AUTHORIZED");
        await ReadEvidence(caller,Store(),cut.Evidence.Append(cut.Disposition),ct);
        return cut;
    }

    internal async Task<FinalGuard[]> PolicyFinalGuardsAsync(CP6Context transaction,OperationsAccessV1 caller,
        QualityFinalRequestV1[] requests,CancellationToken ct)
    {
        RequireParticipant(transaction,caller);
        CurrentStore().RequireSourcePrefix();
        if (requests is not { Length: > 0 } || requests.DistinctBy(r=>r.Effect).Count()!=requests.Length)
            throw Error("QAP_COMMAND_INVALID",400);
        var origins = requests.Select(r=>r.Locator).ToArray();
        var sources = populations.Where(p=>origins.Any(l=>l.Source.Owner==p.SourceOwner)).Take(2).ToArray();
        if (sources.Length != 1 || sources[0] is not IQualityMappedBatchSourceV1 adapter ||
            origins.Any(l=>l.Source.Owner!=adapter.SourceOwner)) throw Error("OWNER_PROTOCOL_NOT_READY");
        var lease = await fence.AcquireAsync(ct);
        caller.AtCommit(t=>fence.ValidateAsync(lease,t));
        await EngineeringBaselineSourceFenceV1.Begin(db,ct);
        var cuts = await adapter.HoldMappingsAsync(db,caller.ActorId,fence.EnvironmentId,runtime.EvidenceMode,origins,ct);
        if (cuts.Length != requests.Length) throw Error("EFFECT_MAPPING_INCOMPLETE");
        var expectedCuts=Digest(cuts.Select(c=>new{c.SourceCut,c.Mapping}).ToArray());
        caller.AtCommit(async token=>
        {
            var current=await adapter.HoldMappingsAsync(db,caller.ActorId,fence.EnvironmentId,runtime.EvidenceMode,origins,token);
            if (current.Any(c=>!ReferenceEquals(c.Transaction,db.Database.CurrentTransaction)) ||
                Digest(current.Select(c=>new{c.SourceCut,c.Mapping}).ToArray())!=expectedCuts) throw Error("EXPECTED_MISMATCH",409);
        });
        var qa = await caller.SourceAsync(OperationsOwnerV1.Quality,ct);
        var plans = new List<MappedPlan>();
        var admissions = new List<QualityStockAdmissionV1?>();
        for (var i=0;i<requests.Length;i++)
        {
            var r=requests[i];
            await RequireResultWriter(caller,r.Effect,ct);
            admissions.Add(await HoldStockAdmission(caller,r.Effect,r.Local,ct));
            if (!EngineeringProductValuesV1.ValidDigest(r.ExpectedContext)) throw Error("EXPECTED_MISMATCH",409);
            var cut=ValidateSourceMapping(cuts[i],r.Locator.Source,r.Locator.Control,r.Locator.PartKey);
            plans.Add(await PlanMapping(qa,cut.SourceCut.Population,cut.Mapping,r.Local,ct));
        }
        foreach (var key in plans.Select(p=>p.Cut.Key).Distinct().OrderBy(k=>k.Domain.Owner,StringComparer.Ordinal)
            .ThenBy(k=>k.Domain.Id).ThenBy(k=>k.Stage,StringComparer.Ordinal))
            await CurrentStore().HoldDirectory(key,true,ct);
        await HoldCatalog(qa,Store(),plans[0].Resolution.Catalog,ct);
        var guards=new List<FinalGuard>();
        for (var i=0;i<requests.Length;i++)
        {
            var p=plans[i];
            var r=requests[i];
            if (p.Resolution.Catalog != plans[0].Resolution.Catalog || p.Resolution.Catalog!=r.Catalog ||
                p.Resolution.Policy!=r.Policy) throw Error("EXPECTED_MISMATCH",409);
            var selected=await ApplyMapping(qa,p,r.ExpectedContext,true,ct);
            guards.Add(await BeginGuard(caller,selected,r.Effect,r.BusinessDigest,ct,admissions[i]));
        }
        return guards.ToArray();
    }

    internal Task<FinalGuard> BeginInspectionGuard(OperationsAccessV1 caller, Enlisted ticket,
        QualityPolicyInspectionCommandV1 command,CancellationToken ct)
    {
        var task = ticket.TaskContext ?? throw Error("EFFECT_MAPPING_UNAVAILABLE");
        // 新建按工单和真实叶绑定一次。运输重试不能借另一个 UUID 为同一叶再建待检记录。
        var intent = command.InspectionNo == null ? $"CREATE/{ticket.WorkOrderId:D}" : $"EDIT/{command.OperationId:D}";
        var effect = new QualityEffectIdentityV1(InspectionConsumer, intent, "TASK_CONTEXT_BIND", task.Mapping.Source, task.Mapping.PartKey);
        return BeginGuard(caller,new(ticket.Resolution,task),effect,InspectionBusiness(ticket.WorkOrderId,command),ct);
    }

    private static string InspectionBusiness(Guid workOrderId,QualityPolicyInspectionCommandV1 command) =>
        Digest(new{workOrderId,command.InspectionNo,command.Inspection});

    private IQualityConsumerResultSourceV1 ResultReader(string consumer)
    {
        var readers = resultReaders.Where(r => r.Consumer == consumer).Take(2).ToArray();
        if (readers.Length != 1) throw Error("OWNER_PROTOCOL_NOT_READY");
        return readers[0];
    }

    private async Task<QualityConsumerProofV1?> RegisteredResult(OperationsAccessV1 caller,
        QualityEffectIdentityV1 effect, CancellationToken ct,IQualityConsumerResultSourceV1? reader=null)
    {
        reader??=ResultReader(effect.Consumer);
        var cut=await reader.ReadAuthorizedResultAsync(db,caller.ActorId,fence.EnvironmentId,runtime.EvidenceMode,effect,ct);
        return cut!=null && ReferenceEquals(db.Database.CurrentTransaction,cut.Transaction) && cut.Tenant==db.CurrentTenantId &&
            cut.Environment==fence.EnvironmentId && cut.Mode==runtime.EvidenceMode ? cut.Proof : null;
    }

    internal async Task<QualityUseFactV1> RecordUseAsync(CP6Context transaction, OperationsAccessV1 caller,
        FinalGuard guard, CancellationToken ct)
    {
        RequireParticipant(transaction, caller);
        if (guard.Effect.Consumer == InspectionConsumer) throw Error("CONSUMER_RESULT_REQUIRED");
        var result = await RegisteredResult(caller,guard.Effect,ct) ?? throw Error("CONSUMER_RESULT_REQUIRED");
        if (result.OriginalResults!=null) await ReadEvidence(caller,Store(),result.OriginalResults.Where(r=>r!=null && r.Owner!=guard.Effect.Consumer),ct);
        return await WriteUse(caller,guard,result,ct);
    }

    private async Task<QualityUseFactV1> WriteUse(OperationsAccessV1 caller, FinalGuard guard, QualityConsumerProofV1 result,
        CancellationToken ct)
    {
        var store = CurrentStore();
        if (!ReferenceEquals(guard.Transaction,store.Transaction()) || guard.Actor != caller.ActorId || guard.ExpectedUse != null)
            throw Error("QUALITY_POLICY_CONTEXT_UNAVAILABLE",503);
        var context = guard.Decision.Context!;
        if (result.Effect != guard.Effect || result.BusinessDigest != guard.BusinessDigest || result.Unit != context.Mapping.LocalUnit ||
            !Normalize(result.LocalRanges).SequenceEqual(context.LocalRanges) || !Normalize(result.CanonicalRanges).SequenceEqual(context.CanonicalRanges) ||
            result.OriginalResults is not { Length: > 0 } || result.OriginalResults.Any(r => !Evidence(r)))
            throw Error("CONSUMER_RESULT_MISMATCH");
        var use = new QualityUseFactV1(guard.Effect,guard.BusinessDigest,guard.Decision.Resolution,context,result,guard.Original,
            Digest(guard.Original),clock.GetUtcNow(),guard.StockOriginals);
        await store.Append(use,caller.ActorId,ct);
        guard.ExpectedUse = use;
        return use;
    }

    internal async Task RecordInspectionUse(OperationsAccessV1 caller, FinalGuard guard, QualityPolicyInspectionReceiptV1 receipt,
        CancellationToken ct)
    {
        var store = Store();
        var journal = await new MainOwnerOperationJournalV1(db).Read(InspectionJournal(caller.ActorId),receipt.OperationId,ct);
        var sourceRow = await store.InspectionSource(receipt.WorkOrderId,receipt.SourceRevision,ct);
        if (sourceRow == null || journal?.State != "COMMITTED" || journal.Actor != caller.ActorId || journal.Contract != InspectionContract ||
            journal.Input==null || MainOwnerOperationJournalV1.Digest(journal.Input)!=journal.Digest ||
            !journal.Result.AsSpan().SequenceEqual(MainOwnerOperationJournalV1.Encode(receipt))) throw Error("CONSUMER_RESULT_REQUIRED");
        var source = QualityPolicyStoreV1.Decode<QualityInspectionSourceV1>(sourceRow.Body,sourceRow.Digest);
        var map = source.EffectMapping ?? throw Error("EFFECT_MAPPING_UNAVAILABLE");
        var result = await db.QualityInspections.AsNoTracking().SingleOrDefaultAsync(i => i.InspectionNo == receipt.InspectionNo && !i.IsDeleted,ct);
        if (result == null || result.OverallResult != 9 || result.WorkOrderNo != source.WorkOrderNo ||
            result.InspectionQty != Quantity(map.LocalExtent)) throw Error("CONSUMER_RESULT_MISMATCH");
        QualityRangeV1[] local = [new("0",Text(result.InspectionQty.Value))];
        var canonical = Image(map,local,await Converter(caller,map,ct),source.UnitKind == "DISCRETE");
        var original=System.Text.Json.JsonSerializer.Deserialize<QualityMappedInspectionCommandV1>(journal.Input);
        if (original?.Entry.OperationId!=receipt.OperationId) throw Error("CONSUMER_RESULT_MISMATCH");
        var proof = new QualityConsumerProofV1(guard.Effect with {Source=map.Source,PartKey=map.PartKey},InspectionBusiness(receipt.WorkOrderId,original.Entry),
            map.LocalUnit,local,canonical,[new(InspectionConsumer,result.Id,receipt.OperationId.ToString("D"),
            MainOwnerOperationJournalV1.Digest(journal.Result))]);
        await WriteUse(caller,guard,proof,ct);
    }
}
