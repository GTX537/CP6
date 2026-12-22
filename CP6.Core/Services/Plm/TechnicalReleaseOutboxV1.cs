using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Platform.EntityFramework;
using CP6.Platform.Messaging.NativeContracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using static CP6.Core.Services.Mes.WorkOrderTechnicalNoticeV1;

namespace CP6.Core.Services.Plm;

// 独立于库存和旧桥接的本地路由。平台发件原文不可修改，尝试和目标原结果分别由各自 Owner 追加。
internal sealed class TechnicalReleaseOutboxV1(DbContextOptions<TechnicalReleaseOutboxV1> options)
    : DbContext(options), ICp6OutboxEnvelopeValidator
{
    private const string Topic = "main.plm.mes.work-order.technical.v1";
    protected override void OnModelCreating(ModelBuilder model)
    {
        model.AddCp6TransactionalMessaging("cp6_main_owner_v1");
        var message = model.Entity<Cp6OutboxMessage>();
        message.ToTable("technical_messages", "cp6_main_owner_v1");
        message.Ignore(x => x.RowVersion);
    }

    private static Cp6OutboxEnvelope Envelope(WorkOrderTechnicalNoticeV1 n, Guid operation, byte[] bytes) =>
        new($"rel:{n.Scope.TenantId:N}:{n.DeliveryId:N}", n.Scope.TenantId, Topic, n.Scope.RootId.ToString("D"),
            bytes, n.Scope.DispatchId.ToString("D"), operation.ToString("D"), n.DeliveryId.ToString("D"), 1);

    public Cp6MessageValidationResult Validate(Cp6OutboxEnvelope envelope)
    {
        var n = Decode(envelope.Payload.ToArray());
        return Guid.TryParseExact(envelope.CausationId, "D", out var operation) && operation != Guid.Empty &&
            envelope == Envelope(n, operation, envelope.Payload.ToArray()) with { Payload = envelope.Payload }
            ? Cp6MessageValidationResult.Valid : new(false, "TECHNICAL_ROUTE_INVALID");
    }

    private static async Task<TechnicalReleaseOutboxV1> Attach(CP6Context db, CancellationToken ct)
    {
        var native = db.Database.CurrentTransaction?.GetDbTransaction();
        if (!db.Database.IsNpgsql() || native == null || !ReferenceEquals(native.Connection, db.Database.GetDbConnection()))
            throw new OrderPriceCorrectionException("AUTHORITY_FENCE_UNAVAILABLE", 503);
        var queue = new TechnicalReleaseOutboxV1(new DbContextOptionsBuilder<TechnicalReleaseOutboxV1>()
            .UseNpgsql(db.Database.GetDbConnection(), contextOwnsConnection: false).Options);
        try
        {
            await queue.Database.UseTransactionAsync(native, ct);
            return queue;
        }
        catch
        {
            await queue.DisposeAsync();
            throw;
        }
    }

    internal static async Task Enqueue(CP6Context db, TechnicalReleaseRevisionV1 revision, CancellationToken ct)
    {
        await using var queue = await Attach(db, ct);
        var store = new Cp6OutboxStore<TechnicalReleaseOutboxV1>(queue, queue);
        foreach (var notice in revision.Targets)
        {
            if (db.CurrentTenantId != notice.Scope.TenantId) throw new OrderPriceCorrectionException("RESOURCE_NOT_FOUND", 404);
            var raw = Cp6OriginalJson.Capture(MainOwnerOperationJournalV1.Encode(notice));
            store.Enqueue(Envelope(notice, revision.OperationId, raw.GetBytes()));
        }
        await queue.SaveChangesAsync(ct);
    }

    internal static async Task<byte[]> Original(CP6Context db, Guid operation, WorkOrderTechnicalNoticeV1 n, CancellationToken ct)
    {
        await using var queue = await Attach(db, ct);
        var expected = Envelope(n, operation, MainOwnerOperationJournalV1.Encode(n));
        var row = await queue.Set<Cp6OutboxMessage>().AsNoTracking().SingleOrDefaultAsync(
            m => m.TenantId == db.CurrentTenantId && m.MessageId == expected.MessageId, ct);
        if (row == null || row.TenantId != n.Scope.TenantId || row.TopicName != Topic ||
            row.PartitionKey != expected.PartitionKey || row.AggregateVersion != 1 || row.AggregateId != expected.AggregateId ||
            row.CausationId != expected.CausationId || row.CorrelationId != expected.CorrelationId ||
            !string.Equals(row.PayloadSha256, MainOwnerOperationJournalV1.Digest(row.Payload), StringComparison.OrdinalIgnoreCase) ||
            !Cp6OriginalJson.Capture(row.Payload).Matches(expected.Payload.Span))
            throw new OrderPriceCorrectionException("TECHNICAL_ORIGINAL_UNAVAILABLE", 503);
        return row.Payload;
    }
}
