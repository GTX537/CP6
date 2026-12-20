using System.Globalization;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Entity.Contracts.FinCredit;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static CP6.Core.Services.Fin.CreditIdentityWireV1;

namespace CP6.Core.Services.Fin;

public sealed record CreditEvaluationSubjectV1(CreditScopeV1 Scope, CreditRefV1 PartnerRef, CreditRefV1 OrderRef,
    string OrderVersion, string Action, CreditMoneyV1? ActionAmount, string? LineageKey, CreditRefV1? CurrentStageRef,
    string? CurrentCommittedPolicyAmount, string? TargetCommittedPolicyAmount, string? ExposureDeltaPolicyAmount,
    CreditRefV1[] LineScheduleRefs, CreditRefV1[] SourceRefs, CreditRefV1? OrderSource);

public sealed record CreditEvaluateCommandV1(string CommandId, CreditEvaluationSubjectV1 Subject, string RequestedAsOf,
    CreditPolicyRefV1 ExpectedPolicyRef, string ExpectedOrderVersion, string ExpectedPartnerVersion,
    CreditRefV1 PermissionSnapshotRef, CreditRefV1? PredecessorEvaluationRef, string? SuccessorReason, string BodyHash);

public sealed record CreditCommandQueryRefV1(string CommandId, string Method, string CanonicalRoute);
public sealed record CreditEvaluationFactV1(string EvaluationId, string RootEvaluationId, string Revision,
    CreditRefV1? PredecessorRef, string? SuccessorReason, CreditEvaluationSubjectV1 Subject, CreditPolicyRefV1 PolicyRef,
    CreditRefV1? ExposureRef, string? LimitPolicyAmount, string? RequestedPolicyAmount, string? ProjectedPolicyAmount,
    string Outcome, string[] ReasonCodes, bool ExceptionRequired, string EvaluatedAt, string ExpiresAt, string Digest);
public sealed record CreditEvaluationViewV1(CreditEvaluationFactV1 Evaluation, CreditExposureViewV1 Exposure)
{
    public bool ReservationAllowed => false;
    public bool IsExecutionPermit => false;
}
public sealed record CreditEvaluationResultV1(string CommandId, string OperationId, string Status,
    CreditRefV1 EvaluationRef, CreditEvaluationViewV1 Evaluation, CreditRefV1 ReceiptRef, CreditCommandQueryRefV1 CommandQueryRef);
public sealed record CreditEvaluationTerminalV1(string Kind, CreditEvaluationResultV1 Value);

public sealed partial class CreditExposureOwnerV1
{
    public const string EvaluationRoute = "/api/fin/credit/v1/evaluations";
    private const string JournalOwner = "FIN-CREDIT";
    private const string EvaluationContract = "FIN-CREDIT-EVALUATION/1";
    private const string SuccessorContract = "FIN-CREDIT-EVALUATION-SUCCESSOR/1";

    private sealed record StoredEvaluation(Guid LedgerId, Guid PartnerId, Guid OrderId, Guid[] DisclosedOrders,
        ArSourceCutV1? ArCut, CreditEvaluationResultV1 Result);
    private sealed record EvaluationOriginalBytes(byte[] Body);

    public Task<CreditEvaluationResultV1> EvaluateAsync(Guid context, CreditEvaluateCommandV1 command, CancellationToken ct)
    {
        var canonical = ValidateCommand(command);
        return RetryOriginal(() => Run<CreditEvaluationResultV1>(context, ExposureAction, allowRedaction: false,
            async (access, scope, token) =>
            {
                var orderId = Guid.ParseExact(canonical.Subject.OrderRef.Id, "D");
                var partnerId = Guid.ParseExact(canonical.Subject.PartnerRef.Id, "D");
                var operation = OperationId(scope.Ledger.Id, access.ActorId, canonical.CommandId);
                var body = CommandBytes(canonical);
                var existing = await journal.Read(JournalOwner, operation, token);
                if (existing is not null)
                {
                    await access.ActionAsync(OperationsOwnerV1.FinCost, ResultAction, token);
                    var prior = await Disclose(context, access, scope, existing, token);
                    if (!MainOwnerOperationJournalV1.Matches(existing, body)) throw Error("COMMAND_KEY_REUSED", 409);
                    return prior.Result;
                }

                try { await access.ActionAsync(OperationsOwnerV1.FinCost, EvaluateAction, token); }
                catch (OrderPriceCorrectionException error) when (error.Status == 403) { throw Error("CREDIT_WRITE_DENIED", 403); }
                operations.RequireOriginalFinanceActor();
                var partner = await ReadPartner(context, access, scope, partnerId, null, token);
                var inventory = await sales.Inventory(partner.Key, access.ActorId, token);
                var order = inventory.Orders.SingleOrDefault(item => item.OrderId == orderId)
                    ?? await sales.Order(orderId, access.ActorId, token);
                if (order.CustomerKey != partner.Key) throw GlSourceWireV1.Hidden();
                var asOf = ParseAsOf(canonical.RequestedAsOf, clock.GetUtcNow());
                var policy = await policies.EffectiveInUowAsync(scope.Ledger.Id, access.ActorId, canonical.Subject.Action, asOf, token)
                    ?? throw Error("POLICY_UNAVAILABLE");
                if (CreditPolicyWireV1.Reference(policy) != canonical.ExpectedPolicyRef) throw Error("POLICY_CHANGED", 412);
                if (PermissionReference(access) != canonical.PermissionSnapshotRef) throw GlSourceWireV1.Hidden();
                if (PartnerReference(partner)?.Version != canonical.ExpectedPartnerVersion) throw Error("PARTNER_CHANGED", 412);
                var cut = await ReadCut(scope.Ledger, partner, inventory, policy, access.ActorId, asOf, token);
                var subject = OrderSubject(policy, partner, order, cut, canonical.Subject.Action)
                    ?? throw Error("ORDER_SOURCE_UNPROVEN");
                if (subject.OrderVersion != canonical.ExpectedOrderVersion
                    || !Bytes(Normalize(subject), normalize: true).AsSpan().SequenceEqual(Bytes(canonical.Subject, normalize: true)))
                    throw Error("ORDER_CHANGED", 412);

                // 命令锁只在源、政策和伙伴门之后取得。同一原键争用由原结果表的唯一约束裁决。
                var lockKey = $"FIN-CREDIT/1:EVALUATION:{operation:D}";
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey},0))", token);
                var predecessor = await ReadPredecessor(context, access, scope, canonical, orderId, partnerId, cut, subject, token);
                var evaluation = MakeEvaluation(operation, subject, policy, partner, cut, canonical, predecessor);
                var result = MakeResult(canonical.CommandId, operation, evaluation, cut.View, body);
                var original = new StoredEvaluation(scope.Ledger.Id, partnerId, orderId,
                    inventory.Orders.Select(item => item.OrderId).Append(orderId).Distinct().Order().ToArray(), cut.Ar?.Cut, result);
                await PersistEvaluation(access.ActorId, operation, original, body, predecessor, token);
                return result;
            }, ct), ct);
    }

    public Task<CreditEvaluationViewV1> EvaluationAsync(Guid context, Guid id, CancellationToken ct) =>
        Run<CreditEvaluationViewV1>(context, ResultAction, allowRedaction: false, async (access, scope, token) =>
        {
            var original = await journal.ReadCommitted(JournalOwner, id, token);
            if (original is { Contract: BookingContract, State: "COMMITTED" } && original.Actor == access.ActorId)
            {
                var booking = await bookings.Find(scope.Ledger.Id, id, "command", token);
                if (booking?.Result.Evaluation is not { } evaluation) throw GlSourceWireV1.Hidden();
                await DiscloseBooking(context, access, scope, booking, token);
                return evaluation;
            }
            return (await Disclose(context, access, scope, original, token)).Result.Evaluation;
        }, ct);

    public Task<CreditEvaluationTerminalV1> CommandAsync(Guid context, string id, string? method, string? canonicalRoute,
        CancellationToken ct) =>
        Run<CreditEvaluationTerminalV1>(context, ResultAction, allowRedaction: false, async (access, scope, token) =>
        {
            if (!CanonicalGuid(id, out _) || method != "POST" || canonicalRoute != EvaluationRoute) throw GlSourceWireV1.Hidden();
            var original = await journal.Read(JournalOwner, OperationId(scope.Ledger.Id, access.ActorId, id), token);
            var stored = await Disclose(context, access, scope, original, token);
            return new("EVALUATION", stored.Result);
        }, ct);

    internal static string BodyHash(CreditEvaluateCommandV1 command)
        => HashWithout(command with { Subject = Normalize(command.Subject) }, "bodyHash");

    private static string HashWithout(object value, string field)
    {
        var properties = JsonSerializer.SerializeToElement(value, CreditIdentityWireV1.Json)
            .EnumerateObject().Where(property => property.Name != field)
            .ToDictionary(property => property.Name, property => property.Value, StringComparer.Ordinal);
        return Hash(Bytes(properties, normalize: true));
    }

    private static CreditEvaluateCommandV1 ValidateCommand(CreditEvaluateCommandV1 command)
    {
        if (!CanonicalGuid(command.CommandId, out _)) throw Error("IDEMPOTENCY_OR_PRECONDITION_REQUIRED", 428);
        var subject = command.Subject;
        if (!Scope(subject.Scope) || !Ref(subject.OrderRef) || !Ref(subject.PartnerRef)
            || !CanonicalGuid(subject.OrderRef.Id, out _) || !CanonicalGuid(subject.PartnerRef.Id, out _)
            || !Id(subject.OrderVersion) || subject.LineScheduleRefs.Length > 20_000 || subject.SourceRefs.Length > 20_000
            || subject.LineScheduleRefs.Any(reference => !Ref(reference)) || subject.SourceRefs.Any(reference => !Ref(reference))
            || subject.CurrentStageRef is not null && !Ref(subject.CurrentStageRef)
            || subject.OrderSource is not null && !Ref(subject.OrderSource)) throw Error("CREDIT_SUBJECT_INVALID", 400);
        RequireAction(subject.Action);
        if (!Ref(command.PermissionSnapshotRef) || command.ExpectedPolicyRef is null
            || !Id(command.ExpectedOrderVersion) || !Id(command.ExpectedPartnerVersion))
            throw Error("IDEMPOTENCY_OR_PRECONDITION_REQUIRED", 428);
        if ((command.PredecessorEvaluationRef is null) != (command.SuccessorReason is null)
            || command.PredecessorEvaluationRef is { } reference && (!Ref(reference) || !CanonicalGuid(reference.Id, out _))
            || command.SuccessorReason is not (null or "COMPLETE_CUT" or "POLICY_CHANGE" or "ORDER_CHANGE" or "SOURCE_CORRECTION"))
            throw Error("CREDIT_PREDECESSOR_INVALID", 400);
        ValidateAmount(subject.ActionAmount?.Amount, "/subject/actionAmount/amount", CreditAmountProfile.NonNegative);
        ValidateAmount(subject.CurrentCommittedPolicyAmount, "/subject/currentCommittedPolicyAmount", CreditAmountProfile.NonNegative);
        ValidateAmount(subject.TargetCommittedPolicyAmount, "/subject/targetCommittedPolicyAmount", CreditAmountProfile.NonNegative);
        ValidateAmount(subject.ExposureDeltaPolicyAmount, "/subject/exposureDeltaPolicyAmount", CreditAmountProfile.Signed);
        if (!HashText(command.BodyHash) || command.BodyHash != BodyHash(command)) throw Error("CREDIT_BODY_HASH_INVALID", 400);
        return command with { Subject = Normalize(subject) };
    }

    private static void ValidateAmount(string? value, string path, CreditAmountProfile profile)
    {
        if (value is null) return;
        try { CreditAmount.Parse(value, profile); }
        catch (FormatException) { throw Error("INVALID_MONEY " + path, 400); }
    }

    private static CreditEvaluationSubjectV1 Normalize(CreditEvaluationSubjectV1 subject) =>
        subject with
        {
            LineScheduleRefs = SortRefs(subject.LineScheduleRefs),
            SourceRefs = SortRefs(subject.SourceRefs)
        };

    private static CreditRefV1[] SortRefs(IEnumerable<CreditRefV1> refs)
        => refs.OrderBy(x => x.Owner, StringComparer.Ordinal).ThenBy(x => x.Type, StringComparer.Ordinal)
            .ThenBy(x => x.Id, StringComparer.Ordinal).ThenBy(x => x.Version, StringComparer.Ordinal)
            .ThenBy(x => x.Purpose, StringComparer.Ordinal).ThenBy(x => x.Digest, StringComparer.Ordinal).ToArray();

    private static byte[] CommandBytes(CreditEvaluateCommandV1 command) => Bytes(command, normalize: true);

    private static Guid OperationId(Guid ledger, Guid actor, string id) =>
        CreditExposureDirectoryV1.StableId("EVALUATION_COMMAND", new { ledger, actor, id, Route = EvaluationRoute });

    private static Guid SuccessorId(Guid ledger, string id) =>
        CreditExposureDirectoryV1.StableId("EVALUATION_SUCCESSOR", new { ledger, id });

    public static bool CanonicalGuid(string? value, out Guid id)
        => Guid.TryParseExact(value, "D", out id) && id != Guid.Empty && value == id.ToString("D");

    private async Task<StoredEvaluation> Disclose(Guid context, OperationsAccessV1 access, ReadScope scope,
        MainOwnerOperationJournalV1.Original? row, CancellationToken ct)
    {
        // 缺键与不可见都走同一个业务错误。先重核原证据，再允许重放或冲突回应。
        if (row is not { Contract: EvaluationContract, State: "COMMITTED" } || row.Actor != access.ActorId)
            throw GlSourceWireV1.Hidden();
        var bytes = JsonSerializer.Deserialize<EvaluationOriginalBytes>(row.Result)
            ?? throw Error("CREDIT_ORIGINAL_UNAVAILABLE", 503);
        var original = JsonSerializer.Deserialize<StoredEvaluation>(bytes.Body)
            ?? throw Error("CREDIT_ORIGINAL_UNAVAILABLE", 503);
        if (original.LedgerId != scope.Ledger.Id) throw GlSourceWireV1.Hidden();
        var partner = await ReadPartner(context, access, scope, original.PartnerId, null, ct);
        if (partner.Source.Availability == "NOT_AUTHORIZED") throw GlSourceWireV1.Hidden();
        foreach (var id in original.DisclosedOrders)
            await sales.Order(id, access.ActorId, ct);
        var ledger = await store.LockReadableLedger(scope.Ledger.Id, access.ActorId, ct);
        var saved = original.ArCut;
        var query = saved is { FrontierProof: not null }
            ? new ArSourceQueryV1(saved.AsOf, saved.KnowledgeCut, saved.CommitSequence, saved.FrontierProof)
            : new ArSourceQueryV1(scope.Ledger.BusinessDate);
        await ar.ReadInUowAsync(ledger.Scope(db.CurrentTenantId), access.ActorId, query, ct);
        return original;
    }

    private async Task<StoredEvaluation?> ReadPredecessor(Guid context, OperationsAccessV1 access, ReadScope scope,
        CreditEvaluateCommandV1 command, Guid order, Guid partner, Cut cut, CreditEvaluationSubjectV1 subject, CancellationToken ct)
    {
        if (command.PredecessorEvaluationRef is not { } reference) return null;
        await access.ActionAsync(OperationsOwnerV1.FinCost, ResultAction, ct);
        var row = await journal.Read(JournalOwner, Guid.ParseExact(reference.Id, "D"), ct);
        var predecessor = await Disclose(context, access, scope, row, ct);
        if (predecessor.PartnerId != partner || predecessor.OrderId != order || predecessor.Result.EvaluationRef != reference
            || predecessor.Result.Evaluation.Evaluation.Subject.Action != subject.Action) throw GlSourceWireV1.Hidden();
        var previous = predecessor.Result.Evaluation.Evaluation;
        var permitted = command.SuccessorReason switch
        {
            "COMPLETE_CUT" => previous.Outcome == "UNKNOWN" && cut.View.Completeness == "COMPLETE"
                              && subject.ExposureDeltaPolicyAmount is not null,
            "POLICY_CHANGE" => previous.PolicyRef != command.ExpectedPolicyRef,
            "ORDER_CHANGE" => previous.Subject.OrderRef != subject.OrderRef,
            "SOURCE_CORRECTION" => predecessor.Result.Evaluation.Exposure.Digest != cut.View.Digest,
            _ => false
        };
        if (!permitted || await journal.Read(JournalOwner, SuccessorId(scope.Ledger.Id, reference.Id), ct) is not null)
            throw Error("EVALUATION_SUCCESSOR_CONFLICT", 409);
        return predecessor;
    }

    private async Task PersistEvaluation(Guid actor, Guid operation, StoredEvaluation original, byte[] body,
        StoredEvaluation? predecessor, CancellationToken ct)
    {
        try
        {
            if (predecessor is not null)
            {
                var edge = new { Previous = predecessor.Result.EvaluationRef, Next = original.Result.EvaluationRef };
                await journal.Store(JournalOwner, SuccessorContract, SuccessorId(original.LedgerId, edge.Previous.Id), actor,
                    Bytes(edge), edge, [original.PartnerId, original.OrderId], new { Kind = "CREDIT_EVALUATION_SUCCESSOR" }, ct);
            }
            // 已启用新写者后，观察结果本身也属于不能丢弃的新原件。
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cp6_fin_credit_v1.writer_epochs SET effect_count=effect_count+1
                WHERE tenant_id={db.CurrentTenantId} AND ledger_id={original.LedgerId} AND partner_id={original.PartnerId}
                    AND state IN ('ACTIVE','SEALED')
                """, ct);
            // 共享原结果账的约束会把外层结果转为 jsonb。原业务字节可能含 PostgreSQL text 无法表示的外域标识。
            var originalBytes = new EvaluationOriginalBytes(MainOwnerOperationJournalV1.Encode(original));
            await journal.Store(JournalOwner, EvaluationContract, operation, actor, body, originalBytes,
                [original.PartnerId, original.OrderId], new { Kind = "CREDIT_EVALUATION", original.Result.Evaluation.Evaluation.Outcome }, ct);
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.UniqueViolation
            && error.SchemaName == "cp6_main_owner_v1" && error.TableName == "operations")
        {
            throw Error("CREDIT_RETRY_ORIGINAL_LOOKUP", 503);
        }
    }

    private static async Task<T> RetryOriginal<T>(Func<Task<T>> run, CancellationToken ct)
    {
        try { return await run(); }
        catch (OrderPriceCorrectionException error) when (error.Message == "CREDIT_RETRY_ORIGINAL_LOOKUP")
        { ct.ThrowIfCancellationRequested(); }
        try { return await run(); }
        catch (OrderPriceCorrectionException error) when (error.Message == "CREDIT_RETRY_ORIGINAL_LOOKUP")
        { throw Error("TECHNICAL_RETRY", 503); }
    }

    private CreditEvaluationFactV1 MakeEvaluation(Guid operation, CreditEvaluationSubjectV1 subject, CreditPolicyVersionV1 policy,
        Partner partner, Cut cut, CreditEvaluateCommandV1 command, StoredEvaluation? predecessor)
    {
        var now = clock.GetUtcNow();
        var id = operation.ToString("D");
        var prior = predecessor?.Result.Evaluation.Evaluation;
        var revision = prior is null ? "1" : (long.Parse(prior.Revision, CultureInfo.InvariantCulture) + 1)
            .ToString(CultureInfo.InvariantCulture);
        var limit = ResolveLimit(policy, partner.Source);
        var exposure = cut.View.Digest is { } digest
            ? new CreditRefV1(JournalOwner, "CreditExposureSnapshot", CreditExposureDirectoryV1.StableId("CUT", digest).ToString("D"),
                "1", "CREDIT_EXPOSURE", digest)
            : null;
        var (outcome, projected, reason) = EvaluateLimit(subject, limit, cut.View);
        var draft = new CreditEvaluationFactV1(id, prior?.RootEvaluationId ?? id, revision,
            command.PredecessorEvaluationRef, command.SuccessorReason, subject, CreditPolicyWireV1.Reference(policy), exposure,
            limit.Limit, subject.ExposureDeltaPolicyAmount, projected, outcome, reason is null ? [] : [reason],
            outcome == "HOLD", UtcText(now), UtcText(now.AddSeconds(policy.ReservationTtlSeconds)), "");
        return draft with { Digest = HashWithout(draft, "digest") };
    }

    internal static (string Outcome, string? Projected, string? Reason) EvaluateLimit(CreditEvaluationSubjectV1 subject,
        CreditLimitResultV1 limit, CreditExposureViewV1 cut)
    {
        if (subject.ExposureDeltaPolicyAmount is null || cut.TotalExposure.Value is null || cut.Completeness != "COMPLETE")
            return ("UNKNOWN", null, cut.ReasonCodes.FirstOrDefault() ?? "ORDER_SOURCE_UNPROVEN");
        var delta = ParseAmount(subject.ExposureDeltaPolicyAmount);
        var projected = ParseAmount(cut.TotalExposure.Value.Amount).Add(delta);
        string amount;
        try { amount = projected.ToFieldString(CreditAmountProfile.Signed); }
        catch (FormatException) { return ("UNKNOWN", null, "EXPOSURE_AMOUNT_OUT_OF_RANGE"); }
        return limit.Disposition switch
        {
            "EXPLICIT_UNLIMITED" when limit.UnlimitedReasonRef is not null => ("PASS", amount, null),
            "FINITE" when delta.Coefficient.Sign <= 0 || projected.CompareTo(ParseAmount(limit.Limit!)) <= 0 => ("PASS", amount, null),
            "FINITE" => ("REJECT", amount, "CREDIT_LIMIT_EXCEEDED"),
            "BLOCK" or "ZERO" when delta.Coefficient.Sign > 0 => ("REJECT", amount, "CREDIT_LIMIT_EXCEEDED"),
            "BLOCK" or "ZERO" => ("PASS", amount, null),
            "MANUAL_REVIEW" => ("HOLD", amount, "EXCEPTION_REQUIRED"),
            _ => ("UNKNOWN", amount, "LIMIT_MODE_UNRESOLVED")
        };
    }

    private static CreditEvaluationResultV1 MakeResult(string command, Guid operation, CreditEvaluationFactV1 evaluation,
        CreditExposureViewV1 view, byte[] body)
    {
        var id = operation.ToString("D");
        var evaluationRef = new CreditRefV1(JournalOwner, "CreditEvaluation", id, evaluation.Revision, "CREDIT_EVALUATION", evaluation.Digest);
        var receipt = new CreditRefV1(JournalOwner, "CreditCommandReceipt", id, "1", "EVALUATION",
            Digest("FIN-CREDIT/1/RECEIPT", new { command, route = EvaluationRoute, fingerprint = Hash(body), evaluationRef }));
        return new(command, id, "APPLIED", evaluationRef, new(evaluation, view), receipt, new(command, "POST", EvaluationRoute));
    }

    private static CreditEvaluationSubjectV1? OrderSubject(CreditPolicyVersionV1? policy, Partner partner,
        CreditSalesOrderV1 order, Cut cut, string action)
    {
        if (policy is null || PartnerReference(partner) is not { } bp || order.NativeVersion is null) return null;
        var version = order.NativeVersion;
        var orderRef = new CreditRefV1(OrderSourceReader.RequirementSourceOwner, "SalesOrder", order.OrderId.ToString("D"),
            version, "CREDIT_SUBJECT", order.Digest);
        var schedules = SortRefs(order.Schedules.Select(item => new CreditRefV1(OrderSourceReader.RequirementSourceOwner,
            "SalesOrderSchedule", item.ScheduleId, item.OrderVersion, "CREDIT_SCHEDULE", item.ScheduleDigest)));
        var sources = SortRefs(order.Schedules.Select(item => new CreditRefV1(OrderSourceReader.RequirementSourceOwner,
            "SalesConfirmation", item.ScheduleId, item.OrderVersion, "CREDIT_SOURCE", item.ConfirmationDigest)));
        string? current = null, target = null, delta = null;
        if (order.Complete && order.Amount is not null && order.Currency == policy.PolicyCurrency
            && cut.Directory is { } directory && cut.View.Completeness == "COMPLETE")
        {
            var heads = directory.Body.Lineages.Where(row => row.Schedule.OrderId == order.OrderId)
                .GroupBy(row => row.LineageId).Select(rows => rows.MaxBy(row => row.Revision)!).ToArray();
            var committed = CreditAmount.Sum(heads.Where(row => row.Stage is "ORDER_UNBILLED" or "AR_OPEN")
                .Select(row => ParseAmount(row.CommittedAmount)));
            try
            {
                var requested = action == "SHIP_AUTHORIZE" ? committed : ParseAmount(order.Amount);
                current = committed.ToFieldString(CreditAmountProfile.NonNegative);
                target = requested.ToFieldString(CreditAmountProfile.NonNegative);
                delta = requested.Subtract(committed).ToFieldString(CreditAmountProfile.Signed);
            }
            catch (FormatException) { current = target = delta = null; }
        }
        return new(policy.Scope, bp, orderRef, version, action,
            order.Currency is not null && order.Amount is not null ? new(order.Currency, order.Amount) : null,
            null, null, current, target, delta, schedules, sources, order.Complete ? orderRef : null);
    }
}
