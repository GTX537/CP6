using CP6.Core.Services.Integration;
using CP6.Entity.DomainModels.Fin;
using CP6.Entity.DomainModels.Mes;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.ManufacturingFinanceScopeV1;

namespace CP6.Core.Services.Fin;

internal static class ManufacturingRateOccurrenceV1
{
    internal sealed record Hours(Guid RateId, DateOnly SegmentFrom, DateOnly? SegmentTo, CostElement Element,
        string OwnerKey, Guid[] SourceIds, DateTime From, DateTime To, decimal Quantity);

    private sealed record Span(DateTime From, DateTime To, Guid[] Sources, decimal? ExplicitHours = null);

    internal static async Task<Hours[]> ReadAsync(WorkOrder order, WorkOrderProcess step, bool wholeProcess,
        OperationsAccessV1 access, ManufacturingRateSegmentV1[] timeline, CancellationToken ct)
    {
        var production = await access.SourceAsync(OperationsOwnerV1.Production, ct);
        await production.RequireProductionWorkOrder(order.WorkOrderNo, ct);
        var rows = await production.ProductionResults().Where(row => row.WorkOrderNo == order.WorkOrderNo
            && row.ProcessCd == step.ProcessCd && (row.TaskCd == step.TaskCd || row.TaskCd == null)
            && (row.ResultType == 2 || row.ResultType == 4 || row.ResultType == 5)).Take(2001).ToArrayAsync(ct);
        if (rows.Length == 0 || step.IsHourOverridden || !wholeProcess && rows.Any(row => row.TaskCd == null))
            throw Error("COST_ACTUAL_INTERVAL_REQUIRED", 422);
        if (rows.Length > 2000)
            throw Error("DEPENDENCY_LIMIT", 422);

        var runs = rows.Where(row => row.ResultType is 4 or 5).ToArray();
        if (runs.Length == 0 || runs.Any(row => string.IsNullOrWhiteSpace(row.OperatorCd) || string.IsNullOrWhiteSpace(row.MachineCd)))
            throw Error("COST_ACTUAL_INTERVAL_REQUIRED", 422);
        var codes = runs.Select(row => row.MachineCd!.TrimEnd()).Distinct(StringComparer.Ordinal).ToArray();
        var machines = await access.SourceAsync(OperationsOwnerV1.Machine, ct);
        var centerCode = step.WgCd.TrimEnd();
        var machineRows = await machines.Machines().Where(row => codes.Contains(row.MachineCd.TrimEnd()) && row.WgCd == centerCode)
            .Select(row => new { row.Id, MachineCd = row.MachineCd.TrimEnd() }).ToArrayAsync(ct);
        if (machineRows.Length != codes.Length || machineRows.Select(row => row.MachineCd).Distinct().Count() != codes.Length)
            throw Error("COST_ACTUAL_MACHINE_UNAVAILABLE", 422);

        var pauses = rows.Where(row => row.ResultType == 2).Select(row => Interval(row, null)).ToArray();
        var byMachine = machineRows.ToDictionary(row => row.MachineCd, row => row.Id.ToString("D"));
        return Charge(runs.GroupBy(row => row.OperatorCd), CostElement.Labor, row => row.LaborHour)
            .Concat(Charge(runs.GroupBy(row => byMachine[row.MachineCd!.TrimEnd()]), CostElement.Overhead, row => row.MachineHour)).ToArray();

        IEnumerable<Hours> Charge(IEnumerable<IGrouping<string, ProductionResult>> cells, CostElement element,
            Func<ProductionResult, decimal?> explicitHours)
        {
            foreach (var cell in cells.OrderBy(group => group.Key, StringComparer.Ordinal))
            {
                foreach (var span in Merge(cell.Select(row => Interval(row, explicitHours(row)))))
                {
                    if (span.ExplicitHours is decimal qty)
                    {
                        var pieces = ManufacturingRateTimelineV1.Split(timeline, span.From, span.To);
                        if (pieces.Length != 1 || qty < 0m)
                            throw Error("COST_ACTUAL_HOUR_ALLOCATION_REQUIRED", 422);
                        yield return Capture(pieces[0], span, qty);
                        continue;
                    }

                    foreach (var active in ExcludePauses(span, pauses))
                        foreach (var piece in ManufacturingRateTimelineV1.Split(timeline, active.From, active.To))
                            yield return Capture(piece, active, piece.Hours);
                }

                Hours Capture(ManufacturingRateTimelineV1.Piece piece, Span span, decimal quantity)
                    => new(piece.Segment.RateId, piece.Segment.From, piece.Segment.ToExclusive, element, cell.Key,
                        span.Sources, piece.From, piece.To, quantity);
            }
        }
    }

    private static Span Interval(ProductionResult row, decimal? explicitHours)
    {
        if (row.ActualStartTime is not DateTime from || row.ActualEndTime is not DateTime to || to <= from)
            throw Error("COST_ACTUAL_INTERVAL_REQUIRED", 422);
        return new(from, to, [row.Id], explicitHours);
    }

    private static IEnumerable<Span> Merge(IEnumerable<Span> input)
    {
        Span? open = null;
        foreach (var span in input.OrderBy(row => row.From).ThenBy(row => row.To))
        {
            if (open == null || span.From >= open.To)
            {
                if (open != null)
                    yield return open;
                open = span;
                continue;
            }
            if (open.ExplicitHours != null || span.ExplicitHours != null)
                throw Error("COST_ACTUAL_HOUR_ALLOCATION_REQUIRED", 422);
            open = open with { To = open.To > span.To ? open.To : span.To, Sources = [.. open.Sources, .. span.Sources] };
        }
        if (open != null)
            yield return open;
    }

    private static IEnumerable<Span> ExcludePauses(Span span, Span[] pauses)
    {
        var relevant = pauses.Where(pause => pause.From < span.To && pause.To > span.From).ToArray();
        var originals = span.Sources.Concat(relevant.SelectMany(pause => pause.Sources)).Distinct().Order().ToArray();
        var from = span.From;
        foreach (var pause in Merge(relevant))
        {
            if (pause.From > from)
                yield return new(from, pause.From, originals);
            from = pause.To;
        }
        if (from < span.To)
            yield return new(from, span.To, originals);
    }
}
