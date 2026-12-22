using System.Globalization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.RfqCommercialWire;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseOrderCommercialOwner
{
    private const string WorkEvent = "PO_FULFILMENT_WORK", LateEvent = "PO_LATE_ARRIVAL";
    private static string Qty(decimal value) => value.ToString("F6",CultureInfo.InvariantCulture);
    private static decimal AmountOf(string value) => Number(value,19,6);
    private static PoWorkState[] LatestWorks(Event[] events) => events.Where(e=>e.Kind==WorkEvent)
        .Select(e=>Parse<PoWorkState>(e.Body)).GroupBy(w=>w.WorkId).Select(g=>g.Last()).ToArray();
    private static bool Affects(PoWorkState work,Guid portion) => work.Proposal.Items.Any(i=>Id(i.PortionId)==portion);
    internal async Task<bool> HasReceiptWork(Guid order,CancellationToken ct) =>
        (await Events(order,ct,committedOnly:true)).Any(e=>e.Kind==WorkEvent);
    private static bool Pending(PoWorkState work) => work.Phase is "DRAINING" or "UNKNOWN" or "CLEANUP_PENDING" or "REQUESTED" or "AWAITING_APPROVAL";
    private static bool Barrier(PoWorkState work) => work.Kind!="DELAY" && work.Phase!="AWAITING_APPROVAL" && (Pending(work) ||
        work.Outcome=="APPLIED" && work.Kind is "RECEIVING_CLOSE" or "PROCUREMENT_CLOSE");
    private static readonly Dictionary<string,string> WorkActions = new(StringComparer.Ordinal)
    {
        ["CANCEL"]="cancel.apply",["CHANGE"]="change.apply",["DELAY"]="supply.delay",
        ["RECEIVING_CLOSE"]="receiving.close",["PROCUREMENT_CLOSE"]="procurement.close"
    };

    private static PurchaseReceiptBudgetV1 ApplyWorkBudget(PurchaseReceiptBudgetV1 original,Event[] events)
    {
        var works = LatestWorks(events);
        if (works.Length==0) return original;
        var stopped = works.SelectMany(w=>w.Current.Paths).Where(p=>p.State is "SEALED_NO_EFFECT" or "STOPPED_BEFORE_EXECUTION")
            .Select(p=>p.ReceiptId).ToHashSet();
        var disputed = Differences(events).Select(d=>d.Slice.PortionId).ToHashSet();
        var directory = new List<PurchaseReceiptScheduleV1>();
        foreach (var schedule in original.Schedules)
        {
            var leaves = new List<PurchaseReceiptPortionV1>();
            var ceiling = schedule.Ceiling;
            foreach (var part in schedule.Portions)
            {
                var relevant = works.Where(w=>Affects(w,part.EffectId)).ToArray();
                var debit = relevant.Where(w=>w.Outcome=="APPLIED" && w.Kind is "CANCEL" or "CHANGE")
                    .Sum(w=>AmountOf(w.Proposal.Items.Single(i=>Id(i.PortionId)==part.EffectId).Quantity));
                Require(debit<=part.Ceiling,"PO_SOURCE_CONFLICT",409);
                ceiling -= debit;
                if (!relevant.Any(Barrier) && part.Ceiling>debit && !disputed.Contains(part.EffectId))
                    leaves.Add(part with { Ceiling=part.Ceiling-debit });
            }
            if (leaves.Count!=0) directory.Add(schedule with { Ceiling=ceiling, Portions=[..leaves] });
        }
        return original with {Schedules=[..directory],Stopped=stopped};
    }

    internal async Task<FulfilmentRefV1?> CommittedClosure(GoodsReceiptFrozenV1 receipt,CancellationToken ct)
    {
        var works = LatestWorks(await Events(receipt.PoId,ct,committedOnly:true));
        var work = works.SingleOrDefault(w=>Barrier(w) && w.RevisionId==receipt.PoRevisionId &&
            receipt.Parts.All(p=>Affects(w,p.PortionId)) && w.Frozen.Paths.Any(p=>p.ReceiptId==receipt.Id &&
                p.IntentHash==receipt.IntentHash && p.State is "UNKNOWN" or "FENCED"));
        return work==null ? null : GoodsReceiptProviderV1.Closure(work.WorkId,receipt.Id,receipt.IntentHash);
    }

    private async Task<OperationsAccessV1> WorkReader(Access a,bool write,CancellationToken ct)
    {
        var reader = new OperationsAccessV1(db,authority,await authority.AuthorityAsync(OperationsOwnerV1.Receipt,"query",ct))
            { HoldsWriteFence=write };
        a.FinalChecks.Add(t=>authority.ValidateFinalAuthorityAsync(reader,a.Actor.UserId,t));
        return reader;
    }

    internal Task<PoFulfilmentView> Fulfilment(Guid id,CancellationToken ct) => Run(false,async (a,t)=>
    {
        if (!a.Can("work.read") || !a.Can("command.read")) throw Missing();
        return await ReadFulfilment(a,await ReadOrder(a,id,t),false,t);
    },ct);

    private async Task<PoFulfilmentView> ReadFulfilment(Access a,Header order,bool write,CancellationToken ct)
    {
        if (!a.Can("work.read") || !a.Can("command.read") || order.Mode!="REAL") throw Missing();
        var ports = workParticipants?.Invoke() ?? throw Error("PO_OWNER_ATOMICITY_UNAVAILABLE",503);
        var events = await Events(order.Id,ct,committedOnly:true);
        var works = LatestWorks(events);
        var release = events.SingleOrDefault(e=>e.Kind=="PO_RELEASED" && e.Revision==order.Revision) ?? throw Missing();
        var content = await Content(order,ct);
        var hash = Hash(Canonical(content));
        Require(Parse<Release>(release.Body).Hash==hash && events.Count(e=>e.Kind=="PO_CREATED")==1,
            "PO_HISTORY_UNPROVEN",409);
        var entries = (from line in content.Lines from schedule in line.Schedules from part in schedule.Portions
                       select (line,schedule,part)).OrderBy(x=>x.part.EffectId).ToArray();
        var roots = entries.Select(x=>x.part.EffectId).ToHashSet();
        Require(entries.Length>0 && entries.Length==roots.Count && entries.DistinctBy(x=>x.part.ClaimId).Count()==entries.Length &&
            entries.DistinctBy(x=>x.part.Share.NativeGrant).Count()==entries.Length &&
            await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_po_v1.portions WHERE tenant_id={Tenant} AND po_id={order.Id}
                  AND revision_id={order.Revision} AND cp6_pur_gr_v1.committed_tuple(xmin)
                """).SingleAsync(ct)==entries.Length,"PO_SOURCE_UNPROVEN",409);
        if (write) await pr.HoldRfqLeavesForAdmissionAsync(entries.Select(x=>new PurchaseReceiptPrGrantV1(
            x.part.Share.PrId,x.part.Share.NativeGrant,x.part.Share.PrRevision)),a.Actor.UserId,new(db),ct);
        var accounts = new Dictionary<Guid,PoSourceAccount>();
        foreach (var (line,schedule,part) in entries)
        {
            var account = await pr.PoAccount(Transaction,a.Actor.UserId,order.Id,schedule.Id,part,
                order.SiteKey,order.Legal,line.ItemKey,write,ct);
            a.Pin(account.Until);
            accounts.Add(part.EffectId,account);
        }
        var reader = await WorkReader(a,write,ct);
        var (arrivals,paths) = await ports.Receipts.PurchaseCut(reader,ports.Inbound,order.Id,order.Revision,release.Id,write,ct);
        // 只有原登记、原许可、库存查重和已提交的同一屏障均可证明时，才能裁决尚未走到 IN 的路径。
        paths = paths.Select(p=>p.RequestId==null && p.StockAliases.Length==0 && p.State is "REGISTERED" or "HELD" &&
            works.Any(w=>(Barrier(w) || w.Outcome=="APPLIED" && w.Kind!="DELAY") &&
                p.Parts.All(l=>Affects(w,l.PortionId)) && w.Frozen.Paths.Any(f=>f.ReceiptId==p.ReceiptId &&
                    f.Permit==p.Permit && f.IntentHash==p.IntentHash && f.RequestId==null && f.State==p.State))
            ? p with { State="STOPPED_BEFORE_EXECUTION" } : p).ToArray();
        Require(paths.SelectMany(p=>p.Parts).All(p=>entries.Any(e=>e.part.EffectId==p.PortionId &&
            e.line.Id==p.LineId && e.schedule.Id==p.ScheduleId)),"PO_GR_SCOPE_UNPROVEN",409);
        foreach (var proof in works.SelectMany(w=>w.Proofs).Distinct()) await ReadEvidence(a,a.At(order.SiteKey),proof,false,ct);
        var differences = Differences(events);
        foreach (var difference in differences.DistinctBy(d=>d.Fact))
        {
            await ReceiptEvidence(a,order,difference.Fact,GoodsReceiptWireV1.Producer,false,ct);
            await ReceiptEvidence(a,order,difference.Movement,"WMS",false,ct);
        }
        var late = differences.ToLookup(d=>d.Slice.PortionId);
        var heads = ResponseHeads(events);
        var confirmed = events.Where(e=>e.Kind=="CONFIRMATION_APPLIED" && e.Revision==order.Revision)
            .SelectMany(e=>Parse<Confirmed>(e.Body).ResponseHeadBindings).ToLookup(b=>Id(b.ScheduleId));
        var items = new List<PoWorkSource>();
        foreach (var (line,schedule,part) in entries)
        {
            var id = part.EffectId;
            var account = accounts[id];
            var relevant = works.Where(w=>Affects(w,id)).ToArray();
            var transferred = relevant.Where(w=>w.Outcome=="APPLIED").SelectMany(w=>w.Transfers)
                .Where(t=>t.FromPortion==id).Sum(t=>AmountOf(t.Quantity));
            var cancelled = relevant.Where(w=>w.Outcome=="APPLIED").SelectMany(w=>w.Dispositions)
                .Where(d=>d.EffectId==id).Sum(d=>AmountOf(d.Quantity));
            var effective = account.Executed-cancelled-transferred;
            var slices = paths.SelectMany(p=>p.Parts.Where(l=>l.PortionId==id).Select(l=>(p,l))).ToArray();
            var received = slices.Where(x=>x.l.Amounts.PhysicalRoot!=null).Sum(x=>AmountOf(x.l.PoQuantity))
                + late[id].Sum(d=>AmountOf(d.Slice.Quantity));
            var transit = slices.Where(x=>x.l.Amounts.PhysicalRoot==null && x.p.State is not ("SEALED_NO_EFFECT" or "STOPPED_BEFORE_EXECUTION"))
                .Sum(x=>AmountOf(x.l.PoQuantity));
            var over = Math.Max(0,received-effective);
            var state = !heads.TryGetValue(schedule.Id,out var head) || head.State!="CURRENT" ||
                head.Response is not {Response:"ACCEPTED"} accepted || !confirmed[schedule.Id].Any(b=>b.ResponseRef==accepted.ResponseRef)
                ? "DISPUTED" : "OPEN";
            if (slices.Any(x=>x.p.State=="DISPUTED") || cancelled!=account.Disposed || over>0 || received+transit>effective)
                state="DISPUTED";
            else if (state=="OPEN" && relevant.Any(Barrier))
                state=relevant.Any(w=>Barrier(w) && w.Outcome=="APPLIED") ? "CLOSED" : "HELD";
            if (late.Contains(id) || state=="CLOSED" && events.Any(e=>e.Kind==LateEvent &&
                Parse<LateArrival>(e.Body).PortionIds.Contains(id))) state="DISPUTED";
            items.Add(new(line.Id,schedule.Id,id,part.ClaimId,part.Share.NativeGrant,part.Share.ExpectedVersion,part.Share.PrId,
                part.Share.LineId,account.RootId,account.SourceDigest,part.Share.UomCode,Qty(account.Executed),Qty(effective),
                Qty(received),Qty(transit),Qty(account.Disposed),Qty(transferred),Qty(over),
                state=="OPEN" ? Qty(effective-received-transit) : null,state));
        }
        var actions = WorkActions.Where(x=>a.Can(x.Value) && a.CanWrite("Commercial") && a.CanWrite("Source"))
            .Select(x=>x.Key).ToArray();
        return new(order.Id,order.Revision,release.Id,Version(events[^1].Id),[..items],arrivals,paths,works,actions,differences);
    }

    private sealed record LateArrival(Guid ArrivalId,Guid[] PortionIds,Guid[] Applications,PoSourceDisposition[] PriorDispositions);
    internal async Task PreserveLateArrival(GoodsReceiptArrivalV1 arrival,CancellationToken ct)
    {
        var events = await Events(arrival.PoId,ct,committedOnly:true);
        // 商品和单位只能说明到货可能涉及已关闭的订单。取消或转移的具体区间必须另有实收原件证明。
        var closed = LatestWorks(events).Where(w=>w.Outcome=="APPLIED" && w.Kind is "RECEIVING_CLOSE" or "PROCUREMENT_CLOSE").ToArray();
        if (closed.Length==0) return;
        var header = await Headers(true).SingleAsync(h=>h.Id==arrival.PoId,ct);
        if (arrival.Site!=header.SiteKey || arrival.Supplier!=header.Supplier) return;
        var content = await Content(header,ct);
        var affected = content.Lines.Where(l=>arrival.Lines.Any(x=>l.ItemKey==x.Item && l.UomCode==x.Unit.Id))
            .SelectMany(l=>l.Schedules).SelectMany(s=>s.Portions).Select(p=>p.EffectId)
            .Where(id=>closed.Any(w=>Affects(w,id))).Distinct().Order().ToArray();
        if (affected.Length==0) return;
        var work = closed.Where(w=>affected.Any(id=>Affects(w,id))).ToArray();
        var body = new LateArrival(arrival.Id,affected,work.Select(w=>w.ApplicationId!.Value).ToArray(),
            work.SelectMany(w=>w.Dispositions).Where(d=>affected.Contains(d.EffectId)).ToArray());
        await Append(header.Id,header.Revision,events[^1].Ordinal+1,LateEvent,body,"PO_SOURCE_CONFLICT",ct);
    }
}
