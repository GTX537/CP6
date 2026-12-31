using System.Data.Common;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseRequestSourceOwner
{
    private sealed record SavedConversion(Guid Preview,Guid Draft,long Revision,byte[] Authorization,byte[] Input,
        byte[] Output,byte[] Evidence,string Intent,string Ledger,DateTimeOffset Created,DateTimeOffset Expires,
        string State,string Hash);

    private Task<SavedConversion?> FindConversion(Access a,Guid pr,Guid? draft,Guid? preview,CancellationToken ct)=>
        db.Database.SqlQuery<SavedConversion>($"""
            SELECT p.preview_id AS "Preview",p.draft_id AS "Draft",p.revision AS "Revision",
                p.authorization_bytes AS "Authorization",p.input_bytes AS "Input",p.output_bytes AS "Output",
                p.evidence_bytes AS "Evidence",p.intent_digest::text AS "Intent",p.ledger_digest::text AS "Ledger",
                p.created_at AS "Created",p.expires_at AS "Expires",c.state AS "State",c.snapshot_hash AS "Hash"
            FROM cp6_main_owner_v1.pr_conversion_previews p
            JOIN cp6_main_owner_v1.pr_conversion_control c USING(tenant_id,preview_id)
            WHERE p.tenant_id={Tenant} AND p.environment_id={a.Environment} AND p.subject={a.Actor.UserId} AND p.pr_id={pr}
              AND (p.draft_id={draft} OR p.preview_id={preview}) AND cp6_pur_gr_v1.committed_tuple(p.xmin)
              AND cp6_pur_gr_v1.committed_tuple(c.xmin)
            """).SingleOrDefaultAsync(ct);

    private static string ConversionHash(Guid preview,Guid draft,long revision,byte[] auth,byte[] input,byte[] output,
        byte[] evidence,DateTimeOffset created,DateTimeOffset expires)=>Fingerprint(new {
            preview,draft,revision,authorization=Digest(auth),input=Digest(input),output=Digest(output),
            evidence=Digest(evidence),created=Now(created),expires=Now(expires) });

    private static void OriginalIntact(SavedConversion saved)
    {
        Need(saved.Hash==ConversionHash(saved.Preview,saved.Draft,saved.Revision,saved.Authorization,saved.Input,
            saved.Output,saved.Evidence,saved.Created,saved.Expires) && Equal(saved.Intent,Digest(saved.Input)),
            "ORIGINAL_UNAVAILABLE",503);
    }

    private async Task<JsonElement> InspectConversion(Access a,Frame f,ConversionInput input,byte[] canonical,
        SavedConversion? saved,bool check,bool hold,CancellationToken ct)
    {
        var digest=Digest(canonical);
        var draft=Id(input.CommandDraftId);
        var now=DateTimeOffset.FromUnixTimeMilliseconds(clock.GetUtcNow().ToUnixTimeMilliseconds());
        var grants=input.Allocations.Select(x=>Id(x.GrantRef.Id)).ToArray();
        if (saved!=null)
        {
            var original=ConversionRequest(ReadCommercial<JsonElement>(saved.Input));
            // 被撤回的商业读权也遮住原意图冲突和到期结果。
            var choices=await SelectedVersions(a,f,original,ct);
            var records=await CommercialRecords(a,f,choices,ct);
            foreach (var row in records.Values)
            {
                Need(row.Until>now && row.Body.Length>0,"NOT_FOUND",404);
                a.RequireUntil(row.Until!.Value);
            }
            OriginalIntact(saved);
            Need(saved.Input.AsSpan().SequenceEqual(canonical),"INTENT_PAYLOAD_CONFLICT",409);
            if (saved.Expires<=now || saved.State!="ACTIVE")
            {
                var code=saved.State!="ACTIVE"?"PREVIEW_ALREADY_CONSUMED":"PREVIEW_EXPIRED";
                if (check) return Element(new { state="RECORDED",code,preview=(object?)null });
                throw Error(code,code=="PREVIEW_EXPIRED"?410:409);
            }
        }
        Need(input.ExpectedBusinessRevision==Sequence(f.Head.Revision) &&
            input.ExpectedRowVersion==RowVersion(f.Pr,f.Control.Version),"VERSION_CHANGED",412);
        var source=await ConversionSources(a,f,grants,hold,ct);
        var preview=saved?.Preview??Guid.NewGuid();
        var created=saved?.Created??now;
        var frozen=await FreezeConversion(a,source,input,preview,digest,created,ct);
        var output=Canonical(frozen.Output);
        var expires=frozen.Expires;
        a.FinalCheck=at=>Need(at<expires,"PREVIEW_EXPIRED",410);
        if (saved!=null)
        {
            Need(saved.Draft==draft && saved.Revision==f.Head.Revision && Equal(saved.Ledger,source.LedgerDigest) &&
                saved.Authorization.AsSpan().SequenceEqual(source.Authorization) && saved.Output.AsSpan().SequenceEqual(output)
                && saved.Evidence.AsSpan().SequenceEqual(frozen.Evidence),"PREVIEW_MISMATCH",409);
            var original=JsonSerializer.Deserialize<JsonElement>(saved.Output);
            return check ? Element(new { state="RECORDED",code=(string?)null,preview=original }) : original;
        }
        if (check) return Element(new { state="NOT_RECORDED",code=(string?)null,preview=(object?)null });
        var hash=ConversionHash(preview,draft,f.Head.Revision,source.Authorization,canonical,output,frozen.Evidence,created,expires);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_main_owner_v1.pr_conversion_previews
                (tenant_id,environment_id,preview_id,subject,pr_id,draft_id,revision,authorization_bytes,input_bytes,
                 output_bytes,evidence_bytes,intent_digest,ledger_digest,created_at,expires_at)
            VALUES({Tenant},{a.Environment},{preview},{a.Actor.UserId},{f.Pr},{draft},{f.Head.Revision},{source.Authorization},
                {canonical},{output},{frozen.Evidence},CAST({Text(digest)} AS jsonb),CAST({Text(source.LedgerDigest)} AS jsonb),
                {created},{expires});
            INSERT INTO cp6_main_owner_v1.pr_conversion_control(tenant_id,preview_id,state,snapshot_hash)
                VALUES({Tenant},{preview},'ACTIVE',{hash})
            """,ct);
        return JsonSerializer.Deserialize<JsonElement>(output);
    }

    internal async Task<JsonElement> ConversionPreview(Guid pr,JsonElement raw,bool check,CancellationToken ct)
    {
        var input=ConversionRequest(raw);
        var canonical=Canonical(raw);
        var draft=Id(input.CommandDraftId);
        Task<JsonElement> Process(bool replay)=>Run(null,!check && !replay,async (a,t)=>
        {
            var f=await ConversionFrame(a,pr,t);
            if (!check && !replay) await LockChange(draft,t);
            var saved=await FindConversion(a,pr,draft,null,t);
            if (replay && saved==null) throw Error("TECHNICAL_RETRY",503);
            try { return await InspectConversion(a,f,input,canonical,saved,check,!check && !replay,t); }
            catch(OrderPriceCorrectionException e) when (check && e.Status is 409 or 410 or 412 or 422)
            {
                return Element(new { state=saved==null?"REJECTED":"RECORDED",code=e.Message,preview=(object?)null });
            }
        },ct);
        try { return await Process(false); }
        catch(PostgresException e) when (!check && e.SqlState=="23505" && e.TableName=="pr_conversion_previews")
        {
            // 排队期间另一事务先提交。原串行化快照不能看见胜者，换只读快照重取。
            return await Process(true);
        }
    }

    // 后续启动方已持有认证根和串行化事务。复核原件但不提交、不消费、不授予执行许可。
    internal async Task<byte[]> ConversionOriginal(DbTransaction transaction,Guid pr,Guid preview,PrNativeDigest intent,CancellationToken ct)
    {
        BpUseScopeGate.RequireTransaction(db,transaction,serializable:true);
        await AuthenticationCompletionGateV1.AcquireAsync(db,ct);
        var a=await ReadAccess(null,ct);
        var f=await ConversionFrame(a,pr,ct);
        var saved=await FindConversion(a,pr,null,preview,ct) ?? throw Error("NOT_FOUND",404);
        var input=ConversionRequest(ReadCommercial<JsonElement>(saved.Input));
        var result=await InspectConversion(a,f,input,saved.Input,saved,false,false,ct);
        Need(Digest(saved.Input)==intent,"PREVIEW_MISMATCH",409);
        Need(result.GetProperty("groups").EnumerateArray().All(g=>g.GetProperty("eligible").GetBoolean()),Unresolved);
        var now=await db.Database.SqlQueryRaw<DateTimeOffset>("""SELECT clock_timestamp() AS "Value" """).SingleAsync(ct);
        Need(a.Expires>now && await authority.CurrentSubjectAsync(ct)==a.Actor.UserId,"NOT_FOUND",404);
        a.FinalCheck!(now);
        return saved.Evidence;
    }
}
