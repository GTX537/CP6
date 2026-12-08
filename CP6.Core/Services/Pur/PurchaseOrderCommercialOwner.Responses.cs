using static CP6.Core.Services.Pur.RfqCommercialWire;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseOrderCommercialOwner
{
    internal sealed record CurrentDeclaration(Guid PoId, string SupplierKey, Guid RevisionId, string ReleasedContentHash,
        Statement[] Responses, RfqRef DeclarationRef, DateTimeOffset AsOf, DateTimeOffset ValidThrough, Guid[] CompleteForScheduleIds);

    internal sealed record ResponseHead(Guid HeadId, Guid ScheduleId, string HeadRevision, string State,
        Guid? AcknowledgementId, Statement? Response);

    internal static string ResponseHash(string supplierKey, Guid revisionId, string releasedContentHash, Statement statement) =>
        Hash(Canonical(new
        {
            supplierKey,
            revisionId,
            releasedContentHash,
            statement.ScheduleId,
            statement.ResponseRef,
            statement.PredecessorResponseRef,
            statement.StreamEpoch,
            responseSequence = Seq(statement.Sequence),
            statement.Response,
            statement.Quantity,
            statement.UomCode,
            statement.ProposedDelivery,
            statement.EffectiveAt
        }));

    private static Dictionary<Guid, ResponseHead> ResponseHeads(Event[] events) => ProjectResponseHeads(
        events.Where(e => e.Kind == "SUPPLIER_RESPONSE_RECORDED")
            .SelectMany(e => Parse<Ack>(e.Body).Statements.Select(statement => (e.Id, statement))));

    internal static Dictionary<Guid, ResponseHead> ProjectResponseHeads(IEnumerable<(Guid Id, Statement Statement)> facts)
    {
        var heads = new Dictionary<Guid, ResponseHead>();
        foreach (var schedule in facts.GroupBy(f => f.Statement.ScheduleId))
        {
            var distinct = schedule.DistinctBy(f => (f.Statement.ResponseRef, f.Statement.SemanticHash)).ToArray();
            var ordered = distinct.OrderBy(f => f.Statement.Sequence).ToArray();
            var first = ordered[0].Statement;
            var state = "CURRENT";
            if (ordered.GroupBy(f => f.Statement.ResponseRef).Any(g => g.Count() > 1) ||
                ordered.GroupBy(f => f.Statement.Sequence).Any(g => g.Count() > 1) ||
                ordered.Any(f => f.Statement.StreamEpoch != first.StreamEpoch))
                state = "CONFLICT";
            else
                for (var index = 0; index < ordered.Length; index++)
                {
                    var statement = ordered[index].Statement;
                    if (statement.Sequence != index + 1) { state = "PENDING_PREDECESSOR"; break; }
                    if (index > 0 && statement.PredecessorResponseRef != ordered[index - 1].Statement.ResponseRef)
                    { state = "CONFLICT"; break; }
                }
            var last = ordered[^1];
            heads[schedule.Key] = new(schedule.Key, schedule.Key, Seq(distinct.Length), state,
                state == "CURRENT" ? last.Id : null, state == "CURRENT" ? last.Statement : null);
        }
        return heads;
    }

    private async Task<RfqRef> CheckCurrentResponse(Access access, Site site, Header order, string hash, Statement statement,
        CancellationToken ct, Evidence? committed = null)
    {
        // 声明入口按本地已发行的分交期寻址，调用方不能挑选旧声明或另一个流。
        var key = statement.ScheduleId.ToString("D");
        var fact = committed ?? await EvidenceAt(access, site, "PO_SUPPLIER_CURRENT", key, null, ct);
        var reference = new RfqRef("PO_SUPPLIER_CURRENT", key, fact.Version);
        var declaration = Parse<CurrentDeclaration>(fact.Body);
        Require(declaration.PoId == order.Id && declaration.SupplierKey == order.Supplier && declaration.RevisionId == order.Revision &&
            declaration.ReleasedContentHash == hash && declaration.DeclarationRef == reference &&
            declaration.CompleteForScheduleIds is [var schedule] && schedule == statement.ScheduleId &&
            declaration.AsOf <= clock.GetUtcNow() && declaration.ValidThrough > clock.GetUtcNow() &&
            declaration.Responses is [var response] && response.ScheduleId == schedule, "PO_ACK_CURRENT_UNPROVEN");
        var current = declaration.Responses[0];
        Require(current.ResponseRef == statement.ResponseRef && current.SemanticHash == statement.SemanticHash &&
            current.AuthorityRef == statement.AuthorityRef && current.SemanticHash == ResponseHash(order.Supplier, order.Revision, hash, current),
            "PO_ACK_SUPERSEDED", 409);
        access.Pin(declaration.ValidThrough);
        return reference;
    }
}
