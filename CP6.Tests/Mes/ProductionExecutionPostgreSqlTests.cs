using System.Data.Common;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Mes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using static CP6.Core.Services.Mes.MaterialValuesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Wp0807_two_operations_keep_two_hundreds_but_release_only_the_generating_hundred()
    {
        var lost = new WorkOrderIntakeLostCommit();
        var retry = new ExecAbort();
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync(), [lost, retry]);
        var f = await PrepareExecution(h);
        var service = f.Owner;
        var controller = new ProductionResultController(null!);
        var before = await h.Db.Stocks.CountAsync();
        var start = await f.Next(0, "START");
        var started = await service.RecordAsync(start);
        Assert.Equal("RUNNING", started.State);
        Assert.Equal("EXEC_PREDECESSOR_REQUIRED", await Denied(() => f.Next(1, "START"), 409));
        var first = await f.Next(0, "REPORT", "40");
        retry.Armed = true;
        var forty = await service.RecordAsync(first);
        Assert.Equal(2, retry.Attempts);
        Assert.Equal("40", forty.Good);
        Assert.Equal("40", forty.AddedGood);
        Assert.Equal("40", Assert.Single(forty.Materials).Quantity);
        Assert.Equal(Assert.Single(first.Intent.Targets).Binding, forty.Materials[0].Binding);
        Assert.Empty(forty.Outputs);
        Assert.Equal(first.OperationId, (await service.RecordAsync(first)).OperationId);
        Assert.Equal("ORIGINAL_OPERATION_INPUT_CONFLICT", await Denied(() =>
            service.RecordAsync(first with { Intent = first.Intent with { Good = "41" } }), 409));
        var duplicate = await f.Next(0, "REPORT", "40", mode: "INCREMENT");
        Assert.Equal("PHYSICAL_OVERLAP", await Denied(() => service.RecordAsync(duplicate), 409));
        var full = await f.Next(0, "REPORT", "100");
        lost.Armed = true;
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN", await Denied(() => service.RecordAsync(full), 503));
        var hundred = await service.OriginalAsync(f.Root, full.OperationId);
        Assert.Equal("60", hundred.AddedGood);
        Assert.Equal("100", hundred.Good);
        var successor = Assert.Single(hundred.Materials);
        Assert.Equal(forty.Materials[0].Basis.Id, successor.Basis.Id);
        Assert.Equal(forty.Materials[0].Basis, successor.Previous);
        Assert.Equal("100", successor.Quantity);
        IProductionBasisProviderV1 provider = service;
        var firstBasis = forty.Materials[0];
        Assert.Equal("EXEC_BASIS_CHANGED", await Denied(() => provider.MaterialAsync(f.Root, first.OperationId,
            firstBasis.ObligationId, firstBasis.Basis, "NEW_CONSUMPTION"), 409));
        Assert.Equal(successor, await provider.MaterialAsync(f.Root, first.OperationId, firstBasis.ObligationId,
            firstBasis.Basis, "PENDING_BASIS_SUCCESSION"));
        var one = await service.RecordAsync(await f.Next(0, "COMPLETE"));
        Assert.Empty(one.Outputs);
        Assert.Equal("ENDED", one.State);
        await service.RecordAsync(await f.Next(1, "START"));
        var second = await f.Next(1, "REPORT", "100");
        var record = await service.RecordAsync(second);
        Assert.Empty(record.Materials);
        Assert.Empty(record.Outputs);
        var complete = await f.Next(1, "COMPLETE");
        var view = await service.ContextAsync(f.No);
        Assert.Equal("100", complete.Intent.PriorGood);
        var action = await controller.Execute(JsonSerializer.SerializeToElement(complete, MaterialValuesV1.Json), service, default);
        var end = Assert.IsType<ProductionExecutionReceiptV1>(Assert.IsType<OkObjectResult>(action).Value);
        Assert.Equal("100", Assert.Single(end.Outputs).Quantity);
        Assert.Equal(complete.Intent.Output, end.Outputs[0].OutputId.ToString("D"));
        Assert.Equal(f.Operations[1], end.Outputs[0].OccurrenceId);
        Assert.Equal(end.Outputs[0], await provider.OutputAsync(f.Root, complete.OperationId,
            end.Outputs[0].OutputId, end.Outputs[0].Basis));
        await Denied(() => provider.OutputAsync(f.Root, complete.OperationId,
            end.Outputs[0].OutputId, end.Outputs[0].Basis with { Owner = "MES_EXEC" }), 404);
        var context = await service.ContextAsync(f.No);
        Assert.All(context.Operations, op => Assert.Equal("100", op.Good));
        Assert.Equal(before, await h.Db.Stocks.CountAsync());
        Assert.Empty(await h.Db.ProductionResults.Where(r => r.WorkOrderNo == f.No).ToListAsync());
        Assert.Equal(7, await f.Count());
        Assert.Equal(100m, await h.Db.Database.SqlQuery<decimal>($"""
            SELECT sum(unit_start) AS "Value" FROM cp6_mes_exec_v1.events WHERE tenant_id={h.Tenant} AND root_id={f.Root}
            """).SingleAsync());
        Assert.Equal(end.OperationId, (await service.OriginalAsync(f.Root, complete.OperationId)).OperationId);
        await f.Export(view, complete, end, context);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0807_exact_scope_generation_resources_classification_and_meter_reject_no_partial_effect()
    {
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync());
        var f = await PrepareExecution(h);
        var owner = f.Owner;
        var start = await f.Next(0, "START");
        var actual = f.Source.Current!;
        f.Source.Current = actual with { Scope = actual.Scope with { Delivery = "2027-01-01" } };
        await Denied(() => owner.RecordAsync(start), 409);
        f.Source.Current = actual with { Scope = actual.Scope with { ProcessId = Guid.NewGuid() } };
        await Denied(() => owner.RecordAsync(start), 409);
        f.Source.Current = actual with { Source = actual.Source with { Owner = "MES_WO" } };
        await Denied(() => owner.RecordAsync(start), 409);
        f.Source.Current = actual;
        await Denied(() => owner.RecordAsync(start with { Intent = start.Intent with { OccurrenceId = Guid.NewGuid() } }), 404);
        await owner.RecordAsync(start);
        var report = await f.Next(0, "REPORT", "40");
        var good = f.Source.Current!;
        async Task Reject(ProductionEvidenceV1 input, string error)
        {
            f.Source.Current = input;
            var changed = report with { Intent = ProductionExecutionDecisionV1.Intent(input.Scope, input) };
            Assert.Equal(error, await Denied(() => owner.RecordAsync(changed), 409));
        }
        await Reject(good with { Generation = Guid.NewGuid() }, "EXEC_BINDING_CHANGED");
        await Reject(good with { Meters = [good.Meters[0], good.Meters[1] with { Value = "3" }] }, "MEASUREMENT_BUDGET_EXCEEDED");
        await Reject(good with { Meters = [good.Meters[0], good.Meters[0]] }, "EXEC_METER_UNPROVEN");
        await Reject(good with { Parts = [new("0","39","GOOD")] }, "EXEC_MANIFEST_MISMATCH");
        await Reject(good with { Parts = [new("80","120","GOOD")] }, "MEASUREMENT_BUDGET_EXCEEDED");
        await Reject(good with { Runs = [] }, "EXEC_RESOURCE_UNPROVEN");
        await Reject(good with { Targets = [] }, "EXEC_MATERIAL_UNPROVEN");
        f.Source.Current = good;
        f.Source.RevokeAtCommit = true;
        await Denied(() => owner.RecordAsync(report), 404);
        Assert.Equal(1, await f.Count());
        f.Source.RevokeAtCommit = false;
        await owner.RecordAsync(report);
        var less = await f.Next(0, "REPORT", "30");
        Assert.Equal("REPORT_DECREASE_REQUIRES_CORRECTION", await Denied(() => owner.RecordAsync(less), 409));
        var change = await f.Next(0, "REPORT", "0", "40");
        Assert.Equal("REPORT_CLASS_CHANGED", await Denied(() => owner.RecordAsync(change), 409));
        var changed = await f.Next(0, "REPORT", "100");
        f.Source.Current = f.Source.Current! with { IdentityDomain = Guid.NewGuid() };
        await Denied(() => owner.RecordAsync(changed), 409);
        Assert.Equal(2, await f.Count());
    }

    private sealed class ExecAbort : DbCommandInterceptor
    {
        internal bool Armed;
        internal int Attempts;
        internal int Locks;
        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
        {
            if (command.CommandText.Contains("execution-admission", StringComparison.Ordinal)) Locks++;
            if (!Armed || !command.CommandText.Contains("INSERT INTO cp6_mes_exec_v1.events") || ++Attempts != 1) return result;
            await using var abort = command.Connection!.CreateCommand();
            abort.Transaction = command.Transaction;
            abort.CommandText = "DO $$ BEGIN RAISE SQLSTATE '40001' USING MESSAGE = '模拟整笔中止'; END $$";
            await abort.ExecuteNonQueryAsync(ct);
            return result;
        }
    }
}
