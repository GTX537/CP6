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
    private sealed record BankRow(Guid Id,string Code,string Name,string ControlState,string ProposalState,string MaskedAccount);
    private async Task<BankRow[]> BankRows(Frame frame,CancellationToken ct)
    {
        RequireAction(frame.Actor,"view");
        RequireDisclosure(frame.Actor);
        var partners = BankPartners(frame,await BankPartnerAccess(frame,ct));
        var visible = (await partners.Select(p=>p.Id).ToArrayAsync(ct)).ToHashSet();
        var rows = new List<BankRow>();
        foreach (var root in await store.RootList(frame.Id,ct))
        {
            if (Digest(root.Payload) != root.Digest) throw Error("BANK_VERSION_UNPROVEN",503);
            var bank = Decode<SupplierBankVersionV1>(root.Payload);
            if (visible.Contains(bank.SupplierBpId) && visible.Contains(bank.BeneficiaryBpId))
                rows.Add(new(root.Id,root.Code,bank.Name,root.ControlState,root.ProposalState,"****"));
        }
        return rows.OrderBy(r=>r.Code,StringComparer.Ordinal).ThenBy(r=>r.Id).ToArray();
    }

    public Task<object> BankList(Guid context,Func<CancellationToken,Task<Guid>> current,CancellationToken ct)
        => With(context,current,async (frame,token) =>
        {
            var rows = await BankRows(frame,token);
            return new { rows, frame.Book.ScopeRevision,frame.Ledger.BusinessDate,canReadDetails=true,
                canReadHistory=Can(frame.Actor,"history"),canCreate=Can(frame.Actor,"add") && CanEditContent(frame.Actor,true)
                    && Can(frame.Actor,"secret-write") && FieldAccess(frame.Actor,"BankSecret")==1,
                canReplace=Can(frame.Actor,"secret-write") && FieldAccess(frame.Actor,"BankSecret")==1,
                canReveal=CanReviewBank(frame.Actor),canExport=Can(frame.Actor,"export") };
        },ct);

    private static BusinessPartnerFinanceSourceRefV1 PaymentReference(Guid root, Guid version)
        => new("FIN-MASTER",root.ToString("D"),version.ToString("D"),
            Digest(Encode(new { root,version,purpose="BP_PAYMENT_BANK_REFERENCE" })),"BP_PAYMENT_BANK_REFERENCE");

    internal async Task<BusinessPartnerFinanceReferenceViewV1> BankMapping(OperationsAccessV1 consumer, Guid bp,
        ManufacturingFinanceScopeV1.LedgerRow ledger, string revision, BusinessPartnerFinanceSourceRefV1 reference,CancellationToken ct)
    {
        var actor = await PostgreSqlPermissionReader.ReadAsync(db,consumer.ActorId,ct);
        if (!Can(actor,"view") || !CanReadContent(actor)) return new("NOT_AUTHORIZED");
        await GlAccountScopeGateV1.Enter(db,ledger.Id,false,ct);
        var frame = new Frame(actor,ledger,await store.Book(ledger.Id,ct) ?? throw Error("LEDGER_CONTEXT_UNPROVEN",404));
        var root = Guid.Parse(reference.Id);
        var id = Guid.Parse(reference.Version);
        if (reference != PaymentReference(root,id)) return new("UNPROVEN");
        try
        {
            await store.Root(ledger.Id,root,ct);
            if (!await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_fin_gl_v1.timelines WHERE tenant_id={db.CurrentTenantId}
                  AND ledger_id={ledger.Id} AND root_id={root} AND version_id={id}) AS "Value"
                """).SingleAsync(ct)) return new("UNPROVEN");
            var original = await store.Version(ledger.Id,root,id,ct);
            if (original.Content is not SupplierBankVersionV1 bank || bank.SupplierBpId != bp) return new("UNPROVEN");
            await RequireBankObjects(frame,bank,ct);
            var live = (await Graph(frame,ct)).Current(root,ledger.BusinessDate);
            string? reason = live?.Segment.VersionId != id ? "REFERENCE_VERSION_CHANGED" : null;
            if (reason == null)
            {
                try { await CurrentBank(frame,new(root,id,bp,bank.BeneficiaryBpId,bank.Purpose,bank.Currency),ct); }
                catch (OrderPriceCorrectionException e) when (e.Status == 422) { reason="SOURCE_NOT_CURRENT"; }
            }
            foreach (var check in frame.FinalChecks) await check(ct);
            return new("FOUND",reference,reason==null,reason,ledger.Scope(db.CurrentTenantId),revision,"****",Currency:bank.Currency);
        }
        catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404) { return new("NOT_AUTHORIZED"); }
        catch (OrderPriceCorrectionException e) when (e.Status == 503) { return new("UNPROVEN"); }
    }

    private static object DisplayVersion(Frame frame,GlVersionV1 version) => new { version.Id,version.Number,
        content=((SupplierBankVersionV1)version.Content).Display(CanReadField(frame.Actor,"BankVerification")) };

    private async Task<object?> BankDecision(Frame frame,Guid root,GlProposalV1 proposal,CancellationToken ct)
    {
        if (proposal.DecisionId is not Guid id) return null;
        var decision = await store.Decision(frame.Id,root,id,ct);
        return new {decision.Id,decision.Kind,decision.Reviewer,decision.VersionId,decision.AppliedAt,decision.Reason};
    }

    public Task<object> BankDetail(Guid context,Guid root,Guid? proposalId,long? revision,
        Func<CancellationToken,Task<Guid>> current,CancellationToken ct) => With(context,current,async (frame,token) =>
    {
        RequireAction(frame.Actor,"view");
        RequireDisclosure(frame.Actor);
        // 旧本方账户保持 AP 原来的租户可见性，不能冒充该账套的受益银行。
        if (!await store.Roots(frame.Id).AnyAsync(row=>row.Id==root,token) &&
            await db.BankAccounts.AsNoTracking().AnyAsync(row=>row.Id==root,token))
            throw Error("NOT_THIS_KIND",422);
        var account = await store.Root(frame.Id,root,token);
        if (proposalId.HasValue)
        {
            RequireOriginalRead(frame.Actor,"WITHHELD");
            var old = await store.History(frame.Id,root,proposalId.Value,revision ?? 0,token);
            var version = await store.Version(frame.Id,root,old.VersionId,token);
            await RequireBankObjects(frame,(SupplierBankVersionV1)version.Content,token);
            return new {kind="HISTORY_ONLY",rootId=root,account.Code,proposal=old,version=DisplayVersion(frame,version),
                decision=await BankDecision(frame,root,old,token),
                allowedActions=Array.Empty<string>(),isExecutionPermit=false};
        }
        var subject = await ReadSubject(frame,root,token);
        var body = (SupplierBankVersionV1)subject.Version.Content;
        await RequireBankObjects(frame,body,token);
        var timeline = await store.Timeline(frame.Id,account,token);
        var graph = await Graph(frame,token);
        if (timeline != null)
            foreach (var versionId in timeline.Segments.Select(p=>p.VersionId).Distinct())
                await RequireBankObjects(frame,(SupplierBankVersionV1)(await store.Version(frame.Id,root,versionId,token)).Content,token);
        var effective = graph.Current(root,frame.Ledger.BusinessDate);
        var restore = account.ControlState == "SUSPENDED" && timeline != null
            ? await store.CurrentRestoreDecision(frame.Id,root,account.ControlRevision,timeline.Revision,token) : null;
        var proofs = !CanReadField(frame.Actor,"BankVerification") || !(CanReviewBank(frame.Actor) || CanEditContent(frame.Actor,false) && Can(frame.Actor,"edit")) ? [] : await db.Database.SqlQuery<Guid>($"""
            SELECT p.id AS "Value" FROM cp6_fin_gl_v1.bank_proofs p
            WHERE p.tenant_id={db.CurrentTenantId} AND p.ledger_id={frame.Id} AND p.root_id={root}
              AND p.subject_digest={BankSubject(body)} AND NOT EXISTS(SELECT FROM cp6_fin_gl_v1.bank_revocations r
                WHERE (r.tenant_id,r.ledger_id,r.id)=(p.tenant_id,p.ledger_id,p.id)) ORDER BY p.id
            """).ToArrayAsync(token);
        return new { rootId=root,account.Code,account.ControlState,frame.Book.ScopeRevision,subject.Heads,subject.Proposal,
            version=DisplayVersion(frame,subject.Version),decision=await BankDecision(frame,root,subject.Proposal,token),verificationChoices=proofs,timeline,
            timelineReference=timeline?.Reference(root),restoreDecision=restore == null ? null : new {restore.Id},
            currentEffective=effective == null ? null : new { effective.Segment,
                version=DisplayVersion(frame,await store.Version(frame.Id,root,effective.Segment.VersionId,token)) },
            canReadHistory=Can(frame.Actor,"history"),allowedActions=await Allowed(frame,subject,restore!=null,token),
            isExecutionPermit=false };
    },ct);

    private async Task<SupplierBankVersionV1> CurrentBank(Frame frame,BankUseQueryV1 input,CancellationToken ct)
    {
        RequireAction(frame.Actor,"view");
        RequireDisclosure(frame.Actor);
        var root = await store.Root(frame.Id,input.RootId,ct);
        var day = frame.Ledger.BusinessDate;
        var piece = (await Graph(frame,ct)).Current(root.Id,day);
        var visible=piece?.Content as SupplierBankVersionV1 ??
            (SupplierBankVersionV1)(await ReadSubject(frame,root.Id,ct)).Version.Content;
        await RequireBankObjects(frame,visible,ct);
        if (root.ControlState != "ENABLED" || piece?.Content is not SupplierBankVersionV1 bank ||
            piece.Segment.VersionId != input.VersionId) throw Error("BANK_VERSION_NOT_CURRENT",422);
        if (input.Purpose != bank.Purpose || input.Currency != bank.Currency || input.SupplierBpId != bank.SupplierBpId ||
            input.BeneficiaryBpId != bank.BeneficiaryBpId) throw Error("BANK_USE_DENIED",422);
        var until = day.AddDays(1);
        GlAccountContentRulesV1.RequireProfessional(frame.Book,frame.Ledger.Currency,day,until);
        await RequireBankBasis(frame,bank,day,until,ct);
        return bank;
    }

    public Task<object> BankUse(Guid context,BankUseQueryV1 input,bool reveal,Func<CancellationToken,Task<Guid>> current,CancellationToken ct)
        => With(context,current,async (frame,token) =>
        {
            if (reveal && !CanReviewBank(frame.Actor)) throw Error("WITHHELD",403);
            var bank = await CurrentBank(frame,input,token);
            if (!reveal) return new {kind="OBSERVED_AS_OF",input.RootId,input.VersionId,frame.Ledger.BusinessDate,
                reference=PaymentReference(input.RootId,input.VersionId),currentEligibility="UNPROVEN",isPaymentAuthorization=false,isExecutionPermit=false};
            var id = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_gl_v1.bank_disclosures(tenant_id,ledger_id,id,root_id,version_id,actor_id,purpose)
                VALUES({db.CurrentTenantId},{frame.Id},{id},{input.RootId},{input.VersionId},{frame.Actor.UserId},{input.Purpose})
                """,token);
            var secret = await Secret(frame,bank.SecretId,token);
            return new { input.RootId,input.VersionId,auditId=id,secret.AccountNumber,secret.HolderName,secret.Routing };
        },ct);

    private sealed record BankManifest(Guid Actor,long ScopeRevision,string RowsDigest,int Count,DateTimeOffset Until);
    public Task<object> BankExport(Guid context,string? ticket,int page,Func<CancellationToken,Task<Guid>> current,CancellationToken ct)
        => With(context,current,async (frame,token) =>
        {
            RequireAction(frame.Actor,"export");
            var rows = await BankRows(frame,token);
            if (rows.Length > 10000) throw Error("EXPORT_LIMIT",422);
            var digest = Digest(Encode(rows));
            var protector = BankProtector(frame,"export",frame.Actor.UserId);
            if (ticket == null)
                return new { ticket=protector.Protect(Encode(new BankManifest(frame.Actor.UserId,frame.Book.ScopeRevision,digest,
                    rows.Length,DateTimeOffset.UtcNow.AddMinutes(10)))),total=rows.Length,pageSize=500 };
            if (ticket.Length>4096) throw Error("NOT_FOUND_OR_NOT_VISIBLE",404);
            BankManifest manifest;
            try { manifest=Decode<BankManifest>(protector.Unprotect(ticket)); }
            catch (CryptographicException) { throw Error("NOT_FOUND_OR_NOT_VISIBLE",404); }
            if (manifest.Until<=DateTimeOffset.UtcNow || manifest.Actor!=frame.Actor.UserId ||
                manifest.ScopeRevision!=frame.Book.ScopeRevision || manifest.RowsDigest!=digest) throw Error("EXPORT_STALE",412);
            if (page<0 || page>Math.Max(0,(manifest.Count-1)/500)) throw Error("INVALID_PAGE",422);
            var csv = new StringBuilder("\uFEFF编码,名称,控制状态,账号\r\n");
            foreach (var row in rows.Skip(page*500).Take(500))
                csv.Append(string.Join(",",new[] {row.Code,row.Name,row.ControlState,row.MaskedAccount}.Select(CsvField))).Append("\r\n");
            return new { csv=csv.ToString(),page,total=rows.Length };
        },ct);

    private static string CsvField(string value)
    {
        if (value.TrimStart().FirstOrDefault() is '=' or '+' or '-' or '@' || value.StartsWith('\t')) value="'"+value;
        return "\"" + value.Replace("\"","\"\"") + "\"";
    }
}
