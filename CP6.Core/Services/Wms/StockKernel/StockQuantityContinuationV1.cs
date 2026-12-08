using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.RmaFormalStoreV1;

namespace CP6.Core.Services.Wms.StockKernel;

internal sealed record StockInboxPositionV1(string Owner,string Kind,string WireTarget,string Stream,long Epoch,long Sequence);
internal sealed record StockInboxApplicationV1(StockInboxPositionV1 Position,string Schema,JsonElement BusinessBody,
    FulfilmentRefV1 OriginalInbox,FulfilmentRefV1 Mapping,StockSourceCanonicalV1? ProvenAlias);
internal sealed record StockResolutionLegV1(Guid FactId,string Key,string Group,ReturnStockCodeV1 ReportedUnit,string ReportedCeiling,
    FulfilmentRangeV1 Selected,ReturnStockCodeV1 BaseUnit,string BaseQuantity,FulfilmentRefV1 Conversion,
    FulfilmentRefV1 Predecessor,string MappingKind,FulfilmentRefV1 Mapping,ReturnStockSpanV1[] Spans);
internal sealed record StockResolutionGroupV1(string Key,string Semantics,string[] Members);
internal sealed record StockResolutionV1(FulfilmentRefV1 Plan,Guid CaseId,string Kind,FulfilmentRefV1 Approval,
    FulfilmentRefV1? Closure,StockResolutionLegV1[] Legs,StockResolutionGroupV1[] Groups);
internal sealed record StockContinuationAuthorityV1(StockPostingScopeV1 Scope,ReturnStockScopeV1 Target,
    StockResolutionV1? Resolution,StockInboxApplicationV1? Inbox);

internal interface IStockContinuationSourceV1
{
    Task<StockContinuationAuthorityV1?> ReadAsync(CP6Context db,OperationsAccessV1 actor,FulfilmentRefV1 original,bool forUpdate,CancellationToken ct);
    Task<bool> CanReadResultAsync(CP6Context db,OperationsAccessV1 actor,StockPostingOriginalV1 original,CancellationToken ct);
    Task<StockPostingOriginalV1> ApplyAsync(CP6Context db,OperationsAccessV1 actor,StockContinuationAuthorityV1 admitted,CancellationToken ct);
    Task RequireFinalAsync(CP6Context db,OperationsAccessV1 actor,StockContinuationAuthorityV1 admitted,StockPostingOriginalV1 result,CancellationToken ct);
}

// 对账组与原收件均由各自 Owner 读取、加锁及应用。数量入口只准入同一连接的同一业务身份和完整原腿。
internal static class StockQuantityContinuationV1
{
    private static Exception Invalid()=>Error("STOCK_CONTINUATION_SOURCE_MISMATCH",409);
    private static bool IsProof(FulfilmentRefV1? reference)=>reference is { Digest.Length:64 } &&
        !string.IsNullOrWhiteSpace(reference.Owner) && !string.IsNullOrWhiteSpace(reference.Id) &&
        !string.IsNullOrWhiteSpace(reference.Version) && reference.Digest.All(c=>c is >= 'a' and <= 'f' or >= '0' and <= '9');

    internal static StockSourceCanonicalV1 InboxLocator(StockInboxPositionV1 position)
        => new(position.Owner, "inbox/" + Digest(position));

    internal static StockPostingSourceCutV1 Bind(CP6Context db,OperationsAccessV1 access,StockContinuationAuthorityV1 authority,
        FulfilmentRefV1 requested)
    {
        var scope=authority.Scope;
        if (!access.OwnsContext(db) || scope.Actor!=access.ActorId || scope.Tenant!=db.CurrentTenantId || scope.Environment==Guid.Empty ||
            scope.Mode is not ("REAL" or "DEMO") || db.Database.CurrentTransaction==null ||
            !ReferenceEquals(scope.Transaction,db.Database.CurrentTransaction) || !IsProof(requested) ||
            (authority.Resolution==null)==(authority.Inbox==null)) throw Invalid();
        var scopeDigest=Digest(new { scope.Environment,scope.Mode,authority.Target });
        if (authority.Inbox is {} inbox)
        {
            var position=inbox.Position;
            if (inbox.OriginalInbox!=requested || !IsProof(inbox.Mapping) || string.IsNullOrWhiteSpace(inbox.Schema) ||
                inbox.BusinessBody.ValueKind!=JsonValueKind.Object || position.Epoch<1 || position.Sequence<1 ||
                new[]{position.Owner,position.Kind,position.WireTarget,position.Stream}.Any(string.IsNullOrWhiteSpace)) throw Invalid();
            var canonical=InboxLocator(position);
            var business=StockPostingBusinessV1.Line(new { inbox.Schema,inbox.BusinessBody,position,inbox.Mapping });
            return new(canonical,inbox.ProvenAlias??canonical,"SOURCE_APPLICATION",inbox.Mapping,scopeDigest,business,[]);
        }
        var plan=authority.Resolution!;
        if (plan.Plan!=requested || plan.CaseId==Guid.Empty || !IsProof(plan.Approval) ||
            plan.Kind is not ("LINK_CONFIRMED_FACT" or "LINK_TO_EXISTING_POSTING" or "REVERSE_FALSE_FACT") ||
            plan.Kind is "LINK_CONFIRMED_FACT" or "REVERSE_FALSE_FACT" && !IsProof(plan.Closure) || plan.Legs.Length is 0 or >500 ||
            plan.Groups.Length==0 || plan.Groups.DistinctBy(g=>g.Key).Count()!=plan.Groups.Length ||
            plan.Legs.Select(l=>(l.FactId,l.Key)).Distinct().Count()!=plan.Legs.Length) throw Invalid();
        foreach(var leg in plan.Legs)
        {
            var start=StockDirectMoveValuesV1.Number(leg.Selected.From);
            var end=StockDirectMoveValuesV1.Number(leg.Selected.To);
            var amount=StockDirectMoveValuesV1.Number(leg.BaseQuantity,positive:true);
            if (leg.FactId==Guid.Empty || string.IsNullOrWhiteSpace(leg.Key) || end<=start ||
                end>StockDirectMoveValuesV1.Number(leg.ReportedCeiling,positive:true) ||
                !IsProof(leg.Predecessor) || !IsProof(leg.Mapping) || !IsProof(leg.Conversion) ||
                !plan.Groups.Any(g=>g.Key==leg.Group) ||
                leg.MappingKind!=(plan.Kind switch { "LINK_CONFIRMED_FACT"=>"ROOT_RANGES","LINK_TO_EXISTING_POSTING"=>"EXISTING_POSTING_LEGS",_=>"FALSE_OBSERVATION" }) ||
                (leg.Spans.Length==0)!=(plan.Kind=="REVERSE_FALSE_FACT") ||
                leg.Spans.Any(s=>s.RootId==Guid.Empty || StockDirectMoveValuesV1.Number(s.To)<=StockDirectMoveValuesV1.Number(s.From)) ||
                leg.Spans.Length!=0 && leg.Spans.Aggregate(System.Numerics.BigInteger.Zero,(sum,s)=>sum+StockDirectMoveValuesV1.Number(s.To)-StockDirectMoveValuesV1.Number(s.From))!=amount)
                throw Invalid();
            foreach(var root in leg.Spans.GroupBy(s=>s.RootId))
            {
                System.Numerics.BigInteger last=-1;
                foreach(var span in root.OrderBy(s=>StockDirectMoveValuesV1.Number(s.From)))
                {
                    if (StockDirectMoveValuesV1.Number(span.From)<last) throw Invalid();
                    last=StockDirectMoveValuesV1.Number(span.To);
                }
            }
        }
        foreach(var group in plan.Groups)
        {
            var legs=plan.Legs.Where(l=>l.Group==group.Key).ToArray();
            if (legs.Length==0 || !group.Members.ToHashSet(StringComparer.Ordinal).SetEquals(legs.Select(l=>l.Key)) ||
                group.Members.Length!=legs.Length || group.Semantics switch {
                    "PAIRED_MOVE"=>legs.Length!=2,"SINGLE_LEG"=>legs.Length!=1,"ATOMIC_MULTI_LEG"=>legs.Length<2,_=>true })
                throw Invalid();
            // 原申报单位可能不同；原效果组中各腿必须选择同一份额比例。
            var first=legs[0]; var total=StockDirectMoveValuesV1.Number(first.ReportedCeiling);
            foreach(var leg in legs)
            {
                var ceiling=StockDirectMoveValuesV1.Number(leg.ReportedCeiling);
                if (StockDirectMoveValuesV1.Number(first.Selected.From)*ceiling!=StockDirectMoveValuesV1.Number(leg.Selected.From)*total ||
                    StockDirectMoveValuesV1.Number(first.Selected.To)*ceiling!=StockDirectMoveValuesV1.Number(leg.Selected.To)*total) throw Invalid();
            }
        }
        var locator=StockQuantityActionV1.Resolution(plan.Plan);
        var semantic=StockPostingBusinessV1.Line(new { plan.CaseId,plan.Kind,plan.Approval,plan.Closure,
            legs=plan.Legs.OrderBy(l=>l.FactId).ThenBy(l=>l.Key,StringComparer.Ordinal),
            groups=plan.Groups.OrderBy(g=>g.Key,StringComparer.Ordinal).Select(g=>new {g.Key,g.Semantics,Members=g.Members.Order(StringComparer.Ordinal)}) });
        return new(locator,locator,"RECONCILIATION_APPLY",plan.Plan,scopeDigest,semantic,[],
            plan.Legs.SelectMany(l=>l.Spans).Select(s=>s.RootId).Distinct().ToArray());
    }

    internal static Task<StockPostingOriginalV1> ReadOriginal(CP6Context db,OperationsAccessV1 parent,IStockContinuationSourceV1 provider,
        FulfilmentRefV1 reference,CancellationToken ct)=>Resolve(db,parent,provider,reference,ct,readOnly:true);

    internal static Task<StockPostingOriginalV1> Apply(CP6Context db,OperationsAccessV1 parent,IStockContinuationSourceV1 provider,
        FulfilmentRefV1 reference,CancellationToken ct)=>Resolve(db,parent,provider,reference,ct,readOnly:false);

    private static async Task<StockPostingOriginalV1> Resolve(CP6Context db,OperationsAccessV1 parent,IStockContinuationSourceV1 provider,
        FulfilmentRefV1 reference,CancellationToken ct,bool readOnly)
    {
        var reader=await StockPostingDisclosureV1.StockReader(parent,ct);
        var definition=await provider.ReadAsync(db,reader,reference,false,ct) ?? throw StockBirthDisclosureV1.Hidden();
        var environment=await db.Database.SqlQueryRaw<Guid?>(
            """SELECT environment_id AS "Value" FROM cp6_scope_authorization_v1.environment WHERE singleton""").SingleOrDefaultAsync(ct);
        if (environment!=definition.Scope.Environment) throw StockBirthDisclosureV1.Hidden();
        var frozen=Bind(db,reader,definition,reference);
        async Task<bool> Visible(StockPostingOriginalV1 result,CancellationToken token)
        {
            if (!await provider.CanReadResultAsync(db,reader,result,token)) return false;
            reader.AtCommit(async final=>
            {
                if (!await provider.CanReadResultAsync(db,reader,result,final)) throw StockBirthDisclosureV1.Hidden();
            });
            return true;
        }
        var previous=await StockPostingSourceLedgerV1.Observe(db,frozen,Visible,ct);
        if (readOnly) return previous ?? throw StockBirthDisclosureV1.Hidden();
        if (previous!=null)
        {
            if (frozen.Canonical!=frozen.Transport)
                return (await StockPostingSourceLedgerV1.Hold(db,[frozen],Visible,ct)).Single().Original ?? throw Invalid();
            return previous;
        }
        var writer=await parent.ActionAsync(OperationsOwnerV1.Stock,frozen.WriteKind=="SOURCE_APPLICATION" ? "source.resume" : "reconciliation.apply",ct);
        var current=await provider.ReadAsync(db,writer,reference,true,ct) ?? throw Error("STOCK_SOURCE_UNAVAILABLE",422);
        var cut=Bind(db,writer,current,reference);
        if (cut.BusinessDigest!=frozen.BusinessDigest || cut.Canonical!=frozen.Canonical || cut.ScopeDigest!=frozen.ScopeDigest) throw Invalid();
        var holder=(await StockPostingSourceLedgerV1.Hold(db,[cut],Visible,ct)).Single();
        if (holder.Original!=null) return holder.Original;
        if (current.Inbox is { Position.Sequence: > 1 } incoming)
        {
            var predecessor = InboxLocator(incoming.Position with { Sequence = incoming.Position.Sequence - 1 });
            if (!await StockPostingSourceLedgerV1.HasCommittedApplication(db, predecessor, cut.ScopeDigest, ct))
                throw Error("STOCK_SOURCE_PREDECESSOR_UNKNOWN", 422);
        }
        foreach(var leg in current.Resolution?.Legs??[])
        {
            var start=StockRmaPostingV1.Number(leg.Selected.From); var end=StockRmaPostingV1.Number(leg.Selected.To);
            if (await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_stock_posting_v1.resolved_ranges WHERE tenant_id={db.CurrentTenantId}
                    AND fact_id={leg.FactId} AND line_key={leg.Key} AND range_from<{end} AND range_to>{start}) AS "Value"
                """).SingleAsync(ct)) throw Error("STOCK_RESOLUTION_RANGE_OCCUPIED",409);
        }
        var result=await provider.ApplyAsync(db,writer,current,ct);
        if (!await Visible(result,ct)) throw StockBirthDisclosureV1.Hidden();
        await holder.Record(result,ct);
        await holder.Enqueue("STOCK_CONTINUATION_APPLIED",result,Encode(new {reference,cut.Canonical,cut.WriteKind,cut.BusinessDigest,result}),ct);
        foreach(var leg in current.Resolution?.Legs??[])
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_stock_posting_v1.resolved_ranges(tenant_id,fact_id,line_key,range_from,range_to,unit_digest,
                    terminal_owner,terminal_id,body) VALUES({db.CurrentTenantId},{leg.FactId},{leg.Key},{StockRmaPostingV1.Number(leg.Selected.From)},
                    {StockRmaPostingV1.Number(leg.Selected.To)},{Digest(leg.ReportedUnit)},{result.Owner},{result.Id},{Encode(leg)})
                """,ct);
        writer.AtCommit(token=>provider.RequireFinalAsync(db,writer,current,result,token));
        return result;
    }
}
