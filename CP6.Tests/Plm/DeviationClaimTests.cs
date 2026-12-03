using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wf;
using CP6.Entity.DomainModels.Plm;
using CP6.Entity.DomainModels.Wf;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Plm;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private const string BeforeDeviationClaim = "20261201130000_ReleaseReservations";
    private static DeviationClaimService Claims(Harness h, ReservationFixture f) =>
        new(h.Db, DevAuthority(h), ScopeFence(h), DevOwner(h), Reservations(h,f), f.Clock);

    private static async Task EnableClaims(Harness h)
    {
        foreach (var action in new[] { "query","propose","engineering","quality","meter","decide","stop","claim" })
            await EngineeringAction(h, DevResource, action);
        h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = DevResource, ScopeType = 5 });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
    }

    private static async Task<(Guid Id, DeviationProposal Proposal)> ClaimPolicy(Harness h, ReservationFixture f,
        ReleaseUseMeter limit, string profile, string total, bool legacy = false, string used = "0", string? position = null,
        Guid? applicant = null)
    {
        var frozen = await Baselines(h,f.Files).ReadAsync(f.Request.Baseline.Id);
        var rev = frozen.Original.Command.Revision;
        var scope = new DeviationScope(rev.Id,rev.Version,rev.Digest,position ?? profile,
            DeviationClaimRules.Pin(f.Scope.Baseline),DeviationClaimRules.Pin(f.Scope.Site),
            DeviationClaimRules.Pin(f.Signed.Snapshot!.Configuration),limit.ObjectScope,f.Scope.Purpose);
        var p = new DeviationProposal("原偏离申请","DEVIATION",scope,"限定本批次发生的偏离",null,null,null,
            f.Scope.From,f.Scope.Until,new(profile,"本批次首次实际应用 " + profile,limit.Unit,profile == "DEVIATING_MATERIAL_INPUT" ? 3 : 0,
                "原批次及实物谱系","CUMULATIVE",h.User),total,"保留逐项核验",false,
            legacy ? null : new(limit.Profile,limit.OccurrenceId,limit.Boundary));
        var id = Guid.NewGuid();
        await DevSend(DevOwner(applicant.HasValue ? DecisionActor(h,applicant.Value) : h),id,0,"PROPOSE",p);
        await DevSend(DevOwner(h),id,1,"OPENING",opening:new(used,"0","覆盖全部原范围","1"));
        await AcceptClaimPolicy(h,f,id,2);
        return (id,p);
    }

    private static async Task AcceptClaimPolicy(Harness h, ReservationFixture f, Guid id, int version)
    {
        var engineering = DevOwner(DecisionActor(h,f.Signed.Snapshot!.PolicyActor!.Value));
        var quality = DevOwner(DecisionActor(h,f.Signed.Snapshot.Signer!.Value));
        var yes = new DeviationOpinion("SUPPORTED","本范围的专业原件","1");
        await DevSend(engineering,id,version,"ENGINEERING",opinion:yes);
        await DevSend(quality,id,version+1,"QUALITY",opinion:yes);
        await DevSend(quality,id,version+2,"ACCEPT");
    }

    private async Task<ReservationFixture> AnotherPermit(Harness h, ReservationFixture f)
    {
        var id = Guid.NewGuid();
        var r = f.Request;
        var issued = await Baselines(h,f.Files).RequestReleaseAsync(new(id,r.Baseline,r.TechnicalManifestDigest,r.Purpose,[r.Site]));
        var s = f.Scope with { DispatchId = id, DispatchDigest = issued.DispatchDigest, Meter = f.Scope.Meter with { Maximum="20" },
            AdditionalMeters = f.Scope.AdditionalMeters!.Select(m => m with { Maximum="20" }).ToArray() };
        var permits = PermitOwner(h,f.Files,f.Clock);
        await permits.Command(new(Guid.NewGuid(),id,0,"APPLY","第二份真实委托",s),default);
        await PermitOwner(DecisionActor(h,f.Signed.Snapshot!.PolicyActor!.Value),f.Files,f.Clock)
            .Command(new(Guid.NewGuid(),id,1,"POLICY","申请份额与原事件可观察",Policy:UsePolicy(ReleaseUsePolicy.Required(s.Purpose),s)),default);
        await PermitOwner(DecisionActor(h,f.Signed.Snapshot.Signer!.Value),f.Files,f.Clock)
            .Command(new(Guid.NewGuid(),id,2,"SIGN","独立签署"),default);
        return f with { Scope=s, Signed=await permits.Read(id,3,default), Request=r with { DispatchId=id, DispatchDigest=issued.DispatchDigest } };
    }

    private static async Task<(ExecutionIntentIdentity Intent, ReleaseReservationReceipt Rel)> ReserveForClaim(
        Harness h, ReservationFixture f, string key, int from, int count, string kg, string occurrences = "1")
    {
        var request = f.Request with { ExecutionRequestKey=key, ScopeFrom=from.ToString(), ScopeTo=(from+count).ToString() };
        var intent = (await ExecutionOwner(h).RegisterAsync(ExecutionBytes(request),default)).Original!.Identity;
        var body = new ReleaseReservationCommand(intent,f.Signed.Authorization!,f.Signed.Snapshot!.PolicyActor!.Value,
            [f.Scope.Meter with { Maximum=count.ToString() }, f.Scope.AdditionalMeters![0] with { Maximum=kg },
             f.Scope.AdditionalMeters[1] with { Maximum=occurrences }]);
        var rel = Reservations(h,f);
        var bytes = ReservationBytes(body);
        await rel.BindAsync(bytes,default);
        return (intent,(await rel.ReserveAsync(bytes,default)).Receipt!);
    }

    private static byte[] ClaimBytes(DeviationClaimCommand command) => JsonSerializer.SerializeToUtf8Bytes(command,JsonSerializerOptions.Web);

    private static Task GrantClaimSources(Harness h, string role) => h.Db.Database.ExecuteSqlRawAsync($"""
        GRANT SELECT(tenant_id,scope_id,creator_id,source_id,position_key) ON cp6_main_owner_v1.deviation_scopes TO {role};
        GRANT SELECT(tenant_id,scope_id,version,snapshot) ON cp6_main_owner_v1.deviation_versions TO {role};
        GRANT SELECT(environment_id,tenant_id,reserved_root,authorization_id,basis_digest,granted)
          ON cp6_main_owner_v1.release_reservation_shares TO {role};
        """);

    [CurrentPermissionPostgresFact]
    public async Task Wp0530_forward_originals_parallel_multilimit_lineage_replay_unknown_retry_and_stop()
    {
        var dbName = await server.CreateIsolatedDatabaseAsync(BeforeDeviationClaim);
        await using var h = await SeedForDatabase(dbName);
        var f = await SignedReservationSource(h, () => EnableClaims(h), TimeSpan.FromHours(8));
        var otherPermit = await AnotherPermit(h,f);
        var first = await ReserveForClaim(h,otherPermit,"CLAIM-A",0,6,"2.125");
        var second = await ReserveForClaim(h,f,"CLAIM-B",6,6,"2.125");
        var units = await ClaimPolicy(h,f,f.Scope.Meter,"AFFECTED_UNIT","10",legacy:true);
        var material = await ClaimPolicy(h,f,f.Scope.AdditionalMeters![0],"DEVIATING_MATERIAL_INPUT","4.5");
        var operations = await ClaimPolicy(h,f,f.Scope.AdditionalMeters[1],"DEVIATION_OPERATION_COUNT","2");
        var before = await DevOwner(h).Read(units.Id,5,default);
        var mesBefore = (await ExecutionOwner(h).ReadAsync(first.Intent.ExecutionRequestKey,default)).Original!;
        Task<string> OriginalDigests(CP6.Core.EFDbContext.CP6Context context) =>
            context.Database.SqlQuery<string>($"""
                SELECT encode(sha256(v.snapshot),'hex') || '/' || encode(sha256(o.input_bytes),'hex') || '/' ||
                       encode(sha256(o.result_bytes),'hex') AS "Value"
                FROM cp6_main_owner_v1.deviation_versions v JOIN cp6_main_owner_v1.operations o
                  ON o.tenant_id=v.tenant_id AND o.owner='Main.Plm.ReleaseReservation.v1' AND o.operation_id={first.Intent.ReservedRoot}
                WHERE v.tenant_id={h.Tenant} AND v.scope_id={units.Id} AND v.version=5
                """).SingleAsync();
        var beforeDigests = await OriginalDigests(h.Db);
        var role = "dev_claim_" + Guid.NewGuid().ToString("N");
        var password = Guid.NewGuid().ToString("N");
        await GrantReservationLogin(h,role,password);
        var reader = "dev_claim_reader_" + Guid.NewGuid().ToString("N");
        var legacyReader = "dev_policy_reader_" + Guid.NewGuid().ToString("N");
        await h.Db.Database.ExecuteSqlRawAsync($"""
            CREATE ROLE {reader} NOLOGIN;
            CREATE ROLE {legacyReader} NOLOGIN;
            GRANT SELECT ON cp6_main_owner_v1.operations TO {reader},{legacyReader};
            GRANT SELECT(tenant_id,scope_id,creator_id,source_id,position_key) ON cp6_main_owner_v1.deviation_scopes TO {legacyReader};
            GRANT SELECT(tenant_id,scope_id,version,snapshot) ON cp6_main_owner_v1.deviation_versions TO {legacyReader};
            """);
        await GrantClaimSources(h,role);
        await GrantClaimSources(h,reader);
        await h.Db.Database.MigrateAsync();
        await using var business = ReviewLoginContext(h,role,password);
        var hook = new ToolAssociationSqlHook();
        var lost = new CommitFault();
        await using var concurrent = ReviewLoginContext(h,role,password,hook,lost);
        await using var replayConnection = ReviewLoginContext(h,role,password);
        var a = h with { Db=business };
        var b = h with { Db=concurrent };
        var one = Claims(a,f); var two = Claims(b,f);
        Assert.True(await h.Db.Database.SqlQuery<bool>($"""
            SELECT has_table_privilege({reader},'cp6_main_owner_v1.deviation_claim_shares','SELECT')
              AND NOT has_table_privilege({reader},'cp6_main_owner_v1.deviation_claim_shares','INSERT')
              AND has_column_privilege({legacyReader},'cp6_main_owner_v1.deviation_claim_shares','exposure','SELECT')
              AND NOT has_column_privilege({legacyReader},'cp6_main_owner_v1.deviation_claim_shares','claim_id','SELECT')
              AND NOT has_table_privilege({legacyReader},'cp6_main_owner_v1.deviation_claim_originals','SELECT,INSERT')
              AND NOT has_table_privilege({role},'cp6_main_owner_v1.deviation_versions','INSERT')
              AND NOT has_table_privilege('public','cp6_main_owner_v1.deviation_claim_shares','SELECT,INSERT') AS "Value"
            """).SingleAsync());
        var afterDigests = await OriginalDigests(business);
        Assert.Equal(beforeDigests,afterDigests);
        Assert.Equal(JsonSerializer.Serialize(before),JsonSerializer.Serialize(await DevOwner(a).Read(units.Id,5,default)));
        Assert.Equal(mesBefore.RequestBytes,(await ExecutionOwner(a).ReadAsync(first.Intent.ExecutionRequestKey,default)).Original!.RequestBytes);
        Assert.Equal(first.Rel.Reference,(await Reservations(a,f).ReadAsync(first.Intent,default)).Receipt!.Reference);
        f.Clock.Current = DateTimeOffset.UtcNow;
        Assert.Equal("DEV_CLAIM_SCOPE_UNKNOWN",await Denied(() => one.PreviewAsync(first.Intent,default),409));
        var successor = units.Proposal with { Application="同谱系后继",
            ClaimBasis=new(f.Scope.Meter.Profile,f.Scope.Meter.OccurrenceId,f.Scope.Meter.Boundary) };
        await DevSend(DevOwner(h),units.Id,5,"PROPOSE",successor);
        await AcceptClaimPolicy(h,f,units.Id,6);
        f.Clock.Current = DateTimeOffset.UtcNow;
        var pa = await one.PreviewAsync(first.Intent,default);
        var pb = await one.PreviewAsync(second.Intent,default);
        Assert.Equal(3,pa.Limits.Length);
        Assert.Equal(pa.Command.Limits,pb.Command.Limits);
        Task<int> Count() => h.Db.Database.SqlQueryRaw<int>(
            """SELECT count(*)::int AS "Value" FROM cp6_main_owner_v1.deviation_claim_shares""").SingleAsync();
        Assert.Equal(0,await Count());
        var bytesA=ClaimBytes(pa.Command);
        var bytesB=ClaimBytes(pb.Command with { Limits=pb.Command.Limits.Reverse().ToArray() });
        Assert.Equal("DEV_CLAIM_LIMIT_SET_CHANGED",await Denied(() =>
            one.ClaimAsync(ClaimBytes(pa.Command with { Limits=pa.Command.Limits[..2] }),default),412));
        await using (var tx = await business.Database.BeginTransactionAsync())
        {
            var lease = await ScopeFence(a).AcquireAsync();
            Assert.Equal("DEV_CLAIM_NOT_CONFIRMED",await Denied(() =>
                one.HoldForAdmissionAsync(business,lease,new(first.Intent,first.Rel.Reference),[],default),409));
        }
        const string insert="INSERT INTO cp6_main_owner_v1.deviation_claim_shares";
        hook.Before=sql =>
        {
            if (sql.CommandText.Contains(insert)) f.Clock.Current=f.Scope.Until;
            return Task.CompletedTask;
        };
        // REL 的最终授权回调先裁决已过期的许可，沿用其 422 原合同。
        Assert.Equal("REL_OUTSIDE_WINDOW",await Denied(() => two.ClaimAsync(bytesB,default),422));
        f.Clock.Current=DateTimeOffset.UtcNow;
        Assert.Equal(0,await Count());
        var faults=0;
        hook.Before=async sql => { if (sql.CommandText.Contains(insert) && ++faults <= 2) await RaiseToolSerialization(sql); };
        Assert.Equal("TECHNICAL_RETRY",await Denied(() => two.ClaimAsync(bytesB,default),503));
        Assert.Equal(0,await Count());
        Assert.Null(await one.ReadAsync("CLAIM-B",default));
        faults=0;
        var retried=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        hook.Before=async sql =>
        {
            if (!sql.CommandText.Contains(insert)) return;
            if (++faults==1) await RaiseToolSerialization(sql);
            else retried.TrySetResult();
        };
        lost.Armed=true;
        var unknown=Denied(() => two.ClaimAsync(bytesB,default),503);
        await Task.WhenAny(unknown,retried.Task);
        var competing=one.ClaimAsync(bytesA,default);
        var replay=Claims(h with { Db=replayConnection },f).ClaimAsync(bytesB,default);
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN",await unknown);
        hook.Before=null;
        var refused=await competing;
        Assert.Equal("REJECTED",refused.Receipt.State);
        Assert.Equal("DEV_CLAIM_LIMIT_EXCEEDED",refused.Receipt.Reason);
        var winner=(await one.ReadAsync("CLAIM-B",default))!;
        Assert.Equal("HELD",winner.Receipt.State);
        Assert.Equal(winner.Receipt.Seals,(await replay).Receipt.Seals);
        Assert.Equal(3,await Count());
        Assert.Equal(new[] {"1","2.125","6"},winner.Receipt.Limits.Select(l=>l.MaximumExposure).Order().ToArray());
        Assert.Equal(winner.Receipt.Seals,(await two.ClaimAsync(bytesB,default)).Receipt.Seals);
        Assert.Equal("ORIGINAL_OPERATION_INPUT_CONFLICT",await Denied(() => two.ClaimAsync([..bytesB,32],default),409));
        Assert.Equal("ORIGINAL_OPERATION_INPUT_CONFLICT",await Denied(() => two.ClaimAsync([..bytesA,32],default),409));
        Assert.Equal("ORIGINAL_OPERATION_INPUT_CONFLICT",await Denied(() =>
            two.ClaimAsync(ClaimBytes(pa.Command with { Reservation=second.Rel.Reference }),default),409));
        var small=await ReserveForClaim(h,otherPermit,"CLAIM-C",16,2,"3");
        var smallCommand=(await one.PreviewAsync(small.Intent,default)).Command;
        Assert.Equal("DEV_CLAIM_LIMIT_EXCEEDED",(await one.ClaimAsync(ClaimBytes(smallCommand),default)).Receipt.Reason);
        var insufficientOps=await ReserveForClaim(h,otherPermit,"CLAIM-OP",18,1,"0.125","2");
        var opCommand=(await one.PreviewAsync(insufficientOps.Intent,default)).Command;
        Assert.Equal("DEV_CLAIM_LIMIT_EXCEEDED",(await one.ClaimAsync(ClaimBytes(opCommand),default)).Receipt.Reason);
        await using (var tx=await business.Database.BeginTransactionAsync())
        {
            var lease=await ScopeFence(a).AcquireAsync();
            Assert.Equal("DEV_CLAIM_NOT_CONFIRMED",await Denied(() => one.HoldForAdmissionAsync(business,lease,
                new(insufficientOps.Intent,insufficientOps.Rel.Reference),[],default),409));
        }
        var waiting=await Reservations(a,otherPermit).ReadAsync(insufficientOps.Intent,default);
        Assert.Equal(("PENDING","1","0"),(waiting.IntentState,waiting.Receipt!.Shares[0].Pending,waiting.Receipt.Shares[0].Released));
        // 同一派工的重叠先由 MES 拒绝。另一份许可可登记同段意图，但仍受同一 DEV 限制。
        var sameDispatch=f.Request with { ExecutionRequestKey="CLAIM-MES-OVERLAP", ScopeFrom="7", ScopeTo="8" };
        Assert.Equal("EXECUTION_SOURCE_SCOPE_HELD",await Denied(() => ExecutionOwner(h).RegisterAsync(ExecutionBytes(sameDispatch),default),409));
        var overlap=await ReserveForClaim(h,otherPermit,"CLAIM-D",7,1,"0.5");
        var overlapping=(await one.PreviewAsync(overlap.Intent,default)).Command;
        Assert.Equal("DEV_CLAIM_SHARE_OVERLAPS",(await one.ClaimAsync(ClaimBytes(overlapping),default)).Receipt.Reason);
        Assert.Equal(3,await Count());
        Assert.Equal("4",(await DevOwner(a).Applicability(units.Id,successor.Scope,default)).EffectiveBalance);
        var fourth=await ReserveForClaim(h,otherPermit,"CLAIM-NEW-FOUR",12,4,"0.125");
        var four=(await one.PreviewAsync(fourth.Intent,default)).Command;
        Assert.Equal("ORIGINAL_OPERATION_INPUT_CONFLICT",await Denied(() =>
            one.ClaimAsync(ClaimBytes(pa.Command with { Reservation=four.Reservation }),default),409));
        var additional=await two.ClaimAsync(ClaimBytes(four),default);
        Assert.Equal("HELD",additional.Receipt.State);
        Assert.Equal("0",(await DevOwner(a).Applicability(units.Id,successor.Scope,default)).EffectiveBalance);
        var expected=new ReleaseReservationExpected(second.Intent,second.Rel.Reference);
        await using (var tx=await business.Database.BeginTransactionAsync())
        {
            var lease=await ScopeFence(a).AcquireAsync();
            Assert.Equal("DEV_CLAIM_NOT_CONFIRMED",await Denied(() =>
                one.HoldForAdmissionAsync(business,lease,expected,winner.Receipt.Seals.Where(s => s.Policy.ScopeId != material.Id).ToArray(),default),409));
        }
        Assert.Equal(6,await Count());
        var recovered = (await two.ReadAsync(second.Intent.ExecutionRequestKey,default))!.Receipt;
        Assert.Equal(winner.Receipt.Seals,recovered.Seals);
        await using (var tx=await business.Database.BeginTransactionAsync())
        {
            var lease=await ScopeFence(a).AcquireAsync();
            var gate=await one.HoldForAdmissionAsync(business,lease,expected,recovered.Seals.Reverse().ToArray(),default);
            Assert.Equal(winner.Receipt.Seals,(await gate.ConfirmAsync(default)).Seals);
            f.Clock.Current=f.Scope.Until;
            Assert.Equal("REL_OUTSIDE_WINDOW",await Denied(() => gate.ConfirmAsync(default),422));
            f.Clock.Current=DateTimeOffset.UtcNow;
            var stopped=DevSend(DevOwner(h),material.Id,5,"STOP");
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(40));
            while (!await business.Database.SqlQueryRaw<bool>("""
                SELECT EXISTS(SELECT FROM pg_catalog.pg_locks w WHERE NOT w.granted
                  AND pg_backend_pid()=ANY(pg_blocking_pids(w.pid))) AS "Value"
                """).SingleAsync(timeout.Token)) await Task.Delay(25,timeout.Token);
            await tx.CommitAsync();
            Assert.Equal("STOP",(await stopped).Event);
        }
        await using (var tx=await business.Database.BeginTransactionAsync())
        {
            var lease=await ScopeFence(a).AcquireAsync();
            Assert.Equal("DEV_CLAIM_POLICY_INACTIVE",await Denied(() =>
                one.HoldForAdmissionAsync(business,lease,expected,winner.Receipt.Seals,default),409));
        }
        Assert.True((await Reservations(a,f).CloseAsync(expected,default)).Closed);
        Assert.Equal("CLOSED",(await ExecutionOwner(h).CloseAsync(second.Intent,default)).State);
        Assert.Equal(winner.Receipt.Seals,(await one.ClaimAsync(bytesB,default)).Receipt.Seals);
        Assert.Equal(6,await Count());
        var artifact=Path.Combine(Environment.GetEnvironmentVariable("CP6_PERMISSION_PG_ROOT")!,"dev-claim-chain.json");
        await File.WriteAllBytesAsync(artifact,JsonSerializer.SerializeToUtf8Bytes(new { data="SIMULATED",first.Rel,secondPermit=second.Rel,
            winner,refused,additional,material=material.Id,operations=operations.Id,units=units.Id,
            beforeDigests,afterDigests,heldRows=await Count() }));
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0530_equivalent_policy_baseline_uuid_keeps_material_limit_and_rejects_without_seals()
    {
        await using var h = await Seed();
        var f = await SignedReservationSource(h, () => EnableClaims(h), TimeSpan.FromHours(8));
        var request = await ReserveForClaim(h, f, "CLAIM-PIN", 0, 2, "1");
        var units = await ClaimPolicy(h, f, f.Scope.Meter, "AFFECTED_UNIT", "10");
        var material = await ClaimPolicy(h, f, f.Scope.AdditionalMeters![0], "DEVIATING_MATERIAL_INPUT", "0.5");
        var scope = material.Proposal.Scope;
        var baseline = Guid.Parse(scope.BaselineVersion[..36]);
        var upperPin = baseline.ToString("D").ToUpperInvariant() + scope.BaselineVersion[36..];
        if (upperPin == scope.BaselineVersion)
            upperPin = baseline.ToString("B").ToUpperInvariant() + scope.BaselineVersion[36..];
        var successor = material.Proposal with { Scope = scope with { BaselineVersion = upperPin } };
        await DevSend(DevOwner(h), material.Id, 5, "PROPOSE", successor);
        await AcceptClaimPolicy(h, f, material.Id, 6);
        f.Clock.Current = DateTimeOffset.UtcNow;

        var service = Claims(h, f);
        var preview = await service.PreviewAsync(request.Intent, default);
        Assert.Equal(2, preview.Limits.Length);
        var unitLimit = Assert.Single(preview.Limits, l => l.Policy.ScopeId == units.Id);
        var materialLimit = Assert.Single(preview.Limits, l => l.Policy.ScopeId == material.Id);
        Assert.Equal(("2", "10"), (unitLimit.MaximumExposure, unitLimit.Total));
        Assert.Equal((2, "1", "0.5"), (materialLimit.Policy.PolicyNumber, materialLimit.MaximumExposure, materialLimit.Total));

        var original = await service.ClaimAsync(ClaimBytes(preview.Command), default);
        Assert.Equal(("REJECTED", "DEV_CLAIM_LIMIT_EXCEEDED"), (original.Receipt.State, original.Receipt.Reason));
        Assert.Empty(original.Receipt.Seals);
        Assert.Empty(original.Receipt.Allocations);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0530_HTTP_minimal_login_reads_and_cross_tenant_absent_or_unreadable_have_identical_observation()
    {
        var dbName=await server.CreateIsolatedDatabaseAsync(BeforeDeviationClaim);
        await using var h=await SeedForDatabase(dbName);
        await using var other=await SeedForDatabase(dbName);
        var role="dev_claim_web_"+Guid.NewGuid().ToString("N");
        var password=Guid.NewGuid().ToString("N");
        await GrantReservationLogin(h,role,password);
        await GrantClaimSources(h,role);
        await h.Db.Database.ExecuteSqlRawAsync($"""
            GRANT SELECT ON cp6_authentication_v1.access_sessions,cp6_authentication_v1.session_evidence,
              cp6_authentication_v1.interactions,public."Sys_RefreshTokens",public."Sys_BrowserSessions",public."Sys_TenantSsoConfigs" TO {role};
            GRANT INSERT,SELECT("Id") ON public."Sys_OperLogs" TO {role};
            DO $log$ DECLARE seq regclass=pg_get_serial_sequence('public."Sys_OperLogs"','Id'); BEGIN
              IF seq IS NOT NULL THEN EXECUTE format('GRANT USAGE ON SEQUENCE %s TO {role}',seq); END IF;
            END $log$;
            """);
        await h.Db.Database.MigrateAsync();
        var settings=await DocumentHostSettings(new ContentStore());
        settings["QualitySpecification__EvidenceMode"]="DEMO";
        settings["RequirementEvaluation__EvidenceMode"]="DEMO";
        settings["Security__Token__AccessTokenMinutes"]="120";
        settings["JWT__Secret"]=Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        Dictionary<string,string> self,foreign;
        await using (var issuer=await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!,settings,requestTimeout:TimeSpan.FromMinutes(2)))
        {
            self=await Login(issuer,h);
            foreign=await Login(issuer,other);
        }
        await RegisterScope(other);
        await EnableClaims(other);
        var otherApplicant = Guid.NewGuid();
        var f=await SignedReservationSource(h, async () =>
        {
            h.Db.Sys_Users.Add(new() { Id=otherApplicant, UserName="模拟第二位偏离申请人", Password=Guid.NewGuid().ToString("N"), RoleId=72 });
            await h.Db.SaveChangesAsync();
            await EnableClaims(h);
        }, TimeSpan.FromHours(8));
        var (intent,rel)=await ReserveForClaim(h,f,"DEV-HTTP-ORIGINAL",0,2,"1");
        var units=await ClaimPolicy(h,f,f.Scope.Meter,"AFFECTED_UNIT","10",used:"4");
        await ClaimPolicy(h,f,f.Scope.Meter,"AFFECTED_UNIT","20",position:"第二个独立的实物限制",applicant:otherApplicant);
        settings["Storage__LocalRoot"]=(await DocumentHostSettings(f.Files))["Storage__LocalRoot"];
        await using var login=ReviewLoginContext(h,role,password);
        await using var host=await AuthenticationApiProcess.Start(login.Database.GetConnectionString()!,settings,requestTimeout:TimeSpan.FromMinutes(8));
        const string root="/api/deviation-claims/owner-v1";
        async Task<T> Post<T>(string action, object body)
        {
            using var request=OperationsRequest(self,HttpMethod.Post,root+"/"+action,body);
            using var response=await host.Send(request);
            Assert.True(response.Headers.CacheControl?.NoStore);
            return await DocumentHttpData<T>(response);
        }
        async Task<(HttpStatusCode Code, JsonNode Body)> Read(Dictionary<string,string> cookies,string key)
        {
            using var request=OperationsRequest(cookies,HttpMethod.Get,root+"/original?executionRequestKey="+key);
            using var response=await host.Send(request);
            Assert.True(response.Headers.CacheControl?.NoStore);
            return (response.StatusCode,JsonNode.Parse(await response.Content.ReadAsStringAsync())!);
        }
        var preview=await Post<DeviationClaimPreview>("preview",intent);
        var held=await Post<DeviationClaimOriginal>("claim",preview.Command);
        Assert.Equal(rel.Reference,held.Receipt.Reservation);
        Assert.Equal(2,held.Receipt.Seals.Length);
        var physical=Assert.Single(held.Receipt.Allocations);
        Assert.Equal(("2","0"),(physical.Claimed,physical.Available));
        var observed=await Read(self,intent.ExecutionRequestKey);
        Assert.Equal(HttpStatusCode.OK,observed.Code);
        Assert.Equal(held.InputDigest,observed.Body["data"]!["inputDigest"]!.GetValue<string>());
        var absent=await Read(foreign,"DEV-ABSENT");
        var outside=await Read(foreign,intent.ExecutionRequestKey);
        Assert.Equal(HttpStatusCode.NotFound,absent.Code);
        Assert.True(JsonNode.DeepEquals(absent.Body,JsonNode.Parse("""{"state":"NOT_OBSERVED","provesNoEffect":false}""")));
        Assert.Equal(absent.Code,outside.Code);
        Assert.True(JsonNode.DeepEquals(absent.Body,outside.Body));
        await DevSend(DevOwner(h),units.Id,5,"PROPOSE",units.Proposal with { Total="12",Application="同限制增额" });
        await AcceptClaimPolicy(h,f,units.Id,6);
        Assert.Equal("6",(await DevOwner(h).Applicability(units.Id,units.Proposal.Scope,default)).EffectiveBalance);
        await DevSend(DevOwner(h),units.Id,9,"PROPOSE",units.Proposal with { Total="3",Application="同限制缩额" });
        await AcceptClaimPolicy(h,f,units.Id,10);
        Assert.Equal("-3",(await DevOwner(h).Applicability(units.Id,units.Proposal.Scope,default)).EffectiveBalance);
        Assert.Equal(held.Receipt.Seals,(await Claims(h,f).ReadAsync(intent.ExecutionRequestKey,default))!.Receipt.Seals);
        var scope = await h.Db.Sys_RoleDataScopes.SingleAsync(r => r.RoleId == 72 && r.ResourceKey == DevResource);
        scope.ScopeType = 1;
        await h.Db.SaveChangesAsync();
        var outsideScope = await Read(self,intent.ExecutionRequestKey);
        var absentScope = await Read(self,"DEV-ABSENT");
        Assert.Equal(absent.Code,outsideScope.Code);
        Assert.Equal(absent.Code,absentScope.Code);
        Assert.True(JsonNode.DeepEquals(absent.Body,outsideScope.Body));
        Assert.True(JsonNode.DeepEquals(absent.Body,absentScope.Body));
        scope.ScopeType = 5;
        h.Db.Sys_RoleFieldPerms.Add(new(){RoleId=72,ResourceKey=DevResource,FieldName="Exposure",Access=3});
        await h.Db.SaveChangesAsync();
        var unreadable=await Read(self,intent.ExecutionRequestKey);
        var missing=await Read(self,"DEV-ABSENT");
        Assert.Equal(absent.Code,unreadable.Code);
        Assert.Equal(absent.Code,missing.Code);
        Assert.True(JsonNode.DeepEquals(absent.Body,unreadable.Body));
        Assert.True(JsonNode.DeepEquals(absent.Body,missing.Body));
        var artifact=Path.Combine(Environment.GetEnvironmentVariable("CP6_PERMISSION_PG_ROOT")!,"dev-claim-http.json");
        await File.WriteAllBytesAsync(artifact,JsonSerializer.SerializeToUtf8Bytes(new { data="SIMULATED",
            held,known=(int)observed.Code,foreign=(int)outside.Code,absent=(int)absent.Code,
            outsideScope=(int)outsideScope.Code,revoked=(int)unreadable.Code,observation=absent.Body }));
    }

    [Fact]
    public async Task Wp0530_approval_callback_for_claim_requires_real_owner() =>
        Assert.Equal("APP_DECISION_OWNER_REQUIRED",(await Assert.ThrowsAsync<ScopeAuthorizationExceptionV1>(() =>
            new ApprovalDispatcher([]).OnInstanceFinishedAsync(new Wf_FlowInstance { BizType=DeviationClaimService.BizType },true,Guid.NewGuid(),null))).Message);

    [Fact]
    public void Wp0530_permissions_bind_each_verb_and_route_to_current_owner_checks()
    {
        var controller=typeof(DeviationClaimController);
        var prefix=controller.GetCustomAttribute<RouteAttribute>()!.Template;
        var endpoints=controller.GetMethods().SelectMany(m => m.GetCustomAttributes<HttpMethodAttribute>()
            .SelectMany(a => a.HttpMethods.Select(verb => (Key: (verb,prefix+"/"+a.Template), Method:m)))).ToDictionary(x=>x.Key,x=>x.Method);
        var expected=new Dictionary<(string,string),string?>
        {
            [("GET","api/deviation-claims/owner-v1/original")]=null,
            [("POST","api/deviation-claims/owner-v1/preview")]="plm-engineering-deviation:query",
            [("POST","api/deviation-claims/owner-v1/claim")]="plm-engineering-deviation:query"
        };
        Assert.Equal(expected.Keys.Order(),endpoints.Keys.Order());
        foreach (var (route,key) in expected)
        {
            var declared=endpoints[route].GetCustomAttribute<CP6.Core.Auth.RequirePermissionAttribute>();
            Assert.Equal(key,declared?.PermissionKey);
        }
    }
}
