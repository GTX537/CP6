using System.Security.Cryptography;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Sys;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using static CP6.Core.Services.Fin.GlSourceWireV1;

namespace CP6.Core.Services.Fin;

internal sealed class GlDraftSelectionsV1(IDataProtectionProvider protection, Guid tenant, GlAccountWorkflowOwnerV1? accounts)
{
    private sealed record Binding(FinancialSourceRefV1 Reference, DateOnly? Date, Guid? Journal, Guid? Line, long? Revision);

    internal async Task<GlDraftAccountChoiceV1[]> Choices(GlLedgerV1 ledger, UserPermissionContext actor,
        DateOnly date, CancellationToken ct)
    {
        if (accounts is null) throw Hidden();
        var choices = await accounts.JournalAccountChoices(ledger, actor, date, ct);
        return choices.Select(item => new GlDraftAccountChoiceV1(item.Code, item.Name, Encode(ledger.Id, actor.UserId,
            "SELECT", new Binding(item.Ref, date, null, null, null)))).ToArray();
    }

    internal Task Pin(GlLedgerV1 ledger, GlDraftContentV1 draft, CancellationToken ct) =>
        draft.Lines.Any(line => line.Account?.Kind == "SELECT")
            ? (accounts ?? throw Hidden()).PinJournalAccountSelections(ledger.Id, ct)
            : Task.CompletedTask;

    internal async Task<GlDraftAccountV1[]> Resolve(GlLedgerV1 ledger, UserPermissionContext actor, Guid journalId,
        GlDraftContentV1 draft, GlStoredDraftV1? head, CancellationToken ct)
    {
        var prior = head?.Accounts.ToDictionary(account => account.LineId) ?? new Dictionary<Guid, GlDraftAccountV1>();
        var result = new List<GlDraftAccountV1>();
        foreach (var line in draft.Lines)
        {
            prior.TryGetValue(line.LineId, out var old);
            switch (line.Account)
            {
                case null:
                    if (old is not null) throw Error("GL_ACCOUNT_EDIT_REQUIRED");
                    break;
                case { Kind: "CLEAR" }:
                    break;
                case { Kind: "KEEP", Locator: { } locator }:
                    var keep = Decode(ledger.Id, actor.UserId, "KEEP", locator);
                    if (head is null || old is null || keep.Journal != journalId || keep.Line != line.LineId
                        || keep.Revision != head.Revision.Revision || keep.Reference != old.Reference)
                        throw Error("GL_ACCOUNT_SELECTION_STALE", 412);
                    result.Add(old);
                    break;
                case { Kind: "SELECT", Locator: { } locator }:
                    var selection = Decode(ledger.Id, actor.UserId, "SELECT", locator);
                    if (selection.Date != draft.VoucherDate) throw Error("GL_ACCOUNT_SELECTION_STALE", 412);
                    await (accounts ?? throw Hidden()).RequireJournalAccountSelection(
                        ledger, actor, draft.VoucherDate, selection.Reference, ct);
                    result.Add(new(line.LineId, selection.Reference));
                    break;
                default:
                    throw Error("GL_ACCOUNT_SELECTION_INVALID");
            }
        }
        return [.. result];
    }

    internal async Task<GlDraftRevisionV1> View(GlLedgerV1 ledger, UserPermissionContext actor, GlStoredDraftV1 snapshot,
        CancellationToken ct)
    {
        var existing = snapshot.Accounts.ToDictionary(account => account.LineId);
        var display = new List<GlDraftAccountViewV1>();
        var rows = new List<GlDraftLineV1>();
        var revision = snapshot.Revision;
        foreach (var line in revision.Draft.Lines)
        {
            if (!existing.TryGetValue(line.LineId, out var account))
            {
                rows.Add(line);
                continue;
            }
            try
            {
                var (code, name) = await (accounts ?? throw Hidden()).JournalAccountHistory(ledger.Id, actor, account.Reference, ct);
                display.Add(new(line.LineId, "SELECTED", code, name));
            }
            catch (OrderPriceCorrectionException error) when (error.Status == 404)
            {
                display.Add(new(line.LineId, "REDACTED_SELECTION", null, null));
            }
            var keep = Encode(ledger.Id, actor.UserId, "KEEP", new Binding(account.Reference, null,
                revision.JournalId, line.LineId, revision.Revision));
            rows.Add(line with { Account = new("KEEP", keep) });
        }
        return revision with { Draft = revision.Draft with { Lines = [.. rows] }, Accounts = [.. display] };
    }

    internal async Task RequireOriginalDisclosure(GlLedgerV1 ledger, UserPermissionContext actor,
        GlStoredDraftV1 snapshot, CancellationToken ct)
    {
        foreach (var account in snapshot.Accounts)
            await (accounts ?? throw Hidden()).JournalAccountHistory(ledger.Id, actor, account.Reference, ct);
    }

    private IDataProtector Protector(Guid ledger, Guid actor, string kind) =>
        protection.CreateProtector("CP6.FIN.GL.DRAFT.SELECTION.v1", tenant.ToString("D"), ledger.ToString("D"), actor.ToString("D"), kind);

    private string Encode(Guid ledger, Guid actor, string kind, Binding value) =>
        WebEncoders.Base64UrlEncode(Protector(ledger, actor, kind).Protect(Bytes(value)));

    private Binding Decode(Guid ledger, Guid actor, string kind, string value)
    {
        try { return Read<Binding>(Protector(ledger, actor, kind).Unprotect(WebEncoders.Base64UrlDecode(value))); }
        catch (Exception error) when (error is FormatException or CryptographicException or ArgumentException)
        { throw Error("GL_ACCOUNT_SELECTION_STALE", 412); }
    }
}
