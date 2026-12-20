using CP6.Core.Services.Erp;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.RfqCommercialWire;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseOrderCommercialOwner
{
    private static PoWorkCut Cut(PoFulfilmentView view) => new(view.Items,view.Arrivals,view.Paths);
    internal static FulfilmentRefV1 ProposalReference(Guid id,string digest) => new("PUR-PO",id.ToString("D"),"1",digest);
    internal static bool MatchesProposal(FulfilmentRefV1? candidate,Guid id,string digest) =>
        id!=Guid.Empty && InboundReceiptContractV1.Digest(digest) && InboundReceiptContractV1.Reference(candidate) &&
        InboundReceiptContractV1.SameReference(candidate!,ProposalReference(id,digest));

    private async Task<Effect> ApplyWork(Access access,Header order,PoWorkInput input,CancellationToken ct)
    {
        var workId = Id(input.WorkId);
        if (Id(input.RevisionId)!=order.Revision || !WorkActions.TryGetValue(input.Kind,out var action) ||
            !access.Can(action)) throw Missing();
        Require(input.Operation is "START" or "RESUME" or "ABANDON" && !string.IsNullOrWhiteSpace(input.Reason) &&
            input.Reason.Length<=1000,"PO_INVALID_INPUT",400);
        var view = await ReadFulfilment(access,order,true,ct);
        var prior = view.Works.SingleOrDefault(w=>w.WorkId==workId);
        var events = await Events(order.Id,ct,committedOnly:true);
        var ordinal = events[^1].Ordinal+1;
        PoWorkState work;
        if (input.Operation=="START")
        {
            Require(prior==null && input.ExpectedVersion==view.Version,"PO_REVISION_CONFLICT",409);
            work = BeginWork(order,view,input,workId);
        }
        else
        {
            if (prior==null || prior.Kind!=input.Kind) throw Missing();
            Require(input.Items.Length==0 && input.ExpectedVersion==prior.Version,"PO_WORK_VERSION_CONFLICT",409);
            Require(Pending(prior),prior.Outcome=="APPLIED" ? "PO_WORK_ALREADY_APPLIED" : "PO_WORK_CLOSED",409);
            work = prior with { Generation=prior.Generation+1,Version=Version(Guid.NewGuid()),Operation=input.Operation,
                Reason=input.Reason,Current=Cut(view) };
        }

        var firstApply = prior==null || prior.Phase=="AWAITING_APPROVAL";
        var targets = work.Proposal.Items.Select(i=>Id(i.PortionId)).ToHashSet();
        var selected = view.Items.Where(i=>targets.Contains(i.PortionId)).ToArray();
        var paths = view.Paths.Where(p=>p.Parts.Any(x=>targets.Contains(x.PortionId))).ToArray();
        var contested = selected.Any(i=>i.State=="DISPUTED") || paths.Any(p=>p.State=="DISPUTED");
        var available = selected.All(i=>AmountOf(i.Effective)-AmountOf(i.Received)>=
            AmountOf(work.Proposal.Items.Single(x=>Id(x.PortionId)==i.PortionId).Quantity));
        var abandoned = input.Operation=="ABANDON" || prior?.Phase=="CLEANUP_PENDING";
        if (!contested && !abandoned)
        {
            var heads = ResponseHeads(events);
            var hash = Hash(Canonical(await Content(order,ct)));
            var site = access.At(order.SiteKey);
            var snapshot = await new GoodsReceiptStoreV1(db).Capture(ct);
            foreach (var schedule in selected.Select(i=>i.ScheduleId).Distinct().Order())
            {
                var current = await ReceiptSupplierHead(access,site,schedule,snapshot,ct);
                await CheckCurrentResponse(access,site,order,hash,heads[schedule].Response!,ct,current);
            }
        }

        // 一次只推进一个已提交阶段。即使本事务成功写入封闭回执，也要等下一次原键读取。
        var unresolved = paths.Where(p=>p.State is not ("POSTED" or "SEALED_NO_EFFECT" or "STOPPED_BEFORE_EXECUTION")).ToArray();
        var approval = firstApply && !abandoned && work.Kind!="DELAY" && available && !contested
            ? await WorkProofs(access,order,work,["PO_WORK_APPROVAL"],ct) : null;
        var awaiting = firstApply && work.Kind!="DELAY" && approval==null;
        if (approval!=null)
        {
            Require(ScopeDigest(work.Proposal,view)==work.ScopeHash && !view.Works.Any(w=>w.WorkId!=work.WorkId &&
                targets.Any(id=>Affects(w,id)) && Barrier(w) && work.Kind!="PROCUREMENT_CLOSE"),"PO_WORK_PROOF_CONFLICT",409);
            work = work with { Proofs=approval,Frozen=Cut(view),
                Holds=FreeHolds(work.Proposal,selected) };
        }
        if (work.Kind!="DELAY" && !contested && !abandoned && available && !awaiting)
            await DrainInbound(access,work,unresolved,targets,ct);
        if (abandoned && prior?.Phase=="AWAITING_APPROVAL")
            work = work with { Phase="ABANDONED",ReasonCode=null,Holds=[] };
        else if (abandoned)
        {
            var cleanup = await WorkProofs(access,order,work,["PO_NO_EFFECT"],ct);
            work = !contested && unresolved.Length==0 && cleanup!=null
                ? work with { Phase="ABANDONED",Proofs=cleanup,ReasonCode=null,Holds=[] }
                : work with { Phase="CLEANUP_PENDING",ReasonCode="PO_CLEANUP_PENDING" };
        }
        else if (awaiting && available)
            work = work with {Phase="AWAITING_APPROVAL",Holds=[],ReasonCode="PO_APPROVAL_PENDING"};
        else if (contested)
            work = work with { Phase="UNKNOWN",ReasonCode="PO_SCOPE_DISPUTED" };
        else if (!available)
            work = work with { Phase="REJECTED",ReasonCode="PO_QUANTITY_CHANGED",Holds=[] };
        else if (firstApply || unresolved.Length!=0 && work.Kind!="DELAY")
            work = work with { Phase=unresolved.Length==0 ? "REQUESTED" : firstApply ? "DRAINING" : "UNKNOWN",
                ReasonCode=unresolved.Length==0 ? "PO_PROOF_PENDING" : "PO_INBOUND_PENDING" };
        else
        {
            var scopeHash = ScopeDigest(work.Proposal,view);
            var proofs = scopeHash==work.ScopeHash ? await WorkProofs(access,order,work,work.Dependencies,ct) : null;
            if (proofs==null)
                work = work with { Phase="DRAINING",ReasonCode="PO_PROOF_PENDING",ScopeHash=scopeHash };
            else
            {
                work = await FinalApplication(order,work with { Proofs=proofs },selected,ct);
                var final = work;
                access.FinalChecks.Add(async t=>
                {
                    var now = await AccessNow(t,committedOnly:true);
                    if (now.Actor.UserId!=access.Actor.UserId || !now.Can(action) || !now.Can("work.read") ||
                        !now.Can("command.read") || !now.CanWrite("Source") || !now.CanWrite("Commercial")) throw Missing();
                    var original = await ReadOrder(now,order.Id,t);
                    Require(original==order,"PO_REVISION_CONFLICT",409);
                    var again = await WorkProofs(now,order,final,final.Dependencies,t);
                    Require(again!=null && again.SequenceEqual(final.Proofs),"PO_PROOF_CHANGED",409);
                    foreach (var check in now.FinalChecks) await check(t);
                    access.Pin(now.Until);
                });
            }
        }
        var applied = work.Outcome=="APPLIED";
        var eventId = await Append(order.Id,order.Revision,ordinal,WorkEvent,work,applied ? null : "PO_WORK_WAKE",ct);
        if (applied) await SupplySuccessor(order,view,work,eventId,ordinal,ct);
        return new(order,"FULFILMENT_WORK",workId,work.Generation,"PO_WORK_RECORDED",Pending(work) ? 202 : 200,
            work.Proofs,work,Rejection:work.Phase=="REJECTED" ? work.ReasonCode : null);
    }

    internal static string ScopeDigest(PoWorkInput proposal,PoFulfilmentView view)
    {
        var targets = proposal.Items.Select(i=>Id(i.PortionId)).ToHashSet();
        // 原件身份和实收进入审批摘要。原在途转正式无效果不增加可处置量，仍须逐一核其终态。
        return Hash(Canonical(new {view.OrderId,view.RevisionId,view.ReleaseId,view.Arrivals,
            accounts=view.Items.Where(i=>targets.Contains(i.PortionId)).Select(i=>new { i.PortionId,i.ClaimId,
                i.GrantId,i.GrantVersion,i.RootId,i.SourceDigest,i.Effective,i.Received,i.Disposed,i.Transferred }),
            paths=view.Paths.Where(p=>p.Parts.Any(l=>targets.Contains(l.PortionId))).Select(p=>new {
                p.ReceiptId,p.ArrivalId,p.IntentHash,p.ScopeTag,p.Permit,p.RequestId,p.InboundWorkId,p.Aliases,p.Parts }) }));
    }

    private static PoWorkState BeginWork(Header order,PoFulfilmentView view,PoWorkInput input,Guid work)
    {
        Require(input.Items.Length is >0 and <=200 && input.Items.Select(i=>Id(i.PortionId)).Distinct().Count()==input.Items.Length,
            "PO_WORK_SCOPE_INVALID",400);
        if (input.Kind is "RECEIVING_CLOSE" or "PROCUREMENT_CLOSE")
            Require(input.Items.Length==view.Items.Length,"PO_WORK_SCOPE_INVALID",409);
        foreach (var item in input.Items)
        {
            var target = view.Items.SingleOrDefault(i=>i.PortionId==Id(item.PortionId) && i.ScheduleId==Id(item.ScheduleId))
                ?? throw Missing();
            var qty = AmountOf(item.Quantity);
            var rest = AmountOf(target.Effective)-AmountOf(target.Received);
            Require(target.State=="OPEN" || target.State=="CLOSED" && input.Kind=="PROCUREMENT_CLOSE" &&
                view.Works.Any(w=>w.Kind=="RECEIVING_CLOSE" && w.Outcome=="APPLIED" && Affects(w,target.PortionId)),
                "PO_WORK_HELD_OR_DISPUTED",409);
            Require(!view.Works.Any(w=>Affects(w,target.PortionId) && (Pending(w) && w.Phase!="AWAITING_APPROVAL" || w.Outcome=="APPLIED" &&
                w.Kind==input.Kind && input.Kind is "RECEIVING_CLOSE" or "PROCUREMENT_CLOSE")),"PO_WORK_HELD_OR_DISPUTED",409);
            Require(input.Kind is "RECEIVING_CLOSE" or "PROCUREMENT_CLOSE" ? qty==rest : qty>0 && qty<=rest,
                "PO_QUANTITY_CHANGED",409);
            if (input.Kind=="PROCUREMENT_CLOSE")
                Require(target.State=="CLOSED" && rest==0,"PO_RECEIVING_NOT_CLOSED",409);
            if (input.Kind is "CHANGE" or "DELAY")
                Require(item.Deliveries.Length is >0 and <=100 && (input.Kind!="DELAY" || item.Deliveries.Length==1) &&
                    item.Deliveries.All(d=>AmountOf(d.Quantity)>0 && d.Date!=default) &&
                    item.Deliveries.Sum(d=>AmountOf(d.Quantity))==qty,"PO_TRANSFER_MISMATCH",422);
            else Require(item.Deliveries.Length==0,"PO_WORK_SCOPE_INVALID",400);
        }
        string[] dependencies = input.Kind switch
        {
            "DELAY"=>["PO_SUPPLIER_DELAY"],
            "RECEIVING_CLOSE"=>["PO_WORK_APPROVAL","PO_GR_CUTOFF","PO_QUALITY_CLEARANCE"],
            "PROCUREMENT_CLOSE"=>["PO_WORK_APPROVAL","PO_GR_CUTOFF","PO_QUALITY_CLEARANCE","PO_AP_CLEARANCE","PO_FEE_DISPOSITION"],
            _=>["PO_WORK_APPROVAL","PO_SUPPLIER_AGREEMENT","PO_FEE_DISPOSITION","PO_GR_CUTOFF","PO_QUALITY_CLEARANCE","PO_AP_CLEARANCE"]
        };
        return new(work,order.Revision,view.ReleaseId,Version(Guid.NewGuid()),1,input.Kind,input.Operation,
            "REQUESTED","NOT_APPLIED",input.Kind=="CANCEL" ? "PENDING" : "NOT_REQUIRED",
            ProposalDigest(order.Id,order.Revision,view.ReleaseId,input),ScopeDigest(input,view),input,[],
            Cut(view),Cut(view),dependencies,[],null,null,[],[],null,input.Reason);
    }

    internal static string ProposalDigest(Guid order,Guid revision,Guid release,PoWorkInput input) =>
        Hash(Canonical(new {order,revision,release,input}));

    private static PoWorkHold[] FreeHolds(PoWorkInput proposal,PoWorkSource[] selected)
    {
        var holds = new List<PoWorkHold>();
        foreach (var item in proposal.Items)
        {
            var source = selected.Single(s=>s.PortionId==Id(item.PortionId));
            var end = AmountOf(source.Effective);
            var free = Math.Min(AmountOf(item.Quantity),AmountOf(source.Available ?? "0"));
            if (free>0) holds.Add(new(source.PortionId,Qty(end-free),Qty(end)));
        }
        return [..holds];
    }

    private async Task DrainInbound(Access access,PoWorkState work,PoReceiptPath[] unresolved,HashSet<Guid> targets,CancellationToken ct)
    {
        var ports = workParticipants!();
        foreach (var path in unresolved)
        {
            if (path.RequestId is not { } request || path.Parts.Any(l=>!targets.Contains(l.PortionId))) continue;
            var reader = await WorkReader(access,true,ct);
            var key = GoodsReceiptProviderV1.ClosureKey(work.WorkId,path.ReceiptId);
            var decision = GoodsReceiptProviderV1.Closure(work.WorkId,path.ReceiptId,path.IntentHash);
            if (path.CloseKey==null)
                await ports.Inbound.StartCloseWithinOwnerAsync(reader,request,key,Canonical(decision),ports.Receipts,ct);
            else if (path.CloseKey==key && path.CloseDigest==Hash(Canonical(decision)) &&
                work.Frozen.Paths.Any(p=>p.RequestId==request && p.IntentHash==path.IntentHash))
                await ports.Inbound.SealWithinOwnerAsync(reader,request,key,decision,ports.Receipts,ct);
        }
    }

    private async Task<RfqRef[]?> WorkProofs(Access access,Header order,PoWorkState work,string[] owners,CancellationToken ct)
    {
        var refs = new List<RfqRef>();
        var site = access.At(order.SiteKey);
        foreach (var owner in owners)
        {
            var key = work.WorkId.ToString("D");
            var latest = await CommittedProofVersion(site.Legal,site.SiteKey,site.Mode,owner,key,ct);
            if (latest==null) return null;
            var reference = new RfqRef(owner,key,latest);
            var fact = await ReadEvidence(access,site,reference,true,ct);
            var proof = Parse<PoWorkProof>(fact.Body);
            Require(proof.Reference==reference && MatchesProposal(proof.ProposalRef,work.WorkId,work.ProposalHash) &&
                proof.OrderId==order.Id && proof.RevisionId==order.Revision &&
                proof.ReleaseId==work.ReleaseId && proof.ProposalHash==work.ProposalHash && proof.ScopeHash==work.ScopeHash &&
                !string.IsNullOrWhiteSpace(proof.Basis),"PO_WORK_PROOF_CONFLICT",409);
            if (proof.ValidThrough<=clock.GetUtcNow() || proof.Decision!="SATISFIED" &&
                !(proof.Decision=="NOT_APPLICABLE_WITH_BASIS" && owner is "PO_FEE_DISPOSITION" or "PO_AP_CLEARANCE" or "PO_QUALITY_CLEARANCE"))
                return null;
            access.Pin(proof.ValidThrough);
            refs.Add(reference);
        }
        return [..refs];
    }

    internal Task<string?> CommittedProofVersion(string legal,string site,string mode,string owner,string key,CancellationToken ct)
    {
        OrderSourceFacts.RequireTransaction(db);
        return db.Database.SqlQuery<string>($"""
            SELECT version AS "Value" FROM cp6_po_v1.evidence
            WHERE tenant_id={Tenant} AND legal={legal} AND site={site} AND mode={mode}
              AND kind={owner} AND source_key={key} AND cp6_pur_gr_v1.committed_tuple(xmin)
            ORDER BY generation DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);
    }

    private async Task<PoWorkState> FinalApplication(Header order,PoWorkState work,PoWorkSource[] selected,CancellationToken ct)
    {
        var application = Guid.NewGuid();
        var transfers = new List<PoTransfer>();
        var dispositions = new List<PoSourceDisposition>();
        var holds = new List<PoWorkHold>();
        foreach (var source in selected)
        {
            var proposal = work.Proposal.Items.Single(i=>Id(i.PortionId)==source.PortionId);
            var qty = AmountOf(proposal.Quantity);
            var end = AmountOf(source.Effective);
            Require(end-qty>=AmountOf(source.Received) && (work.Kind=="DELAY" || AmountOf(source.InTransit)==0),
                "PO_QUANTITY_CHANGED",409);
            if (qty>0 && work.Kind!="DELAY") holds.Add(new(source.PortionId,Qty(end-qty),Qty(end)));
            if (work.Kind=="CANCEL")
            {
                var key = GoodsReceiptWireV1.StableId(new {tenant=Tenant,application,source.PortionId,source.GrantId,source.GrantVersion,
                    source.ClaimId,quantity=Qty(qty)});
                var request = new PoSourceDisposition(key,application,order.Id,source.ScheduleId,source.PortionId,
                    source.ClaimId,source.PrId,source.GrantId,source.GrantVersion,Qty(qty),source.UomCode,work.ProposalHash);
                await pr.DisposePoExecution(Transaction,request,AmountOf(source.Received)+AmountOf(source.Transferred),ct);
                dispositions.Add(request);
            }
            if (work.Kind=="CHANGE")
                foreach (var delivery in proposal.Deliveries)
                    transfers.Add(new(source.PortionId,Guid.NewGuid(),Guid.NewGuid(),Qty(AmountOf(delivery.Quantity)),delivery.Date));
        }
        Guid? successor = null;
        if (transfers.Count>0)
        {
            successor = Guid.NewGuid();
            var previous = await db.Database.SqlQuery<Guid>($"""
                SELECT id AS "Value" FROM cp6_po_v1.revisions WHERE tenant_id={Tenant} AND po_id={order.Id}
                  AND cp6_pur_gr_v1.committed_tuple(xmin) ORDER BY business_revision DESC LIMIT 1
                """).SingleAsync(ct);
            await SaveScheduleRevision(order,work,application,previous,successor.Value,transfers,ct);
        }
        var after = work.Current.Items.Select(i=>
        {
            var delta = work.Proposal.Items.SingleOrDefault(x=>Id(x.PortionId)==i.PortionId);
            if (delta==null) return i;
            var cancelled = work.Kind=="CANCEL" ? AmountOf(delta.Quantity) : 0m;
            var transferred = work.Kind=="CHANGE" ? AmountOf(delta.Quantity) : 0m;
            var retained = AmountOf(i.Effective)-cancelled-transferred;
            var closed = work.Kind is "RECEIVING_CLOSE" or "PROCUREMENT_CLOSE";
            return i with { Effective=Qty(retained), Disposed=Qty(AmountOf(i.Disposed)+cancelled),
                Transferred=Qty(AmountOf(i.Transferred)+transferred),State=closed ? "CLOSED" : "OPEN",
                Available=closed ? null : Qty(retained-AmountOf(i.Received)-AmountOf(i.InTransit)) };
        }).ToArray();
        return work with { ApplicationId=application,SuccessorRevisionId=successor,Transfers=[..transfers],Current=work.Current with {Items=after},
            Dispositions=[..dispositions],Holds=[..holds],Phase="SUCCEEDED",Outcome="APPLIED",ReasonCode=null,
            SourceState=work.Kind=="CANCEL" ? "CONFIRMED" : "NOT_REQUIRED" };
    }

    private async Task SaveScheduleRevision(Header order,PoWorkState work,Guid application,Guid previous,Guid revision,
        List<PoTransfer> transfers,CancellationToken ct)
    {
        var original = await Content(order,ct);
        var prior = LatestWorks(await Events(order.Id,ct,committedOnly:true)).SelectMany(w=>w.Transfers);
        var moves = prior.Concat(transfers).ToLookup(m=>m.FromPortion);
        var dates = moves.SelectMany(g=>g).ToDictionary(m=>m.ToSchedule,m=>m.Date);
        var lines = new List<PoCommercialLine>();
        foreach (var line in original.Lines)
        {
            if (!line.Schedules.SelectMany(s=>s.Portions).Any(p=>moves.Contains(p.EffectId)))
            {
                lines.Add(line);
                continue;
            }
            var schedules = new List<PoSchedulePart>();
            foreach (var existing in line.Schedules)
            {
                var retained = new List<PoSourcePart>();
                foreach (var part in existing.Portions)
                {
                    var moved = moves[part.EffectId];
                    var remainder = AmountOf(part.Share.Quantity)-moved.Sum(m=>AmountOf(m.Quantity));
                    Require(remainder>=0,"PO_TRANSFER_MISMATCH",409);
                    if (remainder>0) retained.Add(part with {Share=part.Share with {Quantity=Qty(remainder)}});
                    foreach (var to in moved)
                        schedules.Add(new(to.ToSchedule,to.Quantity,existing.UomCode,
                            [new(to.ToPortion,part.ClaimId,part.Share with {Quantity=to.Quantity})]));
                }
                if (retained.Count>0) schedules.Add(existing with { Portions=[..retained],
                    Quantity=Qty(retained.Sum(p=>AmountOf(p.Share.Quantity))) });
            }
            Require(schedules.Sum(s=>AmountOf(s.Quantity))==AmountOf(line.Quantity),"PO_TRANSFER_MISMATCH",409);
            lines.Add(line with { Schedules=[..schedules],DeliverySnapshotHash=Hash(Canonical(new {line.DeliverySnapshotHash,
                commitments=schedules.Select(s=>new {s.Id,s.Quantity,date=dates.TryGetValue(s.Id,out var date) ? date : (DateOnly?)null})})) });
        }
        // 只派生后继文书，不重写已发行的行、金额、税与原 Grant。新交期没有原确认资格。
        var document = original with { Lines=[..lines], Original=System.Text.Json.JsonSerializer.SerializeToElement(new {
            baseRevision=order.Revision,previous,application,work.ProposalHash,work.ScopeHash,
            original=original.Original,transfers=moves.SelectMany(g=>g),work.Proofs,state="AWAITING_CONFIRMATION"
        },RfqCommercialWire.Json) };
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_po_v1.revisions(tenant_id,po_id,id,business_revision,predecessor,content)
            SELECT tenant_id,po_id,{revision},business_revision+1,id,{Canonical(document)} FROM cp6_po_v1.revisions
            WHERE tenant_id={Tenant} AND po_id={order.Id} AND id={previous}
            """,ct);
        foreach (var line in lines)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_po_v1.lines
                SELECT tenant_id,po_id,{revision},id,line_no,manifest_row,item,qty,uom,goods_amount,commercial_hash,{line.DeliverySnapshotHash}
                FROM cp6_po_v1.lines WHERE tenant_id={Tenant} AND po_id={order.Id} AND revision_id={order.Revision} AND id={line.Id};
                INSERT INTO cp6_po_v1.tiers
                SELECT tenant_id,po_id,{revision},line_id,ordinal,applied_qty,unit_price FROM cp6_po_v1.tiers
                WHERE tenant_id={Tenant} AND po_id={order.Id} AND revision_id={order.Revision} AND line_id={line.Id}
                """,ct);
            foreach (var schedule in line.Schedules)
            {
                var terms = line.Terms.Delivery;
                if (dates.TryGetValue(schedule.Id,out var date)) terms=terms with { PromisedDate=date,LeadDays=null,
                    LeadDayKind=null,JointInterpretation=null,StartBasis="UNKNOWN",SpecifiedStart=null,CalendarRef=null };
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_po_v1.schedules VALUES ({Tenant},{order.Id},{revision},{line.Id},{schedule.Id},
                        {AmountOf(schedule.Quantity)},{schedule.UomCode},{Canonical(terms)})
                    """,ct);
            }
        }
    }

    private async Task SupplySuccessor(Header order,PoFulfilmentView view,PoWorkState work,Guid eventId,long ordinal,CancellationToken ct)
    {
        var change = work.Kind switch { "CANCEL"=>"CANCELLED", "DELAY"=>"DELAYED", "CHANGE"=>"RESCHEDULED",
            "RECEIVING_CLOSE"=>"RECEIVING_CLOSED", _=>"PROCUREMENT_CLOSED" };
        var previous = await db.Database.SqlQuery<Guid?>($"""
            SELECT e.id AS "Value" FROM cp6_po_v1.events e JOIN cp6_po_v1.outbox o
              ON o.tenant_id=e.tenant_id AND o.event_id=e.id
            WHERE e.tenant_id={Tenant} AND e.po_id={order.Id} AND e.ordinal<{ordinal}
              AND o.topic IN ('PO_SUPPLY_CONFIRMED','SUP_SOURCE_SUCCESSOR','SUPPLIER_COMMITMENT_CHANGED')
              AND cp6_pur_gr_v1.committed_tuple(e.xmin) AND cp6_pur_gr_v1.committed_tuple(o.xmin)
            ORDER BY e.ordinal DESC LIMIT 1
            """).SingleOrDefaultAsync(ct) ?? throw Error("PO_SUPPLY_PREDECESSOR_UNPROVEN",409);
        var effects = work.Current.Items.Select(i=>
        {
            var delta = work.Proposal.Items.SingleOrDefault(x=>Id(x.PortionId)==i.PortionId);
            var retired = i.State=="CLOSED" || AmountOf(i.Effective)<=AmountOf(i.Received);
            return new { i.LineId,i.ScheduleId,i.PortionId,i.GrantId,i.GrantVersion,i.UomCode,i.Received,i.InTransit,
                i.Effective,affected=delta!=null,retired,qualified=!retired && i.State=="OPEN",
                available=i.Available,deliveries=delta?.Deliveries };
        }).ToArray();
        var body = Canonical(new {owner="PUR-PO",orderId=order.Id,revisionId=order.Revision,work.ReleaseId,
            sourceEventId=eventId,previousSourceEventId=previous,sequence=Seq(ordinal),work.ApplicationId,work.WorkId,work.ProposalHash,change,
            work.SuccessorRevisionId,work.Dispositions,work.Transfers,effects});
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_po_v1.outbox VALUES({Tenant},{eventId},'SUP_SOURCE_SUCCESSOR',{body})
            """,ct);
    }
}
