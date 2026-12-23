using System.Globalization;
using CP6.Core.Services.Erp;
using static CP6.Core.Services.Mes.Scheduling.SchedulingValuesV1;
namespace CP6.Core.Services.Mes.Scheduling;
internal static class ArrangementAlgorithmV1
{
    internal const string Algorithm="LEGACY_PRIORITY_DUE_CONTIGUOUS_V1";
    internal static string Resource(SchedRefV1 r)=>r.Owner+"/"+r.Id;
    internal static int Priority(string value)=>value switch{"EXPEDITE"=>3,"URGENT"=>2,_=>1};
    internal static ArrangementPreviewV1 Prepare(ArrangementCaptureV1 capture,ArrangementRequestV1 input)
    {
        var selected=input.OperationIds.ToHashSet();var items=new List<ArrangementItemV1>();var busy=capture.Unavailable.ToList();
        var selectedRoots=capture.Roots.Where(r=>r.Capture.Root.Operations.Any(o=>selected.Contains(o.OperationId))).ToArray();
        foreach(var r in capture.Roots.Except(selectedRoots))
        foreach(var op in r.Capture.Root.Operations.Where(o=>o.ResourceRef!=null))
        {
            var guard=r.Capture.Observation.Guards.Single(g=>g.OperationId==op.OperationId);
            var interval=guard.ExecutionState is "STARTED" or "COMPLETED"?guard.ActualInterval:op.Interval;
            if(interval!=null||guard.ExecutionState!="NOT_STARTED")busy.Add(new(op.ResourceRef!,interval));
        }
        var rows=selectedRoots.SelectMany(r=>r.Capture.Root.Operations.Select(o=>new{Root=r,Operation=o,Guard=r.Capture.Observation.Guards.Single(g=>g.OperationId==o.OperationId),Facts=r.Planning?.Operations.Single(x=>x.OperationId==o.OperationId)}))
            .OrderByDescending(x=>Priority(x.Root.Capture.Root.Schedule.Priority)).ThenBy(x=>x.Root.Planning?.DeliveryDate?.Value??DateTimeOffset.MaxValue)
            .ThenBy(x=>x.Operation.RouteSortOrder).ThenBy(x=>x.Root.Capture.Root.RootId).ThenBy(x=>x.Operation.OperationId).ToArray();
        foreach(var row in rows)
        {
            var op=row.Operation;var why=!selected.Contains(op.OperationId)?"NOT_SELECTED":op.ResourceRef==null?"UNASSIGNED":
                !input.ResourceScopeRefs.Contains(op.ResourceRef)?"OUTSIDE_RESOURCE_SCOPE":row.Guard.ExecutionState is "STARTED" or "COMPLETED"?"EXECUTION_LOCKED":null;
            if(why==null)continue;
            items.Add(new(row.Root.Capture.Root.RootId,op.OperationId,op.OccurrenceRef,op.ResourceRef,op.Interval,null,"NOT_APPLICABLE",Array.IndexOf(rows,row)+1,"EXCLUDED",[why]));
            if(op.ResourceRef!=null)
            {
                var interval=row.Guard.ExecutionState is "STARTED" or "COMPLETED"?row.Guard.ActualInterval:op.Interval;
                // Unknown occupied duration is an unknown constraint, never an empty busy interval.
                if(interval!=null||row.Guard.ExecutionState!="NOT_STARTED")busy.Add(new(op.ResourceRef,interval));
            }
        }
        var cursors=new Dictionary<string,DateTimeOffset>();
        foreach(var row in rows)
        {
            var op=row.Operation;if(items.Any(i=>i.OperationId==op.OperationId))continue;var reasons=new List<string>();var basis="EXPLICIT_DEFAULT";SchedIntervalV1? proposed=null;
            if(row.Facts is not{CalendarKnown:true,MaintenanceKnown:true,PredecessorsKnown:true})reasons.Add("UNKNOWN_CONSTRAINT");
            if(row.Guard.ExecutionState=="UNKNOWN")reasons.Add("EXECUTION_UNKNOWN");
            var resource=op.ResourceRef!;var occupied=busy.Where(b=>SameResource(b.ResourceRef,resource)).ToArray();
            if(occupied.Any(b=>b.Interval==null))reasons.Add("UNKNOWN_BUSY_INTERVAL");
            if(reasons.Count==0)
            {
                try
                {
                    TimeSpan duration;
                    if(row.Facts!.TechnicalDuration is {} technical){duration=TimeSpan.FromTicks(checked(long.Parse(technical.Microseconds,CultureInfo.InvariantCulture)*10));basis="TECHNICAL:"+technical.Reference.Id;}
                    else if(row.Root.LegacyLeadTimes[op.OperationId] is {} legacy&&decimal.Parse(legacy,CultureInfo.InvariantCulture)>0)
                    {var hours=decimal.Truncate(Math.Max(1,decimal.Parse(legacy,CultureInfo.InvariantCulture)*8));duration=TimeSpan.FromTicks(checked((long)(hours*TimeSpan.TicksPerHour)));basis="LEGACY_ESTIMATE";}
                    else duration=TimeSpan.FromMinutes(input.DefaultDurationMinutes);
                    var from=cursors.GetValueOrDefault(Resource(resource),input.BaseTime);
                    if(from<row.Guard.SourceWindow.Start)from=row.Guard.SourceWindow.Start;if(from<row.Guard.UseInterval.Start)from=row.Guard.UseInterval.Start;
                    var constraints=occupied.Where(b=>b.Interval!=null).Select(b=>b.Interval!).Concat(row.Guard.UnavailableIntervals).OrderBy(b=>b.Start).ToArray();
                    foreach(var b in constraints)if(Overlap(new(from,from+duration),b))from=b.End;
                    proposed=new(from,from+duration);cursors[Resource(resource)]=proposed.End;busy.Add(new(resource,proposed));
                }
                catch(OverflowException){reasons.Add("DURATION_OUT_OF_RANGE");}
                catch(ArgumentOutOfRangeException){reasons.Add("TIME_RANGE_EXCEEDED");}
            }
            items.Add(new(row.Root.Capture.Root.RootId,op.OperationId,op.OccurrenceRef,resource,op.Interval,proposed,basis,Array.IndexOf(rows,row)+1,reasons.Count==0?"INCLUDED":"BLOCKED",reasons.ToArray()));
        }
        for(var i=0;i<items.Count;i++)if(items[i].Inclusion=="INCLUDED"&&items[i].NewInterval==items[i].OldInterval)
            items[i]=items[i] with{Inclusion="EXCLUDED",ReasonCodes=["UNCHANGED_INTERVAL"]};
        var groups=new List<ArrangementGroupV1>();
        foreach(var root in selectedRoots.OrderBy(r=>r.Capture.Root.RootId))
        {
            var chosen=items.Where(i=>i.RootId==root.Capture.Root.RootId&&i.Inclusion!="EXCLUDED").ToArray();if(chosen.Length==0)continue;
            var changes=chosen.Where(i=>i.NewInterval!=null).Select(i=>{var op=root.Capture.Root.Operations.Single(o=>o.OperationId==i.OperationId);return new SchedOperationChangeV1(op.OperationId,op.OccurrenceRef,op.ScheduleRevision,op.Interval,i.NewInterval!,op.AssignmentRef,root.Capture.Observation.Guards.Single(g=>g.OperationId==op.OperationId).SourceWindowRef);}).ToArray();
            var reasons=chosen.SelectMany(i=>i.ReasonCodes).ToList();RootApplyGroupV1 group;
            try{group=WorkOrderScheduleOwnerV1.Prepare(root.Capture,changes,null,input.Reason);}
            catch(OrderPriceCorrectionException e)when(e.Message=="ROOT_ENVELOPE_UNRESOLVED")
            {
                for(var n=0;n<items.Count;n++)if(items[n].RootId==root.Capture.Root.RootId&&items[n].Inclusion!="EXCLUDED")
                    items[n]=items[n] with{Inclusion="BLOCKED",ReasonCodes=items[n].ReasonCodes.Concat(new[]{e.Message}).ToArray()};
                continue;
            }
            reasons.AddRange(WorkOrderScheduleOwnerV1.Gates(root.Capture.Root,root.Capture.Observation,changes).Select(g=>g.Code));
            if(root.Planning?.PredecessorRootIds.Any(id=>!capture.Roots.Any(r=>r.Capture.Root.RootId==id))==true)reasons.Add("DEPENDENCY_NOT_CAPTURED");
            groups.Add(new(group,root.Capture,root.Planning?.Reference,[],reasons.Count==0&&changes.Length>0,reasons.Distinct().ToArray()));
        }
        for(var i=0;i<groups.Count;i++)
        {
            var g=groups[i];var roots=capture.Roots.Single(r=>r.Capture.Root.RootId==g.Group.RootWoId).Planning?.PredecessorRootIds??[];
            var dependencies=new HashSet<Guid>();var missing=false;
            foreach(var root in roots){var dependency=groups.SingleOrDefault(x=>x.Group.RootWoId==root);if(dependency==null)missing=true;else dependencies.Add(dependency.Group.GroupId);}
            // A proposed slot cannot overwrite a different root's current slot until that exact original group vacates it.
            foreach(var change in g.Group.ChangedOperations)
            {
                var op=g.Capture.Root.Operations.Single(o=>o.OperationId==change.OperationId);
                foreach(var other in capture.Roots.Where(r=>r.Capture.Root.RootId!=g.Group.RootWoId))
                foreach(var occupying in other.Capture.Root.Operations.Where(o=>SameResource(o.ResourceRef,op.ResourceRef)&&o.Interval!=null&&Overlap(o.Interval,change.NewInterval)))
                {
                    var predecessor=groups.SingleOrDefault(x=>x.Group.RootWoId==other.Capture.Root.RootId);
                    if(predecessor?.Group.ChangedOperations.Any(c=>c.OperationId==occupying.OperationId&&!Overlap(c.NewInterval,change.NewInterval))==true)dependencies.Add(predecessor.Group.GroupId);
                    else missing=true;
                }
            }
            groups[i]=g with{PredecessorGroupIds=dependencies.Order().ToArray(),Eligible=g.Eligible&&!missing,ReasonCodes=missing?g.ReasonCodes.Concat(new[]{"DEPENDENCY_OR_OCCUPANCY_BLOCKED"}).ToArray():g.ReasonCodes};
        }
        bool Cycle(Guid id,HashSet<Guid> stack)
        {if(!stack.Add(id))return true;var result=groups.Single(g=>g.Group.GroupId==id).PredecessorGroupIds.Any(p=>Cycle(p,stack));stack.Remove(id);return result;}
        for(var i=0;i<groups.Count;i++)if(Cycle(groups[i].Group.GroupId,[]))groups[i]=groups[i] with{Eligible=false,ReasonCodes=groups[i].ReasonCodes.Concat(new[]{"DEPENDENCY_CYCLE"}).ToArray()};
        var ordered=items.OrderBy(i=>i.Rank).ToArray();var manifest=Digest(ordered.OrderBy(i=>i.OperationId).ToArray());var id=Guid.NewGuid();
        return new(id,"1",Digest(new{input,capture.CaptureId,manifest,groups}),capture.ExpiresAt,input,Algorithm,
            ["Heuristic only; no finite-capacity optimum or execution permission","UTC instants; no implicit 08:00 start","Legacy LeadTime: truncate(max(1,days*8)) hours; otherwise explicit default","Each Root atomic; across Roots partial completion is possible"],ordered,ordered.Length,manifest,groups.ToArray(),capture.Coverage);
    }

    // 真实快照没有已采用的 WO 五域，不能构造 SchedObservationV1 或复用可应用的组键。
    // 只在明确给出窗口和估算时长时排入建议时段，技术资源需求不构成正式分配。
    internal static WorkOrderCandidateV1 PrepareWorkOrders(WorkOrderScheduleCaptureV1 capture, WorkOrderCandidateRequestV1 input)
    {
        const string algorithm = "WO_PRIORITY_DUE_ROUTE_PREVIEW_V1";
        Reason(input.Reason);
        if (input.Window != null) Interval(input.Window);
        if (input.EstimateMinutes is < 1 or > 10080 || input.EstimateMinutes != null && input.Window == null)
            throw Error("SCHED_DURATION_INVALID", 422);
        var choices = input.Roots.ToDictionary(r => r.RootId);
        foreach (var root in capture.Roots)
        {
            var choice = choices[root.RootId];
            if (choice.Priority is not ("NORMAL" or "URGENT" or "EXPEDITE")) throw Error("SCHED_PRIORITY_INVALID");
            if (choice.Changes.DistinctBy(c => c.OccurrenceId).Count() != choice.Changes.Length ||
                choice.Changes.Any(c => !root.Operations.Any(o => o.OccurrenceId == c.OccurrenceId)))
                throw Error("RESOURCE_NOT_FOUND", 404);
            foreach (var change in choice.Changes) Interval(change.Interval);
        }
        var rows = capture.Roots.SelectMany(root => root.Operations.Select(op => (Root: root, Op: op)))
            .OrderByDescending(x => Priority(choices[x.Root.RootId].Priority)).ThenBy(x => x.Root.DeliveryDate ?? DateTime.MaxValue)
            .ThenBy(x => x.Op.RouteSortOrder).ThenBy(x => x.Root.RootId).ThenBy(x => x.Op.OccurrenceId).ToArray();
        var items = new Dictionary<(Guid Root, Guid Occurrence), WorkOrderCandidateItemV1>();
        var versions = rows.SelectMany(x => x.Op.Resources).GroupBy(r => (r.Kind, r.Id))
            .ToDictionary(g => g.Key, g => g.Distinct().ToArray());
        var unknownBusy = rows.Where(x => x.Op.ExecutionState is ("STARTED" or "SUSPENDED" or "REASSESS")
                && x.Op.ActualInterval == null)
            .SelectMany(x => x.Op.Resources).Select(r => (r.Kind, r.Id)).ToHashSet();
        var occupied = new Dictionary<(string Kind, Guid Id), List<SchedIntervalV1>>();
        void Occupy(WorkOrderScheduleOperationV1 op, SchedIntervalV1 slot)
        {
            foreach (var resource in op.Resources)
            {
                var key = (resource.Kind, resource.Id);
                if (!occupied.TryGetValue(key, out var times)) occupied[key] = times = [];
                times.Add(slot);
            }
        }
        foreach (var (root, op) in rows)
        {
            var fixedTime = choices[root.RootId].Changes.FirstOrDefault(c => c.OccurrenceId == op.OccurrenceId);
            var busy = op.ExecutionState == "UNKNOWN" ? fixedTime?.Interval ?? op.PlannedInterval : op.ActualInterval;
            if (busy != null) Occupy(op, busy);
        }
        foreach (var (root, op) in rows)
        {
            var reasons = new List<string> { "UNKNOWN_CONSTRAINT", "RESOURCE_CLAIM_UNPROVEN" };
            var locked = op.ExecutionState != "UNKNOWN";
            reasons.Add(locked ? "EXECUTION_LOCKED" : "EXECUTION_UNKNOWN");
            if (op.Resources.Length == 0) reasons.Add("UNASSIGNED");
            var manual = choices[root.RootId].Changes.FirstOrDefault(c => c.OccurrenceId == op.OccurrenceId);
            if (op.Resources.Any(r => versions[(r.Kind, r.Id)].Length != 1)) reasons.Add("RESOURCE_VERSION_CONFLICT");
            if (op.ResourceChanged) reasons.Add("RESOURCE_VERSION_CHANGED");
            if (op.Resources.Any(r => unknownBusy.Contains((r.Kind, r.Id)))) reasons.Add("RESOURCE_BUSY_UNKNOWN");
            var proposed = locked ? null : manual?.Interval ?? op.PlannedInterval;
            var basis = proposed == null ? "NONE" : manual == null ? "UNCHANGED" : "MANUAL";
            if (!locked && proposed == null && !op.ResourceChanged && op.PlannedStartLocal == null && op.PlannedEndLocal == null &&
                !reasons.Contains("RESOURCE_VERSION_CONFLICT") && !reasons.Contains("RESOURCE_BUSY_UNKNOWN") &&
                op.Resources.Length > 0 && input.Window is { } window &&
                input.EstimateMinutes is int minutes)
            {
                var start = window.Start;
                foreach (var predecessor in op.DependsOn)
                {
                    var prior = items.GetValueOrDefault((root.RootId, predecessor))?.ProposedInterval ??
                        root.Operations.Single(o => o.OccurrenceId == predecessor).ActualInterval;
                    if (prior == null)
                        reasons.Add("PREDECESSOR_UNKNOWN");
                    else if (prior.End > start) start = prior.End;
                }
                var duration = TimeSpan.FromMinutes(minutes);
                var busy = op.Resources.SelectMany(r => occupied.GetValueOrDefault((r.Kind, r.Id)) ?? []).OrderBy(x => x.Start).ToArray();
                var constraints = (op.ResourceWindows ?? []).Where(w => w.Active != null).ToArray();
                // 交集的最早可用点只可能是下界、某个活动段起点或占用段终点。
                var starts = constraints.SelectMany(w => w.Active!).Select(w => w.Start).Concat(busy.Select(b => b.End))
                    .Append(start).Where(t => t >= start && window.End - t >= duration).Distinct().Order();
                var available = starts.Select(t => new SchedIntervalV1(t, t + duration))
                    .FirstOrDefault(slot => Allows(op, slot) && !busy.Any(b => Overlap(b, slot)));
                if (available == null) reasons.Add("WINDOW_EXHAUSTED");
                else if (!reasons.Contains("PREDECESSOR_UNKNOWN"))
                {
                    proposed = available;
                    basis = "EXPLICIT_ESTIMATE";
                    Occupy(op, proposed);
                }
            }
            if (proposed != null && input.Window != null && !Contains(input.Window, proposed)) reasons.Add("OUTSIDE_WINDOW");
            if (proposed != null && !Allows(op, proposed)) reasons.Add("RESOURCE_WINDOW_VIOLATED");
            if (op.ResourceWindows == null || op.ResourceWindows.Any(w => w.Active == null))
                reasons.Add("RESOURCE_WINDOW_UNKNOWN");
            if (op.PlannedReason == "SITE_ZONE_UNKNOWN") reasons.Add("SITE_ZONE_UNKNOWN");
            items.Add((root.RootId, op.OccurrenceId), new(op.OccurrenceId, items.Count + 1, proposed, basis, reasons.Distinct().ToArray()));
        }
        var groups = new List<WorkOrderCandidateGroupV1>();
        foreach (var root in capture.Roots)
        {
            var members = new List<WorkOrderCandidateItemV1>();
            foreach (var op in root.Operations)
            {
                var item = items[(root.RootId, op.OccurrenceId)];
                var reasons = item.Reasons.ToList();
                if (item.ProposedInterval is { } interval)
                {
                    if (op.DependsOn.Any(id => (items[(root.RootId, id)].ProposedInterval ??
                            root.Operations.Single(o => o.OccurrenceId == id).ActualInterval) is not { } before || before.End > interval.Start))
                        reasons.Add("ROUTE_PREDECESSOR_VIOLATED");
                    if (op.Resources.Any(r => occupied[(r.Kind, r.Id)].Count(slot => Overlap(slot, interval)) > 1))
                        reasons.Add("RESOURCE_INTERVAL_CONFLICT");
                }
                members.Add(item with { Reasons = reasons.ToArray() });
            }
            var envelope = root.RootInterval == null && (root.RootStartLocal != null || root.RootEndLocal != null)
                ? null : WorkOrderScheduleOwnerV1.Envelope(members.Select(m => m.ProposedInterval).ToArray(), root.RootInterval);
            var gates = new List<string> { "WO_DOMAINS_UNPROVEN", "APPLY_NOT_ADOPTED" };
            if (envelope == null) gates.Add("ROOT_ENVELOPE_UNRESOLVED");
            groups.Add(new(root.RootId, root.SnapshotRef, choices[root.RootId].Priority, envelope, members.ToArray(), gates.ToArray()));
        }
        var queues = rows.Where(x => x.Op.ExecutionState is not ("COMPLETED" or "CANCELLED"))
            .SelectMany(x => x.Op.Resources.Select(resource => (Resource: resource,
                State: x.Op.ExecutionState == "UNKNOWN" ? "WAITING" : "LOCKED_IN_EXECUTION",
                Key: WorkOrderReleaseIdentityV1.Occurrence(x.Root.RootId, x.Root.SnapshotRef.Id, x.Op.OccurrenceId))))
            .GroupBy(x => (x.Resource.Kind, x.Resource.Id)).OrderBy(g => g.Key.Kind, StringComparer.Ordinal).ThenBy(g => g.Key.Id)
            .Select(group => new WorkOrderCandidateQueueV1(group.First().Resource,
                group.DistinctBy(x => x.Key).Select((x, i) => new WorkOrderQueuePositionV1(x.Key, i + 1, x.State)).ToArray())).ToArray();
        var manifest = Digest(new { algorithm, capture.CaptureId, capture.Digest, input.Window, input.EstimateMinutes, input.Reason, groups, queues });
        return new(input.CommandId, input, capture, groups.ToArray(), queues, manifest, algorithm, Now());

        static bool Allows(WorkOrderScheduleOperationV1 op, SchedIntervalV1 slot) =>
            (op.ResourceWindows ?? []).All(r => r.Active == null || r.Active.Any(w =>
                w.Start <= slot.Start && (w.End == null || slot.End <= w.End)));
    }
}
