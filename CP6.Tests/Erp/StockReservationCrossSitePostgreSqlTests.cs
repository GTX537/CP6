using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using static CP6.Core.Services.Wms.Reservations.RsvRules;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static async Task<StockPostingPlaceAuthorityV1> OtherSite(Harness h)
    {
        var site=Guid.NewGuid();
        var warehouse=new CP6.Entity.DomainModels.Wms.Warehouse {WarehouseCd="C1-W",WarehouseName="跨站仓",AllowNegative=true};
        var location=new CP6.Entity.DomainModels.Wms.Location {WarehouseCd="C1-W",LocationCd="C1-B",AreaCd="A",LocationName="跨站空位"};
        h.Db.Space_Sites.Add(new(){Id=site,SiteCode="C1-B",SiteName="目标站"});
        h.Db.Warehouses.Add(warehouse);
        h.Db.Locations.Add(location);
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        return new(warehouse.Id,location.Id,site,SimulatedReservationAuthority.Proof("target"));
    }

    private async Task<StockReservationPoolV1> ReadSite(Harness h,StockReservationDomainV1 domain)
    {
        await using var db=server.Context(new TenantContext {CurrentTenantId=h.Tenant});
        return await FormalRmaAuthority(h with {Db=db}).ExecuteAsync(OperationsOwnerV1.Stock,"query",false,
            (actor,t)=>StockReservationPoolV1.Capture(db,actor,domain,t),default);
    }

    private sealed record SiteMove(Wp1007Fixture Fixture,ReturnStockDimensionsV1 Birth,
        StockPostingPlaceAuthorityV1 Here,StockPostingPlaceAuthorityV1 There)
    {
        internal StockReservationDomainV1 A=>StockReservationDomainV1.From(Birth);
        internal StockReservationDomainV1 B=>A with {SiteId=There.Site};
        internal Guid Root=>Fixture.Spans.Single().RootId;

        internal async Task<ReturnStockResponseV1> Move(string start="0",string end="20",bool back=false,
            Func<OperationsAccessV1,CancellationToken,Task>? beforeCommit=null)
        {
            var h=Fixture.H;
            var (from,to)=back?(There,Here):(Here,There);
            var source=new SimulatedQuantitySource();
            var id=Guid.NewGuid();
            var lineId=id.ToString("D");
            FulfilmentRefV1 Ref(string n)=>SimulatedDisposition.Reference(source.Producer,lineId+"/"+n);
            var wire=new ReturnStockWireSourceV1(source.Producer,"APPROVED",lineId,"1",lineId,"1");
            var amount=Text(Qty(end)-Qty(start));
            var unit=Birth.BaseUomRef;
            var allowance=Ref("allowance");
            var use=new ReturnStockUseV1("MOVE",Birth.OriginPurposeRef,null,null);
            var line=new {clientLineKey=lineId,inputQuantity=amount,sourceUse=new ReturnStockSourceUseV1(wire,allowance,unit,null),
                sourcePlace=new ReturnStockPlaceV1("LOCATION",from.Warehouse,from.Location),
                destination=new ReturnStockPlaceV1("LOCATION",to.Warehouse,to.Location),
                spans=new[]{new ReturnStockSpanV1(Root,start,end)},retainedClaimIds=Array.Empty<Guid>()};
            var part=new ReturnStockPartV1(lineId,wire,new(source.Producer,lineId,"MOVE"),amount,unit,amount,unit,
                allowance,StockPostingBusinessV1.Line(line));
            var manifest=new ReturnStockManifestV1("STK-SOURCE-EXECUTION-1",wire,"MOVE","MOVE",DateTimeOffset.UnixEpoch,
                [part],Ref("decision"),Fixture.Authority.Scope);
            var rows=await h.Db.Stocks.AsNoTracking().Where(x=>x.LotNo=="SIM-LOT").ToArrayAsync();
            var initial=rows.Single(x=>x.Id==Fixture.Rows.Single());
            var expected=new List<ReturnStockPoolVersionV1>();
            foreach(var row in rows)
            {
                var version=await h.Db.Database.SqlQuery<long>($"""
                    SELECT max(sequence) AS "Value" FROM cp6_stock_return_v1.movement_sequences
                    WHERE tenant_id={h.Tenant} AND pool_id={row.Id}
                    """).SingleAsync();
                expected.Add(new(row.Id,version.ToString(CultureInfo.InvariantCulture)));
            }
            var request=new ReturnStockPlanRequestV1(wire,Ref("manifest") with {Digest=RmaFormalStoreV1.Digest(manifest)},
                manifest.OccurredAt,use,expected.ToArray(),Element(new {kind="MOVE",lines=new[]{line}}),"隔离跨站回读");
            var intent=new ReturnStockPlanRefV1(id,"1",RmaFormalStoreV1.Digest(request));
            source.Plans.Add(id,new(new(h.Tenant,h.User,ScopeEnvironment,"DEMO",null!,await BirthSandbox(Fixture)),
                intent,new(source.Producer,lineId),manifest,request,Ref("decision"),
                [new(lineId,Birth,initial.ProductCd,initial.LotNo,initial.OwnerCd,allowance,unit,amount,use,
                    Ref("purpose"),Ref("quality"),"RELEASED",null,null,[],[from,to])],new Dictionary<FulfilmentRefV1,StockPostingConversionV1>()));
            var owner=FormalRmaAuthority(h);
            var stock=new StockMovementService(h.Db,new WmsSequenceService(h.Db),owner:owner);
            var result=await owner.ExecuteAsync(OperationsOwnerV1.Stock,"query",true,async (actor,t)=>{
                var posted=await stock.PostSourceWithinOwnerAsync(actor,source,intent,id,t);
                if(beforeCommit!=null)await beforeCommit(actor,t);
                return posted;
            },default);
            Assert.Equal("SUCCEEDED",result.Status);
            Assert.Equal(2,result.Result!.RelatedMovementIds.Length);
            return result;
        }
    }

    private async Task<SiteMove> SiteSetup(Harness h,bool local=false)
    {
        var f=await ReservationSetup(h,"100",singleRoot:true);
        var origin=Assert.Single((await ReadSite(h,f.Authority.Source.Dimensions)).Members);
        var here=new StockPostingPlaceAuthorityV1(origin.WarehouseId,origin.LocationId,origin.Dimensions.SiteId,
            SimulatedReservationAuthority.Proof("source"));
        var there=local ? here with {Location=await h.Db.Locations.Where(x=>x.WarehouseCd=="W01" && x.LocationCd=="R7-B")
            .Select(x=>x.Id).SingleAsync()} : await OtherSite(h);
        return new(f,origin.Dimensions,here,there);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1060C1_CrossSiteCommittedPoolReadsBothSites()
    {
        await using var h=await Seed();
        var move=await SiteSetup(h);
        Assert.Empty((await ReadSite(h,move.B)).Members);
        var result=await move.Move();
        var rows=await h.Db.Stocks.AsNoTracking().Where(x=>x.LotNo=="SIM-LOT").ToArrayAsync();
        Assert.Equal(2,rows.Length);
        var a=rows.Single(x=>x.Id==move.Fixture.Rows.Single());
        var b=rows.Single(x=>x.Id!=a.Id);
        Assert.Equal((80m,20m),(a.PhysicalQty,b.PhysicalQty));
        Assert.Equal(move.Here.Site,await h.Db.Database.SqlQuery<Guid>($"""
            SELECT origin_site AS "Value" FROM cp6_stock_posting_v1.root_identities
            WHERE tenant_id={h.Tenant} AND root_id={move.Root}
            """).SingleAsync());
        var target=move.Birth with {SiteId=move.B.SiteId};
        var digests=await h.Db.Database.SqlQuery<string>($"""
            SELECT w.dimension_digest AS "Value" FROM cp6_stock_posting_v1.legs l
            JOIN cp6_stock_posting_v1.pool_writes w USING(tenant_id,movement_id)
            JOIN cp6_stock_posting_v1.root_legs r USING(tenant_id,terminal_owner,terminal_id,line_key,ordinal)
            WHERE l.tenant_id={h.Tenant} AND l.terminal_id={result.OperationId} AND r.root_id={move.Root}
            ORDER BY l.ordinal
            """).ToArrayAsync();
        Assert.Equal(new[]{StockPostingPoolWriterV1.DimensionKey(move.Birth),StockPostingPoolWriterV1.DimensionKey(target)},digests);
        var destination=await ReadSite(h,move.B);
        StockReservationPoolV1? source=null;
        var error=await Record.ExceptionAsync(async ()=>{source=await ReadSite(h,move.A);});
        Assert.True(error==null && destination.Members.Length==1,
            $"已提交 {result.OperationId}，根 {move.Root}，甲 {a.Id} 80，乙 {b.Id} 20，摘要 {string.Join("/",digests)}，乙成员 {destination.Members.Length}，甲 {error}");
        var first=Assert.Single(source!.Members);
        var last=Assert.Single(destination.Members);
        Assert.Equal((a.Id,move.Birth,move.Root),(first.RowId,first.Dimensions,Assert.Single(first.Roots)));
        Assert.Equal((b.Id,target,move.Root),(last.RowId,last.Dimensions,Assert.Single(last.Roots)));
        Assert.Equal(result.Result!.PoolVersions.Single(x=>x.PoolId==a.Id).Revision,first.Revision);
        Assert.Equal(result.Result.PoolVersions.Single(x=>x.PoolId==b.Id).Revision,last.Revision);
        Assert.Equal((first.Revision,last.Revision),(source.Version.Revision,destination.Version.Revision));
        Assert.NotEqual(source.Version.PoolId,destination.Version.PoolId);
        var returned=(await move.Move("0","8",back:true)).Result!.PoolVersions;
        Assert.Equal(returned.Single(x=>x.PoolId==a.Id).Revision,Assert.Single((await ReadSite(h,move.A)).Members).Revision);
        Assert.Equal(returned.Single(x=>x.PoolId==b.Id).Revision,Assert.Single((await ReadSite(h,move.B)).Members).Revision);
        Assert.Equal(88m,(await h.Db.Stocks.AsNoTracking().SingleAsync(x=>x.Id==a.Id)).PhysicalQty);
        Assert.Equal(12m,(await h.Db.Stocks.AsNoTracking().SingleAsync(x=>x.Id==b.Id)).PhysicalQty);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1060C1_same_site_two_rows_keep_sequence_and_identity()
    {
        await using var h=await Seed();
        var move=await SiteSetup(h,local:true);
        var result=await move.Move();
        var pool=await ReadSite(h,move.A);
        Assert.Equal(2,pool.Members.Length);
        Assert.All(pool.Members,row=>Assert.Equal((move.Birth,move.Root),(row.Dimensions,Assert.Single(row.Roots))));
        Assert.Equal(result.Result!.PoolVersions.Sum(x=>long.Parse(x.Revision,CultureInfo.InvariantCulture)),
            long.Parse(pool.Version.Revision,CultureInfo.InvariantCulture));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1060C1_claims_follow_selected_spans_and_original_roster_is_immutable()
    {
        await using var h=await Seed();
        var target=await OtherSite(h);
        var move=await GroupSetup(h,registeredTransfer:true,target:target);
        var roster=await RosterSetup(move.A,move);
        var signed=await roster.Sign();
        var f=roster.Live.F;
        var first=await f.Call("use",move.Inputs[0]);
        var second=await f.Call("use",move.Inputs[1]);
        var batch=move.Batch(first,second);
        var ready=await f.Call("usePrepare",batch);
        Assert.Equal(ready.GetProperty("groupDigest").GetString(),(await f.Call("useProtect",batch)).GetProperty("groupDigest").GetString());
        SourceUnknown(move);
        var result=await PostRosterMove(roster,move);
        Assert.Equal(6,result.Result!.RelatedMovementIds.Length);
        var rows=await h.Db.Stocks.AsNoTracking().Where(x=>x.LotNo=="SIM-LOT").ToArrayAsync();
        var destination=rows.Single(x=>x.WarehouseCd=="C1-W");
        Assert.Equal((15m,15m),(destination.PhysicalQty,destination.AllocatedQty));
        Assert.Equal((15m,15m),(rows.Sum(x=>x.PhysicalQty),rows.Sum(x=>x.AllocatedQty)));
        var origin=f.Authority.Source.Dimensions;
        var b=Assert.Single((await ReadSite(h,origin with {SiteId=target.Site})).Members);
        Assert.Equal(destination.Id,b.RowId);
        Assert.Equal(f.Spans.Select(x=>x.RootId).Order(),b.Roots);
        var a=await ReadSite(h,origin);
        Assert.Equal(f.Rows.Order(),a.Members.Select(x=>x.RowId).Order());
        await using var db=server.Context(new TenantContext {CurrentTenantId=h.Tenant});
        var after=roster.At(db);
        Assert.Equal(FormalJson(signed),FormalJson(await after.Registry.Read(move.A.Request,signed.Command)));
        Assert.DoesNotContain(b.RowId,signed.Proof.Rows);
        Assert.NotEqual(signed.Proof.Domain,(origin with {SiteId=target.Site}).PoolId(h.Tenant));
        foreach(var input in move.Inputs)
        foreach(var leg in input.Legs)
        foreach(var span in leg.Spans)
        {
            var located=Assert.Single(await StockControlRangesV1.Located(db,span,default));
            Assert.Equal((b.RowId,Size(span)),(located.Key,located.Value));
            var slices=await StockControlRangesV1.Read(db,span,default);
            Assert.NotEmpty(slices);
            Assert.All(slices,s=>Assert.Equal(new StockControlBindingV1(input.ClaimId,leg.BindingId,"ALLOCATED"),Assert.Single(s.Current)));
        }
        Assert.Equal(first.GetProperty("useId").GetGuid(),(await after.Fixture.Call("useRead",id:first.GetProperty("useId").GetGuid()))
            .GetProperty("useId").GetGuid());
        // 原请求只覆盖甲仓，不能借旧授权披露乙仓的当前位置。
        await RsvError("RESERVATION_NOT_FOUND",()=>after.Fixture.Call("reservation",id:move.A.Reservation));
    }

    // 只替换读侧的隔离投影，写入、触发器及不可变原件保持原样。
    private sealed class PoolReadProbe : DbCommandInterceptor
    {
        internal string? Cut;
        internal string? Table;
        internal int Hits;

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData,InterceptionResult<DbDataReader> result,CancellationToken cancellationToken=default)
        {
            if(Cut!=null && command.CommandText.Contains("pg_current_snapshot()::text",StringComparison.Ordinal))
            {
                var value=command.CreateParameter();
                value.ParameterName="saved_snapshot";
                value.Value=Cut;
                command.Parameters.Add(value);
                command.CommandText=command.CommandText.Replace("pg_current_snapshot()::text","@saved_snapshot::text",StringComparison.Ordinal);
                Hits++;
            }
            if(Table!=null && command.CommandText.Contains("cp6_stock_posting_v1."+Table,StringComparison.Ordinal))
            {
                command.CommandText=command.CommandText.Replace("cp6_stock_posting_v1."+Table,"pg_temp.site_fixture",StringComparison.Ordinal);
                Hits++;
            }
            return base.ReaderExecutingAsync(command,eventData,result,cancellationToken);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1060C1_probe_own_post_and_late_commit_are_outside_the_cut()
    {
        await using var h=await Seed();
        var move=await SiteSetup(h);
        var probe=new PoolReadProbe();
        await using var peer=server.Context(new TenantContext {CurrentTenantId=h.Tenant},null,probe);
        await move.Move(beforeCommit:async (actor,t)=>{
            Assert.Empty((await StockReservationPoolV1.Capture(h.Db,actor,move.B,t)).Members);
            probe.Cut=await peer.Database.SqlQueryRaw<string>("""SELECT pg_current_snapshot()::text AS "Value" """).SingleAsync(t);
        });
        // 读 Owner 的图锁会排斥实物写者。只回放第二连接在提交之前签发的真实快照。
        var prior=await FormalRmaAuthority(h with {Db=peer}).ExecuteAsync(OperationsOwnerV1.Stock,"query",false,
            (actor,t)=>StockReservationPoolV1.Capture(peer,actor,move.B,t),default);
        Assert.Equal(1,probe.Hits);
        Assert.Empty(prior.Members);
        Assert.Single((await ReadSite(h,move.B)).Members);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1060R3_incoming_row_checks_other_digests_only_at_the_committed_cut()
    {
        await using var h=await Seed();
        var move=await SiteSetup(h);
        await move.Move();
        var target=Assert.Single((await ReadSite(h,move.B)).Members);
        var probe=new PoolReadProbe();
        await using var peer=server.Context(new TenantContext {CurrentTenantId=h.Tenant},null,probe);
        var returned=await move.Move("0","8",back:true,beforeCommit:async (_,t)=>{
            probe.Cut=await peer.Database.SqlQueryRaw<string>("""SELECT pg_current_snapshot()::text AS "Value" """).SingleAsync(t);
        });
        var owner=FormalRmaAuthority(h with {Db=peer});
        Task<StockReservationPoolV1> Read()=>owner.ExecuteAsync(OperationsOwnerV1.Stock,"query",false,async (actor,t)=>{
            probe.Table=null;
            await peer.Database.ExecuteSqlInterpolatedAsync($"""
                CREATE TEMP TABLE site_fixture ON COMMIT DROP AS
                SELECT * FROM cp6_stock_posting_v1.pool_writes WHERE tenant_id={h.Tenant};
                UPDATE site_fixture SET dimension_digest=repeat('0',64)
                WHERE pool_id={target.RowId} AND original_id={returned.OperationId}
                """,t);
            probe.Table="pool_writes";
            return await StockReservationPoolV1.Capture(peer,actor,move.B,t);
        },default);

        // 移入已提交，回程在旧切点仍在途。换到当前切点，不能只核命中本站摘要的那次移入。
        Assert.NotNull(probe.Cut);
        Assert.Equal(move.Root,Assert.Single(Assert.Single((await Read()).Members).Roots));
        probe.Cut=null;
        var error=await Assert.ThrowsAsync<OrderPriceCorrectionException>(Read);
        Assert.Equal((409,"STOCK_POOL_DIMENSION_CONFLICT"),(error.Status,error.Message));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1060C1_probe_ordinary_member_reads_both_then_loses_only_target()
    {
        await using var h=await Seed();
        var move=await SiteSetup(h);
        await move.Move();
        await using var db=server.Context(new TenantContext {CurrentTenantId=h.Tenant});
        await db.Database.OpenConnectionAsync();
        var (business,masters)=OperationsOwnerV1.GraphTableNames(db,OperationsOwnerV1.Stock);
        var suffix=Guid.NewGuid().ToString("N");
        var group="pool_read_"+suffix;
        var member="pool_member_"+suffix;
        await using var setup=new NpgsqlCommand($"""
            CREATE ROLE {group} NOLOGIN;
            CREATE ROLE {member} NOLOGIN;
            GRANT {group} TO {member};
            DO $setup$
            DECLARE s text;
            BEGIN
              FOR s IN SELECT nspname FROM pg_namespace WHERE nspname LIKE 'cp6_%' OR nspname='public' LOOP
                EXECUTE format('GRANT USAGE ON SCHEMA %I TO {group}',s);
                IF s<>'cp6_stock_posting_v1' THEN
                  EXECUTE format('GRANT SELECT ON ALL TABLES IN SCHEMA %I TO {group}',s);
                END IF;
                EXECUTE format('GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA %I TO {group}',s);
              END LOOP;
            END $setup$;
            GRANT SELECT ON cp6_stock_posting_v1.root_identities,cp6_stock_posting_v1.root_legs,
              cp6_stock_posting_v1.legs,cp6_stock_posting_v1.executions,cp6_stock_posting_v1.pool_writes,
              cp6_stock_posting_v1.action_results,cp6_stock_posting_v1.results TO {group};
            GRANT UPDATE ON {string.Join(",",business.Concat(masters).Distinct())},
              cp6_platform_admin_guard_v1.root,cp6_scope_authorization_v1.fences TO {group};
            SET ROLE {member};
            """,(NpgsqlConnection)db.Database.GetDbConnection());
        await setup.ExecuteNonQueryAsync();
        try
        {
            Assert.True(await db.Database.SqlQueryRaw<bool>("""
                SELECT NOT rolsuper AND NOT rolbypassrls AND NOT rolcreaterole AND
                  NOT has_table_privilege('cp6_stock_posting_v1.results','INSERT') AS "Value"
                FROM pg_roles WHERE rolname=current_user
                """).SingleAsync());
            var owner=FormalRmaAuthority(h with {Db=db});
            foreach(var domain in new[]{move.A,move.B})
            {
                var pool=await owner.ExecuteAsync(OperationsOwnerV1.Stock,"query",false,
                    (actor,t)=>StockReservationPoolV1.Capture(db,actor,domain,t),default);
                Assert.Equal(move.Root,Assert.Single(Assert.Single(pool.Members).Roots));
            }
            Assert.Equal(member,await db.Database.SqlQueryRaw<string>("""SELECT current_user::text AS "Value" """).SingleAsync());
        }
        finally {await db.Database.ExecuteSqlRawAsync("RESET ROLE");}
        var changed=await h.Db.WmsRoleScopes.Where(x=>x.RoleId==72 && x.WarehouseCd=="*")
            .ExecuteUpdateAsync(s=>s.SetProperty(x=>x.WarehouseCd,"W01"));
        Assert.True(changed>0);
        Assert.Single((await ReadSite(h,move.A)).Members);
        var hidden=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>ReadSite(h,move.B));
        Assert.Equal((404,"STOCK_ORIGINAL_NOT_FOUND"),(hidden.Status,hidden.Message));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1060C1_probe_bad_digest_at_birth_and_invalid_target_evidence()
    {
        await using var h=await Seed();
        var move=await SiteSetup(h);
        var posted=await move.Move();
        var probe=new PoolReadProbe();
        await using var db=server.Context(new TenantContext {CurrentTenantId=h.Tenant},null,probe);
        var owner=FormalRmaAuthority(h with {Db=db});
        foreach(var fault in new[]{"digest","lot","site","missing","duplicate","absent","wrongLine","wrongLocation","product"})
        {
            probe.Hits=0;
            var error=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>owner.ExecuteAsync(
                OperationsOwnerV1.Stock,"query",false,async (actor,t)=>{
                    if(fault is "digest" or "lot")
                    {
                        await db.Database.ExecuteSqlInterpolatedAsync($"""
                            CREATE TEMP TABLE site_fixture ON COMMIT DROP AS
                            SELECT * FROM cp6_stock_posting_v1.pool_writes WHERE tenant_id={h.Tenant};
                            UPDATE site_fixture SET
                              dimension_digest=CASE WHEN {fault}='digest' THEN repeat('0',64) ELSE dimension_digest END,
                              lot=CASE WHEN {fault}='lot' THEN 'WRONG' ELSE lot END
                            WHERE original_id={posted.OperationId} AND warehouse='C1-W'
                            """,t);
                        probe.Table="pool_writes";
                    }
                    else
                    {
                        await db.Database.ExecuteSqlInterpolatedAsync($"""
                            CREATE TEMP TABLE site_fixture ON COMMIT DROP AS
                            SELECT * FROM cp6_stock_posting_v1.results WHERE tenant_id={h.Tenant}
                              AND ({fault}<>'missing' OR terminal_id<>{posted.OperationId});
                            UPDATE site_fixture SET original_intent=convert_to((
                              SELECT CASE {fault}
                                WHEN 'site' THEN jsonb_set(j,ARRAY['lines','0','places','1','site'],to_jsonb({move.A.SiteId}::uuid))
                                WHEN 'duplicate' THEN jsonb_set(j,ARRAY['lines','0','places'],(j#>ARRAY['lines','0','places'])||jsonb_build_array(j#>ARRAY['lines','0','places','1']))
                                WHEN 'absent' THEN j#- ARRAY['lines','0','places','1']
                                WHEN 'wrongLine' THEN jsonb_set(j,ARRAY['lines','0','lineKey'],'"other"')
                                WHEN 'product' THEN jsonb_set(j,ARRAY['lines','0','productCode'],'"UNRELATED"')
                                ELSE jsonb_set(j,ARRAY['lines','0','places','1','location'],to_jsonb({move.Here.Location}::uuid)) END
                              FROM (SELECT convert_from(original_intent,'UTF8')::jsonb j) doc)::text,'UTF8')
                            WHERE terminal_id={posted.OperationId}
                            """,t);
                        probe.Table="results";
                    }
                    if(fault=="digest")
                    {
                        // 异站摘要失真时，目标站没有这笔库存。出生站仍须核对地点和写入摘要。
                        Assert.Empty((await StockReservationPoolV1.Capture(db,actor,move.B,t)).Members);
                        return await StockReservationPoolV1.Capture(db,actor,move.A,t);
                    }
                    return await StockReservationPoolV1.Capture(db,actor,move.B,t);
                },default));
            probe.Table=null;
            Assert.True(probe.Hits>0,fault);
            Assert.Equal((409,"STOCK_POOL_DIMENSION_CONFLICT"),(error.Status,error.Message));
        }
    }
}
