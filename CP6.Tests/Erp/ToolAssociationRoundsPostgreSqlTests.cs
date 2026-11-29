using System.Data.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private sealed class ToolAssociationSqlHook : DbCommandInterceptor
    {
        internal Func<DbCommand, Task>? Before;
        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        { if (Before is { } callback) await callback(command); return result; }
        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        { if (Before is { } callback) await callback(command); return result; }
    }

    private static async Task RaiseToolSerialization(DbCommand sql)
    {
        await using var fail = sql.Connection!.CreateCommand();
        fail.Transaction = sql.Transaction;
        fail.CommandText = "DO $$ BEGIN RAISE EXCEPTION '合成序列化冲突' USING ERRCODE='40001'; END $$";
        await fail.ExecuteNonQueryAsync();
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0506_current_round_keeps_two_roles_and_persists_original_inbox_and_application()
    {
        await using var h = await Seed();
        var (command, etag, _) = await AssociationSetup(h);
        var owner = Associations(h);
        await owner.ProposeAsync(command.Physical.Id, etag, command);
        var first = await owner.ReadAsync(command.ProposalId);
        await AssociationDecide(owner, true, first);
        var one = await owner.ReadAsync(command.ProposalId);
        Assert.Equal(first.RoundId, one.RoundId);
        Assert.Equal(first.Generation, one.Generation);
        Assert.Equal(first.ControlRevision, one.ControlRevision);
        Assert.NotNull(one.Engineering);
        Assert.Null(one.Physical);
        Assert.Equal("UNKNOWN", one.State);
        await AssociationDecide(owner, false, one);
        var both = await owner.ReadAsync(command.ProposalId);
        Assert.Equal("CONFIRMED", both.State);
        Assert.Equal(one.Engineering, both.Engineering);
        Assert.Equal(first.RoundId, both.RoundId);
        Assert.True(await h.Db.Database.SqlQueryRaw<bool>("""
            SELECT to_regclass('cp6_tool_association_v1.rounds') IS NOT NULL
              AND to_regclass('cp6_tool_association_v1.evidence_inbox') IS NOT NULL
              AND to_regclass('cp6_tool_association_v1.applications') IS NOT NULL AS "Value"
            """).SingleAsync(), "完整双 Role 必须有持久轮次、不可变证据 Inbox 和应用原回执。");
        Assert.Equal(1, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_tool_association_v1.rounds
            WHERE tenant_id={h.Tenant} AND proposal_id={command.ProposalId}
            """).SingleAsync());
        Assert.Equal(2, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_tool_association_v1.evidence_inbox
            WHERE tenant_id={h.Tenant} AND proposal_id={command.ProposalId}
            """).SingleAsync());
        Assert.Equal(1, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_tool_association_v1.applications
            WHERE tenant_id={h.Tenant} AND proposal_id={command.ProposalId} AND round_id={both.RoundId}
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0506_serialization_retries_the_whole_proposal_and_exhaustion_is_retryable()
    {
        var hook = new ToolAssociationSqlHook();
        await using var h = await Seed(hook);
        var (command, etag, _) = await AssociationSetup(h);
        var owner = Associations(h);
        var remaining = 2;
        hook.Before = async sql =>
        {
            if (!sql.CommandText.Contains("INSERT INTO cp6_tool_association_v1.proposals") || remaining-- <= 0) return;
            await RaiseToolSerialization(sql);
        };
        var result = await owner.ProposeAsync(command.Physical.Id, etag, command);
        Assert.Equal(-1, remaining);
        Assert.Equal("PROPOSED", result.Outcome);
        Assert.Equal(result, (await owner.OperationAsync(command.OperationId, false)).Result);
        remaining = 20;
        var other = command with { OperationId = Guid.NewGuid(), ProposalId = Guid.NewGuid() };
        var exhausted = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.ProposeAsync(other.Physical.Id, etag, other));
        hook.Before = null;
        Assert.Equal("TOOL_ASSOCIATION_RETRY_REQUIRED", exhausted.Message);
        Assert.Equal(503, exhausted.Status);
        Assert.Equal(17, remaining);
        Assert.Equal("UNKNOWN", (await owner.OperationAsync(other.OperationId, false)).State);
        Assert.Single(await owner.ListAsync(command.Physical.Id));
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0506_both_arrival_orders_duplicate_deliveries_keep_slots_and_restore_one_application()
    {
        foreach (var engineeringFirst in new[] { true, false })
        {
            await using var h = await Seed(); var (command, etag, _) = await AssociationSetup(h); var owner = Associations(h);
            await owner.ProposeAsync(command.Physical.Id, etag, command);
            var initial = await owner.ReadAsync(command.ProposalId);
            var first = await AssociationDecide(owner, engineeringFirst, initial);
            Assert.NotNull(first.EvidenceReceipt); Assert.Null(first.Application);
            var one = await owner.ReadAsync(command.ProposalId);
            var reference = engineeringFirst ? one.Engineering! : one.Physical!;
            var delivery = new ToolAssociationRedeliveryV1(Guid.NewGuid(), Guid.NewGuid(), reference);
            var duplicate = await owner.RedeliverAsync(command.ProposalId, delivery);
            Assert.Equal("DUPLICATE", duplicate.Outcome); Assert.False(duplicate.Applied);
            var same = await owner.ReadAsync(command.ProposalId);
            Assert.Equal(one.Revision, same.Revision); Assert.Equal(one.Generation, same.Generation);
            Assert.Equal(one.Engineering, same.Engineering); Assert.Equal(one.Physical, same.Physical);
            var second = await AssociationDecide(owner, !engineeringFirst, same);
            Assert.Equal("CONFIRMED", second.Outcome); Assert.True(second.Application!.RoundApplied);
            var applied = await owner.ReadAsync(command.ProposalId);
            Assert.Equal(second.Application, applied.Application);
            Assert.Equal(initial.RoundId, applied.RoundId); Assert.Equal(initial.Generation, applied.Generation);
            Assert.Equal(duplicate, await owner.RedeliverAsync(command.ProposalId, delivery));
            var repeated = await owner.RedeliverAsync(command.ProposalId, delivery with { OperationId = Guid.NewGuid() });
            Assert.Equal(second.Application, repeated.Application); Assert.False(repeated.Applied);
            Assert.Equal(applied.Revision, (await owner.ReadAsync(command.ProposalId)).Revision);
            var history = await owner.EvidenceAsync(command.ProposalId);
            Assert.Equal(3, history.Items.Length); Assert.Equal(second.Application, history.Application);
            Assert.Equal(2, history.Items.Select(x => x.NativeReceipt.Id).Distinct().Count());
            Assert.Equal(1, await h.Db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_tool_association_v1.applications WHERE tenant_id={h.Tenant}
                """).SingleAsync());
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0506_late_role_after_refresh_source_or_authority_change_is_history_and_cannot_revive()
    {
        foreach (var engineeringFirst in new[] { true, false })
        foreach (var change in new[] { "ROUND", "SOURCE", "AUTHORITY" })
        {
            await using var h = await Seed(); var (command, etag, _) = await AssociationSetup(h); var owner = Associations(h);
            await owner.ProposeAsync(command.Physical.Id, etag, command);
            await AssociationDecide(owner, engineeringFirst, await owner.ReadAsync(command.ProposalId));
            await AssociationDecide(owner, !engineeringFirst, await owner.ReadAsync(command.ProposalId));
            var confirmed = await owner.ReadAsync(command.ProposalId);
            var original = engineeringFirst ? confirmed.Engineering! : confirmed.Physical!;
            var otherResource = engineeringFirst ? "wms-plate-mold" : "plm-tool-specification";
            var otherAction = engineeringFirst ? "engineering-link" : "instance-associate";
            if (change == "ROUND") await AssociationDecide(owner, !engineeringFirst, confirmed, "REFRESH");
            if (change == "SOURCE")
                await h.Db.PlateMoldStocks.Where(row => row.Id == command.Physical.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.UsedShots, 501));
            if (change == "AUTHORITY")
            {
                var menu = await h.Db.Sys_Menus.Where(row => row.MenuKey == otherResource).Select(row => row.MenuId).SingleAsync();
                await h.Db.Sys_RoleActions.Where(row => row.MenuId == menu && row.ActionCode == otherAction).ExecuteDeleteAsync();
            }
            var delivery = new ToolAssociationRedeliveryV1(Guid.NewGuid(), Guid.NewGuid(), original);
            var late = await owner.RedeliverAsync(command.ProposalId, delivery);
            Assert.False(late.Applied); Assert.Equal("STALE_OBSERVATION", late.Outcome);
            var after = await owner.ReadAsync(command.ProposalId);
            Assert.Equal("2", after.Generation); Assert.Equal("UNKNOWN", after.State);
            Assert.Null(after.Engineering); Assert.Null(after.Physical); Assert.True(after.EverConfirmed);
            var again = await owner.RedeliverAsync(command.ProposalId, delivery with { OperationId = Guid.NewGuid() });
            Assert.False(again.Applied); Assert.Equal("2", (await owner.ReadAsync(command.ProposalId)).Generation);
            if (change == "AUTHORITY") await EngineeringAction(h, otherResource, otherAction);
            Assert.Equal("UNKNOWN", (await owner.ReadAsync(command.ProposalId)).State);
            Assert.Equal(confirmed.Application, late.Application);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0506_same_delivery_different_originals_and_same_round_different_application_are_quarantined()
    {
        foreach (var sameRound in new[] { true, false })
        {
            await using var h = await Seed(); var (command, etag, _) = await AssociationSetup(h); var owner = Associations(h);
            await owner.ProposeAsync(command.Physical.Id, etag, command);
            await AssociationDecide(owner, true, await owner.ReadAsync(command.ProposalId));
            await AssociationDecide(owner, false, await owner.ReadAsync(command.ProposalId));
            var confirmed = await owner.ReadAsync(command.ProposalId);
            ToolAssociationResultV1 conflict;
            if (sameRound) conflict = await AssociationDecide(owner, true, confirmed);
            else
            {
                await AssociationDecide(owner, false, confirmed, "REFRESH");
                var newer = await AssociationDecide(owner, true, await owner.ReadAsync(command.ProposalId));
                conflict = await owner.RedeliverAsync(command.ProposalId, new(Guid.NewGuid(), newer.OperationId, confirmed.Engineering!));
            }
            Assert.False(conflict.Applied); Assert.Equal("EVIDENCE_CONFLICT", conflict.Outcome);
            Assert.Equal("CONFLICT", conflict.EvidenceReceipt!.Outcome);
            var view = await owner.ReadAsync(command.ProposalId);
            Assert.Equal("CONFLICT", view.CurrentKnowledge); Assert.Equal("UNKNOWN", view.State);
            Assert.Null(view.Engineering); Assert.Null(view.Physical); Assert.True(view.EverConfirmed);
            var ignored = await AssociationDecide(owner, false, view);
            Assert.False(ignored.Applied); Assert.Equal("EVIDENCE_CONFLICT", ignored.Outcome);
            var history = await owner.EvidenceAsync(command.ProposalId);
            Assert.Contains(history.Items, x => x.Outcome == "CONFLICT");
            Assert.Equal(1, await h.Db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_tool_association_v1.applications WHERE tenant_id={h.Tenant}
                """).SingleAsync());
            Assert.Equal(confirmed.Application, (await owner.ReadAsync(command.ProposalId, confirmed.Revision)).Application);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0506_decision_redelivery_and_close_retry_without_partial_inbox_or_application()
    {
        var hook = new ToolAssociationSqlHook(); await using var h = await Seed(hook);
        var (command, etag, _) = await AssociationSetup(h); var owner = Associations(h);
        await owner.ProposeAsync(command.Physical.Id, etag, command);
        await AssociationDecide(owner, true, await owner.ReadAsync(command.ProposalId));
        foreach (var kind in new[] { "DECIDE", "REDELIVER", "CLOSE" })
        {
            var view = await owner.ReadAsync(command.ProposalId); var operation = Guid.NewGuid(); var remaining = 2;
            var point = kind == "DECIDE" ? "INSERT INTO cp6_tool_association_v1.applications"
                : kind == "REDELIVER" ? "INSERT INTO cp6_tool_association_v1.evidence_inbox" : "INSERT INTO cp6_main_owner_v1.operations";
            hook.Before = async sql => { if (sql.CommandText.Contains(point) && remaining-- > 0) await RaiseToolSerialization(sql); };
            if (kind == "DECIDE")
            {
                var result = await new ToolAssociationPhysicalOwnerV1(owner).DecideAsync(ToolAssociationOwnerV1.Etag(view), AssociationDecision(view) with { OperationId = operation });
                Assert.True(result.Application!.RoundApplied);
            }
            else if (kind == "REDELIVER") await owner.RedeliverAsync(command.ProposalId, new(operation, Guid.NewGuid(), view.Engineering!));
            else Assert.Equal("CLOSED", (await owner.OperationAsync(operation, true)).State);
            hook.Before = null; Assert.Equal(-1, remaining);
            Assert.Equal("CONFIRMED", (await owner.ReadAsync(command.ProposalId)).State);
        }
        Assert.Equal(3, (await owner.EvidenceAsync(command.ProposalId)).Items.Length);
        Assert.Equal(1, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_tool_association_v1.applications WHERE tenant_id={h.Tenant}
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0506_same_delivery_returns_original_receipt_and_explicit_withdrawal_ends_a_quarantined_round()
    {
        await using var h = await Seed(); var (command, etag, _) = await AssociationSetup(h); var owner = Associations(h);
        await owner.ProposeAsync(command.Physical.Id, etag, command);
        var first = await AssociationDecide(owner, true, await owner.ReadAsync(command.ProposalId));
        var repeat = await owner.RedeliverAsync(command.ProposalId, new(Guid.NewGuid(), first.OperationId, first.EvidenceReceipt!.NativeReceipt));
        Assert.Equal(first.EvidenceReceipt, repeat.EvidenceReceipt);
        Assert.Single((await owner.EvidenceAsync(command.ProposalId)).Items);
        await AssociationDecide(owner, false, await owner.ReadAsync(command.ProposalId));
        var original = await owner.ReadAsync(command.ProposalId);
        await AssociationDecide(owner, true, original);
        var conflict = await owner.ReadAsync(command.ProposalId);
        Assert.Equal("CONFLICT", conflict.CurrentKnowledge);
        await AssociationDecide(owner, false, conflict, "WITHDRAW");
        var terminal = await owner.ReadAsync(command.ProposalId);
        Assert.Equal("REVOKED", terminal.State); Assert.Equal("KNOWN", terminal.CurrentKnowledge); Assert.True(terminal.EverConfirmed);
        var late = await owner.RedeliverAsync(command.ProposalId, new(Guid.NewGuid(), Guid.NewGuid(), first.EvidenceReceipt.NativeReceipt));
        Assert.Equal("STALE_OBSERVATION", late.Outcome); Assert.Equal("REVOKED", (await owner.ReadAsync(command.ProposalId)).State);
        Assert.Equal(original.Application, (await owner.ReadAsync(command.ProposalId, original.Revision)).Application);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0506_redelivery_key_collision_with_a_later_role_command_quarantines_before_application()
    {
        foreach (var engineeringFirst in new[] { true, false })
        {
            await using var h = await Seed(); var (command, etag, _) = await AssociationSetup(h); var owner = Associations(h);
            await owner.ProposeAsync(command.Physical.Id, etag, command);
            var first = await AssociationDecide(owner, engineeringFirst, await owner.ReadAsync(command.ProposalId));
            var reserved = Guid.NewGuid();
            await owner.RedeliverAsync(command.ProposalId, new(Guid.NewGuid(), reserved, first.EvidenceReceipt!.NativeReceipt));
            var before = await owner.ReadAsync(command.ProposalId);
            var colliding = AssociationDecision(before) with { OperationId = reserved };
            var result = engineeringFirst
                ? await new ToolAssociationEngineeringOwnerV1(owner).DecideAsync(ToolAssociationOwnerV1.Etag(before), colliding)
                : await new ToolAssociationPhysicalOwnerV1(owner).DecideAsync(ToolAssociationOwnerV1.Etag(before), colliding);
            Assert.False(result.Applied); Assert.Equal("EVIDENCE_CONFLICT", result.Outcome);
            var after = await owner.ReadAsync(command.ProposalId);
            Assert.Equal("CONFLICT", after.CurrentKnowledge); Assert.Null(after.Engineering); Assert.Null(after.Physical);
            Assert.Equal("2", after.Generation); Assert.False(after.EverConfirmed);
            Assert.False((await AssociationDecide(owner, !engineeringFirst, after)).Applied);
            Assert.Null((await owner.EvidenceAsync(command.ProposalId)).Application);
            Assert.Contains((await owner.EvidenceAsync(command.ProposalId)).Items, row => row.Outcome == "CONFLICT");
        }
    }
}
