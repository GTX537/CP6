using CP6.Core.Services.Erp;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.ResourceFactRulesV1;

namespace CP6.Core.Services.Mes;

internal sealed partial class ResourceFactStoreV1
{
    internal async Task RequireSourceAsync(Guid actor, Guid machine, ResourceFactSourceRefV1 source, CancellationToken ct)
    {
        // 绑定写入使用与原 Actor 相同的授权根。当前决定仍排除本事务修改的绑定。
        await ResourceGateStoreV1.RequireNoLocalWrites(db, ["cp6_resource_fact_v1.source_bindings"], ct);
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_resource_fact_v1.source_bindings
            WHERE tenant_id={db.CurrentTenantId} AND source_id={source.SourceId} AND machine_id={machine}
              AND actor_id={actor} AND enabled) AS "Value"
            """).SingleAsync(ct))
            throw ResourceGateStoreV1.NotFound();
    }

    internal Task AddSourceVersionAsync(ResourceFactSourceRefV1 source, Guid command, CancellationToken ct)
        => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_resource_fact_v1.source_versions(tenant_id,source_id,source_fact_key,source_revision,command_id)
            VALUES({db.CurrentTenantId},{source.SourceId},{source.SourceFactKey},{Revision(source.SourceRevision)},{command})
            """, ct);

    internal async Task AddSourceMessageAsync(ResourceFactSourceRefV1 source, Guid message, Guid command, CancellationToken ct)
    {
        await ResourceGateLocksV1.Intent(db, "SOURCE_MESSAGE", $"{source.SourceId:D}/{message:D}", "RESOURCE_FACT", ct);
        var seen = await db.Database.SqlQuery<Guid?>($"""
            SELECT command_id AS "Value" FROM cp6_resource_fact_v1.source_messages
            WHERE tenant_id={db.CurrentTenantId} AND source_id={source.SourceId} AND message_id={message}
            """).SingleOrDefaultAsync(ct);
        if (seen == command) return;
        if (seen is not null) throw new OrderPriceCorrectionException("RESOURCE_SOURCE_MESSAGE_CHANGED", 409);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_resource_fact_v1.source_messages(tenant_id,source_id,message_id,command_id)
            VALUES({db.CurrentTenantId},{source.SourceId},{message},{command})
            """, ct);
    }

    internal async Task<Intent?> SourcePredecessorAsync(ResourceFactSourceRefV1 source, string cut, CancellationToken ct)
    {
        var previous = Revision(source.PredecessorSourceRevision!);
        var command = await SourceCommandAsync(source, previous, ct);
        return command is { } id ? await FindAsync(id, byIntent: false, cut, ct) : null;
    }

    internal Task<Guid?> SourceCommandAsync(ResourceFactSourceRefV1 source, long revision, CancellationToken ct)
        => db.Database.SqlQuery<Guid?>($"""
            SELECT command_id AS "Value" FROM cp6_resource_fact_v1.source_versions
            WHERE tenant_id={db.CurrentTenantId} AND source_id={source.SourceId}
              AND source_fact_key={source.SourceFactKey} AND source_revision={revision}
            """).SingleOrDefaultAsync(ct);
}
