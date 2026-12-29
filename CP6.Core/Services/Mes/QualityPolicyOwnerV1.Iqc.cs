using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Wms;
using static CP6.Core.Services.Mes.QualityPolicyRules;
using static CP6.Core.Services.Mes.QualityEffectCoordinatesV1;

namespace CP6.Core.Services.Mes;

public sealed partial class QualityPolicyOwnerV1
{
    internal async Task<QualityStockAdmissionV1> HoldIqcStockWriterAsync(OperationsAccessV1 caller,
        QualityEffectIdentityV1 effect, QualityRangeV1[] local, CancellationToken ct)
    {
        RequireParticipant(db, caller);
        CurrentStore().RequireSourcePrefix();
        if (effect.Kind is not ("ORDINARY_STOCK_USE" or "QUALITY_APPLY")) throw Error("QAP_EFFECT_NOT_AUTHORIZED");
        await RequireResultWriter(caller, effect, ct);
        return await HoldStockAdmission(caller, effect, local, ct, iqcApplication: effect.Kind == "QUALITY_APPLY")
            ?? throw Error("QAP_EFFECT_NOT_AUTHORIZED");
    }

    internal async Task<FinalGuard> BeginIqcStockUseAsync(OperationsAccessV1 caller, EnlistedPurchaseAdmission purchase,
        QualityStockAdmissionV1 stock, QualityRangeV1[] canonical, string businessDigest, CancellationToken ct)
    {
        RequireParticipant(db, caller);
        var context = purchase.Selection.Context ?? throw Error("FAMILY_CURRENT_UNAVAILABLE");
        if (!ReferenceEquals(stock.Transaction, db.Database.CurrentTransaction) ||
            !ReferenceEquals(purchase.Evidence.Commercial.Transaction, stock.Transaction) ||
            !Covers(context.LocalRanges, stock.Local) || !Covers(context.CanonicalRanges, canonical))
            throw Error("COORDINATE_NOT_AUTHORIZED");
        var selected = purchase.Selection with { Context = context with
            { LocalRanges = Normalize(stock.Local), CanonicalRanges = canonical } };
        // Stock 使用段可能只是整叶的子集，须保存该次解析原件，不能借任务创建时的整叶摘要。
        var resolution = await CurrentStore().SaveContext(selected.Context, selected.Resolution, ct);
        return await BeginGuard(caller, selected with { OriginalDigest = resolution }, stock.Effect, businessDigest, ct, stock, iqcCurrent: true);
    }

    // 只接受已在本连接走过采购准入、按 36 写模式加锁并在 40 核过目录摘要的 IQC。
    internal async Task<long> ApplyIqcFamilyAsync(OperationsAccessV1 access, EnlistedPurchaseAdmission admission,
        IqcFrozenTaskV1 task, Guid request, EngineeringSourceRefV1 authority, IqcDecisionV1? decision,
        IqcPacketV1? transfer, CancellationToken ct, bool withdrawal = false)
    {
        RequireParticipant(db, access);
        var cut = admission.Family;
        var context = admission.Selection.Context;
        if (!admission.FamilyWriter || !ReferenceEquals(admission.Evidence.Commercial.Transaction, db.Database.CurrentTransaction) ||
            runtime.EvidenceMode != "REAL" || context == null || context.DirectoryDigest != Digest(cut) ||
            cut.Key.Stage != "IQC" || context.FamilyId != task.Context.FamilyId || context.Mapping.Domain != cut.Key.Domain ||
            context.Mapping.PartKey != task.Part.ToString("D") || task.Environment != fence.EnvironmentId ||
            !Evidence(authority) || request == Guid.Empty)
            throw Error("FAMILY_AUTHORITY_REQUIRED", 403);
        var store = CurrentStore();
        if ((await store.Directory(cut.Key, null, ct))?.Digest != context.DirectoryDigest)
            throw Error("STALE_FAMILY_PROOF", 409);
        var head = cut.Heads.SingleOrDefault(h => h.FamilyId == context.FamilyId) ?? throw Error("FAMILY_CURRENT_UNAVAILABLE");
        if (task.Cycle != null && head.Revision > 0 && cut.Revision == task.Context.DirectoryRevision)
        {
            // 作废时已经推进过屏障。只有第一次签发才把开放义务收窄到重评后的规范坐标。
            if (Digest(head) != task.Cycle.HeadDigest || head.State != "OPEN" || head.Disposition != null ||
                head.Obligations is not [{ Kind: "SOURCE_REASSESS", State: "OPEN" } pending] ||
                !Normalize(pending.Ranges).SequenceEqual(Normalize(head.Ranges)) ||
                !Covers(head.Ranges, context.CanonicalRanges) || decision == null || withdrawal || transfer != null)
                throw Error("FAMILY_PROOF_INCOMPLETE");
        }
        else if (!Normalize(head.Ranges).SequenceEqual(Normalize(context.CanonicalRanges)) ||
            head.State is not ("OPEN" or "DISPOSED") || head.Obligations.Any(o => o.State == "TRANSFERRED"))
            throw Error("FAMILY_PROOF_INCOMPLETE");
        var cause = authority;
        QualityFamilyHeadV1[] changes;
        if (transfer != null)
        {
            if (transfer.Kind != "TRANSFER" || transfer.Successor is not { } successor || transfer.Transfer == null ||
                cut.Heads.Any(h => h.FamilyId == successor))
                throw Error("FAMILY_TRANSFER_INCOMPLETE");
            var scope = IqcPartitionV1.TransferScope(head, transfer.DeclaredRanges);
            if (Digest(scope) != Digest(transfer.Transfer)) throw Error("FAMILY_TRANSFER_INCOMPLETE");
            var original = head.Obligations.Single(o => o.State == "OPEN");
            var moved = Normalize(transfer.DeclaredRanges);
            var retained = scope.RetainedRanges;
            var obligations = head.Obligations.Where(o => o.State != "OPEN").Append(original with
                { State = "TRANSFERRED", Ranges = moved, Successors = [successor] }).ToList();
            if (retained.Length > 0) obligations.Add(original with { Id = $"{transfer.Id:D}/retained", Ranges = retained });
            var old = head with { Revision = checked(head.Revision + 1), PreviousDigest = Digest(head), Cause = cause,
                State = retained.Length == 0 ? "WITHDRAWN" : "OPEN", Disposition = null, Obligations = obligations.ToArray() };
            var next = new QualityFamilyHeadV1(successor, 1, null, "OPEN", moved, cause, null,
                [new($"{transfer.Id:D}/received", "REINSPECTION", "OPEN", moved, cause, null, [])]);
            changes = [old, next];
        }
        else
        {
            var closed = decision?.Partition.Where(s => s.Quality is "ACCEPTED" or "REJECTED")
                .Select(s => s.Range).ToArray() ?? [];
            var open = IqcPartitionV1.Except(context.CanonicalRanges, closed);
            var obligations = new List<QualityFamilyObligationV1>();
            // 旧版本保留在原 Cut。当前头按原坐标拆分，避免把 H/P 与已完成段重复计量。
            if (closed.Length != 0)
                obligations.Add(new($"{request:D}/closed", "REQUIRED_INSPECTION", "CLOSED", Normalize(closed),
                    cause, decision!.Reference, []));
            if (open.Length != 0)
                obligations.Add(new($"{request:D}/open", "REINSPECTION", "OPEN", open, cause, null, []));
            var updated = head with { Revision = checked(head.Revision + 1), PreviousDigest = Digest(head), Cause = cause,
                Ranges = task.Cycle == null ? head.Ranges : context.CanonicalRanges,
                State = open.Length == 0 ? "DISPOSED" : "OPEN", Disposition = withdrawal ? null : decision?.Reference,
                Obligations = obligations.ToArray() };
            changes = [updated];
        }
        var replacement = cut with { Revision = checked(cut.Revision + 1), Heads = cut.Heads
            .Where(h => h.FamilyId != head.FamilyId).Concat(changes).OrderBy(h => h.FamilyId, StringComparer.Ordinal).ToArray() };
        var input = new QualityFamilyChangeV1(request, cut.Key, cut.Unit, cut.Revision,
            transfer != null ? "TRANSFER" : withdrawal ? "WITHDRAW_DISPOSITION" : decision == null ? "REOPEN" : "DISPOSE",
            authority, cut.MembershipProof, changes, cut.LegacyBackfill);
        await store.Append(replacement, access.ActorId, IqcQualityNoticeV1.Owner, request.ToString("D"), Digest(input),
            MainOwnerOperationJournalV1.Encode(authority), ct);
        if (task.Cycle != null)
            access.AtCommit(async t =>
            {
                if ((await store.Directory(cut.Key, null, t))?.Digest != Digest(replacement))
                    throw Error("STALE_FAMILY_PROOF", 409);
            });
        return replacement.Revision;
    }
}
