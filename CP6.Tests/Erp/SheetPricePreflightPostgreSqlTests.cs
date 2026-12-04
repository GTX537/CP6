using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Pub;
using CP6.Entity.DomainModels.Erp;
using CP6.Entity.DTOs;
using CP6.Tests.Platform;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private const string PricePreviewApi = "api/main/v1/sheet-prices";
    private static readonly JsonSerializerOptions PriceWire = new(JsonSerializerDefaults.Web);

    [CurrentPermissionPostgresFact]
    public async Task WP0404_exact_file_and_manual_preview_preserve_full_keys_and_current_sources_without_writes()
    {
        await using var h = await Seed();
        await ProvisionWorkspace(h, primaryLegal: "PRICE-L");
        await EngineeringAction(h, "erp-sheet-unit-price", "import");
        await GrantProductUnitEdit(h);
        await GrantUomProfile(h);
        await GrantCurrencyPolicy(h);
        var (_, customerCode) = await CreateUsePartner(h, new EphemeralDataProtectionProvider(), legal: "PRICE-L");
        var unit = await MakeUnit(Units(h), BaseUnit("CASE", "COUNT", 4));
        var curr = await MakeCurrency(Currencies(h), CurrencyInput("USD") with { MinorDigits = 2, PriceDigits = 4 });
        var source = await SeedIdentityProduct(h, "PR-SRC");
        await h.Db.ProductMasters.Where(row => row.Id == source).ExecuteUpdateAsync(set => set.SetProperty(row => row.QtyUnit, "CASE"));
        var product = await ProductIdentity(h).ReadAsync(source);
        var binding = await ProductUnits(h).BindAsync(new CommercialProductUnitCommandV1
        {
            OperationId = Guid.NewGuid(), ProductId = source, ExpectedBindingVersion = "absent",
            ProductVersion = product.Version, ProfileRef = unit.Reference
        });
        var paperIds = new[] { source, await SeedIdentityProduct(h, "PR-C"), await SeedIdentityProduct(h, "PR-B1"), await SeedIdentityProduct(h, "PR-B2") };
        var paperSources = new Dictionary<string, EngineeringSourceRefV1>(StringComparer.Ordinal);
        var codes = new List<string>();
        foreach (var id in paperIds)
        {
            var paper = await ProductIdentity(h).ReadAsync(id);
            codes.Add(paper.MaterialKey.ItemCode);
            paperSources.Add(paper.MaterialKey.ItemCode, paper.Reference);
        }
        paperSources.Add("NO-PAPER", product.Reference);
        await h.Db.Sys_Tenants.Where(x => x.Id == h.Tenant).ExecuteUpdateAsync(
            update => update.SetProperty(x => x.TimeZoneId, "UTC"));
        h.Db.MasterStaffs.AddRange(
            new() { StaffCd = "STA", StaffName = "模拟担当", BaseCd = "BPA" },
            new() { StaffCd = "OUT", StaffName = "模拟其他据点担当", BaseCd = "OTHER" });
        h.Db.MasterGenericCodes.AddRange(
            new() { GroupCode = "M067", Code = "A", Name = "模拟有效楞型" },
            new() { GroupCode = "M067", Code = "B", Name = "模拟未列入 Profile 的楞型" },
            new() { GroupCode = "M067", Code = "Y", Name = "模拟大小写不符的楞型" },
            new() { GroupCode = "M014", Code = "P", Name = "模拟有效印刷" },
            new() { GroupCode = "M014", Code = "OLD", Name = "模拟已停用印刷", IsDeleted = true },
            new() { GroupCode = "SheetFlute", Code = "WG", Name = "模拟其他码组" });
        await h.Db.SaveChangesAsync();
        var otherTenant = Guid.NewGuid();
        await using (var foreign = server.Context(new TenantContext { CurrentTenantId = otherTenant }))
        {
            foreign.Sys_Tenants.Add(new() { Id = otherTenant, TenantCode = otherTenant.ToString("N"), TenantName = "模拟其他租户" });
            foreign.MasterGenericCodes.Add(new() { GroupCode = "M067", Code = "XT", Name = "模拟其他租户楞型" });
            await foreign.SaveChangesAsync();
        }
        var day = DateOnly.FromDateTime(DateTime.UtcNow);
        var context = new SheetPriceContextRequestV1("PRICE-L", "BPA", day, SheetPriceImportDiv.Standard, "PRICE-13-XLSX-1");
        var definition = new SheetPriceProfileDefinitionV1("SIMULATED-PRICE-PROFILE", "1", "1",
            new(h.Tenant, context.LegalEntityKey, context.BaseCd, context.ImportDiv), day.AddDays(-1), null, [context.FormatVersion],
            curr.Reference, curr.Reference, unit.Reference, new("EXACT", unit.Reference, null), "SPECIFIC_PRODUCT",
            [new(product.Reference, binding.Version, curr.Reference)], null,
            new("BOUNDED", unit.Reference, [new("1", "12345678901234.0001"), new("12345678901234.0001", null)], "模拟数量政策"),
            new("BASE_DATE", "FIXED_END", day.AddDays(5)), new(true), paperSources, ["STA", "OUT"], ["A", "ZZ", "XT", "WG", "y"], ["P", "OLD"], ["E"]);
        string[] Cells(string back, string price) => ["STA", customerCode, "A", codes[0], "P", "E", codes[1], "P", "E", back, "P", "E", price];
        var first = Cells(codes[2], "8.7500");
        var second = Cells(codes[3], "0");
        var bytes = SheetPriceWorkbookTests.CreateWorkbook(rows: [SheetUnitPriceService.RequiredColumns, first, second]);
        var invalid = (string[])second.Clone();
        invalid[4] = "";
        invalid[8] = "未证";
        invalid[12] = "-1";
        var invalidBytes = SheetPriceWorkbookTests.CreateWorkbook(rows: [SheetUnitPriceService.RequiredColumns, first, invalid, first]);
        var wrongHeader = (string[])SheetUnitPriceService.RequiredColumns.Clone();
        (wrongHeader[0], wrongHeader[1]) = (wrongHeader[1], wrongHeader[0]);
        var headerBytes = SheetPriceWorkbookTests.CreateWorkbook(rows: [wrongHeader, first, second]);
        var ownerMissing = (string[])first.Clone();
        ownerMissing[2] = "ZZ";
        var amountInvalid = (string[])second.Clone();
        amountInvalid[6] = "NO-PAPER";
        amountInvalid[12] = "-1";
        var ownerMissingBytes = SheetPriceWorkbookTests.CreateWorkbook(
            rows: [SheetUnitPriceService.RequiredColumns, ownerMissing, amountInvalid]);
        var root = Path.Combine(Environment.GetEnvironmentVariable("CP6_PERMISSION_PG_ROOT")!, "wp04-04-files", Guid.NewGuid().ToString("N"));
        var fileOwner = ContentOwner(h, new LocalFileStore(root), new ContentInspector());
        var fileInput = await ContentInput(h, bytes);
        var originals = new[]
        {
            (Input: fileInput with { FileName = "price-original.xlsx" }, Bytes: bytes),
            (Input: fileInput with { OperationId = Guid.NewGuid(), FileId = Guid.NewGuid(), FileName = "price-invalid.xlsx",
                ByteLength = invalidBytes.Length, Digest = FileContentBytesV1.Digest(invalidBytes) }, Bytes: invalidBytes),
            (Input: fileInput with { OperationId = Guid.NewGuid(), FileId = Guid.NewGuid(), FileName = "price-header.xlsx",
                ByteLength = headerBytes.Length, Digest = FileContentBytesV1.Digest(headerBytes) }, Bytes: headerBytes),
            (Input: fileInput with { OperationId = Guid.NewGuid(), FileId = Guid.NewGuid(), FileName = "price-owner-missing.xlsx",
                ByteLength = ownerMissingBytes.Length, Digest = FileContentBytesV1.Digest(ownerMissingBytes) }, Bytes: ownerMissingBytes)
        };
        foreach (var original in originals) await fileOwner.UploadAsync(original.Input, new MemoryStream(original.Bytes));

        var legacy = new SheetUnitPrice
        {
            BaseCd = "BPA", RevisionDate = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), CustomerCd = customerCode, SheetFlute = "A",
            SalesStaffCd = "STA", PaperCdF = codes[0], PrintCdF = "P", EmbossCdF = "E", PaperCdC = codes[1], PrintCdC = "P", EmbossCdC = "E",
            PaperCdB = codes[2], PrintCdB = "P", EmbossCdB = "E", UnitPrice = 7.25m
        };
        h.Db.SheetUnitPrices.Add(legacy);
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var priceVersion = await h.Db.SheetUnitPrices.Where(x => x.Id == legacy.Id).Select(x => x.RowVersion).SingleAsync();

        var config = new Dictionary<string, string>
        {
            ["ASPNETCORE_URLS"] = "http://127.0.0.1:55472",
            ["Storage__LocalRoot"] = root,
            ["SheetPricePreflight__Profiles__0"] = JsonSerializer.Serialize(definition, PriceWire),
            ["SheetPricePreflight__Profiles__1"] = JsonSerializer.Serialize(definition with
            { ProfileId = "SIMULATED-PRICE-NO-ZERO", ZeroPolicy = new(false) }, PriceWire),
            ["FileContent__PriceWorkbookV1"] = "{\"revision\":\"1\",\"maxParts\":32,\"maxExpandedBytes\":100000,\"maxSheets\":4,\"maxRows\":100,\"maxCells\":1300,\"maxSharedStrings\":200}"
        };
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, config, requestTimeout: TimeSpan.FromSeconds(45));
        var cookies = await Login(host, h);
        async Task<T> Post<T>(string route, object input)
        {
            using var response = await host.Send(OperationsRequest(cookies, HttpMethod.Post, $"{PricePreviewApi}/{route}", input));
            return await ReadPrice<T>(response);
        }
        async Task<HttpResponseMessage> Upload(string name, byte[] payload, SheetPriceMetadataSelectionV1 selected)
        {
            var request = OperationsRequest(cookies, HttpMethod.Post, $"{PricePreviewApi}/imports/preview");
            var form = new MultipartFormDataContent();
            form.Add(new StringContent(context.LegalEntityKey), "legalEntityKey");
            form.Add(new StringContent(context.BaseCd), "baseCd");
            form.Add(new StringContent(context.BaseDate.ToString("yyyy-MM-dd")), "baseDate");
            form.Add(new StringContent("1"), "importDiv");
            form.Add(new StringContent(context.FormatVersion), "formatVersion");
            form.Add(new StringContent(JsonSerializer.Serialize(selected, PriceWire)), "metadataSelection");
            var attachment = new ByteArrayContent(payload);
            attachment.Headers.ContentType = new MediaTypeHeaderValue("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
            form.Add(attachment, "file", name);
            request.Content = form;
            using (request) return await host.Send(request);
        }

        var metadata = await Post<SheetPriceMetadataReadV1>("metadata-selections", context);
        Assert.Equal("COMPLETE", metadata.Knowledge);
        var profile = Assert.Single(metadata.Profiles, candidate => candidate.ProfileRef.ProfileId == definition.ProfileId);
        Assert.Equal("USD", profile.Currency.Code);
        Assert.Equal("CASE", profile.MeasureUnit.UnitKey);
        Assert.Equal("12345678901234.0001", profile.QuantityPolicy.Intervals[0].MaxExclusive);
        Assert.Equal(day.AddDays(5), profile.WindowPolicy.FixedEnd);
        Assert.Equal(product.Reference, Assert.Single(profile.ProductPolicy.AllowedProducts).Reference);
        var selection = new SheetPriceMetadataSelectionV1(metadata.ContextId, metadata.ContextDigest, profile.ProfileRef,
            [new("L:17", product.Reference, null), new("L:18", product.Reference, "模拟已批准零价")]);
        using var importedResponse = await Upload(originals[0].Input.FileName, bytes, selection);
        var imported = await ReadPrice<SheetPricePreviewReadV1>(importedResponse);
        Assert.Equal("INVALID", imported.Status);
        Assert.Equal("价格原件", imported.File!.SheetName);
        Assert.Equal(originals[0].Input.FileId, imported.File.Reference.Id);
        Assert.Equal(originals[0].Input.Digest, imported.File.Reference.Digest);
        Assert.NotEqual(imported.Rows[0].FullKey, imported.Rows[1].FullKey);
        Assert.All(imported.Rows, AssertOnlyUnprovenEmboss);
        var snapshot = imported.SupplementSnapshot;
        Assert.Equal(profile.ProfileRef, snapshot.ProfileSnapshot!.ProfileRef);
        Assert.Equal(metadata.ContextDigest, snapshot.MetadataContext.ContextDigest);
        Assert.Equal(profile.ProfileControlRevision, snapshot.ProfileControlRevision);
        Assert.Empty(snapshot.ResolvedRows);
        Assert.Equal(3, snapshot.DependencyHeadVector.Count(x => x.Owner is "Main.Erp.M_Staff" or "Main.Erp.M_GenericCode"));
        Assert.Contains(snapshot.DependencyHeadVector, x => x.Owner == product.Reference.Owner && x.Digest == product.Reference.Digest);

        SheetPriceManualRowV1 Manual(string[] row) => new(Guid.NewGuid(), row[0], row[1], row[2], row[3], row[4], row[5],
            row[6], row[7], row[8], row[9], row[10], row[11], row[12]);
        var manual = new[] { Manual(first), Manual(second) };
        var manualSelection = selection with { RowSupplements =
            [new("M:" + manual[0].RowId.ToString("D").ToUpperInvariant(), product.Reference, null),
             new("M:" + manual[1].RowId.ToString("D"), product.Reference, "模拟已批准零价")] };
        var manualRequest = new SheetPriceManualRequestV1(context.LegalEntityKey, context.BaseCd, context.BaseDate, context.ImportDiv,
            context.FormatVersion, "模拟人工输入", manualSelection, manual);
        var entered = await Post<SheetPricePreviewReadV1>("rows/preview", manualRequest);
        Assert.Equal("INVALID", entered.Status);
        Assert.All(entered.Rows, AssertOnlyUnprovenEmboss);
        Assert.Equal(imported.Rows.Select(x => x.FullKey!.PaperCdB).Order(), entered.Rows.Select(x => x.FullKey!.PaperCdB).Order());

        using var ownerMissingFileResponse = await Upload(originals[3].Input.FileName, ownerMissingBytes, selection);
        var ownerMissingFile = await ReadPrice<SheetPricePreviewReadV1>(ownerMissingFileResponse);
        var ownerMissingManual = await Post<SheetPricePreviewReadV1>("rows/preview", manualRequest with
        {
            Rows = [manual[0] with { SheetFlute = "ZZ" }, manual[1] with
                { SalesStaffCd = "OUT", PaperCdC = "NO-PAPER", PrintCdB = "OLD", UnitPrice = "-1" }]
        });
        var missingManualRow = "M:" + manual[0].RowId.ToString("D");
        bool MissingFlute(SheetPricePreviewReadV1 preview, string rowKey) => preview.Issues.Any(
            issue => issue.RowKey == rowKey && issue.Path == "sheetFlute" && issue.Code == "MASTER_UNPROVEN");
        var missingInFile = MissingFlute(ownerMissingFile, "L:17");
        var missingInManual = MissingFlute(ownerMissingManual, missingManualRow);
        Assert.True(missingInFile && missingInManual, $"缺少楞型 Owner 时须逐行拒绝。文件={missingInFile}，手工={missingInManual}");
        Assert.Equal("INVALID", ownerMissingFile.Status);
        Assert.Equal("INVALID", ownerMissingManual.Status);
        Assert.Contains(ownerMissingFile.Issues, issue => issue.RowKey == "L:18" && issue.Code == "PRICE_AMOUNT_INVALID");
        Assert.Contains(ownerMissingManual.Issues,
            issue => issue.RowKey == "M:" + manual[1].RowId.ToString("D") && issue.Code == "PRICE_AMOUNT_INVALID");
        Assert.Contains(ownerMissingFile.Issues, issue => issue.RowKey == "L:18" && issue.Path == "paperCdC" && issue.Code == "MASTER_UNPROVEN");
        var otherManualRow = Assert.Single(ownerMissingManual.Rows, row => row.RowKey != missingManualRow);
        foreach (var path in new[] { "salesStaffCd", "paperCdC", "printCdB" })
            Assert.Contains(otherManualRow.Issues, issue => issue.Path == path && issue.Code == "MASTER_UNPROVEN");

        var outOfScope = await Post<SheetPricePreviewReadV1>("rows/preview", manualRequest with
        {
            Rows = [manual[0] with { SheetFlute = "XT" }, manual[1] with { SheetFlute = "WG" },
                Manual(first) with { SheetFlute = "B" }, Manual(first) with { SheetFlute = "Y" }]
        });
        Assert.All(outOfScope.Rows, row => Assert.Contains(row.Issues,
            issue => issue.Path == "sheetFlute" && issue.Code == "MASTER_UNPROVEN"));

        var previousDate = day.AddDays(-1);
        var earlier = await Post<SheetPriceMetadataReadV1>("metadata-selections", context with { BaseDate = previousDate });
        var earlierPreview = await Post<SheetPricePreviewReadV1>("rows/preview", manualRequest with
        {
            BaseDate = previousDate,
            MetadataSelection = manualSelection with { ContextId = earlier.ContextId, ContextDigest = earlier.ContextDigest }
        });
        Assert.Equal("INVALID", earlierPreview.Status);
        Assert.All(earlierPreview.Rows, row =>
        {
            foreach (var path in new[] { "salesStaffCd", "sheetFlute", "paperCdF", "printCdF" })
                Assert.Contains(row.Issues, issue => issue.Path == path && issue.Code == "MASTER_UNPROVEN");
        });
        var noProduct = await Post<SheetPricePreviewReadV1>("rows/preview", manualRequest with
        {
            MetadataSelection = manualSelection with { RowSupplements = [manualSelection.RowSupplements[0], new("M:" + manual[1].RowId.ToString("D"), null, null)] }
        });
        Assert.NotEqual(entered.PreviewId, noProduct.PreviewId);
        Assert.Equal("INVALID", noProduct.Status);
        Assert.Contains(noProduct.Issues, x => x.Code == "PRODUCT_SELECTION_REQUIRED");
        Assert.Contains(noProduct.Issues, x => x.Code == "ZERO_REASON_REQUIRED");
        var zeroForbidden = await Post<SheetPricePreviewReadV1>("rows/preview", manualRequest with
        {
            MetadataSelection = manualSelection with { ProfileRef = Assert.Single(metadata.Profiles, candidate => !candidate.ZeroPolicy.AllowZero).ProfileRef }
        });
        Assert.Equal("INVALID", zeroForbidden.Status);
        Assert.Contains(zeroForbidden.Issues, x => x.Code == "ZERO_PRICE_FORBIDDEN");
        var invalidAmounts = await Post<SheetPricePreviewReadV1>("rows/preview", manualRequest with
        {
            Rows = [manual[0] with { UnitPrice = "1.23456" }, manual[1] with { UnitPrice = "123456789012.1234" }]
        });
        Assert.Equal("INVALID", invalidAmounts.Status);
        Assert.Equal(2, invalidAmounts.Issues.Count(x => x.Code == "PRICE_AMOUNT_INVALID"));

        using var errorsResponse = await Upload(originals[1].Input.FileName, invalidBytes, selection with { RowSupplements = [] });
        var errors = await ReadPrice<SheetPricePreviewReadV1>(errorsResponse);
        Assert.Equal("INVALID", errors.Status);
        Assert.Contains(errors.Issues, x => x.RowKey == "L:17" && x.Code == "PRODUCT_SELECTION_REQUIRED");
        Assert.Contains(errors.Issues, x => x.RowKey == "L:18" && x.Path == "printCdF" && x.Code == "FIELD_REQUIRED");
        Assert.Contains(errors.Issues, x => x.RowKey == "L:18" && x.Path == "embossCdC" && x.Code == "MASTER_UNPROVEN");
        Assert.Contains(errors.Issues, x => x.RowKey == "L:18" && x.Path == "unitPrice" && x.Code == "PRICE_AMOUNT_INVALID");
        Assert.Equal(new[] { 17, 19 }, errors.Issues.Where(x => x.Code == "DUPLICATE_ROW_KEYS").Select(x => x.SourceLine!.Value));
        using var swapped = await Upload(originals[2].Input.FileName, headerBytes, selection);
        Assert.Contains((await ReadPrice<SheetPricePreviewReadV1>(swapped)).Issues, x => x.Code == "HEADER_MISMATCH");

        using var xls = await Upload("old.xls", bytes, selection);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, xls.StatusCode);
        using var renamed = await Upload("old.xlsx", [0xD0, 0xCF, 0x11, 0xE0], selection);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, renamed.StatusCode);
        using var missing = await Upload("absent.xlsx", bytes, selection);
        var missingBody = await missing.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        await h.Db.Sys_RoleFieldPerms.AddAsync(new() { RoleId = 72, ResourceKey = "file-content", FieldName = "Content", Access = 3 });
        await h.Db.SaveChangesAsync();
        var refreshed = await Post<SheetPriceMetadataReadV1>("metadata-selections", context);
        using var hidden = await Upload(originals[0].Input.FileName, bytes, selection with { ContextId = refreshed.ContextId, ContextDigest = refreshed.ContextDigest });
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        Assert.Equal(missingBody, await hidden.Content.ReadAsStringAsync());

        await Units(h).CommandAsync(Revise(unit, unit.Profile with { Name = "模拟后继原件" }));
        using var stale = await host.Send(OperationsRequest(cookies, HttpMethod.Post, $"{PricePreviewApi}/rows/preview", manualRequest with
        { MetadataSelection = manualSelection with { ContextId = refreshed.ContextId, ContextDigest = refreshed.ContextDigest } }));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var noDefault = await Post<SheetPriceMetadataReadV1>("metadata-selections", context);
        Assert.Equal("UNPROVEN", noDefault.Knowledge);
        Assert.Empty(noDefault.Profiles);
        Assert.Equal(1, await h.Db.SheetUnitPrices.CountAsync());
        Assert.Equal(0, await h.Db.SheetUnitPriceEstimates.CountAsync());
        Assert.Equal(priceVersion, await h.Db.SheetUnitPrices.Where(x => x.Id == legacy.Id).Select(x => x.RowVersion).SingleAsync());
        Assert.Equal(7.25m, await h.Db.SheetUnitPrices.Where(x => x.Id == legacy.Id).Select(x => x.UnitPrice).SingleAsync());
    }

    private static void AssertOnlyUnprovenEmboss(SheetPricePreviewRowV1 row)
    {
        Assert.NotNull(row.FullKey);
        Assert.Null(row.ExpectedPriceHead);
        Assert.Equal("ERROR", row.Classification);
        Assert.Equal(new[] { "embossCdB", "embossCdC", "embossCdF" },
            row.Issues.Select(issue => issue.Path).Order(StringComparer.Ordinal));
        Assert.All(row.Issues, issue => Assert.Equal("MASTER_UNPROVEN", issue.Code));
    }

    private static async Task<T> ReadPrice<T>(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, await OperationsFailure(response));
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("data").Deserialize<T>(PriceWire)!;
    }
}
