using System.Data;
using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.Services.Pur;
using CP6.Entity.DomainModels.Sys;
using CP6.WebApi.Controllers.Pur;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP07_02z_manual_readiness_distinguishes_reader_visibility_from_stale_registration()
    {
        await using var h = await Seed();
        var f = await ConfigurePr(h);
        var buyer = Guid.NewGuid();
        var otherPolicy = Guid.NewGuid();
        h.Db.Sys_Users.Add(new() { Id = buyer, UserName = "readiness-buyer", RoleId = 72 });
        h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = "pur-pr", ScopeType = 5 });
        await h.Db.SaveChangesAsync();
        var db = h.Db.Database;
        Assert.Equal(1, await db.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_main_owner_v1.pr_access
            SELECT tenant_id,{buyer},legal,site,{otherPolicy},revision,requester,department,
                   business_date,valid_until,can_read,false,false
            FROM cp6_main_owner_v1.pr_access WHERE tenant_id={h.Tenant} AND subject={h.User}
            """));
        var saved = await f.Owner.CreateManual(Element(f.Manual with { Lines = [f.Manual.Lines[0]] }), default);
        var pr = saved.GetProperty("resource").GetProperty("id").GetGuid();

        async Task<string[]> SourceIssues(Guid reader)
        {
            var http = new DefaultHttpContext { User = CurrentPermissionContextTests.Principal(reader, h.Tenant) };
            var owner = PrOwner(h with { User = reader, Http = http }, h.Db, f.Participant);
            var view = await owner.ReadReadiness(pr, "", default);
            Assert.False(view.GetProperty("canSubmit").GetBoolean());
            foreach (var id in new[] { f.Policy, otherPolicy, f.Option })
                Assert.DoesNotContain(id.ToString("D"), view.GetRawText(), StringComparison.OrdinalIgnoreCase);
            return view.GetProperty("lines")[0].GetProperty("blockers").EnumerateArray()
                .Select(code => code.GetString()!).Where(code => code.StartsWith("SOURCE_", StringComparison.Ordinal)).ToArray();
        }

        // 两人看到同一张申请，申请人的来源始终有效，直到最后一步才使登记失效。
        var applicantIssues = await SourceIssues(h.User);
        var buyerIssues = await SourceIssues(buyer);
        Assert.Equal(1, await db.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_manual_options SET disclose_value=false
            WHERE tenant_id={h.Tenant} AND policy_id={f.Policy} AND option_id={f.Option}
            """));
        var hiddenIssues = await SourceIssues(h.User);
        Assert.Equal(1, await db.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_manual_options SET disclose_value=true,availability='STALE'
            WHERE tenant_id={h.Tenant} AND policy_id={f.Policy} AND option_id={f.Option}
            """));
        var staleIssues = await SourceIssues(h.User);
        Assert.Empty(applicantIssues);
        Assert.Equal(new[] { "SOURCE_UNREGISTERED" }, staleIssues);
        Assert.Equal(new[] { "SOURCE_VERIFICATION_RESTRICTED" }, buyerIssues);
        Assert.Equal(buyerIssues, hiddenIssues);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02a_current_revision_accounts_for_whole_leaves_and_hides_unreadable_requests()
    {
        await using var h = await Seed();
        var f = await ConfigurePr(h);
        await using var services = new ServiceCollection().AddSingleton(f.Owner).BuildServiceProvider();
        var db = h.Db.Database;
        var absent = Guid.NewGuid();
        Task<IActionResult> Read(Guid pr, string query = "?view=readiness")
        {
            var context = new DefaultHttpContext { RequestServices = services };
            context.Request.QueryString = new QueryString(query);
            return new PrSourceController { ControllerContext = new() { HttpContext = context } }.Draft(pr, default);
        }
        async Task<JsonElement> View(Guid pr, string query = "?view=readiness")
        {
            var result = Assert.IsType<JsonResult>(await Read(pr, query));
            Assert.Equal(200, result.StatusCode);
            return Assert.IsType<JsonElement>(result.Value);
        }
        async Task<byte[]> Hidden(Guid pr, string query = "?view=readiness")
        {
            var result = Assert.IsType<ObjectResult>(await Read(pr, query));
            Assert.Equal(404, result.StatusCode);
            return JsonSerializer.SerializeToUtf8Bytes(result.Value, WireJson);
        }
        static string[] Reasons(JsonElement view) =>
            view.GetProperty("blockers").EnumerateArray().Select(v => v.GetString()!).ToArray();

        var peg = f.Plan.Pegging[0];
        var plan = f.Plan with
        {
            Quantity = "100", Pegging = [peg with { Quantity = "40" }, f.Plan.Pegging[1] with { Quantity = "10" },
                peg with { SourceLineKey = "第三份", Quantity = "50" }]
        };
        f.Participant.Original = plan;
        var created = await f.Owner.Receive(f.Caller, Element(plan), default);
        var pr = created.GetProperty("prId").GetGuid();
        var mappings = created.GetProperty("lineMappings");
        Guid GrantAt(int i) => mappings[i].GetProperty("grantRef").GetProperty("id").GetGuid();
        var initial = await View(pr);
        Assert.True(initial.TryGetProperty("canSubmit", out var canSubmit), "登记申请缺少送审前只读投影");
        Assert.False(canSubmit.GetBoolean());
        Assert.Contains("APPROVAL_SOURCE_MISSING", Reasons(initial));
        Assert.Equal("100.00000000", initial.GetProperty("lines")[0].GetProperty("remaining").GetString());
        Assert.True((await View(pr, "")).TryGetProperty("revision", out _));

        // 隔离库模拟批准头与下游标识。占用、执行走已交付的 PR 参加者，不创建真实订单。
        await db.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_heads SET approval='APPLIED',document_state='APPROVED'
            WHERE tenant_id={h.Tenant} AND pr_id={pr}
            """);
        await using (var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            for (var i = 0; i < 2; i++)
            {
                var claim = Guid.NewGuid();
                var leaf = await f.Owner.RfqLeaf(tx.GetDbTransaction(), pr, GrantAt(i), 1, true, claim, default);
                if (i == 0)
                    await f.Owner.ExecutePoClaim(tx.GetDbTransaction(), leaf.Share with { NativeGrant = GrantAt(i), PrRevision = 1 }, claim,
                        Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), default);
            }
            await tx.CommitAsync();
        }
        var before = await PrOriginalBusinessVersions(h);
        var baseline = await Hidden(absent);
        var view = await View(pr);
        var first = view.GetProperty("lines")[0];
        Assert.Equal("1", view.GetProperty("businessRevision").GetString());
        Assert.Equal("PLAN", view.GetProperty("sourceKind").GetString());
        Assert.Equal("10.00000000", first.GetProperty("protected").GetString());
        Assert.Equal("40.00000000", first.GetProperty("executed").GetString());
        Assert.Equal("50.00000000", first.GetProperty("remaining").GetString());
        Assert.Equal(3, first.GetProperty("sources").GetArrayLength());
        Assert.All(first.GetProperty("sources").EnumerateArray(), s =>
            Assert.Equal(plan.SourceAllocationRef.Id, s.GetProperty("sourceId").GetString()));
        Assert.Equal("PLAN_ESTIMATE_NOT_PROVIDED", first.GetProperty("estimateReason").GetString());
        Assert.Equal(JsonValueKind.Null, first.GetProperty("estimateAmount").ValueKind);
        Assert.Equal(before, await PrOriginalBusinessVersions(h));

        await db.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_source_registry SET valid_until=clock_timestamp()-interval '1 minute'
            WHERE tenant_id={h.Tenant}
            """);
        Assert.Contains("SOURCE_UNREGISTERED", Reasons((await View(pr)).GetProperty("lines")[0]));
        await db.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_shares SET state='UNKNOWN',version=version+1
            WHERE tenant_id={h.Tenant} AND grant_id={GrantAt(2)}
            """);
        var uncertain = (await View(pr)).GetProperty("lines")[0];
        Assert.Equal(JsonValueKind.Null, uncertain.GetProperty("remaining").ValueKind);
        Assert.Contains("SHARE_UNKNOWN", Reasons(uncertain));

        var line = f.Manual.Lines[0];
        JsonElement Estimate(string currency, string unit = "EA") =>
            Element(new { kind = "KNOWN", amount = "1.2500", currencyCode = currency, priceUom = unit,
                basisRef = new PrNativeRef("SIMULATED", "估价依据", "1"), asOf = "2026-12-01T10:00:00.000Z" });
        var cny = line with { Estimate = Estimate("CNY"), Quantity = "2.00000001" };
        var usd = line with { ClientLineKey = "第二行", Estimate = Estimate("USD"), RequiredDateConstraint = "UNKNOWN",
            TechnicalBasis = line.TechnicalBasis with { Result = "UNKNOWN", EvidenceRef = null, RevisionRef = null } };
        var box = line with { ClientLineKey = "第三行", Estimate = Estimate("USD", "BOX") };
        foreach (var l in new[] { cny, usd, box })
            await db.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_main_owner_v1.pr_manual_options
                VALUES({h.Tenant},{f.Policy},'v1',{Guid.NewGuid()},{l.ItemKey},'EA','PURCHASE',
                       CAST({Text(l.TechnicalBasis)} AS jsonb),CAST({Text(l.Estimate)} AS jsonb),NULL,NULL)
                """);
        var manual = await f.Owner.CreateManual(Element(f.Manual with
            { Lines = [cny, usd, box, cny with { ClientLineKey = "第四行", Quantity = "2" }] }), default);
        var id = manual.GetProperty("resource").GetProperty("id").GetGuid();
        var draft = await View(id);
        Assert.False(draft.TryGetProperty("totals", out _));
        var lines = draft.GetProperty("lines");
        Assert.Equal(new[] { "CNY", "USD", "USD", "CNY" },
            lines.EnumerateArray().Select(l => l.GetProperty("currencyCode").GetString()));
        Assert.All(lines.EnumerateArray(), l => Assert.Equal("1.2500", l.GetProperty("estimateAmount").GetString()));
        Assert.Contains("TECHNICAL_BASIS_MISSING", Reasons(lines[1]));
        Assert.Contains("DATE_UNKNOWN", Reasons(lines[1]));
        Assert.Contains("SUPPLY_BASIS_MISSING", Reasons(lines[0]));
        Assert.Equal("BOX", lines[2].GetProperty("priceUom").GetString());
        Assert.Equal("ESTIMATE_UOM_MISMATCH", lines[2].GetProperty("estimateReason").GetString());

        // 模拟下一修订保留原叶，标识改用大写。旧分配不能重复计量。
        var original = await db.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_main_owner_v1.pr_revisions WHERE tenant_id={h.Tenant} AND pr_id={id}
            """).SingleAsync();
        var revision = JsonNode.Parse(original)!;
        revision["businessRevision"] = "2";
        var grantRef = revision["lines"]![0]!["sourceShares"]![0]!["grantRef"]!;
        var grant = grantRef["id"]!.GetValue<string>();
        grantRef["id"] = grant.ToUpperInvariant();
        var bytes = Canonical(Element(revision));
        await db.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_main_owner_v1.pr_revisions VALUES({h.Tenant},{id},2,{bytes},CAST({Text(Digest(bytes))} AS jsonb));
            INSERT INTO cp6_main_owner_v1.pr_lines SELECT tenant_id,pr_id,2,line_id,line_no,item,uom,quantity,body
                FROM cp6_main_owner_v1.pr_lines WHERE tenant_id={h.Tenant} AND pr_id={id} AND revision=1;
            INSERT INTO cp6_main_owner_v1.pr_assignments SELECT tenant_id,pr_id,2,line_id,grant_id
                FROM cp6_main_owner_v1.pr_assignments WHERE tenant_id={h.Tenant} AND pr_id={id} AND revision=1;
            UPDATE cp6_main_owner_v1.pr_heads SET business_revision=2,approval='STALE' WHERE tenant_id={h.Tenant} AND pr_id={id}
            """);
        var changed = await View(id, "?view=readiness&expectedRevision=1");
        Assert.Equal("2", changed.GetProperty("businessRevision").GetString());
        Assert.Contains("REVISION_CHANGED", Reasons(changed));
        Assert.Equal("2.00000001", changed.GetProperty("lines")[0].GetProperty("remaining").GetString());
        await CheckPrReaderGroup(h, async () => { await View(id); await View(pr); },
            async () => Assert.Equal(baseline, await Hidden(id)));

        // 模拟转移后两个头仍指向同一叶。原头已占用历史修订 1 和当前修订 2，另一头在修订 3 接收。
        var successor = Guid.NewGuid();
        revision["prId"] = successor;
        revision["businessRevision"] = "3";
        var transferred = Canonical(Element(revision));
        await db.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_main_owner_v1.pr_heads(tenant_id,pr_id,pr_no,creator,legal,site,business_revision)
                VALUES({h.Tenant},{successor},'模拟重组结果',{h.User},{UseLegal},'BPA',3);
            INSERT INTO cp6_main_owner_v1.pr_revisions VALUES({h.Tenant},{successor},3,{transferred},CAST({Text(Digest(transferred))} AS jsonb));
            INSERT INTO cp6_main_owner_v1.pr_lines SELECT tenant_id,{successor},3,line_id,line_no,item,uom,quantity,body
                FROM cp6_main_owner_v1.pr_lines WHERE tenant_id={h.Tenant} AND pr_id={id} AND revision=2;
            INSERT INTO cp6_main_owner_v1.pr_assignments SELECT tenant_id,{successor},3,line_id,grant_id
                FROM cp6_main_owner_v1.pr_assignments WHERE tenant_id={h.Tenant} AND pr_id={id} AND revision=2;
            INSERT INTO cp6_main_owner_v1.pr_slots VALUES({h.Tenant},{h.User},'MANUAL',{Guid.NewGuid()},
                CAST({Text(new { successor })} AS jsonb),{successor},{transferred})
            """);
        foreach (var target in new[] { id, successor })
        {
            var duplicate = (await View(target)).GetProperty("lines")[0];
            Assert.Equal(JsonValueKind.Null, duplicate.GetProperty("remaining").ValueKind);
            Assert.Contains("SHARE_INCONSISTENT", Reasons(duplicate));
            Assert.DoesNotContain("SOURCE_UNREGISTERED", Reasons(duplicate));
        }

        var foreign = Guid.NewGuid();
        var other = Guid.NewGuid();
        await db.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_main_owner_v1.pr_installations VALUES({other},'SIMULATED');
            INSERT INTO cp6_main_owner_v1.pr_heads(tenant_id,pr_id,pr_no,creator,legal,site,business_revision)
                VALUES({other},{foreign},'隔离样本',{h.User},{UseLegal},'BPA',1);
            INSERT INTO cp6_main_owner_v1.pr_revisions VALUES({other},{foreign},1,{original},CAST({Text(Digest(original))} AS jsonb));
            INSERT INTO cp6_main_owner_v1.pr_slots VALUES({other},{h.User},'MANUAL',{Guid.NewGuid()},CAST({Text(new { foreign })} AS jsonb),{foreign},{original})
            """);
        Assert.Equal(baseline, await Hidden(foreign));
        var legacy = new CP6.Entity.DomainModels.Pur.PurchaseRequest
            { PrNo = "SIMULATED-PR-OLD", RequestDate = new DateTime(2026, 12, 1) };
        h.Db.PurchaseRequests.Add(legacy);
        await h.Db.SaveChangesAsync();
        var oldReader = new PurchaseRequestService(h.Db, null!, null!, null!);
        Assert.Equal(legacy.Id, (await oldReader.GetAsync(legacy.PrNo))!.Id);
        Assert.Equal(baseline, await Hidden(legacy.Id));
        async Task Denied()
        {
            Assert.Equal(baseline, await Hidden(id, "?view=readiness&expectedRevision=999"));
            Assert.Equal(baseline, await Hidden(absent));
            Assert.Equal(baseline, await Hidden(pr));
        }
        await db.ExecuteSqlInterpolatedAsync($"UPDATE cp6_main_owner_v1.pr_access SET can_read=false WHERE tenant_id={h.Tenant}");
        await Denied();
        await db.ExecuteSqlInterpolatedAsync($"UPDATE cp6_main_owner_v1.pr_access SET can_read=true,legal='其他法人' WHERE tenant_id={h.Tenant}");
        await Denied();
        await db.ExecuteSqlInterpolatedAsync($"UPDATE cp6_main_owner_v1.pr_access SET legal={UseLegal} WHERE tenant_id={h.Tenant}");
        var scope = new Sys_RoleDataScope { RoleId = 72, ResourceKey = "pur-pr", ScopeType = 2 };
        h.Db.Sys_RoleDataScopes.Add(scope);
        await h.Db.SaveChangesAsync();
        await Denied();
        h.Db.Sys_RoleDataScopes.Remove(scope);
        var field = new Sys_RoleFieldPerm { RoleId = 72, ResourceKey = "pur-pr", FieldName = "Source", Access = 3 };
        h.Db.Sys_RoleFieldPerms.Add(field);
        await h.Db.SaveChangesAsync();
        await Denied();
        h.Db.Sys_RoleFieldPerms.Remove(field);
        await h.Db.SaveChangesAsync();
        var menus = h.Db.Sys_Menus.Where(m => m.MenuKey == "pur-pr");
        await menus.ExecuteUpdateAsync(s => s.SetProperty(m => m.Enable, false));
        await Denied();
        await menus.ExecuteUpdateAsync(s => s.SetProperty(m => m.Enable, true));
        await View(id);
        var menu = await menus.SingleAsync();
        await h.Db.Sys_RoleActions.Where(a => a.MenuId == menu.MenuId && a.RoleId == 72 && a.ActionCode == "query").ExecuteDeleteAsync();
        await Denied();
    }

    private static async Task CheckPrReaderGroup(Harness h, Func<Task> readable, Func<Task> hidden)
    {
        var group = "pr_read_" + Guid.NewGuid().ToString("N");
        var member = "pr_member_" + Guid.NewGuid().ToString("N");
        string[] sources = ["Sys_User","Sys_Role","Sys_Dept","Sys_UserRole","Sys_RoleMenu","Sys_Menu","Sys_MenuAction",
            "Sys_RoleAction","Sys_RoleDataScope","Sys_RoleFieldPerm","Sys_Tenant"];
        var tables = h.Db.Model.GetEntityTypes().Where(e => sources.Contains(e.ClrType.Name))
            .Select(e => "public.\"" + e.GetTableName() + "\"").ToArray();
        Assert.Equal(sources.Length, tables.Length);
        var db = h.Db.Database;
        // 仅隔离集群的随机角色，成员无直接业务授权。先切换身份再进入读事务。
        await using var roles = db.GetDbConnection().CreateCommand();
        roles.CommandText = $"""
            CREATE ROLE {group} NOLOGIN;
            CREATE ROLE {member} LOGIN INHERIT;
            GRANT USAGE ON SCHEMA public,cp6_main_owner_v1,cp6_authentication_v1,cp6_platform_admin_guard_v1 TO {group};
            GRANT SELECT ON {string.Join(",", tables)},cp6_authentication_v1.identity_admission_revisions,
              cp6_platform_admin_guard_v1.root,cp6_main_owner_v1.pr_installations,cp6_main_owner_v1.pr_heads,
              cp6_main_owner_v1.pr_revisions,cp6_main_owner_v1.pr_slots,cp6_main_owner_v1.pr_lines,
              cp6_main_owner_v1.pr_assignments,cp6_main_owner_v1.pr_shares,cp6_main_owner_v1.pr_roots,
              cp6_main_owner_v1.pr_claims,cp6_main_owner_v1.pr_outbox TO {group};
            GRANT UPDATE(revision) ON cp6_platform_admin_guard_v1.root TO {group};
            GRANT EXECUTE ON FUNCTION cp6_main_owner_v1.pr_access_for(uuid,uuid),
              cp6_main_owner_v1.pr_registry_for(uuid,jsonb),cp6_main_owner_v1.pr_options_for(uuid,uuid,text) TO {group};
            GRANT {group} TO {member};
            SET ROLE {member}
            """;
        await roles.ExecuteNonQueryAsync();
        try
        {
            Assert.Equal(member, await db.SqlQueryRaw<string>("SELECT current_user::text AS \"Value\"").SingleAsync());
            await readable();
            roles.CommandText = $"RESET ROLE; REVOKE {group} FROM {member}; SET ROLE {member}";
            await roles.ExecuteNonQueryAsync();
            await hidden();
            // 撤组后连模式 USAGE 也已失去，按目录 OID 核验，避免先解析受限的限定表名。
            Assert.False(await db.SqlQueryRaw<bool>("""
                SELECT has_schema_privilege(current_user,n.oid,'USAGE') OR has_table_privilege(current_user,c.oid,'SELECT') AS "Value"
                FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid=c.relnamespace
                WHERE n.nspname='cp6_main_owner_v1' AND c.relname='pr_heads'
                """).SingleAsync());
        }
        finally { await db.ExecuteSqlRawAsync("RESET ROLE"); }
    }
}
