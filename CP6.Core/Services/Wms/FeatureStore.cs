using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.WmsControl;

namespace CP6.Core.Services.Wms;

internal sealed class FeatureStore(CP6Context db, Guid environment, UserPermissionContext actor, string[] allowed)
{
    internal const string Journal = "WMS-CTRL-01/feature-changes";
    internal sealed record Row(Guid Id, string Warehouse, int Revision, byte[] Snapshot);
    internal sealed record Attempt(Guid Operation, Guid Change, Guid Actor, int Number, string Status, byte[] Input);
    internal FeatureGate Gate => new(db,environment);
    internal FeatureSources Sources => new(db,environment);
    internal Guid Environment => environment;
    internal Guid Actor { get; } = actor.UserId;
    internal void Require(string warehouse)
    {
        if (allowed.Length == 0 || !allowed.Contains(warehouse)) throw Hidden();
    }

    private IQueryable<Row> Events() => db.Database.SqlQuery<Row>($"""
        SELECT change_id AS "Id",warehouse AS "Warehouse",revision AS "Revision",snapshot AS "Snapshot"
        FROM cp6_wms_ctrl_v3.events WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment}
            AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned() AND pg_visible_in_snapshot(writer_xid,pg_current_snapshot())
        """).Where(e => allowed.Contains(e.Warehouse));

    internal async Task<FeatureChange> Read(Guid id, CancellationToken ct)
    {
        var row = await Events().Where(x => x.Id == id).OrderByDescending(x => x.Revision).FirstOrDefaultAsync(ct)
            ?? throw Hidden();
        return Read(row);
    }

    private static FeatureChange Read(Row row)
    {
        var value = JsonSerializer.Deserialize<FeatureChange>(row.Snapshot,Codec) ?? throw Fenced();
        if (value.Id!=row.Id || value.Warehouse!=row.Warehouse || row.Revision!=value.Sequence) throw Fenced();
        return value;
    }

    internal async Task<FeatureChange?> Active(string warehouse,CancellationToken ct)
    {
        var rows = Events().Where(x => x.Warehouse == warehouse);
        var heads = await rows.Where(x => !rows.Any(y => y.Id == x.Id && y.Revision > x.Revision)).ToArrayAsync(ct);
        return heads.Select(Read).SingleOrDefault(x => !x.Terminal || x.NeedsRelease);
    }

    internal static async Task<ControlRef> Warehouse(CP6Context db,string warehouse,CancellationToken ct)
    {
        var source = await db.Warehouses.AsNoTracking().Where(w => w.WarehouseCd==warehouse && !w.IsDeleted)
            .Select(w => new { w.TenantId,w.Id,w.WarehouseCd,w.RowVersion }).SingleOrDefaultAsync(ct) ?? throw Hidden();
        return Reference(source.Id.ToString("D"),Hash(source),source,"WMS-MASTER-01");
    }

    internal async Task<FeatureContext> Context(string warehouse, CancellationToken ct)
    {
        Require(warehouse);
        var master = await Warehouse(db,warehouse,ct);
        var flag = await db.WmsFeatureFlags.AsNoTracking().SingleOrDefaultAsync(f => f.WarehouseCd==warehouse && !f.IsDeleted,ct);
        var actual = flag==null ? new FeatureValues(false,false,180)
            : new FeatureValues(flag.ProductionMoveEnabled,flag.SerialLpnEnabled,flag.ScanRetentionDays);
        var version = flag == null ? "ABSENT/0" : Hash(new { environment,Id=Guid.Parse(master.Id),flag.RowVersion,actual });
        var effective = flag==null ? null : Reference(flag.Id.ToString("D"),version,new { flag.Id,version,actual });
        var epoch = Hash(new { environment,master,version });
        var basis = new FeatureBasis(master,warehouse,flag==null ? "ABSENT":"PRESENT",effective,version,actual,epoch);
        var reference = Reference(Hash(new { environment,db.CurrentTenantId,basis }),"1",basis);
        var original = Original(reference,"FeatureBaseContextSnapshot",basis);
        var stored = await db.Database.SqlQuery<byte[]>($"""
            SELECT original AS "Value" FROM cp6_wms_ctrl_v3.contexts
            WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment} AND warehouse={warehouse} AND id={reference.Id}
            """).SingleOrDefaultAsync(ct);
        if (stored==null)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_wms_ctrl_v3.contexts(tenant_id,environment_id,warehouse,id,original)
                VALUES ({db.CurrentTenantId},{environment},{warehouse},{reference.Id},{Bytes(basis)})
                """,ct);
        else if (!stored.AsSpan().SequenceEqual(Bytes(basis))) throw Fenced();
        var active = await Active(warehouse,ct);
        return new(reference,original,master,warehouse,basis.Presence,effective,version,actual,epoch,
            active==null ? null : Reference(active.Id.ToString("D"),active.Revision,active),
            Hash(new { Actor,warehouses=allowed.Order(StringComparer.Ordinal) }),await Now(db,ct),
            $"warehouse/{master.Id}/feature-changes",FeatureSources.Policy);
    }

    internal Task<bool> HasContext(string warehouse, ControlRef reference, CancellationToken ct) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_wms_ctrl_v3.contexts
                WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment} AND warehouse={warehouse} AND id={reference.Id}
                  AND encode(sha256(original),'hex')={reference.Digest}
                  AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned() AND pg_visible_in_snapshot(writer_xid,pg_current_snapshot())) AS "Value"
            """).SingleAsync(ct);

    internal async Task<FeatureReceipt?> Recover(Guid operation,string action,string target,byte[]? input,CancellationToken ct)
    {
        if (allowed.Length==0) throw Hidden();
        var original = await new MainOwnerOperationJournalV1(db).ReadCommitted(Journal,operation,ct);
        if (original==null)
        {
            if (input!=null)
            {
                var prior = await LastAttempt(Guid.Empty,operation,ct);
                if (prior!=null && prior.Actor!=Actor) throw Hidden();
                if (prior!=null && !prior.Input.AsSpan().SequenceEqual(input)) throw Conflict();
            }
            return null;
        }
        if (original.Actor!=Actor || original.State!="COMMITTED" || original.Contract!=Contract || original.Input==null) throw Hidden();
        var receipt = JsonSerializer.Deserialize<FeatureReceipt>(original.Result) ?? throw Fenced();
        var identity = JsonSerializer.Deserialize<ControlIdentity>(original.Input,Codec) ?? throw Fenced();
        if (identity.Environment!=environment || !allowed.Contains(identity.Warehouse) || receipt.OperationId!=operation) throw Hidden();
        if (input!=null && !MainOwnerOperationJournalV1.Matches(original,input)) throw Conflict();
        if (receipt.TargetKey!=target || receipt.Command!=action) throw Hidden();
        return receipt;
    }

    internal sealed record ControlIdentity(Guid Environment,string Warehouse,string Action,JsonElement Envelope);
    internal byte[] Input<T>(string warehouse,string action,ControlCommand<T> command) =>
        Bytes(new ControlIdentity(environment,warehouse,action,JsonSerializer.SerializeToElement(command,Codec)));

    internal async Task<FeatureReceipt> Record(FeatureReceipt receipt,string warehouse,byte[] input,FeatureChange? change,
        object evidence,CancellationToken ct)
    {
        if (change!=null)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_wms_ctrl_v3.events(tenant_id,environment_id,warehouse,change_id,revision,operation_id,actor_id,action,state,snapshot)
                VALUES ({db.CurrentTenantId},{environment},{warehouse},{change.Id},{change.Sequence},{receipt.OperationId},
                    {Actor},{receipt.Command},{receipt.Code},{Bytes(change)})
                """,ct);
        await new MainOwnerOperationJournalV1(db).Store(Journal,Contract,receipt.OperationId,Actor,input,receipt,
            [receipt.ChangeId],new { environment,warehouse,receipt,evidence },ct);
        return receipt;
    }

    internal Task Outbox(Guid id,Guid change,string kind,Guid? submission,byte[] payload,CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_wms_ctrl_v3.outbox(tenant_id,environment_id,id,change_id,kind,submission_id,payload,payload_digest)
            VALUES ({db.CurrentTenantId},{environment},{id},{change},{kind},{submission},{payload},{HashBytes(payload)})
            """,ct);

    internal Task<Attempt?> LastAttempt(Guid id, Guid operation,CancellationToken ct) =>
        db.Database.SqlQuery<Attempt>($"""
            SELECT operation_id AS "Operation",change_id AS "Change",actor_id AS "Actor",attempt AS "Number",status AS "Status",input AS "Input"
            FROM cp6_wms_ctrl_v3.attempts
            WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment}
                AND (change_id={id} OR operation_id={operation})
                AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned() AND pg_visible_in_snapshot(writer_xid,pg_current_snapshot())
            ORDER BY (operation_id={operation}) DESC,attempt DESC,(status='RUNNING') ASC LIMIT 1
            """).SingleOrDefaultAsync(ct);

    internal Task<int> Mark(Guid id, Guid op,int number,string status,byte[] input,CancellationToken ct)
    {
        if (status=="FAILED_NO_EFFECT")
            return db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_wms_ctrl_v3.attempts(tenant_id,environment_id,change_id,operation_id,actor_id,attempt,status,input)
                SELECT a.tenant_id,a.environment_id,a.change_id,a.operation_id,a.actor_id,a.attempt,'FAILED_NO_EFFECT',a.input
                FROM cp6_wms_ctrl_v3.attempts a
                WHERE a.tenant_id={db.CurrentTenantId} AND a.environment_id={environment} AND a.change_id={id}
                    AND a.operation_id={op} AND a.actor_id={Actor} AND a.attempt={number} AND a.status='RUNNING' AND a.input={input}
                    AND a.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                    AND pg_visible_in_snapshot(a.writer_xid,pg_current_snapshot())
                    AND NOT EXISTS (SELECT FROM cp6_wms_ctrl_v3.attempts b
                        WHERE b.tenant_id=a.tenant_id AND b.environment_id=a.environment_id AND b.operation_id=a.operation_id
                        AND (b.attempt>a.attempt OR (b.attempt=a.attempt AND b.status<>'RUNNING')))
                    AND NOT EXISTS (SELECT FROM cp6_main_owner_v1.operations o
                        WHERE o.tenant_id=a.tenant_id AND o.owner={Journal} AND o.operation_id=a.operation_id)
                """,ct);
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_wms_ctrl_v3.attempts(tenant_id,environment_id,change_id,operation_id,actor_id,attempt,status,input)
            VALUES ({db.CurrentTenantId},{environment},{id},{op},{Actor},{number},{status},{input})
            """,ct);
    }
}
