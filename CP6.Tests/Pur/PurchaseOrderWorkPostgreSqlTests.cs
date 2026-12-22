using System.Data;
using System.Data.Common;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Pur;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Po = CP6.Core.Services.Pur.PurchaseOrderCommercialOwner;
using static CP6.Core.Services.Pur.RfqCommercialWire;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP07_05_PO_and_GR_each_lock_once_in_both_orders_and_reacquire_after_savepoint()
    {
        var trace = new PoWorkRetry();
        await using var h = await Seed(trace);
        var po = new Po(h.Db,null!,null!,null!,null!,TimeProvider.System);
        var id = Guid.NewGuid();
        var work = new GoodsReceiptStoreV1(h.Db);
        var gr = new GoodsReceiptStoreV1(h.Db);
        await using var tx = await h.Db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        await tx.CreateSavepointAsync("before_work");
        var count = trace.RootLocks;
        await po.HoldReceiptOrder(id,work,default);
        await po.HoldReceiptOrder(id,gr,default);
        Assert.Equal(count+1,trace.RootLocks);
        await tx.RollbackToSavepointAsync("before_work");
        await po.HoldReceiptOrder(id,gr,default);
        await po.HoldReceiptOrder(id,work,default);
        Assert.Equal(count+2,trace.RootLocks);
        await tx.RollbackAsync();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_05_work_proof_excludes_savepoints_and_commit_after_snapshot()
    {
        await using var h = await Seed();
        await using var reader = server.ContextForDatabase(TenantManagementPostgresFixture.Database,
            new CP6.Core.Services.Common.TenantContext { CurrentTenantId=h.Tenant });
        var proof = new RfqRef("PO_WORK_APPROVAL",Guid.NewGuid().ToString("D"),"1");
        var po = new Po(h.Db,null!,null!,null!,null!,TimeProvider.System);
        var other = new Po(reader,null!,null!,null!,null!,TimeProvider.System);
        Task<string?> Read(Po owner) => owner.CommittedProofVersion(UseLegal,"BPA","REAL",proof.Owner,proof.Id,default);
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            await tx.CreateSavepointAsync("work_proof");
            await PoEvidence(h,proof,new { basis="隔离模拟审批" });
            Assert.Null(await Read(po));
            await tx.RollbackToSavepointAsync("work_proof");
            Assert.Null(await Read(po));
            await PoEvidence(h,proof,new { basis="隔离模拟审批" });
            await tx.ReleaseSavepointAsync("work_proof");
            Assert.Null(await Read(po));
            await tx.RollbackAsync();
        }
        await using var write = await h.Db.Database.BeginTransactionAsync();
        Assert.Null(await Read(po));
        await PoEvidence(h,proof,new { basis="隔离模拟审批" });
        await using (var before = await reader.Database.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            Assert.Null(await Read(other));
            await write.CommitAsync();
            Assert.Null(await Read(other));
            await before.CommitAsync();
        }
        await using var after = await reader.Database.BeginTransactionAsync();
        Assert.Equal("1",await Read(other));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_05_actual_purchase_40_cancel_60_seals_original_and_recovers_commit()
    {
        var commit = new CommitFault();
        var retry = new PoWorkRetry();
        await using var h = await Seed(commit,retry);
        var f = await PurchaseWorkFixture(h);
        var first = await f.Receive("0", "40", true);
        var second = await f.Receive("40", "100", false);
        var alias = await f.Gr.RegisterReceiptAsync(Guid.NewGuid(), second.Input, default);
        Assert.Equal(second.Id, alias.ResourceId);
        var initial = await f.State();
        Assert.Equal("40.000000", initial.Items.Single().Received);
        Assert.Equal("60.000000", initial.Items.Single().InTransit);
        Assert.Equal(2, initial.Paths.Single(p => p.ReceiptId == second.Id).Aliases.Count(k => k.Kind == "RECEIPT"));
        var work = Guid.NewGuid();
        var begin = f.Input("CANCEL", work, initial.Version, "60");
        retry.States.Enqueue("40001");
        retry.States.Enqueue("40P01");
        var saved = await f.Command(begin);
        Assert.Equal(2,retry.Failures);
        Assert.Equal(202, saved.Status);
        var frozen = (await f.State()).Works.Single();
        Assert.Equal("DRAINING", frozen.Phase);
        Assert.Null(frozen.ApplicationId);
        Assert.Equal("UNKNOWN", (await f.In.QueryPurchaseAsync(second.Id, second.Permit, default)).Status);
        Assert.Equal(GoodsReceiptProviderV1.ClosureKey(work,second.Id),
            (await f.State()).Paths.Single(p=>p.ReceiptId==second.Id).CloseKey);
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Gr.RegisterReceiptAsync(Guid.NewGuid(),
            second.Input with { Lines = [second.Input.Lines.Single() with { Range = new("40","50") }] }, default));
        var duplicate = f.Input("CANCEL", Guid.NewGuid(), (await f.State()).Version, "20");
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Command(duplicate));
        var resume = f.Resume(frozen);
        var draining = await f.Command(resume);
        Assert.Equal(202, draining.Status);
        var waiting = (await f.State()).Works.Single();
        Assert.Null(waiting.ApplicationId);
        Assert.Equal("SEALED_NO_EFFECT", (await f.In.QueryPurchaseAsync(second.Id, second.Permit, default)).Status);
        Assert.Equal("POSTED", (await f.In.QueryPurchaseAsync(first.Id, first.Permit, default)).Status);
        await f.Prove(waiting);
        var key = Guid.NewGuid();
        var apply = f.Resume(waiting);
        commit.Armed = true;
        Assert.Equal("PO_OUTCOME_UNKNOWN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Command(apply, key))).Message);
        var original = await f.Purchase.Original(key, default);
        Assert.Equal(original.Body, (await f.Command(apply, key)).Body);
        var final = await f.State();
        var item = Assert.Single(final.Items);
        Assert.Equal(("40.000000","40.000000","0.000000","60.000000"),
            (item.Effective, item.Received, item.InTransit, item.Disposed));
        Assert.Equal("CONFIRMED", final.Works.Single().SourceState);
        Assert.Equal("40.000000",final.Works.Single().Current.Items.Single().Effective);
        Assert.Equal("RECEIVED", (await f.Gr.ReadReceiptAsync(first.Id, default)).Physical);
        Assert.Equal("SEALED_NO_EFFECT", (await f.In.PostPurchaseAsync(second.Id, second.Permit, default)).Status);
        Assert.Equal(60m, await h.Db.Database.SqlQuery<decimal>($"""
            SELECT sum(quantity) AS "Value" FROM cp6_main_owner_v1.pr_po_dispositions WHERE tenant_id={h.Tenant}
            """).SingleAsync());
        Assert.Equal(1, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_po_v1.outbox WHERE tenant_id={h.Tenant} AND topic='SUP_SOURCE_SUCCESSOR'
            """).SingleAsync());
        var notice = Parse<JsonElement>(await h.Db.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_po_v1.outbox WHERE tenant_id={h.Tenant} AND topic='SUP_SOURCE_SUCCESSOR'
            """).SingleAsync());
        Assert.Equal(final.Works.Single().ApplicationId,notice.GetProperty("applicationId").GetGuid());
        Assert.True(notice.GetProperty("effects")[0].GetProperty("retired").GetBoolean());
        Assert.Equal("0.000000",notice.GetProperty("effects")[0].GetProperty("available").GetString());
        f.Professional.Disclose = false;
        var controller = new PurchaseOrderController(f.Service);
        var services = new ServiceCollection().AddSingleton(f.Purchase).BuildServiceProvider();
        async Task<ContentResult> Read(Guid command)
        {
            controller.ControllerContext = new() { HttpContext = new DefaultHttpContext { RequestServices = services } };
            return Assert.IsType<ContentResult>(await controller.CommercialOriginal(command.ToString("D"), default));
        }
        var hidden = await Read(key);
        Assert.Equal(404, hidden.StatusCode);
        Assert.Equal((await Read(Guid.NewGuid())).Content, hidden.Content);
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Command(duplicate,key));
        f.Professional.Disclose = true;
        Assert.Equal(original.Body, (await f.Purchase.Original(key, default)).Body);
        var stale = f.Input("CANCEL",Guid.NewGuid(),final.Version,"1") with { RevisionId=Guid.NewGuid().ToString("D") };
        Assert.Equal(404,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>f.Command(stale))).Status);
        var close = f.Input("RECEIVING_CLOSE",Guid.NewGuid(),final.Version,"0");
        await f.Command(close);
        var closure = (await f.State()).Works.Single(w=>w.Kind=="RECEIVING_CLOSE");
        await f.Prove(closure);
        await f.Command(f.Resume(closure));
        var closed = await f.State();
        Assert.Equal("CLOSED",closed.Items.Single().State);
        Assert.DoesNotContain(closed.Works,w=>w.Kind=="PROCUREMENT_CLOSE");
        var later = GrTestRef("SIMULATED_ARRIVAL_OWNER",Guid.NewGuid().ToString("D"));
        var arrival = await f.Gr.ReadArrivalAsync(f.Arrival,default);
        var source = new GrProfessionalFixture(new(Guid.Empty,later,later.Owner,"隔离迟到十件",f.Order,
            arrival.Supplier,arrival.Site,DateTimeOffset.UnixEpoch,[arrival.Lines[0] with { Quantity="10" }]),f.Stock,null!,null!);
        var lateOwner = new GoodsReceiptProviderV1(h.Db,f.Authority,f.Purchase,source);
        var late = await lateOwner.RegisterArrivalAsync(Guid.NewGuid(),new(f.Order,later),default);
        Assert.Equal("隔离迟到十件",(await lateOwner.ReadArrivalAsync(late.ResourceId,default)).EventId);
        Assert.Equal(1,await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_po_v1.outbox WHERE tenant_id={h.Tenant} AND topic='PO_SOURCE_CONFLICT'
            """).SingleAsync());
        await RevokePhysicalGrant(h,"pur-po","work.read");
        Assert.Equal(hidden.Content, (await Read(key)).Content);
    }

    private static async Task<PoWorkState> CancelRemainder(PoFixture f,string quantity,Guid? applyKey=null)
    {
        var start=f.Input("CANCEL",Guid.NewGuid(),(await f.State()).Version,quantity);
        await f.Command(start);
        var pending=(await f.State()).Works.Single();
        await f.Prove(pending);
        await f.Command(f.Resume(pending),applyKey);
        var applied=(await f.State()).Works.Single();
        Assert.Equal("APPLIED",applied.Outcome);
        return applied;
    }

    private static async Task<Guid> NotifyTen(PoFixture f)
    {
        var arrival=await f.Gr.ReadArrivalAsync(f.Arrival,default);
        var reference=GrTestRef("SIMULATED_ARRIVAL_OWNER",Guid.NewGuid().ToString("D"));
        f.Professional.AdditionalArrival=arrival with { Id=Guid.Empty,Evidence=reference,EventId="隔离模拟另一到货通知",
            Lines=[arrival.Lines.Single() with {Quantity="10"}] };
        return (await f.Gr.RegisterArrivalAsync(Guid.NewGuid(),new(f.Order,reference),default)).ResourceId;
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_05_partial_cancel_keeps_remaining_receipt_budget_for_another_arrival()
    {
        await using var h=await Seed();
        var f=await PurchaseWorkFixture(h);
        await f.Receive("0","40",true);
        await CancelRemainder(f,"20");
        var next=f with {Arrival=await NotifyTen(f)};
        var notified=await next.State();
        Assert.Equal(2,notified.Arrivals.Length);
        Assert.Empty(notified.LateReceipts);
        var item=notified.Items.Single();
        Assert.Equal(("OPEN","80.000000","40.000000","40.000000"),(item.State,item.Effective,item.Received,item.Available));
        await next.Receive("0","10",true);
        var after=await next.State();
        item=after.Items.Single();
        Assert.Equal(("OPEN","50.000000","30.000000","20.000000","0.000000"),
            (item.State,item.Received,item.Available,item.Disposed,item.OverExecution));
        Assert.Equal(2,after.Paths.Count(p=>p.State=="POSTED"));
        Assert.Equal("GR_PO_OVER_RECEIPT",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>
            f.Gr.RegisterReceiptAsync(Guid.NewGuid(),new(f.Arrival,f.Revision,[new("1",f.Line,f.Schedule,f.Portion,new("40","71"))]),default))).Message);
        Assert.Equal(0,await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_po_v1.outbox WHERE tenant_id={h.Tenant} AND topic='PO_SOURCE_CONFLICT'
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_05_late_posted_original_reconciles_cancelled_slice_once_without_permit()
    {
        var fault=new CommitFault();
        await using var h=await Seed(fault);
        var f=await PurchaseWorkFixture(h);
        await f.Receive("0","40",true);
        var applyKey=Guid.NewGuid();
        var applied=await CancelRemainder(f,"60",applyKey);
        var originalReply=await f.Purchase.Original(applyKey,default);
        var arrival=await NotifyTen(f);
        var before=await f.State();
        var prior=applied.Dispositions.Single();
        Assert.Equal("40.000000",before.Items.Single().Received);
        Assert.Empty(before.LateReceipts);
        var successor=Parse<JsonElement>(await h.Db.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_po_v1.outbox WHERE tenant_id={h.Tenant} AND topic='SUP_SOURCE_SUCCESSOR'
            """).SingleAsync());
        Assert.Equal(prior.ApplicationId,successor.GetProperty("applicationId").GetGuid());
        var eventId=successor.GetProperty("sourceEventId").GetGuid();
        var cancelledAt=await h.Db.Database.SqlQuery<DateTimeOffset>($"""
            SELECT recorded_at AS "Value" FROM cp6_po_v1.events
            WHERE tenant_id={h.Tenant} AND po_id={f.Order} AND id={eventId} AND kind='PO_FULFILMENT_WORK'
            """).SingleAsync();
        var millisecond=DateTimeOffset.FromUnixTimeMilliseconds(cancelledAt.ToUnixTimeMilliseconds());
        var at=millisecond.AddMilliseconds(-1);
        var cutoff=applied.Proofs.Single(p=>p.Owner=="PO_GR_CUTOFF");
        var cutBytes=await h.Db.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_po_v1.evidence WHERE tenant_id={h.Tenant} AND kind={cutoff.Owner}
              AND source_key={cutoff.Id} AND version={cutoff.Version}
            """).SingleAsync();
        var cutRef=new FulfilmentRefV1(cutoff.Owner,cutoff.Id,cutoff.Version,Hash(cutBytes));
        // 只模拟两份有读权的已提交专业原件。PO 依据原应用核量，夹具不写 PO 实收、许可或差异。
        var identity=new PoReceiptIdentity("SIMULATED-GR","隔离漏报原件","1","P1");
        var slice=new PoPhysicalSlice(Guid.NewGuid(),Guid.NewGuid(),f.Line,f.Schedule,f.Portion,"10.000000","EA");
        var allocation=new PoLateAllocation(slice,prior.ApplicationId,cutRef,"40.000000","50.000000");
        async Task<FulfilmentRefV1> Evidence(PoLateAllocation part,PoReceiptIdentity source,bool stock=true,
            FulfilmentRefV1? existingMovement=null,PoLateAllocation? second=null,DateTimeOffset? effectiveAt=null)
        {
            var movement=new RfqRef("WMS",Guid.NewGuid().ToString("D"),"1");
            PoLateAllocation[] parts=second==null ? [part] : [part,second];
            var original=new PoPostedMovement(movement,ScopeEnvironment,f.Order,source,effectiveAt ?? at,"POSTED",
                parts.Select(p=>p.Slice).ToArray());
            if(stock && existingMovement==null) await PoEvidence(h,movement,original);
            var movementRef=existingMovement ?? new FulfilmentRefV1(movement.Owner,movement.Id,movement.Version,Hash(Po.Canonical(original)));
            var receipt=new RfqRef("PUR_GR",Guid.NewGuid().ToString("D"),"1");
            var fact=new PoLateReceiptFact(receipt,f.Order,f.Revision,before.ReleaseId,source,original.EffectiveAt,"POSTED_BEFORE_CUTOFF",
                movementRef,second==null ? "10.000000" : "20.000000",parts);
            await PoEvidence(h,receipt,fact);
            return new(receipt.Owner,receipt.Id,receipt.Version,Hash(Po.Canonical(fact)));
        }
        Task<Guid[]> Accept(FulfilmentRefV1 reference)=>f.Purchase.RecordLateReceiptAsync(f.Order,reference,default);
        Task<int> OutboxCount()=>h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_po_v1.outbox WHERE tenant_id={h.Tenant}
            """).SingleAsync();
        var outboxBefore=await OutboxCount();
        async Task RejectTime(DateTimeOffset receivedAt,string code)
        {
            var attempted=await Evidence(allocation,identity,effectiveAt:receivedAt);
            var error=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Accept(attempted));
            Assert.Equal(409,error.Status);
            Assert.Equal(code,error.Message);
            var unchanged=await f.State();
            Assert.Equal(before.Version,unchanged.Version);
            Assert.Equal(Po.Canonical(before.Items),Po.Canonical(unchanged.Items));
            Assert.Empty(unchanged.LateReceipts);
            Assert.Equal(outboxBefore,await OutboxCount());
        }
        // 从真实取消事件取毫秒边界，避免用本机时钟猜测取消先后。
        await RejectTime(millisecond,"PO_RECEIPT_TIME_AMBIGUOUS");
        await RejectTime(cancelledAt,"PO_RECEIPT_TIME_AMBIGUOUS");
        await RejectTime(millisecond.AddMilliseconds(1).AddTicks(-1),"PO_RECEIPT_TIME_AMBIGUOUS");
        await RejectTime(millisecond.AddMilliseconds(1),"PO_FACT_CONTENT_CONFLICT");
        var fact=await Evidence(allocation,identity);
        var missing=await Evidence(allocation,identity,false);
        Assert.Equal(404,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Accept(missing))).Status);
        var overlap=allocation with {Slice=slice with {SliceId=Guid.NewGuid(),PhysicalRoot=Guid.NewGuid()},
            From="45.000000",To="55.000000"};
        foreach(var invalid in new[]{
            fact with {Owner="WMS"},fact with {Id=""},fact with {Digest=null!},fact with {Digest=new string('0',64)},fact with {Version="2"},
            await Evidence(allocation,identity,second:overlap),
            await Evidence(allocation,identity,effectiveAt:DateTimeOffset.UtcNow.AddHours(1)),
            await Evidence(allocation,identity with {DocumentLineId=""}),
            await Evidence(allocation with {ApplicationId=Guid.NewGuid()},identity),
            await Evidence(allocation with {Cutoff=cutRef with {Owner="PUR_GR"}},identity),
            await Evidence(allocation with {Cutoff=cutRef with {Digest=new string('0',64)}},identity),
            await Evidence(allocation with {From="30.000000",To="40.000000"},identity),
            await Evidence(allocation with {Slice=slice with {SliceId=before.Paths.Single().Parts.Single().Id}},identity),
            await Evidence(allocation with {Slice=slice with {PhysicalRoot=before.Paths.Single().Parts.Single().Amounts.PhysicalRoot!.Value}},identity)
        }) await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Accept(invalid));
        Assert.Equal(before.Version,(await f.State()).Version);
        fault.Armed=true;
        Assert.Equal("PO_OUTCOME_UNKNOWN",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Accept(fact))).Message);
        var operation=Assert.Single(await Accept(fact));
        Assert.Equal(operation,Assert.Single(await Accept(fact with {Id=Guid.Parse(fact.Id).ToString("B").ToUpperInvariant()})));
        var firstDifference=Assert.Single((await f.State()).LateReceipts);
        var alias=await Evidence(allocation with {From="40",To="50"},identity,existingMovement:firstDifference.Movement);
        Assert.Equal(operation,Assert.Single(await Accept(alias)));
        var duplicate=await Evidence(allocation,identity with {DocumentId="隔离重复凭证"});
        Assert.Equal("PO_FACT_CONTENT_CONFLICT",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Accept(duplicate))).Message);
        var conflict=await Evidence(allocation with {From="50.000000",To="60.000000"},identity,
            existingMovement:firstDifference.Movement);
        Assert.Equal("PO_FACT_CONTENT_CONFLICT",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Accept(conflict))).Message);
        var after=await f.State();
        Assert.Equal(originalReply.Body,(await f.Purchase.Original(applyKey,default)).Body);
        var item=after.Items.Single();
        Assert.Equal(("50.000000","40.000000","10.000000","60.000000","0.000000","DISPUTED"),
            (item.Received,item.Effective,item.OverExecution,item.Disposed,item.InTransit,item.State));
        Assert.Null(item.Available);
        Assert.Single(after.Paths);
        Assert.Equal(Po.Canonical(applied),Po.Canonical(after.Works.Single()));
        var difference=Assert.Single(after.LateReceipts);
        Assert.Equal((operation,prior.ApplicationId,prior,cutRef,fact,slice,"PENDING","PO_CUTOFF_PROOF_CONFLICT"),
            (difference.OperationId,difference.ApplicationId,difference.PriorDisposition,difference.Cutoff,difference.Fact,
                difference.Slice,difference.SourceState,difference.ReasonCode));
        Assert.Equal(Po.Canonical(difference),await h.Db.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_po_v1.outbox WHERE tenant_id={h.Tenant} AND topic='PO_SOURCE_CONFLICT'
            """).SingleAsync());
        Assert.Equal(at,difference.EffectiveAt);
        Assert.Equal(eventId,difference.ApplicationEventId);
        Assert.Equal((applied.WorkId,applied.Version),(difference.WorkId,difference.WorkVersion));
        Assert.Equal(60m,await h.Db.Database.SqlQuery<decimal>($"""
            SELECT quantity AS "Value" FROM cp6_main_owner_v1.pr_po_dispositions WHERE tenant_id={h.Tenant}
            """).SingleAsync());
        Assert.Equal("GR_PO_LEAF_UNPROVEN",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>
            f.Gr.RegisterReceiptAsync(Guid.NewGuid(),new(arrival,f.Revision,
                [new("1",f.Line,f.Schedule,f.Portion,new("0","10"))]),default))).Message);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_po_v1.evidence_readers SET valid_until=clock_timestamp()-interval '1 second'
            WHERE tenant_id={h.Tenant} AND subject={h.User} AND kind='WMS' AND source_key={difference.Movement.Id}
            """);
        Assert.Equal(404,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>f.State())).Status);
        Assert.Equal(404,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Accept(fact))).Status);
        Assert.Equal(404,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>f.Purchase.Original(applyKey,default))).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_05_second_source_failure_rolls_back_whole_application_and_stale_approval_cannot_freeze()
    {
        var probe = new PoWorkRetry();
        await using var h = await Seed(probe);
        var f = await PurchaseWorkFixture(h,split:true);
        var state = await f.State();
        Assert.Equal(2,state.Items.Length);
        var input = f.Input("CANCEL",Guid.NewGuid(),state.Version,"100") with
        {
            Items=state.Items.Select(i=>new PoWorkItem(i.ScheduleId.ToString("D"),i.PortionId.ToString("D"),i.Initial,[])).ToArray()
        };
        var awaiting = await f.Service.ApplyFulfilmentAsync(f.Order,Guid.NewGuid(),Po.Canonical(input),default);
        Assert.Equal(202,awaiting.Status);
        var unapproved = (await f.State()).Works.Single();
        Assert.Equal("AWAITING_APPROVAL",unapproved.Phase);
        Assert.Empty(unapproved.Holds);
        await f.Prove(unapproved);
        await f.Command(f.Resume(unapproved));
        var held = (await f.State()).Works.Single();
        Assert.Equal(2,held.Holds.Length);
        Assert.Equal("PO_WORK_VERSION_CONFLICT",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>
            f.Command(f.Resume(unapproved)))).Message);
        var key = Guid.NewGuid();
        var request = f.Resume(held);
        probe.FailSecond=true;
        Assert.Equal("PO_TEST_SECOND_SOURCE",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>
            f.Command(request,key))).Message);
        Assert.Equal(2,probe.Writes);
        Assert.Equal(0,await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_main_owner_v1.pr_po_dispositions WHERE tenant_id={h.Tenant}
            """).SingleAsync());
        Assert.Null((await f.State()).Works.Single().ApplicationId);
        Assert.Equal(404,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>f.Purchase.Original(key,default))).Status);
        probe.FailSecond=false;
        await f.Command(request,key);
        var final = await f.State();
        Assert.All(final.Items,i=>Assert.Equal(("0.000000",i.Initial),(i.Effective,i.Disposed)));
        Assert.Equal(2,final.Works.Single().Dispositions.Length);
    }

    private sealed class PoWorkRetry : DbCommandInterceptor
    {
        internal Queue<string> States { get; } = new();
        internal int Failures { get; private set; }
        internal int RootLocks { get; private set; }
        internal bool FailSecond { get; set; }
        internal int Writes { get; private set; }
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,CommandEventData eventData,
            InterceptionResult<int> result,CancellationToken cancellationToken=default)
        {
            if (command.CommandText.Contains("pg_advisory_xact_lock",StringComparison.Ordinal)) RootLocks++;
            if (FailSecond && command.CommandText.Contains("INSERT INTO cp6_main_owner_v1.pr_po_dispositions",StringComparison.Ordinal) && ++Writes==2)
                throw new OrderPriceCorrectionException("PO_TEST_SECOND_SOURCE",409);
            if (command.CommandText.Contains("INSERT INTO cp6_po_v1.commands",StringComparison.Ordinal) && States.TryDequeue(out var state))
            {
                Failures++;
                throw new PostgresException("隔离库模拟整笔回滚","ERROR","ERROR",state);
            }
            return base.NonQueryExecutingAsync(command,eventData,result,cancellationToken);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_05_arrival_first_dispute_scope_change_and_delay_are_not_quantity_shortcuts()
    {
        await using var h = await Seed();
        var f = await PurchaseWorkFixture(h);
        await f.Receive("0","40",true);
        var state = await f.State();
        await f.Receive("40","50",true);
        var failed = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            f.Command(f.Input("CANCEL", Guid.NewGuid(), state.Version, "60")));
        Assert.Equal(409, failed.Status);
        Assert.Empty((await f.State()).Works);
        var delayed = f.Input("DELAY", Guid.NewGuid(), state.Version, "50", [new("50", new(2027, 2, 1))]);
        await f.Command(delayed);
        var waiting = (await f.State()).Works.Single();
        await f.Prove(waiting);
        var decision = f.Resume(waiting);
        var command = Guid.NewGuid();
        var ok = await f.Command(decision,command);
        Assert.Equal(ok.Body, (await f.Command(decision,command)).Body);
        Assert.Equal(1,await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_po_v1.outbox o
            JOIN cp6_po_v1.outbox prior ON prior.tenant_id=o.tenant_id AND
              prior.event_id=(convert_from(o.body,'UTF8')::jsonb->>'previousSourceEventId')::uuid
            WHERE o.tenant_id={h.Tenant} AND o.topic='SUP_SOURCE_SUCCESSOR' AND prior.topic='PO_SUPPLY_CONFIRMED'
              AND convert_from(o.body,'UTF8')::jsonb->>'change'='DELAYED'
            """).SingleAsync());
        var current = await f.State();
        Assert.Equal("100.000000", current.Items.Single().Effective);
        Assert.Equal("50.000000", current.Items.Single().Received);
        Assert.Equal("SUCCEEDED", current.Works.Single().Phase);
        var change = f.Input("CHANGE", Guid.NewGuid(), current.Version, "50", [new("30",new(2027,2,2)),new("20",new(2027,2,3))]);
        await f.Command(change);
        var pending = (await f.State()).Works.Single(w => w.Kind == "CHANGE");
        await f.Prove(pending);
        await f.Command(f.Resume(pending));
        var changed = (await f.State()).Works.Single(w => w.Kind == "CHANGE");
        Assert.NotNull(changed.SuccessorRevisionId);
        Assert.Equal(2, changed.Transfers.Length);
        var quantities = await h.Db.Database.SqlQuery<decimal>($"""
            SELECT quantity AS "Value" FROM cp6_po_v1.schedules WHERE tenant_id={h.Tenant}
              AND po_id={f.Order} AND revision_id={changed.SuccessorRevisionId.Value} ORDER BY quantity
            """).ToArrayAsync();
        Assert.Equal(new[] {20m,30m,50m},quantities);
        Assert.Equal(1,await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_po_v1.portions WHERE tenant_id={h.Tenant} AND po_id={f.Order}
            """).SingleAsync());
        Assert.Equal(50m, changed.Transfers.Sum(t => decimal.Parse(t.Quantity, System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Equal("50.000000", (await f.State()).Items.Single().Received);
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Command(f.Resume(changed,"ABANDON")));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_05_supplier_successor_disputes_held_portion_and_preserves_original_application_gate()
    {
        await using var h = await Seed();
        var f = await PurchaseWorkFixture(h);
        var before = await f.State();
        await f.Command(f.Input("CANCEL",Guid.NewGuid(),before.Version,"60"));
        var held = (await f.State()).Works.Single();
        await f.Prove(held);
        var order = UseElement(await f.Purchase.Order(f.Order,default));
        var supplier = order.GetProperty("supplier").GetString()!;
        var hash = order.GetProperty("contentHash").GetString()!;
        var accepted = order.GetProperty("responseHeads")[0].GetProperty("response").Deserialize<Po.Statement>(RfqCommercialWire.Json)!;
        var reference = new RfqRef("PO_SUPPLIER_RESPONSE",Guid.NewGuid().ToString("D"),"1");
        var withdrawal = accepted with { Sequence=2,Response="WITHDRAWN",ResponseRef=reference,PredecessorResponseRef=accepted.ResponseRef };
        withdrawal = withdrawal with { SemanticHash=Po.ResponseHash(supplier,f.Revision,hash,withdrawal) };
        await PoEvidence(h,reference,new Po.SupplierProof(f.Order,f.Revision,supplier,hash,[withdrawal],DateTimeOffset.UtcNow.AddHours(1)));
        var ack = new Po.AckInput(f.Revision.ToString("D"),hash,reference,
            [new(f.Schedule.ToString("D"),accepted.Quantity,accepted.UomCode,"WITHDRAWN",null,"隔离供应商撤回交付承诺")],null);
        await f.Purchase.Write("confirmation.record",f.Order,$"/api/pur/po/v1/orders/{f.Order:D}/acknowledgements",
            Guid.NewGuid(),Po.Canonical(ack),default);
        var disputed = await f.State();
        Assert.Equal("DISPUTED",disputed.Items.Single().State);
        Assert.Null(disputed.Items.Single().Available);
        await f.Command(f.Resume(held));
        var after = await f.State();
        Assert.Equal("UNKNOWN",after.Works.Single().Phase);
        Assert.Null(after.Works.Single().ApplicationId);
        Assert.Equal("0.000000",after.Items.Single().Disposed);
        Assert.Equal(held.ProposalHash,after.Works.Single().ProposalHash);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_05_foreign_tenant_revoked_action_and_withdrawn_supplier_cannot_apply()
    {
        await using var h = await Seed();
        var f = await PurchaseWorkFixture(h);
        var view = await f.State();
        var start = f.Input("CANCEL",Guid.NewGuid(),view.Version,"60");
        var command = Guid.NewGuid();
        var api = new PurchaseOrderController(f.Service);
        async Task<ContentResult> Post(Guid order,PoWorkInput input,Guid key)
        {
            var ctx = new DefaultHttpContext();
            ctx.Request.Headers["Idempotency-Key"]=key.ToString("D");
            ctx.Request.Body = new MemoryStream(Po.Canonical(input));
            api.ControllerContext=new() { HttpContext=ctx };
            return Assert.IsType<ContentResult>(await api.ApplyFulfilment(order.ToString("D"),default));
        }
        await RevokePhysicalGrant(h,"pur-po","cancel.apply");
        var denied = await Post(f.Order,start,command);
        Assert.Equal(404,denied.StatusCode);
        Assert.Equal(denied.Content,(await Post(Guid.NewGuid(),start,Guid.NewGuid())).Content);
        Assert.Empty((await f.State()).Works);
        await EngineeringAction(h,"pur-po","cancel.apply");
        Assert.Equal(202,(await Post(f.Order,start,command)).StatusCode);
        var awaiting = (await f.State()).Works.Single();
        Assert.Equal("AWAITING_APPROVAL",awaiting.Phase);
        await f.Prove(awaiting);
        await f.Command(f.Resume(awaiting));
        var held = (await f.State()).Works.Single();
        var supplier = new RfqRef("PO_SUPPLIER_AGREEMENT",held.WorkId.ToString("D"),"2");
        var withdrawn = new PoWorkProof(supplier,Po.ProposalReference(held.WorkId,held.ProposalHash),f.Order,f.Revision,
            held.ReleaseId,held.ProposalHash,held.ScopeHash,"WITHDRAWN","隔离供应商撤回同意",DateTimeOffset.UtcNow.AddHours(1));
        await PoEvidence(h,supplier,withdrawn,2);
        await f.Command(f.Resume(held));
        var blocked = (await f.State()).Works.Single();
        Assert.Null(blocked.ApplicationId);
        Assert.Equal("DRAINING",blocked.Phase);
        Assert.Equal("0.000000",(await f.State()).Items.Single().Disposed);
        await using var other = await Seed();
        foreach (var action in new[] {"query","source.read","commercial.read","command.read","work.read","cancel.apply"})
            await EngineeringAction(other,"pur-po",action);
        var foreignTenant = other.Tenant;
        var foreign = other.Db;
        await foreign.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_po_v1.site_access VALUES ({foreignTenant},{other.User},{UseLegal},'BPA','REAL',
              clock_timestamp()+interval '1 hour',NULL)
            """);
        var catalog = new AuthorizationCatalogStoreV1();
        catalog.RegisterScope("pur-po","采购订单",[1,2,3,4,5],1);
        catalog.RegisterFields("pur-po",Po.PermissionFields);
        catalog.Seal();
        var http = new OperationsHttp { HttpContext=other.Http };
        var owner = new OperationsOwnerV1(foreign,http,_=>Task.FromResult(other.User),catalog.Capture);
        var outsider = new Po(foreign,owner,http,null!,null!,TimeProvider.System) { Catalog=catalog.Capture };
        var failed = await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>outsider.Write("work",f.Order,
            $"/api/pur/po/v1/orders/{f.Order:D}/fulfilment",command,Po.Canonical(start),default));
        Assert.Equal(404,failed.Status);
        Assert.Equal(0,await foreign.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_po_v1.commands WHERE tenant_id={foreignTenant}
            """).SingleAsync());
    }

    private sealed record PoReceive(Guid Id, Guid Permit, GoodsReceiptRegistrationV1 Input);
    private sealed record PoFixture(Harness H, Po Purchase, PurchaseOrderService Service, GoodsReceiptProviderV1 Gr,
        GrProfessionalFixture Professional, InboundReceiptProtocolV1 In, Guid Order, Guid Revision, Guid Line, Guid Schedule,
        Guid Portion, Guid Arrival, FulfilmentRefV1 Stock, OperationsOwnerV1 Authority)
    {
        internal Task<PoFulfilmentView> State() => Purchase.Fulfilment(Order, default);
        internal PoWorkInput Input(string kind, Guid work, string version, string qty, PoDeliveryChange[]? deliveries = null) =>
            new("START",kind,work.ToString("D"),Revision.ToString("D"),version,"隔离库采购调整",
                [new(Schedule.ToString("D"),Portion.ToString("D"),qty,deliveries ?? [])]);
        internal PoWorkInput Resume(PoWorkState work, string operation = "RESUME") =>
            new(operation,work.Kind,work.WorkId.ToString("D"),Revision.ToString("D"),work.Version,"核对原结果",[]);
        internal async Task<RfqReply> Command(PoWorkInput input, Guid? command = null)
        {
            if (input.Operation=="START" && input.Kind!="DELAY" && command==null && input.RevisionId==Revision.ToString("D"))
            {
                var view=await State();
                var hash=Po.ProposalDigest(Order,Revision,view.ReleaseId,input);
                var reference=new RfqRef("PO_WORK_APPROVAL",input.WorkId,"1");
                await PoEvidence(H,reference,new PoWorkProof(reference,Po.ProposalReference(Guid.Parse(input.WorkId),hash),
                    Order,Revision,view.ReleaseId,hash,Po.ScopeDigest(input,view),"SATISFIED","隔离模拟审批",DateTimeOffset.UtcNow.AddHours(1)));
            }
            return await Purchase.Write("work", Order, $"/api/pur/po/v1/orders/{Order:D}/fulfilment", command ?? Guid.NewGuid(),
                Po.Canonical(input),default);
        }
        internal async Task<PoReceive> Receive(string from, string to, bool post)
        {
            var input = new GoodsReceiptRegistrationV1(Arrival,Revision,[new("1",Line,Schedule,Portion,new(from,to))]);
            var receipt = (await Gr.RegisterReceiptAsync(Guid.NewGuid(),input,default)).ResourceId;
            await Gr.IssueGrantAsync(Guid.NewGuid(),receipt,new(Stock),default);
            var view = await Gr.ReadReceiptAsync(receipt, default);
            var permit = Guid.Parse(view.Grant!.Id);
            Assert.Equal("READY", (await In.PreparePurchaseAsync(receipt,permit,view.ScopeTag,default)).Status);
            if (post) Assert.Equal("POSTED", (await In.PostPurchaseAsync(receipt,permit,default)).Status);
            return new(receipt,permit,input);
        }
        internal async Task Prove(PoWorkState work)
        {
            foreach (var owner in work.Dependencies.Where(owner=>work.Proofs.All(p=>p.Owner!=owner)))
            {
                var reference = new RfqRef(owner,work.WorkId.ToString("D"),"1");
                var proof = new PoWorkProof(reference,Po.ProposalReference(work.WorkId,work.ProposalHash),Order,Revision,work.ReleaseId,work.ProposalHash,work.ScopeHash,
                    "SATISFIED","隔离库模拟外部专业签发",DateTimeOffset.UtcNow.AddHours(1));
                await PoEvidence(H,reference,proof);
            }
        }
    }

    private static async Task PoEvidence(Harness h,RfqRef reference,object body,long generation=1)
    {
        var bytes = Po.Canonical(body);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_po_v1.evidence VALUES ({h.Tenant},{UseLegal},'BPA','REAL',{reference.Owner},
                {reference.Id},{reference.Version},{generation},{bytes});
            INSERT INTO cp6_po_v1.evidence_readers VALUES ({h.Tenant},'BPA',{reference.Owner},{reference.Id},
                {h.User},clock_timestamp()+interval '2 hours') ON CONFLICT DO NOTHING;
            """);
    }

    // 仅供应商、审批和外部专业说明使用隔离库输入。准备、授权、建单、发行、确认和库存均走原服务。
    private async Task<PoFixture> PurchaseWorkFixture(Harness h,bool split=false)
    {
        var db = h.Db;
        var physical = await PhysicalReturnSetup(h,false);
        var dimensions = physical.Case.Dimensions;
        var warehouse = await db.Warehouses.AsNoTracking().SingleAsync(w => w.WarehouseCd=="W01");
        var location = await db.Locations.AsNoTracking().SingleAsync(l => l.WarehouseCd=="W01" && l.LocationCd=="RMA-Q");
        var item = await db.OutboundOrderDetails.AsNoTracking().Where(l => l.Id==Guid.Parse(physical.Case.ShipmentLineId))
            .Select(l => l.ProductCd).SingleAsync();
        // 实收夹具已安装同一伙伴读权，只补采购所需的工作区和动作。
        await ProvisionWorkspaceAfterIdentity(h,false,false,UseLegal);
        foreach (var field in new[] { "purchaseFractionDiv","purchaseTaxFractionDiv","supplyConsignDiv","purchaseLotSplitDiv" })
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO main_bp.option_values VALUES({h.Tenant},{UseLegal},{field},'1','模拟采购值',
                  {BusinessPartnerWorkspaceV1.DirectoryOwner},{field},'1',{Hash(System.Text.Encoding.UTF8.GetBytes(field))},true)
                """);
        await EnablePartnerUse(db,h.Tenant);
        var protection = new EphemeralDataProtectionProvider();
        var supplier = await CreateUsePartner(h,protection,["Supplier","AccountsPayable","PaymentSchedule","Payment"],
            ["SUPPLIER_AP","AP_SCHEDULE","SCHEDULE_PAYEE"],values:new()
            {
                ["supplierPattern"]="5",["deliveryConfirmFlg"]=true,["purchaseFractionDiv"]="1",["purchaseTaxFractionDiv"]="1",
                ["supplyConsignDiv"]="1",["purchaseLotSplitDiv"]="1",["paymentScheduleDeptCd"]="DEP",["paymentClosingDay1"]=99
            });
        var productId = await db.ProductMasters.Where(p => p.ProductCd==item).Select(p => p.Id).SingleAsync();
        var product = await ProductIdentity(h).ReadAsync(productId);
        await GrantCurrencyPolicy(h);
        var currency = await MakeCurrency(Currencies(h),CurrencyInput("CNY"));
        var pr = await ConfigurePr(h,protector:protection,environment:"REAL",item:item);
        var unit = dimensions.BaseUomRef.Id;
        Assert.Equal("EA",unit);
        var request = pr.Manual with { Lines = split ?
            [pr.Manual.Lines[0] with { Quantity="40.00000000" },pr.Manual.Lines[1] with { Quantity="60.00000000" }] :
            [pr.Manual.Lines[0] with { Quantity="100.00000000",UomCode=unit }] };
        var prId = (await pr.Owner.CreateManual(PrIntakeWire.Element(request),default)).GetProperty("resource").GetProperty("id").GetGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_heads SET approval='APPLIED',document_state='APPROVED' WHERE tenant_id={h.Tenant} AND pr_id={prId};
            INSERT INTO cp6_po_v1.site_access VALUES ({h.Tenant},{h.User},{UseLegal},'BPA','REAL',clock_timestamp()+interval '2 hours',NULL);
            """);
        var grants = await db.Database.SqlQuery<Guid>($"""
            SELECT x.grant_id AS "Value" FROM cp6_main_owner_v1.pr_assignments x
            JOIN cp6_main_owner_v1.pr_lines l USING(tenant_id,pr_id,revision,line_id)
            WHERE x.tenant_id={h.Tenant} AND x.pr_id={prId} ORDER BY l.line_no
            """).ToArrayAsync();
        if (!await db.Pub_DocSequences.AnyAsync(s=>s.BizKey=="PO"))
        {
            db.Pub_DocSequences.Add(new(){BizKey="PO",Prefix="PO",DateFormat="yyyyMMdd",SeqLength=4,ResetCycle=0});
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
        }
        foreach (var action in new[] {"query","source.read","commercial.read","command.read","create.prepare","create.execute",
            "approval.submit","attachment.disclose","release","confirmation.record","confirmation.apply",
            "work.read","cancel.apply","change.apply","supply.delay","receiving.close","procurement.close"})
            await EngineeringAction(h,"pur-po",action);
        foreach (var (menu,action) in new[]{("pur-gr","query"),("pur-gr","add"),("wms-stock","edit"),("wms-stock","query"),
            ("wms-stock","operation.seal"),("wms-inbound-receipt","post"),("wms-inbound-receipt","query")})
            await EngineeringAction(h,menu,action);
        if (!await db.Database.SqlQueryRaw<bool>("""SELECT EXISTS(SELECT FROM cp6_scope_authorization_v1.environment WHERE singleton) AS "Value" """).SingleAsync())
            await RegisterScope(h);
        var catalog = new AuthorizationCatalogStoreV1();
        catalog.RegisterScope("pur-po","采购订单",[1,2,3,4,5],1);
        catalog.RegisterFields("pur-po",Po.PermissionFields);
        foreach (var menu in new[]{"product","currency-policy","erp-business-partner","wms-stock","wms-inbound-receipt"})
        {
            catalog.RegisterScope(menu,menu,[1,2,3,4,5],5);
            catalog.RegisterFields(menu,menu.StartsWith("wms-") ? [new("UnitPrice","单价")] :
                menu=="erp-business-partner" ? BusinessPartnerWorkspaceV1.PermissionFields : []);
        }
        catalog.Seal();
        var http = new OperationsHttp { HttpContext=h.Http };
        var authority = new OperationsOwnerV1(db,http,_=>Task.FromResult(h.User),catalog.Capture);
        PoWorkParticipants? ports = null;
        var po = new Po(db,authority,http,null!,pr.Owner,TimeProvider.System,UseWorkspace(h,db,protection),protection,
            workParticipants:()=>ports!) { Catalog=catalog.Capture };
        var service = new PurchaseOrderService(db,null!,null!,null!,null!,()=>po);
        var until = DateTimeOffset.UtcNow.AddHours(1);
        var supplierHash = await db.Database.SqlQuery<string>($"""
            SELECT content_hash AS "Value" FROM main_bp.profile_revisions WHERE tenant_id={h.Tenant} AND bp_id={supplier.Id} AND revision=1
            """).SingleAsync();
        var creation = Guid.NewGuid();
        var draftId = Guid.NewGuid();
        RfqRef Ref(string kind) => new(kind,creation.ToString("D"),"1");
        var external = Ref("SIMULATED_COMMERCIAL_POLICY");
        await PoEvidence(h,external,new { purpose="隔离模拟免税及交付依据" });
        var terms = new RfqTerms("ALL_UNITS","PER_ALLOCATION","CNY",unit,unit,"1",[new(null,"0",null,"12.00000000")],null,null,
            new("EXEMPT_WITH_BASIS",null,external),[],new(null,null,new(2027,1,1),null,"UNKNOWN",null,null,"BUYER"),
            new("END_AT",until.AddDays(-2),until,null,null),null,external);
        var line = new PoAuthorizedLine(draftId,item,new(product.Reference.Owner,product.ProductId,product.Version,product.Digest),
            "100.000000",unit,"1200.0000",[new("0",null,"12.00000000","100.000000")],terms,null,"NONE",
            Ref("TECHNICAL"),grants.Select((g,i)=>new PoAuthorizedGrant(prId,g,1,1,
                split ? i==0 ? "40.000000" : "60.000000" : "100.000000",unit)).ToArray());
        var bundle = new PoAuthorizedBundle(creation,supplier.Code,new(BusinessPartnerWorkspaceV1.DirectoryOwner,supplier.Id,"1",supplierHash),
            "BPA",UseLegal,"REAL","CNY",new(currency.Reference.Owner,currency.Reference.Id,currency.Reference.Version,currency.Reference.Digest),
            "STANDARD",h.User,null,until,Ref("PO_SOURCE_CONTROL"),[line],[external],"CNY");
        await PoEvidence(h,Ref("PO_AUTHORIZED_BUNDLE"),bundle);
        await PoEvidence(h,bundle.ControlUseRef,new PoControlUse(creation,h.User,"BPA",supplier.Code,Hash(Po.Canonical(bundle.Lines)),true,until));
        await PoEvidence(h,line.TechnicalRef,new RfqTechnicalProof(item,"BPA","PURCHASE",null,"APPLICABLE",until.AddDays(-2),until,external));
        async Task<JsonElement> Send(string action,Guid? target,string path,object body)
        {
            var reply = await po.Write(action,target,"/api/pur/po/v1/"+path,Guid.NewGuid(),Po.Canonical(body),default);
            return Parse<JsonElement>(reply.Body);
        }
        var draft = new Po.PreparationInput(supplier.Code,"BPA",h.User.ToString("D"),"STANDARD",GlBusinessDay,null,null,
            [new(draftId.ToString("D"),item,"100",unit,null,null,external,external,null)]);
        var preparation = (await Send("preparation.create",null,"preparations",draft)).GetProperty("data");
        var prepared = preparation.GetProperty("id").GetGuid();
        await PoEvidence(h,new("PO_PREPARATION_RESOLUTION",prepared.ToString("D"),"1"),
            new Po.PreparationResolution(prepared,Hash(Po.Canonical(draft)),Ref("PO_AUTHORIZED_BUNDLE"),true));
        var validated = (await Send("preparation.validate",prepared,$"preparations/{prepared:D}/validate",
            new {expectedVersion=preparation.GetProperty("version")})).GetProperty("data");
        var created = await Send("create.execute",prepared,$"preparations/{prepared:D}/create-order",
            new {expectedVersion=validated.GetProperty("version"),expectedValidatedSnapshotHash=validated.GetProperty("validatedSnapshotHash")});
        var order = created.GetProperty("poId").GetGuid();
        async Task<JsonElement> View() => UseElement(await po.Order(order,default));
        var original = await View();
        var revision = original.GetProperty("initialRevisionId").GetGuid();
        var hash = original.GetProperty("contentHash").GetString()!;
        var content = original.GetProperty("content").Deserialize<PoCommercialContent>(RfqCommercialWire.Json)!;
        var schedule = content.Lines.Single().Schedules.Single();
        await PoEvidence(h,Ref("PO_RELEASE_POLICY"),new Po.ApprovalProof(revision,hash,"APPROVED",external,until));
        var approval = await Send("approval.submit",null,"approvals",new Po.ApprovalInput("PO_RELEASE",revision.ToString("D"),
            original.GetProperty("revisionVersion").GetString()!,Ref("PO_RELEASE_POLICY"),"隔离库发行",null));
        await PoEvidence(h,Ref("PO_DISCLOSURE"),new Po.Disclosure(revision,hash,supplier.Code,"模拟供应商",true,true,until));
        var path = $"orders/{order:D}/";
        await Send("release",order,path+$"revisions/{revision:D}/release",new Po.ReleaseInput(
            (await View()).GetProperty("version").GetString()!,original.GetProperty("revisionVersion").GetString()!,
            approval.GetProperty("resource").GetProperty("id").GetString()!,"模拟供应商",Ref("PO_DISCLOSURE")));
        var statement = new Po.Statement(schedule.Id,external,null,"SIM",1,"ACCEPTED",schedule.Quantity,unit,"",
            DateTimeOffset.UnixEpoch,external,null);
        statement = statement with { SemanticHash=Po.ResponseHash(supplier.Code,revision,hash,statement) };
        var declaration = new RfqRef("PO_SUPPLIER_CURRENT",schedule.Id.ToString("D"),"1");
        await PoEvidence(h,declaration,new Po.CurrentDeclaration(order,supplier.Code,revision,hash,[statement],declaration,
            statement.EffectiveAt,until,[schedule.Id]));
        await PoEvidence(h,Ref("PO_SUPPLIER_RESPONSE"),new Po.SupplierProof(order,revision,supplier.Code,hash,[statement],until));
        var ack = (await Send("confirmation.record",order,path+"acknowledgements",new Po.AckInput(revision.ToString("D"),hash,
            Ref("PO_SUPPLIER_RESPONSE"),[new(schedule.Id.ToString("D"),schedule.Quantity,unit,"ACCEPTED",null,null)],null))).GetProperty("resource");
        await PoEvidence(h,Ref("PO_CONFIRMATION_POLICY"),new Po.ConfirmPolicy(revision,hash,"UTC",true,until,true,[schedule.Id]));
        var view = await View();
        var head = view.GetProperty("responseHeads")[0];
        var confirmation = await Send("confirmation.apply",order,path+"confirmations",new Po.ConfirmInput(
            view.GetProperty("version").GetString()!,revision.ToString("D"),ack.GetProperty("id").GetString()!,ack.GetProperty("version").GetString()!,
            [schedule.Id.ToString("D")],[new(schedule.Id.ToString("D"),head.GetProperty("headId").GetString()!,"1",external)],Ref("PO_CONFIRMATION_POLICY")));
        Assert.Equal("CONFIRMATION_APPLIED",confirmation.GetProperty("effect").GetString());
        var arrival = GrTestRef("SIMULATED_ARRIVAL_OWNER",Guid.NewGuid().ToString("D"));
        var stock = GrTestRef("SIMULATED_STOCK_AND_QA_OWNER",Guid.NewGuid().ToString("D"));
        var professional = new GrProfessionalFixture(new(Guid.Empty,arrival,arrival.Owner,"隔离到货",order,supplier.Code,"BPA",
            DateTimeOffset.UnixEpoch,[new("1",item,"100",dimensions.BaseUomRef)]),stock,dimensions,new("LOCATION",warehouse.Id,location.Id))
            {HasQuality=true};
        var gr = new GoodsReceiptProviderV1(db,authority,po,professional);
        var sequence = new WmsSequenceService(db);
        var inbound = new InboundService(db,sequence,new StockMovementService(db,sequence,owner:authority),
            owner:authority,receiptSources:new([gr])).ReceiptProtocol;
        ports = new(gr,inbound);
        var arrived = await gr.RegisterArrivalAsync(Guid.NewGuid(),new(order,arrival),default);
        return new(h,po,service,gr,professional,inbound,order,revision,content.Lines.Single().Id,schedule.Id,
            schedule.Portions.First().EffectId,arrived.ResourceId,stock,authority);
    }
}
