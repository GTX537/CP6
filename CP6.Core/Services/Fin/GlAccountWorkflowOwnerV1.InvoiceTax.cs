using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Fin;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.GlAccountWorkflowStoreV1;

namespace CP6.Core.Services.Fin;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record InvoiceTaxLineV1(Guid RootId, Guid ExpectedVersionId, string JurisdictionKey, string TaxCategoryKey,
    [property:JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal Amount, Guid AccountId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TaxInvoiceCommandV1(Guid OperationRef, long ExpectedScopeRevision, string PartnerCode,
    string? SupplierInvoiceNo, DateOnly InvoiceDate, DateOnly DueDate, string Currency,
    [property:JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal FxRate, InvoiceTaxLineV1[] Lines)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? BusinessEffectKey { get; init; }
}

public sealed record InvoiceTaxFreezeV1(int Line, Guid RootId, Guid VersionId, Guid PolicyId, string Rate, bool Recoverable,
    string CalculationPolicy, string TaxableAmount, string ActualTax);
public sealed record FrozenTaxInvoiceV1(Guid OperationRef, Guid InvoiceId, string InvoiceNo, string InvoiceKind,
    DateOnly InvoiceDate, string Currency, string GrossAmount, InvoiceTaxFreezeV1[] Lines)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FinancialSourceRefV1[]? MasterUseReceipts { get; init; }
}

public sealed partial class GlAccountWorkflowOwnerV1
{
    private static readonly FieldRegistry.Field[] InvoiceInputFields = [
        new("PartnerCode","往来单位"), new("InvoiceDate","发票日期"), new("DueDate","到期日"),
        new("Currency","币种"), new("FxRate","汇率"), new("Amount","行净额"), new("AccountId","行科目"),
        new("TaxCodeId","税码版本") ];
    private static readonly FieldRegistry.Field[] InvoiceResultFields = [
        new("GrossAmount","价税合计"), new("TaxAmount","原税额"), new("InvoiceNo","系统票号") ];

    public static void RegisterMasterFields()
    {
        FieldRegistry.Register(Resource, RegisteredFields);
        foreach (var kind in new[] { "ap", "ar" })
            FieldRegistry.Register($"fin-{kind}-invoice", InvoiceInputFields.Concat(InvoiceResultFields)
                .Concat(kind == "ap" ? [new FieldRegistry.Field("SupplierInvoiceNo","供应商票号")] : []).ToArray());
    }

    private static void RequireInvoiceFields(Frame frame,string kind,bool writing)
    {
        if (!frame.Actor.FieldPerms.TryGetValue($"fin-{kind}-invoice",out var rules)) return;
        foreach (var field in FieldRegistry.Fields($"fin-{kind}-invoice"))
        {
            if (!rules.TryGetValue(field.Name,out var access)) continue;
            var input = !InvoiceResultFields.Contains(field);
            if (access is not (1 or 2) || writing && input && access != 1)
                throw Error("INVOICE_FIELDS_WITHHELD",403);
        }
    }

    private const string InvoiceContract = "FIN-MASTER-01.INVOICE-TAX.v1";

    public Task<object> InvoiceOriginal(Guid context, string invoiceKind, Guid operation, Func<CancellationToken,Task<Guid>> current,
        CancellationToken ct) => With(context,current,async (frame,token) =>
    {
        if (frame.UseRegistration != null)
        {
            try { return await VisibleInvoice(frame,invoiceKind,operation,token,keepLegacyRead:true); }
            catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404)
            { throw Error("NOT_FOUND_OR_NOT_VISIBLE",404); }
        }
        RequireInvoiceRead(frame,invoiceKind);
        var entry = await journal.Read(InvoiceJournal(frame,invoiceKind),operation,token);
        if (entry == null) return new { kind="NOT_OBSERVED", operationRef=operation, mayRetryOriginal=true, provesPermanentNoEffect=false };
        return ReadInvoiceOriginal(frame,entry);
    },ct,consumerRegistration:(ledger,token) => Registration(ledger,
        invoiceKind == "ap" ? typeof(ApInvoiceService) : typeof(ArInvoiceService),invoiceKind == "ap" ? "AP_INPUT" : "AR_OUTPUT",token));

    private static string InvoiceJournal(Frame frame,string invoiceKind) => $"Main.Fin.InvoiceTax.v1/{invoiceKind}/{frame.Id:N}";

    private void RequireInvoiceRead(Frame frame, string invoiceKind)
    {
        RequireOriginalRead(frame.Actor,"RECEIPT_WITHHELD");
        RequireInvoiceFields(frame,invoiceKind,false);
        if (!frame.Actor.ActionKeys.Contains($"fin-{invoiceKind}-invoice:tax-history")) throw Error("RECEIPT_WITHHELD",403);
    }

    private static FrozenTaxInvoiceV1 ReadInvoiceOriginal(Frame frame,MainOwnerOperationJournalV1.Original original)
    {
        if (original.Actor != frame.Actor.UserId || original.Contract != InvoiceContract || original.State != "COMMITTED")
            throw Error("RECEIPT_WITHHELD",403);
        return JsonSerializer.Deserialize<FrozenTaxInvoiceV1>(original.Result) ?? throw Error("INVOICE_TAX_UNPROVEN",503);
    }

    public Task<object> CreateTaxInvoice(Guid context, string invoiceKind, TaxInvoiceCommandV1 request, IApInvoiceService ap,
        IArInvoiceService ar, Func<CancellationToken,Task<Guid>> current, CancellationToken ct)
        => CreateTaxInvoice(context, invoiceKind, _ => request, ap, ar, current, ct);

    public Task<object> CreateTaxInvoice(Guid context, string invoiceKind, Func<bool, TaxInvoiceCommandV1> bindRequest,
        IApInvoiceService ap, IArInvoiceService ar, Func<CancellationToken,Task<Guid>> current, CancellationToken ct)
    {
        TaxInvoiceCommandV1 request = null!;
        return With(context,current,async (frame,token) =>
        {
            if (request.OperationRef == Guid.Empty || invoiceKind is not ("ap" or "ar")) throw Error("INVALID_INPUT",422);
            var owner = InvoiceJournal(frame,invoiceKind);
            var input = MainOwnerOperationJournalV1.Encode(request);
            if (frame.UseRegistration != null)
            {
                var key = $"{db.CurrentTenantId:N}/{owner}/{request.OperationRef:N}";
                if (!await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_xact_lock(hashtextextended({key},0)) AS \"Value\"").SingleAsync(token))
                    throw Error("TECHNICAL_RETRY",503);
            }
            if (await journal.Read(owner,request.OperationRef,token) is { } original)
            {
                RequireInvoiceRead(frame,invoiceKind);
                var saved=ReadInvoiceOriginal(frame,original);
                if (saved.MasterUseReceipts != null) saved = await VisibleInvoice(frame,invoiceKind,request.OperationRef,token);
                if (!MainOwnerOperationJournalV1.Matches(original,input)) throw Error("OPERATION_INPUT_CONFLICT");
                return saved;
            }
            RequireAction(frame.Actor,"view");
            RequireDisclosure(frame.Actor);
            if (!frame.Actor.ActionKeys.Contains($"fin-{invoiceKind}-invoice:add")) throw Error("INVOICE_FORBIDDEN",403);
            RequireInvoiceFields(frame,invoiceKind,true);
            RequireScopeRevision(frame,request.ExpectedScopeRevision);
            if (request.Lines is not {Length: >0 and <=500} || request.InvoiceDate == default || request.InvoiceDate == DateOnly.MaxValue ||
                request.DueDate < request.InvoiceDate || request.FxRate <= 0 || request.FxRate >= 1000000000000m ||
                decimal.Round(request.FxRate,6) != request.FxRate || string.IsNullOrWhiteSpace(request.PartnerCode) ||
                request.PartnerCode.Length>20 || request.SupplierInvoiceNo?.Length>50 || invoiceKind=="ar" && request.SupplierInvoiceNo!=null)
                throw Error("INVALID_INPUT",422);
            var payable=invoiceKind=="ap";
            var uses = await PrepareInvoiceUses(context,frame,invoiceKind,request,payable ? (object)ap : ar,current,token);
            var graph=uses is null ? await Graph(frame,token) : null;
            var taxes=new Dictionary<Guid,TaxCode>();
            var versions=new List<(Guid VersionId, TaxCodeContentV1 Content)>();
            foreach (var line in request.Lines)
            {
                if (line is null || line.AccountId == Guid.Empty || line.Amount <= 0 || line.Amount >= 10000000000000000m ||
                    decimal.Round(line.Amount,2)!=line.Amount) throw Error("INVOICE_LINE_INVALID",422);
                var tax=uses is null ? await ObserveTax(frame,graph!,line.RootId,request.InvoiceDate,payable?"AP_INPUT":"AR_OUTPUT",
                    line.JurisdictionKey,line.TaxCategoryKey,request.Currency,token) : uses.Taxes[versions.Count];
                if (tax.VersionId != line.ExpectedVersionId) throw Error("STALE",412);
                var rate=decimal.Parse(tax.Content.Rate,CultureInfo.InvariantCulture);
                taxes[line.RootId]=new TaxCode {Id=line.RootId,Rate=rate,Recoverable=tax.Content.Recoverable};
                versions.Add(tax);
            }
            var id=Guid.NewGuid();
            var day=request.InvoiceDate.ToDateTime(TimeOnly.MinValue);
            var due=request.DueDate.ToDateTime(TimeOnly.MinValue);
            string number;
            FinResult created;
            decimal actualGross;
            decimal[] actualTaxes;
            if (payable && ap is ApInvoiceService apOwner)
            {
                var invoice=new ApInvoice {Id=id,SupplierId=request.PartnerCode,SupplierInvoiceNo=request.SupplierInvoiceNo,
                    InvoiceDate=day,DueDate=due,CurrencyCd=request.Currency,FxRate=request.FxRate,
                    Lines=request.Lines.Select(line=>new ApInvoiceLine { Amount=line.Amount,TaxCodeId=line.RootId,ExpenseAccountId=line.AccountId }).ToList()};
                created=await apOwner.CreateWithFrozenTaxAsync(db,invoice,frame.Actor.UserName!,taxes);
                (number,actualGross)=(invoice.No,invoice.GrossAmount);
                actualTaxes=invoice.Lines.Select((line,i) => versions[i].Content.Recoverable
                    ? line.TaxAmount : line.Amount-request.Lines[i].Amount).ToArray();
            }
            else if (!payable && ar is ArInvoiceService arOwner)
            {
                var invoice=new ArInvoice {Id=id,CustomerId=request.PartnerCode,InvoiceDate=day,DueDate=due,
                    CurrencyCd=request.Currency,FxRate=request.FxRate,Lines=request.Lines.Select(line=>new ArInvoiceLine {
                        Amount=line.Amount,TaxCodeId=line.RootId,RevenueAccountId=line.AccountId }).ToList()};
                created=await arOwner.CreateWithFrozenTaxAsync(db,invoice,frame.Actor.UserName!,taxes);
                (number,actualGross)=(invoice.No,invoice.GrossAmount);
                actualTaxes=invoice.Lines.Select(line=>line.TaxAmount).ToArray();
            }
            else throw Error("OWNER_PARTICIPANT_UNPROVEN",503);
            if (!created.Ok) throw Error(created.Code!,422);
            // 原税额取发票 Owner 已保存的行。应付不可抵扣时原税额计入成本行。
            var frozen=request.Lines.Select((line,i) => new InvoiceTaxFreezeV1(i+1,line.RootId,versions[i].VersionId,
                versions[i].Content.PolicyId,versions[i].Content.Rate,versions[i].Content.Recoverable,
                InvoiceTaxCalculationV1.Reference,Money(line.Amount),Money(actualTaxes[i]))).ToArray();
            foreach (var line in frozen)
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_fin_gl_v1.invoice_tax_freezes(tenant_id,ledger_id,invoice_kind,invoice_id,line_no,root_id,version_id,
                        policy_id,rate,recoverable,business_date,currency,calculation_policy,taxable_amount,actual_tax)
                    VALUES({db.CurrentTenantId},{frame.Id},{invoiceKind.ToUpperInvariant()},{id},{line.Line},{line.RootId},{line.VersionId},
                        {line.PolicyId},{taxes[line.RootId].Rate},{line.Recoverable},{request.InvoiceDate},{request.Currency},
                        {line.CalculationPolicy},{request.Lines[line.Line-1].Amount},{actualTaxes[line.Line-1]})
                    """,token);
            var result=new FrozenTaxInvoiceV1(request.OperationRef,id,number,invoiceKind,request.InvoiceDate,request.Currency,Money(actualGross),frozen)
                { MasterUseReceipts = uses?.Batches.Select(batch => batch.Receipt).ToArray() };
            var audit=new AuditEvidenceV1("FIN_INVOICE_TAX_UTC","REQUIRED_AUDIT","USER",frame.Actor.UserId,frame.Actor.UserId,
                PermissionVersion:AuditEvidenceV1.PermissionDecisionVersion(db.CurrentTenantId,frame.Actor),OperationId:request.OperationRef,
                Outcome:"COMMITTED",RecordedAtUtc:DateTimeOffset.UtcNow,Action:"create",OriginalOperationDigest:MainOwnerOperationJournalV1.Digest(input));
            await journal.Store(owner,InvoiceContract,request.OperationRef,frame.Actor.UserId,input,result,[id],audit,token);
            if (uses != null)
                foreach (var batch in uses.Batches)
                    await uses.Participant.FinalizeAsync(batch.Intent,batch.Subject,batch.Receipt,request.OperationRef,id,token);
            return result;
        },ct,exclusive:true,consumerRegistration:async (ledger,token) =>
        {
            var registration = await Registration(ledger, invoiceKind == "ap" ? ap.GetType() : ar.GetType(),
                invoiceKind == "ap" ? "AP_INPUT" : "AR_OUTPUT", token);
            // 用同一事务中当前票种的登记决定正文合同。坏请求在进入 FM_SCOPE 门前结束。
            request = bindRequest(registration is not null);
            return registration;
        });
    }
    private static string Money(decimal amount) => amount.ToString("F2",CultureInfo.InvariantCulture);

}
