using System.Net;
using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using CP6.Entity.DomainModels.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static EngineeringSourceRefV1 InitializationRef(string owner) =>
        new(owner, Guid.NewGuid(), "1", new string('a', 64));

    // 合成已批准的 SPACE 决定。调用方无法从手工 HTTP 请求提供这个源。
    private sealed class SimulatedLocationDecisions(params LocationAdoptionDecisionV1[] decisions) : ILocationAdoptionDecisionsV1
    {
        public bool CanRead = true;
        public bool CanApply = true;
        public Task<LocationAdoptionDecisionV1?> ReadOwnedAsync(OperationsAccessV1 a, EngineeringSourceRefV1 reference,
            bool forEffect, CancellationToken ct)
        {
            if(forEffect)a.AtCommit(_ => CanApply && CanRead ? Task.CompletedTask
                : throw new OrderPriceCorrectionException("SIMULATED_ADOPTION_AUTHORITY_CHANGED",403));
            return Task.FromResult(CanRead && (!forEffect || CanApply) ? decisions.SingleOrDefault(x => x.Reference == reference) : null);
        }
    }

    private static OperationsOwnerV1 InitializationAuthority(Harness h)
    {
        var catalog = new AuthorizationCatalogStoreV1();
        foreach(var (menu,fields) in new[] { ("wms-warehouse",new[]{"WarehouseName","AddressText","ManagerCd","Remarks"}),
            ("wms-location",new[]{"LocationName","Barcode"}),("wms-location-rule",LocationRuleValuesV1.Fields),
            ("uom-profile",Array.Empty<string>()) })
        {
            catalog.RegisterScope(menu,menu,[1,2,3,4,5],1);
            catalog.RegisterFields(menu,fields.Select(x=>new FieldRegistry.Field(x,x)));
        }
        catalog.RegisterScope("space-site","site",[5],5);
        catalog.RegisterFields("space-site",[]);
        catalog.Seal();
        return new(h.Db,new OperationsHttp{HttpContext=h.Http},_=>Task.FromResult(h.User),catalog.Capture);
    }

    [CurrentPermissionPostgresFact]
    public async Task LocationInitialization_space_and_manual_create_share_quarantine_and_outer_batch_rollback()
    {
        await using var h=await Seed();
        var f=await LocationDraftSetup(h);
        var owner=LocationDrafts(h);
        var authority=LocationDraftAuthority(h);
        var site=(await owner.ContextAsync(f.Warehouse)).SiteRef.Id;
        var parent=new LocationAdoptionDecisionV1(f.Command.OperationId,Guid.NewGuid(),h.Tenant,f.Warehouse,site,Guid.NewGuid(),Guid.NewGuid(),
            InitializationRef("SIMULATED.Space.Create"),f.Command,null,null);
        var childCommand=f.Command with { OperationId=Guid.NewGuid(),ExpectedHierarchyRevision="2",ParentLocationId=parent.OperationalLocationId,
            LocationLevel=2,LocationCode="CHILD" };
        var child=parent with { Reference=InitializationRef("SIMULATED.Space.Child"),SourceLocationId=Guid.NewGuid(),
            OperationalLocationId=Guid.NewGuid(),OperationId=childCommand.OperationId,Creation=childCommand };
        Assert.Equal("AUTHORITY_FENCE_UNAVAILABLE",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>
            authority.ExecuteAsync(OperationsOwnerV1.Location,"query",false,(a,t)=>
                owner.EnlistSpaceAsync(a,parent.OperationId,parent.Reference,new SimulatedLocationDecisions(parent),t)))).Message);
        var revocable=new SimulatedLocationDecisions(parent);
        Assert.Equal(403,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>
            authority.ExecuteAsync(OperationsOwnerV1.Location,"query",true,async(a,t)=>
            {
                var pending=await owner.EnlistSpaceAsync(a,parent.OperationId,parent.Reference,revocable,t);
                revocable.CanApply=false;
                return pending;
            }))).Status);
        async Task<LocationAdoptionResultV1> Batch(LocationAdoptionDecisionV1 second,bool rollback)
        {
            var source=new SimulatedLocationDecisions(parent,second);
            return await authority.ExecuteAsync(OperationsOwnerV1.Location,"query",true,async(a,t)=>
            {
                await owner.EnlistSpaceAsync(a,parent.Creation!.OperationId,parent.Reference,source,t);
                var result=await owner.EnlistSpaceAsync(a,second.Creation!.OperationId,second.Reference,source,t);
                if(rollback)throw new OrderPriceCorrectionException("SIMULATED_OUTER_ROLLBACK",409);
                return result;
            });
        }
        var bad=child with { Creation=childCommand with { LocationCode=parent.Creation!.LocationCode } };
        Assert.Equal("DUPLICATE_CODE",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Batch(bad,false))).Message);
        Assert.Equal("SIMULATED_OUTER_ROLLBACK",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Batch(child,true))).Message);
        Assert.Empty(await owner.ListAsync(f.Warehouse));
        Assert.Equal("1",(await owner.ContextAsync(f.Warehouse)).HierarchyRevision);
        var rawCount=await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_main_owner_v1.operations
            WHERE tenant_id={h.Tenant} AND owner='Main.Wms.LocationInitialization.Space.v1'
            """).SingleAsync();
        Assert.Equal(0,rawCount);
        var saved=await Batch(child,false);
        Assert.Equal(saved,await Batch(child,false));
        var view=await owner.ReadAsync(f.Warehouse,saved.LocationId);
        Assert.Equal(child.OperationalLocationId,view.Id);
        Assert.Equal(parent.OperationalLocationId,view.ParentId);
        Assert.Equal("SPACE_ADOPTION",view.InitializationProvenance);
        Assert.Equal("DRAFT",view.Lifecycle);
        Assert.Equal("QUARANTINED",view.InitializationState);
        Assert.Equal("UNKNOWN",view.CapacityKnowledge);
        Assert.Null(view.ReservedCapacityQty);
        var manual=await owner.CreateAsync(f.Warehouse, f.Command with { OperationId=Guid.NewGuid(), LocationCode="MANUAL",ExpectedHierarchyRevision="3" });
        Assert.Equal("MANUAL_CREATE",(await owner.ReadAsync(f.Warehouse,manual.LocationId)).InitializationProvenance);
        Assert.Empty(await h.Db.Locations.AsNoTracking().ToArrayAsync());
        Assert.Equal(3,await h.Db.Locations.IgnoreQueryFilters().CountAsync(x=>x.TenantId==h.Tenant && x.IsBlocked && !x.IsPickable));
    }

    [CurrentPermissionPostgresFact]
    public async Task LocationInitialization_missing_fence_rejects_both_creators_and_does_not_reset_reused_legacy_location()
    {
        await using var h=await Seed();
        var legacy=await SeedMaster(h);
        var f=await LocationDraftSetup(h);
        var draft=LocationDrafts(h);
        var site=(await draft.ContextAsync(f.Warehouse)).SiteRef.Id;
        var authority=LocationDraftAuthority(h);
        await EngineeringAction(h,"wms-location","block");
        await GrantLocationRule(h);
        var controls=Controls(h);
        var block=await controls.BlockAsync(legacy.location,(await controls.ReadAsync(legacy.location)).Etag,Block());
        var rule=await Rules(h).CreateAsync(legacy.location,new(Guid.NewGuid(),RuleDraft("0")));
        f.Command=f.Command with{AuthorityVersion=(await draft.ContextAsync(f.Warehouse)).Creation.AuthorityVersion};
        var create=new LocationAdoptionDecisionV1(f.Command.OperationId,Guid.NewGuid(),h.Tenant,f.Warehouse,site,Guid.NewGuid(),Guid.NewGuid(),
            InitializationRef("SIMULATED.Space.Create"),f.Command,null,null);
        var native=await h.Db.Locations.AsNoTracking().SingleAsync(x=>x.Id==legacy.location);
        var key=Guid.NewGuid();
        var reuse=create with {OperationId=key,WarehouseId=legacy.warehouse,OperationalLocationId=native.Id,Creation=null,
            ExpectedLocationEtag=OperationsAccessV1.MasterEtag(native),ExpectedBusinessRevision="1",
            Reference=InitializationRef("SIMULATED.Space.Reuse")};
        async Task<LocationAdoptionResultV1> Enlist(LocationAdoptionDecisionV1 d, Guid operation,SimulatedLocationDecisions? source=null) =>
            await authority.ExecuteAsync(OperationsOwnerV1.Location,"query",true,(a,t)=>
                draft.EnlistSpaceAsync(a,operation,d.Reference,source??new(d),t));
        async Task<string> Snapshot() => await h.Db.Database.SqlQuery<string>($"""
            SELECT to_jsonb(l)::text AS "Value" FROM public."T_Location" l WHERE "Id"={native.Id} AND "TenantId"={h.Tenant}
            """).SingleAsync();
        var before=await Snapshot();
        var selector=Assert.Single((await Rules(h).ContextAsync(native.Id)).Selectors);
        Assert.Equal(0,native.CapacityQty);
        Assert.True(native.ReservedCapacityQty>0);
        await h.Db.Database.ExecuteSqlRawAsync("ALTER TABLE public.\"T_InkLot\" DISABLE TRIGGER location_draft_unscoped");
        try
        {
            Assert.Equal("INITIALIZATION_FENCE_UNSUPPORTED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>draft.CreateAsync(f.Warehouse,f.Command))).Message);
            Assert.Equal("INITIALIZATION_FENCE_UNSUPPORTED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Enlist(create,f.Command.OperationId))).Message);
            Assert.Empty(await draft.ListAsync(f.Warehouse));
            var source=new SimulatedLocationDecisions(reuse);
            var r=await Enlist(reuse,key,source);
            Assert.Equal("REUSED_EXISTING",r.Effect);
            Assert.Equal(native.Id,r.LocationId);
            source.CanApply=false;
            Assert.Equal(r,await Enlist(reuse,key,source));
            source.CanRead=false;
            async Task<LocationAdoptionResultV1> Lookup(Guid id) => await authority.ExecuteAsync(OperationsOwnerV1.Location,"query",false,
                (a,t)=>draft.ReadSpaceOperationOwnedAsync(a,id,reuse.Reference,source,t));
            Assert.Equal((await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Lookup(Guid.NewGuid()))).Message,
                (await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Lookup(key))).Message);
            source.CanRead=true;
            Assert.Equal(r,await Lookup(key));
            Assert.Equal("LOCATION_ADOPTION_OPERATION_MISMATCH",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Enlist(reuse,Guid.NewGuid()))).Message);
            var stale=reuse with {OperationId=Guid.NewGuid(),ExpectedLocationEtag="\"old\"",Reference=InitializationRef("SIMULATED.Space.Stale")};
            Assert.Equal(412,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Enlist(stale,stale.OperationId))).Status);
            var foreign=reuse with {TenantId=Guid.NewGuid()};
            Assert.Equal(404,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Enlist(foreign,Guid.NewGuid()))).Status);
            Assert.Equal(before,await Snapshot());
            var currentControl=await controls.ReadAsync(native.Id);
            Assert.Equal(1,currentControl.OpenBlocks);
            Assert.Equal(block.ControlRevision,currentControl.ControlRevision);
            Assert.Equal(selector,Assert.Single((await Rules(h).ContextAsync(native.Id)).Selectors));
            Assert.Equal(rule.Reference,(await Rules(h).ReadAsync(native.Id,rule.Reference.Id)).Reference);
        }
        finally{await h.Db.Database.ExecuteSqlRawAsync("ALTER TABLE public.\"T_InkLot\" ENABLE TRIGGER location_draft_unscoped");}
    }

    [CurrentPermissionPostgresFact]
    public async Task LocationInitialization_real_bin_deactivator_and_publish_reader_fence_identity_and_anchor()
    {
        await using var h=await Seed();
        var f=await LocationDraftSetup(h);
        var owner=LocationDrafts(h);
        var original=await owner.CreateAsync(f.Warehouse,f.Command);
        var deactivator=new WmsBinDeactivator(h.Db);
        var consumer=new WmsBinConsumer(h.Db);
        var aliases=new[] {(original.LocationId,"OLD-W","OTHER"),(Guid.NewGuid(),f.WarehouseCommand.WarehouseCode,f.Command.LocationCode)};
        foreach(var (id,w,code) in aliases)
        {
            var result=await deactivator.DeactivateAsync(new(){LocationId=id,WarehouseCd=w,LocationCode=code,Version=2});
            Assert.False(result.Success);
            Assert.Equal("LOCATION_NOT_INITIALIZED",result.Reason);
            var published=await consumer.ConsumeAsync(new(){TenantId=h.Tenant,Items=[
                new(){LocationId=id,WarehouseCd=w,LocationCode=code,Version=1,Op="UPSERT"},
                new(){LocationId=id,WarehouseCd=w,LocationCode=code,Version=2,Op="DEACTIVATE"}]});
            Assert.False(published.Success);
            Assert.All(published.Items,r=>Assert.Equal("LOCATION_NOT_INITIALIZED",r.Reason));
        }
        Assert.False(await h.Db.WmsBins.AnyAsync());
        var tomb=Guid.NewGuid();
        Assert.True((await deactivator.DeactivateAsync(new(){LocationId=tomb,WarehouseCd="OLD-W",LocationCode="OLD-BIN",Version=3})).Success);
        Assert.False((await h.Db.WmsBins.AsNoTracking().SingleAsync(x=>x.Id==tomb)).IsActive);
        var denied=await Assert.ThrowsAsync<PostgresException>(()=>h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE public."T_WmsBin" SET "Id"={original.LocationId} WHERE "Id"={tomb} AND "TenantId"={h.Tenant}
            """));
        Assert.Equal("LOCATION_NOT_INITIALIZED",denied.MessageText);
        Assert.Equal(original,(await owner.OperationAsync(f.Warehouse,f.Command.OperationId)).Result);
    }

    private sealed class SimulatedTypedEvidence(LocationTypedEvidenceV1 proof) : ILocationTypedEvidenceV1
    {
        public bool Complete;
        public bool Readable=true;
        public Task<LocationTypedEvidenceV1?> ReadOwnedAsync(OperationsAccessV1 a, EngineeringSourceRefV1 decision,
            bool forEffect,CancellationToken ct) => Task.FromResult(Readable && (Complete || !forEffect) && proof.Decision==decision ? proof : null);
    }

    [CurrentPermissionPostgresFact]
    public async Task LocationInitialization_typed_finite_zero_requires_current_dictionary_selector_occupancy_and_consumer_proof()
    {
        await using var h=await Seed();
        var f=await RuleReferencesSetup(h);
        var policy=await RuleReferences(h).SaveAsync(f.Warehouse,f.Command);
        var rule=await ReferenceRules(h).CreateAsync(f.Location,new(Guid.NewGuid(),ResolvableRule("0")));
        var frozen=await ReferenceRules(h).ResolveAsync(f.Location,rule.Reference.Id,rule.Etag,new(Guid.NewGuid(),policy.Reference));
        var authority=InitializationAuthority(h);
        var owner=new LocationDraftOwnerV1(h.Db,authority);
        var catalogue=new OperationalCatalogueEvidenceAdapter(h.Db,authority,OperationalCatalogueEvidenceAdapter.NativeSource);
        var v=await owner.ReadAsync(f.Warehouse,f.Location);
        var operation=Guid.NewGuid();
        var proof=new LocationTypedEvidenceV1(operation,h.Tenant,f.Warehouse,f.Location,v.SiteRef.Id,v.BusinessRevision,v.ControlRevision,
            rule.SelectorId,"1",InitializationRef("SIMULATED.Readiness"),frozen.Reference,new(InitializationRef("SIMULATED.Occupancy"),"unit-count",f.Unit.Reference,"0"),
            InitializationRef("SIMULATED.TypedConsumers"));
        var source=new SimulatedTypedEvidence(proof);
        Task<LocationTypedResultV1> Prepare(OperationalCatalogueEvidenceAdapter adapter,ILocationTypedEvidenceV1? evidence=null)=>authority.ExecuteAsync(OperationsOwnerV1.Location,"query",true,(a,t)=>
            owner.EnlistTypedReadinessAsync(a,f.Warehouse,f.Location,operation,proof.Decision,evidence??source,adapter,t));
        Task<LocationTypedResultV1> Ready()=>Prepare(catalogue);
        Assert.Equal("LOCATION_TYPED_EVIDENCE_REQUIRED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(Ready)).Message);
        Assert.Equal("QUARANTINED",(await owner.ReadAsync(f.Warehouse,f.Location)).InitializationState);
        source.Complete=true;
        var unavailable=new OperationalCatalogueEvidenceAdapter(h.Db,authority,null);
        Assert.Equal("LOCATION_TYPED_DICTIONARY_UNAVAILABLE",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Prepare(unavailable))).Message);
        var over=new SimulatedTypedEvidence(proof with { Occupancy=proof.Occupancy with {Quantity="1"} }){Complete=true};
        var wrongUnit=new SimulatedTypedEvidence(proof with { Occupancy=proof.Occupancy with {Unit=f.Unit.Reference with { Id=Guid.NewGuid() }} }){Complete=true};
        Assert.Equal("LOCATION_TYPED_CAPACITY_EXCEEDED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Prepare(catalogue,over))).Message);
        Assert.Equal("LOCATION_TYPED_OCCUPANCY_UNPROVEN",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Prepare(catalogue,wrongUnit))).Message);
        var result=await Ready();
        Assert.Equal("LIMITED",result.Capacity.Mode);
        Assert.Equal("0.00000000",result.Capacity.Value);
        Assert.False(result.AdmissionGrant);
        Assert.Equal(result,await Ready());
        var current=await owner.ReadAsync(f.Warehouse,f.Location);
        Assert.Equal("READY_TYPED",current.InitializationState);
        Assert.Equal("READY_TYPED",(await ReferenceRules(h).ContextAsync(f.Location)).InitializationState);
        Assert.Equal("DRAFT",current.Lifecycle);
        Assert.Null(current.ReservedCapacityQty);
        var native=await h.Db.Locations.IgnoreQueryFilters().AsNoTracking().SingleAsync(x=>x.TenantId==h.Tenant && x.Id==f.Location);
        Assert.True(native.IsBlocked && native.IsInitializationQuarantined && !native.IsPickable);
        await h.Db.Sys_RoleFieldPerms.AddAsync(new(){RoleId=72,ResourceKey="wms-location-rule",FieldName="Capacity",Access=3});
        await h.Db.SaveChangesAsync();h.Db.ChangeTracker.Clear();
        Task<LocationTypedResultV1> Lookup(Guid id)=>authority.ExecuteAsync(OperationsOwnerV1.Location,"query",false,(a,t)=>
            owner.ReadTypedOperationOwnedAsync(a,f.Warehouse,f.Location,id,proof.Decision,source,catalogue,t));
        var missing=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Lookup(Guid.NewGuid()));
        var hidden=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Lookup(operation));
        Assert.Equal((404,missing.Message),(hidden.Status,hidden.Message));
        await h.Db.Sys_RoleFieldPerms.Where(x=>x.RoleId==72 && x.ResourceKey=="wms-location-rule" && x.FieldName=="Capacity").ExecuteDeleteAsync();
        Assert.Equal(result,await Lookup(operation));
        source.Readable=false;
        Assert.Equal(missing.Message,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Lookup(operation))).Message);
        source.Readable=true;
        Assert.Equal(result,await Lookup(operation));
    }

    [CurrentPermissionPostgresFact]
    public async Task LocationInitialization_serialization_retries_whole_intent_and_lost_commit_ack_recovers_one_original()
    {
        var commit=new CommitFault();
        var hook=new StartWriteHook();
        await using var h=await Seed(commit,hook);
        var f=await LocationDraftSetup(h);
        var owner=LocationDrafts(h);
        var attempts=0;
        hook.Before=async command=>
        {
            if(!command.CommandText.Contains("INSERT INTO cp6_main_owner_v1.operations"))return;
            attempts++;
            if(attempts==1)
            {
                await using var fault=new NpgsqlCommand("DO $$ BEGIN RAISE EXCEPTION 'SIMULATED' USING ERRCODE='40001'; END $$",
                    (NpgsqlConnection)command.Connection!,(NpgsqlTransaction)command.Transaction!);
                await fault.ExecuteNonQueryAsync();
            }
            commit.Armed=true;
        };
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>owner.CreateAsync(f.Warehouse,f.Command))).Message);
        Assert.Equal(2,attempts);
        hook.Before=null;
        var recovered=await owner.OperationAsync(f.Warehouse,f.Command.OperationId);
        Assert.Equal("COMMITTED",recovered.State);
        Assert.Equal(recovered.Result,await owner.CreateAsync(f.Warehouse,f.Command));
        Assert.Equal(409,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>owner.CreateAsync(f.Warehouse,
            f.Command with{LocationName="另一个意图"}))).Status);
        Assert.Single(await owner.ListAsync(f.Warehouse));
        Assert.Equal("2",(await owner.ContextAsync(f.Warehouse)).HierarchyRevision);
    }

    [CurrentPermissionPostgresFact]
    public async Task LocationInitialization_HTTP_original_scope_shrink_restore_returns_byte_identical_not_found_and_full_receipt()
    {
        await using var h=await Seed();
        var f=await LocationDraftSetup(h);
        await using var host=await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!);
        var cookies=await Login(host,h);
        var root=$"api/wms/warehouses/{f.Warehouse:D}/location-drafts-v1";
        using var ctx=await host.Send(OperationsRequest(cookies,HttpMethod.Get,root+"/creation-context"));
        using var document=JsonDocument.Parse(await ctx.Content.ReadAsByteArrayAsync());
        var command=f.Command with {AuthorityVersion=document.RootElement.GetProperty("data").GetProperty("creation").GetProperty("authorityVersion").GetString()!};
        using var created=await host.Send(OperationsRequest(cookies,HttpMethod.Post,root,command));
        Assert.Equal(HttpStatusCode.OK,created.StatusCode);
        async Task<(HttpStatusCode Status,string Body)> Get(string locator)
        {
            using var response=await host.Send(OperationsRequest(cookies,HttpMethod.Get,root+"/"+locator));
            return(response.StatusCode,await response.Content.ReadAsStringAsync());
        }
        var key="operations/"+command.OperationId.ToString("D").ToUpperInvariant();
        var baseline=await Get(key);
        Assert.Equal(HttpStatusCode.OK,baseline.Status);
        var absent=await Get("operations/"+Guid.NewGuid());
        Assert.Equal(HttpStatusCode.NotFound,absent.Status);
        await h.Db.Sys_RoleDataScopes.Where(x=>x.RoleId==72 && x.ResourceKey=="wms-location").ExecuteUpdateAsync(s=>s.SetProperty(x=>x.ScopeType,4));
        Assert.Equal(absent,await Get(key));
        Assert.Equal(absent,await Get("operations/"+Guid.NewGuid()));
        using(var retry=await host.Send(OperationsRequest(cookies,HttpMethod.Post,root,command)))
            Assert.Equal(absent,(retry.StatusCode,await retry.Content.ReadAsStringAsync()));
        await h.Db.Sys_RoleDataScopes.Where(x=>x.RoleId==72 && x.ResourceKey=="wms-location").ExecuteUpdateAsync(s=>s.SetProperty(x=>x.ScopeType,5));
        Assert.Equal(baseline,await Get(key));
        await RevokeTransferAction(h,"space-site","query");
        Assert.Equal(absent,await Get(key));
        Assert.Equal(absent,await Get("operations/"+Guid.NewGuid()));
        await EngineeringAction(h,"space-site","query");
        Assert.Equal(baseline,await Get(key));
        await RevokeTransferAction(h,"wms-location","query");
        Assert.Equal(absent,await Get(key));
        await EngineeringAction(h,"wms-location","query");
        Assert.Equal(baseline,await Get(key));
        await using var foreign=await Seed();
        await GrantMaster(foreign);
        var foreignCookies=await Login(host,foreign);
        foreach(var locator in new[]{key,"operations/"+Guid.NewGuid()})
        {
            using var denied=await host.Send(OperationsRequest(foreignCookies,HttpMethod.Get,root+"/"+locator));
            Assert.Equal(absent,(denied.StatusCode,await denied.Content.ReadAsStringAsync()));
        }
        await File.WriteAllTextAsync(Path.Combine(Environment.GetEnvironmentVariable("CP6_PERMISSION_PG_ROOT")!,"original-disclosure.json"),
            JsonSerializer.Serialize(new { missing=absent.Body,recovered=baseline.Body,
                equalCases=new[]{"地点撤权","库位零范围","操作撤权","跨租户","同键重交"},matched=true }));
    }
}
