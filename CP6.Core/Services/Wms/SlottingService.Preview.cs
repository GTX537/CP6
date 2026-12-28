using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using Npgsql;

namespace CP6.Core.Services.Wms;

public partial class SlottingService
{
    // 只在 Owner 内预览不可变输入。旧分析、批准及取消入口继续拒绝未采用的写入。
    internal async Task<SlottingPreviewV1> PreviewSlottingAsync(SlottingInputV1 input,
        SlottingSelectionV1? selection = null, SlottingDraftV1? previous = null, CancellationToken ct = default) =>
        await PreviewCoreAsync(input, selection, previous, null, ct);

    private async Task<SlottingPreviewV1> PreviewCoreAsync(SlottingInputV1 input, SlottingSelectionV1? selection,
        SlottingDraftV1? previous, KindRequest? kinds, CancellationToken ct)
    {
        Task<SlottingPreviewV1> Attempt() => Owner.ExecuteAsync(OperationsOwnerV1.Slotting, "analyze", false,
            async (access, token) =>
            {
                var scope = input.Scope;
                var reader = await access.SourceAsync(OperationsOwnerV1.Slotting, token);
                if (scope.TenantId != _db.CurrentTenantId || scope.TenantId == Guid.Empty || scope.EnvironmentId == Guid.Empty
                    || access.Authorities.Any(a => a.Scope != 5)
                    || !(await reader.SlottingSnapshotWarehouses(token)).Contains(scope.WarehouseCd)
                    || input.Cut is { } cut && cut.Scope != scope || previous != null && previous.Scope != scope
                    || selection is { Moves.IsDefault: false } && selection.Moves.Any(m =>
                        m.Stock.Source.Scope != scope || m.Target.Scope != scope))
                    throw Error("OBJECT_NOT_FOUND", 404);

                if (input.AnalysisId == Guid.Empty || input.PlanId == Guid.Empty || input.AnalysisId == input.PlanId
                    || input.From >= input.To || previous != null && selection == null)
                    throw Error("SLOT_PREVIEW_INVALID", 400);

                var analysis = SlottingAbcV1.Classify(input);
                if (kinds != null)
                    return await ResolveKinds(access, analysis, scope, selection ?? throw Error("SLOT_SELECTION_INVALID", 400),
                        previous, kinds, token);
                // 已经绑定正式原件的草稿必须重新走 MASTER，不能降级为隔离输入。
                if (selection is { Moves.IsDefault: false } && selection.Moves.Any(Formal)
                    || previous is { Moves.IsDefault: false } && previous.Moves.Any(m => Formal(m.Selection)))
                    return new SlottingPreviewV1(analysis, null, "UNKNOWN");
                if (analysis.State != "COMPLETE") return new SlottingPreviewV1(analysis, null, analysis.State);
                return selection == null ? new SlottingPreviewV1(analysis, null, null)
                    : SlottingProposalV1.Freeze(analysis, selection, previous);
            }, ct, readOnlyAuthorityFence: true);

        // 只在服务器明确放弃事务时重进整个读取和授权过程，传输异常不自动重放。
        for (var attempt = 0; ; attempt++)
        {
            try { return await Attempt(); }
            catch (OrderPriceCorrectionException error) when (error.Message == "ACTION_FORBIDDEN"
                || kinds != null && error.Status is 403 or 404)
            {
                throw Error("OBJECT_NOT_FOUND", 404);
            }
            catch (OrderPriceCorrectionException error) when (attempt == 0 && error.GetBaseException() is PostgresException
                { SqlState: PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected })
            {
                ct.ThrowIfCancellationRequested();
            }
        }
    }
}
