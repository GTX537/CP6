using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using static CP6.Core.Services.Mes.MaterialValuesV1;

namespace CP6.Core.Services.Mes;

internal sealed record MaterialResidualV1(MaterialContextV1 Context, RemainingBasisV1 Native,
    MaterialShareV1[] Shares, MatOffsetV1[] Offsets, MatMemberV1[] Members, MatEvidence? Complete,
    MaterialSourceWindowV1 Window, Guid StockCut, Guid Anchor)
{
    internal ResidualHandoffV1 Handoff(Guid captureId, MaterialReadRequestV1 request)
    {
        var net = request.BasisKind == "NET_RESIDUAL";
        var known = Context.Knowledge == "KNOWN";
        var total = Shares.Sum(s => Number(s.GrossQuantity.Value));
        var coverage = new MatCoverageV1(known ? "COMPLETE" : Context.Knowledge, request.RequestedScope,
            known ? request.RequestedScope : Context.Binding.ExecutionScope with { Ranges = [] },
            Context.AsKnownCut, known ? Complete : null, Context.MissingScopes);
        var capture = new MatRef("MAT", captureId.ToString("D"), "1");
        var result = new ResidualHandoffV1("MAT-MRP-RESIDUAL/1", Mapping, new(capture, ""), Digest(request),
            new(Native.Reference.Ref, Digest(Native)), Context.MaterialRevision, Context.Binding, Lineage, NeedNode,
            request.BasisKind, known ? net ? Context.Net : new(Format(total), Context.Planned.UnitRef) : null,
            Shares, Offsets, Members, net ? Offsets.Select(o => o.OffsetId).ToArray() : [],
            Members.Select(m => m.MemberId).ToArray(), Context.Protections, Context.Binding.TransitionRef, Context.Pending,
            Context.AsKnownCut, coverage, Context.Knowledge, Native.CanCloseMaterialResponsibility, known,
            known ? ["DIAGNOSTIC", "FORMAL_PLANNING_INPUT"] : ["DIAGNOSTIC"]);
        ValidateProjection(result, Native);
        return result with { CaptureRef = new(capture, Digest(result)) };
    }

    private static MatOpenActionV1 OpenAction(MaterialPendingV1 action) =>
        new(action.ActionId, action.NativeKind, action.PotentialQuantity, action.Scope);

    // 保存与原键读取使用同一守恒检查。旧原件不改写，不能作为合法诊断返回时沿用不可用分支。
    internal static void ValidateProjection(ResidualHandoffV1 result, RemainingBasisV1 native)
    {
        var pending = result.UnresolvedActions;
        var members = result.OffsetCoverageMembers;
        var gross = result.ResponsibilitySlices.Sum(s => Number(s.GrossQuantity.Value));
        var net = gross - members.Sum(m => Number(m.Quantity.Value));
        var known = result.Knowledge == "KNOWN";
        if (pending.DistinctBy(p => p.ActionId).Count() != pending.Length ||
            !Equal(pending.Select(OpenAction).ToArray(), native.UnresolvedActions) ||
            net < 0 || ExcessShares(result.ResponsibilitySlices, members).Count != 0 ||
            result.Coverage.State != (known ? "COMPLETE" : result.Knowledge) ||
            known != result.EligibleForFormalSeal || known != (result.InputQuantity != null) ||
            known && Number(result.InputQuantity!.Value) != (result.BasisKind == "NET_RESIDUAL" ? net : gross))
            throw Unavailable();
    }

    private static HashSet<string> ExcessShares(MaterialShareV1[] shares, IEnumerable<MatMemberV1> members)
    {
        var covered = members.ToLookup(m => m.ShareKey);
        return shares.Where(s => covered[s.ShareKey].Sum(m => Number(m.Quantity.Value)) > Number(s.GrossQuantity.Value))
            .Select(s => s.ShareKey).ToHashSet(StringComparer.Ordinal);
    }

    internal required MatEvidence Lineage { get; init; }
    internal required MatRef NeedNode { get; init; }

    private sealed record Segment(Guid Root, decimal From, decimal To)
    {
        internal bool Intersects(Segment other) => other.Root == Root && other.From < To && From < other.To;
        internal bool Contains(Segment other) => other.Root == Root && other.From >= From && other.To <= To;
        internal ReturnStockSpanV1 Span => new(Root, Format(From), Format(To));
    }
    private static Segment Range(ReturnStockSpanV1 span) => new(span.RootId, Number(span.From), Number(span.To));
    private static bool SameRanges(IEnumerable<ReturnStockSpanV1> a, IEnumerable<ReturnStockSpanV1> b) =>
        a.Select(Range).OrderBy(r => r.Root).ThenBy(r => r.From)
            .SequenceEqual(b.Select(Range).OrderBy(r => r.Root).ThenBy(r => r.From));

    internal static MaterialResidualV1 Calculate(MaterialLedgerV1.Head head, MaterialSourceWindowV1 window,
        MaterialStockCutV1 stock, MatEvidence work, bool workBlocked)
    {
        var t = head.Transition;
        var b = t.Binding;
        var plan = head.Line.Plan;
        var demand = Demand(b);
        var technical = Technical(head.Line);
        var use = new StockRequestedUseV1("CONSUME", new(b.Purpose, "1"), demand, technical);
        var manifest = stock.Manifest;
        var pages = window.Pages.OrderBy(p => p.Sequence).ToArray();
        var events = pages.SelectMany(p => p.Movements).ToArray();
        var actions = pages.SelectMany(p => p.Pending).GroupBy(p => p.ActionId);
        var claims = pages.SelectMany(p => p.Claims).ToArray();
        var protections = t.Protections.Concat(window.Protections).ToHashSet();
        var reservations = new HashSet<MatEvidence>();
        var facts = stock.Pages.SelectMany(p => p.Facts).ToArray();
        var restrictions = facts.Where(f => f.Restriction != null).Select(f => f.Restriction!).ToArray();
        var blocks = restrictions.SelectMany(r => r.Spans).Select(Range).ToArray();
        var current = facts.Where(f => f.Slice != null).Select(f => (f.PoolId, Span: Range(f.Slice!.Span), f.Slice.Controls)).ToArray();
        var shares = t.Representatives;
        var missing = new HashSet<string>(StringComparer.Ordinal);
        var unknown = false;
        void Uncertain(string reason)
        {
            unknown = true;
            missing.Add(reason);
        }
        var stockComplete = StockSourcePageV1.IsComplete(manifest, stock.Pages) && manifest.RequestedUse == use &&
            manifest.Evaluation == "CURRENT" && manifest.PoolIds.SequenceEqual(window.Pools.Order()) &&
            facts.Count(f => f.Pool?.Availability.Status == "COMPLETE" && f.Pool.BookCoverage == "COMPLETE") == window.Pools.Length;
        var materialComplete = window.LastSequence == pages.Length && pages.Length > 0 &&
            pages.Select((p, i) => p.Sequence == i + 1 && p.Previous == i && Proof(p.Source, "MES_MAT")).All(ok => ok) &&
            Proof(window.Completeness, "MES_MAT");
        if (!stockComplete) Uncertain("库存切点的实物或用途限制依据不完整");
        if (!materialComplete) Uncertain("材料事实页缺失或连续性证明不完整");
        if (claims.DistinctBy(c => c.ClaimId).Count() != claims.Length ||
            !claims.Select(c => c.ClaimId).Order().SequenceEqual(stock.Grants.Select(g => g.Claim).Order()))
            Uncertain("预留目录与库存占用不能一一对应");
        if (events.DistinctBy(m => m.OperationId).Count() != events.Length)
            Uncertain("库存动作存在重复记录");
        if (!window.Protections.All(p => Proof(p)) || !t.Protections.All(window.Protections.Contains))
            Uncertain("来源保护证明不完整");
        if (workBlocked) missing.Add("工单当前受限");
        if (Number(t.Pending.Value) > 0) missing.Add("责任转移尚未确认");
        var pending = new List<MaterialPendingV1>();
        foreach (var group in actions)
        {
            // 原窗口保留每一页。数组按内容核对，同标识异体不能任选一份代表原动作。
            var action = group.First();
            if (group.Skip(1).Any(other => !Equal(action, other)))
            {
                Uncertain($"未决动作 {group.Key:D} 的来源记录不一致");
                continue;
            }
            if (action.ActionId == Guid.Empty || !Text(action.NativeKind) || !ValidScope(action.Scope) ||
                action.PotentialQuantity is { } q && (q.UnitRef != b.UnitRef || Number(q.Value) < 0) ||
                action.DisjointFromRequestedScopeProof is { } proof && !Proof(proof, "MES_MAT"))
            {
                Uncertain($"未决动作 {group.Key:D} 的身份、数量或范围证明无法确认");
                continue;
            }
            if (group.Count() > 1) Uncertain($"未决动作 {group.Key:D} 重复，来源唯一性待核对");
            pending.Add(action);
            // 域外限制需要同一坐标系的准确区间与专门不相交证明。
            if (!Proof(action.DisjointFromRequestedScopeProof, "MES_MAT") || action.Scope.ScopeId != b.ExecutionScope.ScopeId ||
                action.Scope.ScopeVersion != b.ExecutionScope.ScopeVersion ||
                action.Scope.Ranges.Any(a => b.ExecutionScope.Ranges.Any(s => a.PortionId == s.PortionId &&
                    Number(a.From) < Number(s.To) && Number(s.From) < Number(a.To))))
                missing.Add($"未决动作 {action.ActionId:D} 尚不能排除对本范围的影响");
        }
        var members = new List<MatMemberV1>();
        var offsets = new List<MatOffsetV1>();
        var lineSpans = new List<ReturnStockSpanV1>();
        var used = new List<Segment>();
        decimal consumed = 0, reserved = 0, returned = 0, line = 0;
        MatQuantity Qty(decimal n) => new(Format(ConvertStock(n, plan)), b.UnitRef);
        bool CorrectRoot(Guid root) => facts.Any(f => f.Root is { } original && original.RootId == root &&
            original.Dimensions.SiteId.ToString("D") == b.SiteRef.Id && original.Dimensions.ProductRef == plan.StockItem &&
            original.Dimensions.BaseUomRef == plan.StockUnit);
        if (!stock.ConfirmedOperations.Select(r => r.Operation).Order().SequenceEqual(events.Select(e => e.OperationId).Order()))
            Uncertain("材料动作目录与已确认的库存操作不一致");
        var verified = new List<MaterialPhysicalV1>();
        foreach (var evt in events.DistinctBy(e => e.OperationId))
        {
            var legs = facts.Where(f => f.Movement?.OriginalId == evt.OperationId && f.Movement.LegKind == "LOCATION" &&
                f.PoolId == evt.PoolId && f.Movement.Ordinal == (evt.Kind is "MOVE" or "CORRECTION" ? 1 : 0)).Select(f => f.Movement!).ToArray();
            var receipt = stock.ConfirmedOperations.SingleOrDefault(r => r.Operation == evt.OperationId);
            // 两个厂内库位之间的退回是带原领料依据的反向 MOVE。跨账户 RETURN 则核库存原回执。
            bool ReversedMove()
            {
                if (evt.Kind != "RETURN" || receipt?.Kind != "MOVE" || evt.OriginalIssueId is not Guid issueId) return false;
                var sources = facts.Where(f => f.Movement?.OriginalId == issueId && f.Movement.Ordinal == 0)
                    .Select(f => f.PoolId).Distinct().ToArray();
                var targets = facts.Where(f => f.Movement?.OriginalId == evt.OperationId && f.Movement.Ordinal == 1)
                    .Select(f => f.PoolId).Distinct().ToArray();
                return sources.Length == 1 && sources.SequenceEqual(targets) && sources[0] != evt.PoolId;
            }
            if (evt.Owner != "WMS-STOCK-01" || !Hex(evt.ResultDigest) || !Proof(evt.Confirmation, "MES_MAT") ||
                evt.Kind is not ("CONSUME" or "RETURN" or "MOVE" or "CORRECTION") || !claims.Any(c => c.ClaimId == evt.ClaimId) ||
                evt.Spans.Length == 0 || legs.Length == 0 ||
                receipt == null || receipt.Digest != evt.ResultDigest || receipt.ClaimId != evt.ClaimId ||
                ((receipt.Kind != evt.Kind || receipt.OriginalIssue != evt.OriginalIssueId) && !ReversedMove()) ||
                legs.Any(m => m.OriginalOwner != evt.Owner || m.ResultDigest != evt.ResultDigest) ||
                !SameRanges(legs.SelectMany(m => m.RootRanges), evt.Spans) ||
                evt.Spans.Any(s => !CorrectRoot(s.RootId) || Number(s.From) >= Number(s.To)))
            { Uncertain("库存操作的回执或实物区间无法核实"); continue; }
            verified.Add(evt);
        }
        var issues = verified.Where(e => e.Kind == "MOVE").ToArray();
        var returns = verified.Where(e => e.Kind == "RETURN").ToArray();
        var closed = new List<(Guid Issue, Segment Span)>();
        foreach (var movement in returns)
        {
            foreach (var range in movement.Spans.Select(Range))
            {
                if (movement.OriginalIssueId is not Guid issue || !issues.Any(m => m.OperationId == issue &&
                    m.ClaimId == movement.ClaimId && m.PoolId == movement.PoolId && m.Spans.Any(s => Range(s).Contains(range))) ||
                    closed.Any(c => c.Issue == issue && c.Span.Intersects(range))) { Uncertain("退料区间与原领料无法对应"); continue; }
                closed.Add((issue, range));
                returned += range.To - range.From;
            }
        }

        // 即使材料上游缺页，也保留库存已证明仍占用的 Claim。
        foreach (var grant in stock.Grants)
        {
            var balance = facts.FirstOrDefault(f => f.Claim?.ClaimId == grant.Claim)?.Claim;
            if (balance != null && Number(balance.Granted) > Number(balance.ReleasedNet) + Number(balance.ConsumedNet))
            {
                var hold = new MatEvidence(new("WMS-STOCK-01", grant.Claim.ToString("D"), balance.Revision), Digest(balance));
                reservations.Add(hold);
                protections.Add(hold);
            }
        }
        foreach (var claim in claims.DistinctBy(c => c.ClaimId).OrderBy(c => c.ClaimId))
        {
            var share = shares.SingleOrDefault(s => s.ShareKey == claim.ShareKey);
            var grant = stock.Grants.FirstOrDefault(g => g.Claim == claim.ClaimId);
            var balance = facts.FirstOrDefault(f => f.Claim?.ClaimId == claim.ClaimId)?.Claim;
            if (share == null || share.CurrentRepresentativeRef.Owner != "MES_WO" || grant == null || balance == null ||
                grant.Environment != window.EnvironmentId || grant.Mode != window.Mode || grant.Unit != plan.StockUnit ||
                grant.Use != new ReturnStockUseV1("RESERVE", use.PurposeRef, demand, technical) ||
                !Proof(claim.Grant, "WMS_RSV") || grant.Grant != Flat(claim.Grant) || Number(balance.Unbacked) != 0)
            { Uncertain("预留授权、责任份额或库存余额无法核实"); continue; }
            var active = reservations.Where(r => r.Ref.Id == claim.ClaimId.ToString("D")).ToArray();
            var open = current.Where(s => s.Controls.Any(c => c.SubjectId == claim.ClaimId && c.State != "HOLD")).ToArray();
            var held = Number(balance.ReservedUnallocated) + Number(balance.AllocatedUnpicked) + Number(balance.PickedNotIssued);
            reserved += held;
            if (open.Sum(s => s.Span.To - s.Span.From) != held) Uncertain("预留余额与实物区间不一致");
            var spent = stock.Spends.Where(s => s.Claim == claim.ClaimId).ToArray();
            var confirmed = verified.Where(e => e.Kind == "CONSUME" && e.ClaimId == claim.ClaimId).ToArray();
            var corrections = verified.Where(e => e.Kind == "CORRECTION" && e.ClaimId == claim.ClaimId).ToArray();
            var netEvents = confirmed.Concat(corrections).ToArray();
            if (spent.Any(s => !netEvents.Any(e => e.OperationId == s.Operation && e.Owner == s.Owner &&
                    e.ResultDigest == s.Digest && e.OriginalIssueId == s.Reverses &&
                    e.Spans.Any(r => Range(r) == new Segment(s.Root, s.Start, s.End)))) ||
                !SameRanges(netEvents.SelectMany(m => m.Spans), spent.Select(s => new ReturnStockSpanV1(s.Root, Format(s.Start), Format(s.End)))) ||
                spent.Sum(s => s.Reverses.HasValue ? s.Start - s.End : s.End - s.Start) != Number(balance.ConsumedNet) ||
                corrections.Any(c => !confirmed.Any(e => c.OriginalIssueId == e.OperationId && e.PoolId == c.PoolId &&
                    c.Spans.All(r => e.Spans.Any(s => Range(s).Contains(Range(r))))))) Uncertain("消耗或冲回缺少一致的库存依据");

            void Add(Segment span, string category, MatEvidence original, MatEvidence qualification, MatEvidence[] holds)
            {
                if (used.Any(s => s.Intersects(span)) || !CorrectRoot(span.Root)) { Uncertain("实物覆盖重复或来源不符"); return; }
                used.Add(span);
                var member = Digest(new { span.Root, From = Format(span.From), To = Format(span.To) });
                var quantity = Qty(span.To - span.From);
                members.Add(new(member, share.ShareKey, quantity, share.Scope, original));
                offsets.Add(new(Digest(new { member, original, category }), share.ShareKey, original, share.Scope,
                    quantity, category, plan.NeedNode, qualification, [member], [], holds));
            }
            foreach (var e in confirmed)
            {
                var restores = corrections.Where(c => c.OriginalIssueId == e.OperationId).SelectMany(c => c.Spans)
                    .Select(Range).ToArray();
                foreach (var original in e.Spans.Select(Range))
                {
                    // 只扣准确原耗用的逆向段。恢复到线边的 Claim 将按下方当前实物再分类。
                    var cursor = original.From;
                    var end = new Segment(original.Root, original.To, original.To);
                    foreach (var restore in restores.Where(original.Contains).OrderBy(s => s.From).Append(end))
                    {
                        if (restore.From < cursor) { Uncertain("消耗冲回区间重叠"); continue; }
                        if (cursor < restore.From)
                        {
                            consumed += restore.From - cursor;
                            Add(new(original.Root,cursor,restore.From), "CONFIRMED_CONSUMED_NET",
                                new(new(e.Owner, e.OperationId.ToString("D"), "1"), e.ResultDigest), e.Confirmation, []);
                        }
                        cursor = restore.To;
                    }
                }
            }

            foreach (var slice in open)
            {
                if (active.Length != 1 || !CorrectRoot(slice.Span.Root)) { Uncertain("预留保护或实物来源无法核实"); continue; }
                // 在原根上按所有端点切段。同份预留转到线边或已耗只选当前阶段，退回仍保留 Claim。
                var relevant = issues.Where(m => m.ClaimId == claim.ClaimId && m.PoolId == slice.PoolId).ToArray();
                var edges = relevant.SelectMany(m => m.Spans).Select(Range).Concat(closed.Select(c => c.Span))
                    .Concat(blocks).Where(slice.Span.Intersects).SelectMany(s => new[] { s.From, s.To })
                    .Append(slice.Span.From).Append(slice.Span.To).Where(p => p >= slice.Span.From && p <= slice.Span.To)
                    .Distinct().Order().ToArray();
                for (var i = 1; i < edges.Length; i++)
                {
                    var span = new Segment(slice.Span.Root, edges[i - 1], edges[i]);
                    var onLine = relevant.Where(m => m.Spans.Any(s => Range(s).Contains(span)) &&
                        !closed.Any(c => c.Issue == m.OperationId && c.Span.Contains(span))).ToArray();
                    if (onLine.Length > 1) { Uncertain("同一线边实物对应多次领料"); continue; }
                    if (onLine.Length == 1) { lineSpans.Add(span.Span); line += span.To - span.From; }
                    if (slice.Controls.Any(c => c.State == "HOLD") || blocks.Any(span.Intersects)) continue;
                    if (onLine is [var issue])
                        Add(span, "LINE_SIDE", new(new(issue.Owner, issue.OperationId.ToString("D"), "1"), issue.ResultDigest),
                            issue.Confirmation, active);
                    else Add(span, "RESERVED", active[0], claim.Grant, active);
                }
            }
        }

        // 同份额超额时整组都不能证明可抵，不截断、不借其他份额。原库存、占用保护和窗口保持原样。
        var excess = ExcessShares(shares, members);
        if (excess.Count != 0)
        {
            foreach (var key in excess) Uncertain($"份额 {key} 的覆盖量超过毛责任，抵扣依据待核对");
            members.RemoveAll(m => excess.Contains(m.ShareKey));
            offsets.RemoveAll(o => excess.Contains(o.ShareKey));
        }
        var total = shares.Sum(s => Number(s.GrossQuantity.Value));
        var residual = total - members.Sum(m => Number(m.Quantity.Value));
        if (residual < 0 || total + Number(t.Pending.Value) != Number(plan.Original.Value)) Uncertain("责任份额合计与原量不一致");
        var knowledge = unknown ? "UNKNOWN" : missing.Count > 0 ? "PARTIAL" : "KNOWN";
        var known = knowledge == "KNOWN";
        var protection = protections.OrderBy(p => Digest(p), StringComparer.Ordinal).ToArray();
        var vector = new MatEvidence[] { BindingProof(b), b.TransitionRef, t.WoReceipt, work, plan.SourceLineage,
            window.Authority, new(new("MES_MAT", b.MaterialObligationId.ToString("D"), head.Application.MaterialRevision),
                Digest(window with { Pages = pages })), new(new("WMS-STOCK-01", manifest.ContentDigest, "1"), manifest.ContentDigest) };
        var observation = new MatEvidence(new("MAT", Digest(vector), head.Application.MaterialRevision), Digest(new { vector, b }));
        var context = new MaterialContextV1(b, BindingProof(b), head.Application.MaterialRevision, vector, plan.Planned,
            demand, technical, t, head.Application, knowledge, known ? new(Format(residual), b.UnitRef) : null, unknown ? null : Qty(consumed),
            unknown ? null : Qty(line), unknown ? null : Qty(reserved), unknown ? null : Qty(returned), protection,
            pending.ToArray(), observation, known ? [] : [b.ExecutionScope], missing.ToArray());
        var native = new RemainingBasisV1(observation,
            b, plan.Planned, Qty(consumed), lineSpans.ToArray(), reservations.OrderBy(p => p.Ref.Id).ToArray(),
            pending.Select(OpenAction).ToArray(),
            shares.Select(s => new MatOffsetManifestV1(s.SourceObligationRef, s.ShareKey, s.CurrentRepresentativeRef, s.GrossQuantity)).ToArray(),
            protection, vector, known && ConvertStock(consumed, plan) == Number(plan.Planned.Value) && pending.Count == 0 && protection.Length == 0);
        return new(context, native, shares, offsets.ToArray(), members.ToArray(), window.Completeness,
            window, manifest.CutId, manifest.AnchorPoolId) { Lineage = plan.SourceLineage, NeedNode = plan.NeedNode };
    }
}
