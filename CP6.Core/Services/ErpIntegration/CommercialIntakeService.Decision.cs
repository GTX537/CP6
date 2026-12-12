using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Persistence;
using CP6.Core.Services.Common;
using CP6.Core.Services.Integration;
using Npgsql;
using static CP6.Core.Services.ErpIntegration.CommercialCanonicalV1;
using static CP6.Core.Services.ErpIntegration.CommercialProtectionStoreV1;
using static CP6.Core.Services.ErpIntegration.CommercialProtectionV1;
using static CP6.Core.Services.ErpIntegration.CommercialIntakeWireV1;

namespace CP6.Core.Services.ErpIntegration;

public sealed partial class CommercialIntakeService
{
    private sealed record Work(IcExecutionDefinitionV1 Definition, string Watermark, string Fingerprint);
    private sealed record CommandState(Work? Work, IcReceiptV1? Receipt, bool Aborted = false);
    private sealed record Audit(IcEvidenceRefV1 OwnerEvidence, IcOperatorV1 Actor, string ScopeStamp,
        IcDecisionV1 Input, IcContextV1 Context, IcExecutionRefV1 Execution);

    private static async Task<CP6Context> SharedCore(NpgsqlConnection db, NpgsqlTransaction tx, Guid tenant, CancellationToken ct) =>
        await DatabaseSharedContext.CreateAsync<CP6Context>(new(DatabaseProvider.PostgreSql), db, tx,
            DatabaseContextKind.Core, options => new(options, new TenantContext { CurrentTenantId = tenant }), ct);

    private async Task<CommandState?> Lookup(NpgsqlConnection db, NpgsqlTransaction tx, IcOperatorV1 actor, Access access,
        Guid operation, string? fingerprint, CancellationToken ct)
    {
        await using var sql = Command(db, tx, """
            SELECT c.actor,c.fingerprint,c.execution_cipher,c.receipt_cipher,r.legal,e.state
              FROM erp_integration.ic_command_v1 c JOIN erp_integration.ic_request_v1 r USING(tenant_id,h,v)
              LEFT JOIN erp_integration.ic_execution_v1 e ON e.tenant_id=c.tenant_id AND e.operation_id=c.operation_id
                AND e.consumer='MAIN_INTAKE' AND e.operation_kind='intake.decide'
             WHERE c.tenant_id=@t AND c.operation_id=@id
            """, ("t", actor.TenantId), ("id", operation));
        await using var read = await sql.ExecuteReaderAsync(ct);
        if (!await read.ReadAsync(ct)) return null;
        if (read.GetGuid(0) != actor.Actor || !access.Scope.LegalEntities.Contains(read.GetString(4))) throw Failure("FORBIDDEN");
        if (fingerprint != null && fingerprint != read.GetString(1)) throw Failure("COMMAND_CONFLICT");
        var id = operation.ToString("D");
        var executionState = read.IsDBNull(5) ? null : read.GetString(5);
        if ((executionState == "COMMITTED") == read.IsDBNull(3)) throw Failure("ORIGINAL_UNPROVEN");
        if (read.IsDBNull(3)) return new(store.Open<Work>(actor.TenantId, "work", id, (byte[])read[2]),
            null, executionState == "ABORTED");
        var cipher = (byte[])read[3];
        var input = Data(new { fingerprint = read.GetString(1) });
        await read.DisposeAsync();
        await using var core = await SharedCore(db, tx, actor.TenantId, ct);
        var original = await new MainOwnerOperationJournalV1(core).Read(OwnerId, operation, ct);
        if (original is not { State: "COMMITTED", Contract: CommercialOriginalV1.Intake } || original.Actor != actor.Actor ||
            !MainOwnerOperationJournalV1.Matches(original, input) ||
            !original.Result.AsSpan().SequenceEqual(MainOwnerOperationJournalV1.Encode(cipher))) throw Failure("ORIGINAL_UNPROVEN");
        return new(null, store.Open<IcReceiptV1>(actor.TenantId, "receipt", id, cipher));
    }

    public Task<IcCommandReadV1> ReadAsync(IcOperatorV1 actor, Guid operation, CancellationToken ct = default) =>
        AsUser(actor, "result", async (db, tx, access) =>
        {
            var state = await Lookup(db, tx, actor, access, operation, null, ct);
            var knowledge = state switch
            {
                { Receipt: not null } => "FOUND",
                { Aborted: true } => "UNPROVEN",
                null => "NOT_OBSERVED",
                _ => "IN_PROGRESS"
            };
            return new IcCommandReadV1(operation, knowledge, state?.Receipt, false);
        }, ct);

    private async Task<(Request Row, Preparation Prepared)> ValidateDecision(NpgsqlConnection db, NpgsqlTransaction tx,
        IcOperatorV1 actor, Access access, IcDecisionV1 input, string tag, CancellationToken ct)
    {
        var prepared = await Load<Preparation>(db, tx, actor, input.ContextId, "context", ct);
        var context = prepared.Context;
        var key = context.Locator;
        var row = await Recheck(db, tx, actor, access, new(key.HandoffId, key.RequestVersion, context.Detail), ct);
        if (context.ContextHash != input.ContextHash || context.EditEtag != tag || key != row.Locator ||
            input.ExpectedSlotVersion != context.SlotVersion || Version(row.Slot) != context.SlotVersion) throw Failure("STALE");
        await CheckDeadline(db, tx, context.ExpiresAt, ct);
        if (!context.AllowedDecisions.Contains(input.Outcome) || input.DecisionEvidence.Length is < 1 or > 100 ||
            input.DecisionEvidence.Any(x => x == null) || string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Length > 2000 ||
            (input.Outcome == "NEEDS_INFO" ? !input.MissingFieldCodes.SequenceEqual(prepared.Qualification.MissingCodes)
                : input.MissingFieldCodes.Length != 0) ||
            (input.Outcome == "REJECTED_FINAL" ? input.ErrorCode == null || !prepared.Qualification.RejectionCodes.Contains(input.ErrorCode)
                : input.ErrorCode != null)) throw Failure("COMMAND_INVALID");
        foreach (var proof in input.DecisionEvidence) CheckEvidence(proof);
        return (row, prepared);
    }

    public async Task<IcReceiptV1> ResumeDecisionAsync(IcOperatorV1 actor, Guid operation, CancellationToken ct = default)
    {
        var state = await AsUser(actor, "result", (db, tx, access) =>
            Lookup(db, tx, actor, access, operation, null, ct), ct) ?? throw Failure("REQUEST_NOT_AVAILABLE");
        if (state.Receipt != null) return state.Receipt with { Replayed = true };
        if (state.Aborted) throw Failure("EXECUTION_ABORTED");
        var original = state.Work!.Definition;
        return await DecideAsync(actor, operation, original.IfMatch ?? throw Failure("ORIGINAL_UNPROVEN"), original.OriginalInput, ct);
    }

    public async Task<IcReceiptV1> DecideAsync(IcOperatorV1 actor, Guid operation, string ifMatch, byte[] body,
        CancellationToken ct = default)
    {
        if (operation == Guid.Empty || ifMatch.Length is < 3 or > 1024 || ifMatch[0] != '"' || ifMatch[^1] != '"' ||
            ifMatch[1..^1].Any(c => c is '"' or ',' || char.IsControl(c))) throw Failure("COMMAND_INVALID");
        var bytes = body.ToArray();
        var input = Read<IcDecisionV1>(bytes);
        var t = actor.TenantId;
        var id = operation.ToString("D");
        var fingerprint = Digest("IC-COMMAND-1", new { actor, operation, ifMatch, bodyHash = CommercialOriginalV1.Hash(bytes) });
        var state = await AsUser(actor, "result", async (db, tx, access) =>
        {
            await LockKeyAsync(db, tx, "ic-operation", t, id, ct);
            var known = await Lookup(db, tx, actor, access, operation, fingerprint, ct);
            if (known?.Receipt != null) return known;
            if (known?.Aborted == true) throw Failure("EXECUTION_ABORTED");
            var write = await HoldAsync(db, tx, t, "decide", ct, actor.Actor);
            var (row, prepared) = await ValidateDecision(db, tx, actor, write, input, ifMatch, ct);
            var context = prepared.Context;
            if (known != null) return known;
            var subject = Subject(row.Wire);
            // 每个新原操作只创建一次执行。请求版本独立保存在效果键和受保护主题中。
            var definition = Freeze(t, "MAIN_INTAKE", "intake.decide", operation, "1", actor.Actor.ToString("D"),
                row.Locator.HandoffId.ToString("D") + "/" + row.Locator.RequestVersion, ifMatch, bytes,
                [new("CRM_HO", subject, MainIntakeNewEffect)], context.ExpiresAt, write.Scope.ConsumerRegistration);
            var work = new Work(definition, context.SourceObservation.SourceWatermark, fingerprint);
            await using var add = Command(db, tx, """
                INSERT INTO erp_integration.ic_command_v1
                    (tenant_id,operation_id,actor,h,v,fingerprint,execution_cipher,started_at,state)
                VALUES(@t,@op,@actor,@h,@v,@fp,@work,@now,'PREPARING')
                """, ("t", t), ("op", operation), ("actor", actor.Actor), ("h", row.Locator.HandoffId), ("v", row.Generation),
                ("fp", fingerprint), ("work", store.Seal(t, "work", id, work)), ("now", await store.NowAsync(db, tx, ct)));
            await add.ExecuteNonQueryAsync(ct);
            await Advance(db, tx, t, ct);
            return new CommandState(work, null);
        }, ct);
        if (state.Receipt != null) return state.Receipt with { Replayed = true };
        var pending = state.Work!;
        var definition = pending.Definition;
        var reference = definition.Execution;
        if (pending.Fingerprint != fingerprint || !definition.OriginalInput.AsSpan().SequenceEqual(bytes))
            throw Failure("COMMAND_CONFLICT");
        var current = await Execution.StartExecutionAsync(definition, ct);
        if (current.State.State == "PREPARING")
        {
            var participant = definition.Participants.Single();
            var key = ProtectionKey(reference, participant);
            var proof = await Authority.PrepareAsync(new(Contract, key, reference, participant.ParticipantAuthority,
                participant.Subject, participant.Purpose, pending.Watermark, definition.AdmissionDeadline,
                definition.ConsumerRegistration), ct);
            if (proof.Knowledge == "DENIED") throw Failure("SOURCE_DENIED");
            if (proof.Grant == null || proof.Grant.SourceControlWatermark != pending.Watermark) throw Failure("GRANT_UNPROVEN");
            current = await Execution.ReadyAsync(reference, [proof.Grant], ct);
        }
        if (current.State.State == "ABORTED") throw Failure("EXECUTION_ABORTED");
        return await AsUser(actor, "result", async (db, tx, access) =>
        {
            var known = await Lookup(db, tx, actor, access, operation, fingerprint, ct);
            if (known?.Receipt != null) return known.Receipt with { Replayed = true };
            var write = await HoldAsync(db, tx, t, "decide", ct, actor.Actor);
            var receipt = await Execution.CommitWithinAsync(db, tx, reference, async (_, _, token) =>
            {
                var (row, prepared) = await ValidateDecision(db, tx, actor, write, input, ifMatch, token);
                if (definition.Participants.Single().Subject != Subject(row.Wire) ||
                    definition.ConsumerRegistration != write.Scope.ConsumerRegistration) throw Failure("STALE");
                var answer = await Apply(db, tx, actor, write, row, prepared.Context, input, reference, fingerprint, token);
                await CheckDeadline(db, tx, Minimum(write.Scope.ValidUntil, prepared.Context.ExpiresAt), token);
                return new(answer.MainReceiptId, Data(answer));
            }, ct);
            return Read<IcReceiptV1>(receipt);
        }, ct);
    }

    private async Task<IcReceiptV1> Apply(NpgsqlConnection db, NpgsqlTransaction tx, IcOperatorV1 actor, Access access, Request row,
        IcContextV1 context, IcDecisionV1 input, IcExecutionRefV1 reference, string fingerprint, CancellationToken ct)
    {
        var t = actor.TenantId;
        var h = row.Locator.HandoffId;
        var operation = reference.OperationId;
        var issue = await Authority.HoldDecisionAsync(db, tx, actor, row.Wire, input, await store.NowAsync(db, tx, ct), ct);
        // 取号或等待共同门可能跨越观察时刻，回执时间取实际写入决定前的本地时钟。
        var now = await store.NowAsync(db, tx, ct);
        var route = issue.Route;
        if (route.TenantId != t || route.LegalEntityKey != row.Locator.LegalEntityKey || route.Authority != row.Locator.Authority ||
            route.Producer != route.Authority || route.Contract != CommercialOriginalV1.Intake || route.Consumer != "CRM_OPP" ||
            issue.Evidence.Authority != route.Authority || now < context.SourceObservation.ObservedAt) throw Failure("ORIGINAL_UNPROVEN");
        object Envelope(IcEvidenceRefV1 ownerEvidence) => new
        {
            schemaVersion = route.Contract,
            tenantId = t,
            issue.EventId,
            route.Producer,
            route.Epoch,
            source = row.Wire.Coordinates.Source,
            sequence = new { ordinal = "1", previousOrdinal = (string?)null, previousBusinessDigest = (string?)null },
            mainReceiptId = issue.ReceiptId,
            issue.IntakeId,
            input.Outcome,
            input.MissingFieldCodes,
            input.ErrorCode,
            retryableTechnical = false,
            ownerRecordedAt = now,
            ownerEvidence
        };
        var evidence = Authority.Sign("OPP-INTAKE/1", Data(Envelope(issue.Evidence)), issue.Evidence);
        if (evidence with { ProofRef = "" } != issue.Evidence with { ProofRef = "" }) throw Failure("ORIGINAL_UNPROVEN");
        var bytes = Data(Envelope(evidence));
        var result = CommercialOriginalV1.Capture(route, CommercialOriginalV1.Hash(bytes), bytes);
        var audit = new Audit(evidence, actor, access.Stamp, input, context, reference);
        var receipt = new IcReceiptV1(operation, "COMMITTED", route.Authority, row.Locator, issue.ReceiptId, issue.IntakeId,
            issue.EventId, now, null, false);
        var sealedReceipt = store.Seal(t, "receipt", operation.ToString("D"), receipt);
        await using var core = await SharedCore(db, tx, t, ct);
        await new MainOwnerOperationJournalV1(core).Store(OwnerId, route.Contract, operation, actor.Actor,
            Data(new { fingerprint }), sealedReceipt, [h], new
            {
                actor,
                operation,
                access.Stamp,
                context.ContextHash,
                requestBodyHash = row.Wire.BodyHash,
                result.BodyHash,
                result.Coordinates.BusinessDigest
            }, ct);
        await using var decision = Command(db, tx, """
            INSERT INTO erp_integration.ic_decision_v1 VALUES(@t,@h,@v,@op,@outcome,@receipt,@digest,@audit,@now);
            UPDATE erp_integration.ic_command_v1 SET state='COMMITTED',receipt_cipher=@answer
             WHERE tenant_id=@t AND operation_id=@op AND state='PREPARING'
            """, ("t", t), ("h", h), ("v", row.Generation), ("op", operation), ("outcome", input.Outcome),
            ("receipt", issue.ReceiptId), ("digest", result.Coordinates.BusinessDigest), ("now", now),
            ("audit", store.Seal(t, "decision", issue.ReceiptId, audit)), ("answer", sealedReceipt));
        if (await decision.ExecuteNonQueryAsync(ct) != 2) throw Failure("STALE");
        if (issue.IntakeId != null)
        {
            using var doc = JsonDocument.Parse(row.Wire.OriginalBytes());
            var requirement = doc.RootElement.GetProperty("intent").GetProperty("requirement");
            await using var intake = Command(db, tx, """
                INSERT INTO erp_integration.ic_intake_v1(tenant_id,h,v,intake_id,responsibility_group,requirement_cipher)
                VALUES(@t,@h,@v,@id,@group,@requirement)
                """, ("t", t), ("h", h), ("v", row.Generation), ("id", issue.IntakeId), ("group", Guid.NewGuid()),
                ("requirement", store.Seal(t, "requirement", issue.IntakeId, requirement)));
            await intake.ExecuteNonQueryAsync(ct);
        }
        var trust = new IcTrustV1(route.Authority, t, route.Producer, route.Contract, route.Epoch,
            route.Producer, evidence.ProofRef, now);
        await RecordResult(db, tx, result, trust, ct);
        await using var dispatch = Command(db, tx, """
            INSERT INTO erp_integration.ic_outbox_v1 VALUES(@t,@h,@v,@producer,@contract,@epoch,@event,@now,NULL);
            UPDATE erp_integration.ic_inbox_v1 SET state='DECIDED' WHERE tenant_id=@t AND h=@h AND v=@v AND state='RECEIVED'
            """, ("t", t), ("h", h), ("v", row.Generation), ("producer", route.Producer), ("contract", route.Contract),
            ("epoch", route.Epoch), ("event", issue.EventId), ("now", now));
        if (await dispatch.ExecuteNonQueryAsync(ct) < 2) throw Failure("STALE");
        await Execution.PublishWithinAsync(db, tx, result, new(route.Authority, "1", "MAIN_INTAKE_V1", result.BodyHash,
            "MAIN_INTAKE", access.Scope.Generation, route.Epoch), ct);
        return receipt;
    }
}
