using System.Globalization;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static CP6.Core.Services.Pur.RfqCommercialWire;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseOrderCommercialOwner
{
    private const string Api = "/api/pur/po/v1/";
    private static string Seq(long value) => value.ToString(CultureInfo.InvariantCulture);
    private static string Version(Guid id) => Convert.ToBase64String(id.ToByteArray());
    internal Task<object> Options(CancellationToken ct) => Run<object>(false, (a, _) => Task.FromResult<object>(new
    {
        actorKey = a.Actor.UserId,
        sites = a.Sites.Select(s => new { siteKey = s.SiteKey, legalEntityKey = s.Legal, evidenceMode = s.Mode }),
        capabilities = a.Actor.ActionKeys.Where(x => x.StartsWith(Menu + ":", StringComparison.Ordinal)).Order(StringComparer.Ordinal),
        canWriteCommercial = a.CanWrite("Commercial") && a.CanWrite("Source")
    }), ct);

    internal Task<object> Order(Guid id, CancellationToken ct) => Run<object>(false, async (a, t) =>
    {
        var h = await ReadOrder(a, id, t);
        var events = await Events(id, t);
        var content = await Content(h, t);
        var release = events.LastOrDefault(e => e.Kind == "PO_RELEASED");
        var confirmed = events.Where(e => e.Kind == "CONFIRMATION_APPLIED").SelectMany(e => Parse<Confirmed>(e.Body).ScheduleIds).ToHashSet();
        var schedules = content.Lines.SelectMany(l => l.Schedules).ToArray();
        var heads = ResponseHeads(events);
        var confirmedBindings = events.Where(e => e.Kind == "CONFIRMATION_APPLIED").SelectMany(e => Parse<Confirmed>(e.Body).ResponseHeadBindings).ToArray();
        var disputed = confirmedBindings.Where(b => !heads.TryGetValue(Id(b.ScheduleId), out var head) ||
            head.State != "CURRENT" || head.Response?.ResponseRef != b.ResponseRef).Select(b => b.ScheduleId).ToArray();
        return new
        {
            h.Id,
            h.PoNo,
            originKind = h.Origin,
            h.CreationKey,
            h.ManifestHash,
            initialRevisionId = h.Revision,
            activeRevisionId = release?.Revision,
            version = Version(events[^1].Id),
            revisionVersion = Version(release?.Id ?? h.Revision),
            state = release == null ? "DRAFT" : "ACTIVE",
            h.Supplier,
            h.Currency,
            h.SiteKey,
            evidenceMode = h.Mode,
            confirmation = disputed.Length > 0 ? "DISPUTED" : confirmed.Count == 0 ? "NOT_CONFIRMED" : schedules.All(s => confirmed.Contains(s.Id)) ? "CONFIRMED" : "PARTIAL",
            responseHeads = heads.Values.OrderBy(h => h.ScheduleId),
            supplierCommitmentChanged = disputed,
            content,
            contentHash = Hash(Canonical(content)),
            events = events.Where(e => e.Kind != WorkEvent && e.Kind != LateEvent && e.Kind != ReceiptDifferenceEvent)
                .Select(e => new { e.Id, e.Kind, e.Ordinal, e.At, version = Version(e.Id), data = Parse<JsonElement>(e.Body) })
        };
    }, ct);

    private async Task<PoCommercialContent> Content(Header h, CancellationToken ct) =>
        Parse<PoCommercialContent>(await db.Database.SqlQuery<byte[]>($"""
            SELECT content AS "Value" FROM cp6_po_v1.revisions WHERE tenant_id={Tenant} AND po_id={h.Id} AND id={h.Revision}
            """).SingleAsync(ct));

    internal Task<object> CreationResult(Guid creationKey, CancellationToken ct) => Run<object>(false, async (a, t) =>
    {
        if (!a.Can("command.read")) throw Missing();
        var header = await Headers().SingleOrDefaultAsync(h => h.CreationKey == creationKey, t);
        if (header == null) return await ReadStoppedGroup(a, creationKey, await FindStop(creationKey, t) ?? throw Missing(), t);
        await ReadOrder(a, header.Id, t);
        return Parse<JsonElement>((await Events(header.Id, t)).Single(e => e.Kind == "PO_CREATED").Body);
    }, ct);

    internal async Task<JsonElement?> ReadRfqExecution(System.Data.Common.DbTransaction transaction, Guid group, string hash, CancellationToken ct)
    {
        BpUseScopeGate.RequireTransaction(db, transaction, serializable: true);
        // PO 权限拒绝只放弃可选投影。数据库拒绝会中止当前子事务，回滚到保存点后 RFQ 仍能完成原读门。
        const string savepoint = "rfq_po_projection";
        await transaction.SaveAsync(savepoint, ct);
        JsonElement? result;
        try
        {
            result = await ReadAuthorizedRfqExecution(group, hash, ct);
        }
        catch (Exception error) when (error is PostgresException { SqlState: PostgresErrorCodes.InsufficientPrivilege }
            or OrderPriceCorrectionException { Status: 403 or 404 } or IamAdministrationExceptionV1 { Status: 403 or 404 })
        {
            await transaction.RollbackAsync(savepoint, ct);
            result = null;
        }
        await transaction.ReleaseAsync(savepoint, ct);
        return result;
    }

    private async Task<JsonElement?> ReadAuthorizedRfqExecution(Guid group, string hash, CancellationToken ct)
    {
        var access = await AccessNow(ct);
        if (!access.Can("command.read")) return null;
        var header = await Headers().SingleOrDefaultAsync(h => h.CreationKey == group && h.Origin == "RFQ", ct);
        var stop = header == null ? await FindStop(group, ct) : null;
        if (header == null && stop == null) return null;
        JsonElement result;
        if (header != null)
        {
            await ReadOrder(access, header.Id, ct);
            result = Parse<JsonElement>((await Events(header.Id, ct)).Single(e => e.Kind == "PO_CREATED").Body);
        }
        else result = await ReadStoppedGroup(access, group, stop!, ct);
        Require((header?.ManifestHash ?? stop!.Hash) == hash, "PO_HISTORY_UNPROVEN", 503);
        foreach (var final in access.FinalChecks) await final(ct);
        if (access.Until <= clock.GetUtcNow() || await authority.CurrentSubjectAsync(ct) != access.Actor.UserId) throw Missing();
        return result;
    }

    internal Task<RfqReply> Write(string action, Guid? target, string path, Guid key, byte[] raw, CancellationToken ct) =>
        Run(true, async (a, t) =>
        {
            Require(key != Guid.Empty && raw.Length is > 0 and <= 2097152, "PO_INVALID_INPUT", 400);
            if (!a.Can("command.read")) throw Missing();
            var input = CommandInput(action == "preparation.edit" ? "PATCH" : "POST", path, raw);
            await Lock("command", key, t);
            if (await FindKey(key, t) is { } saved)
            {
                var reply = await Replay(a, saved, saved.Key == key ? input : null, t);
                if (saved.Key == key) return reply;
                Require(saved.OriginalHash == Hash(input), "PO_COMMAND_CONTENT_CONFLICT", 409);
                throw Error("PO_COMMAND_FENCED", 410);
            }
            var preparation = action is "preparation.create" or "preparation.edit" or "preparation.validate";
            if (!a.Can(preparation ? "create.prepare" : action == "work" ? "work.read" : action) ||
                !a.CanWrite("Commercial") || !a.CanWrite("Source")) throw Missing();
            await RequireWriteCatalog(db, t);
            ValidateCommand(raw);
            if (action == "creation.revoke") return await RevokeGroup(a, target ?? throw Missing(), key, input, Parse<RevokeGroupInput>(raw), t);
            if (preparation) return await EditPreparation(a, action, target, key, input, raw, t);
            Effect effect;
            Guid? preparationId = null;
            if (action == "create.execute")
            {
                if (path == Api + $"preparations/{target:D}/create-order")
                {
                    preparationId = target ?? throw Missing();
                    await Lock("preparation", preparationId.Value, t);
                    var prepared = await ReadPreparation(a, preparationId.Value, t);
                    var execute = Parse<PreparationExecution>(raw);
                    Require(prepared.State is "VALIDATED" or "CREATED" && prepared.Bundle != null && prepared.CreationKey.HasValue &&
                        prepared.SnapshotHash == execute.ExpectedValidatedSnapshotHash, "PO_PREPARATION_NOT_VALIDATED", 409);
                    if (prepared.State == "VALIDATED") Require(Version(prepared.VersionId) == execute.ExpectedVersion, "PO_REVISION_CONFLICT", 409);
                    effect = await ExecuteAuthorized(a, key, prepared.CreationKey!.Value, new(prepared.Site, Parse<RfqRef>(prepared.Bundle!),
                        execute.ExpectedValidatedSnapshotHash), prepared, t);
                    if (prepared.State == "VALIDATED") await SavePreparation(prepared with
                    {
                        Generation = prepared.Generation + 1,
                        VersionId = Guid.NewGuid(),
                        State = "CREATED",
                        PoId = effect.Header.Id
                    }, t);
                }
                else
                {
                    var source = Parse<PoGroupInput>(raw);
                    Require(target == Id(source.CanonicalGroupKey), "PO_INVALID_INPUT", 400);
                    await Lock("creation", target!.Value, t);
                    if (await FindStop(target.Value, t) is { } stop)
                    {
                        var result = await ReadStoppedGroup(a, target.Value, stop, t);
                        Require(stop.Hash == source.ManifestHash, "PO_CREATION_CONTENT_CONFLICT", 409);
                        var bytesStopped = Canonical(new
                        {
                            commandId = key,
                            targetId = target,
                            requestHash = Hash(input),
                            outcome = "CANCELLED_NO_EFFECT",
                            effect = "PO_CREATION_FENCED",
                            resource = new
                            {
                                kind = "GROUP",
                                id = target,
                                version = result.GetProperty("generation"),
                                businessRevision = result.GetProperty("generation")
                            },
                            data = result
                        });
                        var site = await ReadGroup(a, target.Value, t);
                        await Store(a, key, input, site.SiteKey, target, null, 200, bytesStopped, [Parse<RfqRef>(stop.RequestRef)], null, null, t);
                        return new RfqReply(200, bytesStopped);
                    }
                    effect = await ExecuteGroup(a, key, source, t);
                }
            }
            else
            {
                if (action == "approval.submit" && target == null)
                {
                    var subject = Id(Parse<ApprovalInput>(raw).SubjectId);
                    target = await Headers().Where(o => o.Revision == subject).Select(o => (Guid?)o.Id).SingleOrDefaultAsync(t);
                }
                var orderId = target ?? throw Missing();
                await HoldReceiptOrder(orderId, new(db), t);
                var order = await ReadOrder(a, orderId, t);
                if (action == "release")
                    Require(path == Api + $"orders/{order.Id:D}/revisions/{order.Revision:D}/release", "PO_REVISION_CONFLICT", 409);
                effect = action == "work"
                    ? await ApplyWork(a, order, Parse<PoWorkInput>(raw), t)
                    : await ApplyLifecycle(a, order, action, raw, t);
            }
            var bytes = Canonical(new
            {
                commandId = key,
                outcome = effect.Rejection == null ? "SUCCEEDED" : "REJECTED",
                effect = effect.Name,
                replayed = false,
                resource = new { kind = effect.Kind, id = effect.Resource, businessRevision = Seq(effect.Revision),
                    version = effect.Data is PoWorkState w ? w.Version : Version(effect.Resource) },
                poId = effect.Header.Id,
                targetId = target,
                requestHash = Hash(input),
                errorCode = effect.Rejection,
                recordedAt = clock.GetUtcNow(),
                resultUrl = Api + "commands/" + key.ToString("D"),
                data = effect.Data
            });
            await Store(a, key, input, effect.Header.SiteKey, null, effect.Header.Id, effect.Status, bytes, effect.Evidence, null, null, t, effect.TaxUses, preparationId);
            return new RfqReply(effect.Status, bytes);
        }, ct);

    private async Task Store(Access a, Guid key, byte[] input, string? site, Guid? group, Guid? order, int status, byte[] bytes,
        RfqRef[] refs, Guid? original, string? hash, CancellationToken ct, RfqUseFinal[]? taxUses = null, Guid? preparation = null)
    {
        var journal = new MainOwnerOperationJournalV1(db);
        var objects = new[] { order, group, preparation }.OfType<Guid>().ToArray();
        var scopes = Canonical(a.Sites.Where(s => site == null || site == s.SiteKey).OrderBy(s => s.SiteKey, StringComparer.Ordinal)
            .Select(s => new ReadScope(s.Legal, s.SiteKey, s.Mode)));
        var journalOwner = taxUses is { Length: > 0 } ? JournalOwner + "/" + taxUses[0].Ledger.ToString("N") : JournalOwner;
        await journal.Store(journalOwner, Contract, key, a.Actor.UserId, input, new { Response = bytes, MasterUseReceipts = taxUses?.Select(u => u.Receipt).ToArray() ?? [] }, objects,
            new { site, order, group, original, bodyHash = Hash(input) }, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_po_v1.commands VALUES({Tenant},{key},{a.Actor.UserId},{site},{group},{order},{journalOwner},
                {status},{bytes},{a.Until},{original},{hash},{Canonical(refs)},{preparation},{scopes})
            """, ct);
        foreach (var use in taxUses ?? [])
            await use.Participant.FinalizeAsync(use.Intent, use.Subject, use.Receipt, key, order!.Value, ct);
    }

    private sealed record FenceInput(string OriginalMethod, string OriginalPath, string OriginalRequestHash);
    internal Task<RfqReply> Fence(Guid original, Guid key, byte[] raw, CancellationToken ct) => Run(true, async (a, t) =>
    {
        Require(key != Guid.Empty && original != Guid.Empty && original != key, "PO_INVALID_INPUT", 400);
        if (!a.Can("command.read")) throw Missing();
        foreach (var id in new[] { original, key }.Order()) await Lock("command", id, t);
        var request = CommandInput("POST", Api + $"commands/{original:D}/fence-unobserved", raw);
        var first = await FindKey(original, t);
        var second = await FindKey(key, t);
        if (first != null) await Replay(a, first, null, t);
        if (second != null) await Replay(a, second, null, t);
        if (first?.OriginalKey == original && first.Key == key) return await Replay(a, first, request, t);
        if (second != null || first?.OriginalKey != null) throw Error("PO_COMMAND_CONTENT_CONFLICT", 409);
        if (first != null) throw Error("PO_COMMAND_ALREADY_OBSERVED", 409);
        if (!a.Can("command.fence")) throw Missing();
        await RequireWriteCatalog(db, t);
        var fence = Parse<FenceInput>(raw);
        Require(fence.OriginalRequestHash is { Length: 64 }
            && fence.OriginalRequestHash.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f')
            && fence.OriginalPath.StartsWith(Api, StringComparison.Ordinal), "PO_INVALID_INPUT", 400);
        var segments = fence.OriginalPath[Api.Length..].Split('/');
        (string action, Guid? order, Guid? preparation) = (fence.OriginalMethod, segments) switch
        {
            ("POST", ["preparations"]) => ("create.prepare", (Guid?)null, (Guid?)null),
            ("PATCH", ["preparations", var id]) => ("create.prepare", (Guid?)null, Id(id)),
            ("POST", ["preparations", var id, "validate"]) => ("create.prepare", (Guid?)null, Id(id)),
            ("POST", ["approvals"]) => ("approval.submit", (Guid?)null, (Guid?)null),
            ("POST", ["orders", var id, "acknowledgements"]) => ("confirmation.record", Id(id), (Guid?)null),
            _ => throw Error("PO_FENCE_LOCAL_ONLY")
        };
        if (!a.Can(action)) throw Missing();
        var site = order is { } po ? (await ReadOrder(a, po, t)).SiteKey :
            preparation is { } draft ? (await ReadPreparation(a, draft, t)).Site : null;
        return await StoreLocalFence(a,original,key,request,fence,site,order,preparation,t);
    }, ct);

    private async Task<RfqReply> StoreLocalFence(Access a,Guid original,Guid key,byte[] request,FenceInput fence,
        string? site,Guid? order,Guid? preparation,CancellationToken t)
    {
        var body = Canonical(new
        {
            commandId = original,
            fenceCommandId = key,
            outcome = "CANCELLED_NO_EFFECT",
            effect = "LOCAL_COMMAND_FENCED",
            resource = (object?)null,
            targetId = order ?? preparation,
            requestHash = fence.OriginalRequestHash,
            fence.OriginalMethod,
            fence.OriginalPath
        });
        await Store(a, key, request, site, null, order, 200, body, [], original, fence.OriginalRequestHash, t, preparation: preparation);
        return new RfqReply(200, body);
    }
}
