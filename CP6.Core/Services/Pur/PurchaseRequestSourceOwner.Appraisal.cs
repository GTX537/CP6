using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Oa;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Core.Services.Pur;

// 仅接收同事务内可复核的权威观察。生产没有 PR 业务登记时不注册实现。
internal interface IPrApprovalSource
{
    PrApprovalProof? Resolve(PrApprovalRequest request);
}
internal sealed record PrApprovalLine(Guid Id, PrDraftLine Line);
internal sealed record PrApprovalRequest(Guid Tenant, string Environment, Guid Pr, Guid Actor, Guid Creator,
    ApprovalSubjectV2 Subject, PrApprovalLine[] Lines, PrNativeRef? Requester, PrNativeRef? Department, string Legal, string Site,
    PrNativeRef ReviewedPolicy, Guid[] SeparationSubjects);
internal sealed record PrChangeImpact(PrNativeRef Notice,PrNativeRef? ImplementedNotice,PrNativeRef? Receipt)
{
    private static bool Verified(PrNativeRef? value) => value is { Owner:"PLM" } &&
        !string.IsNullOrWhiteSpace(value.Id) && !string.IsNullOrWhiteSpace(value.Version);
    internal bool Resolved => Verified(Notice) && ImplementedNotice==Notice && Verified(Receipt);
}
internal sealed record PrApprovalLineProof(Guid Id, PrTechnicalBasis? CurrentBasis, bool SourceCurrent, bool SupplyProven,
    PrChangeImpact? Impact=null);
internal sealed record PrApprovalProof(PrApprovalRequest Request, Guid Reviewer, Guid Policy, string Version,
    DateTimeOffset Until, bool? AllowSourcing, PrApprovalLineProof[] Lines, string Route);

public sealed partial class PurchaseRequestSourceOwner
{
    internal IPrApprovalSource? ApprovalSource { get; init; }
    private sealed record PrControl(long Version, long Round, Guid? Last);
    private sealed record RevisionData(byte[] Body, string Digest, Guid Creator, DateTimeOffset Created);
    private sealed record Frame(Guid Pr, Head Head, Grant Grant, PrControl Control, JsonElement Content);
    private sealed record Appraisal(PrApprovalRequest Request, PrApprovalProof? Proof, ApprovalPolicyV2? Policy,
        string[] Blockers, string[] Warnings, JsonElement[] Lines, PrNativeDigest Ledger, SourceReview Sources);
    private static string Sequence(long value) => value.ToString(CultureInfo.InvariantCulture);
    private string RowVersion(Guid pr,long value)
    {
        // RV 保持八字节，作用域含租户和申请，同版本的另一张申请不能借用。
        Span<byte> input = stackalloc byte[40];
        Tenant.TryWriteBytes(input);
        pr.TryWriteBytes(input[16..]);
        BinaryPrimitives.WriteInt64BigEndian(input[32..],value);
        return Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(input),0,8);
    }
    private Task<PrControl> Control(Guid pr,CancellationToken ct) => db.Database.SqlQuery<PrControl>($"""
        SELECT control_version AS "Version",approval_round AS "Round",last_submission AS "Last"
        FROM cp6_main_owner_v1.pr_heads WHERE tenant_id={Tenant} AND pr_id={pr}
        """).SingleAsync(ct);

    private static bool Can(Access a,string action) => a.Actor.ActionKeys.Contains("pur-pr:" + action);
    private async Task<Frame> FrameFor(Access a,Guid pr,CancellationToken ct,string? action=null)
    {
        Need(a.Grants.Length > 0 && (action == null || Can(a,action)), "NOT_FOUND",404);
        var h = await ReadHead(pr,ct);
        var g = await Scope(a,h.Legal,h.Site,h.Creator,false,ct,true,h.Department);
        var content = JsonSerializer.Deserialize<JsonElement>(h.Body);
        var scope = content.GetProperty("scope");
        Need(scope.GetProperty("tenantId").GetGuid()==Tenant && scope.GetProperty("environmentId").GetString()==a.Environment
            && content.GetProperty("prId").GetGuid()==pr && content.GetProperty("legalEntityKey").GetString()==h.Legal
            && content.GetProperty("siteKey").GetString()==h.Site,"NOT_FOUND",404);
        Need(content.GetProperty("businessRevision").GetString()==Sequence(h.Revision) && await db.Database.SqlQuery<bool>($"""
            SELECT digest=CAST({Text(Digest(h.Body))} AS jsonb) AS "Value" FROM cp6_main_owner_v1.pr_revisions
            WHERE tenant_id={Tenant} AND pr_id={pr} AND revision={h.Revision}
            """).SingleAsync(ct),"REVISION_UNAVAILABLE",503);
        return new(pr,h,g,await Control(pr,ct),content);
    }

    internal Task<JsonElement> Revision(Guid pr,string revision,CancellationToken ct) => Run(null,false,async (a,t) =>
    {
        var f = await FrameFor(a,pr,t,"history.read");
        Need(long.TryParse(revision,NumberStyles.None,CultureInfo.InvariantCulture,out var n) && n>0 && Sequence(n)==revision
            && n<=f.Head.Revision,"NOT_FOUND",404);
        var row = await db.Database.SqlQuery<RevisionData>($"""
            SELECT r.body AS "Body",r.digest::text AS "Digest",
              coalesce(c.subject,h.creator) AS "Creator",coalesce(c.recorded_at,h.created_at) AS "Created"
            FROM cp6_main_owner_v1.pr_revisions r JOIN cp6_main_owner_v1.pr_heads h USING(tenant_id,pr_id)
            LEFT JOIN LATERAL (
              SELECT subject,recorded_at FROM cp6_main_owner_v1.pr_changes c WHERE c.tenant_id=r.tenant_id AND c.pr_id=r.pr_id
                AND ((c.revision=r.revision AND c.kind='REVISE') OR (c.revision=r.revision-1 AND c.kind IN ('RESTRUCTURE','CANCEL','CANCEL_LINE')))
              ORDER BY c.revision DESC,c.recorded_at DESC,c.command_id DESC LIMIT 1
            ) c ON true
            WHERE r.tenant_id={Tenant} AND r.pr_id={pr} AND r.revision={n}
            """).SingleOrDefaultAsync(t) ?? throw Error("NOT_FOUND",404);
        var data = JsonSerializer.Deserialize<Dictionary<string,JsonElement>>(row.Body)!;
        Need(Equal(row.Digest,Digest(row.Body)) && data["prId"].GetGuid()==pr && data["businessRevision"].GetString()==revision
            && JsonElement.DeepEquals(data["scope"],f.Content.GetProperty("scope")), "REVISION_UNAVAILABLE",503);
        data["prNo"]=Element(f.Head.Number);
        data["sourceKind"]=Element(f.Head.Kind);
        data["contentDigest"]=Element(Digest(row.Body));
        data["predecessorRevision"]=Element(n==1 ? null : Sequence(n-1));
        data["createdAt"]=Element(Now(row.Created));
        data["createdBy"]=Element(row.Creator);
        data["canonicalBytesBase64"]=Element(Convert.ToBase64String(row.Body));
        data["rowVersion"]=Element(RowVersion(f.Pr,f.Control.Version));
        data["currentRevision"]=Element(Sequence(f.Head.Revision));
        data["differences"]=Element(Differences(JsonSerializer.Deserialize<JsonElement>(row.Body),f.Content));
        return Element(data);
    },ct);

    private static string[] Differences(JsonElement before,JsonElement after) => before.EnumerateObject()
        .Where(p=>p.Name!="businessRevision" && (!after.TryGetProperty(p.Name,out var now) || !JsonElement.DeepEquals(p.Value,now)))
        .Select(p=>p.Name).ToArray();

    private static ApprovalDigestV2 ApprovalDigest(byte[] bytes) => new("sha256",Jcs,Digest(bytes).Value);
    private static (ApprovalSubjectV2 Subject,string Unit,string Action) Binding(Guid pr,long revision,byte[] body)
    {
        var id=pr.ToString("D");
        var seq=Sequence(revision);
        return (new("MainProcurement","PUR_PR","PURCHASE_REQUEST_APPROVAL",id,seq,ApprovalDigest(body)),
            $"pr-approval:{id}:{seq}","AUTHORIZE_PR_REVISION");
    }
    private static ApprovalPolicyV2 PolicyFor(PrApprovalProof proof)
    {
        var reference = new ApprovalRefV2("Main Procurement Policy",proof.Policy.ToString("D"),proof.Version);
        return new(reference,proof.Version,ApprovalDigest(Canonical(Element(new { reference, proof.AllowSourcing, proof.Route }))));
    }

    private async Task<Appraisal> Assess(Access a,Frame f,Option[] options,PlanReview? plan,CancellationToken ct,bool revising=false,Guid? starter=null)
    {
        var h=f.Head;
        var rows=await db.Database.SqlQuery<CurrentLine>($"""
            SELECT line_id AS "Id",line_no AS "Number",item AS "Item",quantity AS "Quantity",uom AS "Uom",body::text AS "Body"
            FROM cp6_main_owner_v1.pr_lines WHERE tenant_id={Tenant} AND pr_id={f.Pr} AND revision={h.Revision} ORDER BY line_no
            """).ToArrayAsync(ct);
        var frozen=f.Content.GetProperty("lines").EnumerateArray().ToArray();
        Need(rows.Length>0 && rows.Length==frozen.Length,"REVISION_UNAVAILABLE",503);
        var all=await CurrentLeaves(f.Pr,h.Revision,ct);
        var sources=await ReviewSources(f.Grant,options,all,plan,ct);
        var leaves=all.ToLookup(x=>x.Line);
        var executions=await ReadExecutions(f.Pr,ct);
        var lines=rows.Select(row=>new PrApprovalLine(row.Id,Parse<PrDraftLine>(JsonSerializer.Deserialize<JsonElement>(row.Body)))).ToArray();
        var blockers=new List<string>();
        if (h.Body.Length>262144) blockers.Add("SNAPSHOT_SCHEMA_INVALID");
        var warnings=new List<string>();
        var requester=f.Content.GetProperty("requesterRef").Deserialize<PrNativeRef>(WireJson);
        var separated=new HashSet<Guid>{h.Creator,starter??a.Actor.UserId};
        if (requester!=null)
        {
            if (Guid.TryParse(requester.Id,out var user) && user!=Guid.Empty) separated.Add(user);
            else blockers.Add("REQUESTER_ID_UNRESOLVED");
        }
        // 没有审批来源时不判审批人，普通只读角色无需读取变更原件。
        if (ApprovalSource!=null && (h.Revision>1 || h.Kind=="RESTRUCTURE" || f.Control.Round>0))
            foreach (var author in await ContentAuthors(f,ct))
                if (Guid.TryParse(author,out var id) && id!=Guid.Empty) separated.Add(id);
                else blockers.Add("REQUESTER_ID_UNRESOLVED");
        var request=new PrApprovalRequest(Tenant,a.Environment,f.Pr,starter??a.Actor.UserId,h.Creator,Binding(f.Pr,h.Revision,h.Body).Subject,lines,
            requester,f.Content.GetProperty("departmentRef").Deserialize<PrNativeRef>(WireJson),h.Legal,h.Site,
            PolicyRef(f.Grant),separated.Order().ToArray());
        var proof=ApprovalSource?.Resolve(request);
        if (h.State is not ("DRAFT" or "REJECTED")) blockers.Add("DOCUMENT_NOT_DRAFT");
        if (h.Approval is not ("NOT_SUBMITTED" or "REJECTED" or "WITHDRAWN" or "STALE")) blockers.Add("APPROVAL_NOT_READY");
        if (proof==null || proof.Request!=request || proof.Route!=request.Subject.SubjectKind || proof.Policy==Guid.Empty
            || string.IsNullOrWhiteSpace(proof.Version) || proof.Lines.Length!=lines.Length)
        {
            proof=null;
            blockers.Add("APPROVAL_SOURCE_MISSING");
        }
        else
        {
            if (proof.Until<=clock.GetUtcNow()) blockers.Add("APPROVAL_AUTHORITY_EXPIRED");
            if (proof.Reviewer==Guid.Empty || separated.Contains(proof.Reviewer))
                blockers.Add("INDEPENDENT_APPROVER_REQUIRED");
            if (proof.AllowSourcing==null) blockers.Add("SUPPLY_POLICY_UNKNOWN");
        }
        // 内部应用已单独核对执行主体，送审权只约束人工发起的评估。
        if (starter==null && (!a.FieldDecision.Fields["Request"].CanWrite || !a.FieldDecision.Fields["Source"].CanWrite
            || !Can(a,"approval.submit") || !Can(a,"approval.read") || !f.Grant.Draft)) blockers.Add("NOT_AUTHORIZED");
        var projected=new List<JsonElement>();
        for (var i=0;i<rows.Length;i++)
        {
            var row=rows[i];
            var line=lines[i].Line;
            var parts=leaves[row.Id].ToArray();
            var report=Element(ReadinessLine(row,frozen[i],parts,executions,f.Grant,sources,Sequence(h.Revision),revising,
                h.State=="APPROVED" && h.Approval=="APPLIED" ? warnings : null));
            var issues=report.GetProperty("blockers").EnumerateArray().Select(x=>x.GetString()!).ToList();
            var evidence=proof?.Lines[i];
            if (evidence!=null && (evidence.Id!=row.Id || !evidence.SourceCurrent)) issues.Add("SOURCE_VERSION_CHANGED");
            if (evidence?.CurrentBasis!=line.TechnicalBasis || evidence?.Impact is { Resolved:false } || line.TechnicalBasis.Result is not ("APPLICABLE" or "NOT_APPLICABLE_WITH_BASIS")
                || issues.Any(x=>x.StartsWith("TECHNICAL_",StringComparison.Ordinal))) issues.Add("TECHNICAL_BASIS_UNRESOLVED");
            if (proof!=null)
            {
                issues.RemoveAll(x=>x is "SUPPLY_BASIS_MISSING" or "SUPPLY_BASIS_UNVERIFIED");
                if (evidence!.SupplyProven==false)
                {
                    if (proof.AllowSourcing==true && line.SuggestedSupplierRef==null) warnings.Add("SOURCING_REQUIRED");
                    else issues.Add("SUPPLY_BASIS_REQUIRED");
                }
            }
            if (h.State=="SUPERSEDED_BY_MERGE" && parts.Length==0)
            {
                issues.Clear();
                issues.Add("SUPERSEDED_BY_MERGE");
            }
            else if (parts.Length==0 || parts.Any(x=>x.State!="FREE")) issues.Add("SHARE_NOT_MOVABLE");
            blockers.AddRange(issues);
            var values=report.Deserialize<Dictionary<string,JsonElement>>()!;
            values["blockers"]=Element(issues.Distinct());
            projected.Add(Element(values));
        }
        return new(request,proof,proof==null ? null : PolicyFor(proof),blockers.Distinct().ToArray(),
            warnings.Distinct().ToArray(),projected.ToArray(),Digest(Canonical(Element(all))),sources);
    }

    // 每个来源只追到实际参与拆合的版本，后续在原单上的修订不属于新单。
    // 以各头自己的批准应用版本为界，避免按时间猜测提交顺序。UNION 去重汇合的同一祖先。
    private Task<string[]> ContentAuthors(Frame f,CancellationToken ct)=>db.Database.SqlQuery<string>($"""
        WITH RECURSIVE family(pr,rev) AS (
            SELECT {f.Pr},{f.Head.Revision}
            UNION
            SELECT e.source_pr,e.source_revision FROM family p
            JOIN cp6_main_owner_v1.pr_lineage_edges e ON e.tenant_id={Tenant} AND e.target_pr=p.pr AND e.target_revision<=p.rev
            WHERE NOT EXISTS(SELECT FROM cp6_main_owner_v1.pr_application_receipts a
                WHERE a.tenant_id=e.tenant_id AND a.pr_id=p.pr AND a.revision BETWEEN e.target_revision AND p.rev
                AND a.decision='APPROVED' AND a.application='APPLIED')
        ), versions AS (
            SELECT p.*,coalesce((SELECT max(a.revision) FROM cp6_main_owner_v1.pr_application_receipts a
                WHERE a.tenant_id={Tenant} AND a.pr_id=p.pr AND a.revision<=p.rev
                AND a.decision='APPROVED' AND a.application='APPLIED'),0) AS approved
            FROM family p
        )
        SELECT h.creator::text AS "Value" FROM versions v JOIN cp6_main_owner_v1.pr_heads h ON h.tenant_id={Tenant} AND h.pr_id=v.pr
            WHERE v.approved=0
        UNION SELECT convert_from(r.body,'UTF8')::jsonb->'requesterRef'->>'id' FROM versions v
            JOIN cp6_main_owner_v1.pr_revisions r ON r.tenant_id={Tenant} AND r.pr_id=v.pr AND r.revision=v.rev
            WHERE v.rev>v.approved AND convert_from(r.body,'UTF8')::jsonb->'requesterRef'->>'id' IS NOT NULL
        UNION SELECT c.subject::text FROM versions v JOIN cp6_main_owner_v1.pr_changes c ON c.tenant_id={Tenant} AND c.pr_id=v.pr
            WHERE c.kind IN ('REVISE','SUBMIT') AND c.revision BETWEEN v.approved+1 AND v.rev
        UNION SELECT c.subject::text FROM versions v JOIN cp6_main_owner_v1.pr_changes c ON c.tenant_id={Tenant} AND c.pr_id=v.pr
            WHERE c.kind='CANCEL_LINE' AND c.revision+1 BETWEEN v.approved+1 AND v.rev
              AND (EXISTS(SELECT FROM cp6_main_owner_v1.pr_movement_heads m WHERE m.tenant_id=c.tenant_id
                    AND m.command_id=c.command_id AND m.revision=c.revision+1)
                OR EXISTS(SELECT FROM cp6_main_owner_v1.pr_cancel_results z WHERE z.tenant_id=c.tenant_id
                    AND z.command_id=c.command_id AND z.revision=c.revision+1))
        UNION SELECT convert_from(o.body,'UTF8')::jsonb->>'handledBy' FROM versions v
            JOIN cp6_main_owner_v1.pr_cancel_results z ON z.tenant_id={Tenant} AND z.pr_id=v.pr
              AND z.revision BETWEEN v.approved+1 AND v.rev
            JOIN cp6_main_owner_v1.pr_outbox o USING(tenant_id,pr_id,event_id)
            WHERE convert_from(o.body,'UTF8')::jsonb->>'effect'='LINES_CANCELLED'
              AND convert_from(o.body,'UTF8')::jsonb->>'handledBy' IS NOT NULL
        UNION SELECT c.subject::text FROM versions v JOIN cp6_main_owner_v1.pr_lineage_edges e
            ON e.tenant_id={Tenant} AND e.target_pr=v.pr AND e.target_revision BETWEEN v.approved+1 AND v.rev
            JOIN cp6_main_owner_v1.pr_changes c USING(tenant_id,command_id)
        """).ToArrayAsync(ct);

    private async Task<Appraisal> Review(Access a,Frame f,CancellationToken ct) =>
        await Assess(a,f,await Options(f.Grant,ct),f.Head.Kind=="MANUAL" ? null : await CheckPlanRegistry(a,f.Grant,f.Pr,ct),ct);

    internal Task<JsonElement> Validation(Guid pr,bool context,CancellationToken ct) => Run(null,false,async (a,t) =>
    {
        var f=await FrameFor(a,pr,t,context ? "approval.read" : null);
        var check=await Review(a,f,t);
        var rowVersion=RowVersion(f.Pr,f.Control.Version);
        var subject=check.Request.Subject;
        var canSubmit=check.Blockers.Length==0;
        if (context)
        {
            var active=f.Control.Last.HasValue && f.Head.State=="SUBMITTED";
            var policy=active
                ? (await FrozenSubmission(a.Environment,pr,f.Control.Last!.Value,t)).Policy
                : check.Policy ?? throw Error("NOT_CONFIGURED",503);
            return Element(new { prId=pr,subject.BusinessRevision,rowVersion,subject.ContentDigest,policyLocator=policy.Ref.Id,
                policyRef=policy.Ref,policyDigest=policy.Digest,round=Sequence(active ? f.Control.Round : f.Control.Round+1),
                oaSubjectQuery=new { subject.BusinessOwner,subject.BizType,subject.SubjectKind,subject.SubjectId },
                actions=canSubmit ? new[]{"SUBMIT"} : [],asOf=Now(clock.GetUtcNow()) });
        }
        return Element(new { prId=pr,subject.BusinessRevision,rowVersion,subject.ContentDigest,documentState=f.Head.State,
            canSubmit,validForSubmit=canSubmit,validForRestructure=Movable(f) && f.Grant.Draft && Can(a,"restructure")
                && Can(a,"source.read") && Can(a,"history.read") && a.FieldDecision.Fields["Request"].CanWrite
                && a.FieldDecision.Fields["Source"].CanWrite && !check.Blockers.Any(b=>b.StartsWith("SOURCE_",StringComparison.Ordinal)
                    || b.StartsWith("SHARE_",StringComparison.Ordinal) || b is "ESTIMATE_STALE" or "SUPPLIER_STALE" or "DATE_UNKNOWN"),
            validForConversion=false,check.Blockers,check.Warnings,
            issues=check.Lines.SelectMany(l=>l.GetProperty("blockers").EnumerateArray().Select(code=>new { prLineId=l.GetProperty("prLineId"),code })),
            sourceLedgerDigest=check.Ledger,checkedAt=Now(clock.GetUtcNow()),isExecutionPermit=false });
    },ct);
}
