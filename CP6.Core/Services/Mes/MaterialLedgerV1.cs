using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.MaterialValuesV1;

namespace CP6.Core.Services.Mes;

internal static class MaterialLedgerV1
{
    internal sealed record Head(MaterialLineV1 Line, MaterialTransitionV1 Transition, MaterialApplicationV1 Application,
        ExecutionIntentScope Scope);
    private sealed record Row(Guid Root, Guid Snapshot, byte[] Line, byte[] Transition, byte[] Application, string BindingDigest);
    internal sealed record StoredRead(Guid Obligation, Guid Cut, Guid Anchor, byte[] Request, byte[] Native, byte[] Body, byte[] Source);
    private const string Applied = "Main.Mes.MaterialApplied.v1";
    private const string Captured = "Main.Mes.MaterialCapture.v1";

    private static string SourceKey(WorkOrderMaterialPlanV1 plan) =>
        Digest(new { plan.DerivedObligation.Ref.Owner, plan.DerivedObligation.Ref.Id, Occurrence = plan.DerivedOccurrence.Ref.Id });

    internal static Task Lock(CP6Context db, string identity, CancellationToken ct)
    {
        var key = $"cp6-mat-v1/{db.CurrentTenantId:D}/{identity}";
        return OwnerAdmissionLocksV1.Hold(db, key, () => db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended({key},0)) /* material-admission */
            """, ct), ct);
    }

    internal static async Task HoldSources(CP6Context db, MaterialLineV1[] lines, CancellationToken ct)
    {
        var groups = lines.GroupBy(l => SourceKey(l.Plan)).OrderBy(g => g.Key, StringComparer.Ordinal).ToArray();
        foreach (var group in groups) await Lock(db, "source/" + group.Key, ct);
        foreach (var group in groups)
        {
            var shares = group.SelectMany(l => l.Plan.Portions).Select(p => p.ShareKey).ToArray();
            if (shares.Distinct(StringComparer.Ordinal).Count() != shares.Length ||
                await db.Database.SqlQuery<bool>($"""
                    SELECT EXISTS(SELECT FROM cp6_mes_material_v1.portions
                        WHERE tenant_id={db.CurrentTenantId} AND source_id={group.Key} AND share_key=ANY({shares})) AS "Value"
                    """).SingleAsync(ct)) throw Error("MATERIAL_SOURCE_OVERLAP");
            // 以稳定派生责任和发生为域。版本变化不会使原范围重新可用。
            foreach (var portion in group.SelectMany(x => x.Plan.Portions).GroupBy(p => p.Range.PortionId))
            {
                var spans = portion.Select(p => (From: Number(p.Range.From), To: Number(p.Range.To))).ToArray();
                if (Overlaps(spans)) throw Error("MATERIAL_SOURCE_OVERLAP");
                foreach (var span in spans)
                    if (await db.Database.SqlQuery<bool>($"""
                        SELECT EXISTS(SELECT FROM cp6_mes_material_v1.portions
                            WHERE tenant_id={db.CurrentTenantId} AND source_id={group.Key} AND portion_id={portion.Key}
                              AND range_from<{span.To} AND range_to>{span.From}) AS "Value"
                        """).SingleAsync(ct)) throw Error("MATERIAL_SOURCE_OVERLAP");
            }
        }
    }

    private static MaterialTransitionV1 Transfer(WorkOrderIntakeReceiptV1 receipt, WorkOrderManufacturingSnapshotV1 snapshot,
        MaterialLineV1 line, Guid id)
    {
        var plan = line.Plan;
        var representative = new MatRef("MES_WO", line.MaterialObligationId.ToString("D"), "1");
        var shares = plan.Portions.Where(p => p.Kind != "PENDING").Select(p =>
            new MaterialShareV1(p.ShareKey, plan.DerivedObligation.Ref,
                p.Kind == "TRANSFERRED" ? representative : plan.DerivedObligation.Ref,
                plan.Scope with { Ranges = [p.Range] }, p.Quantity, plan.UnitBasis, p.Origin)).ToArray();
        var protections = plan.Portions.Select(p => p.Protection).Distinct().ToArray();
        MatQuantity Sum(string kind) => new(Format(plan.Portions.Where(p => p.Kind == kind)
            .Sum(p => Number(p.Quantity.Value))), plan.Planned.UnitRef);
        var original = new MatEvidence(new("MES_WO", receipt.WorkOrderId.ToString("D"), "1"),
            MainOwnerOperationJournalV1.Digest(MainOwnerOperationJournalV1.Encode(receipt)));
        var evidence = new MatEvidence(new("MES_WO", id.ToString("D"), "1"), Digest(new { id, original, line, shares }));
        var engineering = line.Engineering;
        var item = WorkOrderService.EffectiveMaterial(engineering);
        var binding = new MatBinding(snapshot.RootId, receipt.WorkOrderId, snapshot.Id, line.MaterialLineId,
            line.MaterialObligationId, plan.OperationId, receipt.SnapshotDigest, snapshot.Source.Purpose, plan.Scope,
            new(engineering.Bom.Owner, plan.OccurrenceId.ToString("D"), engineering.Bom.Version), Ref(item.Item),
            Ref(snapshot.Source.Site), plan.Planned.UnitRef, plan.Usage.Ref, plan.Loss.Ref,
            engineering.Substitution is { Catalogue: { } catalogue, SelectedRuleId: Guid rule }
                ? new(catalogue.Owner, rule.ToString("D"), catalogue.Version) : null, evidence, protections);
        var transition = new MaterialTransitionV1(id, "1", binding, plan.DerivedObligation, plan.DerivedOccurrence,
            Sum("TRANSFERRED"), Sum("RETAINED"), Sum("PENDING"), plan.UnitBasis, shares, protections, original, "");
        return transition with { BusinessDigest = Digest(transition) };
    }

    internal static async Task<MaterialTransitionV1> Create(CP6Context db, OperationsAccessV1 access, WorkOrderIntakeReceiptV1 receipt,
        WorkOrderManufacturingSnapshotV1 snapshot, MaterialLineV1 line, CancellationToken ct)
    {
        var t = Transfer(receipt, snapshot, line, Guid.NewGuid());
        var tenant = db.CurrentTenantId;
        var plan = line.Plan;
        var body = Bytes(line);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_mes_material_v1.wo_lines(tenant_id,root_id,snapshot_id,line_id,obligation_id,
                occurrence_id,operation_id,planned,actor_id,body,digest)
            VALUES({tenant},{snapshot.RootId},{snapshot.Id},{line.MaterialLineId},{line.MaterialObligationId},
                {plan.OccurrenceId},{plan.OperationId},{Number(plan.Planned.Value)},{access.ActorId},{body},{Hash(body)})
            """, ct);
        var wire = Bytes(t);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_mes_material_v1.transitions(tenant_id,transition_id,revision,obligation_id,actor_id,body,digest)
            VALUES({tenant},{t.TransitionId},1,{line.MaterialObligationId},{access.ActorId},{wire},{Hash(wire)})
            """, ct);
        foreach (var p in plan.Portions)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_mes_material_v1.portions(tenant_id,transition_id,revision,source_id,portion_id,
                    share_key,kind,range_from,range_to,quantity)
                VALUES({tenant},{t.TransitionId},1,{SourceKey(plan)},{p.Range.PortionId},{p.ShareKey},{p.Kind},
                    {Number(p.Range.From)},{Number(p.Range.To)},{Number(p.Quantity.Value)})
                """, ct);
        // 本地收件人只消费本事务刚写入的 WO 原件，不能通过原键读取未提交行。
        if (await Apply(db, access, t, ct) == null) throw Error("MATERIAL_TRANSITION_CONFLICT");
        return t;
    }

    internal static async Task<MaterialApplicationV1?> Apply(CP6Context db, OperationsAccessV1 access,
        MaterialTransitionV1 incoming, CancellationToken ct)
    {
        if (!access.OwnsContext(db) || !access.HoldsWriteFence || db.Database.CurrentTransaction == null) throw Unavailable();
        await access.RequireWorkOrderIdentity(incoming.Binding.RootWorkOrderId, ct);
        await Lock(db, "transfer/" + incoming.TransitionId.ToString("D"), ct);
        var original = await db.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_mes_material_v1.transitions
            WHERE tenant_id={db.CurrentTenantId} AND transition_id={incoming.TransitionId}
                AND obligation_id={incoming.Binding.MaterialObligationId} AND revision=1 AND actor_id={access.ActorId}
            """).SingleOrDefaultAsync(ct) ?? throw Hidden();
        var received = Bytes(incoming);
        if (!original.AsSpan().SequenceEqual(received))
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_mes_material_v1.conflicts(tenant_id,id,actor_id,original_digest,received_digest,received_body)
                VALUES({db.CurrentTenantId},{Guid.NewGuid()},{access.ActorId},{Hash(original)},{Hash(received)},{received})
                """, ct);
            return null;
        }
        var prior = await db.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_mes_material_v1.applications
            WHERE tenant_id={db.CurrentTenantId} AND transition_id={incoming.TransitionId} AND revision=1
                AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).SingleOrDefaultAsync(ct);
        if (prior != null) return Decode<MaterialApplicationV1>(prior);
        var result = new MaterialApplicationV1(Guid.NewGuid(), incoming.Binding.MaterialObligationId,
            incoming.Binding.TransitionRef, incoming.BusinessDigest, incoming.TransitionRevision);
        var body = Bytes(result);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_mes_material_v1.applications(tenant_id,transition_id,revision,obligation_id,receipt_id,
                actor_id,binding_digest,body,digest)
            VALUES({db.CurrentTenantId},{incoming.TransitionId},1,{result.MaterialObligationId},{result.ReceiptId},
                {access.ActorId},{Digest(incoming.Binding)},{body},{Hash(body)})
            """, ct);
        await new MainOwnerOperationJournalV1(db).Store(Applied, Applied, result.ReceiptId, access.ActorId,
            original, result, [incoming.Binding.RootWorkOrderId, result.MaterialObligationId, incoming.TransitionId],
            new { action = "material-received", incoming.BusinessDigest, access.ReadScopeVersion }, ct);
        return result;
    }

    internal static async Task RequireCreated(CP6Context db, Guid root, MaterialLineV1[] lines, CancellationToken ct)
    {
        var actual = await db.Database.SqlQuery<Guid>($"""
            SELECT l.obligation_id AS "Value" FROM cp6_mes_material_v1.wo_lines l
            JOIN cp6_mes_material_v1.applications a USING(tenant_id,obligation_id)
            JOIN cp6_main_owner_v1.operations j ON j.tenant_id=l.tenant_id AND j.owner={Applied} AND j.operation_id=a.receipt_id
            WHERE l.tenant_id={db.CurrentTenantId} AND root_id={root}
                AND l.writer_xid=pg_current_xact_id_if_assigned() AND a.writer_xid=l.writer_xid
            """).ToArrayAsync(ct);
        if (!actual.Order().SequenceEqual(lines.Select(l => l.MaterialObligationId).Order())) throw Unavailable();
    }

    internal static Task<Guid[]> List(CP6Context db, Guid root, Guid snapshot, CancellationToken ct) =>
        db.Database.SqlQuery<Guid>($"""
            SELECT obligation_id AS "Value" FROM cp6_mes_material_v1.wo_lines
            WHERE tenant_id={db.CurrentTenantId} AND root_id={root} AND snapshot_id={snapshot}
                AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned() ORDER BY occurrence_id,operation_id
            """).ToArrayAsync(ct);

    internal static async Task<Head> Read(CP6Context db, OperationsAccessV1 access, Guid id,
        MaterialUpstreamDisclosure disclose, CancellationToken ct)
    {
        var roots = access.WorkOrders().Select(w => w.Id);
        var row = await db.Database.SqlQuery<Row>($"""
            SELECT l.root_id AS "Root", l.snapshot_id AS "Snapshot", l.body AS "Line", t.body AS "Transition",
                a.body AS "Application", a.binding_digest AS "BindingDigest"
            FROM cp6_mes_material_v1.wo_lines l JOIN cp6_mes_material_v1.transitions t USING(tenant_id,obligation_id)
            JOIN cp6_mes_material_v1.applications a USING(tenant_id,obligation_id,transition_id,revision)
            WHERE l.tenant_id={db.CurrentTenantId} AND l.obligation_id={id}
              AND l.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND t.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND a.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).Where(r => roots.Contains(r.Root)).SingleOrDefaultAsync(ct) ?? throw Hidden();
        var journal = new MainOwnerOperationJournalV1(db);
        var intake = await journal.ReadCommitted(WorkOrderService.IntakeJournal, row.Root, ct) ?? throw Hidden();
        var receipt = WorkOrderService.DecodeIntake(intake, row.Root, access.ActorId);
        var snapshot = await WorkOrderService.ReadIntakeSnapshot(journal, receipt, access.ActorId, ct, committedOnly: true);
        await disclose(access, receipt, snapshot, ct);
        access.AtCommit(t => access.RequireWorkOrderIdentity(row.Root, t));
        var line = Decode<MaterialLineV1>(row.Line);
        var transition = Decode<MaterialTransitionV1>(row.Transition);
        var application = Decode<MaterialApplicationV1>(row.Application);
        var applied = await journal.ReadCommitted(Applied, application.ReceiptId, ct);
        if (line.MaterialObligationId != id || row.Snapshot != snapshot.Id ||
            snapshot.MaterialLines?.Count(m => Equal(m, line)) != 1 ||
            !snapshot.Materials.Any(m => Equal(m, line.Engineering)) ||
            !Equal(transition, Transfer(receipt, snapshot, line, transition.TransitionId)) ||
            Digest(transition.Binding) != row.BindingDigest || application.MaterialObligationId != id ||
            application.BusinessDigest != transition.BusinessDigest || application.Transition != transition.Binding.TransitionRef ||
            applied?.Contract != Applied || !MainOwnerOperationJournalV1.Matches(applied, row.Transition) ||
            !MainOwnerOperationJournalV1.Encode(application).AsSpan().SequenceEqual(applied.Result)) throw Unavailable();
        return new(line, transition, application, snapshot.Source.ExpectedScope);
    }

    internal static Task<StoredRead?> Original(CP6Context db, string consumer, string key, CancellationToken ct) =>
        db.Database.SqlQuery<StoredRead>($"""
            SELECT obligation_id AS "Obligation",stock_cut AS "Cut",anchor_pool AS "Anchor",
                request_bytes AS "Request",native_bytes AS "Native",body AS "Body",source_bytes AS "Source"
            FROM cp6_mes_material_v1.captures WHERE tenant_id={db.CurrentTenantId}
                AND consumer={consumer} AND mapping={Mapping} AND request_key={key}
                AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).SingleOrDefaultAsync(ct);

    internal static async Task Save(CP6Context db, OperationsAccessV1 access, string consumer, string key, Guid id,
        Guid capture, Guid cut, Guid anchor, byte[] request, byte[] native, byte[] source, ResidualHandoffV1 result, CancellationToken ct)
    {
        var body = Bytes(result);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_mes_material_v1.captures(tenant_id,consumer,mapping,request_key,obligation_id,revision,
                actor_id,capture_id,stock_cut,anchor_pool,request_bytes,request_digest,native_bytes,native_digest,body,digest,source_bytes,source_digest)
            VALUES({db.CurrentTenantId},{consumer},{Mapping},{key},{id},1,{access.ActorId},{capture},{cut},{anchor},
                {request},{Hash(request)},{native},{Hash(native)},{body},{Hash(body)},{source},{Hash(source)})
            """, ct);
        await new MainOwnerOperationJournalV1(db).Store(Captured, Captured, capture, access.ActorId, request,
            result, [id, cut], new { consumer, key, result.RequestDigest, access.ReadScopeVersion }, ct);
    }
}

internal delegate Task MaterialUpstreamDisclosure(OperationsAccessV1 access, WorkOrderIntakeReceiptV1 receipt,
    WorkOrderManufacturingSnapshotV1 snapshot, CancellationToken ct);
