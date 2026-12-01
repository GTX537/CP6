using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.GlAccountWorkflowStoreV1;

namespace CP6.Core.Services.Fin;

public sealed partial class GlAccountWorkflowOwnerV1
{
    private IDataProtector BankProtector(Frame frame, string purpose, Guid id)
        => (bankProtection ?? throw Error("BANK_PROTECTION_UNAVAILABLE",503)).CreateProtector(
            "FIN-MASTER-01.SupplierBank.v1", db.CurrentTenantId.ToString("D"), frame.Id.ToString("D"), purpose, id.ToString("D"));

    public Task<object> BankCommand(Guid context, SupplierBankCommandV1 request, Func<CancellationToken,Task<Guid>> current,
        CancellationToken ct)
    {
        if (masterKind != FinanceMasterRulesV1.Bank || string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Length > 256 ||
            (request.Kind == "verify") != (request.Evidence != null) ||
            (request.Kind == "revoke-verification") != request.VerificationId.HasValue)
            throw Error("BANK_COMMAND_INVALID",400);
        var d = request.Content;
        var content = d == null ? null : new SupplierBankVersionV1(d.Name,d.SupplierBpId,d.BeneficiaryBpId,
            d.Purpose,d.Currency,d.Country,d.IdentifierType,d.From,d.ToExclusive,Guid.Empty,d.VerificationId);
        // 原因随完整原命令加密，通用决定和审计只携动作与原键。
        var command = new GlCommandV1(request.OperationRef,request.Kind,request.ExpectedScopeRevision,request.RootId,
            request.ExpectedHeads,request.Code,content,request.Activate,request.PreviewId,request.DecisionId,
            "供应商银行受控操作",request.TimelineSubject);
        return ExecuteCore(context,command,request,current,ct);
    }

    public Task<object> SealBankCommand(Guid context,SupplierBankCommandV1 command,Func<CancellationToken,Task<Guid>> current,CancellationToken ct)
        => With(context,current,async (frame,token) =>
        {
            RequireAction(frame.Actor,"view");
            RequireDisclosure(frame.Actor);
            if (command.OperationRef == Guid.Empty) throw Error("OPERATION_KEY_REQUIRED",400);
            var action = BankProofAction(command.Kind) ? command.Kind :
                CommandActions.GetValueOrDefault(command.Kind ?? "") ?? throw Error("BANK_COMMAND_INVALID",400);
            RequireAction(frame.Actor,action);
            if (command.Kind is "create" or "revise" or "successor") RequireEdit(frame,command.Kind=="create");
            if (command.Content?.Secret?.Mode=="REPLACE")
            {
                RequireAction(frame.Actor,"secret-write");
                if (FieldAccess(frame.Actor,"BankSecret")!=1) throw Error("BANK_SECRET_WRITE_DENIED",403);
            }
            if (command.RootId is Guid root)
            {
                var subject=await ReadSubject(frame,root,token);
                await RequireBankObjects(frame,(SupplierBankVersionV1)subject.Version.Content,token);
                RequireOpenHead(subject,command.ExpectedHeads);
                if (!(await Allowed(frame,subject,command.Kind=="restore" && command.DecisionId.HasValue,token)).Contains(command.Kind))
                    throw Error("BANK_ACTION_UNAVAILABLE",403);
                if (command.Kind=="verify") await RequireQualification(frame,frame.Actor.UserId,"review",token);
            }
            RequireScopeRevision(frame,command.ExpectedScopeRevision);
            if (command.Content is { } d)
            {
                var bank=new SupplierBankVersionV1(d.Name,d.SupplierBpId,d.BeneficiaryBpId,d.Purpose,d.Currency,d.Country,
                    d.IdentifierType,d.From,d.ToExclusive,Guid.Empty,d.VerificationId);
                await RequireBankObjects(frame,bank,token);
            }
            return new {command.OperationRef,envelope=BankProtector(frame,"browser-command",frame.Actor.UserId).Protect(Encode(command))};
        },ct);

    public async Task<object> SealedBankCommand(Guid context,Guid operationRef,string envelope,Func<CancellationToken,Task<Guid>> current,CancellationToken ct)
    {
        if (operationRef==Guid.Empty || string.IsNullOrWhiteSpace(envelope) || envelope.Length>65536)
            throw Error("BANK_COMMAND_INVALID",400);
        var decoded=await With(context,current,(frame,_) =>
        {
            try { return Task.FromResult<object>(Decode<SupplierBankCommandV1>(
                BankProtector(frame,"browser-command",frame.Actor.UserId).Unprotect(envelope))); }
            catch (CryptographicException) { throw Error("BANK_COMMAND_INVALID",400); }
        },ct);
        var command=(SupplierBankCommandV1)decoded;
        if (command.OperationRef!=operationRef) throw Error("BANK_COMMAND_INVALID",400);
        return await BankCommand(context,command,current,ct);
    }

    private async Task<IFinanceMasterContentV1> DraftContent(Frame frame, GlCommandV1 command, Guid root,
        Subject? subject, CancellationToken ct)
    {
        var content = FinanceMasterRulesV1.Normalize(masterKind,command.Content,frame.Ledger.BusinessDate,frame.Book);
        if (content is not SupplierBankVersionV1 bank) return content;
        var previous = subject?.Version.Content as SupplierBankVersionV1;
        if (previous != null && previous.SupplierBpId != bank.SupplierBpId) throw Error("BANK_SUPPLIER_IMMUTABLE",422);
        await RequireBankObjects(frame,bank,ct);
        var edit = frame.BankCommand?.Content?.Secret;
        if (edit == null) throw Error("BANK_SECRET_EDIT_REQUIRED",422);
        if (edit.Mode == "KEEP" && previous != null && edit is { AccountNumber:null, HolderName:null, Routing:null })
        {
            bank = bank with { SecretId = previous.SecretId };
            if (FieldAccess(frame.Actor,"BankVerification")!=1)
            {
                if (bank.VerificationId.HasValue && previous.VerificationId!=bank.VerificationId)
                    throw Error("FIELD_WRITE_FORBIDDEN",403);
                bank=bank with { VerificationId=previous.VerificationId };
            }
            if (bank.VerificationId.HasValue) await RequireBankBasis(frame,bank,bank.From,bank.ToExclusive,ct);
            return bank;
        }
        if (edit.Mode != "REPLACE") throw Error("BANK_SECRET_EDIT_INVALID",422);
        RequireAction(frame.Actor,"secret-write");
        if (FieldAccess(frame.Actor,"BankSecret") != 1) throw Error("BANK_SECRET_WRITE_DENIED",403);
        if (!SecretText(edit.AccountNumber,128) || !SecretText(edit.HolderName,128) ||
            (edit.Routing != null && !SecretText(edit.Routing,64))) throw Error("BANK_SECRET_EDIT_INVALID",422);
        var id = Guid.NewGuid();
        var bytes = BankProtector(frame,"secret",id).Protect(Encoding.UTF8.GetBytes(Encode(edit)));
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_gl_v1.bank_secrets(tenant_id,ledger_id,id,root_id,sealed_body)
            VALUES({db.CurrentTenantId},{frame.Id},{id},{root},{bytes})
            """,ct);
        return bank with { SecretId = id, VerificationId = null };
    }

    private static bool SecretText(string? value,int max) => !string.IsNullOrWhiteSpace(value) &&
        value.Length <= max && !value.Any(char.IsControl) && !value.Contains('*') && value != "REDACTED";

    private async Task<BankSecretEditV1> Secret(Frame frame, Guid id, CancellationToken ct)
    {
        var bytes = await db.Database.SqlQuery<byte[]>($"""
            SELECT sealed_body AS "Value" FROM cp6_fin_gl_v1.bank_secrets
              WHERE tenant_id={db.CurrentTenantId} AND ledger_id={frame.Id} AND id={id}
            """).SingleOrDefaultAsync(ct) ?? throw Error("BANK_SECRET_UNPROVEN",503);
        try { return Decode<BankSecretEditV1>(Encoding.UTF8.GetString(BankProtector(frame,"secret",id).Unprotect(bytes))); }
        catch (CryptographicException) { throw Error("BANK_SECRET_UNPROVEN",503); }
    }

    private bool CanReviewBank(UserPermissionContext actor) => Can(actor,"reveal") && CanReadField(actor,"BankSecret");
    private void RequireBankReview(UserPermissionContext actor)
    {
        if (masterKind == FinanceMasterRulesV1.Bank && !CanReviewBank(actor))
            throw Error("BANK_REVIEW_DISCLOSURE_REQUIRED",403);
    }

    private async Task RequireBankReceiptAccess(Frame frame, GlReceiptV1 receipt, CancellationToken ct)
    {
        if (masterKind != FinanceMasterRulesV1.Bank || receipt.RootId is not Guid root || receipt.VersionId is not Guid id) return;
        if (receipt.BankVerificationId.HasValue && (!CanReadField(frame.Actor,"BankVerification") || !CanReviewBank(frame.Actor) || !Can(frame.Actor,"verify")))
            throw Error("RECEIPT_WITHHELD",403);
        var version = await store.Version(frame.Id,root,id,ct);
        await RequireBankObjects(frame,(SupplierBankVersionV1)version.Content,ct);
    }

    private async Task<GlReceiptV1> BankProof(Frame frame, GlCommandV1 command, Subject subject, CancellationToken ct)
    {
        RequireBankReview(frame.Actor);
        var body = (SupplierBankVersionV1)subject.Version.Content;
        if (FieldAccess(frame.Actor,"BankVerification")!=1) throw Error("FIELD_WRITE_FORBIDDEN",403);
        var request = frame.BankCommand!;
        if (command.Kind == "revoke-verification")
        {
            var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_gl_v1.bank_revocations(tenant_id,ledger_id,id,actor_id,operation_id)
                SELECT tenant_id,ledger_id,id,{frame.Actor.UserId},{command.OperationRef} FROM cp6_fin_gl_v1.bank_proofs
                WHERE tenant_id={db.CurrentTenantId} AND ledger_id={frame.Id} AND root_id={subject.Root.Id}
                  AND id={request.VerificationId} ON CONFLICT DO NOTHING
                """,ct);
            if (changed != 1) throw Error("BANK_VERIFICATION_NOT_CURRENT",422);
            return Result(frame,command,subject,"VERIFICATION_REVOKED");
        }
        RequireState(subject.Proposal,"DRAFT");
        if (subject.Proposal.Makers.Contains(frame.Actor.UserId)) throw Error("MAKER_CANNOT_VERIFY",403);
        if (!frame.Book.ProfessionalAvailable) throw Error("PROFESSIONAL_QUALIFICATION_REQUIRED",403);
        await RequireQualification(frame,frame.Actor.UserId,"review",ct);
        await BankChain(frame,body,ct);
        await RequireBankFormat(frame,body,ct);
        var evidence = request.Evidence!;
        await RequireBankFile(frame,evidence,true,ct);
        var proof = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_gl_v1.bank_proofs
              (tenant_id,ledger_id,id,root_id,version_id,subject_digest,secret_id,valid_dates,actor_id,file_id,file_revision,file_digest)
            VALUES({db.CurrentTenantId},{frame.Id},{proof},{subject.Root.Id},{subject.Version.Id},{BankSubject(body)},
              {body.SecretId},daterange({body.From},{body.ToExclusive},'[)'),{frame.Actor.UserId},
              {evidence.FileId},{evidence.Revision},{evidence.Digest})
            """,ct);
        return Result(frame,command,subject,"BANK_VERIFIED") with { BankVerificationId=proof };
    }

    private static string BankSubject(SupplierBankVersionV1 bank) => Digest(Encode(new {
        bank.SupplierBpId,bank.BeneficiaryBpId,bank.Purpose,bank.Currency,bank.Country,bank.IdentifierType,bank.SecretId
    }));

    private sealed record FormatRule(int AccountLength, string Alphabet, long Revision);
    private async Task<long> RequireBankFormat(Frame frame,SupplierBankVersionV1 bank,CancellationToken ct)
    {
        var rule = await db.Database.SqlQuery<FormatRule>($"""
            SELECT account_length AS "AccountLength", alphabet AS "Alphabet",revision AS "Revision"
            FROM cp6_fin_gl_v1.bank_formats WHERE tenant_id={db.CurrentTenantId} AND ledger_id={frame.Id}
              AND country={bank.Country} AND identifier_type={bank.IdentifierType} AND enabled
            """).SingleOrDefaultAsync(ct) ?? throw Error("BANK_FORMAT_UNPROVEN",422);
        var secret = await Secret(frame,bank.SecretId,ct);
        var number = secret.AccountNumber!;
        if (number.Length != rule.AccountLength || !number.All(c => rule.Alphabet.Contains(c)) ||
            bank.IdentifierType == "IBAN" && !ValidIban(number,bank.Country) ||
            bank.IdentifierType == "BIC" && !ValidBic(secret.Routing,bank.Country))
            throw Error("BANK_FORMAT_INVALID",422);
        return rule.Revision;
    }

    internal static bool ValidIban(string number,string country)
    {
        if (number.Length is < 5 or > 34 || !number.StartsWith(country,StringComparison.Ordinal) ||
            !char.IsAsciiDigit(number[2]) || !char.IsAsciiDigit(number[3])) return false;
        var remainder = 0;
        foreach (var ch in number[4..] + number[..4])
        {
            if (char.IsAsciiDigit(ch)) remainder = (remainder * 10 + ch - '0') % 97;
            else if (char.IsAsciiLetterUpper(ch)) remainder = (remainder * 100 + ch - 'A' + 10) % 97;
            else return false;
        }
        return remainder == 1;
    }

    private static bool ValidBic(string? bic,string country) => bic is {Length:8 or 11} &&
        bic[..6].All(char.IsAsciiLetterUpper) && bic.Substring(4,2) == country &&
        bic[6..].All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c));

    private async Task<BankSourceWitnessV1> RequireBankBasis(Frame frame, SupplierBankVersionV1 bank, DateOnly from, DateOnly? until, CancellationToken ct)
    {
        if (!frame.Book.Currencies.Contains(bank.Currency)) throw Error("CURRENCY_MISMATCH",422);
        var file = await db.Database.SqlQuery<BankFileEvidenceV1>($"""
            SELECT p.file_id AS "FileId",p.file_revision AS "Revision",p.file_digest AS "Digest"
            FROM cp6_fin_gl_v1.bank_proofs p WHERE p.tenant_id={db.CurrentTenantId} AND p.ledger_id={frame.Id}
              AND p.id={bank.VerificationId} AND p.secret_id={bank.SecretId} AND p.subject_digest={BankSubject(bank)}
              AND p.valid_dates @> daterange({from},{until},'[)') AND NOT EXISTS (SELECT FROM cp6_fin_gl_v1.bank_revocations r
                WHERE (r.tenant_id,r.ledger_id,r.id)=(p.tenant_id,p.ledger_id,p.id))
            """).SingleOrDefaultAsync(ct) ?? throw Error("BANK_VERIFICATION_UNPROVEN",422);
        await RequireBankFile(frame,file,false,ct);
        var chain = await BankChain(frame,bank,ct);
        var format = await RequireBankFormat(frame,bank,ct);
        var controls=await db.Database.SqlQuery<BankDependencyControlsV1>($"""
            SELECT s.revision::text AS "BpScopeRevision", (1+(SELECT count(*) FROM cp6_fin_gl_v1.bank_revocations r
              JOIN cp6_fin_gl_v1.bank_proofs p USING(tenant_id,ledger_id,id)
              WHERE p.tenant_id=s.tenant_id AND p.ledger_id={frame.Id} AND p.root_id=original.root_id))::text
              AS "VerificationRevocationRevision"
            FROM main_bp.scopes s JOIN cp6_fin_gl_v1.bank_proofs original ON original.tenant_id=s.tenant_id
            WHERE s.tenant_id={db.CurrentTenantId} AND s.legal_entity_key={frame.Ledger.LegalEntityKey}
              AND original.ledger_id={frame.Id} AND original.id={bank.VerificationId}
            """).SingleAsync(ct);
        return new(chain,format,bank.VerificationId,file.Revision,controls);
    }
}
