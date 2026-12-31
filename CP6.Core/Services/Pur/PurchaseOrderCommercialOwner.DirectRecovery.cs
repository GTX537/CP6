using System.Data.Common;
using System.Text.Json;
using CP6.Core.Services.Erp;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.RfqCommercialWire;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseOrderCommercialOwner
{
    internal sealed record DirectCommand(Guid Key,string Path,byte[] Request);
    internal sealed record DirectObservation(RfqReply? Reply,DateTimeOffset Until);

    // 绑定后还要按普通准备单入口核间接引用、伙伴与技术依据，以及已建订单及其后续事件。
    internal async Task<DateTimeOffset> ReadDirectResult(DbTransaction transaction,Guid actor,Guid preparation,
        Guid creation,Guid? order,byte[] draft,CancellationToken ct)
    {
        BpUseScopeGate.RequireTransaction(db,transaction,serializable:true);
        var a=await AccessNow(ct,true);
        if(a.Actor.UserId!=actor) throw Missing();
        var row=await ReadPreparation(a,preparation,ct);
        if(row.CreationKey!=creation || (order!=null && row.PoId!=order) || !row.Body.AsSpan().SequenceEqual(draft))
            throw Missing();
        foreach(var final in a.FinalChecks) await final(ct);
        return a.Until;
    }

    // 仅供同库已核权的 PR 参加者使用。普通 PO 原命令查询仍限登记本人。
    private async Task<RfqReply> DirectReplay(Access a,CommandRow saved,DirectCommand command,CancellationToken ct)
    {
        var input=CommandInput("POST",command.Path,command.Request);
        var fence=saved.OriginalKey!=null;
        Require(fence ? saved.OriginalKey==command.Key && saved.OriginalHash==Hash(input) : saved.Key==command.Key,
            "PO_COMMAND_CONTENT_CONFLICT",409);
        var reply=await Replay(a,saved,fence?null:input,ct,direct:true);
        var body=Parse<JsonElement>(reply.Body);
        Require(body.GetProperty("commandId").GetGuid()==command.Key && body.GetProperty("requestHash").GetString()==Hash(input)
            && (!fence || body.GetProperty("effect").GetString()=="LOCAL_COMMAND_FENCED" &&
                body.GetProperty("outcome").GetString()=="CANCELLED_NO_EFFECT" &&
                body.GetProperty("originalMethod").GetString()=="POST" && body.GetProperty("originalPath").GetString()==command.Path),
            "PO_COMMAND_CONTENT_CONFLICT",409);
        return reply;
    }

    // 未登记只是本次快照的观察。只有原键锁、准备版本、创建键和终止记录均允许时才可再进入同一写入口。
    internal async Task<DirectObservation> ObserveDirect(DbTransaction transaction,Guid actor,DirectCommand command,
        Guid? preparation,Guid? creation,byte[] draft,CancellationToken ct)
    {
        BpUseScopeGate.RequireTransaction(db,transaction,serializable:true);
        var a=await AccessNow(ct,true);
        if(a.Actor.UserId!=actor || !a.Can("command.read")) throw Missing();
        await Lock("command",command.Key,ct);
        RfqReply? reply=null;
        if(await FindKey(command.Key,ct) is {} saved)
            reply=await DirectReplay(a,saved,command,ct);
        else if(preparation is {} id)
        {
            await Lock("preparation",id,ct);
            var row=await ReadPreparation(a,id,ct);
            Require(row.Body.AsSpan().SequenceEqual(draft) && row.CreationKey==creation && row.PoId==null &&
                row.State==(creation==null?"DRAFT":"VALIDATED") && row.Generation==(creation==null?1:2) &&
                command.Request.AsSpan().SequenceEqual(creation==null?
                    Canonical(new PreparationMutation(Version(row.VersionId))) :
                    Canonical(new PreparationExecution(Version(row.VersionId),row.SnapshotHash!))),"PO_REVISION_CONFLICT",409);
            if(creation is {} key) await ExcludeDirectOrder(key,ct);
        }
        else Require(creation==null && command.Path==Api+"preparations" && command.Request.AsSpan().SequenceEqual(draft),
            "GROUP_IDENTITY_CONFLICT",409);
        foreach(var final in a.FinalChecks) await final(ct);
        return new(reply,a.Until);
    }

    private async Task ExcludeDirectOrder(Guid creation,CancellationToken ct)
    {
        await Lock("creation",creation,ct);
        Require(!await Headers().AnyAsync(o=>o.CreationKey==creation,ct) && await FindStop(creation,ct)==null,
            "GROUP_EFFECT_NOT_EXCLUDED",409);
    }

    // 在外层事务内封闭准确的未登记步骤。已提交的准备或校验只重读原件，不覆盖原结果。
    internal async Task<DateTimeOffset> EndBeforeClaim(DbTransaction transaction,Guid actor,Guid end,Guid create,
        DirectCommand prepare,DirectCommand? validate,Guid? preparation,Guid? creation,string site,CancellationToken ct)
    {
        BpUseScopeGate.RequireTransaction(db,transaction,serializable:true);
        var a=await AccessNow(ct,true);
        if(actor!=a.Actor.UserId || !a.Can("command.read") || !a.Can("command.fence") || !a.Can("create.prepare") ||
            !a.CanWrite("Source") || !a.CanWrite("Commercial")) throw Missing();
        a.At(site);
        var keys=new[]{end,create,prepare.Key,validate?.Key}.OfType<Guid>().Order().ToArray();
        Require(keys.Distinct().Count()==keys.Length,"PO_COMMAND_CONTENT_CONFLICT",409);
        foreach(var id in keys) await Lock("command",id,ct);
        Require(await FindKey(end,ct)==null && await FindKey(create,ct)==null,"GROUP_EFFECT_NOT_EXCLUDED",409);
        var saved=await FindKey(prepare.Key,ct);
        if(saved!=null)
        {
            await DirectReplay(a,saved,prepare,ct);
            if(saved.OriginalKey==null)
            {
                Require(saved.Preparation.HasValue && (preparation==null || preparation==saved.Preparation),
                    "GROUP_IDENTITY_CONFLICT",409);
                preparation=saved.Preparation;
            }
            else Require(preparation==null && validate==null,"GROUP_IDENTITY_CONFLICT",409);
        }
        else Require(preparation==null && validate==null,"GROUP_EFFECT_NOT_EXCLUDED",409);
        var unresolved=saved==null?prepare:null;
        if(validate!=null)
        {
            var prior=await FindKey(validate.Key,ct);
            if(prior!=null) await DirectReplay(a,prior,validate,ct);
            else unresolved=validate;
        }
        if(preparation is {} prepared)
        {
            await Lock("preparation",prepared,ct);
            var row=await ReadPreparation(a,prepared,ct);
            Require(row.Site==site && row.PoId==null && row.Body.AsSpan().SequenceEqual(prepare.Request) &&
                (row.State=="DRAFT" && row.Generation==1 && row.CreationKey==null && creation==null ||
                 row.State=="VALIDATED" && row.Generation==2 && row.CreationKey.HasValue && unresolved==null &&
                    (creation==null || row.CreationKey==creation)),"GROUP_EFFECT_NOT_EXCLUDED",409);
            if(row.CreationKey is {} canonical) await ExcludeDirectOrder(canonical,ct);
        }
        else Require(creation==null,"GROUP_EFFECT_NOT_EXCLUDED",409);
        if(unresolved!=null)
        {
            await RequireWriteCatalog(db,ct);
            var fence=new FenceInput("POST",unresolved.Path,Hash(CommandInput("POST",unresolved.Path,unresolved.Request)));
            var input=CommandInput("POST",Api+$"commands/{unresolved.Key:D}/fence-unobserved",Canonical(fence));
            await StoreLocalFence(a,unresolved.Key,end,input,fence,site,null,preparation,ct);
        }
        foreach(var final in a.FinalChecks) await final(ct);
        return a.Until;
    }
}
