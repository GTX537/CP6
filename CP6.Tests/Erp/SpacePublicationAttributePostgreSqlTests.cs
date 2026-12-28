using System.Net;
using System.Text.Json;
using CP6.Core.Services.Space;
using CP6.Space.Domain;
using CP6.Space.Infrastructure;
using CP6.Tests.Platform;
using CP6.WebApi.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static SpaceDesignAttribute AddTemperature(SpaceContext db, Guid tenant, Guid version, Guid id)
    {
        var source = SpaceModelSource.CreateInlineSource(tenant, version, SpaceSourceType.Editor,
            "隔离属性来源", SpaceDesignSampleHash);
        var attribute = SpaceDesignAttribute.Create(tenant, Guid.NewGuid(), version,
            SpaceDesignAttributeObjectTypes.Location, id, SpaceDesignAttributeNamespaces.Custom,
            "Temperature", "4", "C", source, "Attributes/1");
        db.AddRange(source, attribute);
        return attribute;
    }

    [CurrentPermissionPostgresFact]
    public async Task SpacePubManifest_ReviewVB_AttributeOnlyChange_MustNotInheritSourceRevision()
    {
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync());
        var connection = h.Db.Database.GetConnectionString()!;
        var execution = new SpaceDesignExecution(h.Tenant, h.User);
        await using var db = SpaceDesignContext(connection, execution);
        var (old, draft, target, origin, recorded, _) = await SeedManifestClone(h, db, maximum: false);
        var site = origin.SiteId;
        var id = origin.SourceLocationId;
        await using var host = await AuthenticationApiProcess.Start(connection, SpaceDesignSettings(h.Tenant, site));
        var actor = await Login(host, h);
        var version = await db.Versions.SingleAsync(x => x.Id == draft.Id);
        async Task<JsonElement> View(bool floors = false)
        {
            var before = await ManifestWriteSet(h);
            using var result = await host.Send(OperationsRequest(actor, HttpMethod.Post,
                PublicationPath + (floors ? "previews?objectType=Floor" : "previews"),
                new SpacePublicationInput(site, draft.ModelId, draft.Id, version.ContentRevision,
                    old.Id.ToString("D"), target, "FULL_SNAPSHOT")));
            Assert.True(result.StatusCode == HttpStatusCode.OK, await OperationsFailure(result));
            Assert.Equal(before, await ManifestWriteSet(h));
            return JsonSerializer.Deserialize<JsonElement>(await result.Content.ReadAsByteArrayAsync());
        }
        JsonElement Row(JsonElement page) => page.GetProperty("items").EnumerateArray()
            .Single(x => x.GetProperty("logicalId").GetGuid() == id);
        void Bound(JsonElement page, string revision)
        {
            Assert.Equal(1, page.GetProperty("boundLocations").GetInt32());
            Assert.Equal("CURRENT", Row(page).GetProperty("sourceState").GetString());
            Assert.Equal(revision, Row(page).GetProperty("sourceLocationVersion").GetString());
        }
        void Missing(JsonElement page)
        {
            Assert.Equal(0, page.GetProperty("boundLocations").GetInt32());
            Assert.Contains(page.GetProperty("issues").EnumerateArray(), x =>
                x.GetProperty("code").GetString() == "SOURCE_BINDING_MISSING" &&
                x.GetProperty("logicalId").GetGuid() == id);
        }
        async Task<JsonElement> SaveUnsigned()
        {
            version.TouchContent();
            await db.SaveChangesAsync();
            return await View();
        }

        // 原复核红态。物化父版及历史观察均无属性，克隆原样继承，新增一项即失去绑定。
        var initial = await View();
        Bound(initial, "7");
        var temperature = AddTemperature(db, h.Tenant, draft.Id, id);
        var changed = await SaveUnsigned();
        Assert.NotEqual(initial.GetProperty("contentHash").GetString(), changed.GetProperty("contentHash").GetString());
        Assert.NotEqual(Row(initial).GetProperty("afterHash").GetString(), Row(changed).GetProperty("afterHash").GetString());
        Missing(changed);
        Assert.Equal("STALE", Row(changed).GetProperty("sourceState").GetString());
        var filtered = await View(floors: true);
        Assert.All(filtered.GetProperty("items").EnumerateArray(), x => Assert.Equal("Floor", x.GetProperty("objectType").GetString()));
        Missing(filtered);
        Assert.Equal(recorded, await Identities(h).RevisionAsync(site, id, "7"));

        // 回到已证明的前像。由真实设计写者在同一事务中预演、落批次、签发属性后继，禁止测试代写观察。
        temperature.Remove();
        Bound(await SaveUnsigned(), "7");
        var source = await db.Sources.SingleAsync(x => x.Id == temperature.SourceId);
        await using var services = ValidationMainServices(connection);
        var writer = new SpaceDesignWriteAuthority(new OperationsHttp(), services.GetRequiredService<IServiceScopeFactory>(), execution);
        async Task Sign(Action edit)
        {
            await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
            await writer.HoldReferencesAsync(db, false, default);
            var content = version.ContentRevision;
            var batch = Guid.NewGuid();
            edit();
            version.TouchContent();
            db.Add(SpaceElementCommandBatch.Create(h.Tenant, batch, draft.Id, origin.FloorId, Guid.NewGuid(),
                null, 0, content, null, null, SpaceDesignSampleHash, h.User, DateTime.UtcNow));
            await writer.CheckDesignAsync(db, site, draft.Id, origin.FloorId, content, batch, [id], default);
            await writer.SaveDesignAsync(db, site, draft.Id, origin.FloorId, content, batch, [id], default);
            await tx.CommitAsync();
        }
        await Sign(() =>
        {
            temperature.Restore("4", "C", source, "Attributes/2");
            db.Add(SpaceDesignAttribute.Create(h.Tenant, Guid.NewGuid(), draft.Id,
                SpaceDesignAttributeObjectTypes.Location, id, SpaceDesignAttributeNamespaces.Batch,
                "Temperature", "7", null, source, "Attributes/3"));
        });
        Bound(await View(), "8");
        var successor = await Identities(h).RevisionAsync(site, id, "8");
        Assert.Equal(recorded.ItemDigest, successor.PreviousDigest);
        Assert.Equal("7", successor.PreviousRevision);
        Assert.StartsWith("SPACE/design/", successor.NativeLocator);
        temperature.UpdateValue("5", "C", source, "Attributes/4");
        Missing(await SaveUnsigned());
        temperature.UpdateValue("4", "F", source, "Attributes/5");
        Missing(await SaveUnsigned());
        temperature.Remove();
        Missing(await SaveUnsigned());
        temperature.Restore("4", "C", source, "Attributes/6");
        Bound(await SaveUnsigned(), "8");
        await Sign(() => temperature.UpdateValue("5", "C", source, "Attributes/7"));
        Bound(await View(), "9");
        await Sign(temperature.Remove);
        Bound(await View(), "10");
        Assert.Equal(successor, await Identities(h).RevisionAsync(site, id, "8"));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpacePubFreeze_attribute_gap_on_ready_clone_rejects_before_approval_without_writes()
    {
        await using var f = await PrepareSeal(approved: false, attributeGap: true);
        Assert.Null(f.Reservation.ApprovalBinding);
        await f.Reject(422, "SOURCE_MANIFEST_INCOMPLETE");
        Assert.Equal(0, f.Source.Reads);
        await AssertNoSeal(f);
    }
}
