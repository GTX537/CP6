using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;
using static CP6.Core.Services.Wms.Reservations.RsvRules;

namespace CP6.Core.Services.Wms.Reservations;

internal sealed record RsvRosterChange(Guid RequestId,string Channel,FulfilmentRefV1? Previous,bool Revoke,
    DateTimeOffset Until,FulfilmentRefV1[] Registrations);
internal sealed record RsvSigner(Guid Actor,string Action,string PermissionVersion,string RegistryVersion,int Scope);
internal sealed record RsvRosterRecord(Guid Command,RsvRosterChange Change,string Producer,long Revision,
    RsvSigner Authorization,RsvWriterProof Proof,RsvParticipant[] Members,string WriterXid)
{
    [JsonIgnore]
    internal FulfilmentRefV1 Reference=>new(Producer,Command.ToString("D"),Revision.ToString(CultureInfo.InvariantCulture),Digest(Encode(this)));
}
internal sealed record RsvRosterCheck(string State,RsvRosterRecord? Original,string? Reason);

// 版本槽与命令分别唯一。相同的顶层事务号覆盖全部子事务，不能用 xmin 或写入时间判断已提交。
internal sealed class ReservationRosterStoreV1(CP6Context db)
{
    internal const string Commands="Main.Wms.ReservationRoster.Commands.v1";
    internal const string Slots="Main.Wms.ReservationRoster.Versions.v1";
    private const string Registration="WMS-RSV-CHANNEL-1",Issue="WMS-RSV-ROSTER-1";
    private sealed record Row(Guid Id,Guid Actor,string Contract,byte[] Input,string Digest,byte[] Body,string Writer,bool Own);
    private static Exception Broken()=>RmaFormalStoreV1.Error("ROSTER_HISTORY_INVALID",409);
    private Guid Tenant=>db.CurrentTenantId;
    internal static Guid Root(Guid tenant,RsvRequest r)=>new(Convert.FromHexString(
        Hash("RSV-ROSTER-SCOPE-1",new {tenant,r.Environment,r.Mode,r.Scope,r.Source.Dimensions})[..32]),bigEndian:true);
    internal static Guid ScopeId(Guid tenant,RsvRequest r,Guid? sandbox)=>new(Convert.FromHexString(
        Hash("RSV-ROSTER-SANDBOX-1",new {root=Root(tenant,r),sandbox})[..32]),bigEndian:true);
    private static Guid Slot(RsvRosterRecord item)=>new(Convert.FromHexString(Hash("RSV-ROSTER-SLOT-1",
        new {item.Proof.ScopeId,item.Change.Channel,item.Revision})[..32]),bigEndian:true);
    internal Task<string> Xid(CancellationToken ct)=>db.Database.SqlQueryRaw<string>(
        """SELECT pg_current_xact_id()::text AS "Value" """).SingleAsync(ct);
    internal Task<DateTimeOffset> Now(CancellationToken ct)=>db.Database.SqlQueryRaw<DateTimeOffset>(
        """SELECT clock_timestamp() AS "Value" """).SingleAsync(ct);
    private static string Contract(string channel)=>channel=="ROSTER"?Issue:Registration;

    internal async Task Append(RsvRosterRecord item,CancellationToken ct)
    {
        var journal=new MainOwnerOperationJournalV1(db);
        var input=Encode(item.Change);
        var audit=new {item.WriterXid,item.Authorization,item.Change.Previous,item.Proof.ScopeId,item.Reference};
        Guid[] objects=[item.Proof.ScopeId,item.Change.RequestId,item.Proof.Root,..item.Proof.Rows];
        foreach(var (owner,id) in new[]{(Commands,item.Command),(Slots,Slot(item))})
            await journal.Store(owner,Contract(item.Change.Channel),id,item.Authorization.Actor,input,item,objects,audit,ct);
    }

    private IQueryable<Row> Rows(Guid scope)=>db.Database.SqlQuery<Row>($"""
        SELECT operation_id AS "Id",actor_id AS "Actor",contract AS "Contract",input_bytes AS "Input",
          input_sha256 AS "Digest",result_bytes AS "Body",audit_json->>'WriterXid' AS "Writer",
          (audit_json->>'WriterXid') IS NOT DISTINCT FROM pg_current_xact_id_if_assigned()::text AS "Own"
        FROM cp6_main_owner_v1.operations
        WHERE tenant_id={Tenant} AND owner={Slots} AND object_ids[1]={scope}
        """);

    internal Task<bool> Managed(Guid root,CancellationToken ct)=>db.Database.SqlQuery<bool>($"""
        SELECT EXISTS(SELECT FROM cp6_main_owner_v1.operations
          WHERE tenant_id={Tenant} AND owner={Slots} AND object_ids[3]={root}) AS "Value"
        """).SingleAsync(ct);
    internal async Task<RsvRosterRecord?> Original(Guid scope,Guid command,Guid actor,CancellationToken ct)
    {
        var original=await new MainOwnerOperationJournalV1(db).Read(Commands,command,ct);
        if(original==null)return null;
        if(original.Actor!=actor || original.Objects.FirstOrDefault()!=scope)throw Hidden();
        var value=Decode(original.Result);
        if(value.Command!=command || value.Authorization.Actor!=actor || value.Proof.ScopeId!=scope ||
            Contract(value.Change.Channel)!=original.Contract || !Matches(original,Encode(value.Change)))throw Broken();
        var slot=await Rows(scope).SingleOrDefaultAsync(x=>x.Id==Slot(value),ct)??throw Broken();
        if(slot.Own)throw Hidden();
        if(!slot.Body.AsSpan().SequenceEqual(original.Result))throw Broken();
        Validate(slot,value,scope);
        return value;
    }

    internal async Task<Dictionary<string,RsvRosterRecord>> Heads(Guid scope,CancellationToken ct,RsvRosterRecord? pending=null)
    {
        var rows=await Rows(scope).ToArrayAsync(ct);
        var records=new List<RsvRosterRecord>();
        var seen=false;
        foreach(var row in rows)
        {
            var item=Decode(row.Body);
            Validate(row,item,scope);
            if(row.Own)
            {
                if(pending==null || seen || item.Reference!=pending.Reference)throw RmaFormalStoreV1.Error("ROSTER_PENDING",409);
                seen=true;
                continue;
            }
            records.Add(item);
        }
        if(pending!=null && !seen)throw Broken();
        var heads=new Dictionary<string,RsvRosterRecord>(StringComparer.Ordinal);
        foreach(var item in records.OrderBy(x=>x.Change.Channel,StringComparer.Ordinal).ThenBy(x=>x.Revision))
        {
            var previous=heads.GetValueOrDefault(item.Change.Channel);
            if(item.Revision!=(previous?.Revision??0)+1 || item.Change.Previous!=previous?.Reference ||
                item.Change.Revoke && (previous==null || previous.Change.Revoke))throw Broken();
            heads[item.Change.Channel]=item;
        }
        // 一次双向核对，不容许缺少配对原件、命令与版本分叉、保存点回滚后仅留内存标志。
        if(await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_main_owner_v1.operations v
              WHERE v.tenant_id={Tenant} AND v.owner IN ({Slots},{Commands}) AND v.object_ids[1]={scope}
              AND NOT EXISTS (SELECT FROM cp6_main_owner_v1.operations c WHERE c.tenant_id=v.tenant_id
                AND c.owner=CASE WHEN v.owner={Slots} THEN {Commands} ELSE {Slots} END
                AND (c.actor_id,c.contract,c.input_bytes,c.result_bytes,c.audit_json,c.object_ids,c.input_sha256,c.state)
                   =(v.actor_id,v.contract,v.input_bytes,v.result_bytes,v.audit_json,v.object_ids,v.input_sha256,'COMMITTED')
                AND (CASE WHEN v.owner={Commands} THEN v.operation_id ELSE c.operation_id END)::text
                   =convert_from(v.result_bytes,'UTF8')::jsonb->>'Command')) AS "Value"
            """).SingleAsync(ct))throw Broken();
        return heads;
    }

    internal async Task<Guid[]> IssuedScopes(Guid[] rows,CancellationToken ct)=>
        await db.Database.SqlQuery<Guid>($"""
            SELECT DISTINCT object_ids[1] AS "Value" FROM cp6_main_owner_v1.operations
            WHERE tenant_id={Tenant} AND owner={Slots} AND contract={Issue} AND object_ids[4:] && {rows}
            """).ToArrayAsync(ct);

    private static RsvRosterRecord Decode(byte[] bytes)
    {
        try{return JsonSerializer.Deserialize<RsvRosterRecord>(bytes)??throw Broken();}
        catch(JsonException){throw Broken();}
    }
    private static void Validate(Row row,RsvRosterRecord item,Guid scope)
    {
        if(item.Proof==null || item.Change==null || item.Authorization==null || item.Proof.ScopeId!=scope ||
            row.Id!=Slot(item) || item.Command==Guid.Empty || item.Authorization.Actor!=row.Actor ||
            row.Contract!=Contract(item.Change.Channel) || row.Digest!=Digest(row.Input) ||
            !row.Input.AsSpan().SequenceEqual(Encode(item.Change)) || !row.Body.AsSpan().SequenceEqual(Encode(item)) ||
            item.WriterXid!=row.Writer || !ulong.TryParse(row.Writer,out var xid) || xid==0 ||
            !Named(item.Change.Channel) || !Named(item.Producer,64) || item.Revision<1)throw Broken();
    }
}
