using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Space;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Mes;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.QualityPolicyRules;

namespace CP6.Core.Services.Mes;

public sealed partial class QualityPolicyOwnerV1
{
    internal static async Task<bool> Registered(CP6Context context,QualityPolicyOwnerV1? policy,string workOrder,string? inspection,CancellationToken ct)
    {
        if (!await context.Database.SqlQueryRaw<bool>("""
            SELECT to_regnamespace('cp6_quality_policy_v1') IS NOT NULL AS "Value"
            """).SingleAsync(ct))
        {
            if (await context.Database.SqlQueryRaw<bool>("""
                SELECT EXISTS (SELECT FROM public."__EFMigrationsHistory" WHERE "MigrationId"='20261202162000_QualityPolicyLifecycleV1') AS "Value"
                """).SingleAsync(ct)) throw Error("QAP_ENROLLMENT_UNAVAILABLE",503);
            return false;
        }
        // 历史调用者未带环境时只查是否需要交回已登记 Owner；正常入口按服务端可信环境和证据模式发现。
        var realm=policy?.InspectionRealm();
        return await context.Database.SqlQuery<bool>($"""
            SELECT cp6_quality_policy_v1.inspection_registered({context.CurrentTenantId},{realm?.Environment}::uuid,
                {realm?.Mode}::text,{workOrder},{inspection}) AS "Value"
            """).SingleAsync(ct);
    }
    private (Guid Environment,string Mode)? InspectionRealm() =>
        fence.HasDeploymentEnvironment && runtime.EvidenceMode is "REAL" or "DEMO" ? (fence.EnvironmentId,runtime.EvidenceMode) : null;

    internal sealed record Enlisted(Guid WorkOrderId,long Revision,QualityInspectionSourceV1 Source,QualityPolicyResolutionV1 Resolution,
        QualityTaskContextV1? TaskContext);

    private static async Task<(OperationsAccessV1 Quality,OperationsAccessV1 Mes,WorkOrder Order)> ReadInspectionOrder(
        OperationsAccessV1 access, string number, CancellationToken ct)
    {
        try
        {
            var qa = await access.SourceAsync(OperationsOwnerV1.Quality,ct);
            var mes = await access.SourceAsync(OperationsOwnerV1.Mes,ct);
            await qa.RequireWorkOrder(number,false,ct);
            var order = await mes.WorkOrders().SingleOrDefaultAsync(w=>w.WorkOrderNo==number,ct) ?? throw Hidden();
            return (qa,mes,order);
        }
        catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404) { throw Hidden(); }
        catch (ScopeAuthorizationExceptionV1 e) when (e.Status is 403 or 404) { throw Hidden(); }
    }

    // 已登记工单的来源 Owner 在自己的事务中绑定原映射，数据库沿用原签发方的 INSERT 权限。
    internal async Task<long> RegisterInspectionMappingAsync(CP6Context transaction, OperationsAccessV1 caller,
        string workOrder, long expectedSource, QualityMapOriginV1 origin, string partKey, CancellationToken ct)
    {
        RequireParticipant(transaction,caller);
        var lease = await fence.AcquireAsync(ct);
        caller.AtCommit(t => fence.ValidateAsync(lease,t));
        await EngineeringBaselineSourceFenceV1.Begin(db,ct);
        var (reader,_,order) = await ReadInspectionOrder(caller,workOrder,ct);
        var held = await HoldSourceMapping(reader,origin.Source,origin.Control,partKey,ct);
        var store = Store();
        var row = await store.InspectionSource(order.Id,ct);
        if (row?.Active != true) throw Error("QAP_SOURCE_UNAVAILABLE");
        var previous = QualityPolicyStoreV1.Decode<QualityInspectionSourceV1>(row.Body,row.Digest);
        var map = held.Mapping with { Origin=origin };
        if (previous.WorkOrderNo != workOrder || previous.Domain.Owner != map.Domain.Owner || previous.Domain.Id != map.Domain.Id ||
            !SameAxes(previous.Binding,held.SourceCut.Population.Binding)) throw Error("QAP_SOURCE_MISMATCH");
        await ReadInspectionIdentity(reader,previous,true,ct);
        await ReadMapEvidence(reader,map,ct);
        var population = held.SourceCut.Population;
        _ = QualityEffectCoordinatesV1.Population(population,map,await Converter(reader,map,ct));
        await ReadPopulationEvidence(reader,store,population.Domain,population.Lot,population.MemberSet,population.Members,ct);
        var next = previous with {EffectMapping=map,Binding=population.Binding,OccurredAt=population.OccurredAt,
            Domain=population.Domain,Ranges=population.Ranges,PopulationQuantity=population.PopulationQuantity,UnitKind=population.UnitKind,
            MemberSet=population.MemberSet,Members=population.Members,Membership=population.Membership,Lot=population.Lot,
            RequiresReleaseUse=population.RequiresReleaseUse};
        var body = EngineeringProductStoreV1.Encode(next);
        var digest = MainOwnerOperationJournalV1.Digest(body);
        await store.Lock(true,ct);
        var current = await store.InspectionSource(order.Id,ct) ?? throw Error("QAP_SOURCE_UNAVAILABLE");
        if (current.Active && current.Digest == digest) return current.Revision;
        if (!current.Active || current.Revision != expectedSource || current.Digest != row.Digest) throw Error("EXPECTED_MISMATCH",409);
        var revision = checked(expectedSource+1);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_quality_policy_v1.inspection_sources(tenant_id,environment_id,mode,work_order_id,revision,active,body,digest)
            VALUES({db.CurrentTenantId},{fence.EnvironmentId},{runtime.EvidenceMode},{order.Id},{revision},true,{body},{digest})
            """,ct);
        return revision;
    }

    internal async Task<Enlisted> Enlist(CP6Context context,OperationsAccessV1 access,string workOrder,CancellationToken ct,
        string? expectedTaskContext = null)
    {
        if (!ReferenceEquals(db,context) || !owner.Owns(db) || !fence.Owns(db) || !specifications.Owns(db) || !baselines.Owns(db) ||
            db.Database.CurrentTransaction == null) throw Error("QUALITY_POLICY_CONTEXT_UNAVAILABLE",503);
        var lease = await fence.AcquireAsync(ct);
        access.AtCommit(t => fence.ValidateAsync(lease,t));
        await EngineeringBaselineSourceFenceV1.Begin(db,ct);
        var (reader,_,order) = await ReadInspectionOrder(access,workOrder,ct);
        var store = Store();
        var row = await store.InspectionSource(order.Id,ct);
        if (row?.Active != true) throw Error("QAP_SOURCE_UNAVAILABLE");
        var source = QualityPolicyStoreV1.Decode<QualityInspectionSourceV1>(row.Body,row.Digest);
        var binding = source.Binding;
        if (source.WorkOrderNo != workOrder || source.Mapping == null || binding?.Scope == null || !ValidEvidence(source.Domain) ||
            source.OccurredAt == default || !ValidEvidence(source.MemberSet) || source.UnitKind is not ("DISCRETE" or "CONTINUOUS") ||
            source.Members == null || Quantity(source.PopulationQuantity) <= 0 || Ranges(source.Ranges).Sum(r => r.To-r.From) != Quantity(source.PopulationQuantity))
            throw Error("QAP_SOURCE_UNAVAILABLE");
        if ((binding.Scope.Stage,source.InspectionType) is not (("IQC",1) or ("IPQC",2) or ("FQC",3) or ("TRIAL_INSPECTION",3)) ||
            binding.Scope.Stage == "IPQC" && (binding.Scope.Operation == null || string.IsNullOrEmpty(source.ProcessCd)))
            throw Error("QAP_SOURCE_MISMATCH");
        var (product,site) = await ReadInspectionIdentity(access,source,true,ct);
        if (product.ProductCode != order.ProductCd || !site.Enabled || site.Reference != binding.Scope.Site ||
            site.Code != order.BaseCd || binding.Scope.Operation is { } op && !await db.WorkOrderProcesses.AsNoTracking().AnyAsync(p =>
                p.Id == op && p.WorkOrderNo == workOrder && p.ProcessCd == source.ProcessCd && !p.IsDeleted,ct))
            throw Error("QAP_SOURCE_MISMATCH");
        var population = new QualityPopulationV1(binding,source.OccurredAt,source.PopulationQuantity,source.Domain,source.Ranges,
            source.UnitKind,source.MemberSet,source.Members,source.Lot,source.RequiresReleaseUse,source.Membership);
        QualityTaskContextV1? taskContext = null;
        QualityPolicyResolutionV1 result;
        if (source.EffectMapping is { } map)
        {
            if (map.Origin is { } origin)
            {
                var held = await HoldSourceMapping(reader,origin.Source,origin.Control,map.PartKey,ct);
                if (Digest(held.Mapping with {Origin=origin}) != Digest(map) || Digest(held.SourceCut.Population) != Digest(population))
                    throw Error("EXPECTED_MISMATCH",409);
            }
            var mapped = await MappedResolution(reader,population,map,[new("0",map.LocalExtent)],expectedTaskContext,
                expectedTaskContext != null,ct);
            result = mapped.Resolution;
            taskContext = mapped.Context;
        }
        else
        {
            if (expectedTaskContext != null) throw Error("EXPECTED_MISMATCH",409);
            result = await ResolveCurrent(reader,store,population,ct);
        }
        if (await store.InspectionSource(order.Id,ct) is not { } head ||
            head.Revision != row.Revision || head.Digest != row.Digest) throw Error("EXPECTED_MISMATCH",409);
        access.AtCommit(async t =>
        {
            var current=await store.InspectionSource(order.Id,t);
            if (current?.Active != true || current.Revision != row.Revision || current.Digest != row.Digest)
                throw Error("EXPECTED_MISMATCH",409);
        });
        return new(order.Id,row.Revision,source,result,taskContext);
    }

    private async Task<(CommercialProductIdentityV1 Product,EngineeringSiteChoiceV1 Site)> ReadInspectionIdentity(
        OperationsAccessV1 access, QualityInspectionSourceV1 source, bool current, CancellationToken ct)
    {
        var mapping = await EngineeringProductMappingService.ReadUsageAsync(db,access,source.Mapping,current,ct);
        var scope = source.Binding.Scope;
        if (mapping.Candidate.EngineeringRef != scope.Product || mapping.Candidate.SiteRef != scope.Site ||
            mapping.Candidate.BusinessRef is not { } business) throw current ? Error("QAP_SOURCE_MISMATCH") : Hidden();
        var product = await CommercialProductIdentityReader.ReadOwnedAsync(db,await access.SourceAsync(OperationsOwnerV1.Product,ct),
            business.Id,current ? null : EngineeringProductValuesV1.Revision(business.Version),ct);
        if (product.Reference != business) throw current ? Error("QAP_SOURCE_MISMATCH") : Hidden();
        var site = await PhysicalSiteIdentityReaderV1.ReadOwnedAsync(db,await access.SourceAsync(OperationsOwnerV1.PhysicalSite,ct),
            scope.Site.Id,ct,current ? null : EngineeringProductValuesV1.Revision(scope.Site.Version));
        if (!current && site.Reference != scope.Site) throw Hidden();
        return (product,site);
    }

    // 此参加者只持外层锁；来源适配器由部署注册，调用者不能提交自填总体。
    internal async Task<QualityPolicyResolutionV1> EnlistSourceAsync(CP6Context transaction,OperationsAccessV1 caller,
        EngineeringSourceRefV1 source,EngineeringSourceRefV1 expectedControl,CancellationToken ct)
    {
        if (!ReferenceEquals(db,transaction) || db.Database.CurrentTransaction == null || !owner.Owns(db) || !fence.Owns(db) ||
            !ValidEvidence(source) || !ValidEvidence(expectedControl)) throw Error("QUALITY_POLICY_CONTEXT_UNAVAILABLE",503);
        var registered = populations.Where(p => p.SourceOwner == source.Owner).Take(2).ToArray();
        if (registered.Length != 1) throw Error("OWNER_PROTOCOL_NOT_READY");
        var lease = await fence.AcquireAsync(ct);
        caller.AtCommit(t => fence.ValidateAsync(lease,t));
        await EngineeringBaselineSourceFenceV1.Begin(db,ct);
        var cut = await registered[0].ReadAuthorizedCurrentAsync(db,caller.ActorId,fence.EnvironmentId,runtime.EvidenceMode,source,ct);
        if (cut == null || cut.Source != source || cut.TenantId != db.CurrentTenantId || cut.EnvironmentId != fence.EnvironmentId ||
            cut.Mode != runtime.EvidenceMode || cut.Control != expectedControl) throw Error("QAP_SOURCE_UNAVAILABLE");
        var original=Digest(cut.Population);
        caller.AtCommit(async t =>
        {
            var current=await registered[0].ReadAuthorizedCurrentAsync(db,caller.ActorId,fence.EnvironmentId,runtime.EvidenceMode,source,t);
            if (current == null || current.Source != source || current.Control != expectedControl || current.TenantId != cut.TenantId ||
                current.EnvironmentId != cut.EnvironmentId || current.Mode != cut.Mode || Digest(current.Population) != original)
                throw Error("EXPECTED_MISMATCH",409);
        });
        var reader = await caller.SourceAsync(OperationsOwnerV1.Quality,ct);
        return await ResolveCurrent(reader,Store(),cut.Population,ct);
    }

    private async Task<QualityPolicyResolutionV1> ResolveCurrent(OperationsAccessV1 reader,QualityPolicyStoreV1 store,
        QualityPopulationV1 source,CancellationToken ct, bool planned = false)
    {
        var catalog = await store.Catalog(ct);
        QualityPolicyResolutionV1 Unknown(string reason) => new("UNKNOWN",reason,catalog,null,null,null,[]);
        if (source.Binding.DispatchId == null && (source.RequiresReleaseUse == true ||
            source.Binding.Baseline != null && source.RequiresReleaseUse == null))
            return Unknown("PURPOSE_UNPROVEN");
        if (source.UnitKind=="DISCRETE" && !CompleteMembers(source)) return Unknown("INCOMPLETE_POPULATION");
        await ReadPopulationEvidence(reader,store,source.Domain,source.Lot,source.MemberSet,source.Members,ct);
        try { await Requirements(reader,store,source.Binding,true,ct); }
        catch (OrderPriceCorrectionException e) when (e.Status is 412 or 422) { return Unknown(e.Message); }
        var candidates = new List<(QualityPolicyViewV1 View,QualityPopulationV1 Population)>();
        var uncertainUnit = false;
        foreach (var entry in await store.Heads().Where(r => r.Kind == "POLICY" && r.State == "ACTIVE").ToArrayAsync(ct))
        {
            var view = QualityPolicyStoreV1.View(entry,catalog);
            foreach (var b in view.Original.Input.Bindings)
            {
                if (!SameAxes(b,source.Binding) || source.OccurredAt < b.Scope.From || source.OccurredAt >= b.Scope.Until) continue;
                QualityPopulationV1 mapped;
                try { mapped=await InUnit(reader,source,b.Scope.PopulationUnit,ct); }
                catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404 or 412 or 422) { uncertainUnit=true;continue; }
                if (Matches(b,mapped)) { candidates.Add((view,mapped)); break; }
            }
        }
        var result = uncertainUnit ? Unknown("INCOMPLETE_RULE_SET") : await ResolvePolicies(reader,store,candidates,catalog,ct);
        await ReadSamplingEvidence(reader,store,result,ct);
        if (!planned) await HoldCatalog(reader,store,catalog,ct);
        return result;
    }

    private static async Task HoldCatalog(OperationsAccessV1 reader,QualityPolicyStoreV1 store,long catalog,CancellationToken ct)
    {
        await store.Lock(false,ct);
        if (await store.Catalog(ct) != catalog) throw Error("EXPECTED_MISMATCH",409);
        reader.AtCommit(async t =>
        {
            if (await store.Catalog(t)!=catalog) throw Error("EXPECTED_MISMATCH",409);
        });
    }

    private async Task<QualityPopulationV1> InUnit(OperationsAccessV1 access,QualityPopulationV1 p,UomProfileRefV1 target,CancellationToken ct)
    {
        var origin = p.Binding.Scope.PopulationUnit;
        if (origin == target) return p;
        var a = await access.SourceAsync(OperationsOwnerV1.UomProfile,ct);
        var units = new UomProfileStoreV1(db); await units.Fence(false,ct);
        var from = await UomProfileOwnerV1.CurrentExact(a,units,origin,ct);
        var to = await UomProfileOwnerV1.CurrentExact(a,units,target,ct);
        if (await UomProfileOwnerV1.CurrentBase(a,units,from,ct) != await UomProfileOwnerV1.CurrentBase(a,units,to,ct))
            throw Error("UNIT_NOT_EXACT");
        string Convert(string x)
        {
            var value = UomProfileValuesV1.ConvertExact(x,from.Profile,to.Profile);
            if (value.Contains('.')) value=value.TrimEnd('0').TrimEnd('.');
            _ = Quantity(value); return value;
        }
        QualityRangeV1 Range(QualityRangeV1 r) => new(Convert(r.From),Convert(r.To));
        return p with { Binding=p.Binding with {Scope=p.Binding.Scope with {PopulationUnit=target}},
            PopulationQuantity=Convert(p.PopulationQuantity),Ranges=p.Ranges.Select(Range).ToArray(),
            Members=p.Members.Select(m=>m with {Range=Range(m.Range)}).ToArray() };
    }

    private async Task<QualityPolicyResolutionV1> ResolvePolicies(OperationsAccessV1 access,QualityPolicyStoreV1 store,
        List<(QualityPolicyViewV1 View,QualityPopulationV1 Population)> candidates,long catalog,CancellationToken ct)
    {
        QualityPolicyResolutionV1 Unknown(string code) => new("UNKNOWN",code,catalog,null,null,null,[]);
        if (candidates.Count == 0) return Unknown("NO_RULE");
        foreach (var candidate in candidates)
        {
            try { await Read(access,store,candidate.View.Reference.Id,candidate.View.Reference.Version,null,ct); }
            catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404 && !access.ObservesStockQuality(db, fence))
            { return Unknown("INCOMPLETE_RULE_SET"); }
        }
        if (candidates.Count != 1) return Unknown("CONFLICT");
        var (selected,source) = candidates[0];
        var input = selected.Original.Input;
        try
        {
            var matching = input.Bindings.Where(b => b.Specification == source.Binding.Specification &&
                b.SpecificationControl == source.Binding.SpecificationControl && b.DispatchId == source.Binding.DispatchId &&
                b.UseAuthorization == source.Binding.UseAuthorization && Matches(b,source)).ToArray();
            if (matching.Length == 0) return Unknown("QUALITY_REQUIREMENTS_INCOMPLETE");
            if (!matching.Any(b => b.Scope.From <= clock.GetUtcNow() && clock.GetUtcNow() < b.Scope.Until)) return Unknown("EXPIRED");
            await Qualify(access,store,"POLICY",input,ct);
            access.AtCommit(t =>
            {
                var now=clock.GetUtcNow();
                if (!matching.Any(b => b.Scope.From <= now && now < b.Scope.Until)) throw Error("EXPIRED");
                return Task.CompletedTask;
            });
            if (input.Mode != "REQUIRED") return new(input.Mode,null,catalog,selected.Reference,null,input.Ground,[]);
            var plan = await Linked(access,store,input.Plan!,"PLAN",ct);
            var rules = plan.Original.Input.Characteristics!;
            return new("REQUIRED",null,catalog,selected.Reference,input.Plan,null,rules,SampleConfirmed(source,plan.Reference,rules));
        }
        catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404 && !access.ObservesStockQuality(db, fence))
        { return Unknown("INCOMPLETE_RULE_SET"); }
        catch (OrderPriceCorrectionException e) when (e.Status is 412 or 422) { return Unknown(e.Message); }
    }

    private static string MemberOrder(string id) => Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(id));

    // 原始坐标按成员标识稳定排序；在单位转换和取子范围之前验证签发方给出的整套成员摘要。
    internal static QualityMembershipV1 Membership(QualityMemberV1[] members) => new(members.LongLength,
        Digest(members.OrderBy(m=>MemberOrder(m.MemberId),StringComparer.Ordinal)
            .Select(m=>new {memberId=m.MemberId,range=m.Range,memberEvidenceRef=m.Evidence}).ToArray()));
    private static bool CompleteMembers(QualityPopulationV1 p) => p.Members!=null &&
        p.Members.All(m=>m!=null && !string.IsNullOrWhiteSpace(m.MemberId) && m.Range!=null && ValidEvidence(m.Evidence)) &&
        p.Membership?.CompleteCount==p.Members.LongLength && p.Membership==Membership(p.Members);

    internal static QualitySamplingInstructionV1[] Sample(QualityPopulationV1 source,QualityPolicyRefV1 plan,QualityCharacteristicV1[] rules)
    {
        if (source.UnitKind=="DISCRETE" && !CompleteMembers(source)) throw Error("INCOMPLETE_POPULATION");
        return SampleConfirmed(source,plan,rules);
    }

    private static QualityMemberV1[] PopulationMembers(QualityPopulationV1 source)
    {
        var extent = Ranges(source.Ranges);
        var members = source.Members;
        if (source.UnitKind is not ("DISCRETE" or "CONTINUOUS") || members == null ||
            extent.Sum(r => r.To-r.From) != Quantity(source.PopulationQuantity)) throw Error("INCOMPLETE_POPULATION");
        if (source.UnitKind == "DISCRETE")
        {
            if (extent.Any(r => decimal.Truncate(r.From) != r.From || decimal.Truncate(r.To) != r.To))
                throw Error("UNIT_NOT_EXACT");
            if (members.Any(m => m?.Range == null || string.IsNullOrWhiteSpace(m.MemberId) || !ValidEvidence(m.Evidence)) ||
                members.DistinctBy(m => m.MemberId,StringComparer.Ordinal).Count() != members.Length)
                throw Error("MEMBER_SET_INCOMPLETE");
            foreach (var m in members)
            {
                var from = Quantity(m.Range.From);
                if (decimal.Truncate(from) != from) throw Error("UNIT_NOT_EXACT");
                if (Quantity(m.Range.To)-from != 1) throw Error("MEMBER_SET_INCOMPLETE");
            }
            members = members.Where(m => extent.Any(r => Quantity(m.Range.From)>=r.From && Quantity(m.Range.To)<=r.To)).ToArray();
            if (members.Length != Quantity(source.PopulationQuantity) || !Ranges(members.Select(m => m.Range).ToArray()).SequenceEqual(extent))
                throw Error("MEMBER_SET_INCOMPLETE");
        }
        return members;
    }

    private static QualitySamplingInstructionV1[] SampleConfirmed(QualityPopulationV1 source,QualityPolicyRefV1 plan,QualityCharacteristicV1[] rules)
    {
        var members=PopulationMembers(source);
        var extent=Ranges(source.Ranges);
        var result = new List<QualitySamplingInstructionV1>();
        foreach (var rule in rules)
        {
            if (rule.Kind == "MEASUREMENT_POINTS")
            { result.Add(new(rule.RequirementId,rule.Kind,null,null,[],rule.PointTemplate)); continue; }
            if (source.UnitKind != "DISCRETE") throw Error("UNSUPPORTED_PLAN");
            if (rule.Kind == "FULL_COUNT")
            { result.Add(new(rule.RequirementId,rule.Kind,members.Length,null,members.OrderBy(m => Quantity(m.Range.From)).ToArray(),null,
                MemberSet:source.MemberSet,CompletePopulationCount:members.Length)); continue; }
            var band = rule.Bands.SingleOrDefault(b => b.MinimumPopulation <= members.Length && members.Length <= b.MaximumPopulation)
                ?? throw Error("PLAN_COVERAGE_GAP");
            var seed = Digest(new { schema="QAP-SEED-1",domainRef=source.Domain,memberSetRef=source.MemberSet,planRef=plan,
                requirementId=rule.RequirementId,scopeRanges=extent.Select(r => new QualityRangeV1(
                    r.From.ToString("0.########",System.Globalization.CultureInfo.InvariantCulture),
                    r.To.ToString("0.########",System.Globalization.CultureInfo.InvariantCulture))).ToArray() });
            var selected=members.Select(m=>new {Member=m,Rank=Digest(new {seed,memberId=m.MemberId,memberEvidenceRef=m.Evidence})})
                .OrderBy(x=>x.Rank,StringComparer.Ordinal).ThenBy(x=>MemberOrder(x.Member.MemberId),StringComparer.Ordinal)
                .Take(checked((int)band.SampleCount)).ToArray();
            result.Add(new(rule.RequirementId,rule.Kind,band.SampleCount,seed,selected.Select(x=>x.Member).ToArray(),null,
                MemberSet:source.MemberSet,CompletePopulationCount:members.Length,RankHashes:selected.Select(x=>x.Rank).ToArray()));
        }
        return result.ToArray();
    }

    public Task<QualityPolicyInspectionPreviewV1> PreviewAsync(string workOrder,Guid? hint,CancellationToken ct) =>
        Run(false,async (a,s,t) =>
        {
            var ticket = await Enlist(db,a,workOrder,t);
            // hint 仅是客户端原先看到的候选，不能改变全目录判定。
            return new QualityPolicyInspectionPreviewV1(ticket.WorkOrderId,ticket.Revision,ticket.Resolution,ticket.TaskContext);
        },ct);

    private const string InspectionContract = "Main.Mes.QualityInspection.Policy.v1";
    private string InspectionJournal(Guid actor) => $"{InspectionContract}/{fence.EnvironmentId:D}/{runtime.EvidenceMode}/{actor:D}";
    internal async Task<QualityPolicyInspectionReceiptV1?> OriginalInspection(OperationsAccessV1 a,string workOrder,Guid operation,
        byte[]? input,CancellationToken ct)
    {
        var lease = await fence.AcquireAsync(ct);
        a.AtCommit(t => fence.ValidateAsync(lease,t));
        await EngineeringBaselineSourceFenceV1.Begin(db,ct);
        var (qa,mes,order) = await ReadInspectionOrder(a,workOrder,ct);
        var store = Store();
        var journal = new MainOwnerOperationJournalV1(db);
        var subject = InspectionJournal(a.ActorId);
        // 只遍历当前主体在可读工单上的采用原件。先过普通读门再选键，两个否定查询经过相同的历史范围。
        foreach (var key in await store.InspectionOperationKeys(order.Id,subject,a.ActorId,ct))
        {
            var original = await journal.Read(subject,key,ct);
            if (original == null || original.Actor != a.ActorId || original.Contract != InspectionContract || original.State != "COMMITTED") continue;
            var receipt = System.Text.Json.JsonSerializer.Deserialize<QualityPolicyInspectionReceiptV1>(original.Result) ?? throw Error("QAP_ORIGINAL_UNAVAILABLE",503);
            if (receipt.OperationId != key || receipt.WorkOrderId != order.Id || !original.Objects.SequenceEqual([order.Id]))
                throw Error("QAP_ORIGINAL_UNAVAILABLE",503);
            try
            {
                await qa.RequireQualityInspection(receipt.InspectionNo,mes,ct);
                await RequireInspectionReceiptSources(qa,store,receipt,ct);
            }
            catch (OrderPriceCorrectionException e) when (OriginalNotVisible(e)) { continue; }
            catch (ScopeAuthorizationExceptionV1 e) when (e.Status is 403 or 404) { continue; }
            catch (OrderPriceCorrectionException e) when (key!=operation && e.Status==503)
            { continue; } // 其它历史回执的专业提供者暂时不可用，不阻断本次原件。
            if (key!=operation) continue;
            if (input != null && !MainOwnerOperationJournalV1.Matches(original,input)) throw Error("SAME_KEY_DIFFERENT_PAYLOAD",409);
            return receipt;
        }
        // 写入口须保留已占用的原键，包括被隐藏的原件和其它工单上的同键。
        if (input != null && await journal.Read(subject,operation,ct) != null) throw Hidden();
        return null;
    }

    private async Task RequireInspectionReceiptSources(OperationsAccessV1 reader, QualityPolicyStoreV1 store,
        QualityPolicyInspectionReceiptV1 receipt, CancellationToken ct)
    {
        var result = receipt.Resolution;
        var policy = result.Policy ?? throw Error("QAP_ORIGINAL_UNAVAILABLE",503);
        var row = await store.InspectionSource(receipt.WorkOrderId, receipt.SourceRevision, ct) ?? throw Hidden();
        var source = QualityPolicyStoreV1.Decode<QualityInspectionSourceV1>(row.Body, row.Digest);
        await ReadInspectionIdentity(reader,source,false,ct);
        await ReadPopulationEvidence(reader,store,source.Domain,source.Lot,source.MemberSet,source.Members,ct);
        foreach (var reference in new[] { result.Plan, result.Ground, policy }.OfType<QualityPolicyRefV1>())
        {
            var view = await Read(reader, store, reference.Id, reference.Version, reference.Revision, ct);
            if (view.Reference != reference) throw Hidden();
        }

        await Requirements(reader, store, source.Binding, false, ct);
        await ReadSamplingEvidence(reader,store,result,ct);
        if (receipt.TaskContext is { } task) await ReadTaskEvidence(reader, task, ct);
    }

    public Task<QualityPolicyInspectionReceiptV1> InspectionOperationAsync(string workOrder,Guid operation,CancellationToken ct) =>
        Run(false,async(a,s,t) => await OriginalInspection(a,workOrder,operation,null,t) ?? throw Hidden(),ct);

    internal async Task<QualityPolicyInspectionReceiptV1> Record(OperationsAccessV1 access,Enlisted ticket,Guid operation,
        string number,byte[] input,CancellationToken ct,string? submittedContext = null)
    {
        var id = await db.QualityInspections.AsNoTracking().Where(i => i.InspectionNo == number && !i.IsDeleted).Select(i => i.Id).SingleAsync(ct);
        var receipt = new QualityPolicyInspectionReceiptV1(operation,number,ticket.WorkOrderId,ticket.Revision,ticket.Resolution,ticket.TaskContext,submittedContext);
        await Store().Adopt(operation,id,number,ticket.WorkOrderId,ticket.Revision,ticket.Resolution,access.ActorId,ct);
        await new MainOwnerOperationJournalV1(db).Store(InspectionJournal(access.ActorId),InspectionContract,operation,access.ActorId,input,
            receipt,[ticket.WorkOrderId],new { number,ticket.WorkOrderId,ticket.Revision,ticket.Resolution.Policy },ct);
        return receipt;
    }
}
