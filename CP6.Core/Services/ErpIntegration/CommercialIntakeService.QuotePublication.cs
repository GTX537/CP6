using System.Globalization;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using Npgsql;
using static CP6.Core.Services.ErpIntegration.CommercialCanonicalV1;
using static CP6.Core.Services.ErpIntegration.CommercialProtectionStoreV1;

namespace CP6.Core.Services.ErpIntegration;

// 只接受受理机构按这份受理结果冻结的路由。查当前默认路由不能实现此合同。
internal interface IQuoteRouteAuthorityV1
{
    Task<CommercialRouteV1?> HoldFrozenRouteAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        IcRequestLocatorV1 locator, string intakeId, string receiptId, string resultHash, CancellationToken ct);
}

public sealed partial class CommercialIntakeService
{
    internal async Task<CommercialRouteV1?> QuoteRoute(CP6Context context, NpgsqlTransaction tx, OperationsAccessV1 access,
        QuoteSource held, CancellationToken ct)
    {
        await held.RequireHeld(context, tx, access.ActorId, ct);
        if (Authority is not IQuoteRouteAuthorityV1 routes) return null;
        var origin = held.Origin;
        var db = tx.Connection!;
        var row = await Find(db, tx, origin.Tenant, origin.Id, origin.Version, ct) ?? throw Failure("ORIGINAL_UNPROVEN");
        await using var query = Command(db, tx, """
            SELECT receipt_id FROM erp_integration.ic_decision_v1
            WHERE tenant_id=@t AND h=@h AND v=@v AND outcome='ACCEPTED'
            """, ("t", origin.Tenant), ("h", origin.Id), ("v", origin.Version));
        var receipt = await query.ExecuteScalarAsync(ct) as string ?? throw Failure("ORIGINAL_UNPROVEN");
        var route = await routes.HoldFrozenRouteAsync(db, tx, row.Locator, origin.IntakeId!, receipt, held.Result.Digest, ct);
        if (route == null) return null;
        CommercialWireV1.RequireRoute(route);
        if (route.TenantId != origin.Tenant || route.LegalEntityKey != origin.Legal || route.Contract != CommercialOriginalV1.Quote ||
            route.Consumer != "CRM_OPP" || route.Authority != "MAIN_QUOTE" || route.Producer is "CRM_HO" or "MAIN_INTAKE")
            throw Failure("RESULT_GENERATION_UNSUPPORTED");
        return route;
    }

    internal sealed record PreparedQuote(CommercialOriginalV1 Wire, Func<CancellationToken, Task<IcTrustV1>> Register,
        Func<CancellationToken, Task> Verify, DateTimeOffset ValidUntil);

    // 只构造受理对应的下一条消息，不提前写登记、控制或目录。
    internal async Task<PreparedQuote> HoldQuotePublication(CP6Context context, NpgsqlTransaction tx,
        OperationsAccessV1 access, QuoteSource source, CommercialRouteV1 route, QuoteStateV1 state,
        QuoteResultPublisherV1.Entry? prior, CancellationToken ct, bool issue = false, bool accept = false,
        string? stopFrom = null, string? stopTo = null)
    {
        await source.RequireHeld(context, tx, access.ActorId, ct);
        var db = tx.Connection!;
        var t = state.TenantId;
        var h = source.Origin.Id;
        await HoldDirectory(db, tx, t, h, true, ct);
        var row = await Find(db, tx, t, h, source.Origin.Version, ct) ?? throw Failure("ORIGINAL_UNPROVEN");
        if (source.Origin.Quote != state.QuoteId || state.Body.LegalEntityKey != route.LegalEntityKey ||
            prior != null && prior.Route != route) throw Failure("RESULT_GENERATION_UNSUPPORTED");
        var stream = state.QuoteId.ToString("D");
        await LockKeyAsync(db, tx, "ic-quote-stream", t, Digest("QTN-STREAM-1",
            new { route.Authority, route.LegalEntityKey, stream }), ct);
        var number = prior?.Ordinal ?? 0;
        if (number == long.MaxValue) throw Failure("SEQUENCE_EXHAUSTED");
        var ordinal = Version(number + 1);
        var at = await store.NowAsync(db, tx, ct);
        var prices = state.Sources ?? throw Failure("ORIGINAL_UNPROVEN");
        // 停止沿用原封版金额。过期、失效的旧价格不需要重新取得前向资格。
        var stopping = stopTo != null;
        if (stopping && (issue || accept || (stopFrom, stopTo) is not
            (("WITHDRAWN", "ACCEPTED") or ("ISSUED", "REJECTED") or ("DRAFT" or "ISSUED" or "ACCEPTED" or "WITHDRAWN", "WITHDRAWN"))))
            throw Failure("CONTRACT_INVALID");
        var totals = stopping ? state.Version?.Content.Totals ?? throw Failure("ORIGINAL_UNPROVEN")
            : FormalQuoteRulesV1.Calculate(state.Body, prices, at);
        var amount = decimal.Parse(totals.Net, CultureInfo.InvariantCulture);
        var eventId = Guid.NewGuid().ToString("D");
        var receiptId = Guid.NewGuid().ToString("D");
        if (issue && accept) throw Failure("CONTRACT_INVALID");
        var sameVersion = issue || accept || stopping;
        var version = Version(sameVersion ? state.VersionNo : checked(state.VersionNo + 1));
        var preceding = sameVersion ? state.VersionNo - 1 : state.VersionNo;
        if (sameVersion)
        {
            if (prior == null || state.Version == null || state.Phase != "SEALED") throw Failure("INCOMPLETE");
            using var previous = JsonDocument.Parse(prior.Body);
            var head = previous.RootElement;
            if (!head.GetProperty("quoteVersion").ValueEquals(version) ||
                !head.GetProperty("quoteStatus").ValueEquals(stopFrom ?? (accept ? "ISSUED" : "DRAFT")) ||
                (accept || stopping) && (!head.GetProperty("net").GetProperty("amount").ValueEquals(amount.ToString("F4", CultureInfo.InvariantCulture)) ||
                    !head.GetProperty("net").GetProperty("currency").ValueEquals(prices.CurrencyCode) ||
                    // 原件可精确到亚毫秒，前驱和后继必须使用同一份消息时间投影。
                    !JsonElement.DeepEquals(head.GetProperty("validUntil"),
                        JsonSerializer.SerializeToElement(state.Body.ValidUntilUtc, CommercialCanonicalV1.Json))))
                throw Failure("PREDECESSOR_CONFLICT");
        }
        object Body(IcEvidenceRefV1 evidence) => new
        {
            schemaVersion = route.Contract, tenantId = t, eventId, route.Producer, route.Epoch,
            source = row.Wire.Coordinates.Source, sequence = new { ordinal,
                previousOrdinal = number == 0 ? null : Version(number), previousBusinessDigest = prior?.BusinessDigest },
            route.Authority, route.LegalEntityKey, quoteKey = stream, quoteVersion = version,
            supersedesQuoteVersion = preceding == 0 ? null : Version(preceding),
            quoteStatus = stopTo ?? (accept ? "ACCEPTED" : issue ? "ISSUED" : "DRAFT"),
            net = new { amount = amount.ToString("F4", CultureInfo.InvariantCulture), currency = prices.CurrencyCode,
                basis = "NET_EX_TAX_AFTER_DISCOUNT", currencyPolicyVersion = prices.Currency.Version },
            tax = (object?)null, gross = (object?)null, validUntil = state.Body.ValidUntilUtc,
            ownerRecordedAt = at, mainReceiptId = receiptId, ownerEvidence = evidence
        };
        var blank = new IcEvidenceRefV1(route.Authority, receiptId, version, "");
        var signed = SignBound(CommercialOriginalV1.Quote, Body(blank), blank);
        var bytes = Data(Body(signed));
        var wire = CommercialOriginalV1.Capture(route, CommercialOriginalV1.Hash(bytes), bytes);
        var scope = await HoldAsync(db, tx, t, "result", ct, access.ActorId, iamHeld: true);
        var publication = new IcSourcePublicationV1(route.Authority, ordinal, scope.Scope.WriterPolicy, wire.BodyHash,
            route.Authority, scope.Scope.Generation, route.Epoch);
        var register = await HoldResult(db, tx, wire, publication, true, ct);
        async Task Verify(CancellationToken last)
        {
            await source.Recheck(last);
            if (await QuoteRoute(context, tx, access, source, last) != route) throw Failure("RESULT_GENERATION_UNSUPPORTED");
            await Authority.HoldCurrentAsync(db, tx, new(IcAuthorityActionV1.PublishSource, t, route.Authority,
                Participant: new(route.Authority, CommercialProtectionV1.Subject(wire), CommercialProtectionV1.CrmResultProjection),
                Original: wire, Publication: publication), last);
            await CheckDeadline(db, tx, scope.Scope.ValidUntil, last);
        }
        return new(wire, register, Verify, scope.Scope.ValidUntil);
    }

    // I13 在分页之前核对全链。目录断档或跨代时，不能把当前页冒充完整历史。
    private async Task<bool> CompleteQuotes(NpgsqlConnection db, NpgsqlTransaction tx, Guid tenant, Guid handoff,
        long version, CancellationToken ct)
    {
        await using var cmd = Command(db, tx, """
            SELECT business_key,ordinal,producer,epoch,event_id,original_cipher,business_digest,body_hash
            FROM erp_integration.ic_result_v1 WHERE tenant_id=@t AND h=@h AND v=@v AND contract='OPP-QUOTE/1'
            ORDER BY business_key,ordinal
            """, ("t", tenant), ("h", handoff), ("v", version));
        await using var read = await cmd.ExecuteReaderAsync(ct);
        CommercialOriginalV1? previous = null;
        while (await read.ReadAsync(ct))
        {
            var address = Digest("IC-RESULT-ADDRESS-1", new { producer = read.GetString(2),
                contract = CommercialOriginalV1.Quote, epoch = read.GetString(3), eventId = read.GetString(4) });
            var saved = store.Open<Original>(tenant, "result", address, (byte[])read[5]);
            var wire = saved.Reopen();
            var current = wire.Coordinates;
            if (previous?.Coordinates.BusinessKey != current.BusinessKey) previous = null;
            if (current.BusinessKey != read.GetString(0) || current.Ordinal != Version(read.GetInt64(1)) ||
                current.BusinessDigest != read.GetString(6) || wire.BodyHash != read.GetString(7) ||
                current.Source.HandoffId != handoff || current.Source.RequestVersion != Version(version) ||
                wire.Route.TenantId != tenant || ResultKey(wire.Route, current.EventId) != address ||
                saved.Transport.Trust is not { VerificationRef.Length: > 0 } trust || trust.Authority != wire.Route.Authority ||
                trust.Producer != wire.Route.Producer || trust.Epoch != wire.Route.Epoch || trust.TenantId != tenant ||
                trust.ContractVersion != CommercialOriginalV1.Quote) return false;
            using var doc = JsonDocument.Parse(wire.OriginalBytes());
            var seq = doc.RootElement.GetProperty("sequence");
            if (previous == null ? current.Ordinal != "1" : previous.Route != wire.Route ||
                !seq.GetProperty("previousOrdinal").ValueEquals(previous.Coordinates.Ordinal) ||
                !seq.GetProperty("previousBusinessDigest").ValueEquals(previous.Coordinates.BusinessDigest)) return false;
            previous = wire;
        }
        return true;
    }
    // I13 以消费方持有的准确流成员为下界。跨页时沿用目录切点、分页凭据和最终代次复核。
    internal async Task<IcResultItemV1[]> QuoteChainAsync(CP6.Core.Services.Plm.EngineeringIntakeCallerV1 caller,
        IcOriginalQueryV1 query, IcMinimumV1 minimum, CancellationToken ct)
    {
        if (minimum.Stream.ContractVersion != CommercialOriginalV1.Quote || query.PageToken != null)
            throw Failure("CONTRACT_INVALID");
        var cut = await CutAsync(caller, new(Guid.NewGuid(), Digest("QTN-I13-1", new { query, minimum }),
            query, [minimum]), ct);
        if (cut.Cut is not { Complete: true } snapshot) throw Failure("INCOMPLETE");
        var results = new List<IcResultItemV1>();
        string? cursor = null;
        do
        {
            var page = await PageAsync(caller, new(snapshot.CutId, query, cursor, 100), ct);
            if (page.Page.Observation != "FOUND") throw Failure("INCOMPLETE");
            foreach (var item in page.Page.Results.Where(i => i.Contract == CommercialOriginalV1.Quote &&
                         i.BusinessKey == minimum.BusinessKey))
            {
                if (item.ReceivedTrust.Producer != minimum.Stream.Producer || item.ReceivedTrust.Epoch != minimum.Stream.Epoch ||
                    item.Ordinal != Version(results.Count + 1L)) throw Failure("INCOMPLETE");
                results.Add(item);
            }
            cursor = page.NextToken;
        } while (cursor != null);
        if (results.Count < CommercialWireV1.Revision(minimum.Ordinal) ||
            (await RecheckAsync(caller, new(snapshot), ct)).Knowledge != "UNCHANGED") throw Failure("INCOMPLETE");
        return [.. results];
    }
}
