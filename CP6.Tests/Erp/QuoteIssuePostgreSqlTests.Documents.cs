using System.Security.Cryptography;
using System.Security.Claims;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Plm;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Erp;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    // 仅模拟工程方给出的条件裁定。报价仍经选源、送审、审批、封存和数据库原版读取。
    private sealed class ConditionalEngineering(QuoteFixture fixture, EngineeringQuoteConditionV1[] conditions)
        : IEngineeringQuoteOwnerV1
    {
        public Task<EngineeringQuoteDecisionV1?> QueryForAdmissionAsync(CP6Context context, NpgsqlTransaction transaction,
            EngineeringQuoteQueryV1 query, CancellationToken ct) => QueryAsync(query, ct);
        public Task<EngineeringQuoteDecisionV1?> QueryAsync(EngineeringQuoteQueryV1 query, CancellationToken ct)
        {
            var p = fixture.Policy;
            Assert.Equal("CONDITIONAL_FORMAL", query.Subject.Mode);
            var basis = new EngineeringQuoteBasisV1(query.Decision, p.Product, p.Specification, p.Mapping,
                p.ProductType, query.Subject.Mode, null, "CONDITIONAL", [], conditions, p.ValidUntil);
            return Task.FromResult<EngineeringQuoteDecisionV1?>(new(Digest(query), query.Subject.Mode, basis,
                true, [], query.Policy, query.Decision, Digest(basis), fixture.Clock.Now));
        }
        public Task<EngineeringQuoteDecisionV1> RecheckForAdmissionAsync(CP6Context context, NpgsqlTransaction transaction,
            EngineeringQuoteQueryV1 query, EngineeringQuoteDecisionV1 observed, CancellationToken ct) => Task.FromResult(observed);
        public Task<EngineeringQuoteOriginalV1?> ReadAsync(EngineeringQuoteRefV1 reference, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    // 隔离 I16 夹具。只提供明确指定的字体原件，生产不装配。
    private sealed class TemplateFixture : IQuoteTemplateSourceV1
    {
        internal QuoteTemplateOriginalV1 Template = Create("simhei.ttf");
        internal Func<Task>? OnHold;
        internal bool Withdrawn;
        internal static QuoteTemplateOriginalV1 Create(string name)
        {
            var bytes = File.ReadAllBytes(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), name));
            var font = Convert.ToHexStringLower(SHA256.HashData(bytes));
            var layout = new QuoteLayoutV1(595, 842, 42, 11, 18);
            var fields = new[] { "QUOTE", "CUSTOMER", "LINES", "TAX", "TERMS", "VALIDITY", "ENGINEERING", "ROUNDING" };
            var spec = new QuoteTemplateSpecV1("STANDARD", "v1", "zh-CN", fields, layout, Digest(layout), font);
            return new(spec, Digest(spec), bytes, DateTimeOffset.UtcNow.AddHours(1));
        }
        public async Task<QuoteTemplateOriginalV1[]> ReadAsync(QuoteTemplateScopeV1 scope, NpgsqlTransaction transaction,
            bool hold, CancellationToken ct)
        {
            Assert.NotNull(transaction.Connection);
            Assert.NotEqual(Guid.Empty, scope.Actor);
            if (hold && OnHold != null) await OnHold();
            return Withdrawn ? [] : [Template];
        }
    }

    private static QuoteIssueController DocumentController(DemoQuote quote, Guid key, string tag, TemplateFixture? source)
    {
        var controller = new QuoteIssueController(quote.Owner, source)
        {
            ControllerContext = new() { HttpContext = new DefaultHttpContext() }
        };
        controller.Request.Headers.IfMatch = tag;
        controller.Request.Headers["Idempotency-Key"] = key.ToString("D").ToUpperInvariant();
        return controller;
    }

    private static T DocumentData<T>(IActionResult reply, QuoteIssueController controller)
    {
        Assert.Equal("no-store", controller.Response.Headers.CacheControl.ToString());
        var ok = Assert.IsType<OkObjectResult>(reply);
        return JsonSerializer.SerializeToElement(ok.Value, JsonSerializerOptions.Web).GetProperty("data")
            .Deserialize<T>(JsonSerializerOptions.Web)!;
    }

    private static async Task<QuoteTemplateReadV1> Templates(DirectQuote f, TemplateFixture source)
    {
        var controller = DocumentController(f.Quote, Guid.NewGuid(), f.Seal.ETag, source);
        return DocumentData<QuoteTemplateReadV1>(await controller.Templates(f.Quote.Root, new(1), default), controller);
    }

    private static async Task<QuotePreviewV1> Generate(DirectQuote f, TemplateFixture source, Guid key,
        QuoteTemplateReadV1 options, bool check = false)
    {
        var controller = DocumentController(f.Quote, key, options.ControlTag, source);
        var input = new QuotePreviewInputV1(options.Templates.Single(), options.PreviousPlanId, false);
        var reply = check ? await controller.CheckPreview(f.Quote.Root, 1, input, default)
            : await controller.IssuePreview(f.Quote.Root, 1, input, default);
        return DocumentData<QuotePreviewCheckV1>(reply, controller).Plan!;
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0441B_Real_seal_pdf_readback_and_ordinary_writer()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer);
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "document.read");
        var menu = await h.Db.Sys_Menus.SingleAsync(x => x.MenuKey == FormalQuoteOwnerV1.Resource);
        await h.Db.Sys_RoleActions.Where(a => a.MenuId == menu.MenuId && a.ActionCode == "costbasis.read").ExecuteDeleteAsync();
        var group = "doc_writer_" + Guid.NewGuid().ToString("N");
        var member = "doc_user_" + Guid.NewGuid().ToString("N");
        var grants = QuoteGroupGrants(group, member) +
            $" GRANT UPDATE(state,payload) ON cp6_quote_v1.document_plans TO {group};";
        await h.Db.Database.ExecuteSqlRawAsync(grants);
        await using var business = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await business.Database.OpenConnectionAsync();
        var change = $"SET ROLE {member}";
        await business.Database.ExecuteSqlRawAsync(change);
        try
        {
            var restricted = f with { Quote = f.Quote with { Owner = DirectOwner(h with { Db = business }, f) } };
            var source = new TemplateFixture();
            var options = await Templates(restricted, source);
            var key = Guid.NewGuid();
            var plan = await Generate(restricted, source, key, options);
            if (Environment.GetEnvironmentVariable("WP0441_ARTIFACTS") is { } folder)
                await File.WriteAllTextAsync(Path.Combine(folder, "serialized-preview.json"),
                    JsonSerializer.Serialize(new { options, result = new QuotePreviewCheckV1("REGISTERED", plan) },
                        JsonSerializerOptions.Web));
            Assert.Equal(plan, await Generate(restricted, source, key, options));
            Assert.Equal(plan, await Generate(restricted, source, key, options, true));
            Assert.Equal(plan, (await Templates(restricted, source)).Latest);
            var pdf = await h.Db.Database.SqlQuery<byte[]>($"""
                SELECT payload AS "Value" FROM cp6_quote_v1.document_plans WHERE tenant_id={h.Tenant} AND plan_id={plan.PlanId}
                """).SingleAsync();
            Assert.Equal(plan.ByteLength, pdf.Length);
            await ParseQuotation(pdf, f.Seal.State.Version!.Content);
            Assert.Equal(f.Seal.ETag, (await f.Quote.Owner.ReadAsync(f.Quote.Root)).ETag);
            var revoke = $"REVOKE {group} FROM {member}";
            await h.Db.Database.ExecuteSqlRawAsync(revoke);
            Assert.False(await business.Database.SqlQueryRaw<bool>("""
                SELECT has_schema_privilege(current_user,'cp6_quote_v1','USAGE') AS "Value"
                """).SingleAsync());
            Assert.False(await h.Db.Database.SqlQuery<bool>($"""
                SELECT has_table_privilege({member},'cp6_quote_v1.document_plans','SELECT') AS "Value"
                """).SingleAsync());
        }
        finally { await business.Database.ExecuteSqlRawAsync("RESET ROLE"); }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0441B_Required_content_templates_and_hidden_rejections()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer);
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "document.read");
        var source = new TemplateFixture();
        var options = await Templates(f, source);
        var input = new QuotePreviewInputV1(options.Templates.Single(), null, false);
        var sealedVersion = f.Seal.State.Version!;
        var body = sealedVersion.Content.Body;
        foreach (var missing in new[] { body with { Customer = null }, body with { ValidUntilUtc = null }, body with { Lines = [] } })
        {
            var content = sealedVersion.Content with { Body = missing };
            Assert.Throws<OrderPriceCorrectionException>(() => QuotePdfV1.Render(
                sealedVersion with { Content = content, Digest = Digest(content) }, source.Template));
        }
        var key = Guid.NewGuid();
        async Task<string> Reject(int status, QuotePreviewInputV1? request = null, string? tag = null, long number = 1,
            Guid? root = null, bool check = false)
        {
            var c = DocumentController(f.Quote, key, tag ?? options.ControlTag, source);
            var result = check ? await c.CheckPreview(root ?? f.Quote.Root, number, request ?? input, default)
                : await c.IssuePreview(root ?? f.Quote.Root, number, request ?? input, default);
            var error = Assert.IsType<ObjectResult>(result);
            Assert.Equal(status, error.StatusCode);
            Assert.Equal("no-store", c.Response.Headers.CacheControl.ToString());
            return JsonSerializer.Serialize(error.Value);
        }
        var hidden = await Reject(404, number: 9);
        var absent = DocumentController(f.Quote, key, f.Seal.ETag, null);
        Assert.Equal(503, Assert.IsType<ObjectResult>(await absent.Templates(f.Quote.Root, new(1), default)).StatusCode);
        Assert.Equal("no-store", absent.Response.Headers.CacheControl.ToString());
        Assert.Equal(hidden, await Reject(404, root: Guid.NewGuid()));
        Assert.Equal(hidden, await Reject(404, number: 9, check: true));
        await Reject(412, tag: $"\"QTN-CONTROL:{Guid.NewGuid():D}:1:1\"");
        await Reject(400, tag: "W/" + options.ControlTag);
        await Reject(400, tag: options.ControlTag + "," + options.ControlTag);
        Assert.Contains("SUBMIT_ESTIMATE", await Reject(422, input with { SubmitEstimate = true }));
        foreach (var choice in new[] { input.Template with { Version = "v2" }, input.Template with { Locale = "en" },
            input.Template with { TemplateId = "OTHER" }, input.Template with { TemplateDigest = new string('0', 64) } })
            await Reject(409, input with { Template = choice });
        var original = source.Template;
        var spec = original.Spec with { Fields = [.. original.Spec.Fields, "COST"] };
        source.Template = original with { Spec = spec, Digest = Digest(spec) };
        await Reject(422);
        source.Template = original with { Font = [1, 2, 3] };
        await Reject(422);
        var latin = TemplateFixture.Create("arial.ttf");
        source.Template = latin;
        var latinOptions = await Templates(f, source);
        Assert.Contains("QUOTE_FONT_GLYPH_MISSING", await Reject(422, input with { Template = latinOptions.Templates.Single() }));
        source.Template = original;
        source.OnHold = () => { source.Withdrawn = true; return Task.CompletedTask; };
        await Reject(409);
        source.Withdrawn = false;
        source.OnHold = () => { f.Quote.Host.Enabled = false; return Task.CompletedTask; };
        Assert.Equal(hidden, await Reject(404));
        f.Quote.Host.Enabled = true;
        source.OnHold = async () =>
        {
            var vault = new QuoteIssueStoreV1(h.Db, ScopeEnvironment, "REAL", f.Quote.Protection);
            var control = (await vault.Control(f.Quote.Root, 1, false, default))! with
            {
                Revision = 2, ETag = $"\"QTN-CONTROL:{f.Quote.Root:D}:1:2\""
            };
            var bytes = vault.Seal($"control/{f.Quote.Root:D}/1/2", control);
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_quote_v1.controls VALUES({h.Tenant},{f.Quote.Root},1,2,'DRAFT',{bytes})
                """);
        };
        await Reject(412);
        var menu = await h.Db.Sys_Menus.SingleAsync(x => x.MenuKey == FormalQuoteOwnerV1.Resource);
        source.OnHold = async () => await h.Db.Sys_RoleActions.Where(a => a.MenuId == menu.MenuId && a.ActionCode == "issue")
            .ExecuteDeleteAsync();
        Assert.Equal(hidden, await Reject(404));
        source.OnHold = null;
        await h.Db.Sys_RoleActions.Where(a => a.MenuId == menu.MenuId && a.ActionCode == "document.read").ExecuteDeleteAsync();
        Assert.Equal(hidden, await Reject(404));
        Assert.Equal(hidden, await Reject(404, check: true));
        Assert.False(await h.Db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_quote_v1.document_plans WHERE tenant_id={h.Tenant}) AS "Value"
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0441B_Serialization_lost_commit_concurrent_replay_and_integrity()
    {
        var probe = new QuoteCommitProbe();
        await using var h = await Seed(probe);
        var f = await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer);
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "document.read");
        var source = new TemplateFixture();
        var options = await Templates(f, source);
        var key = Guid.NewGuid();
        var check = DocumentController(f.Quote, key, options.ControlTag, source);
        Assert.Equal("NOT_OBSERVED", DocumentData<QuotePreviewCheckV1>(await check.CheckPreview(
            f.Quote.Root, 1, new(options.Templates.Single(), null, false), default), check).Knowledge);
        source.OnHold = () => { probe.Armed = true; return Task.CompletedTask; };
        var controller = DocumentController(f.Quote, key, options.ControlTag, source);
        var request = new QuotePreviewInputV1(options.Templates.Single(), null, false);
        var unknown = Assert.IsType<ObjectResult>(await controller.IssuePreview(f.Quote.Root, 1, request, default));
        Assert.Contains("OPERATIONS_OUTCOME_UNKNOWN", JsonSerializer.Serialize(unknown.Value));
        Assert.Equal(2, probe.Attempts);
        source.OnHold = null;
        var plan = await Generate(f, source, key, options, true);
        var changed = Assert.IsType<ObjectResult>(await controller.IssuePreview(f.Quote.Root, 1,
            request with { SubmitEstimate = true }, default));
        Assert.Equal(409, changed.StatusCode);
        var conflict = DocumentData<QuotePreviewCheckV1>(await controller.CheckPreview(f.Quote.Root, 1,
            request with { SubmitEstimate = true }, default), controller);
        Assert.Equal("CONFLICT", conflict.Knowledge);
        Assert.Equal(key, conflict.Attempt!.CommandKey);
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var second = f with { Quote = f.Quote with { Owner = DirectOwner(h with { Db = other }, f) } };
        var latest = await Templates(f, source);
        var next = Guid.NewGuid();
        var both = await Task.WhenAll(Generate(f, source, next, latest), Generate(second, source, next, latest));
        Assert.Equal(both[0], both[1]);
        var late = DocumentController(second.Quote, Guid.NewGuid(), latest.ControlTag, source);
        var refused = Assert.IsType<ObjectResult>(await late.IssuePreview(f.Quote.Root, 1,
            request with { PreviousPlanId = plan.PlanId }, default));
        Assert.Equal(409, refused.StatusCode);
        Assert.Contains("QUOTE_PREVIEW_CHANGED", JsonSerializer.Serialize(refused.Value));
        Assert.Equal(2, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_quote_v1.document_plans WHERE tenant_id={h.Tenant}
            """).SingleAsync());
        foreach (var column in new[] { "payload", "sha256" })
        {
            if (column == "payload")
                await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE cp6_quote_v1.document_plans SET payload=set_byte(payload,0,0) WHERE plan_id={plan.PlanId}
                    """);
            else
                await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE cp6_quote_v1.document_plans SET sha256=repeat('0',64) WHERE plan_id={both[0].PlanId}
                    """);
            var c = DocumentController(f.Quote, column == "payload" ? key : next, options.ControlTag, source);
            var error = Assert.IsType<ObjectResult>(await c.CheckPreview(f.Quote.Root, 1,
                column == "payload" ? request : request with { PreviousPlanId = plan.PlanId }, default));
            Assert.Equal(503, error.StatusCode);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0441C_Customer_language_for_modes_rounding_and_deadlines()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer, conditions: [
            new("TOOLING", "BEFORE_EXECUTION", "投产前\t复核工装", "ENG.REV", "MANUFACTURING"),
            new("ORDER", "APPLICABILITY", "复核尺寸", "ENG.REV", "ORDER_CONFIRM")]);
        var version = f.Seal.State.Version!;
        var template = TemplateFixture.Create("simhei.ttf");
        await ParseQuotation(QuotePdfV1.Render(version, template), version.Content);
        var minute = new DateTimeOffset(version.Content.SealedAt.Year + 1, 12, 31, 23, 59, 0, TimeSpan.Zero);
        foreach (var until in new[] { minute, minute.AddMinutes(1).AddTicks(-1) })
        {
            var sample = version.Content with { Body = version.Content.Body with { ValidUntilUtc = until } };
            await ParseQuotation(QuotePdfV1.Render(version with { Content = sample, Digest = Digest(sample) }, template), sample);
        }
        var content = version.Content with { Body = version.Content.Body with { Mode = "FUTURE" } };
        Assert.Throws<OrderPriceCorrectionException>(() =>
            QuotePdfV1.Render(version with { Content = content, Digest = Digest(content) }, template));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0441B_Conditional_seal_prints_each_requirement_and_deadline()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer, conditions: [
            new("TOOLING", "BEFORE_EXECUTION", "投产前\t复核工装适用性", "ENG.REV", "MANUFACTURING"),
            new("ORDER", "APPLICABILITY", "确认订单前复核尺寸", "ENG.REV", "ORDER_CONFIRM")]);
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "document.read");
        var source = new TemplateFixture();
        var plan = await Generate(f, source, Guid.NewGuid(), await Templates(f, source));
        var pdf = await h.Db.Database.SqlQuery<byte[]>($"""
            SELECT payload AS "Value" FROM cp6_quote_v1.document_plans WHERE tenant_id={h.Tenant} AND plan_id={plan.PlanId}
            """).SingleAsync();
        var version = (await f.Quote.Owner.ReadAsync(f.Quote.Root, 1)).State.Version!;
        Assert.Equal(2, version.Content.Engineering.Basis!.Conditions.Length);
        Assert.Contains('\t', version.Content.Engineering.Basis.Conditions[0].Text);
        await ParseQuotation(pdf, version.Content);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0441B_Conditional_seal_without_requirements_leaves_no_plan()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer, conditions: []);
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "document.read");
        var source = new TemplateFixture();
        var options = await Templates(f, source);
        var controller = DocumentController(f.Quote, Guid.NewGuid(), options.ControlTag, source);
        var response = Assert.IsType<ObjectResult>(await controller.IssuePreview(f.Quote.Root, 1,
            new(options.Templates.Single(), null, false), default));
        Assert.Equal(422, response.StatusCode);
        Assert.Contains("QUOTE_DOCUMENT_INCOMPLETE", JsonSerializer.Serialize(response.Value));
        Assert.False(await h.Db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_quote_v1.document_plans WHERE tenant_id={h.Tenant}) AS "Value"
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0441B_Line_subtotals_are_independent_of_grand_total()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer);
        var version = f.Seal.State.Version!;
        var v = version.Content;
        var first = v.Body.Lines.Single() with { PrintTotal = false, LineTerms = "分批\t交货" };
        var second = first with { LineId = Guid.NewGuid(), DisplaySequence = first.DisplaySequence + 1,
            UnitPrice = "2300", PrintTotal = true, LineTerms = "整批交货" };
        var source = v.Sources.Lines.Single();
        var sources = v.Sources with { Lines = [source, source with { LineId = second.LineId,
            Price = source.Price! with { UnitPrice = second.UnitPrice } }] };
        foreach (var print in new[] { true, false })
        {
            var body = v.Body with { Lines = [first, second], Terms = v.Body.Terms with { PrintTotal = print } };
            var content = v with { Body = body, Sources = sources, Totals = Calculate(body, sources, v.SealedAt) };
            Assert.NotEqual(content.Totals.Lines[1].Net, content.Totals.Net);
            await ParseQuotation(QuotePdfV1.Render(version with { Content = content, Digest = Digest(content) },
                TemplateFixture.Create("simhei.ttf")), content);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0441B_Offer_collision_checks_actual_preview_scope_before_conflict()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer);
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "document.read");
        var source = new TemplateFixture();
        var key = Guid.NewGuid();
        var plan = await Generate(f, source, key, await Templates(f, source));
        var q = f.Quote;
        var draft = await q.Owner.ExecuteAsync(q.Command(f.Seal, "REVISE"));
        var selected = await q.Owner.LookupOfferAsync(q.Root, draft.ETag, new("MANUAL", q.Body));
        var input = new QuoteOfferRequestV1("SAVE", q.Root, "核对旧编号", q.Body, selected.Context);
        var old = DocumentController(q, key, plan.ControlTag, source);
        Assert.Equal(plan, DocumentData<QuotePreviewCheckV1>(
            await old.CheckPreview(q.Root, 1, plan.Request, default), old).Plan);
        async Task<byte[]> Reply(Guid id, int status, bool write = false, bool recover = false,
            QuoteOfferRequestV1? body = null)
        {
            var controller = OfferController(q, id, draft.ETag);
            var result = recover ? await controller.Recover(id, default) : write
                ? await controller.Save(input.QuoteId, body ?? input, default) : await controller.Check(id, input, default);
            var response = Assert.IsType<ObjectResult>(result);
            Assert.Equal(status, response.StatusCode);
            Assert.Equal("no-store", controller.Response.Headers.CacheControl.ToString());
            return JsonSerializer.SerializeToUtf8Bytes(response.Value);
        }
        var missing = await Reply(Guid.NewGuid(), 404, recover: true);
        async Task Hidden()
        {
            Assert.Equal(missing, await Reply(key, 404, recover: true));
            var denied = await Reply(key, 404, write: true);
            Assert.True(JsonDocument.Parse(denied).RootElement.GetProperty("noEffectProven").GetBoolean());
            if (!q.Host.Enabled)
            {
                // 在同一个 PUT 里复用原号、标签和正文，仅改变该号是否被预览占用。
                await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE cp6_quote_v1.document_plans SET command_key={Guid.NewGuid()} WHERE plan_id={plan.PlanId}
                    """);
                Assert.Equal(denied, await Reply(key, 404, write: true));
                await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE cp6_quote_v1.document_plans SET command_key={key} WHERE plan_id={plan.PlanId}
                    """);
            }
            // 核对入口查空会试办并回滚，必须和该入口自身的空号答复对照。
            async Task<byte[]> Check(Guid id)
            {
                var c = OfferController(q, id, draft.ETag);
                var response = Assert.IsType<OkObjectResult>(await c.Check(id, input, default));
                Assert.Equal(200, response.StatusCode);
                Assert.Equal("no-store", c.Response.Headers.CacheControl.ToString());
                return JsonSerializer.SerializeToUtf8Bytes(response.Value);
            }
            Assert.Equal(await Check(Guid.NewGuid()), await Check(key));
            if (q.Host.Enabled) Assert.Equal(draft.ETag, (await q.Owner.ReadAsync(q.Root)).ETag);
        }
        Assert.Contains("COMMAND_KEY_REUSED", System.Text.Encoding.UTF8.GetString(await Reply(key, 409)));
        Assert.Equal(await Reply(key, 409), await Reply(key, 409, write: true));
        q.Host.Enabled = false;
        await Hidden();
        q.Host.Enabled = true;
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_quote_v1.document_plans SET environment_id={Guid.NewGuid()} WHERE plan_id={plan.PlanId}
            """);
        await Hidden();
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_quote_v1.document_plans SET environment_id={ScopeEnvironment} WHERE plan_id={plan.PlanId}
            """);
        var absentVersion = DocumentController(q, key, plan.ControlTag, source);
        var absent = Assert.IsType<ObjectResult>(await absentVersion.CheckPreview(q.Root, 9, plan.Request, default));
        Assert.Equal(404, absent.StatusCode);
        Assert.Equal(missing, JsonSerializer.SerializeToUtf8Bytes(absent.Value));
        var menu = await h.Db.Sys_Menus.SingleAsync(x => x.MenuKey == FormalQuoteOwnerV1.Resource);
        Assert.True(await h.Db.Sys_RoleActions.Where(a => a.MenuId == menu.MenuId && a.ActionCode == "document.read")
            .ExecuteDeleteAsync() > 0);
        // 只撤文档读权，重新选源保证稿件本身仍能办理。
        input = input with { Context = (await q.Owner.LookupOfferAsync(q.Root, draft.ETag, new("MANUAL", q.Body))).Context };
        var mismatch = input with { Body = q.Body with { Title = "选源后改稿" } };
        var stale = await Reply(key, 412, write: true, body: mismatch);
        Assert.Contains("QUOTE_CONTEXT_STALE", System.Text.Encoding.UTF8.GetString(stale));
        Assert.True(JsonDocument.Parse(stale).RootElement.GetProperty("noEffectProven").GetBoolean());
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_quote_v1.document_plans SET command_key={Guid.NewGuid()} WHERE plan_id={plan.PlanId}
            """);
        Assert.Equal(stale, await Reply(key, 412, write: true, body: mismatch));
        await AssertOfferCheck(q, key, draft.ETag, input, null);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_quote_v1.document_plans SET command_key={key} WHERE plan_id={plan.PlanId}
            """);
        async Task<long> Operations() => await h.Db.Database.SqlQuery<long>($"""
            SELECT count(*) AS "Value" FROM cp6_main_owner_v1.operations WHERE tenant_id={h.Tenant}
            """).SingleAsync();
        var before = await Operations();
        await Hidden();
        Assert.Equal(before, await Operations());
        Assert.False(await h.Db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_quote_v1.selections WHERE tenant_id={h.Tenant}
                AND quote_id={q.Root} AND revision>{draft.State.Revision}) AS "Value"
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0441B_Recovery_scope_uses_authenticated_actor_and_delegation()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer);
        var principal = Guid.NewGuid();
        foreach (var acting in new[] { null, principal.ToString("D"), "无效" })
        {
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, h.User.ToString("D"))], "隔离身份");
            if (acting != null) identity.AddClaim(new Claim("impersonator_id", acting));
            var controller = new FormalQuoteController(f.Quote.Owner)
            {
                ControllerContext = new() { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) } }
            };
            var reply = Assert.IsType<OkObjectResult>(await controller.Read(f.Quote.Root, null, default));
            var scope = JsonSerializer.SerializeToElement(reply.Value, JsonSerializerOptions.Web)
                .GetProperty("data").GetProperty("recoveryScope");
            if (acting == "无效") { Assert.Equal(JsonValueKind.Null, scope.ValueKind); continue; }
            Assert.Equal(h.Tenant, scope.GetProperty("tenantId").GetGuid());
            Assert.Equal(ScopeEnvironment, scope.GetProperty("environmentId").GetGuid());
            Assert.Equal(h.User, scope.GetProperty("actorId").GetGuid());
            Assert.Equal(acting ?? "SELF", scope.GetProperty("impersonatorId").GetString());
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0441B_Font_rotation_is_bounded_before_global_registration()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer);
        var version = f.Seal.State.Version!;
        var original = TemplateFixture.Create("simhei.ttf");
        QuotePdfV1.Render(version, original);
        var latin = TemplateFixture.Create("arial.ttf");
        var missing = Assert.Throws<OrderPriceCorrectionException>(() => QuotePdfV1.Render(version, latin));
        Assert.Equal("QUOTE_FONT_GLYPH_MISSING", missing.Message);
        var resolver = PdfSharp.Fonts.GlobalFontSettings.FontResolver!;
        Assert.Throws<OrderPriceCorrectionException>(() => resolver.GetFont("CP6-" + latin.Spec.FontDigest));
        // 用同一接纳器的独立实例压满两种限额，避免耗尽其他用例共享的进程名额。
        Assert.Equal(8, QuotePdfV1.MaxFonts);
        Assert.Equal(128 * 1024 * 1024, QuotePdfV1.MaxFontBytes);
        var count = new QuotePdfV1.Fonts();
        var accepted = await Task.WhenAll(Enumerable.Range(0, 16).Select(i => Task.Run(() =>
        {
            try { count.Admit($"face-{i}", [(byte)i]); return true; }
            catch (OrderPriceCorrectionException e) when (e.Message == "QUOTE_FONT_CAPACITY_EXCEEDED") { return false; }
        })));
        Assert.Equal(8, accepted.Count(x => x));
        var bytes = new QuotePdfV1.Fonts(maxBytes: 5);
        bytes.Admit("A", [1, 2, 3]);
        bytes.Admit("B", [4, 5]);
        var full = Assert.Throws<OrderPriceCorrectionException>(() => bytes.Admit("C", [6]));
        Assert.Equal(422, full.Status);
        Assert.Equal("QUOTE_FONT_CAPACITY_EXCEEDED", full.Message);
        bytes.Admit("A", [1, 2, 3]);
        Assert.Equal(new byte[] { 1, 2, 3 }, bytes.GetFont("A"));
        Assert.Throws<OrderPriceCorrectionException>(() => bytes.GetFont("C"));
        Assert.NotEmpty(QuotePdfV1.Render(version, original));
    }

    private static async Task ParseQuotation(byte[] pdf, QuoteVersionV1 content, bool many = false)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "CP6.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var process = new System.Diagnostics.ProcessStartInfo(Environment.GetEnvironmentVariable("WP0441_NODE") ?? "node")
        {
            WorkingDirectory = Path.Combine(root.FullName, "cp6.web"),
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true
        };
        process.ArgumentList.Add("scripts/check-quote-preview.mjs");
        using var reader = System.Diagnostics.Process.Start(process)!;
        var output = reader.StandardOutput.ReadToEndAsync();
        var error = reader.StandardError.ReadToEndAsync();
        await reader.StandardInput.BaseStream.WriteAsync(pdf);
        reader.StandardInput.Close();
        await reader.WaitForExitAsync();
        Assert.True(reader.ExitCode == 0, await error);
        var pages = JsonSerializer.Deserialize<string[]>((await output).Trim().Split('\n').Last())!;
        Assert.True(pages.Length >= (many ? 2 : 1));
        var text = string.Concat(pages).Replace(" ", "");
        void Has(string value) => Assert.Contains(value.Replace("\t", "").Replace(" ", ""), text);
        Has(content.Body.Title);
        Has(content.Sources.CustomerDisplay);
        Has(content.Sources.CustomerKey);
        var until = content.Body.ValidUntilUtc!.Value.UtcDateTime;
        var minute = until.AddTicks(-(until.Ticks % TimeSpan.TicksPerMinute));
        Has(FormattableString.Invariant($"有效期至 {minute:yyyy年MM月dd日 HH:mm}（UTC）"));
        Assert.DoesNotContain(content.Body.ValidUntilUtc.Value.ToString("O"), text);
        Has("币种" + content.Body.Currency);
        Has("税率" + content.Sources.TaxRate + "%");
        Has("工程条件");
        Has(content.Body.Mode == "CONDITIONAL_FORMAL" ? "附条件正式报价" : "标准正式报价");
        foreach (var condition in content.Engineering.Basis!.Conditions)
        {
            Has($"条件要求{condition.Text}履行节点{(condition.RequiredBefore == "MANUFACTURING" ? "投产前" : "确认订单前")}");
            Assert.DoesNotContain(condition.Owner, text);
            Assert.DoesNotContain(condition.ConditionId + ":", text);
        }
        Has("累计净额");
        Has("累计税额");
        Has("取偶数");
        foreach (var code in new[] { "F(b)", "G(b)", "HALF_EVEN", "STANDARD_FORMAL", "CONDITIONAL_FORMAL", "MANUFACTURING", "ORDER_CONFIRM" })
            Assert.DoesNotContain(code, text);
        if (content.Body.Terms.PaymentCondition is { } payment) Has(payment);
        var end = text.IndexOf("商务条款", StringComparison.Ordinal);
        var subtotal = text.IndexOf("合计净额", StringComparison.Ordinal);
        Assert.Equal(content.Body.Terms.PrintTotal, subtotal >= 0);
        if (subtotal >= 0)
        {
            Assert.Equal($"合计净额{content.Totals.Net}税额{content.Totals.Tax}含税{content.Totals.Gross}{content.Body.Currency}",
                text[subtotal..end]);
            end = subtotal;
        }
        foreach (var line in content.Body.Lines.OrderByDescending(x => x.DisplaySequence))
        {
            var marker = $"第{line.DisplaySequence}行{line.ItemName1}".Replace(" ", "");
            var index = text.IndexOf(marker, StringComparison.Ordinal);
            Assert.InRange(index, 0, end - 1);
            var section = text[index..end];
            end = index;
            var total = content.Totals.Lines.Single(t => t.LineId == line.LineId);
            var price = $"数量{line.Quantity}{line.Unit}单价{line.UnitPrice}";
            if (line.PrintTotal) price += $"净额{total.Net}税额{total.Tax}含税{total.Gross}";
            if (!string.IsNullOrEmpty(line.LineTerms)) price += "行条款" + line.LineTerms;
            Assert.EndsWith(price.Replace("\t", "").Replace(" ", ""), section);
            if (!line.PrintTotal)
                foreach (var label in new[] { "净额", "税额", "含税" }) Assert.DoesNotContain(label, section);
        }
        Assert.DoesNotContain("仅内部", text);
        Assert.DoesNotContain(Digest(content), text);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0441B_Pagination_parallel_fonts_and_missing_glyphs()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer);
        var sealedVersion = f.Seal.State.Version!;
        var original = sealedVersion.Content;
        var body = original.Body;
        var lines = Enumerable.Range(1, 28).Select(i => body.Lines[0] with
        {
            DisplaySequence = i, LineId = i == 1 ? body.Lines[0].LineId : Guid.NewGuid(),
            ItemName1 = $"校准项目{i}", LineTerms = new string('长', 240) + $"条款末尾{i}"
        }).ToArray();
        var terms = body.Terms with { Memo = ["仅内部", null, null], PaymentCondition = "验收后结算" };
        body = body with { Lines = lines, Terms = terms };
        var sources = original.Sources with { Lines = lines.Select(l => original.Sources.Lines[0] with { LineId = l.LineId }).ToArray() };
        var content = original with { Body = body, Sources = sources, Totals = Calculate(body, sources, original.SealedAt) };
        var version = sealedVersion with { Content = content, Digest = Digest(content) };
        var pdfs = await Task.WhenAll(new[] { "simhei.ttf", "simfang.ttf" }.Select(font =>
            Task.Run(() => QuotePdfV1.Render(version, TemplateFixture.Create(font)))));
        foreach (var pdf in pdfs) await ParseQuotation(pdf, content, true);
        foreach (var broken in new[] { body with { Title = "缺字\U0010FFFF" }, body with { Lines = lines[..^1] } })
        {
            var invalid = content with { Body = broken };
            Assert.Throws<OrderPriceCorrectionException>(() => QuotePdfV1.Render(
                version with { Content = invalid, Digest = Digest(invalid) }, TemplateFixture.Create("simhei.ttf")));
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0441B_Root_and_staged_rows_follow_savepoint_and_outer_commit()
    {
        var counter = new QuoteRootCounter();
        await using var h = await Seed(counter);
        var f = await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer);
        var first = new FormalQuoteStoreV1(h.Db, ScopeEnvironment, "REAL", f.Quote.Protection);
        var second = new FormalQuoteStoreV1(h.Db, ScopeEnvironment, "REAL", f.Quote.Protection);
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        foreach (var reverse in new[] { true, false })
        {
            var key = Guid.NewGuid();
            counter.Count = 0;
            await using var tx = await h.Db.Database.BeginTransactionAsync();
            await tx.CreateSavepointAsync("stage");
            await (reverse ? second : first).Hold("root", f.Quote.Root, default);
            await (reverse ? first : second).Hold("root", f.Quote.Root, default);
            Assert.Equal(1, counter.Count);
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_quote_v1.document_plans(tenant_id,environment_id,actor_id,command_key,plan_id,quote_id,
                    version_no,revision,original,byte_length,sha256,expires_at,payload)
                VALUES({h.Tenant},{ScopeEnvironment},{h.User},{key},{Guid.NewGuid()},{f.Quote.Root},1,1,
                    'a',1,repeat('a',64),clock_timestamp(),'x')
                """);
            async Task Uncommitted()
            {
                await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                    CP6.Core.Services.Plm.EngineeringQuoteStoreV1.RequireCommitted(h.Db, default));
                Assert.Null(await QuoteDocumentRegistryV1.Find(other, h.User, key, default));
            }
            await Uncommitted();
            if (reverse)
            {
                await tx.ReleaseSavepointAsync("stage");
                await Uncommitted();
            }
            else
            {
                await tx.RollbackToSavepointAsync("stage");
                await second.Hold("root", f.Quote.Root, default);
                Assert.Equal(2, counter.Count);
                Assert.Null(await QuoteDocumentRegistryV1.Find(h.Db, h.User, key, default));
            }
            await tx.RollbackAsync();
            Assert.Null(await QuoteDocumentRegistryV1.Find(other, h.User, key, default));
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0441B_Expired_cleanup_and_use_take_same_row_in_both_orders()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer);
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "document.read");
        var source = new TemplateFixture();
        var options = await Templates(f, source);
        var key = Guid.NewGuid();
        var expiry = DateTimeOffset.UtcNow.AddSeconds(5);
        source.Template = source.Template with { ExpiresAt = expiry };
        var first = await Generate(f, source, key, options);
        var second = await Generate(f, source, Guid.NewGuid(), await Templates(f, source));
        Assert.Equal(0, await f.Quote.Owner.CleanExpiredPreviewsAsync(10));
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var tx = await other.Database.BeginTransactionAsync();
        Assert.NotNull(await QuoteDocumentRegistryV1.HoldUsable(other, first.PlanId, default));
        await other.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_quote_v1.document_plans SET state='REFERENCED'
            WHERE tenant_id={h.Tenant} AND plan_id={first.PlanId}
            """);
        await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(1,(expiry - DateTimeOffset.UtcNow).TotalMilliseconds + 100)));
        var clean = f.Quote.Owner.CleanExpiredPreviewsAsync(10);
        await Task.Delay(150);
        Assert.False(clean.IsCompleted);
        await tx.CommitAsync();
        Assert.Equal(1, await clean);
        await using var after = await other.Database.BeginTransactionAsync();
        Assert.Null(await QuoteDocumentRegistryV1.HoldUsable(other, second.PlanId, default));
        Assert.True(await other.Database.SqlQuery<bool>($"""
            SELECT payload IS NOT NULL AS "Value" FROM cp6_quote_v1.document_plans WHERE plan_id={first.PlanId}
            """).SingleAsync());
        await after.RollbackAsync();
        var c = DocumentController(f.Quote, key, options.ControlTag, source);
        var reply = await c.CheckPreview(f.Quote.Root, 1, new(options.Templates.Single(), null, false), default);
        Assert.Equal("EXPIRED", DocumentData<QuotePreviewCheckV1>(reply, c).Knowledge);
    }
}
