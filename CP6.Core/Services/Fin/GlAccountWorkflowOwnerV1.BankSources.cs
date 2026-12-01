using System.Globalization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.GlAccountWorkflowStoreV1;

namespace CP6.Core.Services.Fin;

public sealed partial class GlAccountWorkflowOwnerV1
{
    // 只取 BP 负责人已登记的法人、据点、角色及三段关系。该方向从不调用 BP 财务引用或交易用例。
    private sealed record BankPartner(Guid Id, string Name, string Revision, bool Active, bool Supplier,
        bool AccountsPayable, bool Schedule, bool Payee);

    private async Task<OperationsAccessV1> BankDirectoryAccess(Guid actor,CancellationToken ct)
    {
        if (operations is null) throw Error("SOURCE_AUTHORITY_UNAVAILABLE",503);
        operations.RequireOriginalFinanceActor();
        var authority = await operations.AuthorityAsync(OperationsOwnerV1.BusinessPartner,
            OperationsOwnerV1.BusinessPartnerProfileQuery,ct);
        if (authority.Actor.UserId != actor) throw Error("REAUTH_REQUIRED",401);
        var access = new OperationsAccessV1(db,operations,authority);
        if (!BusinessPartnerProfileFieldsV1.Core.Take(4).Append("Roles").All(access.CanReadPartnerField))
            throw Error("FIELD_READ_FORBIDDEN",403);
        return access;
    }

    private async Task<OperationsAccessV1> BankPartnerAccess(Frame frame,CancellationToken ct)
    {
        if (frame.BankPartnerAccess != null) return frame.BankPartnerAccess;
        var access=await BankDirectoryAccess(frame.Actor.UserId,ct);
        frame.FinalChecks.Add(final => operations!.ValidateFinalAuthorityAsync(access,frame.Actor.UserId,final));
        if (await BpUseScopeGate.IsCutoverAsync(db,ct))
            await BpUseScopeGate.LockAsync(db,frame.Ledger.LegalEntityKey,false,ct);
        frame.BankPartnerAccess = access;
        return access;
    }

    private IQueryable<BankPartner> BankPartners(Frame frame,OperationsAccessV1 access)
    {
        var roles = access.BusinessPartnerRoles;
        var ids = access.BusinessPartners(includeDeleted:true).Select(p => p.Id);
        return db.Database.SqlQuery<BankPartner>($"""
            SELECT h.bp_id AS "Id", b."BpName" AS "Name",i.revision::text AS "Revision",
              (h.registration='REGISTERED' AND b."Status"=1 AND NOT b."IsDeleted" AND NOT b."IsFrozen") AS "Active",
              b."SupplierFlg" AS "Supplier",b."AccountsPayableFlg" AS "AccountsPayable",
              b."PaymentScheduleFlg" AS "Schedule",b."PaymentFlg" AS "Payee"
            FROM main_bp.heads h JOIN public."T_WebBusinessPartner" b ON b."TenantId"=h.tenant_id AND b."Id"=h.bp_id
            JOIN main_bp.profile_revisions r USING(tenant_id,legal_entity_key,bp_id,revision)
            JOIN cp6_business_partner_identity_v1.heads i ON i.tenant_id=h.tenant_id AND i.partner_id=h.bp_id
            JOIN main_bp.scopes s ON s.tenant_id=h.tenant_id AND s.legal_entity_key=h.legal_entity_key
            WHERE h.tenant_id={db.CurrentTenantId} AND h.legal_entity_key={frame.Ledger.LegalEntityKey}
              AND r.row_version=b."RowVersion" AND s.enabled AND EXISTS (
                SELECT FROM main_bp.bases a JOIN main_bp.base_grants g USING(tenant_id,legal_entity_key,base_cd)
                JOIN public."M_Base" m ON m."TenantId"=a.tenant_id AND rtrim(m."BaseCd"::text) COLLATE "C"=a.base_cd
                WHERE a.tenant_id=h.tenant_id AND a.legal_entity_key=h.legal_entity_key AND a.enabled
                  AND a.base_cd=rtrim(b."BaseCd"::text) COLLATE "C" AND NOT m."IsDeleted" AND g.can_read AND g.role_id=ANY({roles}))
            """).Where(p=>ids.Contains(p.Id));
    }

    private async Task RequireBankObjects(Frame frame,SupplierBankVersionV1 bank,CancellationToken ct)
    {
        var partners = BankPartners(frame,await BankPartnerAccess(frame,ct));
        var ids = new[] {bank.SupplierBpId,bank.BeneficiaryBpId}.Distinct().ToArray();
        if (await partners.CountAsync(p=>ids.Contains(p.Id),ct) != ids.Length)
            throw Error("NOT_FOUND_OR_NOT_VISIBLE",404);
    }

    public Task<object> BankChoices(Guid context,Func<CancellationToken,Task<Guid>> current,CancellationToken ct)
        => With(context,current,async (frame,token) =>
        {
            RequireAction(frame.Actor,"view");
            RequireDisclosure(frame.Actor);
            var rows = await BankPartners(frame,await BankPartnerAccess(frame,token)).Where(p=>p.Active && (p.Supplier || p.Payee))
                .OrderBy(p=>p.Name).ThenBy(p=>p.Id).Select(p=>new {p.Id,p.Name,p.Supplier,p.Payee}).ToArrayAsync(token);
            return new { partners=rows, currencies=frame.Book.Currencies };
        },ct);

    private async Task<string[]> BankChain(Frame frame,SupplierBankVersionV1 bank,CancellationToken ct)
    {
        var access = await BankPartnerAccess(frame,ct);
        if (!await BpUseScopeGate.PrimaryWriterAsync(db,frame.Ledger.LegalEntityKey,ct)) throw Error("BP_PAYEE_SOURCE_UNPROVEN",422);
        if (!access.CanReadPartnerField("Relations")) throw Error("FIELD_READ_FORBIDDEN",403);
        var partners = BankPartners(frame,access);
        var id = bank.SupplierBpId;
        var stamps = new List<string>();
        foreach (var slot in new[] {"SUPPLIER_AP","AP_SCHEDULE","SCHEDULE_PAYEE","PAYEE"})
        {
            var p = await partners.SingleOrDefaultAsync(row=>row.Id == id,ct);
            if (p == null || !p.Active || !(slot switch { "SUPPLIER_AP"=>p.Supplier, "AP_SCHEDULE"=>p.AccountsPayable,
                    "SCHEDULE_PAYEE"=>p.Schedule, _=>p.Payee && id == bank.BeneficiaryBpId }))
                throw Error("BP_PAYEE_CHAIN_MISMATCH",422);
            stamps.Add(p.Id.ToString("D") + "/" + p.Revision);
            if (slot == "PAYEE") break;
            id = await db.Database.SqlQuery<Guid?>($"""
                SELECT target_id AS "Value" FROM main_bp.relations WHERE tenant_id={db.CurrentTenantId}
                  AND legal_entity_key={frame.Ledger.LegalEntityKey} AND bp_id={id} AND slot={slot}
                """).SingleOrDefaultAsync(ct) ?? throw Error("BP_PAYEE_CHAIN_MISMATCH",422);
        }
        return stamps.ToArray();
    }

    private async Task RequireBankFile(Frame frame,BankFileEvidenceV1 file,bool inspect,CancellationToken ct)
    {
        if (file.FileId == Guid.Empty || file.Revision < 1 || file.Digest?.Length != 64)
            throw Error("BANK_FILE_UNPROVEN",422);
        if (inspect)
        {
            var fileAccess = await SourceAccess(frame,OperationsOwnerV1.FileContent,ct);
            fileAccess.RequireFileFields(false);
            await fileAccess.RequireFileContent(file.FileId,ct);
        }
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT cp6_fin_gl_v1.lock_bank_file({db.CurrentTenantId},{file.FileId}) AS "Value"
            """).SingleAsync(ct)) throw Error("BANK_FILE_UNPROVEN",422);
        // 后续资格仅观察已核验的字节身份和 FILE 当前状态，不请求文件正文或文件名。
        var current = await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_file_content_v1.contents c JOIN cp6_file_content_v1.heads h USING(tenant_id,file_id)
              JOIN cp6_file_content_v1.events e USING(tenant_id,file_id,revision)
              CROSS JOIN LATERAL (SELECT convert_from(e.body_bytes,'UTF8')::jsonb AS source) origin
              WHERE c.tenant_id={db.CurrentTenantId} AND c.file_id={file.FileId} AND c.digest={file.Digest}
                AND h.revision={file.Revision} AND encode(sha256(e.body_bytes),'hex')=e.body_digest
                AND origin.source->>'tenantId'=c.tenant_id::text AND origin.source->>'id'=c.file_id::text
                AND origin.source->>'version'=h.revision::text AND origin.source->>'held'='false'
                AND origin.source->'inspection'->>'status'='CLEAN'
                AND NOT EXISTS (SELECT FROM cp6_file_content_v1.dispositions p
                  WHERE (p.tenant_id,p.file_id)=(c.tenant_id,c.file_id))) AS "Value"
            """).SingleAsync(ct);
        if (!current) throw Error("BANK_FILE_UNPROVEN",422);
    }
}
