using System.Text.Json;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseRequestSourceOwner
{
    private sealed record LedgerRow(Guid Root,string RootOwner,string RootKey,string Generation,decimal Authorized,
        string Uom,Guid Grant,decimal Quantity,string State,long Version,string Provenance,Guid? Pr,long? Revision,Guid? Line,
        Guid? Parent,Guid? Operation,Guid? Claim,Guid? Effect,Guid? Disposition,Guid? Returned,int Owners,bool UnitMatches);
    private sealed record LedgerLeaf(LedgerRow Row,JsonElement Share);
    private sealed record Balance(string Free,string Protected,string Executed,string Unknown,string Returned,string Blocked);
    private sealed record Account(Guid Root,string RootOwner,string RootKey,string Generation,string CanonicalUom,
        string Authorized,Balance Amounts,LedgerLeaf[] Leaves);
    private sealed record Location(Guid PrId,string PrNo,string BusinessRevision);
    private sealed record Book(Account[] Roots,bool Complete,EdgeRef[] Edges,Dictionary<Guid,string> Numbers);

    private static void MovementGate(Access a,string? action=null)
    {
        Need(a.Grants.Length>0 && Can(a,"source.read") && Can(a,"history.read") && (action==null || Can(a,action)),
            "NOT_FOUND",404);
    }

    private async Task<Frame[]> MovementFrames(Access a,Guid[] ids,string? action,CancellationToken ct)
    {
        MovementGate(a,action);
        var frames=new List<Frame>();
        foreach (var id in ids.Distinct().Order())
        {
            if (action!=null && !await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_main_owner_v1.pr_heads WHERE tenant_id={Tenant} AND pr_id={id}) AS "Value"
                """).SingleAsync(ct))
            {
                // 旧缺料和工单只有历史读权。沿原列表数据范围核对，不据旧单号生成份额。
                Fields(a,false,"Request","Source","Result");
                Fields(a,true,"Request","Source");
                var legacy=new DataScopeFilter(db).Apply(db.PurchaseRequests.AsNoTracking()
                    .Where(x=>x.Id==id && !x.IsDeleted && (x.Source=="shortage" || x.Source=="workorder")),Resource,a.Actor);
                if (a.Grants.Any(g=>g.Draft) && await legacy.AnyAsync(ct))
                    throw Error("LEGACY_EVIDENCE_INSUFFICIENT");
                throw Error("NOT_FOUND",404);
            }
            frames.Add(await FrameFor(a,id,ct));
        }
        if (action!=null)
        {
            Need(frames.All(f=>f.Grant.Draft),"NOT_FOUND",404);
            Fields(a,true,"Request","Source");
        }
        return frames.ToArray();
    }

    // 按根展开全部有效叶。历史分配仅用于定位根和已返还的责任行，绝不参与第二次求和。
    private async Task<Book> Ledger(Access a,Frame[] frames,bool historical,CancellationToken ct)
    {
        var ids=frames.Select(x=>x.Pr).ToArray();
        var rows=await db.Database.SqlQuery<LedgerRow>($"""
            WITH selected AS (
                SELECT DISTINCT s.root_id FROM cp6_main_owner_v1.pr_assignments x
                JOIN cp6_main_owner_v1.pr_shares s USING(tenant_id,grant_id)
                JOIN cp6_main_owner_v1.pr_heads h USING(tenant_id,pr_id)
                WHERE x.tenant_id={Tenant} AND x.pr_id=ANY({ids}) AND ({historical} OR x.revision=h.business_revision)
            )
            SELECT r.root_id AS "Root",r.owner AS "RootOwner",r.root_key AS "RootKey",r.generation AS "Generation",
              r.quantity AS "Authorized",r.uom AS "Uom",s.grant_id AS "Grant",s.quantity AS "Quantity",s.state AS "State",
              s.version AS "Version",s.provenance::text AS "Provenance",x.pr_id AS "Pr",x.revision AS "Revision",x.line_id AS "Line",
              e.parent_id AS "Parent",e.command_id AS "Operation",c.claim_id AS "Claim",p.effect_id AS "Effect",
              d.operation_id AS "Disposition",v.command_id AS "Returned",coalesce(x.owners,0) AS "Owners",
              s.uom=r.uom AS "UnitMatches"
            FROM cp6_main_owner_v1.pr_roots r JOIN selected USING(root_id)
            JOIN cp6_main_owner_v1.pr_shares s USING(tenant_id,root_id)
            LEFT JOIN cp6_main_owner_v1.pr_lineage_edges e ON e.tenant_id=s.tenant_id AND e.child_id=s.grant_id
            LEFT JOIN cp6_main_owner_v1.pr_returns v ON v.tenant_id=s.tenant_id AND v.grant_id=s.grant_id
            LEFT JOIN LATERAL (
              SELECT z.pr_id,z.revision,z.line_id,count(*) OVER()::int owners FROM cp6_main_owner_v1.pr_assignments z
              JOIN cp6_main_owner_v1.pr_heads h USING(tenant_id,pr_id)
              WHERE z.tenant_id=s.tenant_id AND z.grant_id=s.grant_id
                AND (CASE WHEN v.grant_id IS NULL THEN z.revision=h.business_revision
                     ELSE z.pr_id=v.pr_id AND z.revision=v.revision END)
              ORDER BY z.pr_id,z.revision DESC LIMIT 1
            ) x ON true
            LEFT JOIN LATERAL (
              SELECT claim_id FROM cp6_main_owner_v1.pr_claims c WHERE c.tenant_id=s.tenant_id AND c.grant_id=s.grant_id
                AND c.expected_version>=s.version-CASE WHEN s.state='EXECUTED' THEN 2 ELSE 1 END
              ORDER BY expected_version DESC LIMIT 1
            ) c ON true
            LEFT JOIN cp6_po_v1.portions p ON p.tenant_id=s.tenant_id AND p.grant_id=s.grant_id
            LEFT JOIN LATERAL (
              SELECT operation_id FROM cp6_main_owner_v1.pr_po_dispositions d
              WHERE d.tenant_id=s.tenant_id AND d.grant_id=s.grant_id ORDER BY operation_id LIMIT 1
            ) d ON true
            WHERE r.tenant_id={Tenant} AND s.state<>'SUPERSEDED' ORDER BY r.root_id,s.grant_id
            """).ToArrayAsync(ct);
        var roots=rows.Select(x=>x.Root).Distinct().ToArray();
        var edges=await db.Database.SqlQuery<EdgeRef>($"""
            SELECT DISTINCT e.command_id AS "Operation",e.source_pr AS "Source",e.target_pr AS "Target",
                e.source_revision AS "Before",e.target_revision AS "After",
                CASE WHEN EXISTS(SELECT FROM cp6_main_owner_v1.pr_movement_heads m
                     WHERE m.tenant_id=e.tenant_id AND m.command_id=e.command_id AND m.prior_revision IS NOT NULL
                     AND m.pr_id<>e.source_pr) THEN 'MERGE' ELSE 'SPLIT' END AS "Kind"
            FROM cp6_main_owner_v1.pr_lineage_edges e WHERE e.tenant_id={Tenant} AND e.root_id=ANY({roots})
            ORDER BY "Operation","Source","Target"
            """).ToArrayAsync(ct);
        var readers=frames.ToDictionary(x=>x.Pr);
        var related=rows.Where(x=>x.Pr.HasValue).Select(x=>x.Pr!.Value)
            .Concat(edges.SelectMany(e=>new[]{e.Source,e.Target})).Distinct().Except(ids).Order();
        foreach (var pr in related) readers.Add(pr,await FrameFor(a,pr,ct));
        var bindings=new Dictionary<Guid,ILookup<Guid,PoExecution>>();
        foreach (var pr in readers.Keys) bindings.Add(pr,await ReadExecutions(pr,ct));
        var result=new List<Account>();
        var valid=rows.Length!=0;
        foreach (var group in rows.GroupBy(x=>x.Root))
        {
            var r=group.First();
            var leaves=new List<LedgerLeaf>();
            valid &= group.Sum(x=>x.Quantity)==r.Authorized && group.Select(x=>x.Grant).Distinct().Count()==group.Count();
            foreach (var row in group)
            {
                if (row.Pr is not { } pr || row.Owners!=1 || !row.UnitMatches) { valid=false; continue; }
                var frozen=readers[pr].Content;
                if (readers[pr].Head.Revision!=row.Revision)
                {
                    var bytes=await db.Database.SqlQuery<byte[]>($"""
                        SELECT body AS "Value" FROM cp6_main_owner_v1.pr_revisions
                        WHERE tenant_id={Tenant} AND pr_id={pr} AND revision={row.Revision}
                        """).SingleAsync(ct);
                    frozen=JsonSerializer.Deserialize<JsonElement>(bytes);
                }
                var shares=frozen.GetProperty("lines").EnumerateArray().Where(l=>l.GetProperty("prLineId").GetGuid()==row.Line)
                    .SelectMany(l=>l.GetProperty("sourceShares").EnumerateArray())
                    .Where(s=>s.GetProperty("grantRef").GetProperty("id").GetGuid()==row.Grant).ToArray();
                if (shares.Length!=1) { valid=false; continue; }
                var share=shares[0];
                valid &= Parse<PrNativeRef>(share.GetProperty("grantRef")).Owner==Owner &&
                    share.GetProperty("rootOwner").GetString()==r.RootOwner && share.GetProperty("rootKey").GetString()==r.RootKey &&
                    share.GetProperty("generation").GetString()==r.Generation && share.GetProperty("canonicalUom").GetString()==r.Uom &&
                    Quantity(share.GetProperty("canonicalQuantity").GetString()!)==row.Quantity;
                var uses=bindings[pr][row.Grant].ToArray();
                valid &= (row.State=="EXECUTED"
                    ? uses is [var use] && row.Effect==use.ExecutionEffectId && row.Claim==use.ClaimId && use.UomCode==r.Uom &&
                      Quantity(use.Quantity)==row.Quantity && use.GrantRef.Owner==Owner && use.GrantRef.Version==Sequence(row.Revision!.Value)
                    : uses.Length==0 && row.Effect==null && row.Disposition==null);
                valid &= row.State switch
                {
                    "FREE"=>row.Claim==null && row.Returned==null,
                    "PROTECTED"=>row.Claim!=null,
                    "RETURNED"=>row.Returned!=null,
                    "BLOCKED"=>BlockedFrom(row)!=null,
                    _=>true
                };
                leaves.Add(new(row,share));
            }
            string Sum(string state)=>Qty(group.Where(x=>x.State==state).Sum(x=>x.Quantity));
            result.Add(new(r.Root,r.RootOwner,r.RootKey,r.Generation,r.Uom,Qty(r.Authorized),
                new(Sum("FREE"),Sum("PROTECTED"),Sum("EXECUTED"),Sum("UNKNOWN"),Sum("RETURNED"),Sum("BLOCKED")),leaves.ToArray()));
        }
        return new(result.ToArray(),valid,edges,readers.ToDictionary(x=>x.Key,x=>x.Value.Head.Number));
    }

    private sealed record EdgeRef(Guid Operation,Guid Source,Guid Target,long Before,long After,string Kind);
    private static string? BlockedFrom(LedgerRow row) =>
        row.State=="BLOCKED" && JsonSerializer.Deserialize<JsonElement>(row.Provenance).TryGetProperty("blockedFromState",out var prior)
            && prior.GetString() is "FREE" or "UNKNOWN" or "PROTECTED" ? prior.GetString() : null;
    private static PrNativeRef? OptionalRef(Guid? value)=>value.HasValue ? Local(value.Value) : null;

    private static JsonElement Slice(LedgerLeaf leaf,Book book)
    {
        var fields=leaf.Share.Deserialize<Dictionary<string,JsonElement>>()!;
        var row=leaf.Row;
        fields["prId"]=Element(row.Pr!.Value);
        fields["prNo"]=Element(book.Numbers[row.Pr.Value]);
        fields["businessRevision"]=Element(Sequence(row.Revision!.Value));
        fields["state"]=Element(row.State);
        fields["blockedFromState"]=Element(BlockedFrom(row));
        fields["parentGrantRef"]=Element(OptionalRef(row.Parent));
        fields["lineageRef"]=Element(OptionalRef(row.Operation));
        fields["claimRef"]=Element(OptionalRef(row.Claim));
        fields["executionRef"]=Element(OptionalRef(row.Effect));
        return Element(fields);
    }

    private sealed record LedgerReference(string Kind,Guid Id);

    // 现态只计有效叶，原件引用则覆盖整个根。多次正式处置不能因份额未换号而相互覆盖。
    private Task<LedgerReference[]> LedgerReferences(Guid[] roots,CancellationToken ct)=>
        db.Database.SqlQuery<LedgerReference>($"""
            WITH family AS (
              SELECT tenant_id,grant_id FROM cp6_main_owner_v1.pr_shares
              WHERE tenant_id={Tenant} AND root_id=ANY({roots})
            )
            SELECT 'CLAIM' AS "Kind",c.claim_id AS "Id" FROM family JOIN cp6_main_owner_v1.pr_claims c USING(tenant_id,grant_id)
            UNION SELECT 'DISPOSITION',d.operation_id FROM family JOIN cp6_main_owner_v1.pr_po_dispositions d USING(tenant_id,grant_id)
            UNION SELECT 'DISPOSITION',r.command_id FROM family JOIN cp6_main_owner_v1.pr_returns r USING(tenant_id,grant_id)
            UNION SELECT 'DISPOSITION',w.command_id FROM family
              JOIN cp6_main_owner_v1.pr_assignments x USING(tenant_id,grant_id)
              JOIN cp6_main_owner_v1.pr_cancel_work w USING(tenant_id,pr_id,revision)
              JOIN cp6_main_owner_v1.pr_cancel_results z USING(tenant_id,pr_id,command_id)
              JOIN cp6_main_owner_v1.pr_changes c USING(tenant_id,pr_id,command_id)
            WHERE (convert_from(z.proof_bytes,'UTF8')::jsonb->>'withdrawn') IS DISTINCT FROM 'true'
              AND (c.kind='CANCEL' OR EXISTS (
                SELECT FROM jsonb_array_elements(convert_from(c.request_bytes,'UTF8')::jsonb->'content'->'lines') AS l
                WHERE l->>'prLineId'=x.line_id::text))
            ORDER BY "Kind","Id"
            """).ToArrayAsync(ct);

    internal Task<JsonElement> SourceLedger(Guid pr,CancellationToken ct)=>Run(null,false,async (a,t)=>
    {
        var frames=await MovementFrames(a,[pr],null,t);
        var book=await Ledger(a,frames,true,t);
        var all=book.Roots.SelectMany(r=>r.Leaves).Select(x=>x.Row).ToArray();
        var visible=book.Complete;
        Location At(Guid id,long version)=>new(id,book.Numbers[id],Sequence(version));
        var history=visible ? await LedgerReferences(book.Roots.Select(x=>x.Root).ToArray(),t) : [];
        PrNativeRef[]? HistoryRefs(string kind)=>visible ? history.Where(x=>x.Kind==kind).Select(x=>Local(x.Id)).ToArray() : null;
        PrNativeRef[]? Refs(IEnumerable<Guid?> ids)=>visible ? ids.Where(x=>x.HasValue).Select(x=>Local(x!.Value)).Distinct().ToArray() : null;
        return Element(new { prId=pr,businessRevision=Sequence(frames[0].Head.Revision),coverage=visible?"COMPLETE":"UNPROVEN",
            roots=visible ? book.Roots.Select(r=>new { r.RootOwner,r.RootKey,r.Generation,r.CanonicalUom,r.Authorized,
                r.Amounts.Free,r.Amounts.Protected,r.Amounts.Executed,r.Amounts.Unknown,r.Amounts.Returned,r.Amounts.Blocked,
                balanced=true,shares=r.Leaves.Select(l=>Slice(l,book)) }) : null,
            links=visible ? book.Edges.Where(e=>e.Source!=e.Target).Select(e=>new { e.Kind,
                source=At(e.Source,e.Before),target=At(e.Target,e.After) }) : null,
            lineageRefs=visible ? book.Edges.Select(x=>x.Operation).Distinct().Select(Local) : null,claimRefs=HistoryRefs("CLAIM"),
            executionRefs=Refs(all.Select(x=>x.Effect)),dispositionRefs=HistoryRefs("DISPOSITION"),
            issues=visible ? Array.Empty<object>() : [new { field="roots",code="SOURCE_UNPROVEN",messageKey="SOURCE_UNPROVEN" }],
            asOf=Now(clock.GetUtcNow()) });
    },ct);

    internal Task<JsonElement> ByNumber(string? number,CancellationToken ct)=>Run(null,false,async (a,t)=>
    {
        MovementGate(a,"restructure");
        Need(number is { Length: >0 and <=20 },"NOT_FOUND",404);
        var pr=await db.Database.SqlQuery<Guid?>($"""
            SELECT pr_id AS "Value" FROM cp6_main_owner_v1.pr_heads WHERE tenant_id={Tenant} AND pr_no={number}
            """).SingleOrDefaultAsync(t) ?? throw Error("NOT_FOUND",404);
        var f=(await MovementFrames(a,[pr],"restructure",t)).Single();
        return Element(new { prId=pr,prNo=f.Head.Number,businessRevision=Sequence(f.Head.Revision),
            rowVersion=RowVersion(pr,f.Control.Version) });
    },ct);

    private async Task LockMovement(Frame[] frames,CancellationToken ct)
    {
        var ids=frames.Select(f=>f.Pr).ToArray();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT r.root_id FROM cp6_main_owner_v1.pr_roots r
            WHERE r.tenant_id={Tenant} AND r.root_id IN (
              SELECT s.root_id FROM cp6_main_owner_v1.pr_assignments x
              JOIN cp6_main_owner_v1.pr_shares s USING(tenant_id,grant_id)
              JOIN cp6_main_owner_v1.pr_heads h USING(tenant_id,pr_id)
              WHERE x.tenant_id={Tenant} AND x.pr_id=ANY({ids}) AND x.revision=h.business_revision)
            ORDER BY r.root_id FOR UPDATE;
            SELECT s.grant_id FROM cp6_main_owner_v1.pr_shares s WHERE s.tenant_id={Tenant} AND s.grant_id IN (
              SELECT x.grant_id FROM cp6_main_owner_v1.pr_assignments x JOIN cp6_main_owner_v1.pr_heads h USING(tenant_id,pr_id)
              WHERE x.tenant_id={Tenant} AND x.pr_id=ANY({ids}) AND x.revision=h.business_revision)
            ORDER BY s.grant_id FOR UPDATE;
            SELECT pr_id FROM cp6_main_owner_v1.pr_heads WHERE tenant_id={Tenant} AND pr_id=ANY({ids}) ORDER BY pr_id FOR UPDATE
            """,ct);
    }

    private async Task<JsonElement> MovementOriginal(Access a,Frame frame,Guid command,ChangeRow prior,CancellationToken ct)
    {
        MovementGate(a);
        var ids=await db.Database.SqlQuery<Guid>($"""
            SELECT pr_id AS "Value" FROM cp6_main_owner_v1.pr_movement_heads
            WHERE tenant_id={Tenant} AND command_id={command} ORDER BY pr_id
            """).ToArrayAsync(ct);
        Need(ids.Contains(frame.Pr),"ORIGINAL_UNAVAILABLE",503);
        await MovementFrames(a,ids,null,ct);
        var kind=prior.Kind;
        if (kind!="RESTRUCTURE" && await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_main_owner_v1.pr_cancel_results WHERE tenant_id={Tenant} AND command_id={command}) AS "Value"
            """).SingleAsync(ct)) kind="CANCEL_RESOLVED";
        var saved=await new MainOwnerOperationJournalV1(db).ReadCommitted(Journal(a.Environment,prior.Actor,kind),command,ct);
        Need(saved!=null && saved.Objects.Order().SequenceEqual(ids.Order()) &&
            MainOwnerOperationJournalV1.Matches(saved,Canonical(JsonSerializer.Deserialize<JsonElement>(prior.Body))),"ORIGINAL_UNAVAILABLE",503);
        var result=JsonSerializer.Deserialize<Dictionary<string,JsonElement>>(saved!.Result)!;
        var actor=kind=="CANCEL_RESOLVED" && result.TryGetValue("handledBy",out var handler) ? handler.GetGuid() : prior.Actor;
        Need(actor!=Guid.Empty && saved.Actor==actor,"ORIGINAL_UNAVAILABLE",503);
        if (kind=="RESTRUCTURE")
        {
            var inner=result["command"].Deserialize<Dictionary<string,JsonElement>>()!;
            inner["replayed"]=Element(true);
            result["command"]=Element(inner);
            var recorded=await db.Database.SqlQuery<string>($"""
                SELECT result::text AS "Value" FROM cp6_main_owner_v1.pr_movement_heads
                WHERE tenant_id={Tenant} AND command_id={command} AND target_key IS NOT NULL
                """).ToArrayAsync(ct);
            var outputs=result["headResults"].EnumerateArray().ToArray();
            Need(recorded.Length==outputs.Length && outputs.All(x=>recorded.Any(y=>Equal(y,x))),"ORIGINAL_UNAVAILABLE",503);
        }
        else result["replayed"]=Element(true);
        return Element(result);
    }
}
