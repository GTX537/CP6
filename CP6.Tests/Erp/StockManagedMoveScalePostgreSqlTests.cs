using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.Reservations.RsvRules;
using Formal = CP6.Core.Services.Wms.RmaFormalStoreV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        private const int MoveBytes = 2 * 1024 * 1024;

        private static async Task RejectSizeAsync(ManagedCase c, StockPostingAuthorityV1 excess)
        {
            c.Source.Quantity.Plans[excess.Intent.Id] = excess;
            var error = await NoChangeAsync(c, () =>
                c.Stock.PostManagedMoveAsync(c.Source, excess.Intent, excess.Intent.Id, default));
            Assert.Equal((413, "STOCK_ATOMIC_GROUP_TOO_LARGE"), (error.Status, error.Message));
            c.Source.Quantity.Plans[c.Plan.Intent.Id] = c.Plan;
        }

        private static async Task VerifySizeAsync(ManagedCase c, int lines, int spans, decimal moved)
        {
            var result = await c.Post();
            await EvidenceAsync(c, result);
            Assert.Equal(lines * 2, result.Result!.RelatedMovementIds.Distinct().Count());
            Assert.Equal(lines, result.Result.Roots.Length);
            Assert.Equal(spans * 2, await c.H.Db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_stock_posting_v1.root_legs
                WHERE tenant_id={c.H.Tenant} AND terminal_id={result.OperationId}
                """).SingleAsync());
            Assert.Equal(1, await c.H.Db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_stock_posting_v1.results
                WHERE tenant_id={c.H.Tenant} AND intent_id={c.Plan.Intent.Id}
                """).SingleAsync());
            var balances = await c.H.Db.Stocks.AsNoTracking().Where(s => s.LotNo == c.Plan.Lines[0].LotCode && !s.IsDeleted)
                .ToDictionaryAsync(s => s.LocationCd, s => s.PhysicalQty);
            Assert.Equal(100m, balances.Values.Sum());
            Assert.Equal(moved, balances["SCALE"]);
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1060C_Lines500()
        {
            await using var f = await MovePurchases("NONE", true, "100");
            var root = Assert.Single(f.Roots);
            var birth = await BirthAsync(f, root);
            var target = await TargetAsync(f, "SCALE");
            var rows = Enumerable.Range(0, 501).Select(i => new MoveRow(birth, birth.Places.Single(), target,
                [new(root, Text(i / 10m), Text((i + 1) / 10m))])).ToArray();
            var c = await PrepareMoveAsync(f, await MovePlanAsync(f, rows[..500]));
            Assert.Equal(500, c.Plan.Manifest.Parts.DistinctBy(p => p.Occurrence).Count());
            await RejectSizeAsync(c, await MovePlanAsync(f, rows));
            await VerifySizeAsync(c, 500, 500, 50m);
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1060C_Spans2000()
        {
            await using var f = await MovePurchases("NONE", true, "100");
            var root = Assert.Single(f.Roots);
            var birth = await BirthAsync(f, root);
            var target = await TargetAsync(f, "SCALE");
            var spans = Enumerable.Range(0, 2001).Select(i =>
                new ReturnStockSpanV1(root, Text(i / 100m), Text((i + 1) / 100m))).ToArray();
            MoveRow[] Rows(int count) => spans.Take(count).Chunk(400)
                .Select(s => new MoveRow(birth, birth.Places.Single(), target, s)).ToArray();
            var c = await PrepareMoveAsync(f, await MovePlanAsync(f, Rows(2000)));
            await RejectSizeAsync(c, await MovePlanAsync(f, Rows(2001)));
            await VerifySizeAsync(c, 5, 2000, 20m);
        }

        private static (int Data, int Request, int Manifest) Sizes(StockPostingAuthorityV1 plan) =>
            (Encoding.UTF8.GetByteCount(plan.Request.Data.GetRawText()), Formal.Encode(plan.Request).Length,
                Formal.Encode(plan.Manifest).Length);

        private static StockPostingAuthorityV1 AtSize(StockPostingAuthorityV1 input, string field, int target)
        {
            var request = input.Request;
            var manifest = input.Manifest;
            var size = Sizes(input);
            if (field == "data")
            {
                var json = request.Data.GetRawText();
                var padded = json.Insert(1, new string(' ', target - size.Data));
                request = request with { Data = JsonSerializer.Deserialize<JsonElement>(padded) };
            }
            else if (field == "request")
            {
                request = request with { Reason = request.Reason + new string('x', target - size.Request) };
            }
            else
            {
                // 先扩充只属于清单的 occurrence，再调整两侧共有的来源键。每个字段仍在封闭合同长度内。
                var remaining = target - size.Manifest;
                string Grow(string original, int max)
                {
                    var room = max - original.Length;
                    var chinese = Math.Min(room - 5, remaining / 6);
                    var ascii = Math.Min(room - chinese, remaining - 6 * chinese);
                    remaining -= 6 * chinese + ascii;
                    return original + new string('移', chinese) + new string('a', ascii);
                }
                var parts = manifest.Parts.Select(p => p with { Occurrence = p.Occurrence with
                {
                    OccurrenceKey = Grow(p.Occurrence.OccurrenceKey, 160), EffectKey = Grow(p.Occurrence.EffectKey, 160)
                } }).ToArray();
                var lines = JsonNode.Parse(request.Data.GetRawText())!.AsObject();
                for (var i = 0; i < parts.Length && remaining > 0; i++)
                {
                    var part = parts[i];
                    var source = part.Source with
                    {
                        DocumentId = Grow(part.Source.DocumentId, 160), LineId = Grow(part.Source.LineId, 160),
                        SourceVersion = Grow(part.Source.SourceVersion, 100)
                    };
                    var line = lines["lines"]![i]!.AsObject();
                    line["sourceUse"]!["source"] = JsonSerializer.SerializeToNode(source, Formal.Json);
                    parts[i] = part with { Source = source, LineBusinessDigest = StockPostingBusinessV1.Line(line) };
                }
                Assert.Equal(0, remaining);
                manifest = manifest with { Parts = parts };
                request = request with { Data = Element(lines), ExecutionManifestRef = request.ExecutionManifestRef with
                    { Digest = Formal.Digest(manifest) } };
            }
            var plan = input with { Manifest = manifest, Request = request, Intent = input.Intent with { Digest = Formal.Digest(request) } };
            var sizes = Sizes(plan);
            Assert.Contains("移", request.Reason);
            Assert.Equal(target, field switch { "data" => sizes.Data, "request" => sizes.Request, _ => sizes.Manifest });
            Assert.True(field == "data" || sizes.Data < MoveBytes);
            Assert.True(field == "request" || sizes.Request < MoveBytes);
            Assert.True(field == "manifest" || sizes.Manifest < MoveBytes);
            return plan;
        }

        [TenantManagementPostgresTheory]
        [InlineData("data")]
        [InlineData("request")]
        [InlineData("manifest")]
        public async Task WP1060C_Bytes2MiB(string field)
        {
            await using var f = await MovePurchases("NONE", true, "100");
            var root = Assert.Single(f.Roots);
            var birth = await BirthAsync(f, root);
            var target = await TargetAsync(f, "SCALE");
            var count = field == "manifest" ? 480 : 1;
            async Task<StockPostingAuthorityV1> Input(int offset)
            {
                var rows = Enumerable.Range(offset, count).Select(i => new MoveRow(birth, birth.Places.Single(), target,
                    [new(root, Text(i / 10m), Text((i + 1) / 10m))])).ToArray();
                return await MovePlanAsync(f, rows);
            }
            var first = await Input(0);
            var below = await PrepareMoveAsync(f, AtSize(first, field, MoveBytes - 1));
            await RejectSizeAsync(below, AtSize(first, field, MoveBytes + 1));
            output.WriteLine($"度量 {field}，略低于上限的三项字节数 {Sizes(below.Plan)}");
            await VerifySizeAsync(below, count, count, count / 10m);
            var equal = await PrepareMoveAsync(f, AtSize(await Input(count), field, MoveBytes));
            output.WriteLine($"度量 {field}，等限的三项字节数 {Sizes(equal.Plan)}");
            await VerifySizeAsync(equal, count, count, 2 * count / 10m);
        }
    }
}
