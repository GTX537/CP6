using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseRequestSourceOwner
{
    private sealed record CreationFact(Guid Event,byte[] Body,string Number,string Manifest,Guid Line,Guid Draft,
        Guid Grant,Guid Effect,Guid Claim,long Version,decimal Quantity,string Uom,string Commercial);

    // 投递方只提供事件号和原字节。按本机已提交的出站定位组，沿当前经办人读门取回命令，和主动查回共用一笔收件。
    internal async Task<JsonElement> ReceiveDirectExecution(PurchaseOrderCommercialOwner po,Guid eventId,byte[] body,CancellationToken ct)
    {
        try { return await ReceiveOriginalExecution(po,eventId,body,ct); }
        catch(CP6.Core.Services.Erp.OrderPriceCorrectionException e) when(e.Message=="TECHNICAL_RETRY" &&
            e.InnerException is PostgresException {SqlState:"40001"})
        {
            // 续办登记与收件均可能推进认证根。只在数据库明确中止后重读整个原事件，未知提交仍交原键恢复。
            ct.ThrowIfCancellationRequested();
            return await ReceiveOriginalExecution(po,eventId,body,ct);
        }
    }

    private async Task<JsonElement> ReceiveOriginalExecution(PurchaseOrderCommercialOwner po,Guid eventId,byte[] body,CancellationToken ct)
    {
        Need(po.ParticipatesIn(db,this),"OWNER_PARTICIPANT_UNPROVEN",503);
        var u=await Run(null,false,async(a,t)=>
        {
            MovementGate(a);
            var id=await db.Database.SqlQuery<Guid?>($"""
                SELECT g.group_id AS "Value" FROM cp6_po_v1.outbox b
                JOIN cp6_po_v1.events e ON e.tenant_id=b.tenant_id AND e.id=b.event_id AND e.body=b.body
                JOIN cp6_po_v1.orders o ON o.tenant_id=e.tenant_id AND o.id=e.po_id AND o.initial_revision=e.revision_id
                JOIN cp6_main_owner_v1.pr_conversion_groups g ON g.tenant_id=o.tenant_id AND g.creation_key=o.creation_key
                WHERE b.tenant_id={Tenant} AND b.topic='PO_EXECUTION' AND b.event_id={eventId} AND b.body={body}
                  AND o.source_kind='AUTHORIZED_PURCHASE' AND e.kind='PO_CREATED' AND e.ordinal=1
                  AND cp6_pur_gr_v1.committed_tuple(b.xmin) AND cp6_pur_gr_v1.committed_tuple(e.xmin)
                  AND cp6_pur_gr_v1.committed_tuple(o.xmin) AND cp6_pur_gr_v1.committed_tuple(g.xmin)
                """).SingleOrDefaultAsync(t)??throw Error("NOT_FOUND",404);
            return await Unit(a,id,t,true,true);
        },ct);
        var command=u.Head.Steps[2].Key;
        var reply=await po.Original(command,ct);
        var data=RfqCommercialWire.Parse<JsonElement>(reply.Body).GetProperty("data");
        Need(PurchaseOrderCommercialOwner.Canonical(data).AsSpan().SequenceEqual(body),"GROUP_IDENTITY_CONFLICT",409);
        var applied=u.Head.State!="SUCCEEDED" && await AcceptReply(u.Group.Id,u.Group.Version,2,reply,po,true,ct);
        if(!applied)
            await Run(null,false,async(a,t)=>
            {
                var latest=await Unit(a,u.Group.Id,t,true,true);
                Need(latest.Head.State=="SUCCEEDED" && await db.Database.SqlQuery<bool>($"""
                    SELECT EXISTS(SELECT FROM cp6_main_owner_v1.pr_conversion_inbox WHERE tenant_id={Tenant}
                      AND producer='PUR-PO' AND creation_key={u.Head.Creation} AND event_id={eventId}
                      AND command_id={command} AND body={body} AND cp6_pur_gr_v1.committed_tuple(xmin)) AS "Value"
                    """).SingleAsync(t),"TECHNICAL_RETRY",503);
                return true;
            },ct);
        return Element(new {eventId,groupId=u.Group.Id,outcome=applied?"SUCCEEDED":"DUPLICATE"});
    }

    // 同库收件只认已提交的 PO 事件及原命令正文，不能用当前调用方提供的订单号代替。
    private async Task<JsonElement> IngestCreation(Access a,UnitOfConversion u,JsonElement body,byte[] raw,CancellationToken ct)
    {
        var h=u.Head;
        var command=h.Steps[2].Key;
        var po=body.GetProperty("poId").GetGuid();
        var data=body.GetProperty("data");
        var manifest=h.Bound!.Value.GetProperty("manifestHash").GetString();
        Need(h.Creation!=null && h.Claims!=null && data.GetProperty("canonicalGroupKey").GetGuid()==h.Creation &&
            data.GetProperty("manifestHash").GetString()==manifest && data.GetProperty("generation").GetString()=="1" &&
            data.GetProperty("terminal").GetBoolean() && data.GetProperty("completeForManifest").GetBoolean() &&
            Parse<RfqRef>(data.GetProperty("authorityRef"))==new RfqRef("PUR-PO",po.ToString("D"),"1"),
            "GROUP_IDENTITY_CONFLICT",409);
        var rows=await db.Database.SqlQuery<CreationFact>($"""
            SELECT e.id AS "Event",e.body AS "Body",o.po_no AS "Number",o.manifest_hash AS "Manifest",
              l.id AS "Line",l.manifest_row AS "Draft",p.grant_id AS "Grant",p.effect_id AS "Effect",
              p.claim_id AS "Claim",p.grant_version AS "Version",p.qty AS "Quantity",p.uom AS "Uom",l.commercial_hash AS "Commercial"
            FROM cp6_po_v1.orders o JOIN cp6_po_v1.commands c ON c.tenant_id=o.tenant_id AND c.po_id=o.id
            JOIN cp6_po_v1.events e ON e.tenant_id=o.tenant_id AND e.po_id=o.id AND e.revision_id=o.initial_revision
            JOIN cp6_po_v1.outbox b ON b.tenant_id=e.tenant_id AND b.event_id=e.id AND b.topic='PO_EXECUTION' AND b.body=e.body
            JOIN cp6_po_v1.lines l ON l.tenant_id=o.tenant_id AND l.po_id=o.id AND l.revision_id=o.initial_revision
            JOIN cp6_po_v1.schedules s ON s.tenant_id=l.tenant_id AND s.po_id=l.po_id AND s.revision_id=l.revision_id AND s.line_id=l.id
            JOIN cp6_po_v1.portions p ON p.tenant_id=s.tenant_id AND p.po_id=s.po_id AND p.revision_id=s.revision_id AND p.schedule_id=s.id
            JOIN cp6_main_owner_v1.pr_outbox x ON x.tenant_id=p.tenant_id AND x.event_id=p.effect_id AND x.pr_id={u.Batch.Pr}
            WHERE o.tenant_id={Tenant} AND o.id={po} AND o.creation_key={h.Creation} AND o.source_kind='AUTHORIZED_PURCHASE'
              AND c.key={command} AND c.actor={h.Sender??u.Batch.Actor} AND c.preparation_id={h.Preparation} AND c.response={raw}
              AND e.kind='PO_CREATED' AND e.ordinal=1 AND l.qty=p.qty AND l.uom=p.uom
              AND cp6_pur_gr_v1.committed_tuple(o.xmin) AND cp6_pur_gr_v1.committed_tuple(c.xmin)
              AND cp6_pur_gr_v1.committed_tuple(e.xmin) AND cp6_pur_gr_v1.committed_tuple(p.xmin)
              AND cp6_pur_gr_v1.committed_tuple(b.xmin)
              AND cp6_pur_gr_v1.committed_tuple(l.xmin) AND cp6_pur_gr_v1.committed_tuple(s.xmin)
              AND cp6_pur_gr_v1.committed_tuple(x.xmin)
            ORDER BY l.line_no
            """).ToArrayAsync(ct);
        Need(rows.Length==u.Plan.Rows.Length && rows.Length>0 && rows.Select(r=>r.Grant).Distinct().Count()==rows.Length &&
            rows.All(r=>r.Event==rows[0].Event && r.Manifest==manifest) &&
            rows[0].Body.AsSpan().SequenceEqual(PurchaseOrderCommercialOwner.Canonical(data)),"ORIGINAL_UNAVAILABLE",503);
        var links=new List<JsonElement>();
        foreach(var r in rows)
        {
            var allocation=u.Plan.Rows.SingleOrDefault(x=>x.Grant==r.Grant)??throw Error("GROUP_IDENTITY_CONFLICT",409);
            Need(r.Draft==allocation.DraftLine && r.Claim==h.Claims![r.Grant] && r.Version==allocation.Version &&
                r.Quantity==Quantity(allocation.Quantity) && r.Uom==allocation.Uom,"GROUP_IDENTITY_CONFLICT",409);
            links.Add(Element(new {grantRef=Local(r.Grant),quantity=Qty(r.Quantity),sourceUom=r.Uom,
                executionEffectId=r.Effect,poId=po,poNo=r.Number,poLineId=r.Line,commercialPayloadHash=r.Commercial}));
        }
        var ev=rows[0];
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_main_owner_v1.pr_conversion_inbox VALUES({Tenant},{ev.Event},{h.Creation},'PUR-PO',{command},{ev.Body})
            ON CONFLICT DO NOTHING
            """,ct);
        Need(await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_main_owner_v1.pr_conversion_inbox WHERE tenant_id={Tenant} AND producer='PUR-PO'
              AND event_id={ev.Event} AND creation_key={h.Creation} AND command_id={command} AND body={ev.Body}) AS "Value"
            """).SingleAsync(ct),"GROUP_IDENTITY_CONFLICT",409);
        return Element(new {poId=po,poNo=ev.Number,poLines=links});
    }
}
