using System.Globalization;
using System.Numerics;
using System.Text.Json;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Pur;
using static CP6.Core.Services.Mes.QualityPolicyRules;

namespace CP6.Core.Services.Wms;

// GR 的绑定在 Stock 原载荷之外。两条交接只改变运输身份，共用同一份专业语义。
internal static class IqcQualityNoticeV1
{
    internal const string Owner = "QA-IQC";
    internal sealed record Pair(IqcDecisionV1 Decision, byte[] Gr, byte[] Stock);
    private sealed record Subject(ReturnStockWireSourceV1 ReceiptSource, string ReceiptLineKey, string PartKey, FulfilmentRangeV1 Range);
    private sealed record Assignment(Subject Subject, string Quality, FulfilmentRefV1 BasisRef);
    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
    private static object Position(string id, string epoch, long seq) =>
        new { id, epoch, sequence = Number(seq), previousSequence = Number(seq - 1) };

    // 接收端发现缺口时只用原流位置反查该腿的原键，不能按本次 HTTP 请求号重新签发。
    internal static Guid MessageId(string id, string epoch, long seq, string leg)
    {
        if (seq <= 0 || leg is not ("GR" or "STOCK") || string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(epoch))
            throw Error("IQC_STREAM_POSITION_INVALID", 400);
        return GoodsReceiptWireV1.StableId(new { stream = Position(id, epoch, seq), leg });
    }
    internal static FulfilmentRefV1 Wire(EngineeringSourceRefV1 reference) =>
        new(reference.Owner, reference.Id.ToString("D"), reference.Version, reference.Digest);

    internal static FulfilmentRefV1 EffectiveScope(Guid receiptId, string scopeTag, GoodsReceiptLineScopeV1 scope,
        FulfilmentRefV1 domain, string version) => GoodsReceiptWireV1.Original(scope.PartId, version,
            new { receiptId, scopeTag, scope, domain });

    internal static Pair Create(Guid tenant, IqcFrozenTaskV1 task, IqcPurchaseSourceV1.Held? source, IqcPacketV1 packet,
        IqcReviewV1 review, QualityFamilyHeadV1 head, IqcDecisionV1? prior, DateTimeOffset at)
    {
        var corrected = task.Cycle?.Range;
        if ((source == null) != (corrected != null)) throw Error("IQC_SOURCE_MISMATCH");
        var canonical = GoodsReceiptProviderV1.CanonicalPurchaseSource(task.Source) ?? throw Error("IQC_SOURCE_MISMATCH");
        var family = task.Context.FamilyId!;
        var original = source?.Basis.Population.Source ?? task.Context.Mapping.Origin!.Source;
        var inspectionSourceRef = new IqcGrRefV1(original.Owner, original.Id.ToString("D"), original.Version);
        if (head.FamilyId != family || original.Id != task.Part) throw Error("IQC_SOURCE_MISMATCH");
        var decisionFamilyRef = prior?.ScopeProof.DecisionFamilyRef ??
            new FulfilmentRefV1("MAIN_QUALITY", family, Number(head.Revision), Digest(head));
        const string epoch = "1";
        var streamId = IqcEvidenceV1.Digest(new { tenant, task.Environment, mode = "REAL", Owner, family, inspectionSourceRef });
        var seq = checked((prior?.Sequence ?? 0) + 1);
        if (prior != null && (prior.Stream != streamId || prior.Epoch != epoch)) throw Error("IQC_STREAM_CONFLICT", 409);
        var stream = Position(streamId, epoch, seq);
        var replacesDecisionRef = prior == null ? null : Wire(prior.Reference);
        var id = GoodsReceiptWireV1.StableId(new { stream, decisionFamilyRef });
        var decision = new EngineeringSourceRefV1(Owner, id, Number(seq),
            IqcEvidenceV1.Digest(new { id, stream, packet, review, replacesDecisionRef, at }));
        var decisionRef = Wire(decision);
        var domain = corrected?.Physical.Domain ?? source!.Leaf.Amount.Domain;
        var scope = EffectiveScope(task.Receipt, task.ScopeTag, corrected?.Current ?? source!.Leaf.Scope, domain, original.Version);
        var proof = new IqcScopeProofV1(new(Owner, id.ToString("D"), Number(seq), ""), decisionRef,
            inspectionSourceRef, decisionFamilyRef, scope, domain, "FULL_SCOPE", replacesDecisionRef);
        proof = proof with { Ref = proof.Ref with { Digest = IqcEvidenceV1.Digest(new
        {
            proof.DecisionRef, proof.InspectionSourceRef, proof.DecisionFamilyRef, proof.EffectiveScopeRef,
            proof.DomainRef, proof.Coverage, proof.ReplacementOfDecisionRef
        }) } };
        return Build(task, packet, canonical, source?.StockRoot.LineKey ?? task.Part.ToString("D"),
            decision, prior?.Reference, streamId, epoch, seq, proof, at);
    }

    internal static void RequireStockOriginal(Guid tenant, IqcFrozenTaskV1 task, IqcDispositionEventV1 entry,
        IqcDeliveryV1 delivery) => RequireOriginal(tenant, task, entry, delivery, "STOCK");

    internal static void RequireGrOriginal(Guid tenant, IqcFrozenTaskV1 task, IqcDispositionEventV1 entry,
        IqcDeliveryV1 delivery) => RequireOriginal(tenant, task, entry, delivery, "GR");

    private static void RequireOriginal(Guid tenant, IqcFrozenTaskV1 task, IqcDispositionEventV1 entry,
        IqcDeliveryV1 delivery, string leg)
    {
        if (entry.Decision is not { } decision || entry.Packet is not { } packet || entry.Review is not { } review ||
            entry.State is not ("DECIDED" or "WITHDRAWN") || delivery.TaskId != task.Id || delivery.Leg != leg ||
            delivery.DecisionId != decision.Reference.Id || delivery.Key != (leg == "GR" ? decision.GrKey : decision.StockKey) ||
            task.Context.Mapping.PartKey != task.Part.ToString("D") || entry.TaskId != task.Id || packet.TaskId != task.Id ||
            decision.Reference.Owner != Owner || decision.ScopeProof.DecisionRef != Wire(decision.Reference) ||
            decision.ScopeProof.InspectionSourceRef.Id != task.Part.ToString("D") || decision.ScopeProof.Coverage != "FULL_SCOPE" ||
            decision.ScopeProof.DecisionFamilyRef.Id != task.Context.FamilyId || decision.Epoch != "1" ||
            decision.Stream != IqcEvidenceV1.Digest(new { tenant, task.Environment, mode = "REAL", Owner,
                family = task.Context.FamilyId, inspectionSourceRef = decision.ScopeProof.InspectionSourceRef }) ||
            GoodsReceiptProviderV1.CanonicalPurchaseSource(task.Source) is not { } canonical)
            throw Error("IQC_APPLICATION_MISMATCH", 409);
        var stream = Position(decision.Stream, decision.Epoch, decision.Sequence);
        if (task.Cycle is { } cycle)
        {
            var proof = decision.ScopeProof;
            if (proof.InspectionSourceRef != cycle.Previous.ScopeProof.InspectionSourceRef ||
                proof.DecisionFamilyRef != cycle.Previous.ScopeProof.DecisionFamilyRef ||
                proof.DomainRef != cycle.Range.Physical.Domain ||
                proof.EffectiveScopeRef != EffectiveScope(task.Receipt, task.ScopeTag, cycle.Range.Current,
                    proof.DomainRef, proof.InspectionSourceRef.Version) ||
                proof.ReplacementOfDecisionRef != (decision.Previous == null ? null : Wire(decision.Previous)))
                throw Error("IQC_APPLICATION_MISMATCH", 409);
        }
        var replacesDecisionRef = decision.Previous == null ? null : Wire(decision.Previous);
        var id = GoodsReceiptWireV1.StableId(new { stream, decisionFamilyRef = decision.ScopeProof.DecisionFamilyRef });
        var expected = new EngineeringSourceRefV1(Owner, id, Number(decision.Sequence),
            IqcEvidenceV1.Digest(new { id, stream, packet, review, replacesDecisionRef, at = decision.OccurredAt }));
        var rebuilt = Build(task, packet, canonical, task.Part.ToString("D"), expected, decision.Previous, decision.Stream,
            decision.Epoch, decision.Sequence, decision.ScopeProof, decision.OccurredAt);
        if (IqcEvidenceV1.Digest(rebuilt.Decision) != IqcEvidenceV1.Digest(decision) ||
            !(leg == "GR" ? rebuilt.Gr : rebuilt.Stock).AsSpan().SequenceEqual(delivery.Body))
            throw Error("IQC_APPLICATION_MISMATCH", 409);
    }

    private static Pair Build(IqcFrozenTaskV1 task, IqcPacketV1 packet, ReturnStockWireSourceV1 canonical,
        string line, EngineeringSourceRefV1 decision, EngineeringSourceRefV1? previous, string streamId, string epoch,
        long seq, IqcScopeProofV1 proof, DateTimeOffset at)
    {
        var stream = Position(streamId, epoch, seq);
        var id = decision.Id;
        var decisionRef = Wire(decision);
        var scope = proof.EffectiveScopeRef;
        var inspectionSourceRef = proof.InspectionSourceRef;
        var decisionFamilyRef = proof.DecisionFamilyRef;
        var replacesDecisionRef = previous == null ? null : Wire(previous);
        var subjects = packet.Partition.SelectMany(s => Local(task.Context.Mapping, s).Select(range =>
            new Assignment(new(canonical, line, task.Context.Mapping.PartKey, range), s.Quality,
                new(Owner, packet.Id.ToString("D"), "1", packet.Digest)))).ToArray();
        var originalRanges = subjects.Select(s => new QualityRangeV1(
            QualityEffectCoordinatesV1.Text(InboundReceiptContractV1.Quantity(s.Subject.Range.From)),
            QualityEffectCoordinatesV1.Text(InboundReceiptContractV1.Quantity(s.Subject.Range.To)))).ToArray();
        if (!Ranges(originalRanges).SequenceEqual(Ranges(task.Context.LocalRanges))) throw Error("IQC_MAPPING_INCOMPLETE");
        var snapshotProof = new EngineeringSourceRefV1(Owner, id, Number(seq),
            IqcEvidenceV1.Digest(new { decisionRef, scope, task.Context.Mapping, subjects, packet.SnapshotRef }));
        var snapshotProofRef = Wire(snapshotProof);
        const string stateForm = "FULL_SNAPSHOT";
        var occurredAt = at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture);
        var semanticDigest = InboundReceiptContractV1.Hash(new
        {
            owner = Owner, decisionRef, stream, decisionFamilyRef, replacesDecisionRef, subjects, stateForm,
            snapshotProofRef, occurredAt, simulation = false
        });
        object Payload(Guid messageId) => new
        {
            messageId, owner = Owner, decisionRef, stream, decisionFamilyRef, replacesDecisionRef, subjects,
            stateForm, snapshotProofRef, occurredAt, semanticDigest, simulation = false
        };
        var gr = MessageId(streamId, epoch, seq, "GR");
        var stock = MessageId(streamId, epoch, seq, "STOCK");
        var envelope = new
        {
            inspectionSourceRef,
            scopeBindings = new[] { new { receiptLineId = task.Part, effectiveScopeRef = scope, qualityScopeProofRef = proof.Ref } },
            decision = Payload(gr), contractRef = new IqcGrRefV1(Owner, "QA-IQC-01", "R5")
        };
        var record = new IqcDecisionV1(decision, seq, streamId, epoch, previous, packet.Partition,
            gr, stock, proof, snapshotProof, semanticDigest, at);
        return new(record, JsonSerializer.SerializeToUtf8Bytes(envelope, InboundReceiptContractV1.WireOptions),
            JsonSerializer.SerializeToUtf8Bytes(Payload(stock), InboundReceiptContractV1.WireOptions));
    }

    // 用整数刻度做逆映射，禁止舍入或把有洞的有效范围压紧。
    internal static IEnumerable<FulfilmentRangeV1> Local(QualityEffectMappingV1 mapping, IqcSegmentV1 segment)
    {
        var from = Quantity(segment.From);
        var to = Quantity(segment.To);
        foreach (var piece in mapping.Segments)
        {
            var origin = Quantity(piece.Canonical.From);
            var end = Quantity(piece.Canonical.To);
            var start = Quantity(piece.Local.From);
            var limit = Quantity(piece.Local.To);
            var left = Math.Max(from, origin);
            var right = Math.Min(to, end);
            if (left >= right) continue;
            yield return GoodsReceiptWireV1.Range(Inverse(left), Inverse(right));

            decimal Inverse(decimal value)
            {
                static BigInteger Ticks(decimal x) => new(x * 100000000m);
                var ticks = BigInteger.DivRem(Ticks(value - origin) * Ticks(limit - start), Ticks(end - origin), out var remainder);
                if (!remainder.IsZero) throw Error("UNIT_NOT_EXACT");
                return start + (decimal)ticks / 100000000m;
            }
        }
    }
}
