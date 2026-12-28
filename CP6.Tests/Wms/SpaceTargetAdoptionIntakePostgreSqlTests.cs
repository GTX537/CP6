using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP1050_publication_rejects_wrong_owner_oversize_unknown_fields_or_deleted_entry_before_receipt()
    {
        await using var h = await Seed();
        var pair = await DirectoryPair(h);
        var w = pair.Cut.WarehouseId;
        await AdoptionPermissions(h);
        var source = new SimulatedSpacePublisher();
        var service = Adoptions(h, source);
        var p = Publication(pair);
        foreach (var bad in new[] { p with { Approval = null! }, p with { Approval = p.Approval with { Owner = "" } },
            p with { Approval = p.Approval with { Owner = "WMS-MASTER-01" } },
            p with { Approval = p.Approval with { Digest = null! } }, p with { Approval = p.Approval with { Version = "" } },
            p with { Site = p.Site with { Id = Guid.NewGuid() } }, p with { Definition = p.Definition with { Digest = "" } },
            p with { Layout = "" }, p with { PublicationVersion = "" }, p with { SchemaVersion = "2" },
            p with { Members = [p.Members[0]] }, p with { Items = [p.Items[0], p.Items[0]] },
            p with { Items = [p.Items[0] with { Action = "REMOVE" }] } })
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                service.ReceiveAsync(w, Delivery(source, bad, pair.Cut.OperationId)));
        var oversize = p with { Items = Enumerable.Repeat(p.Items[0], 2001).ToArray() };
        Assert.Equal(413, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.ReceiveAsync(w, Delivery(source, oversize, pair.Cut.OperationId)))).Status);
        var original = Delivery(source, p, pair.Cut.OperationId);
        var envelope = SpaceAdoptionWireV1.Source(p);
        var removed = envelope with { Publication = p with { Items = [p.Items[0]] } };
        var json = JsonSerializer.Serialize(envelope, JsonSerializerOptions.Web);
        foreach (var raw in new[] { JsonSerializer.Serialize(removed, JsonSerializerOptions.Web),
            "{\"isActive\":true," + json[1..], "{\"contentDigest\":null," + json[1..] })
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(raw);
            var invalid = original with { RawDigest = Digest(bytes), Parts = [new(1, 1, bytes)] };
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.ReceiveAsync(w, invalid));
        }
        Assert.Empty(await service.ListAsync(w));
        await NoDirectoryEffects(h);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1050_chunks_identity_canonical_alias_and_full_delivery_are_indivisible()
    {
        await using var h = await Seed();
        var p = await DirectoryPair(h);
        await AdoptionPermissions(h);
        var w = p.Cut.WarehouseId;
        var source = new SimulatedSpacePublisher();
        var service = Adoptions(h, source);
        var pub = Publication(p);
        var original = Delivery(source, pub, p.Cut.OperationId);
        foreach (var bad in new[] { original with { Parts = [original.Parts[0]] },
            original with { Parts = original.Parts.Reverse().ToArray() },
            original with { RawDigest = new string('0', 64) } })
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.ReceiveAsync(w, bad));
        Assert.Equal(413, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.ReceiveAsync(w,
            original with { Parts = [new(1, 1, new byte[2097153])] }))).Status);
        Assert.Empty(await service.ListAsync(w));
        var first = await service.ReceiveAsync(w, original);
        var aliasCut = await SpaceTargets(h).CheckAsync(w, p.Cut.TargetId, new(Guid.NewGuid(), p.Cut.Definition,
            "ADOPT", pub.Members.Reverse().ToArray()));
        var alias = original with { OperationId = Guid.NewGuid(), Alias = "SIMULATED-ALIAS", PrecheckId = aliasCut.OperationId };
        var second = await service.ReceiveAsync(w, alias);
        Assert.Equal(Encode(first.Plan), Encode(second.Plan));
        Assert.Single(await service.ListAsync(w));
        var different = Delivery(source, pub with { Layout = "ANOTHER" }, aliasCut.OperationId);
        Assert.Equal(409, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.ReceiveAsync(w, different))).Status);
        var command = AdoptionCommand(first);
        var result = await service.CommandAsync(w, command);
        Assert.Equal("APPLIED", result.State);
        var replay = await service.CommandAsync(w, AdoptionCommand(second));
        Assert.Equal(Encode(result.Receipt), Encode(replay.Receipt));
        Assert.Equal(Encode(result.Receipt), Encode((await service.ReceiveAsync(w, alias)).Receipt));
        Assert.Equal(409, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.CommandAsync(w, command with { SemanticDigest = new string('9', 64) }))).Status);
    }
}
