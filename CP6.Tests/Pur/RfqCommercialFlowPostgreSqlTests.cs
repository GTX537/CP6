using System.Text.Json;
using System.Data.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Sys;
using CP6.Tests.Platform;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private sealed record RfqTestGrant(Guid Grant, Guid Line);
    private sealed record RfqFinanceSetup(AuthenticationApiProcess? Host, Guid? Context, string Currency, string Mode,
        RfqTaxMapping? Tax = null, RfqFxMapping? Rate = null, Guid? FxSelection = null) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Host?.DisposeAsync() ?? ValueTask.CompletedTask;
    }

    private async Task<RfqFinanceSetup> RfqFinance(Harness h, string? kind)
    {
        if (kind == null) return new(null, null, "JPY", "SIMULATED");
        if (kind == "FX")
        {
            var board = await FxSetup(h, "rfq-finance", transactionPurpose: true, legal: UseLegal);
            try
            {
                const string purpose = "TRANSACTION_FREEZE";
                await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_fin_fx_v1.consumer_registrations VALUES ({h.Tenant},{board.Ledger},{Guid.NewGuid()},
                      'pur/rfq/v1/decisions/apply','BPA',{board.Policy},{purpose},1,true)
                    """);
                var root = await FxCreate(board, "SIM-A", purpose: purpose);
                await FxPublish(board, root);
                var proof = await board.Maker.Write("/use-selections", new
                {
                    policyId = board.Policy,
                    baseCurrency = "CNY",
                    quoteCurrency = "USD",
                    purpose,
                    rateType = "SIM-RATE",
                    businessDate = GlBusinessDay,
                    path = "DIRECT"
                });
                var id = proof.GetProperty("selectedVersionId").GetGuid();
                var v = (await new FxPublicationStoreV1(h.Db, board.Ledger).Latest<FxVersion>(root, "RATE", id, default))!;
                var exact = new FxExactRef("FIN-FX-01", v.Id, v.Sequence, RfqCommercialWire.Hash(BusinessPartnerWorkspaceV1.Canonical(v)), "RATE_VERSION");
                return new(board.Host, board.Maker.Context, "USD", "REAL", Rate: new(root, exact, "USD", "CNY", GlBusinessDay),
                    FxSelection: proof.GetProperty("resolutionId").GetGuid());
            }
            catch { await board.Host.DisposeAsync(); throw; }
        }
        var (actors, maker, checker, host) = await ProfessionalBoard(h, "tax", legal: UseLegal);
        try
        {
            var policy = Guid.NewGuid();
            var uses = new[] { "PURCHASE_QUOTE" };
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_gl_v1.tax_policies(tenant_id,ledger_id,id,direction,recoverable,rate_text,jurisdiction_key,
                    category_key,allowed_uses,valid_dates,enabled) VALUES({h.Tenant},{actors.Ledger},{policy},'INPUT',true,
                    '0.100000','SIM-J','SIM-C',{uses},daterange({GlBusinessDay},null,'[)'),true);
                INSERT INTO cp6_fin_gl_v1.use_registrations(tenant_id,ledger_id,id,consumer_owner,service_type,purpose,
                    journal_prefix,result_contract,revision,enabled)
                VALUES({h.Tenant},{actors.Ledger},{Guid.NewGuid()},'Main.Pur.Rfq',{typeof(RfqRevisionOwner).FullName},
                    'PURCHASE_QUOTE',{RfqRevisionOwner.JournalPrefix},{RfqRevisionOwner.Contract},1,true)
                """);
            var content = new TaxCodeContentV1("模拟采购税", "0.100000", "INPUT", true, "SIM-J", "SIM-C", uses, policy, GlBusinessDay, null);
            var created = await maker.Write("/commands", GlInput(await maker.Read("/roots"), "create", code: "SIM-RFQ", activate: true, content: content));
            var root = created.GetProperty("rootId").GetGuid();
            await GlRelease(maker, checker, root);
            var versionId = (await maker.Head(root)).GetProperty("version").GetProperty("id").GetGuid();
            var v = await new GlAccountWorkflowStoreV1(h.Db, FinanceMasterRulesV1.Tax).Version(actors.Ledger, root, versionId, default);
            return new(host, maker.Context, "CNY", "REAL", new(new("FIN-MASTER", root, versionId.ToString("D"), v.Digest, "FIN_MASTER_VERSION"), "SIM-J", "SIM-C"));
        }
        catch { await host.DisposeAsync(); throw; }
    }
    private sealed class RejectSecondRfqGrant : DbCommandInterceptor
    {
        internal bool Armed;
        internal int Seen;
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData data,
            InterceptionResult<int> result, CancellationToken ct = default)
        {
            if (Armed && command.CommandText.Contains("INSERT INTO cp6_main_owner_v1.pr_claims", StringComparison.Ordinal) && ++Seen == 2)
            {
                Armed = false;
                throw new OrderPriceCorrectionException("SOURCE_VERSION_CONFLICT", 409);
            }
            return base.NonQueryExecutingAsync(command, data, result, ct);
        }
    }
    private static async Task RfqApproveFact(Harness h, RfqRevisionOwner owner, Guid id, string kind, string purpose, RfqRef policy)
    {
        var detail = UseElement(await owner.Detail(id, kind, default));
        var proof = new RfqDecisionProof(purpose, id, detail.GetProperty("contentHash").GetString()!, "NOT_REQUIRED_WITH_POLICY",
            DateTimeOffset.UtcNow.AddHours(1), policy, policy);
        await RfqSource(h, "APPROVAL", purpose + "/" + id.ToString("D"), "1", "EVIDENCE", proof);
    }
    private static (Guid Id, string Version) RfqResource(RfqReply result)
    {
        var r = RfqJson(result.Body).GetProperty("resource");
        return (r.GetProperty("id").GetGuid(), r.GetProperty("version").GetString()!);
    }

    [CurrentPermissionPostgresFact]
    public Task WP07_03_selected_quotes_freeze_exact_basis_successor_preserves_selection_and_submission_protects_all_grants() =>
        RunRfqFlow(null);

    [CurrentPermissionPostgresFact]
    public Task WP07_03_F09_real_selected_rate_is_bound_to_the_applied_selection_as_reference_only() => RunRfqFlow("FX");

    [CurrentPermissionPostgresFact]
    public Task WP07_03_FM15_real_purchase_tax_receipt_finalizes_with_the_selection_and_source_history() => RunRfqFlow("TAX");

    [CurrentPermissionPostgresFact]
    public Task WP07_03_unselected_split_keeps_rfq_order_and_receipt_admission_readable() => RunRfqFlow(null,true);

    private async Task RunRfqFlow(string? financeKind,bool splitUnselected=false)
    {
        var fault = new RejectSecondRfqGrant();
        await using var h = await Seed(fault);
        await using var professional = await RfqFinance(h, financeKind);
        await ProvisionWorkspace(h);
        foreach (var field in new[] { "purchaseFractionDiv", "purchaseTaxFractionDiv", "supplyConsignDiv", "purchaseLotSplitDiv" })
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO main_bp.option_values VALUES({h.Tenant},{UseLegal},{field},'1','模拟采购值',
                  {BusinessPartnerWorkspaceV1.DirectoryOwner},{field},'1',{RfqCommercialWire.Hash(System.Text.Encoding.UTF8.GetBytes(field))},true)
                """);
        await EnablePartnerUse(h.Db, h.Tenant);
        var protection = new EphemeralDataProtectionProvider();
        var supplier = await CreateUsePartner(h, protection, ["Supplier", "AccountsPayable", "PaymentSchedule", "Payment"],
            ["SUPPLIER_AP", "AP_SCHEDULE", "SCHEDULE_PAYEE"], values: new()
            {
                ["supplierPattern"] = "5",
                ["deliveryConfirmFlg"] = true,
                ["purchaseFractionDiv"] = "1",
                ["purchaseTaxFractionDiv"] = "1",
                ["supplyConsignDiv"] = "1",
                ["purchaseLotSplitDiv"] = "1",
                ["paymentScheduleDeptCd"] = "DEP",
                ["paymentClosingDay1"] = 99
            });
        await GrantProductIdentity(h);
        var product = await ProductIdentity(h).ReadAsync(await SeedIdentityProduct(h));
        await GrantCurrencyPolicy(h);
        var currency = await MakeCurrency(Currencies(h), CurrencyInput(professional.Currency));
        var pr = await ConfigurePr(h, null, protection, environment: professional.Mode, item: product.ProductCode);
        var prId = (await pr.Owner.CreateManual(PrIntakeWire.Element(pr.Manual), default)).GetProperty("resource").GetProperty("id").GetGuid();
        // WP07-02 尚待接入。本地模拟其 APPROVED/APPLIED 事实；份额、分配行及 Claim 均由真实 PR 服务维护。
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_heads SET approval='APPLIED',document_state='APPROVED' WHERE tenant_id={h.Tenant} AND pr_id={prId}
            """);
        var grants = await h.Db.Database.SqlQuery<RfqTestGrant>($"""
            SELECT grant_id AS "Grant",line_id AS "Line" FROM cp6_main_owner_v1.pr_assignments
            WHERE tenant_id={h.Tenant} AND pr_id={prId} ORDER BY line_id
            """).ToArrayAsync();
        Assert.Equal(2, grants.Length);
        var owner = await RfqSetup(h, protection, professional.Mode, professional.Context);
        var supplierHash = await h.Db.Database.SqlQuery<string>($"""
            SELECT content_hash AS "Value" FROM main_bp.profile_revisions WHERE tenant_id={h.Tenant} AND bp_id={supplier.Id} AND revision=1
            """).SingleAsync();
        await RfqSource(h, "SUPPLIER", supplier.Code, "1", "SUPPLIER", new
        {
            owner = BusinessPartnerWorkspaceV1.DirectoryOwner,
            id = supplier.Id.ToString("B").ToUpperInvariant(),
            version = "1",
            digest = supplierHash
        });
        await RfqSource(h, "ITEM", product.ProductCode, "1", "ITEM", new RfqMapping(product.Reference.Owner, product.ProductId, product.Version, product.Digest));
        await RfqSource(h, "CURRENCY", professional.Currency, "1", "CURRENCY", new RfqMapping(currency.Reference.Owner, currency.Reference.Id, currency.Reference.Version, currency.Reference.Digest));
        var evidence = new RfqRef("EVIDENCE", "模拟政策及商业凭据", "1");
        await RfqSource(h, evidence.Owner, evidence.Id, evidence.Version, "EVIDENCE", new { purpose = "模拟免税政策与技术依据" });
        await RfqSource(h, "DESTINATION", "收货点", "1", "EVIDENCE", new { site = "BPA" });
        await RfqSource(h, "RECIPIENT", "采购邮箱", "1", "EVIDENCE", new { supplierKey = supplier.Code, channel = "MANUAL" });
        var termsRef = new RfqRef("CONTRACT", "模拟订单商业能力", "1");
        var target = new RfqRef("PO", "模拟目标在此版本的承载能力", "1");
        await RfqSource(h, target.Owner, target.Id, target.Version, "PO_ADAPTER",
            new RfqPoCapabilities(["ALL_UNITS", "PROGRESSIVE"], true, true, true, true, true, true));
        var ratio = new RfqRatio(1, 1, evidence);
        RfqRef? taxRef = null, fxRef = null;
        if (professional.Tax is { } tax)
        {
            taxRef = new("TAX", "模拟采购税码", tax.Reference.Version);
            await RfqSource(h, taxRef.Owner, taxRef.Id, taxRef.Version, "TAX", tax);
        }
        if (professional.Rate is { } rate)
        {
            fxRef = new("FX", "模拟精确购汇依据", rate.Version.Version);
            await RfqSource(h, fxRef.Owner, fxRef.Id, fxRef.Version, "FX", rate);
        }
        await RfqSource(h, termsRef.Owner, termsRef.Id, termsRef.Version, "TERMS",
            new RfqAdapterTerms(evidence, evidence, target, ratio, ratio, "EA", "EA", "EA", taxRef,
                professional.Tax?.Jurisdiction, professional.Tax?.Category, professional.FxSelection, fxRef));
        var technical = new RfqRef("ENGINEERING", "模拟采购技术适用性", "1");
        await RfqSource(h, technical.Owner, technical.Id, technical.Version, "TECHNICAL", new RfqTechnicalProof(product.ProductCode,
            "BPA", "PURCHASE", null, "APPLICABLE", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), evidence));
        var requestLines = new List<RfqLineInput>();
        var grantRefs = new List<RfqRef>();
        foreach (var g in grants)
        {
            var resp = new RfqResponsibility(PrIntakeWire.Owner, "PR", prId.ToString("D"), g.Line.ToString("D"), "采购范围");
            var sourceRef = new RfqRef("OBSERVATION", g.Grant.ToString("D"), "1");
            var grantRef = new RfqRef(PrIntakeWire.Owner, g.Grant.ToString("D"), "1");
            grantRefs.Add(grantRef);
            var observation = new RfqSourceObservation(prId, g.Grant, 1, resp with { SourceId = prId.ToString("N").ToUpperInvariant() },
                grantRef with { Id = g.Grant.ToString("B").ToUpperInvariant() }, g.Line.ToString("D"), "E1", "REQUESTED");
            await RfqSource(h, sourceRef.Owner, sourceRef.Id, sourceRef.Version, "PR_OBSERVATION", observation);
            requestLines.Add(new(null, product.ProductCode, "3", "EA", new DateOnly(2027, 1, 1), "收货点",
                new(product.ProductCode, null, "PURCHASE", "BPA", "APPLICABLE", technical),
                [new(null, resp, "1", "3", "EA", sourceRef)]));
        }
        JsonElement? unselected = null;
        if (splitUnselected)
        {
            await EnableMovement(h);
            unselected = await MovementDraft(pr,"3.00000000");
            var other = PrOf(unselected.Value);
            var line = unselected.Value.GetProperty("lines")[0];
            var lineId = line.GetProperty("prLineId").GetString()!;
            var extra = line.GetProperty("sourceShares")[0].GetProperty("grantRef").GetProperty("id").GetGuid();
            var refId = new RfqRef("OBSERVATION", extra.ToString("D"), "1");
            var resp = new RfqResponsibility(PrIntakeWire.Owner,"PR",other.ToString("D"),lineId,"采购范围");
            await RfqSource(h,refId.Owner,refId.Id,refId.Version,"PR_OBSERVATION",
                new RfqSourceObservation(other,extra,1,resp,new(PrIntakeWire.Owner,refId.Id,"1"),lineId,"E1","REQUESTED"));
            requestLines[0] = requestLines[0] with { SourceLinks = [..requestLines[0].SourceLinks,new(null,resp,"1","3","EA",refId)] };
        }
        var draft = Market(h) with
        {
            Purpose = "PROCUREMENT",
            Lines = requestLines.ToArray(),
            Suppliers = [new(supplier.Code, "采购邮箱", "MANUAL")],
            ReplyDeadline = DateTimeOffset.UtcNow.AddDays(2),
            AttachmentRefs = [evidence]
        };
        var (revision, version) = RfqResource(await RfqPost(owner, "create", "rfqs", null, draft));
        var revView = UseElement(await owner.Detail(revision, "RFQ_REVISION", default));
        var root = revView.GetProperty("rfqId").GetGuid();
        var lineIds = revView.GetProperty("data").GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("lineId").GetString()!).ToArray();
        await RfqApproveFact(h, owner, revision, "RFQ_REVISION", "RFQ_ISSUE", evidence);
        var disclosureKey = RfqCommercialWire.Hash(RfqCommercialWire.Canonical(new { attachment = evidence, supplierKey = supplier.Code, recipientKey = "采购邮箱" }));
        var disclosure = new RfqDisclosureProof(evidence, supplier.Code, "采购邮箱", "RFQ_ISSUE", true, DateTimeOffset.UtcNow.AddHours(1));
        if (financeKind == null)
        {
            await RfqSource(h, "RECIPIENT_DISCLOSURE", disclosureKey, "1", "DISCLOSURE", disclosure with { Allowed = false });
            Assert.Equal("RFQ_DISCLOSURE_REQUIRED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => RfqPost(owner, "issue",
                $"rfq-revisions/{revision:D}/issue", revision, new RfqIssue(version, DateTimeOffset.UtcNow, null, null)))).Message);
        }
        await RfqSource(h, "RECIPIENT_DISCLOSURE", disclosureKey, "2", "DISCLOSURE", disclosure, 2);
        await RfqPost(owner, "issue", $"rfq-revisions/{revision:D}/issue", revision, new RfqIssue(version, DateTimeOffset.UtcNow, null, null));
        var now = DateTimeOffset.UtcNow;
        var fee = new RfqCharge(null, "运输", "FREIGHT", "KNOWN", "30", professional.Currency, "GROUP", "运费一次", null, evidence);
        var terms = new RfqTerms("ALL_UNITS", "PER_ALLOCATION", professional.Currency, "EA", "EA", "1", [new(null, "0", null, "12")], null, null,
            new(taxRef == null ? "EXEMPT_WITH_BASIS" : "INCLUDED", null, taxRef ?? evidence), [fee], new(null, null, new(2027, 1, 1), null, "UNKNOWN", null, null, "BUYER"),
            new("END_AT", now.AddDays(-1), now.AddDays(3), null, null), null, termsRef);
        var quoteInput = new RfqQuoteInput(revision.ToString("D"), supplier.Code, "SIM-Q-001", null, now, "EMAIL", [evidence],
            lineIds.Select(l => new RfqQuoteLine(null, l, "QUOTED", "3", terms, null, null)).ToArray(), null);
        var (quote, qv) = RfqResource(await RfqPost(owner, "quote.create", $"rfqs/{root:D}/quotes", root, quoteInput));
        qv = RfqResource(await RfqPost(owner, "quote.record", $"quote-versions/{quote:D}/record", quote, new RfqMutation(qv))).Version;
        var quoteView = UseElement(await owner.Detail(quote, "QUOTE_VERSION", default));
        var quoteLines = quoteView.GetProperty("data").GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("quoteLineId").GetString()!).ToArray();
        var comp = new RfqCompare(revision.ToString("D"), "PROCUREMENT", now, professional.Currency, evidence,
            lineIds.Select(l => new RfqComparisonLine(l, "3", "EA", [quote.ToString("D")])).ToArray());
        if (financeKind == null)
        {
            var preview = UseElement(await owner.PreviewComparison(comp, default));
            Assert.Equal("102.0000", preview.GetProperty("completeTotal").GetString());
            Assert.Equal(0, await h.Db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_rfq_v1.records WHERE tenant_id={h.Tenant} AND kind='COMPARISON'
                """).SingleAsync());
        }
        var (comparison, _) = RfqResource(await RfqPost(owner, "compare", "comparisons", null, comp));
        Assert.Equal("102.0000", UseElement(await owner.Detail(comparison, "COMPARISON", default)).GetProperty("data").GetProperty("completeTotal").GetString());
        var picks = lineIds.Select((l, i) => new RfqDecisionPick(null, l, quote.ToString("D"), quoteLines[i], supplier.Code, "3", "EA", [grantRefs[i]])).ToArray();
        var decision = new RfqDecisionInput(null, comparison.ToString("D"), "PROCUREMENT_SELECTION", picks, "按原报价选定",
            grants.Select(g => new RfqBinding(g.Line.ToString("D"), "E1", "0")).ToArray(), null);
        var (selection, sv) = RfqResource(await RfqPost(owner, "decision.edit", "decisions", null, decision));
        await RfqApproveFact(h, owner, selection, "SELECTION", "DECISION", evidence);
        var applicationKey = Guid.NewGuid();
        var application = await RfqPost(owner, "approval.submit", "approval-intents", null,
            new RfqApproval(new("DECISION", selection.ToString("D"), sv), evidence, null, "应用已核实政策"), applicationKey);
        sv = RfqResource(application).Version;
        var selected = UseElement(await owner.Detail(selection, "SELECTION", default));
        var leafRefs = financeKind == null
            ? new[]{("SUPPLIER",supplier.Code),("ITEM",product.ProductCode),("CURRENCY",professional.Currency),
                (termsRef.Owner,termsRef.Id),("OBSERVATION",grants[0].Grant.ToString("D")),("APPROVAL","DECISION/"+selection.ToString("D"))}
            : new[] { financeKind == "FX" ? (fxRef!.Owner, fxRef.Id) : (taxRef!.Owner, taxRef.Id) };
        var api = new CP6.WebApi.Controllers.Pur.RfqRevisionController(owner);
        async Task<string?> Original(Guid key) => Assert.IsType<Microsoft.AspNetCore.Mvc.ContentResult>(await api.Original(key.ToString("D"), default)).Content;
        var missing = await Original(Guid.NewGuid());
        foreach (var (kind, sourceKey) in leafRefs)
        {
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cp6_rfq_v1.source_readers SET valid_until=clock_timestamp()-interval '1 second'
                  WHERE tenant_id={h.Tenant} AND subject={h.User} AND kind={kind} AND source_key={sourceKey}
                """);
            Assert.Equal(missing, await Original(applicationKey));
            Assert.Equal(missing, Assert.IsType<Microsoft.AspNetCore.Mvc.ContentResult>(await api.Decision(selection.ToString("D"), default)).Content);
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cp6_rfq_v1.source_readers SET valid_until=clock_timestamp()+interval '2 hours'
                  WHERE tenant_id={h.Tenant} AND subject={h.User} AND kind={kind} AND source_key={sourceKey}
                """);
            Assert.Equal(application.Body, (await owner.Original(applicationKey, default)).Body);
        }
        if (financeKind != null)
        {
            var (resource, action, reference) = financeKind == "FX"
                ? ("erp-fx-rate", "history", fxRef!)
                : ("fin-account", "tax-history", taxRef!);
            var menuId = await h.Db.Sys_Menus.Where(m => m.MenuKey == resource).Select(m => m.MenuId).SingleAsync();
            Assert.Equal(1, await h.Db.Sys_RoleActions.Where(x => x.RoleId == 72 && x.MenuId == menuId && x.ActionCode == action).ExecuteDeleteAsync());
            var sourceDenied = Assert.IsType<Microsoft.AspNetCore.Mvc.ContentResult>(
                await api.Source("BPA", reference.Owner, reference.Id, reference.Version, default));
            Assert.Equal(missing, sourceDenied.Content);
            Assert.Equal(missing, await Original(applicationKey));
            Assert.Equal(missing, Assert.IsType<Microsoft.AspNetCore.Mvc.ContentResult>(await api.Decision(selection.ToString("D"), default)).Content);
            await GrantLegacyAuthorityAction(h, resource, action);
            _ = await owner.SourceDetail("BPA", reference.Owner, reference.Id, reference.Version, default);
            Assert.Equal(application.Body, (await owner.Original(applicationKey, default)).Body);
        }
        if (professional.FxSelection != null) Assert.Equal(1, await UseCount(h));
        if (professional.Tax != null) Assert.Equal(new long[] { 1, 1, 1, 1 }, await UseCounts(h));
        var successor = RfqResource(await RfqPost(owner, "quote.successor", $"quote-versions/{quote:D}/successors", quote,
            new RfqQuoteSuccessor(qv, "供应商发来后继报价", [evidence], null)));
        Assert.NotEqual(quote, successor.Id);
        var nextLines = quoteInput.Lines.Select((l, i) => l with { QuoteLineId = quoteLines[i], Terms = terms with { Tiers = [new(null, "0", null, "14")] } }).ToArray();
        Task<RfqReply> EditQuote(Guid id, object patch) => owner.Command("quote.edit", id, RfqUri + $"quote-versions/{id:D}", "PATCH",
            Guid.NewGuid(), RfqInput(patch), default);
        Assert.Equal("RFQ_STATE_CONFLICT", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => EditQuote(quote,
            new { expectedVersion = qv, lines = nextLines }))).Message);
        Assert.Equal("RFQ_QUOTE_IDENTITY_IMMUTABLE", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => EditQuote(successor.Id,
            new { expectedVersion = successor.Version, supplierQuoteNo = "SIM-Q-002" }))).Message);
        var corrected = RfqResource(await EditQuote(successor.Id, new { expectedVersion = successor.Version, lines = nextLines }));
        await RfqPost(owner, "quote.record", $"quote-versions/{successor.Id:D}/record", successor.Id, new RfqMutation(corrected.Version));
        Assert.Equal(selected.GetRawText(), UseElement(await owner.Detail(selection, "SELECTION", default)).GetRawText());
        var ids = selected.GetProperty("data").GetProperty("allocations").EnumerateArray().Select(x => x.GetProperty("allocationId").GetString()!).ToArray();
        var price = RfqResource(await RfqPost(owner, "price.edit", $"prices/from-decisions/{selection:D}", selection, new RfqPriceInput(sv, ids[0], "保留供应价格来源")));
        Assert.Equal(quote, UseElement(await owner.Detail(price.Id, "PRICE_DRAFT", default)).GetProperty("data").GetProperty("source").GetProperty("quoteVersionId").GetGuid());
        var (basis, bv) = RfqResource(await RfqPost(owner, "basis.prepare", "bases", null, new RfqBasisInput(selection.ToString("D"), sv, ids, "准确采购依据")));
        bv = RfqResource(await RfqPost(owner, "basis.freeze", $"bases/{basis:D}/freeze", basis, new RfqFreeze(bv, new("RFQ", selection.ToString("D"), "1"), target))).Version;
        var frozen = UseElement(await owner.Detail(basis, "BASIS", default)).GetProperty("states")[0].GetProperty("data");
        var group = Assert.Single(frozen.GetProperty("basis").GetProperty("groups").EnumerateArray());
        var manifest = group.GetProperty("manifest");
        Assert.Equal(2, manifest.GetProperty("rows").GetArrayLength());
        Assert.All(manifest.GetProperty("rows").EnumerateArray(), r => Assert.Equal("36.0000", r.GetProperty("goodsAmount").GetString()));
        Assert.Equal("30.0000", Assert.Single(manifest.GetProperty("charges").EnumerateArray()).GetProperty("amount").GetString());
        Assert.Equal("102.0000", manifest.GetProperty("commercialTotal").GetString());
        bv = RfqResource(await RfqPost(owner, "basis.release", $"bases/{basis:D}/release", basis, new RfqRelease(bv, frozen.GetProperty("contentHash").GetString()!))).Version;
        Assert.Equal(0, await PrCount(h, "claims"));
        Assert.Equal(0, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_rfq_v1.group_grants WHERE tenant_id={h.Tenant}
            """).SingleAsync());
        var gid = group.GetProperty("groupId").GetGuid();
        var waiting = UseElement(await owner.Group(gid, default));
        Assert.Equal(("NOT_STARTED", "NOT_STARTED", "NOT_STARTED", "PENDING", "NONE"), (waiting.GetProperty("preparation").GetString(),
            waiting.GetProperty("execution").GetString(), waiting.GetProperty("sourceDisposition").GetString(), waiting.GetProperty("relationState").GetString(),
            waiting.GetProperty("cancellation").GetString()));
        Assert.False(waiting.GetProperty("executionTerminal").GetBoolean());
        Assert.Empty(waiting.GetProperty("poLines").EnumerateArray());
        Assert.Equal(group.GetProperty("version").GetString(), waiting.GetProperty("version").GetString());
        var submit = new RfqSubmitGroup(basis.ToString("D"), group.GetProperty("version").GetString()!, bv, group.GetProperty("manifestHash").GetString()!);
        Guid competingId = default;
        RfqSubmitGroup? competing = null;
        if (financeKind == null)
        {
            var other = RfqResource(await RfqPost(owner, "basis.prepare", "bases", null, new RfqBasisInput(selection.ToString("D"), sv, [ids[0]], "独立拟议依据")));
            var planned = RfqResource(await RfqPost(owner, "basis.freeze", $"bases/{other.Id:D}/freeze", other.Id,
                new RfqFreeze(other.Version, new("RFQ", selection.ToString("D"), "1"), target)));
            var spec = UseElement(await owner.Detail(other.Id, "BASIS", default)).GetProperty("states")[0].GetProperty("data");
            var alternate = Assert.Single(spec.GetProperty("basis").GetProperty("groups").EnumerateArray());
            competingId = alternate.GetProperty("groupId").GetGuid();
            Assert.NotEqual(gid, competingId);
            var released = RfqResource(await RfqPost(owner, "basis.release", $"bases/{other.Id:D}/release", other.Id,
                new RfqRelease(planned.Version, spec.GetProperty("contentHash").GetString()!)));
            competing = new(other.Id.ToString("D"), alternate.GetProperty("version").GetString()!, released.Version, alternate.GetProperty("manifestHash").GetString()!);
            Assert.Equal(0, await PrCount(h, "claims"));
        }
        var submitKey = Guid.NewGuid();
        Task<RfqReply> Submit() => RfqPost(owner, "conversion.submit", $"groups/{gid:D}/submit", gid, submit, submitKey);
        fault.Armed = true;
        Assert.Equal("SOURCE_VERSION_CONFLICT", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(Submit)).Message);
        Assert.Equal(2, fault.Seen);
        Assert.Equal(0, await PrCount(h, "claims"));
        Assert.Equal(0, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::integer AS "Value" FROM cp6_rfq_v1.po_requests WHERE tenant_id={h.Tenant}
            """).SingleAsync());
        var complete = await Submit();
        Assert.Equal(202, complete.Status);
        Assert.Equal(2, await PrCount(h, "claims"));
        Assert.Equal(2, await UseReceiptCount(h));
        Assert.Equal("CLAIMS_PROTECTED", UseElement(await owner.Group(gid, default)).GetProperty("state").GetString());
        Assert.Equal(complete.Body, (await Submit()).Body);
        var aliasKey = Guid.NewGuid();
        var sameGroup = await RfqPost(owner, "conversion.submit", $"groups/{gid:D}/submit", gid, submit, aliasKey);
        Assert.Equal(200, sameGroup.Status);
        Assert.Equal("ORIGINAL_RESULT_RETURNED", RfqJson(sameGroup.Body).GetProperty("effect").GetString());
        Assert.False(RfqJson(sameGroup.Body).GetProperty("changed").GetBoolean());
        Assert.Equal(gid, RfqResource(sameGroup).Id);
        Assert.Equal(sameGroup.Body, (await owner.Original(aliasKey, default)).Body);
        if (competing != null)
        {
            Assert.Equal("RFQ_SOURCE_INVALID", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => RfqPost(owner, "conversion.submit",
                $"groups/{competingId:D}/submit", competingId, competing))).Message);
            Assert.Equal(1, await h.Db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_rfq_v1.po_requests WHERE tenant_id={h.Tenant}
                """).SingleAsync());
        }
        Assert.Equal(2, await PrCount(h, "claims"));
        await using (var tx = await h.Db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable))
        {
            var (handoff, verify) = await owner.EnlistPoBasis(tx.GetDbTransaction(), gid, submit.ExpectedManifestHash, default);
            Assert.Equal("102.0000", handoff.Manifest.CommercialTotal);
            Assert.Equal(2, handoff.Claims.Length);
            await verify(default);
            await tx.RollbackAsync();
        }
        if (unselected is { } otherRequest)
        {
            // 转换仍由丁段交付。只补已建订单头和版本，沿真实询价图走采购订单与收货的完整披露门。
            foreach(var action in new[]{"query","source.read","commercial.read","command.read"})
                await GrantLegacyAuthorityAction(h,"pur-po",action);
            var order=Guid.NewGuid();
            var original=Guid.NewGuid();
            var content=RfqCommercialWire.Canonical(new { group=gid });
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_po_v1.orders(tenant_id,id,po_no,creator,legal,site,mode,source_kind,creation_key,manifest_hash,initial_revision,supplier,currency)
                VALUES({h.Tenant},{order},'PO-SPLIT-HISTORY',{h.User},{UseLegal},'BPA','SIMULATED','RFQ',{gid},{submit.ExpectedManifestHash},{original},{supplier.Code},{professional.Currency});
                INSERT INTO cp6_po_v1.revisions(tenant_id,po_id,id,business_revision,content)
                VALUES({h.Tenant},{order},{original},1,{content});
                INSERT INTO cp6_po_v1.site_access VALUES({h.Tenant},{h.User},{UseLegal},'BPA','SIMULATED',clock_timestamp()+interval '2 hours',NULL);
                """);
            var catalog=new AuthorizationCatalogStoreV1();
            catalog.RegisterScope("pur-po","采购订单",[1,2,3,4,5],1);
            catalog.RegisterFields("pur-po",PurchaseOrderCommercialOwner.PermissionFields);
            catalog.Seal();
            var http=new OperationsHttp { HttpContext=h.Http };
            var authority=new OperationsOwnerV1(h.Db,http,_=>Task.FromResult(h.User),catalog.Capture);
            var po=new PurchaseOrderCommercialOwner(h.Db,authority,http,owner,pr.Owner,TimeProvider.System) { Catalog=catalog.Capture };
            await Move(pr.Owner,otherRequest);
            Assert.Equal(root,UseElement(await owner.Detail(revision,"RFQ_REVISION",default)).GetProperty("rfqId").GetGuid());
            Assert.Equal("PR_SHARE_SUPERSEDED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                ()=>RfqPost(owner,"create","rfqs",null,draft))).Message);
            await using (var tx=await h.Db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable))
            {
                await po.RequireReceiptDisclosure(order,h.User,default);
                await tx.RollbackAsync();
            }
            await using var admission=await h.Db.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted);
            var discovery=await po.PrepareReceiptDiscoveryDisclosureAsync(order,h.User,default);
            foreach(var verify in discovery.Fx.Concat(discovery.Tax).Concat(discovery.BeforeReturn)) await verify(default);
            var plan=await po.HoldReceiptOrderForAdmissionAsync(order,h.User,new GoodsReceiptStoreV1(h.Db),default);
            Assert.Contains(plan.PrGrants,x=>x.Pr==PrOf(otherRequest));
            var finalChecks=new List<Func<CancellationToken,Task>>();
            await po.RequireReceiptDisclosureForAdmissionAsync(plan,h.User,finalChecks.Add,default);
            foreach(var verify in finalChecks) await verify(default);
            await admission.RollbackAsync();
            return;
        }
        var obs = new RfqRef(PrIntakeWire.Owner, "模拟源余额原件", "1");
        await RfqSource(h, obs.Owner, obs.Id, obs.Version, "EVIDENCE", new { purpose = "来源账确认" });
        var receipt = new RfqCoverageCut(gid, submit.ExpectedManifestHash, PrIntakeWire.Owner, "模拟来源流", "1", "7", true, obs,
            grantRefs.Select((g, i) => new RfqCoveredGrant(g, "SIM-PO-E" + i, "1", "3", "EA", "CONSUMED", obs)).ToArray());
        var data = UseElement(await owner.Group(gid, default)).GetProperty("data").Deserialize<RfqProtectedBody>(RfqCommercialWire.Json)!;
        Assert.False(RfqRevisionOwner.ConfirmsSource(data, receipt with { Contributions = [receipt.Contributions[0]] }));
        Assert.False(RfqRevisionOwner.ConfirmsSource(data, receipt with { Contributions = [receipt.Contributions[0], receipt.Contributions[0]] }));
        Assert.False(RfqRevisionOwner.ConfirmsSource(data, receipt with { ManifestHash = "错误清单" }));
        Assert.Equal("POTENTIAL", UseElement(await owner.Group(gid, default)).GetProperty("claimBucket").GetString());
        await RfqSource(h, "SOURCE_COVERAGE", gid.ToString("D"), "7", "SOURCE_RECEIPT", receipt);
        var observed = UseElement(await owner.Group(gid, default));
        Assert.Equal("CONSUMED", observed.GetProperty("claimBucket").GetString());
        Assert.Equal("PENDING", observed.GetProperty("execution").GetString());
        Assert.Equal(2, await PrCount(h, "claims"));
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_rfq_v1.source_readers SET valid_until=clock_timestamp()-interval '1 second'
             WHERE tenant_id={h.Tenant} AND kind='SOURCE_COVERAGE' AND source_key={gid.ToString("D")}
            """);
        var hiddenGroup = Assert.IsType<Microsoft.AspNetCore.Mvc.ContentResult>(await api.Group(gid.ToString("D"), default));
        Assert.Equal(404, hiddenGroup.StatusCode);
        Assert.Equal(missing, hiddenGroup.Content);
        Assert.Equal(missing, await Original(submitKey));
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_rfq_v1.source_readers SET valid_until=clock_timestamp()+interval '1 hour'
             WHERE tenant_id={h.Tenant} AND kind='SOURCE_COVERAGE' AND source_key={gid.ToString("D")}
            """);
        Assert.Equal(complete.Body, (await owner.Original(submitKey, default)).Body);
        Assert.Equal(observed.GetRawText(), UseElement(await owner.Group(gid, default)).GetRawText());
        Console.WriteLine("隔离采购依据 " + JsonSerializer.Serialize(new
        {
            evidenceMode = professional.Mode, finance = financeKind, selection, basis, group = gid,
            submit.ExpectedManifestHash, rows = manifest.GetProperty("rows").GetArrayLength(),
            goods = manifest.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("goodsAmount").GetString()).ToArray(),
            fees = manifest.GetProperty("charges").EnumerateArray().Select(c => c.GetProperty("amount").GetString()).ToArray(),
            total = manifest.GetProperty("commercialTotal").GetString(), claims = await PrCount(h, "claims"),
            source = observed.GetProperty("sourceDisposition").GetString(), execution = observed.GetProperty("execution").GetString()
        }));
        if (financeKind != null) return;

        var archived = selected.GetProperty("data").GetRawText();
        await RfqApproveFact(h, owner, price.Id, "PRICE_DRAFT", "PRICE_PUBLISH", evidence);
        var pv = RfqResource(await RfqPost(owner, "price.publish", $"prices/{price.Id:D}/publish", price.Id,
            new RfqPublishPrice(price.Version, null, [], null))).Version;
        var nextPrice = RfqResource(await RfqPost(owner, "price.successor", $"prices/{price.Id:D}/successors", price.Id, new RfqReasonMutation(pv, "延续已核价格来源")));
        await RfqApproveFact(h, owner, nextPrice.Id, "PRICE_DRAFT", "PRICE_PUBLISH", evidence);
        Task<RfqReply> Publish(RfqPublishPrice input) => RfqPost(owner, "price.publish", $"prices/{nextPrice.Id:D}/publish", nextPrice.Id, input);
        Assert.Equal("RFQ_PRICE_OVERLAP", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Publish(new(nextPrice.Version, null, [], null)))).Message);
        var replacing = new RfqRef("PRICE_SCOPE", "仅本供应商与物料站点", "1");
        await RfqSource(h, replacing.Owner, replacing.Id, replacing.Version, "PRICE_SCOPE", new RfqPriceScope([price.Id], supplier.Code,
            product.ProductCode, "BPA", professional.Currency));
        var published = RfqResource(await Publish(new(nextPrice.Version, null, [price.Id.ToString("D")], replacing)));
        var searchPrice = new RfqPriceSearch(1, 20, supplier.Code, product.ProductCode, "BPA", "PUBLISHED", null, "updatedDesc");
        Assert.Equal(nextPrice.Id, Assert.Single(UseElement(await owner.SearchPrices(searchPrice, default)).GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        await RfqPost(owner, "price.stop", $"prices/{nextPrice.Id:D}/stop", nextPrice.Id, new RfqStopPrice(published.Version, "停止后续使用",
            DateTimeOffset.UtcNow, ["BPA"]));
        Assert.Equal(0, UseElement(await owner.SearchPrices(searchPrice, default)).GetProperty("total").GetInt32());
        var priceView = UseElement(await owner.Detail(price.Id, "PRICE_DRAFT", default));
        var withdrawal = new RfqRef("SUPPLIER_CONTROL", "本次撤回凭证", "1");
        var cutAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        var withdrawnLineId = Guid.Parse(quoteLines[0]);
        var remainingLineId = Guid.Parse(quoteLines[1]);
        await RfqSource(h, withdrawal.Owner, withdrawal.Id, withdrawal.Version, "WITHDRAWAL", new RfqWithdrawalProof(
            supplier.Code, quote, [withdrawnLineId], cutAt, evidence));
        await RfqPost(owner, "quote.withdraw", $"quote-versions/{quote:D}/withdraw", quote,
            new RfqQuoteWithdrawal(qv, "供应商仅撤回第一行", cutAt, [quoteLines[0]], withdrawal));
        var review = RfqResource(await RfqPost(owner, "compare", "comparisons", null, comp with { EvaluationAt = DateTimeOffset.UtcNow }));
        var options = UseElement(await owner.Detail(review.Id, "COMPARISON", default)).GetProperty("data").GetProperty("candidates").EnumerateArray().ToArray();
        Assert.Equal(2, options.Length);
        var withdrawn = Assert.Single(options, option => option.GetProperty("quoteLineId").GetGuid() == withdrawnLineId);
        var remaining = Assert.Single(options, option => option.GetProperty("quoteLineId").GetGuid() == remainingLineId);
        Assert.Contains("RFQ_QUOTE_WITHDRAWN", withdrawn.GetProperty("reasons").EnumerateArray().Select(reason => reason.GetString()));
        Assert.True(remaining.GetProperty("comparable").GetBoolean());
        Assert.Equal(archived, UseElement(await owner.Detail(selection, "SELECTION", default)).GetProperty("data").GetRawText());
        Assert.Equal(priceView.GetRawText(), UseElement(await owner.Detail(price.Id, "PRICE_DRAFT", default)).GetRawText());
        await using (var tx = await h.Db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable))
        {
            var failure = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.EnlistPoBasis(tx.GetDbTransaction(),
                gid, submit.ExpectedManifestHash, default));
            Assert.Equal("RFQ_QUOTE_WITHDRAWN", failure.Message);
            await tx.RollbackAsync();
        }
        var current = UseElement(await owner.Detail(revision, "RFQ_REVISION", default)).GetProperty("version").GetString()!;
        var next = RfqResource(await RfqPost(owner, "revision.create", $"rfqs/{root:D}/revisions", root,
            new RfqNewRevision(revision.ToString("D"), current, "明确替代来源范围")));
        await RfqApproveFact(h, owner, next.Id, "RFQ_REVISION", "RFQ_ISSUE", evidence);
        var at = DateTimeOffset.UtcNow;
        var issue = new RfqIssue(next.Version, at, null, null);
        Task<RfqReply> Replace(RfqIssue input) => RfqPost(owner, "issue", $"rfq-revisions/{next.Id:D}/issue", next.Id, input);
        Assert.Equal("RFQ_SCOPE_CONFLICT", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Replace(issue))).Message);
        var atoms = grants.Select(g => new RfqBinding(g.Line.ToString("D"), "E1", "1")).ToArray();
        var moves = grants.Select((g, i) => new RfqLineReplacement(lineIds[i], lineIds[i], [g.Grant.ToString("D")])).ToArray();
        var replace = new RfqReplacement(atoms, new("RFQ", revision.ToString("D"), "1"), atoms.Select(b => b.ScopeAtomKey).ToArray(),
            moves, at, evidence, "原两行准确继承来源");
        await Replace(issue with { Replacement = replace });
        Assert.Equal(next.Id, UseElement(await owner.RootDetail(root, default)).GetProperty("rfq").GetProperty("currentRevisionId").GetGuid());
        Assert.Equal(archived, UseElement(await owner.Detail(selection, "SELECTION", default)).GetProperty("data").GetRawText());
    }
}
