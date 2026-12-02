using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.GlAccountWorkflowStoreV1;

namespace CP6.Core.Services.Fin;

public sealed partial class GlAccountWorkflowOwnerV1
{
    private sealed record InvoiceBatch(FinMasterUseSubjectV1 Subject, FinancialSourceRefV1 Intent, FinancialSourceRefV1 Receipt);
    private sealed record InvoiceUses(FinMasterUseParticipantV1 Participant, List<InvoiceBatch> Batches,
        List<(Guid VersionId, TaxCodeContentV1 Content)> Taxes);

    private async Task<InvoiceUses?> PrepareInvoiceUses(Guid context, Frame frame, string side, TaxInvoiceCommandV1 command,
        object consumer, Func<CancellationToken,Task<Guid>> current, CancellationToken ct)
    {
        if (frame.UseRegistration is null) return null;
        if (!frame.UseRegistration.Enabled) throw Error("CONSUMER_REGISTRATION_UNPROVEN",422);
        await RequireDeclared(frame.Actor,$"fin-{side}-invoice","add",ct);
        if (command.BusinessEffectKey is not Guid effect || effect == Guid.Empty) throw Error("BUSINESS_EFFECT_REQUIRED",422);
        var purpose = side == "ap" ? "AP_INPUT" : "AR_OUTPUT";
        if (consumer is not IFinMasterUseConsumerV1 registered) throw Error("OWNER_PARTICIPANT_UNPROVEN",503);
        var participant = await JoinConsumerAsync(registered,purpose,context,current,
            async (operation,token) => { await VisibleInvoice(frame,side,operation,token); },ct);
        var uses = new InvoiceUses(participant,[],[]);
        var lineNumber = 0;
        var versions = new Dictionary<(Guid Root,Guid Version),FinancialSourceRefV1>();
        foreach (var group in command.Lines.Chunk(64))
        {
            var first = lineNumber + 1;
            var items = new List<FinMasterUseItemV1>(group.Length);
            foreach (var line in group)
            {
                if (line is null || line.ExpectedVersionId == Guid.Empty || line.RootId == Guid.Empty)
                    throw Error("USE_INTENT_INVALID",422);
                var identity = (line.RootId,line.ExpectedVersionId);
                if (!versions.TryGetValue(identity,out var versionRef))
                {
                    var version = await store.Version(frame.Id,line.RootId,line.ExpectedVersionId,ct);
                    versionRef = new("FIN-MASTER",line.RootId,version.Id.ToString("D"),version.Digest,"FIN_MASTER_VERSION");
                    versions.Add(identity,versionRef);
                }
                items.Add(new($"line-{++lineNumber}",line.RootId,versionRef,purpose,side == "ap" ? "INPUT" : "OUTPUT",
                    line.JurisdictionKey,line.TaxCategoryKey));
            }
            var subject = new FinMasterUseSubjectV1(participant.Scope,$"{command.OperationRef:N}/{first}",
                $"{effect:N}/{first}",command.InvoiceDate,command.Currency,purpose,items.ToArray());
            var intent = await participant.StageIntentAsync(subject,ct);
            var receipt = await participant.EnlistAsync(intent,subject,ct);
            uses.Batches.Add(new(subject,intent,receipt.ReceiptRef));
            uses.Taxes.AddRange(receipt.Items.Select(item =>
                (Guid.Parse(item.VersionRef.Version),(TaxCodeContentV1)item.Version)));
        }
        return uses;
    }

    private async Task<FrozenTaxInvoiceV1> VisibleInvoice(Frame frame, string side, Guid operation, CancellationToken ct,
        bool keepLegacyRead=false)
    {
        RequireInvoiceRead(frame,side);
        var original = await journal.Read(InvoiceJournal(frame,side),operation,ct)
            ?? throw Error("NOT_FOUND_OR_NOT_VISIBLE",404);
        var invoice = ReadInvoiceOriginal(frame,original);
        if (keepLegacyRead && invoice.MasterUseReceipts is null) return invoice;
        await RequireDeclared(frame.Actor,Resource,"tax-view",ct);
        await RequireDeclared(frame.Actor,Resource,"tax-history",ct);
        await RequireDeclared(frame.Actor,$"fin-{side}-invoice","tax-history",ct);
        if (!original.Objects.Contains(invoice.InvoiceId) || invoice.InvoiceKind != side ||
            !(side == "ap" ? await db.ApInvoices.AsNoTracking().AnyAsync(row => row.Id == invoice.InvoiceId,ct) :
                await db.ArInvoices.AsNoTracking().AnyAsync(row => row.Id == invoice.InvoiceId,ct)))
            throw Error("NOT_FOUND_OR_NOT_VISIBLE",404);
        return invoice;
    }

    private sealed record InvoiceUseRow(Guid Id, string Receipt, string Result);

    public async Task<object> InvoiceUseHistory(Guid context, string side, Guid operation,
        Func<CancellationToken,Task<Guid>> current, CancellationToken ct)
    {
        try
        {
            return await With(context,current,async (frame,token) =>
            {
                var invoice = await VisibleInvoice(frame,side,operation,token);
                if (invoice.MasterUseReceipts is not { Length: > 0 } references) throw Error("NOT_FOUND_OR_NOT_VISIBLE",404);
                var owner = InvoiceJournal(frame,side);
                var rows = await db.Database.SqlQuery<InvoiceUseRow>($"""
                    SELECT r.id AS "Id", r.body AS "Receipt", f.body AS "Result" FROM cp6_fin_gl_v1.use_results f
                    JOIN cp6_fin_gl_v1.use_receipts r USING(tenant_id,ledger_id,id,uow)
                    JOIN cp6_fin_gl_v1.use_intents i USING(tenant_id,ledger_id,id,uow)
                    WHERE f.tenant_id={db.CurrentTenantId} AND f.ledger_id={frame.Id} AND f.operation_id={operation}
                        AND f.journal_owner={owner} AND f.object_id={invoice.InvoiceId} AND i.actor_id={frame.Actor.UserId}
                    """).ToDictionaryAsync(row => row.Id,token);
                var history = new List<object>();
                foreach (var reference in references)
                {
                    if (!rows.TryGetValue(reference.Id,out var row) || reference.Digest != FinMasterUseParticipantV1.TypedDigest("UseReceiptBody",row.Receipt))
                        throw Error("USE_HISTORY_UNPROVEN",503);
                    using var doc = System.Text.Json.JsonDocument.Parse(row.Receipt);
                    var items = Decode<FinMasterUsedItemV1[]>(doc.RootElement.GetProperty("items").GetRawText());
                    var subject = Decode<FinMasterUseSubjectV1>(doc.RootElement.GetProperty("subject").GetRawText());
                    if (subject.Scope != frame.Ledger.Scope(db.CurrentTenantId)) throw Error("NOT_FOUND_OR_NOT_VISIBLE",404);
                    history.Add(new { receiptId = reference.Id,subject.UseKey,subject.BusinessEffectKey,subject.BusinessDate,
                        items = items.Select(item => new { item.ItemKey,item.RootId,item.VersionRef, item.ControlRevision,
                            item.ReleaseId, tax = (TaxCodeContentV1)item.Version }) });
                }
                return new { kind="HISTORY_ONLY", operationRef=operation, invoice.InvoiceId, batches=history,
                    isNewUsePermit=false, isPaymentAuthorization=false };
            },ct);
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404)
        { throw Error("NOT_FOUND_OR_NOT_VISIBLE",404); }
    }
}
