using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Mes;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Mes;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.MaterialValuesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Wp0905_mapping_legacy_delivery_and_original_bytes()
    {
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync());
        var f = await PrepareExecution(h);
        var start = await SendExecution(f, 0, "START");
        var e = start.Event.Evidence;
        var legacy = Bytes(new
        {
            e.Scope, e.Source, e.Permit, e.Qualification, e.Generation, e.IdentityDomain, e.StableOccurrenceId,
            e.PhysicalFrom, e.PhysicalTo, e.ExpectedRevision, e.Action, e.Mode, e.Good, e.Defect, e.Time,
            e.Parts, e.Meters, e.Runs, e.Targets
        });
        Assert.Equal(legacy, Bytes(e));
        Assert.Equal(MaterialValuesV1.Hash(legacy), start.Event.Receipt.Intent.EvidenceDigest);
        var original = await f.Owner.RecordAsync(new(start.Event.Receipt.OperationId, start.Event.Receipt.Intent));
        Assert.Equal(Bytes(start.Event.Receipt), Bytes(original));
        var raw = Bytes(start);
        var request = JsonNode.Parse(raw)!;
        var evidence = request["event"]!["evidence"]!;
        foreach (var field in new[] { "surplus", "scopeMapping" })
        {
            evidence[field] = null;
            var api = new WorkOrderController(null!) { ControllerContext = new() { HttpContext = new DefaultHttpContext() } };
            api.Request.Body = new MemoryStream(Bytes(request));
            Assert.Equal("WO_EXEC_INVALID", await Denied(() => api.AdoptExecution(f.Owner, default), 400));
            evidence.AsObject().Remove(field);
        }
        Assert.Equal(0, await AdoptionCount(h, "inbox"));
        var proof = await ApplyExecution(f, start);
        Assert.Equal(Bytes(proof), Bytes((await f.Owner.WorkOrderFacts.AdoptAsync(raw)).Proof));
        Assert.Equal(start.Fact, proof.Receipt.Fact);
        Assert.Equal(raw, await h.Db.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_mes_wo_exec_v1.inbox
            WHERE tenant_id={h.Tenant} AND operation_id={start.OperationId}
            """).SingleAsync());
        Assert.Equal(1, await AdoptionCount(h, "inbox"));
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0905_mapping_registered_original_and_tampered_delivery()
    {
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync());
        var f = await PrepareExecution(h);
        var command = await f.Next(0, "START");
        var node = JsonNode.Parse(Bytes(f.Source.Current))!;
        node["scopeMapping"] = JsonSerializer.SerializeToNode(new
        {
            registration = new { owner = "MES_SITE", id = Guid.NewGuid(), version = "1", digest = MaterialValuesV1.Digest("模拟登记") },
            scopeId = "registered", scopeVersion = "1", unit = "EA",
            unitRef = new { owner = UomProfileValuesV1.Owner, id = Guid.NewGuid(), version = "1", digest = MaterialValuesV1.Digest("单位") },
            portions = new[] { new MatRange("A", "0", "60"), new MatRange("B", "60", "100") }
        }, MaterialValuesV1.Json);
        f.Source.Current = Decode<ProductionEvidenceV1>(Bytes(node));
        var start = await f.Owner.RecordAsync(command with
        {
            Intent = (await f.Owner.ContextAsync(f.No)).Operations[0].Intent!
        });
        var sent = await f.Owner.WorkOrderDeliveryAsync(f.Root, start.OperationId, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), default);
        var body = JsonNode.Parse(Bytes(sent))!;
        body["event"]!["evidence"]!["scopeMapping"]!["scopeVersion"] = "2";
        Assert.Equal("CONFLICT", (await f.Owner.WorkOrderFacts.AdoptAsync(Bytes(body))).State);
        var changed = System.Text.Encoding.UTF8.GetString(Bytes(sent)).Replace("\"scopeMapping\":{", "\"scopeMapping\": {");
        Assert.NotEqual(Bytes(sent), System.Text.Encoding.UTF8.GetBytes(changed));
        Assert.Equal("CONFLICT", (await f.Owner.WorkOrderFacts.AdoptAsync(System.Text.Encoding.UTF8.GetBytes(changed))).State);
        Assert.Equal(0, await AdoptionCount(h, "inbox"));
        await ApplyExecution(f, sent);
        Assert.Equal(1, await AdoptionCount(h, "inbox"));
    }

    // 现场登记只在隔离测试中提供，实际开工与报工仍经现场持门、提交复核和原生事务。
    private static ProductionScopeMappingV1 SiteMapping() => new(
        new("MES_SITE", Guid.NewGuid(), "1", MaterialValuesV1.Digest("模拟登记")),
        "registered", "1", "EA", new(UomProfileValuesV1.Owner, Guid.NewGuid(), "1", MaterialValuesV1.Digest("单位")),
        [new("A", "0", "60"), new("B", "60", "100")]);

    [CurrentPermissionPostgresFact]
    public async Task Wp0905_mapping_partition_binding_rollback_and_cross_domain()
    {
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync());
        var f = await PrepareExecution(h);
        var m = SiteMapping();
        var a = m.Portions[0];
        var b = m.Portions[1];
        var first = await f.Next(0, "START");
        var raw = f.Source.Current!;
        foreach (var invalid in new[]
        {
            m with { Portions = [a, b with { From = "61" }] },
            m with { Portions = [a, b with { From = "59" }] },
            m with { Portions = [a, b with { To = "101" }] },
            m with { Portions = [b, a] }, m with { Portions = [] },
            m with { Portions = [a, b with { PortionId = a.PortionId }] },
            m with { Portions = [a, b with { PortionId = "" }] },
            m with { Unit = "KG" }, m with { UnitRef = m.UnitRef with { Owner = "MES_SITE" } },
            m with { Registration = m.Registration with { Owner = "MES_WO" } },
            m with { Registration = m.Registration with { Id = Guid.Empty } },
            m with { Registration = m.Registration with { Version = "" } },
            m with { Registration = m.Registration with { Digest = "" } }, m with { ScopeId = " " },
            m with { ScopeVersion = "00" }
        })
        {
            var observation = raw with { ScopeMapping = invalid };
            f.Source.Current = observation;
            var candidate = first with { Intent = first.Intent with { EvidenceDigest = MaterialValuesV1.Digest(observation) } };
            Assert.Equal("EXEC_MAPPING_INVALID", await Denied(() => f.Owner.RecordAsync(candidate), 409));
        }
        Assert.Equal(0, await f.Count());
        f.Source.Current = raw with { ScopeMapping = m };
        first = first with { Intent = (await f.Owner.ContextAsync(f.No)).Operations[0].Intent! };
        f.Source.RevokeAtCommit = true;
        await Denied(() => f.Owner.RecordAsync(first), 404);
        Assert.Equal(0, await f.Count());
        f.Source.RevokeAtCommit = false;
        await f.Owner.RecordAsync(first);
        f.Source.Mapping = m with { ScopeVersion = "2" };
        Assert.Equal("EXEC_BINDING_CHANGED", await Denied(() => f.Next(0, "REPORT", "100"), 409));
        f.Source.Mapping = null;
        Assert.Equal("EXEC_BINDING_CHANGED", await Denied(() => f.Next(0, "REPORT", "100"), 409));
        Assert.Equal(1, await f.Count());
        f.Source.Mapping = m;
        await f.Owner.RecordAsync(await f.Next(0, "REPORT", "100"));
        f.Source.Mapping = m with { Portions = [a, b with { PortionId = "C" }] };
        Assert.Equal("EXEC_BINDING_CHANGED", await Denied(() => f.Next(0, "COMPLETE"), 409));
        Assert.Equal(2, await f.Count());
        f.Source.Mapping = m;
        var end = await f.Owner.RecordAsync(await f.Next(0, "COMPLETE"));
        f.RegisterTransfer(end);
        var second = SiteMapping() with { ScopeId = "second" };
        f.Source.Mapping = second;
        var next = await SendExecution(f, 1, "START");
        Assert.Equal(second.Registration, next.Event.Evidence.ScopeMapping!.Registration);
        Assert.NotEqual(m.Registration, next.Event.Evidence.ScopeMapping.Registration);
    }
}
