using System.Text.Json;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.RfqCommercialWire;

namespace CP6.Core.Services.Pur;

public sealed partial class RfqRevisionOwner
{
    private sealed record LocalFenceRequest(string OriginalMethod, string OriginalPath, string OriginalRequestHash);
    private sealed record FenceSite(string Legal, string Site);
    private sealed record LocalFence(Guid Original, Guid Fence, Guid Actor, string OriginalHash, string Digest, byte[] Scope, Guid? Resource, byte[] Response);

    private Task<LocalFence?> FindFence(Guid id, CancellationToken ct) => db.Database.SqlQuery<LocalFence>($"""
        SELECT original_id AS "Original",fence_id AS "Fence",actor AS "Actor",original_hash AS "OriginalHash",digest AS "Digest",
            scope AS "Scope",resource AS "Resource",response AS "Response" FROM cp6_rfq_v1.local_fences
        WHERE tenant_id={Tenant} AND (original_id={id} OR fence_id={id})
        """).SingleOrDefaultAsync(ct);

    private async Task ReadFence(Access a, LocalFence saved, CancellationToken ct)
    {
        if (saved.Actor != a.Actor.UserId || !a.Can("command.read") || !a.Fields.Fields["Result"].CanRead) throw Missing();
        var scopes = Parse<FenceSite[]>(saved.Scope).ToHashSet();
        var site = a.Sites.FirstOrDefault(s => scopes.Contains(new(s.Legal, s.Site))) ?? throw Missing();
        a.Pin(site.Until);
        if (saved.Resource is { } id) await Readable(a, id, null, ct);
    }

    // 只有此 Owner 能证明全部效果同事务提交的入口才可封闭。外部投递、已保护组的取消另由其 Owner 决定。
    private static (string Action, string? Kind, Guid? Resource) FenceRoute(LocalFenceRequest request)
    {
        const string root = "/api/pur/rfq/v1/";
        Require(request.OriginalPath.StartsWith(root, StringComparison.Ordinal) && request.OriginalRequestHash.Length == 64 &&
            request.OriginalRequestHash.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'), "RFQ_INVALID_INPUT", 400);
        var p = request.OriginalPath[root.Length..].Split('/');
        return (request.OriginalMethod, p) switch
        {
            ("POST", ["rfqs"]) => ("create", null, null),
            ("POST", ["comparisons"]) => ("compare", null, null),
            ("POST", ["decisions"]) => ("decision.edit", null, null),
            ("POST", ["approval-intents"]) => ("approval.submit", null, null),
            ("POST", ["bases"]) => ("basis.prepare", null, null),
            ("PATCH", ["rfq-revisions", var id]) => ("draft.edit", "RFQ_REVISION", Id(id)),
            ("POST", ["rfq-revisions", var id, "issue"]) => ("issue", "RFQ_REVISION", Id(id)),
            ("PATCH", ["quote-versions", var id]) => ("quote.edit", "QUOTE_VERSION", Id(id)),
            ("POST", ["quote-versions", var id, "record"]) => ("quote.record", "QUOTE_VERSION", Id(id)),
            ("POST", ["quote-versions", var id, "successors"]) => ("quote.edit", "QUOTE_VERSION", Id(id)),
            ("POST", ["quote-versions", var id, "withdraw"]) => ("quote.withdraw", "QUOTE_VERSION", Id(id)),
            ("POST", ["prices", "from-decisions", var id]) => ("price.edit", "SELECTION", Id(id)),
            ("POST", ["prices", var id, "publish"]) => ("price.publish", "PRICE_DRAFT", Id(id)),
            ("POST", ["prices", var id, "successors"]) => ("price.edit", "PRICE_DRAFT", Id(id)),
            ("POST", ["prices", var id, "stop"]) => ("price.stop", "PRICE_DRAFT", Id(id)),
            ("POST", ["bases", var id, "freeze"]) => ("basis.freeze", "BASIS", Id(id)),
            ("POST", ["bases", var id, "release"]) => ("basis.release", "BASIS", Id(id)),
            _ => throw Error("RFQ_FENCE_LOCAL_ONLY", 422)
        };
    }

    internal Task<RfqReply> Fence(Guid original, Guid key, byte[] raw, CancellationToken ct) => Run(true, async (a, t) =>
    {
        if (!a.Can("command.read") || !a.Fields.Fields["Result"].CanRead) throw Missing();
        Require(key != original, "RFQ_INVALID_INPUT", 400);
        var path = $"/api/pur/rfq/v1/commands/{original:D}/fence-unobserved";
        var bytes = CommandInput("POST", path, raw);
        var journal = new MainOwnerOperationJournalV1(db);
        var saved = await FindFence(original, t);
        if (saved != null)
        {
            await ReadFence(a, saved, t);
            if (saved.Original == original && saved.Fence == key)
            {
                var entry = await journal.Read(JournalPrefix + "fence", key, t);
                Require(entry != null && entry.Actor == saved.Actor && entry.Contract == Contract, "RFQ_HISTORY_UNPROVEN", 503);
                Require(MainOwnerOperationJournalV1.Matches(entry!, bytes), "RFQ_COMMAND_CONTENT_CONFLICT", 409);
                return new RfqReply(200, saved.Response);
            }
        }

        // 任一键占用时，先核该记录的普通读权，再返回原命令已存在或键冲突。
        var occupiedFence = await FindFence(key, t);
        if (occupiedFence != null && occupiedFence.Fence != saved?.Fence) await ReadFence(a, occupiedFence, t);
        var occupiedCommand = await FindCommand(key, t);
        if (occupiedCommand != null) await Replay(a, key, occupiedCommand, null, t);
        var committed = await FindCommand(original, t);
        if (committed != null) await Replay(a, original, committed, null, t);
        if (saved != null || occupiedFence != null || occupiedCommand != null) throw Error("RFQ_COMMAND_CONTENT_CONFLICT", 409);
        if (committed != null) throw Error("RFQ_COMMAND_ALREADY_OBSERVED", 409);

        if (!a.Can("command.fence")) throw Missing();
        ValidateCommand(raw);
        var input = Parse<LocalFenceRequest>(raw);
        var route = FenceRoute(input);
        if (!a.Can(route.Action)) throw Missing();
        foreach (var id in new[] { original, key }.Order())
            Require(await db.Database.SqlQuery<bool>($"""
                SELECT pg_try_advisory_xact_lock(hashtextextended({$"cp6-rfq/{Tenant:D}/command/{id:D}"},0)) AS "Value"
                """).SingleAsync(t), "RFQ_COMMAND_BUSY", 409);
        var sites = a.Sites;
        if (route.Resource is { } rid)
        {
            var doc = await Readable(a, rid, route.Kind, t);
            sites = [a.Site(doc.Site)];
        }
        var scope = Canonical(sites.OrderBy(s => s.Legal, StringComparer.Ordinal).ThenBy(s => s.Site, StringComparer.Ordinal)
            .Select(s => new FenceSite(s.Legal, s.Site)).ToArray());
        var result = JsonSerializer.SerializeToUtf8Bytes(new
        {
            commandId = original,
            fenceCommandId = key,
            state = "CANCELLED_NO_EFFECT",
            outcome = "CANCELLED_NO_EFFECT",
            effect = "LOCAL_COMMAND_FENCED",
            resource = (object?)null,
            canReplay = false,
            canFenceLocal = false,
            recordedAt = clock.GetUtcNow()
        }, RfqCommercialWire.Json);
        await journal.Store(JournalPrefix + "fence", Contract, key, a.Actor.UserId, bytes, new { Response = result },
            route.Resource is Guid resource ? [resource] : [], new { original, input.OriginalMethod, input.OriginalPath, input.OriginalRequestHash }, t);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_rfq_v1.local_fences VALUES({Tenant},{original},{key},{a.Actor.UserId},{input.OriginalRequestHash},
                {Hash(bytes)},{scope},{route.Resource},{result})
            """, t);
        return new RfqReply(200, result);
    }, ct);
}
