using CP6.Core.Services.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Cap = CP6.Core.Services.Wms.CapacityOccupancyStoreV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP1059_forward_preserves_every_original_acl_trigger_and_old_replay()
    {
        var name=await server.CreateIsolatedDatabaseAsync("20261223060000_SpaceTargetAdoptionV1");
        await using var h=await SeedForDatabase(name);
        var db=h.Db;
        var d=Mass(Guid.NewGuid(),Guid.NewGuid());
        var space=new Cap.Space(ScopeEnvironment,"SIMULATION",Guid.NewGuid());
        var share=Opening(new(Guid.NewGuid(),"0","10"),new("EA","1"),1);
        var condition=new Cap.Condition("0","10.00000000",GroupRef("WMS-MASTER-01"));
        var op=new Cap.Operation("WMS-STOCK-01","original");
        string original;
        await using(var tx=await db.Database.BeginTransactionAsync())
        {
            var store=await Cap.Open(db,space,[d]);
            original=await store.Register(op,d,share,condition);
            await store.BindAlias(new("IN","alias"),d,share.Key,new("IN","same",GroupRef("IN")),condition with {ExpectedRevision="1"});
            await store.Release(new("WMS-STOCK-01","out"),d,share.Key,new("1.00000000","2.00000000"),
                GroupRef("WMS-STOCK-01"),condition with {ExpectedRevision="2"});
            await tx.CommitAsync();
        }
        Task<string[]> Originals()=>db.Database.SqlQueryRaw<string>("""
            SELECT encode(sha256(convert_to(to_jsonb(d)::text,'UTF8')),'hex') AS "Value" FROM cp6_capacity_v1.domains d
            UNION ALL SELECT encode(sha256(convert_to(to_jsonb(o)::text,'UTF8')),'hex') FROM cp6_capacity_v1.operations o
            UNION ALL SELECT encode(sha256(convert_to(to_jsonb(s)::text,'UTF8')),'hex') FROM cp6_capacity_v1.shares s
            UNION ALL SELECT encode(sha256(convert_to(to_jsonb(a)::text,'UTF8')),'hex') FROM cp6_capacity_v1.aliases a
            UNION ALL SELECT encode(sha256(convert_to(to_jsonb(r)::text,'UTF8')),'hex') FROM cp6_capacity_v1.used_ranges r
            """).Order().ToArrayAsync();
        Task<string[]> Access()=>db.Database.SqlQueryRaw<string>("""
            SELECT concat_ws('/',relname,relowner,relacl) AS "Value" FROM pg_class
            WHERE relnamespace='cp6_capacity_v1'::regnamespace AND relkind='r'
            UNION ALL SELECT concat_ws('/',proname,proowner,proacl) FROM pg_proc WHERE pronamespace='cp6_capacity_v1'::regnamespace
            UNION ALL SELECT concat_ws('/',tgrelid,tgenabled,pg_get_triggerdef(oid)) FROM pg_trigger
            WHERE NOT tgisinternal AND tgrelid IN (SELECT oid FROM pg_class WHERE relnamespace='cp6_capacity_v1'::regnamespace)
            """).Order().ToArrayAsync();
        Task<string> Primary()=>db.Database.SqlQueryRaw<string>("""
            SELECT pg_get_constraintdef(oid) AS "Value" FROM pg_constraint
            WHERE conrelid='cp6_capacity_v1.used_ranges'::regclass AND contype='p'
            """).SingleAsync();
        var originals=await Originals();
        Assert.True(originals.Length>=7);
        var acl=await Access();
        var pk=await Primary();
        Assert.EndsWith("share_key, operation_key)",pk);
        await db.GetService<IMigrator>().MigrateAsync();
        Assert.Equal(pk[..^1]+", range_from)",await Primary());
        Assert.Equal(originals,await Originals());
        Assert.Equal(acl,await Access());
        output.WriteLine($"旧原件逐份相等 {originals.Length}，表和函数直接权限及触发器相等 {acl.Length}");
        await using var next=await db.Database.BeginTransactionAsync();
        var reader=await Cap.Open(db,space,[d]);
        Assert.Equal(original,await reader.Register(op,d,share,condition));
        Assert.Equal("3",(await reader.Read(d)).Revision);
        var error=await Assert.ThrowsAsync<InvalidOperationException>(()=>reader.Release(new("WMS-STOCK-01","overlap"),d,
            share.Key,new("0.00000000","2.00000000"),GroupRef("WMS-STOCK-01"),condition with {ExpectedRevision="3"}));
        Assert.Equal("CAPACITY_SHARE_RANGE_ALREADY_USED",error.Message);
        await next.CommitAsync();
    }
}
