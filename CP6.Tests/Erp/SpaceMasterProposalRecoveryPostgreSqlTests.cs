using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CP6.Space.Contracts;
using CP6.Space.Domain;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private sealed record RecoveryDesign(CP6.Space.Infrastructure.SpaceContext Space, SpaceModelVersion Version, SpaceFloorRevision Floor,
        SpaceEditLease Lease, CatalogGeometry Geometry, Guid Site, string Path);

    private static async Task<RecoveryDesign> SeedRecoveryDesign(Harness h)
    {
        var connection = h.Db.Database.GetConnectionString()!;
        var site = Guid.NewGuid();
        var space = SpaceDesignContext(connection, new(h.Tenant, h.User));
        await space.Database.MigrateAsync();
        var (version, floor, lease) = await SeedSpaceDesignDraft(space, new(h.Tenant, h.User), site);
        var geometry = await SeedCatalogGeometry(h, space, version, floor, site, "codes");
        return new(space, version, floor, lease, geometry, site,
            $"{SpaceDesignPath}/versions/{version.Id:D}/floors/{floor.LogicalId:D}");
    }

    private static async Task<object> RecoveryReply(HttpResponseMessage r) =>
        new { Status = (int)r.StatusCode, Body = await r.Content.ReadAsStringAsync() };

    private static SpaceMasterCommand RecoveryMove(RecoveryDesign d, int x) => new(new(1, Guid.NewGuid(), d.Lease.ClientInstanceId,
        d.Lease.LeaseId, d.Floor.Revision, [new(Guid.NewGuid(), "MoveObject", d.Geometry.Rack, null, new(x, 1200, 0))],
        d.Version.ContentRevision), null);

    [CurrentPermissionPostgresFact]
    public async Task SpaceMasterProposal_current_admission_is_private_read_only_and_bound_to_the_original()
    {
        await using var h = await Seed();
        var menu = await GrantSpaceDesignActions(h, "model:edit", "model:read");
        var d = await SeedRecoveryDesign(h);
        await using var space = d.Space;
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, SpaceDesignSettings(h.Tenant, d.Site));
        var actor = await Login(host, h);
        var root = d.Path + "/command-batches/";
        var move = RecoveryMove(d, 1500);
        var id = move.Elements!.CommandBatchId;
        var path = root + id.ToString("D").ToUpperInvariant() + "/registration";
        Task<HttpResponseMessage> Post(string url, object request) =>
            host.Send(OperationsRequest(actor, HttpMethod.Post, url, request));
        using var preview = await Post(d.Path + "/master-commands:preview", move);
        Assert.True(preview.IsSuccessStatusCode, await OperationsFailure(preview));
        var command = move with { ProposalHash = (await preview.Content.ReadFromJsonAsync<SpaceMasterProposal>())!.ProposalHash };
        async Task Check(SpaceMasterCommand input, string registration, string assessment, string? reason = null)
        {
            using var response = await Post(path, new { master = input });
            Assert.True(response.IsSuccessStatusCode, await OperationsFailure(response));
            Assert.True(response.Headers.CacheControl?.NoStore);
            var value = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(id, value.GetProperty("commandBatchId").GetGuid());
            Assert.Equal(d.Version.Id, value.GetProperty("modelVersionId").GetGuid());
            Assert.Equal(d.Floor.LogicalId, value.GetProperty("floorLogicalId").GetGuid());
            Assert.Equal(registration, value.GetProperty("registration").GetString());
            Assert.Equal(assessment, value.GetProperty("assessment").GetString());
            Assert.Equal(reason, value.TryGetProperty("reason", out var code) ? code.GetString() : null);
            await DeviceEvidence($"space-check-{assessment}-{reason ?? "ok"}.json", value);
        }

        await Check(command, "NOT_REGISTERED", "ALLOWED_NOW");
        using var context = await host.Send(OperationsRequest(actor, HttpMethod.Get, root + "context"));
        Assert.True(context.IsSuccessStatusCode, await OperationsFailure(context));
        Assert.True(context.Headers.CacheControl?.NoStore);
        var target = await context.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(h.Tenant, target.GetProperty("tenantId").GetGuid());
        Assert.Equal(h.User, target.GetProperty("actorId").GetGuid());
        Assert.Equal(d.Version.Id, target.GetProperty("modelVersionId").GetGuid());
        Assert.Equal(d.Floor.LogicalId, target.GetProperty("floorLogicalId").GetGuid());
        Assert.Equal(d.Floor.Revision, target.GetProperty("floorRevision").GetInt64());
        Assert.Equal(d.Version.ContentRevision, target.GetProperty("contentRevision").GetInt64());
        await DeviceEvidence("space-check-context.json", target);
        using var bad = await Post(path, new { master = command with { Elements = move.Elements with { CommandBatchId = Guid.NewGuid() } } });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.True(bad.Headers.CacheControl?.NoStore);
        await Check(command with { Elements = move.Elements with { ExpectedContentRevision = d.Version.ContentRevision + 1 } },
            "NOT_REGISTERED", "WOULD_REJECT", "SPACE_VERSION_CONFLICT");
        await Check(command with { Elements = move.Elements with { LeaseId = Guid.NewGuid() } },
            "NOT_REGISTERED", "WOULD_REJECT", "SPACE_EDIT_LEASE_LOST");
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM public."Sys_RoleAction" WHERE "TenantId"={h.Tenant} AND "RoleId"=72
            AND "MenuId"={menu} AND "ActionCode"='model:edit'
            """);
        await Check(command, "NOT_REGISTERED", "WOULD_REJECT", "SPACE_PERMISSION_DENIED");
        h.Db.Sys_RoleActions.Add(new() { RoleId = 72, MenuId = menu, ActionCode = "model:edit" });
        await h.Db.SaveChangesAsync();
        var location = await space.LocationRevisions.SingleAsync();
        location.BindAdoptedLocationCode("SIMULATED");
        await space.SaveChangesAsync();
        space.ChangeTracker.Clear();
        await Check(command, "NOT_REGISTERED", "WOULD_REJECT", "SPACE_CODING_PROPOSAL_STALE");
        Assert.Empty(await space.ElementCommandBatches.ToArrayAsync());
        Assert.Empty(await space.ElementCommandRecords.ToArrayAsync());
        Assert.Equal(d.Floor.Revision, (await space.FloorRevisions.AsNoTracking()
            .SingleAsync(x => x.ModelVersionId == d.Version.Id && x.LogicalId == d.Floor.LogicalId)).Revision);
        Assert.Equal(d.Version.ContentRevision, (await space.Versions.AsNoTracking()
            .SingleAsync(x => x.Id == d.Version.Id)).ContentRevision);
        using var updated = await Post(d.Path + "/master-commands:preview", move);
        Assert.True(updated.IsSuccessStatusCode, await OperationsFailure(updated));
        var renewed = move with { ProposalHash = (await updated.Content.ReadFromJsonAsync<SpaceMasterProposal>())!.ProposalHash };
        using var saved = await Post(d.Path + "/master-commands:apply", renewed);
        Assert.True(saved.IsSuccessStatusCode, await OperationsFailure(saved));
        await Check(renewed, "REGISTERED", "MATCH");
        await Check(command, "REGISTERED", "DIFFERENT");
        // 切换隔离数据中的登记人，同一编号不得暴露是否曾由别人登记。
        var other = Guid.NewGuid();
        await space.ElementCommandBatches.Where(x => x.Id == id).ExecuteUpdateAsync(u => u.SetProperty(x => x.AppliedBy, other));
        await Check(renewed, "NOT_REGISTERED", "WOULD_REJECT", "SPACE_VERSION_CONFLICT");
        await space.ElementCommandBatches.Where(x => x.Id == id).ExecuteUpdateAsync(u => u.SetProperty(x => x.AppliedBy, h.User));
        async Task<byte[]> Hidden(string url, bool get = false)
        {
            using var response = get ? await host.Send(OperationsRequest(actor, HttpMethod.Get, url))
                : await Post(url, new { master = renewed });
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            return await response.Content.ReadAsByteArrayAsync();
        }
        var missing = await Hidden(path.Replace(d.Floor.LogicalId.ToString(), Guid.NewGuid().ToString()));
        Assert.Equal(missing, await Hidden(path.Replace(d.Version.Id.ToString(), Guid.NewGuid().ToString())));
        Assert.Equal(missing, await Hidden((root + "context").Replace(d.Version.Id.ToString(), Guid.NewGuid().ToString()), true));
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM public."Sys_RoleAction" WHERE "TenantId"={h.Tenant} AND "RoleId"=72
            AND "MenuId"={menu} AND "ActionCode"='model:read'
            """);
        Assert.Equal(missing, await Hidden(path));
        Assert.Equal(missing, await Hidden(root + Guid.NewGuid() + "/registration"));
        Assert.Equal(missing, await Hidden(root + "context", true));
        Assert.Single(await space.ElementCommandBatches.ToArrayAsync());
    }

    // 情形一：提交没有到达服务器，或到达时已被收回编辑权。都没有登记。服务端是否允许接着办？
    [CurrentPermissionPostgresFact]
    public async Task SpaceMasterProposal_refused_or_never_received_then_server_allows_next_work()
    {
        await using var h = await Seed();
        var menu = await GrantSpaceDesignActions(h, "model:edit", "model:read");
        var d = await SeedRecoveryDesign(h);
        await using var space = d.Space;
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, SpaceDesignSettings(h.Tenant, d.Site));
        var actor = await Login(host, h);
        Task<HttpResponseMessage> Post(string action, SpaceMasterCommand c) =>
            host.Send(OperationsRequest(actor, HttpMethod.Post, d.Path + "/master-commands:" + action, c));
        Task<HttpResponseMessage> Get(Guid batch) =>
            host.Send(OperationsRequest(actor, HttpMethod.Get, d.Path + "/command-batches/" + batch));
        var move = RecoveryMove(d, 1500);
        using var preview = await Post("preview", move);
        Assert.True(preview.IsSuccessStatusCode, await OperationsFailure(preview));
        var confirmed = move with { ProposalHash = (await preview.Content.ReadFromJsonAsync<SpaceMasterProposal>())!.ProposalHash };
        var batch = move.Elements!.CommandBatchId;
        using var neverArrived = await Get(batch);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM public."Sys_RoleAction" WHERE "TenantId"={h.Tenant} AND "RoleId"=72
            AND "MenuId"={menu} AND "ActionCode"='model:edit'
            """);
        using var refused = await Post("apply", confirmed);
        using var lookup1 = await Get(batch);
        using var lookup2 = await Get(batch);
        h.Db.Sys_RoleActions.Add(new() { RoleId = 72, MenuId = menu, ActionCode = "model:edit" });
        await h.Db.SaveChangesAsync();
        using var lookup3 = await Get(batch);
        var rows = await space.ElementCommandBatches.CountAsync();
        using var resent = await Post("apply", confirmed);
        await DeviceEvidence("space-recovery-refused.json", new
        {
            NeverArrivedLookup = await RecoveryReply(neverArrived), Refused = await RecoveryReply(refused), Lookup1 = await RecoveryReply(lookup1),
            Lookup2 = await RecoveryReply(lookup2), LookupAfterRegrant = await RecoveryReply(lookup3), BatchesBeforeResend = rows,
            ResentStatus = (int)resent.StatusCode
        });
        Assert.Equal(HttpStatusCode.NotFound, neverArrived.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, lookup1.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, lookup3.StatusCode);
        foreach (var response in new[] { neverArrived, refused, lookup1, lookup2, lookup3, resent })
            Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal(0, rows);
        Assert.Equal(HttpStatusCode.OK, resent.StatusCode);
    }

    // 情形二：同一编号几乎同时到达两次。应只生效一次，两份答复都应是原结果。
    [CurrentPermissionPostgresFact]
    public async Task SpaceMasterProposal_same_key_arrives_twice_at_once()
    {
        await using var h = await Seed();
        await GrantSpaceDesignActions(h, "model:edit", "model:read");
        var d = await SeedRecoveryDesign(h);
        await using var space = d.Space;
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, SpaceDesignSettings(h.Tenant, d.Site));
        var actor = await Login(host, h);
        Task<HttpResponseMessage> Post(string action, SpaceMasterCommand c) =>
            host.Send(OperationsRequest(actor, HttpMethod.Post, d.Path + "/master-commands:" + action, c));
        var log = new List<object>();
        var bad = 0;
        long floor = d.Floor.Revision, content = d.Version.ContentRevision;
        for (var round = 0; round < 4; round++)
        {
            var move = new SpaceMasterCommand(new(1, Guid.NewGuid(), d.Lease.ClientInstanceId, d.Lease.LeaseId, floor,
                [new(Guid.NewGuid(), "MoveObject", d.Geometry.Rack, null, new(1500 + round, 1200, 0))], content), null);
            using var preview = await Post("preview", move);
            Assert.True(preview.IsSuccessStatusCode, await OperationsFailure(preview));
            var confirmed = move with { ProposalHash = (await preview.Content.ReadFromJsonAsync<SpaceMasterProposal>())!.ProposalHash };
            var replies = await Task.WhenAll(Post("apply", confirmed), Post("apply", confirmed));
            foreach (var r in replies)
            {
                if (r.StatusCode != HttpStatusCode.OK) { bad++; log.Add(new { round, Reply = await RecoveryReply(r) }); }
                else log.Add(new { round, Status = 200, Replay = (await r.Content.ReadFromJsonAsync<ApplySpaceElementCommandBatchResponse>())!.IdempotentReplay });
                r.Dispose();
            }
            floor++;
            content++;
        }
        await DeviceEvidence("space-recovery-twice.json", new { bad, log });
        Assert.Equal(4, await space.ElementCommandBatches.CountAsync());
        Assert.Equal(floor, (await space.FloorRevisions.AsNoTracking().SingleAsync()).Revision);
        Assert.Equal(0, bad);
    }

    // 情形三：智能生成的货架，库位还没有编码，只带生成来源。没有发布、没有仓库绑定、没有正式来源登记。
    [CurrentPermissionPostgresFact]
    public async Task SpaceMasterProposal_generated_rack_without_codes_can_be_coded_and_removed()
    {
        await using var h = await Seed();
        await GrantSpaceDesignActions(h, "model:edit", "model:read");
        var d = await SeedRecoveryDesign(h);
        await using var space = d.Space;
        var source = SpaceModelSource.CreateInlineSource(h.Tenant, d.Version.Id, SpaceSourceType.Template, "模拟生成", SpaceDesignSampleHash);
        space.Sources.Add(source);
        var location = await space.LocationRevisions.SingleAsync();
        // 与 SpaceGenerationApplyStepExecutor 写入相同：无编码、Generated、Unbound、AttachSource。
        location.AttachSource(source, "R1");
        await space.SaveChangesAsync();
        space.ChangeTracker.Clear();
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, SpaceDesignSettings(h.Tenant, d.Site));
        var actor = await Login(host, h);
        using var coding = await host.Send(OperationsRequest(actor, HttpMethod.Post, d.Path + "/location-codes:preview",
            new PreviewSpaceLocationCodesRequest(1, "fill-empty", null, d.Floor.Revision, d.Version.ContentRevision)));
        Assert.True(coding.IsSuccessStatusCode, await OperationsFailure(coding));
        var proposal = (await coding.Content.ReadFromJsonAsync<PreviewSpaceLocationCodesResponse>())!;
        Assert.Equal(1, proposal.ChangedCount);
        Assert.Equal(0, proposal.ProtectedCount);
        var input = new ApplySpaceLocationCodesRequest(1, Guid.NewGuid(), d.Lease.ClientInstanceId, d.Lease.LeaseId,
            proposal.Mode, null, proposal.BaseFloorRevision, proposal.BaseContentRevision, proposal.ProposalHash);
        using var written = await host.Send(OperationsRequest(actor, HttpMethod.Post, d.Path + "/location-codes:apply", input));
        Assert.True(written.IsSuccessStatusCode, await OperationsFailure(written));
        var result = (await written.Content.ReadFromJsonAsync<ApplySpaceLocationCodesResponse>())!;
        var coded = await space.LocationRevisions.AsNoTracking().SingleAsync();
        Assert.Equal(Assert.Single(proposal.Items).ProposedCode, coded.LocationCode);
        Assert.Equal(source.Id, coded.SourceId);
        var remove = new ApplySpaceLayoutCommandBatchRequest(1, Guid.NewGuid(), d.Lease.ClientInstanceId, d.Lease.LeaseId,
            result.FloorRevision, result.VersionContentRevision, [new(Guid.NewGuid(), "DeleteRack", d.Geometry.Rack, DeleteObject: new(true))]);
        using var removed = await host.Send(OperationsRequest(actor, HttpMethod.Post, d.Path + "/layout-commands", remove));
        await DeviceEvidence("space-recovery-generated.json", new
        {
            proposal.ChangedCount, proposal.ProtectedCount, proposal.Items, Remove = await RecoveryReply(removed)
        });
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.Equal(SpaceLifecycleState.RemoveRequested, (await space.LocationRevisions.AsNoTracking().SingleAsync()).LifecycleState);
    }

    // 情形四：同一草稿上两份都已预览的改动同时确认，只能成功一份，另一份要求重新预览。
    [CurrentPermissionPostgresFact]
    public async Task SpaceMasterProposal_two_editors_change_same_draft_second_must_preview_again()
    {
        await using var h = await Seed();
        await GrantSpaceDesignActions(h, "model:edit", "model:read");
        var d = await SeedRecoveryDesign(h);
        await using var space = d.Space;
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, SpaceDesignSettings(h.Tenant, d.Site));
        var actor = await Login(host, h);
        Task<HttpResponseMessage> Post(string action, SpaceMasterCommand c) =>
            host.Send(OperationsRequest(actor, HttpMethod.Post, d.Path + "/master-commands:" + action, c));
        async Task<SpaceMasterCommand> Confirm(SpaceMasterCommand c)
        {
            using var p = await Post("preview", c);
            Assert.True(p.IsSuccessStatusCode, await OperationsFailure(p));
            return c with { ProposalHash = (await p.Content.ReadFromJsonAsync<SpaceMasterProposal>())!.ProposalHash };
        }
        var one = await Confirm(RecoveryMove(d, 1600));
        var two = await Confirm(RecoveryMove(d, 1700));
        var replies = await Task.WhenAll(Post("apply", one), Post("apply", two));
        var seen = new List<object>();
        foreach (var r in replies) seen.Add(await RecoveryReply(r));
        await DeviceEvidence("space-recovery-two.json", seen);
        Assert.Single(replies, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(replies, r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal(1, await space.ElementCommandBatches.CountAsync());
        foreach (var r in replies) r.Dispose();
    }

    // 情形五：旧场景保存里删巷道，巷道下的货架有已发布库位。直接删巷道会被拒绝，场景保存应同样拒绝。
    [CurrentPermissionPostgresFact]
    public async Task SpaceMasterProposal_scene_save_cannot_detach_published_rack_by_deleting_aisle()
    {
        await using var h = await HierarchySeed();
        var rack = await h.Db.Space_Racks.AsNoTracking().SingleAsync(x => x.RackCode == "R01");
        var published = await h.Db.Space_Locations.AsNoTracking().CountAsync(x => x.RackId == rack.Id && x.Status == 1);
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!);
        var actor = await Login(host, h);
        using var direct = await host.Send(OperationsRequest(actor, HttpMethod.Delete, HierarchyDeletePath(false, rack.AisleId!.Value)));
        var edit = HierarchyRackEdit(rack, rack.X);
        edit.AisleId = null;
        using var put = await host.Send(OperationsRequest(actor, HttpMethod.Put, HierarchyDeletePath(true, rack.Id), edit));
        using var scene = await host.Send(OperationsRequest(actor, HttpMethod.Post, SceneDeltaPath(rack.FloorId),
            new { deletes = new { aisles = new[] { rack.AisleId!.Value } } }));
        var after = await h.Db.Space_Racks.AsNoTracking().SingleAsync(x => x.Id == rack.Id);
        await DeviceEvidence("space-recovery-scene-aisle.json", new
        {
            published, Direct = await RecoveryReply(direct), Scene = await RecoveryReply(scene), Before = rack.AisleId, After = after.AisleId
        });
        Assert.True(published > 0);
        foreach (var response in new[] { direct, put, scene })
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains("E-SPACE-402", await response.Content.ReadAsStringAsync());
        }
        Assert.Equal(rack.AisleId, after.AisleId);
    }

    // 情形六：把日常各类命令的真实预览、确认和查回原文留给页面核对函数使用。
    [CurrentPermissionPostgresFact]
    public async Task SpaceMasterProposal_real_wire_for_daily_commands()
    {
        await using var h = await Seed();
        await GrantSpaceDesignActions(h, "model:edit", "model:read");
        var d = await SeedRecoveryDesign(h);
        await using var space = d.Space;
        var zone = (await space.ZoneRevisions.AsNoTracking().SingleAsync()).LogicalId;
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, SpaceDesignSettings(h.Tenant, d.Site));
        var actor = await Login(host, h);
        var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        const string box = """{"schemaVersion":1,"kind":"box","width":1000,"height":2000,"depth":200}""";
        const string polygon = "[[0,0],[3000,0],[3000,3000],[0,3000],[0,0]]";
        var wall = Guid.NewGuid();
        var newZone = Guid.NewGuid();
        var newRack = Guid.NewGuid();
        SpaceUpdateElementPropertiesDto Props(int x, bool? locked) => new(box, x, 0, 0, 0, 1000, 2000, 200, null, null, null,
            [new("business", "note", "string", "模拟" + x, null)], null, locked);
        SpaceUpdateLayoutRackDto Rack(int bins) => new(newZone, null, "N1", "模拟货架", null, null, 200, 200, 0, 0, 2000, 1000, 1500,
            [new(1, 0, 1200, bins, 1, 1000, 1000, 100, null)]);
        SpaceElementCommandDto E(string type, Guid id) => new(Guid.NewGuid(), type, id, null);
        SpaceLayoutCommandDto L(string type, Guid id) => new(Guid.NewGuid(), type, id);
        var steps = new (string Name, SpaceElementCommandDto? Element, SpaceLayoutCommandDto? Layout)[]
        {
            ("新增图元", E("CreateElement", wall) with { CreateElement = new("Wall", box, 0, 0, 0, 0, 1000, 2000, 200, null, null, null, null,
                [new("business", "note", "string", "模拟", null)]) }, null),
            ("修改图元属性", E("UpdateProperties", wall) with { UpdateProperties = Props(20, null) }, null),
            ("拖动货架", E("MoveObject", d.Geometry.Rack) with { MoveObject = new(1500, 1200, 0) }, null),
            ("旋转货架", E("RotateObject", d.Geometry.Rack) with { RotateObject = new(90) }, null),
            ("货架阵列", E("GenerateRackArray", d.Geometry.Rack) with { GenerateRackArray = new(1, 2, 0, 100, 0, "ARR-", 1, 2) }, null),
            ("新建分区", null, L("CreateZone", newZone) with { CreateZone = new("NZ", "模拟分区", 1, polygon, null, null) }),
            ("新建货架", null, L("CreateRack", newRack) with { CreateRack = new(newZone, null, "N1", "模拟货架", null, null, 200, 200, 0, 0,
                2000, 1000, 1500, [new(1, 0, 1200, 2, 1, 1000, 1000, 100, null, "NP")]) }),
            ("缩格", null, L("UpdateRack", newRack) with { UpdateRack = Rack(1) }),
            ("删除货架", null, L("DeleteRack", newRack) with { DeleteObject = new(true) }),
            ("恢复货架", E("RestoreLogicalObject", newRack), null),
            ("删除图元", E("DeleteObject", wall), null),
        };
        long floor = d.Floor.Revision, content = d.Version.ContentRevision;
        var wire = new List<object>();
        foreach (var step in steps)
        {
            var command = step.Element != null
                ? new SpaceMasterCommand(new(1, Guid.NewGuid(), d.Lease.ClientInstanceId, d.Lease.LeaseId, floor, [step.Element], content), null)
                : new SpaceMasterCommand(null, new(1, Guid.NewGuid(), d.Lease.ClientInstanceId, d.Lease.LeaseId, floor, content, [step.Layout!]));
            using var preview = await host.Send(OperationsRequest(actor, HttpMethod.Post, d.Path + "/master-commands:preview", command));
            var previewText = await preview.Content.ReadAsStringAsync();
            var hash = preview.IsSuccessStatusCode ? JsonDocument.Parse(previewText).RootElement.GetProperty("proposalHash").GetString() : new string('a', 64);
            using var apply = await host.Send(OperationsRequest(actor, HttpMethod.Post, d.Path + "/master-commands:apply", command with { ProposalHash = hash }));
            var applyText = await apply.Content.ReadAsStringAsync();
            var batch = (command.Elements?.CommandBatchId ?? command.Layout!.CommandBatchId);
            using var read = await host.Send(OperationsRequest(actor, HttpMethod.Get, d.Path + "/command-batches/" + batch));
            wire.Add(new { step.Name, Request = JsonSerializer.SerializeToElement(command, web), Hash = hash, Preview = (int)preview.StatusCode,
                PreviewBody = previewText, Apply = (int)apply.StatusCode, ApplyBody = applyText, Read = (int)read.StatusCode,
                ReadBody = await read.Content.ReadAsStringAsync() });
            if (apply.IsSuccessStatusCode) { floor++; content++; }
        }
        await DeviceEvidence("space-recovery-wire.json", wire);
        Assert.Equal(steps.Length, floor - d.Floor.Revision);
        Assert.Equal(steps.Length, await space.ElementCommandBatches.CountAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceMasterProposal_reference_locks_use_only_migrated_writer_privileges()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261207071000_CreditExposureDirectoryV1");
        await using var h = await SeedForDatabase(database);
        var db = h.Db;
        // 隔离库只提供原件组的读写权。目标定义和来源观察完全由实际迁移继承。
        await db.Database.ExecuteSqlRawAsync("""
            CREATE ROLE wp1303_writer;
            GRANT USAGE ON SCHEMA cp6_main_owner_v1 TO wp1303_writer;
            GRANT SELECT, INSERT ON cp6_main_owner_v1.operations TO wp1303_writer;
            GRANT SELECT, UPDATE ON public."Space_CodeRule",public."Space_Site",
                public."Space_Floor",public."Space_Zone",public."Space_Aisle",public."Space_Rack",
                public."Space_Location",public."T_WmsBin" TO wp1303_writer;
            """);
        await db.GetService<IMigrator>().MigrateAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("SET LOCAL ROLE wp1303_writer");
        Assert.True(await db.Database.SqlQueryRaw<bool>("""
            SELECT current_user='wp1303_writer' AND bool_and(
                has_table_privilege(current_user, t, 'SELECT') AND has_table_privilege(current_user, t, 'INSERT')
                AND NOT has_table_privilege(current_user, t, 'UPDATE,DELETE,TRUNCATE'))
                AS "Value" FROM unnest(ARRAY['cp6_wms_space_target_v1.definitions','cp6_space_source_v1.observations']) t
            """).SingleAsync());
        await CP6.Core.Services.Space.SpaceSourceIdentityService.HoldDesignReferencesAsync(db, true, default);
        await CP6.Core.Services.Space.SpaceSourceIdentityService.RequireUnreferencedAsync(db, [Guid.NewGuid()], false, default);
        await CP6.Core.Services.Space.SpaceSourceIdentityService.RequireUnreferencedAsync(db, [Guid.NewGuid()], true, default);
        Assert.True(await db.Database.SqlQueryRaw<bool>("""
            SELECT EXISTS (SELECT FROM pg_locks WHERE pid=pg_backend_pid() AND granted
                AND relation='public."Space_Location"'::regclass AND mode='ShareRowExclusiveLock')
                AND EXISTS (SELECT FROM pg_locks WHERE pid=pg_backend_pid() AND granted AND locktype='advisory')
                AS "Value"
            """).SingleAsync());
        await tx.RollbackAsync();
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceMasterProposal_formal_definition_survives_deactivation_and_relocks_after_savepoint()
    {
        var hook = new StartWriteHook();
        await using var h = await Seed(hook);
        var setup = await LocationDraftSetup(h);
        var source = Assert.Single(await TargetSources(h, setup.Warehouse));
        await SpaceTargets(h).PublishAsync(setup.Warehouse, Guid.NewGuid(),
            new(Guid.NewGuid(), null, [source], [Planned(source, "SIM-REF")]));
        await h.Db.Space_Locations.Where(x => x.Id == source).ExecuteUpdateAsync(x => x.SetProperty(l => l.Status, 2));
        var requests = 0;
        hook.Before = command =>
        {
            if (command.CommandText.Contains("pg_advisory_xact_lock")) requests++;
            return Task.CompletedTask;
        };
        await using var tx = await h.Db.Database.BeginTransactionAsync();
        Task<int> Locks() => h.Db.Database.SqlQueryRaw<int>("""
            SELECT count(*)::int AS "Value" FROM pg_locks
            WHERE pid=pg_backend_pid() AND locktype='advisory' AND granted
            """).SingleAsync();
        await tx.CreateSavepointAsync("before_check");
        await CP6.Core.Services.Space.SpaceSourceIdentityService.HoldTargetAsync(h.Db, default);
        await new CP6.Core.Services.Wms.SpaceTargetDefinitionStoreV1(h.Db).Hold(default);
        Assert.Equal(1, await Locks());
        Assert.Equal(1, requests);
        await tx.RollbackToSavepointAsync("before_check");
        Assert.Equal(0, await Locks());
        await new CP6.Core.Services.Wms.SpaceTargetDefinitionStoreV1(h.Db).Hold(default);
        await CP6.Core.Services.Space.SpaceSourceIdentityService.HoldTargetAsync(h.Db, default);
        Assert.Equal(1, await Locks());
        Assert.Equal(2, requests);
        var denied = await Assert.ThrowsAsync<CP6.Core.Services.Erp.OrderPriceCorrectionException>(() =>
            CP6.Core.Services.Space.SpaceMasterService.CheckTopologyAsync(h.Db,
                h.Db.Space_Locations.Where(x => x.Id == source), "E-SPACE-403", default));
        Assert.Equal("SPACE_LOCATION_REFERENCED", denied.Message);
        await tx.RollbackAsync();
    }

    [TenantManagementPostgresTheory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task SpaceMasterProposal_unregistered_aisle_changes_preserve_draft_and_stopped_locations(int status)
    {
        await using var h = await HierarchySeed();
        var rack = await h.Db.Space_Racks.AsNoTracking().SingleAsync(x => x.RackCode == "R01");
        var aisle = rack.AisleId!.Value;
        await h.Db.Space_Locations.Where(x => x.RackId == rack.Id).ExecuteUpdateAsync(x => x.SetProperty(l => l.Status, status));
        var before = await h.Db.Space_Locations.AsNoTracking().Where(x => x.RackId == rack.Id)
            .OrderBy(x => x.Id).Select(x => new { x.Id, x.LocationCode, x.Version, x.Status }).ToArrayAsync();
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!);
        var actor = await Login(host, h);
        foreach (var parent in new Guid?[] { null, aisle })
        {
            var current = await h.Db.Space_Racks.AsNoTracking().SingleAsync(x => x.Id == rack.Id);
            var edit = HierarchyRackEdit(current, current.X);
            edit.AisleId = parent;
            using var put = await host.Send(OperationsRequest(actor, HttpMethod.Put, HierarchyDeletePath(true, rack.Id), edit));
            Assert.True(put.IsSuccessStatusCode, await OperationsFailure(put));
        }
        using var scene = await host.Send(OperationsRequest(actor, HttpMethod.Post, SceneDeltaPath(rack.FloorId),
            new { deletes = new { aisles = new[] { aisle } } }));
        Assert.True(scene.IsSuccessStatusCode, await OperationsFailure(scene));
        Assert.Null((await h.Db.Space_Racks.AsNoTracking().SingleAsync(x => x.Id == rack.Id)).AisleId);
        Assert.Equal(before, await h.Db.Space_Locations.AsNoTracking().Where(x => x.RackId == rack.Id)
            .OrderBy(x => x.Id).Select(x => new { x.Id, x.LocationCode, x.Version, x.Status }).ToArrayAsync());
    }

    [TenantManagementPostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SpaceMasterProposal_generated_and_bound_cells_can_request_shrink_only_in_draft(bool bound)
    {
        await using var h = await Seed();
        await GrantSpaceDesignActions(h, "model:edit", "model:read");
        var d = await SeedRecoveryDesign(h);
        await using var space = d.Space;
        var source = SpaceModelSource.CreateInlineSource(h.Tenant, d.Version.Id, SpaceSourceType.Template, "模拟生成", SpaceDesignSampleHash);
        var zone = (await space.ZoneRevisions.SingleAsync()).LogicalId;
        var tail = SpaceLocationRevision.Create(h.Tenant, d.Version.Id, Guid.NewGuid(), d.Floor.LogicalId, d.Geometry.Rack,
            null, 2, 1, 1, 1000, 1200, 1100);
        tail.AttachSource(source, "R1-2");
        if (bound) tail.BindAdoptedLocationCode("SIM-BOUND");
        space.AddRange(source, tail);
        await space.SaveChangesAsync();
        space.ChangeTracker.Clear();
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, SpaceDesignSettings(h.Tenant, d.Site));
        var actor = await Login(host, h);
        var command = new SpaceMasterCommand(null, new(1, Guid.NewGuid(), d.Lease.ClientInstanceId, d.Lease.LeaseId,
            d.Floor.Revision, d.Version.ContentRevision,
            [new(Guid.NewGuid(), "UpdateRack", d.Geometry.Rack, UpdateRack: new(zone, null, "R1", "模拟货架", null, null,
                1000, 1000, 0, 0, 4000, 1100, 3400, [new(1, 0, 1200, 1, 1, 1000, 1100, 0, 900)]))]));
        Task<HttpResponseMessage> Post(string action, SpaceMasterCommand body) =>
            host.Send(OperationsRequest(actor, HttpMethod.Post, d.Path + "/master-commands:" + action, body));
        using var preview = await Post("preview", command);
        Assert.True(preview.IsSuccessStatusCode, await OperationsFailure(preview));
        var proposal = (await preview.Content.ReadFromJsonAsync<SpaceMasterProposal>())!;
        var change = Assert.Single(proposal.Changes.Where(x => x.LogicalId == tail.LogicalId));
        Assert.Null(change.Conflict);
        Assert.Equal(bound ? "wms-bound" : null, change.Reference);
        Assert.Equal(SpaceLifecycleState.Active, (await space.LocationRevisions.SingleAsync(x => x.Id == tail.Id)).LifecycleState);
        using var applied = await Post("apply", command with { ProposalHash = proposal.ProposalHash });
        Assert.True(applied.IsSuccessStatusCode, await OperationsFailure(applied));
        var saved = await space.LocationRevisions.AsNoTracking().SingleAsync(x => x.Id == tail.Id);
        Assert.Equal(SpaceLifecycleState.RemoveRequested, saved.LifecycleState);
        Assert.Equal(tail.LocationCode, saved.LocationCode);
        Assert.Equal(tail.SourceId, saved.SourceId);
        Assert.Empty(await h.Db.WmsBins.ToArrayAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceMasterProposal_planning_scenario_keeps_its_own_editor_and_production_draft()
    {
        await using var h = await Seed();
        await GrantSpaceDesignActions(h, "model:edit", "model:read");
        var d = await SeedRecoveryDesign(h);
        await using var space = d.Space;
        var scenario = SpaceModelVersion.CreateInitializingPlanningScenario(h.Tenant, d.Version.ModelId, 3, "模拟规划",
            d.Version.BasedOnVersionId!.Value, Guid.NewGuid());
        scenario.CompleteInitialization(0);
        var floor = SpaceFloorRevision.Create(h.Tenant, scenario.Id, Guid.NewGuid(), d.Site, 1, "S1", "模拟规划层", 0, 3000);
        var lease = SpaceEditLease.Create(h.Tenant, scenario.Id, floor.LogicalId, h.User, "模拟规划", Guid.NewGuid(),
            DateTime.UtcNow, TimeSpan.FromMinutes(4));
        space.AddRange(scenario, floor, lease);
        await space.SaveChangesAsync();
        space.ChangeTracker.Clear();
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, SpaceDesignSettings(h.Tenant, d.Site));
        var actor = await Login(host, h);
        var path = $"{SpaceDesignPath}/versions/{scenario.Id:D}/floors/{floor.LogicalId:D}/layout-commands";
        var body = new ApplySpaceLayoutCommandBatchRequest(1, Guid.NewGuid(), lease.ClientInstanceId, lease.LeaseId, floor.Revision,
            scenario.ContentRevision, [new(Guid.NewGuid(), "CreateZone", Guid.NewGuid(),
                CreateZone: new("S", "模拟规划分区", 1, "[[0,0],[500,0],[500,500],[0,0]]", null, null))]);
        using var saved = await host.Send(OperationsRequest(actor, HttpMethod.Post, path, body));
        Assert.True(saved.IsSuccessStatusCode, await OperationsFailure(saved));
        Assert.Equal(d.Version.Id, (await space.Models.SingleAsync()).ActiveDraftVersionId);
        Assert.Equal(d.Version.ContentRevision, (await space.Versions.SingleAsync(x => x.Id == d.Version.Id)).ContentRevision);
        Assert.Equal(1, (await space.Versions.SingleAsync(x => x.Id == scenario.Id)).ContentRevision);
    }

    [TenantManagementPostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SpaceMasterProposal_late_original_and_repreview_share_exactly_one_predecessor(bool oldFirst)
    {
        await using var h = await Seed();
        var menu = await GrantSpaceDesignActions(h, "model:edit", "model:read");
        var d = await SeedRecoveryDesign(h);
        await using var space = d.Space;
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, SpaceDesignSettings(h.Tenant, d.Site));
        var actor = await Login(host, h);
        Task<HttpResponseMessage> Post(string action, SpaceMasterCommand c) =>
            host.Send(OperationsRequest(actor, HttpMethod.Post, d.Path + "/master-commands:" + action, c));
        async Task<SpaceMasterCommand> Preview()
        {
            var move = RecoveryMove(d, 1800);
            using var response = await Post("preview", move);
            Assert.True(response.IsSuccessStatusCode, await OperationsFailure(response));
            return move with { ProposalHash = (await response.Content.ReadFromJsonAsync<SpaceMasterProposal>())!.ProposalHash };
        }
        var original = await Preview();
        var id = original.Elements!.CommandBatchId;
        var path = d.Path + "/command-batches/" + id.ToString("D").ToUpperInvariant() + "/registration";
        Task<HttpResponseMessage> Get(string url) => host.Send(OperationsRequest(actor, HttpMethod.Get, url));
        async Task Check(string expected)
        {
            using var response = await Get(path);
            Assert.True(response.IsSuccessStatusCode, await OperationsFailure(response));
            Assert.True(response.Headers.CacheControl?.NoStore);
            var result = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(expected, result.GetProperty("registration").GetString());
            Assert.Equal(id, result.GetProperty("commandBatchId").GetGuid());
            Assert.Equal(d.Version.Id, result.GetProperty("modelVersionId").GetGuid());
            Assert.Equal(d.Floor.LogicalId, result.GetProperty("floorLogicalId").GetGuid());
            await DeviceEvidence("space-registration-" + expected + ".json", result);
        }
        await Check("NOT_REGISTERED");
        Assert.Empty(await space.ElementCommandBatches.ToArrayAsync());
        var next = await Preview();
        var winner = oldFirst ? original : next;
        var loser = oldFirst ? next : original;
        using var first = await Post("apply", winner);
        Assert.True(first.IsSuccessStatusCode, await OperationsFailure(first));
        using var second = await Post("apply", loser);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.True(second.Headers.CacheControl?.NoStore);
        Assert.Equal(winner.Elements!.CommandBatchId, (await space.ElementCommandBatches.SingleAsync()).Id);
        Assert.Equal(d.Floor.Revision + 1, (await space.FloorRevisions.SingleAsync()).Revision);
        await Check(oldFirst ? "REGISTERED" : "NOT_REGISTERED");
        async Task<byte[]> Hidden(string url)
        {
            using var denied = await Get(url);
            Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
            Assert.True(denied.Headers.CacheControl?.NoStore);
            return await denied.Content.ReadAsByteArrayAsync();
        }
        var missing = await Hidden(path.Replace(d.Floor.LogicalId.ToString(), Guid.NewGuid().ToString()));
        Assert.Equal(missing, await Hidden(path.Replace(d.Version.Id.ToString(), Guid.NewGuid().ToString())));
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM public."Sys_RoleAction" WHERE "TenantId"={h.Tenant} AND "RoleId"=72
            AND "MenuId"={menu} AND "ActionCode"='model:read'
            """);
        Assert.Equal(missing, await Hidden(path));
        Assert.Equal(missing, await Hidden(path.Replace(id.ToString("D").ToUpperInvariant(), Guid.NewGuid().ToString())));
        using var replay = await Post("apply", winner);
        Assert.Equal(HttpStatusCode.Forbidden, replay.StatusCode);
        Assert.Single(await space.ElementCommandBatches.ToArrayAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceMasterProposal_template_retries_the_whole_transaction_after_40001()
    {
        await using var h = await Seed();
        await GrantSpaceDesignActions(h, "model:edit", "model:read");
        var site = Guid.NewGuid();
        var connection = h.Db.Database.GetConnectionString()!;
        await using var space = SpaceDesignContext(connection, new(h.Tenant, h.User));
        await space.Database.MigrateAsync();
        var (version, floor, lease) = await SeedSpaceDesignDraft(space, new(h.Tenant, h.User), site);
        await using var host = await AuthenticationApiProcess.Start(connection, SpaceDesignSettings(h.Tenant, site));
        var actor = await Login(host, h);
        var template = await SpaceVersionTemplate(host, actor, "SystemTemplate");
        using var response = await host.Send(OperationsRequest(actor, HttpMethod.Post,
            $"{SpaceDesignPath}/templates/{template.Id:D}/instantiate", new PreviewSpaceWarehouseTemplateRequest(template.LatestVersion.Id)));
        Assert.True(response.IsSuccessStatusCode, await OperationsFailure(response));
        var preview = (await response.Content.ReadFromJsonAsync<SpaceWarehouseTemplateInstantiationPreviewDto>())!;
        var batchId = Guid.NewGuid();
        var body = new ApplySpaceWarehouseTemplateFloorRequest(preview.SchemaVersion, site, template.LatestVersion.Id,
            preview.ProposalHash, preview.Floors.First().Key, batchId, lease.ClientInstanceId, lease.LeaseId,
            floor.Revision, version.ContentRevision);
        // 用隔离库序列记录已回滚的第一次插入。触发器只针对本次模拟命令。
        await space.Database.ExecuteSqlRawAsync($$"""
            CREATE SEQUENCE public.wp1303_retry_count;
            CREATE FUNCTION public.wp1303_retry_once() RETURNS trigger LANGUAGE plpgsql AS $f$
            BEGIN
                IF nextval('public.wp1303_retry_count')=1 THEN
                    RAISE EXCEPTION '模拟序列化中止' USING ERRCODE='40001';
                END IF;
                RETURN NEW;
            END $f$;
            CREATE TRIGGER wp1303_template_retry BEFORE INSERT ON public."Space_ElementCommandBatch"
                FOR EACH ROW WHEN (NEW."Id"='{{batchId:D}}') EXECUTE FUNCTION public.wp1303_retry_once()
            """);
        using var applied = await host.Send(OperationsRequest(actor, HttpMethod.Post,
            $"{SpaceDesignPath}/versions/{version.Id:D}/floors/{floor.LogicalId:D}/templates/{template.Id:D}:apply", body));
        Assert.True(applied.IsSuccessStatusCode, await OperationsFailure(applied));
        Assert.Equal(2, await space.Database.SqlQueryRaw<long>("""SELECT last_value AS "Value" FROM public.wp1303_retry_count""").SingleAsync());
        Assert.Equal(batchId, (await space.ElementCommandBatches.SingleAsync()).Id);
        Assert.Equal(floor.Revision + 1, (await space.FloorRevisions.SingleAsync()).Revision);
    }
}
