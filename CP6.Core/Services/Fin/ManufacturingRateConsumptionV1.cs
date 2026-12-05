using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Entity.DomainModels.Mes;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.ManufacturingFinanceScopeV1;

namespace CP6.Core.Services.Fin;

internal sealed class ManufacturingRateConsumptionV1(CP6Context db, CostPolicySourcesV1? policySources = null)
{
    internal sealed record Selection(Guid LedgerId, DateTime Date, string Currency, IQueryable<ExecutionRate> Rates,
        CostCollectionBasisV1.RateUseV1[] Evidence, Guid? CenterId,
        Dictionary<Guid, ManufacturingCenterUseV1.Attribution> ManagedCenters,
        Dictionary<Guid, CostCollectionBasisV1.RateUseV1> RatesByStep,
        Dictionary<Guid, ManufacturingRateOccurrenceV1.Hours[]> Occurrences,
        Dictionary<Guid, ManufacturingCenterUseV1.Attribution> OccurrenceCenters);

    internal async Task<Selection> SelectAsync(WorkOrder order, IQueryable<WorkOrderProcess> steps, int stepCount,
        LedgerRow ledger, ManufacturingRateReadGateV1 readGate, CancellationToken ct, string requestedClass = "ACTUAL",
        OperationsAccessV1? occurrenceAccess = null)
    {
        var route = await (from step in steps
            join center in readGate.Centers on step.WgCd equals center.WgCd
            join profile in db.ProductProcesses.AsNoTracking().Where(profile => profile.ProductCd == order.ProductCd && !profile.IsDeleted)
                on new { step.ProcessCd, step.TaskCd } equals new { profile.ProcessCd, profile.TaskCd } into profiles
            from profile in profiles.DefaultIfEmpty()
            select new { Step = step, Code = center.WgCd, WorkCenterId = center.Id, OperationId = (Guid?)profile.Id,
                OperationVersion = profile.RowVersion }).ToArrayAsync(ct);
        if (route.Select(row => row.Step.Id).Distinct().Count() != stepCount)
            throw ManufacturingRateReadGateV1.MissingRate();
        if (route.Length != stepCount || route.Any(row => !row.OperationId.HasValue))
            throw Error("OPERATION_PROFILE_UNAVAILABLE", 409);

        var day = ledger.BusinessDate;
        var centers = route.Select(row => row.WorkCenterId).Distinct().ToArray();
        var operations = route.Select(row => row.OperationId!.Value).Distinct().ToArray();
        var candidates = await db.Database.SqlQuery<PublishedRate>($"""
            SELECT r.id AS "RateId",r.work_center_id AS "WorkCenterId",r.operation_id AS "OperationId",
                r.center_id AS "CenterId",r.center_version_id AS "CenterVersionId",r.policy_version_id AS "PolicyVersionId",
                r.basis_id AS "BasisId",r.maker AS "Maker",(v.submission_id IS NOT NULL) AS "ManagedCenter",
                r.work_center_source::text AS "WorkCenterSourceJson",r.operation_source_version AS "OperationSourceVersion",
                r.labor_rate AS "LaborRate",r.overhead_rate AS "OverheadRate",r.valid_from AS "From",r.to_exclusive AS "ToExclusive",
                t.valid_from AS "SegmentFrom",t.to_exclusive AS "SegmentTo",h.revision AS "TimelineRevision",
                ctl.revision AS "ControlRevision",p.rate_date_basis='ACTUAL_INTERVAL_SEGMENTS' AS "UsesOccurrence",
                (daterange(t.valid_from,t.to_exclusive,'[)') @> {day}) AS "AtBusinessDate",
                (r.state='RELEASED' AND p.enabled AND b.enabled AND (v.operation_id IS NULL OR v.operation_id=r.operation_id)
                 AND p.currency={ledger.Currency}
                 AND (h.managed_rate_id IS NULL OR ctl.state='ACTIVE')
                 AND CASE WHEN p.rate_date_basis='ACTUAL_INTERVAL_SEGMENTS' AND {requestedClass == "ACTUAL"} THEN
                    v.effective_dates @> daterange(t.valid_from,t.to_exclusive,'[)')
                    AND daterange(p.valid_from,p.to_exclusive,'[)') @> daterange(t.valid_from,t.to_exclusive,'[)')
                    AND daterange(b.valid_from,b.to_exclusive,'[)') @> daterange(t.valid_from,t.to_exclusive,'[)')
                 ELSE v.effective_dates @> {day} AND daterange(p.valid_from,p.to_exclusive,'[)') @> {day}
                    AND daterange(b.valid_from,b.to_exclusive,'[)') @> {day} END
                 AND NOT EXISTS(SELECT 1 FROM cp6_fin_mfg_v1.center_calendar alternate
                     WHERE alternate.tenant_id=v.tenant_id AND alternate.ledger_id=v.ledger_id AND alternate.root_id=v.root_id
                       AND alternate.version_id<>v.version_id AND alternate.enabled
                       AND CASE WHEN p.rate_date_basis='ACTUAL_INTERVAL_SEGMENTS' AND {requestedClass == "ACTUAL"} THEN
                           alternate.effective_dates && datemultirange(daterange(t.valid_from,t.to_exclusive,'[)'))
                       ELSE alternate.effective_dates @> {day} END)) AS "Eligible",
                (p.currency_scale=2 AND p.rounding='HALF_UP'
                 AND p.valuation='STANDARD_OUTPUT_WITH_VARIANCE' AND p.variance='VAR_TO_EXPENSE') AS "PolicySupported"
            FROM cp6_fin_mfg_v1.timeline t
            JOIN cp6_fin_mfg_v1.rate_heads h ON (h.tenant_id,h.ledger_id,h.work_center_id,h.operation_id)
                =(t.tenant_id,t.ledger_id,t.work_center_id,t.operation_id)
            LEFT JOIN LATERAL (SELECT revision,state FROM cp6_fin_mfg_v1.rate_controls c
                WHERE (c.tenant_id,c.ledger_id,c.work_center_id,c.operation_id)=(t.tenant_id,t.ledger_id,t.work_center_id,t.operation_id)
                ORDER BY revision DESC LIMIT 1) ctl ON true
            JOIN cp6_fin_mfg_v1.rate_versions r ON (r.tenant_id,r.ledger_id,r.id)=(t.tenant_id,t.ledger_id,t.rate_id)
            JOIN cp6_fin_mfg_v1.policies p ON (p.tenant_id,p.ledger_id,p.version_id)=(r.tenant_id,r.ledger_id,r.policy_version_id)
            JOIN cp6_fin_mfg_v1.rate_bases b ON (b.tenant_id,b.ledger_id,b.id,b.policy_version_id,b.work_center_id,b.operation_id)
                =(r.tenant_id,r.ledger_id,r.basis_id,r.policy_version_id,r.work_center_id,r.operation_id)
            JOIN cp6_fin_mfg_v1.current_center_versions v ON (v.tenant_id,v.ledger_id,v.root_id,v.version_id)
                =(r.tenant_id,r.ledger_id,r.center_id,r.center_version_id)
            WHERE t.tenant_id={db.CurrentTenantId} AND t.ledger_id={ledger.Id}
              AND t.work_center_id=ANY({centers}) AND t.operation_id=ANY({operations})
              AND (daterange(t.valid_from,t.to_exclusive,'[)') @> {day} OR {requestedClass == "ACTUAL"})
            """).ToArrayAsync(ct);
        var byStep = route.Select(entry =>
        {
            var matched = candidates.Where(row => row.WorkCenterId == entry.WorkCenterId && row.OperationId == entry.OperationId).ToArray();
            var onDay = matched.Where(row => row.AtBusinessDate).ToArray();
            var useOccurrences = requestedClass == "ACTUAL" && (onDay.Length == 1
                ? onDay[0].UsesOccurrence : matched.Any(row => row.UsesOccurrence));
            return (Entry: entry, Matched: matched, OnDay: onDay, UseOccurrences: useOccurrences);
        }).ToArray();
        var domains = route.Select(row => (row.WorkCenterId, OperationId: row.OperationId!.Value)).ToHashSet();
        var heads = await new ManufacturingRateStoreV1(db).ManagedVersions(ledger.Id)
            .Where(row => centers.Contains(row.WorkCenterId) && operations.Contains(row.OperationId))
            .Select(row => new { row.WorkCenterId, row.OperationId, row.Maker }).ToArrayAsync(ct);
        // 先校验整条路线的版本与控制头，再解释任一工序的控制、冲突或缺率状态。
        readGate.RequireMakers(byStep.SelectMany(step => step.UseOccurrences ? step.Matched : step.OnDay).Select(row => row.Maker)
            .Concat(heads.Where(row => domains.Contains((row.WorkCenterId, row.OperationId))).Select(row => row.Maker)));

        var execution = new List<ExecutionRate>(route.Length);
        var evidence = new Dictionary<Guid, CostCollectionBasisV1.RateUseV1>();
        var managedCenters = new Dictionary<Guid, ManufacturingCenterUseV1.Attribution>();
        var ratesByStep = new Dictionary<Guid, CostCollectionBasisV1.RateUseV1>();
        var policies = new Dictionary<Guid, CostPolicyAdoptionV1?>();
        var occurrences = new Dictionary<Guid, ManufacturingRateOccurrenceV1.Hours[]>();
        var occurrenceCenters = new Dictionary<Guid, ManufacturingCenterUseV1.Attribution>();
        var sourceVersions = new Dictionary<Guid, ResourceSourceVersionV1>();
        ResourceSourceStoreV1? sourceStore = null;
        var routeCounts = route.GroupBy(row => row.Step.ProcessCd).ToDictionary(group => group.Key, group => group.Count());
        foreach (var (entry, matched, onDay, useOccurrences) in byStep)
        {
            if (onDay.Length > 1)
                throw Error("PUBLISHED_RATE_UNAVAILABLE", 409);
            if (useOccurrences)
            {
                var timeline = matched.Select(row => new ManufacturingRateSegmentV1(row.RateId, row.SegmentFrom, row.SegmentTo)).ToArray();
                if (occurrenceAccess == null || timeline.Length == 0)
                    throw Error("PUBLISHED_RATE_UNAVAILABLE", 409);
                var hours = await ManufacturingRateOccurrenceV1.ReadAsync(order, entry.Step,
                    routeCounts[entry.Step.ProcessCd] == 1, occurrenceAccess, timeline, ct);
                if (hours.Length == 0 || hours.Select(item => item.Element).Distinct().Count() != 2)
                    throw Error("COST_ACTUAL_INTERVAL_REQUIRED", 422);
                occurrences.Add(entry.Step.Id, hours);
                foreach (var rateId in hours.Select(item => item.RateId).Distinct())
                {
                    var rate = matched.First(row => row.RateId == rateId);
                    if (!rate.UsesOccurrence || !rate.Eligible)
                        throw Error("PUBLISHED_RATE_UNAVAILABLE", 409);
                    var adopted = await AdoptRateAsync(rate, entry.Code, entry.OperationVersion);
                    ratesByStep.TryAdd(entry.Step.Id, adopted);
                    if (rate.ManagedCenter)
                        occurrenceCenters.TryAdd(rate.RateId, Attribution(rate));
                }
                continue;
            }
            if (onDay.Length != 1 || !onDay[0].Eligible)
                throw Error("PUBLISHED_RATE_UNAVAILABLE", 409);
            var current = onDay[0];
            AddExecution(entry.Step.Id, await AdoptRateAsync(current, entry.Code, entry.OperationVersion));
            if (current.ManagedCenter)
                managedCenters.Add(entry.Step.Id, Attribution(current));
        }

        // 已登记中心的新归集由带原命令键的 FM15 消费事务记录本次采用。
        if (requestedClass == "ACTUAL" && evidence.Values.Any(rate => rate.WorkCenterSource != null)
            && await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT 1 FROM cp6_fin_gl_v1.use_registrations
                    WHERE (tenant_id,ledger_id,service_type,purpose)=({db.CurrentTenantId},{ledger.Id},
                        {typeof(ManufacturingRateOwnerV1).FullName},'COST_ATTRIBUTION')) AS "Value"
                """).SingleAsync(ct))
            throw Error("COST_CENTER_CONSUMER_COMMAND_REQUIRED", 409);

        var ids = evidence.Values.Select(row => row.CostCenterId).Distinct().ToArray();
        var json = JsonSerializer.Serialize(execution);
        var rates = db.Database.SqlQuery<ExecutionRate>($"""
            SELECT * FROM jsonb_to_recordset(CAST({json} AS jsonb)) AS result
                ("StepId" uuid, "LaborRate" numeric, "OverheadRate" numeric, "ValidFrom" timestamp without time zone)
            """);
        return new(ledger.Id, day.ToDateTime(TimeOnly.MinValue), ledger.Currency, rates,
            evidence.Values.OrderBy(row => row.RateId).ToArray(), ids.Length == 1 ? ids[0] : null, managedCenters, ratesByStep,
            occurrences, occurrenceCenters);

        async Task<CostCollectionBasisV1.RateUseV1> AdoptRateAsync(PublishedRate rate, string code, byte[]? operationVersion)
        {
            if (!rate.PolicySupported)
                throw Error("COST_POLICY_ADOPTION_REQUIRED", 409);
            ResourceSourceRefV1? centerRef = null;
            if (rate.WorkCenterSourceJson != null)
            {
                if (sourceStore == null)
                {
                    sourceStore = new(db);
                    await sourceStore.FenceReadWithinOwnerAsync(ct);
                }
                if (!sourceVersions.TryGetValue(rate.WorkCenterId, out var source))
                {
                    source = await sourceStore.Read(readGate.CenterSources!, "WORK_CENTER", rate.WorkCenterId, null, ct);
                    sourceVersions.Add(rate.WorkCenterId, source);
                }
                centerRef = JsonSerializer.Deserialize<ResourceSourceRefV1>(rate.WorkCenterSourceJson);
                if (!source.SourceEnabled || centerRef != source.Reference || operationVersion == null
                    || !operationVersion.AsSpan().SequenceEqual(rate.OperationSourceVersion))
                    throw Error("RATE_SOURCE_VERSION_STALE", 412);
            }
            if (!policies.TryGetValue(rate.PolicyVersionId, out var policy))
            {
                policy = await new CostPolicyOriginalV1(db, policySources).AdoptAsync(ledger, rate.PolicyVersionId,
                    readGate.RateAccess, requestedClass, ct);
                policies.Add(rate.PolicyVersionId, policy);
            }
            // 现行 A2 行单价列为 numeric(21,8)，完整批准率始终保存在原版本。
            if (rate.LaborRate > 9999999999999.99999999m || rate.OverheadRate > 9999999999999.99999999m)
                throw Error("COST_VALUE_OUT_OF_RANGE", 422);

            var from = rate.From.ToDateTime(TimeOnly.MinValue);
            var use = new CostCollectionBasisV1.RateUseV1(rate.RateId, rate.WorkCenterId, code, from,
                rate.ToExclusive?.ToDateTime(TimeOnly.MinValue), rate.LaborRate, rate.OverheadRate, null, ledger.Id,
                rate.CenterId, rate.CenterVersionId, rate.PolicyVersionId, rate.BasisId, rate.OperationId, rate.Maker, policy,
                rate.TimelineRevision, rate.ControlRevision, centerRef, rate.OperationSourceVersion);
            evidence.TryAdd(rate.RateId, use);
            return use;
        }

        void AddExecution(Guid step, CostCollectionBasisV1.RateUseV1 rate)
        {
            execution.Add(new() { StepId = step, LaborRate = rate.LaborRate, OverheadRate = rate.OverheadRate,
                ValidFrom = rate.ValidFrom });
            ratesByStep.Add(step, rate);
        }

        static ManufacturingCenterUseV1.Attribution Attribution(PublishedRate rate)
            => new(rate.RateId, rate.CenterId, rate.CenterVersionId, rate.OperationId);
    }

    internal sealed class ExecutionRate
    {
        public Guid StepId { get; set; }
        public decimal LaborRate { get; set; }
        public decimal OverheadRate { get; set; }
        public DateTime ValidFrom { get; set; }
    }

    internal sealed class PublishedRate
    {
        public Guid RateId { get; set; }
        public Guid WorkCenterId { get; set; }
        public Guid OperationId { get; set; }
        public Guid CenterId { get; set; }
        public Guid CenterVersionId { get; set; }
        public Guid PolicyVersionId { get; set; }
        public Guid BasisId { get; set; }
        public string? WorkCenterSourceJson { get; set; }
        public byte[]? OperationSourceVersion { get; set; }
        public Guid Maker { get; set; }
        public decimal LaborRate { get; set; }
        public decimal OverheadRate { get; set; }
        public DateOnly From { get; set; }
        public DateOnly? ToExclusive { get; set; }
        public DateOnly SegmentFrom { get; set; }
        public DateOnly? SegmentTo { get; set; }
        public long TimelineRevision { get; set; }
        public long? ControlRevision { get; set; }
        public bool UsesOccurrence { get; set; }
        public bool AtBusinessDate { get; set; }
        public bool Eligible { get; set; }
        public bool PolicySupported { get; set; }
        public bool ManagedCenter { get; set; }
    }
}
