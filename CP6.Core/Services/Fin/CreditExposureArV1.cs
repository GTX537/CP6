using System.Globalization;
using CP6.Entity.Contracts.FinCredit;

namespace CP6.Core.Services.Fin;

internal sealed record CreditArMeasureV1(string? Booked, string? Reason,
    IReadOnlyDictionary<Guid, ArSourceRefV1> ObligationBases);

/// <summary>在 AR 原 Owner 签发的同一 Cut 上计量义务和独立减项。</summary>
internal static class CreditExposureArV1
{
    private static readonly string[] RequiredStreams =
        ["D13", "D14", "D25", "D17", "Fin_ArInvoice", "Fin_ArInvoiceLine", "Fin_ArSettlement", "Fin_Receipt"];

    internal static CreditArMeasureV1 Measure(ArSourceReadResultV1 source, string customerKey, string currency,
        IReadOnlyDictionary<string, CreditExposureRuleV1>? rules = null)
    {
        if (source.Kind == "UNKNOWN") return Unknown(source.Reason ?? "AR_CUT_UNPROVEN");
        if (source.Kind is not ("KNOWN" or "EMPTY") || source.CertificateId is null
            || string.IsNullOrEmpty(source.Cut.FrontierProof) || source.Frontier.Count != RequiredStreams.Length
            || !source.Frontier.Select(x => x.Stream).ToHashSet(StringComparer.Ordinal).SetEquals(RequiredStreams)
            || source.Frontier.Any(x => x.Sequence < 0 || x.Sequence > source.Cut.CommitSequence
                                         || !CreditIdentityWireV1.HashText(x.ProofDigest))
            || (source.Kind == "EMPTY") != (source.Facts.Count == 0))
            return Unknown("AR_CUT_UNPROVEN");

        var facts = source.Facts.Where(x => x.CustomerKey == customerKey).ToArray();
        if (facts.Any(x => x.CommitSequence is null or <= 0 || x.CommitSequence > source.Cut.CommitSequence
                          || x.RecordedAt is null || x.RecordedAt > source.Cut.KnowledgeCut
                          || x.EffectiveDate > source.Cut.AsOf)
            || facts.Select(x => x.Id).Distinct().Count() != facts.Length)
            return Unknown("AR_CUT_UNPROVEN");
        if (facts.Any(x => x.Kind != "D25" && (x.Currency != currency
                                               || x.BaseCurrency == currency && x.OriginalAmount != x.CarryAmount)))
            return Unknown("FX_EVIDENCE_MISSING");

        var indexed = facts.ToDictionary(x => x.Id);
        var obligations = facts.Where(x => x.Kind == "D13_OBLIGATION" && x.ReversalOf is null).ToArray();
        var reversals = facts.Where(x => x.ReversalOf is not null).ToLookup(x => x.ReversalOf!.Id);
        if (obligations.Where(x => !reversals.Contains(x.Id)).GroupBy(x => x.ResourceId).Any(x => x.Count() != 1))
            return Unknown("DUPLICATE_CURRENT_HEAD");
        var edges = source.Absorptions.Where(x => indexed.ContainsKey(x.EffectId)).ToLookup(x => x.EffectId);
        if (!TryResolveObligations(facts, indexed, edges, out var roots))
            return Unknown("SOURCE_PREDECESSOR_UNPROVEN");

        var open = obligations.ToDictionary(x => x.Id, x => Exact(x.OriginalAmount));
        var absorbed = new Dictionary<Guid, CreditAmount>();
        var released = new Dictionary<Guid, CreditAmount>();
        foreach (var fact in facts.Where(x => x.Kind == "D13_BALANCE" || x.Kind == "D13_OBLIGATION" && x.ReversalOf is not null))
        {
            var amount = Exact(fact.OriginalAmount);
            var links = edges[fact.Id].Where(x => x.Kind != "DEPENDS_ON").ToArray();
            if (links.Any(x => !indexed.TryGetValue(x.Input.Id, out var input)
                || input.Kind is not ("D14" or "D17") || input.ReversalOf is not null
                || roots[input.Id] != roots[fact.Id] || fact.CommitSequence < input.CommitSequence))
                return Unknown("AR_ABSORPTION_UNPROVEN");
            if (links.Length > 0 && !CreditAmount.Sum(links.Select(x => Exact(-x.OriginalAmount))).Equals(amount)
                || links.Length == 0 && fact.Kind == "D13_BALANCE")
                return Unknown("AR_ABSORPTION_UNPROVEN");
            foreach (var link in links)
            {
                if (link.Kind == "ABSORBS")
                    absorbed[link.Input.Id] = absorbed.GetValueOrDefault(link.Input.Id).Add(Exact(link.OriginalAmount));
                else if (link.Kind == "RELEASES")
                    released[link.Input.Id] = released.GetValueOrDefault(link.Input.Id).Add(Exact(-link.OriginalAmount));
            }
            // 释放恢复义务。旧减项在其历史身份上继续保留已吸收量。
            var root = roots[fact.Id];
            open[root] = open[root].Add(amount);
        }

        var booked = default(CreditAmount);
        foreach (var obligation in obligations)
        {
            var amount = open[obligation.Id];
            if (amount.Coefficient.Sign < 0 || obligation.OriginalAmount <= 0
                || reversals.Contains(obligation.Id) && !amount.Coefficient.IsZero)
                return Unknown("AR_OBLIGATION_UNPROVEN");
            if (Included(rules, amount.Equals(Exact(obligation.OriginalAmount))
                    ? "POSTED_OPEN_AR" : "PARTIALLY_SETTLED_OPEN_AR"))
                booked = booked.Add(amount);
        }
        foreach (var effect in facts.Where(x => x.Kind is "D14" or "D17" && x.ReversalOf is null))
        {
            var amount = Exact(effect.OriginalAmount);
            var applied = absorbed.GetValueOrDefault(effect.Id);
            var restored = released.GetValueOrDefault(effect.Id);
            var residual = amount.Add(applied);
            if (amount.Coefficient.Sign >= 0 || residual.Coefficient.Sign > 0
                || reversals.Contains(effect.Id) && !restored.Equals(applied)
                || !restored.Coefficient.IsZero && !residual.Coefficient.IsZero
                || reversals.Contains(roots[effect.Id]) && residual.Coefficient.Sign < 0 && !reversals.Contains(effect.Id))
                return Unknown("AR_ABSORPTION_UNPROVEN");
            if (!reversals.Contains(effect.Id) && Included(rules, effect.Kind == "D14" ? "APPLIED_RECEIPT" : "EFFECTIVE_CREDIT_MEMO"))
                booked = booked.Add(residual);
        }

        try
        {
            return new(booked.ToFieldString(CreditAmountProfile.Signed), null,
                obligations.Where(x => !reversals.Contains(x.Id)).ToDictionary(x => x.Id, x => x.CommercialBasis!));
        }
        catch (FormatException)
        {
            return Unknown("EXPOSURE_AMOUNT_OUT_OF_RANGE");
        }
    }

    // 所有前驱先由 AR Owner 按原引用校验。这里确定每个经济事实所属的唯一义务。
    private static bool TryResolveObligations(ArSourceFactV1[] facts, Dictionary<Guid, ArSourceFactV1> indexed,
        ILookup<Guid, ArSourceAbsorptionV1> edges, out Dictionary<Guid, Guid> roots)
    {
        roots = new(facts.Length);
        var waiting = new Dictionary<Guid, int>(facts.Length);
        var successors = new Dictionary<Guid, List<Guid>>();
        var inputs = new Dictionary<Guid, Guid[]>(facts.Length);
        foreach (var fact in facts)
        {
            var parents = fact.Predecessors.Concat(edges[fact.Id].Select(x => x.Input))
                .Concat(fact.ReversalOf is { } prior ? [prior] : []).Distinct().ToArray();
            if (parents.Any(x => !indexed.TryGetValue(x.Id, out var parent) || parent.Reference != x)) return false;
            inputs.Add(fact.Id, parents.Select(x => x.Id).ToArray());
            waiting.Add(fact.Id, parents.Length);
            foreach (var parent in parents)
            {
                if (!successors.TryGetValue(parent.Id, out var next)) successors[parent.Id] = next = [];
                next.Add(fact.Id);
            }
        }
        var ready = new Queue<Guid>(waiting.Where(x => x.Value == 0).Select(x => x.Key));
        var visited = 0;
        while (ready.TryDequeue(out var id))
        {
            visited++;
            var fact = indexed[id];
            if (fact.Kind != "D25")
            {
                var candidates = new HashSet<Guid>();
                foreach (var parent in inputs[id])
                    if (roots.TryGetValue(parent, out var root)) candidates.Add(root);
                if (fact.Kind == "D13_OBLIGATION" && fact.ReversalOf is null)
                {
                    if (candidates.Count != 0) return false;
                    roots.Add(id, id);
                }
                else
                {
                    if (candidates.Count != 1) return false;
                    roots.Add(id, candidates.Single());
                }
            }
            if (!successors.TryGetValue(id, out var next)) continue;
            foreach (var dependent in next)
                if (--waiting[dependent] == 0) ready.Enqueue(dependent);
        }
        return visited == facts.Length;
    }

    internal static bool Included(IReadOnlyDictionary<string, CreditExposureRuleV1>? rules, string kind)
        => rules is null || rules[kind].Treatment == "INCLUDE";

    internal static CreditAmount Exact(decimal amount)
        => CreditAmount.Parse(amount.ToString("0.########", CultureInfo.InvariantCulture), CreditAmountProfile.Signed);

    private static CreditArMeasureV1 Unknown(string reason) => new(null, reason, new Dictionary<Guid, ArSourceRefV1>());
}
