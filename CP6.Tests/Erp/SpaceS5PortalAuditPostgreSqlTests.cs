using System.Data.Common;
using System.Text.Json;
using CP6.Core.Services.Space.Observability;
using CP6.Entity.DTOs.Space;
using CP6.Space.Application;
using CP6.Space.Contracts;
using CP6.Space.Domain;
using CP6.Space.Infrastructure;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Space;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public enum PortalChange { Account, Session, Organization, Membership, Expiry, Field, Publication, Database, Cancel, None }

    public static IEnumerable<object[]> PortalAuditCases()
    {
        foreach (var method in new[]
        {
            nameof(SpaceExternalPortalController.GetPortalSites),
            nameof(SpaceExternalPortalController.GetPortalPublishedScene),
            nameof(SpaceExternalPortalController.GetPortalStock),
            nameof(SpaceExternalPortalController.GetPortalTasks)
        })
        foreach (var change in Enum.GetValues<PortalChange>())
            yield return [method, change];
    }

    [TenantManagementPostgresTheory]
    [MemberData(nameof(PortalAuditCases))]
    public async Task Review1304R2_DuringAudit(string method, PortalChange change)
    {
        var fault = new PortalReadTimeout();
        await using var h = await PortalSeed(interceptor: fault, includeRuntime: true);
        var missing = await h.Get(Guid.NewGuid());
        Assert.Equal(404, missing.Status);
        var db = h.Main.Db;
        var before = await new SpaceAuditMetricsSnapshotProvider(db).GetSnapshotAsync();
        var sites = method == nameof(h.Controller.GetPortalSites);
        var type = method switch
        {
            nameof(h.Controller.GetPortalStock) => SpaceResourceType.Stock,
            nameof(h.Controller.GetPortalTasks) => SpaceResourceType.Task,
            _ => SceneType
        };
        var old = change == PortalChange.Field ? await h.Capture(type) : null;
        using var abort = new CancellationTokenSource();
        var until = DateTime.UtcNow.AddSeconds(6);
        if (change == PortalChange.Expiry)
            Assert.Equal(1, await h.Space.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE public."Space_ExternalGrant" SET "ValidToUtc"={until} WHERE "Id"={h.Grant}
                """));

        async Task<object> Read() => method switch
        {
            nameof(h.Controller.GetPortalSites) => await h.Controller.GetPortalSites(abort.Token),
            nameof(h.Controller.GetPortalPublishedScene) => await h.Controller.GetPortalPublishedScene(h.Site, abort.Token),
            nameof(h.Controller.GetPortalStock) => await h.Controller.GetPortalStock(h.Site, abort.Token),
            nameof(h.Controller.GetPortalTasks) => await h.Controller.GetPortalTasks(h.Site, abort.Token),
            _ => throw new ArgumentOutOfRangeException(nameof(method))
        };

        async Task ChangeDuringWait()
        {
            switch (change)
            {
                case PortalChange.Account:
                    Assert.Equal(1, await db.Sys_Users.Where(u => u.Id == h.Main.User)
                        .ExecuteUpdateAsync(s => s.SetProperty(u => u.Enable, false)));
                    break;
                case PortalChange.Session:
                    Assert.Equal(1, await db.Sys_RefreshTokens.Where(r => r.TenantId == h.Main.Tenant &&
                        r.UserId == h.Main.User && r.RevokedAt == null)
                        .ExecuteUpdateAsync(s => s.SetProperty(r => r.RevokedAt, DateTime.Now)));
                    break;
                case PortalChange.Organization:
                    Assert.Equal(1, await h.Space.ExternalOrganizations.Where(o => o.Id == h.Org)
                        .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, SpaceExternalOrganizationStatus.Suspended)));
                    break;
                case PortalChange.Membership:
                    Assert.Equal(1, await h.Space.ExternalMemberships.Where(m => m.OrganizationId == h.Org)
                        .ExecuteUpdateAsync(s => s.SetProperty(m => m.Status, SpaceExternalMembershipStatus.Revoked)));
                    break;
                case PortalChange.Expiry:
                    var remaining = until - DateTime.UtcNow;
                    Assert.True(remaining > TimeSpan.Zero);
                    await Task.Delay(remaining + TimeSpan.FromMilliseconds(60));
                    break;
                case PortalChange.Field:
                    var field = type switch
                    {
                        SpaceResourceType.Stock => "physicalQuantity",
                        SpaceResourceType.Task => "anchor",
                        _ => "floor.code"
                    };
                    db.Sys_RoleFieldPerms.Add(new() { RoleId = 73, ResourceKey = SpaceS5FieldMap.Resource(type),
                        FieldName = field, Access = 3 });
                    await db.SaveChangesAsync();
                    break;
                case PortalChange.Publication:
                    await ReplacePortalPublication(h);
                    break;
                case PortalChange.Database:
                    fault.Armed = true;
                    break;
                case PortalChange.Cancel:
                    abort.Cancel();
                    break;
                case PortalChange.None:
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(change));
            }
        }

        var pending = AuditedPortal(h, method, Read, ChangeDuringWait, abort.Token);
        string outcome;
        if (change == PortalChange.Cancel)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
            Assert.True(abort.IsCancellationRequested);
            outcome = SpaceAuditOutcome.Failed;
        }
        else
        {
            var (status, body) = await pending;
            if (change == PortalChange.None)
            {
                Assert.Equal(200, status);
                using var json = JsonDocument.Parse(body);
                var item = sites ? json.RootElement[0] : json.RootElement;
                Assert.Equal(h.Site, item.GetProperty("siteId").GetGuid());
                outcome = SpaceAuditOutcome.Succeeded;
            }
            else if (change == PortalChange.Database)
            {
                Assert.False(fault.Armed);
                Assert.Equal(503, status);
                using var json = JsonDocument.Parse(body);
                Assert.Equal("SPACE_AUTHORITY_UNAVAILABLE", json.RootElement.GetProperty("code").GetString());
                Assert.True(json.RootElement.GetProperty("recovery").GetProperty("retryable").GetBoolean());
                outcome = SpaceAuditOutcome.Failed;
            }
            else
            {
                Assert.Equal(404, status);
                Assert.Equal(missing.Body, body);
                outcome = SpaceAuditOutcome.Denied;
            }
        }
        if (old is not null)
        {
            Assert.Equal(SpaceS5Status.ALLOW_READ, old.Status);
            Assert.Equal(SpaceS5Status.STALE, (await h.Bindings.RecheckAsync(old.BindingId, h.Site, type, ReadPortal)).Status);
            var fresh = await h.Capture(type);
            Assert.Equal(SpaceS5Status.ALLOW_READ, fresh.Status);
            Assert.NotEqual(old.BindingId, fresh.BindingId);
        }
        await AssertPortalAudit(h, before, outcome, sites);
    }

    private static async Task AssertPortalAudit(PortalFixture h, SpaceAuditMetricsSnapshot before,
        string outcome, bool sites)
    {
        var db = h.Main.Db;
        var action = sites ? "space.external.organization.select" : "space.external.portal.view";
        var events = await db.SpaceAuditEvents.AsNoTracking()
            .Where(a => a.TenantId == h.Main.Tenant && a.Action == action).OrderBy(a => a.OccurredAtUtc).ToListAsync();
        var expected = new[] { SpaceAuditOutcome.Started, outcome };
        Assert.Equal(expected, events.Select(a => a.Outcome));
        var correlation = Assert.Single(events.Select(a => a.CorrelationId).Distinct());
        var query = new SpaceAuditQueryService(db);
        var timeline = await query.GetTimelineAsync(correlation);
        Assert.Equal(expected, timeline.Select(a => a.Outcome));
        var success = await query.QueryAsync(new(Action: action, Outcome: SpaceAuditOutcome.Succeeded, CorrelationId: correlation));
        Assert.Equal(outcome == SpaceAuditOutcome.Succeeded ? 1 : 0, success.Total);
        var snapshot = await new SpaceAuditMetricsSnapshotProvider(db).GetSnapshotAsync();
        Assert.Equal(before.Total + 2, snapshot.Total);
        foreach (var (name, count) in before.ByOutcome)
            Assert.Equal(count + expected.Count(v => v == name), snapshot.ByOutcome[name]);

        Guid[]? retained = null;
        foreach (var row in events)
        {
            var page = await query.QueryAsync(new(Outcome: row.Outcome, CorrelationId: correlation));
            var evidence = Assert.Single(page.Items).AuthorizationEvidence!;
            if (row.Outcome == SpaceAuditOutcome.Started)
            {
                Assert.Equal("PendingDisclosure", evidence.Status);
                Assert.Null(evidence.AuthorizationResult);
                Assert.Null(evidence.ItemCount);
            }
            else
            {
                Assert.Equal(outcome == SpaceAuditOutcome.Succeeded ? "Allowed" : outcome, evidence.AuthorizationResult);
                Assert.Equal(outcome == SpaceAuditOutcome.Succeeded, evidence.ItemCount.HasValue);
                Assert.False(string.IsNullOrEmpty(evidence.Status));
                Assert.NotEqual("PendingDisclosure", evidence.Status);
                if (outcome == SpaceAuditOutcome.Denied)
                    Assert.Equal(SpaceErrorCodes.ExternalScopeDenied, row.ReasonCode);
            }
            var ids = await db.Database.SqlQuery<Guid>($"""
                SELECT binding_id AS "Value" FROM cp6_space_s5_v1.binding_references
                WHERE tenant_id={h.Main.Tenant} AND reference_id={row.Id} ORDER BY binding_id
                """).ToArrayAsync();
            Assert.Equal(sites ? 3 : 1, ids.Length);
            retained ??= ids;
            Assert.Equal(retained, ids);
        }
    }

    private sealed class PortalReadTimeout : DbCommandInterceptor
    {
        internal bool Armed;

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (!Armed || !command.CommandText.Contains("cp6_space_s5_v1.hold(", StringComparison.Ordinal))
                return new(result);
            Armed = false;
            throw new TimeoutException("模拟最终读权查询暂时不可用。");
        }
    }

    private static async Task ReplacePortalPublication(PortalFixture h)
    {
        var db = h.Space;
        var model = await db.Models.SingleAsync(m => m.SiteId == h.Site);
        var old = await db.Versions.SingleAsync(v => v.Id == h.Version);
        var next = SpaceModelVersion.CreateDraft(h.Main.Tenant, model.Id, 2, "模拟门户换版");
        db.Add(next);
        await db.SaveChangesAsync();
        next.BeginValidation();
        next.MarkReady(SpaceDesignSampleHash, "SIMULATED/v1", SpaceDesignSampleHash);
        next.BeginPublishing();
        old.MarkSuperseded();
        await db.SaveChangesAsync();
        next.MarkPublished(h.Main.User, DateTime.UtcNow);
        model.SetPublishedVersion(next, SpaceDesignSampleHash);
        await db.SaveChangesAsync();
    }

    [CurrentPermissionPostgresFact]
    public async Task Review1304R2_InitialAuthenticationStillRequiresLogin()
    {
        await using var h = await PortalSeed();
        h.Main.Http.User = new();
        var response = await h.Get(h.Site);
        Assert.Equal(401, response.Status);
        using var json = JsonDocument.Parse(response.Body);
        Assert.Equal(SpaceErrorCodes.AuthenticationRequired, json.RootElement.GetProperty("code").GetString());
    }

    [CurrentPermissionPostgresFact]
    public async Task Review1304R2_AccountDisabledBeforeAuditStillRequiresLogin()
    {
        await using var h = await PortalSeed();
        h.Scene.DuringRead = () => h.Main.Db.Sys_Users.Where(u => u.Id == h.Main.User)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.Enable, false));
        Assert.Equal(401, (await h.Get(h.Site)).Status);
    }

    private sealed class EmptyOutput(object value) : ObjectResult(value)
    {
        public override Task ExecuteResultAsync(ActionContext context) => Task.CompletedTask;
    }

    [CurrentPermissionPostgresFact]
    public async Task Review1304R2_EmptyOutputIsNotSuccess()
    {
        await using var h = await PortalSeed();
        var before = await new SpaceAuditMetricsSnapshotProvider(h.Main.Db).GetSnapshotAsync();
        var response = await AuditedPortal(h, nameof(h.Controller.GetPortalPublishedScene),
            async () => await h.Controller.GetPortalPublishedScene(h.Site, default),
            resultFactory: value => new EmptyOutput(value));
        Assert.Empty(response.Body);
        await AssertPortalAudit(h, before, SpaceAuditOutcome.Failed, false);
    }

    private sealed class PortalAuditOutputFault(object value) : ObjectResult(value)
    {
        public override Task ExecuteResultAsync(ActionContext context) => throw new IOException("模拟输出失败。");
    }

    [CurrentPermissionPostgresFact]
    public async Task Review1304R2_OutputFailureIsNotSuccess()
    {
        await using var h = await PortalSeed();
        var before = await new SpaceAuditMetricsSnapshotProvider(h.Main.Db).GetSnapshotAsync();
        var response = await AuditedPortal(h, nameof(h.Controller.GetPortalPublishedScene),
            async () => await h.Controller.GetPortalPublishedScene(h.Site, default),
            resultFactory: value => new PortalAuditOutputFault(value));
        Assert.Equal(500, response.Status);
        await AssertPortalAudit(h, before, SpaceAuditOutcome.Failed, false);
    }
}
