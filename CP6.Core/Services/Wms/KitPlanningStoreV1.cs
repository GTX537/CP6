using System.Globalization;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.KitCompositionV1;

namespace CP6.Core.Services.Wms;

internal sealed class KitPlanningStoreV1(CP6Context db, Guid environment)
{
    internal sealed record Row(Guid Id, long Revision, Guid Operation, string State, Guid Creator, string Kind,
        string Sku, byte[] Body, string Digest);
    internal IQueryable<Row> Rows => db.Database.SqlQuery<Row>($"""
        SELECT object_id AS "Id",revision AS "Revision",operation_id AS "Operation",state AS "State",
          creator_id AS "Creator",kind AS "Kind",sku AS "Sku",body AS "Body",digest AS "Digest"
        FROM cp6_kit_plan_v1.versions WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment}
          AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
        """);

    internal KitRecordV1 Open(Row row)
    {
        var value = JsonSerializer.Deserialize<KitSnapshotV1>(row.Body);
        if (value == null || value.TenantId != db.CurrentTenantId || value.EnvironmentId != environment ||
            row.Creator != value.Creator || row.Kind != value.Kind || row.State != value.State ||
            row.Digest != MainOwnerOperationJournalV1.Digest(row.Body) || row.Sku != value.Definition.Sku)
            throw Fail("KIT_ORIGINAL_UNAVAILABLE", 503);
        return new(new(Owner, row.Id, row.Revision.ToString(CultureInfo.InvariantCulture), row.Digest), value);
    }

    internal async Task<KitRecordV1> Save(KitCommandV1 command, long revision, KitSnapshotV1 value, CancellationToken ct)
    {
        var bytes = MainOwnerOperationJournalV1.Encode(value);
        var digest = MainOwnerOperationJournalV1.Digest(bytes);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_kit_plan_v1.versions
              (tenant_id,environment_id,object_id,revision,operation_id,creator_id,kind,sku,state,body,digest)
            VALUES ({db.CurrentTenantId},{environment},{command.ObjectId},{revision},{command.OperationId},
              {value.Creator},{value.Kind},{value.Definition.Sku},{value.State},{bytes},{digest})
            """, ct);
        return new(new(Owner, command.ObjectId, revision.ToString(CultureInfo.InvariantCulture), digest), value);
    }

    internal async Task<KitOriginalV1?> Recover(Guid operation, Guid actor, Func<KitRecordV1, Task> disclose, CancellationToken ct)
    {
        var row = await Rows.SingleOrDefaultAsync(x => x.Operation == operation, ct);
        if (row == null) return null;
        var original = await new MainOwnerOperationJournalV1(db).Read(Owner, operation, ct);
        if (original?.Actor != actor) throw Hidden();
        var record = Open(row);
        await disclose(record);
        if (original.State != "COMMITTED" || original.Contract != Owner || original.Input == null ||
            !MainOwnerOperationJournalV1.Matches(original, original.Input) || !original.Objects.SequenceEqual([row.Id]))
            throw Fail("KIT_ORIGINAL_UNAVAILABLE", 503);
        var input = JsonSerializer.Deserialize<KitCommandV1>(original.Input);
        var result = JsonSerializer.Deserialize<KitResultV1>(original.Result);
        if (input == null || input.ObjectId != row.Id || input.OperationId != operation ||
            result != new KitResultV1(operation, row.Id, input.Action, record.Reference, row.State, original.Digest!))
            throw Fail("KIT_ORIGINAL_UNAVAILABLE", 503);
        return new(input, result);
    }

    internal async Task VerifyWrite(KitResultV1 result, Guid actor, byte[] input, CancellationToken ct)
    {
        var journal = await new MainOwnerOperationJournalV1(db).Read(Owner, result.OperationId, ct);
        if (journal == null || journal.Actor != actor || !MainOwnerOperationJournalV1.Matches(journal, input) ||
            !journal.Result.SequenceEqual(MainOwnerOperationJournalV1.Encode(result)) ||
            !await db.Database.SqlQuery<bool>($"""
              SELECT EXISTS(SELECT FROM cp6_kit_plan_v1.versions WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment}
                AND object_id={result.ObjectId} AND operation_id={result.OperationId} AND digest={result.Reference.Digest}
                AND writer_xid=pg_current_xact_id_if_assigned()) AS "Value"
              """).SingleAsync(ct))
            throw Fail("KIT_WRITE_ROLLED_BACK", 503);
    }
}
