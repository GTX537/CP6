using System.Data.Common;
using System.Text.Json;
using Npgsql;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Space;

// 提供方只能选择本库的原件关系。决定、围栏与两列事务号必须来自同一次持锁读取。
internal sealed class DeliveryAuthorizationReader(DbTransaction transaction, Guid tenant, string contextRef, string adapterRef)
{
    internal DeliveryAuthorization? Original { get; private set; }
    private bool read;

    internal async Task<bool> HoldAsync(string schema, string table, CancellationToken ct)
    {
        if (read) throw new InvalidOperationException("一次核验只能指定一个授权来源。");
        read = true;
        var tx = (NpgsqlTransaction)transaction;
        using var names = new NpgsqlCommandBuilder();
        var relation = names.QuoteIdentifier(schema) + "." + names.QuoteIdentifier(table);
        var root = Digest(Encode(new { relation, tenant, contextRef, adapterRef }));
        await using var command = new NpgsqlCommand("""
            SELECT current_setting('cp6.delivery_authority',true)=$1||':'||pg_current_xact_id()::text
            """, tx.Connection, tx);
        command.Parameters.AddWithValue(root);
        var first = await command.ExecuteScalarAsync(ct) is not true;
        command.Parameters.Clear();
        // xmin 还要排除保存点内只换正文、保留原事务号的本事务新行版本。
        command.CommandText = $"""
            SELECT approval,fence,issued::text,changed::text,cp6_wms_ctrl_v3.committed(xmin)
            FROM {relation} WHERE tenant=$1 AND context_ref=$2 AND adapter_ref=$3
            """ + (first ? " FOR SHARE" : "");
        command.Parameters.AddWithValue(tenant);
        command.Parameters.AddWithValue(contextRef);
        command.Parameters.AddWithValue(adapterRef);
        await using (var rows = await command.ExecuteReaderAsync(ct))
        {
            if (!await rows.ReadAsync(ct) || !rows.GetBoolean(4)) return false;
            var approval = JsonSerializer.Deserialize<DeliveryApproval>(rows.GetFieldValue<byte[]>(0));
            var fence = JsonSerializer.Deserialize<DeliveryFence>(rows.GetFieldValue<byte[]>(1));
            if (approval == null || fence == null) return false;
            var original = new DeliveryAuthorization(approval, fence, rows.GetString(2), rows.GetString(3));
            if (await rows.ReadAsync(ct)) return false;
            Original = original;
        }
        if (first)
        {
            command.Parameters.Clear();
            command.CommandText = "SELECT set_config('cp6.delivery_authority',$1||':'||pg_current_xact_id()::text,true)";
            command.Parameters.AddWithValue(root);
            await command.ExecuteNonQueryAsync(ct);
        }
        return first;
    }
}
