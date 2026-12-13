using System.Security.Cryptography;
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
    private sealed record Submitted(string Tag, IcDecisionV1 Decision);
    private sealed record CommandKey(Guid Version, byte[] Cipher, string Fingerprint);

    // 每个命令独立生成并封装一个版本。读取历史一律打开原版本，不能用当前版本补签。
    private CommandKey CreateKey(IcOperatorV1 actor, Guid operation, Guid execution, Guid h, long v, Submitted input)
    {
        var version = Guid.NewGuid();
        var key = RandomNumberGenerator.GetBytes(32);
        try
        {
            var cipher = store.Seal(actor.TenantId, "command-mac-v1", version.ToString("D"), key);
            return new(version, cipher, Convert.ToHexStringLower(Mac(key, version, actor, operation, execution, h, v, input)));
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private static byte[] Mac(byte[] key, Guid version, IcOperatorV1 actor, Guid operation, Guid execution, Guid h, long v,
        Submitted input) => HMACSHA256.HashData(key, Data(new
        {
            domain = "IC-INTAKE-COMMAND-HMAC-SHA256-1",
            keyVersion = version,
            actor.TenantId,
            actorKind = "USER",
            actorSubject = actor.Actor,
            operationKind = "intake.decide",
            operationId = operation,
            executionId = execution,
            method = "POST",
            path = "/api/main/v1/commercial-intakes/decisions",
            handoffId = h,
            requestVersion = Version(v),
            ifMatch = input.Tag,
            body = input.Decision
        }));

    private void Authenticate(CommandKey saved, Work work, IcOperatorV1 actor, Guid operation, Guid execution,
        Guid h, long v, Submitted? submitted)
    {
        var original = work.Definition;
        if (original.Execution.OperationId != execution || original.Execution.TenantId != actor.TenantId ||
            original.ActorSubject != actor.Actor.ToString("D") || original.IfMatch == null ||
            original.EffectKey != h.ToString("D") + "/" + Version(v) || saved.Fingerprint != work.Fingerprint ||
            !CommercialWireV1.IsDigest(saved.Fingerprint)) throw Failure("ORIGINAL_UNPROVEN");
        var input = new Submitted(original.IfMatch, Read<IcDecisionV1>(original.OriginalInput));
        var key = store.Open<byte[]>(actor.TenantId, "command-mac-v1", saved.Version.ToString("D"), saved.Cipher);
        try
        {
            var expected = Convert.FromHexString(saved.Fingerprint);
            bool Matches(Submitted candidate) => CryptographicOperations.FixedTimeEquals(expected,
                Mac(key, saved.Version, actor, operation, execution, h, v, candidate));
            if (key.Length != 32 || !Matches(input)) throw Failure("ORIGINAL_UNPROVEN");
            if (submitted != null && !Matches(submitted)) throw Failure("COMMAND_CONFLICT");
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    // 仅 PostgreSQL 已确认整笔回滚的两个 SQLSTATE 可有限重入。网络故障和提交未知交原键读取。
    private static async Task<T> RetryRollback<T>(Func<Task<T>> run, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { return await run(); }
            catch (PostgresException ex) when (attempt < 3 && ex.SqlState is PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(10 * attempt), ct);
            }
        }
    }

    private sealed record CommandState(Work? Work, IcReceiptV1? Receipt, bool Aborted = false);
    private sealed record Audit(IcEvidenceRefV1 OwnerEvidence, IcOperatorV1 Actor, string ScopeStamp,
        IcDecisionV1 Input, IcContextV1 Context, IcExecutionRefV1 Execution);

    private static async Task<CP6Context> SharedCore(NpgsqlConnection db, NpgsqlTransaction tx, Guid tenant, CancellationToken ct) =>
        await DatabaseSharedContext.CreateAsync<CP6Context>(new(DatabaseProvider.PostgreSql), db, tx,
            DatabaseContextKind.Core, options => new(options, new TenantContext { CurrentTenantId = tenant }), ct);

    private async Task<CommandState?> Lookup(NpgsqlConnection db, NpgsqlTransaction tx, IcOperatorV1 actor, Access access,
        Guid operation, Submitted? submitted, CancellationToken ct)
    {
        await using var sql = Command(db, tx, """
            SELECT c.execution_id,c.fingerprint,c.execution_cipher,c.receipt_cipher,r.legal,e.state,
                   c.h,c.v,c.key_version,c.mac_cipher
              FROM erp_integration.ic_command_v1 c JOIN erp_integration.ic_request_v1 r USING(tenant_id,h,v)
              LEFT JOIN erp_integration.ic_execution_v1 e ON e.tenant_id=c.tenant_id AND e.operation_id=c.execution_id
                AND e.consumer='MAIN_INTAKE' AND e.operation_kind='intake.decide'
             WHERE c.tenant_id=@t AND c.actor=@actor AND c.operation_id=@id
            """, ("t", actor.TenantId), ("actor", actor.Actor), ("id", operation));
        await using var read = await sql.ExecuteReaderAsync(ct);
        if (!await read.ReadAsync(ct)) return null;
        if (!access.Scope.LegalEntities.Contains(read.GetString(4))) throw Failure("FORBIDDEN");
        var execution = read.GetGuid(0);
        var id = execution.ToString("D");
        var work = store.Open<Work>(actor.TenantId, "work", id, (byte[])read[2]);
        Authenticate(new(read.GetGuid(8), (byte[])read[9], read.GetString(1)), work, actor, operation, execution,
            read.GetGuid(6), read.GetInt64(7), submitted);
        var executionState = read.IsDBNull(5) ? null : read.GetString(5);
        if ((executionState == "COMMITTED") == read.IsDBNull(3)) throw Failure("ORIGINAL_UNPROVEN");
        if (read.IsDBNull(3)) return new(work, null, executionState == "ABORTED");
        var cipher = (byte[])read[3];
        var input = Data(new { fingerprint = read.GetString(1) });
        await read.DisposeAsync();
        await using var core = await SharedCore(db, tx, actor.TenantId, ct);
        var original = await new MainOwnerOperationJournalV1(core).Read(OwnerId, execution, ct);
        if (original is not { State: "COMMITTED", Contract: CommercialOriginalV1.Intake } || original.Actor != actor.Actor ||
            !MainOwnerOperationJournalV1.Matches(original, input) ||
            !original.Result.AsSpan().SequenceEqual(MainOwnerOperationJournalV1.Encode(cipher))) throw Failure("ORIGINAL_UNPROVEN");
        return new(null, store.Open<IcReceiptV1>(actor.TenantId, "receipt", id, cipher));
    }

    public Task<IcCommandReadV1> ReadAsync(IcOperatorV1 actor, Guid operation, CancellationToken ct = default) =>
        AsUser(actor, "result", async (db, tx, access) =>
        {
            CommandState? state;
            try { state = await Lookup(db, tx, actor, access, operation, null, ct); }
            catch (CommercialProtocolException ex) when (ex.Code == "ORIGINAL_UNPROVEN")
            {
                return new IcCommandReadV1(operation, "UNPROVEN", null, false);
            }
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
            input.DecisionEvidence.Any(x => x == null) || string.IsNullOrWhiteSpace(input.Reason) || input.Reason.EnumerateRunes().Count() > 1000 ||
            input.MissingFieldCodes.Length > 100 || input.MissingFieldCodes.Distinct(StringComparer.Ordinal).Count() != input.MissingFieldCodes.Length ||
            input.MissingFieldCodes.Any(x => !ValidKey(x)) || input.ErrorCode != null && !ValidKey(input.ErrorCode) ||
            (input.Outcome == "NEEDS_INFO" ? !input.MissingFieldCodes.SequenceEqual(prepared.Qualification.MissingCodes)
                : input.MissingFieldCodes.Length != 0) ||
            (input.Outcome == "REJECTED_FINAL" ? input.ErrorCode == null || !prepared.Qualification.RejectionCodes.Contains(input.ErrorCode)
                : input.ErrorCode != null)) throw Failure("COMMAND_INVALID");
        foreach (var proof in input.DecisionEvidence)
        {
            CheckEvidence(proof);
            if (!ValidKey(proof.Authority) || !ValidKey(proof.Key) || !ValidKey(proof.Version) || !ValidKey(proof.ProofRef))
                throw Failure("COMMAND_INVALID");
            if (proof.Authority != "MAIN_INTAKE") throw Failure("PARTICIPANTS_INCOMPLETE");
        }
        return (row, prepared);
    }

    private static bool ValidKey(string? value) => !string.IsNullOrWhiteSpace(value) &&
        value.Trim() == value && value.EnumerateRunes().Count() <= 128 && !value.Any(char.IsControl);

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
        if (operation == Guid.Empty) throw Failure("COMMAND_INVALID");
        if (ifMatch.Length is < 3 or > 1024 || ifMatch[0] != '"' || ifMatch[^1] != '"' ||
            ifMatch[1..^1].Any(c => c is '"' or ',' or < '!' or > '~')) throw Failure("IF_MATCH_INVALID");
        if (body.Length > 256 * 1024) throw Failure("CONTRACT_BODY_SIZE");
        var bytes = body.ToArray();
        var input = Read<IcDecisionV1>(bytes);
        var t = actor.TenantId;
        var id = operation.ToString("D");
        var submitted = new Submitted(ifMatch, input);
        var state = await RetryRollback(() => AsUser(actor, "result", async (db, tx, access) =>
        {
            await LockKeyAsync(db, tx, "ic-operation", t, id, ct);
            var known = await Lookup(db, tx, actor, access, operation, submitted, ct);
            if (known?.Receipt != null) return known;
            if (known?.Aborted == true) throw Failure("EXECUTION_ABORTED");
            var write = await HoldAsync(db, tx, t, "decide", ct, actor.Actor);
            var (row, prepared) = await ValidateDecision(db, tx, actor, write, input, ifMatch, ct);
            var context = prepared.Context;
            if (known != null) return known;
            var subject = Subject(row.Wire);
            // 共享执行与原结果账无 Actor 维度。当另一个主体已占用该 UUID，持原键锁分配独立执行并永久记录对应关系。
            await using var prior = Command(db, tx, """
                SELECT true FROM erp_integration.ic_command_v1 WHERE tenant_id=@t AND execution_id=@op
                """, ("t", t), ("op", operation));
            var executionId = await prior.ExecuteScalarAsync(ct) is true ? Guid.NewGuid() : operation;
            var key = CreateKey(actor, operation, executionId, row.Locator.HandoffId, row.Generation, submitted);
            var definition = Freeze(t, "MAIN_INTAKE", "intake.decide", executionId, "1", actor.Actor.ToString("D"),
                row.Locator.HandoffId.ToString("D") + "/" + row.Locator.RequestVersion, ifMatch, bytes,
                [new("CRM_HO", subject, MainIntakeNewEffect)], context.ExpiresAt, write.Scope.ConsumerRegistration);
            var work = new Work(definition, context.SourceObservation.SourceWatermark, key.Fingerprint);
            await using var add = Command(db, tx, """
                INSERT INTO erp_integration.ic_command_v1
                    (tenant_id,operation_id,actor,h,v,fingerprint,execution_cipher,started_at,state,execution_id,key_version,mac_cipher)
                VALUES(@t,@op,@actor,@h,@v,@fp,@work,@now,'PREPARING',@execution,@version,@mac)
                """, ("t", t), ("op", operation), ("actor", actor.Actor), ("h", row.Locator.HandoffId), ("v", row.Generation),
                ("fp", key.Fingerprint), ("work", store.Seal(t, "work", executionId.ToString("D"), work)),
                ("execution", executionId), ("version", key.Version), ("mac", key.Cipher), ("now", await store.NowAsync(db, tx, ct)));
            await add.ExecuteNonQueryAsync(ct);
            await Advance(db, tx, t, ct);
            return new CommandState(work, null);
        }, ct), ct);
        if (state.Receipt != null) return state.Receipt with { Replayed = true };
        var pending = state.Work!;
        var definition = pending.Definition;
        var reference = definition.Execution;
        var current = await RetryRollback(() => Execution.StartExecutionAsync(definition, ct), ct);
        if (current.State.State == "PREPARING")
        {
            var participant = definition.Participants.Single();
            var key = ProtectionKey(reference, participant);
            // 源可能已经持有 Grant。只有原键查询明确缺失时才提交 Prepare。
            var proof = await Authority.ReadGrantAsync(participant, key, reference, ct);
            if (proof == null || proof.ProtectionKey != key) throw Failure("GRANT_UNPROVEN");
            if (proof.Knowledge == "ABSENT")
                proof = await Authority.PrepareAsync(new(Contract, key, reference, participant.ParticipantAuthority,
                    participant.Subject, participant.Purpose, pending.Watermark, definition.AdmissionDeadline,
                    definition.ConsumerRegistration), ct);
            if (proof.Knowledge == "DENIED") throw Failure("SOURCE_DENIED");
            if (proof.ProtectionKey != key || proof.Knowledge is not ("GRANTED" or "SETTLED") ||
                proof.Grant == null || proof.Grant.SourceControlWatermark != pending.Watermark) throw Failure("GRANT_UNPROVEN");
            current = await RetryRollback(() => Execution.ReadyAsync(reference, [proof.Grant], ct), ct);
        }
        if (current.State.State == "ABORTED") throw Failure("EXECUTION_ABORTED");
        return await RetryRollback(() => AsUser(actor, "result", async (db, tx, access) =>
        {
            var known = await Lookup(db, tx, actor, access, operation, submitted, ct) ?? throw Failure("ORIGINAL_UNPROVEN");
            if (known.Receipt != null) return known.Receipt with { Replayed = true };
            if (known.Work?.Definition.Execution != reference) throw Failure("ORIGINAL_UNPROVEN");
            var write = await HoldAsync(db, tx, t, "decide", ct, actor.Actor);
            var receipt = await Execution.CommitWithinAsync(db, tx, reference, async (_, _, token) =>
            {
                var (row, prepared) = await ValidateDecision(db, tx, actor, write, input, ifMatch, token);
                if (definition.Participants.Single().Subject != Subject(row.Wire) ||
                    definition.ConsumerRegistration != write.Scope.ConsumerRegistration) throw Failure("STALE");
                var answer = await Apply(db, tx, actor, write, row, prepared.Context, input, reference, operation, pending.Fingerprint, token);
                await CheckDeadline(db, tx, Minimum(write.Scope.ValidUntil, prepared.Context.ExpiresAt), token);
                return new(answer.MainReceiptId, Data(answer));
            }, ct);
            return Read<IcReceiptV1>(receipt);
        }, ct), ct);
    }

    private async Task<IcReceiptV1> Apply(NpgsqlConnection db, NpgsqlTransaction tx, IcOperatorV1 actor, Access access, Request row,
        IcContextV1 context, IcDecisionV1 input, IcExecutionRefV1 reference, Guid operation, string fingerprint, CancellationToken ct)
    {
        var t = actor.TenantId;
        var h = row.Locator.HandoffId;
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
        var sealedReceipt = store.Seal(t, "receipt", reference.OperationId.ToString("D"), receipt);
        await using var core = await SharedCore(db, tx, t, ct);
        await new MainOwnerOperationJournalV1(core).Store(OwnerId, route.Contract, reference.OperationId, actor.Actor,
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
            INSERT INTO erp_integration.ic_decision_v1 VALUES(@t,@h,@v,@op,@outcome,@receipt,@digest,@audit,@now,@actor);
            UPDATE erp_integration.ic_command_v1 SET state='COMMITTED',receipt_cipher=@answer
             WHERE tenant_id=@t AND operation_id=@op AND actor=@actor AND execution_id=@execution AND state='PREPARING'
            """, ("t", t), ("h", h), ("v", row.Generation), ("op", operation), ("outcome", input.Outcome),
            ("actor", actor.Actor), ("execution", reference.OperationId),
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
