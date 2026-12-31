using System.Security.Cryptography;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.ErpIntegration;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Core.Services.Erp;

public sealed partial class FormalQuoteOwnerV1
{
    internal async Task<QuotePartnerResultV1> ConsumePartnerAsync(QuotePartnerCommandV1 command,
        QuotePartnerContinuationV1? continuation, CancellationToken ct = default) =>
        (await RunPartner(command.CommandKey, command, continuation, false, ct)).Original ?? throw OriginalUnavailable();

    internal async Task<QuotePartnerResultV1> RecoverPartnerAsync(Guid key, CancellationToken ct = default) =>
        (await RunPartner(key, null, null, false, ct)).Original ?? throw Missing();

    // 检查当前意图时也走完整持锁路径。未观察到原件不证明以前的未知提交已回滚。
    internal async Task<QuotePartnerCheckV1> CheckPartnerAsync(QuotePartnerCommandV1 command,
        QuotePartnerContinuationV1? continuation, CancellationToken ct = default)
    {
        try { return await RunPartner(command.CommandKey, command, continuation, true, ct); }
        catch (OrderPriceCorrectionException error) when (error.Message == "COMMAND_KEY_REUSED")
        { return new("CONFLICT", error.Message, null); }
        catch (OrderPriceCorrectionException error) when (error.Status is 400 or 409 or 412 or 422)
        { return new("REJECTED", error.Message, null); }
        catch (OrderPriceCorrectionException error) when (error.Status == 503)
        { return new("UNKNOWN", error.Message, null); }
    }

    private async Task<QuotePartnerCheckV1> RunPartner(Guid key, QuotePartnerCommandV1? command,
        QuotePartnerContinuationV1? continuation, bool inspect, CancellationToken ct)
    {
        if (!authority.Owns(db) || !scope.Owns(db) || key == Guid.Empty) throw Missing();
        try
        {
            return await EngineeringIterationService.RetrySerialization(
                () => authority.ExecuteQuotePartnerAsync(this, key, command, continuation, inspect, ct), ct);
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 401 or 403 or 404 ||
            error.Message == "OWNER_SCOPE_MAPPING_UNAVAILABLE") { throw Missing(); }
        catch (ScopeAuthorizationExceptionV1 error) when (error.Message is "SCOPE_MAPPING_REQUIRED" or
            "SCOPE_MAPPING_DISABLED" or "SCOPE_AUTHORITY_CHANGED" or "SCOPE_ENVIRONMENT_MISMATCH") { throw Missing(); }
        catch (CommercialProtocolException error) when (error.Code is "FORBIDDEN" or "REQUEST_NOT_AVAILABLE") { throw Missing(); }
        catch (CommercialProtocolException error) when (error.Code == "AUTHORITY_FENCE_UNAVAILABLE")
        { throw Invalid(error.Code, 503); }
        catch (CommercialProtocolException) { throw Unavailable(); }
    }

    private sealed record ProtectedUse(byte[] Body);
    private static Guid PhysicalOperation(Guid actor, Guid key) =>
        new(SHA256.HashData(MainOwnerOperationJournalV1.Encode(new { actor, key })).AsSpan(0, 16));

    private static IDataProtector UseProtector(IDataProtectionProvider provider, Guid tenant, Guid actor) =>
        provider.CreateProtector(QuotePartnerResultV1.Owner, QuotePartnerResultV1.Contract,
            tenant.ToString("D"), actor.ToString("D"));

    private static OrderPriceCorrectionException OriginalUnavailable() => Invalid("QUOTE_ORIGINAL_UNAVAILABLE", 503);

    private static async Task<QuotePartnerResultV1?> PartnerOriginal(CP6Context context, IDataProtectionProvider provider,
        Guid actor, Guid key, CancellationToken ct)
    {
        // 入口在读取前排除整笔事务的暂存写。提交前的相同解码器用于核对本次实际写集。
        var row = await new MainOwnerOperationJournalV1(context).Read(QuotePartnerResultV1.Owner, PhysicalOperation(actor, key), ct);
        if (row == null) return null;
        if (row.Actor != actor) throw Missing();
        if (row.Contract != QuotePartnerResultV1.Contract || row.State != "COMMITTED" || row.Input == null ||
            row.Digest != MainOwnerOperationJournalV1.Digest(row.Input)) throw OriginalUnavailable();
        try
        {
            var protector = UseProtector(provider, context.CurrentTenantId, actor);
            var wrapper = JsonSerializer.Deserialize<ProtectedUse>(row.Result) ?? throw OriginalUnavailable();
            var result = JsonSerializer.Deserialize<QuotePartnerResultV1>(protector.Unprotect(wrapper.Body)) ?? throw OriginalUnavailable();
            var cmd = result.Command;
            var use = result.Receipt;
            if (cmd.MappingRenewalId is { } renewal &&
                (renewal == Guid.Empty || cmd.Action is not ("ACCEPT" or "ISSUE") || !result.Origin.IsIntake ||
                 use.DependencyRefs.Where(r => r.Purpose == "ACCOUNT_MAPPING_RENEWAL").ToArray() is not [var proof] ||
                 proof.Owner != BusinessPartnerWorkspaceV1.DirectoryOwner || proof.Id != renewal.ToString("D") ||
                 proof.Version != "1" || !Hash(proof.Digest))) throw OriginalUnavailable();
            if (result.Actor != actor || result.Tenant != context.CurrentTenantId || cmd.CommandKey != key ||
                !row.Objects.SequenceEqual([cmd.QuoteId, result.Environment, cmd.UseKey, cmd.EffectId]) ||
                !protector.Unprotect(row.Input).AsSpan().SequenceEqual(MainOwnerOperationJournalV1.Encode(cmd)) ||
                !Hash(result.EvidenceDigest) || result.Effect != ExpectedEffect(cmd) || use.UseKey != cmd.UseKey ||
                use.Purpose != cmd.Purpose || use.BusinessEffectKey != cmd.EffectId.ToString("D") ||
                !MatchesSource(result.Origin, use) || use.Consumer != new BpUseSourceRef("Main.QTN",
                    cmd.QuoteId.ToString("D"), cmd.VersionNo.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    cmd.SealDigest, cmd.Purpose) || use.Bp.BpId != result.Origin.Customer ||
                use.Bp.LegalEntityKey != result.Origin.Legal) throw OriginalUnavailable();
            if (!await context.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_main_owner_v1.operations
                  WHERE tenant_id={result.Tenant} AND owner={QuotePartnerResultV1.Owner}
                    AND operation_id={PhysicalOperation(actor, key)} AND actor_id={actor}
                    AND audit_json->>'digest'={MainOwnerOperationJournalV1.Digest(row.Result)}
                    AND audit_json->>'receiptHash'={use.ReceiptHash} AND audit_json->>'action'={cmd.Action}
                    AND audit_json->>'EvidenceDigest'={result.EvidenceDigest}
                    AND (audit_json->>'CommandKey')::uuid={key} AND (audit_json->>'EffectId')::uuid={cmd.EffectId}
                    AND (audit_json->>'UseKey')::uuid={cmd.UseKey}) AS "Value"
                """).SingleAsync(ct)) throw OriginalUnavailable();
            return result;
        }
        catch (Exception error) when (error is CryptographicException or JsonException)
        { throw new OrderPriceCorrectionException("QUOTE_ORIGINAL_UNAVAILABLE", 503, error); }
    }

    internal static async Task<bool> HasQuoteEffect(CP6Context context, IDataProtectionProvider provider,
        QuotePartnerResultV1 effect, CancellationToken ct) =>
        Digest(await PartnerOriginal(context, provider, effect.Actor, effect.Command.CommandKey, ct)) == Digest(effect);

    private static bool MatchesSource(QuotePartnerOriginV1 origin, BpUseReceipt use)
    {
        if (origin.IsManual) return use.AccountId == null && use.Mapping == null;
        return origin.IsIntake && use.AccountId == origin.AccountId &&
            use.Mapping is { State: "LINKED" } mapping && mapping.AccountId == origin.AccountId &&
            mapping.LegalEntityKey == origin.Legal && mapping.BusinessPartnerKey == use.Bp.BpCd &&
            Hash(mapping.SemanticHash) && long.TryParse(mapping.MappingRevision, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var revision) && revision > 0 &&
            use.DependencyRefs.Any(r => r.Purpose == "OPP-INTAKE/1" && r.Id == origin.IntakeId &&
                r.Version == origin.Version.ToString(System.Globalization.CultureInfo.InvariantCulture) && Hash(r.Digest));
    }

    private static QuotePartnerContinuationV1 ExpectedEffect(QuotePartnerCommandV1 cmd) =>
        new(cmd.QuoteId, cmd.VersionNo, cmd.SealDigest, cmd.Action, cmd.EffectId);

    private async Task RequireDisclosure(OperationsAccessV1 access, QuoteStateV1? state, CancellationToken ct,
        bool command = true)
    {
        if (command) await access.ActionAsync(Resource, "command.read", ct);
        await access.ActionAsync(Resource, "price.read", ct);
        await access.ActionAsync(Resource, "source.read", ct);
        if (state?.Body.Lines.Any(line => line.Estimate != null) == true)
        {
            await access.ActionAsync(Resource, "costbasis.read", ct);
            var estimate = await access.SourceAsync(EstimateSheetPriceOwnerV2.Resource, ct);
            estimate.RequireAmountRead();
            if (!await estimate.HasEstimateDraftScope(ct)) throw Missing();
        }
        if (!CanReadPrices(access) || !await access.HasEstimateDraftScope(ct)) throw Missing();
    }

    private async Task<FormalQuoteStoreV1.Original> ReadSeal(OperationsAccessV1 access, FormalQuoteStoreV1 store,
        QuotePartnerCommandV1 cmd, CancellationToken ct)
    {
        var seal = await store.Version(cmd.QuoteId, cmd.VersionNo, ct);
        var current = await Visible(access, seal, ct);
        await RequireDisclosure(access, current.State, ct);
        if (current.State.Version is not { } version || current.State.Phase != "SEALED" ||
            version.Content.QuoteId != cmd.QuoteId || version.Content.VersionNo != cmd.VersionNo ||
            Digest(version.Content.Body) != Digest(current.State.Body) ||
            Digest(version.Content.Sources) != Digest(current.State.Sources) ||
            version.Content.Watermark != current.State.Watermark || version.Content.EvidenceMode != Mode)
            throw OriginalUnavailable();
        return seal!;
    }

    // 每次整笔重试独立收集已持门的上下文。历史查回只重核当前披露所需的财务期限。
    internal sealed class PartnerValidation(CP6Context context)
    {
        private readonly HashSet<Guid> finance = [];
        internal void IncludeFinance(Guid id) => finance.Add(id);
        internal Func<CancellationToken, Task>? CheckStaff { get; set; }
        internal Action<DateTimeOffset>? CheckTerms { get; set; }
        internal Action<DateTimeOffset>? SourceTerms { get; set; }
        internal DateTimeOffset? ValidatedAt { get; private set; }
        // 每次外层尝试独有。保存点回退后，终检仍须看到旧证明失效，直至同根重取成功。
        internal CommercialIntakeService.QuoteSource? Intake { get; set; }
        internal BusinessPartnerWorkspaceV1.QuoteMapping? Mapping { get; set; }
        internal BpUseSourceRef[]? SalesDependencies { get; set; }
        internal OrderPreviewTerms? Preview { get; set; }
        internal DateTimeOffset? SalesUntil { get; private set; }
        internal QuoteEvidenceObservationV1? CustomerObservation { get; set; }

        internal void LimitSales(DateTimeOffset at)
        {
            if (Preview != null && (SalesUntil == null || at < SalesUntil)) SalesUntil = at.ToUniversalTime();
        }

        internal async Task<DateTimeOffset> DatabaseTime(CancellationToken ct)
        {
            var at = await context.Database.SqlQueryRaw<DateTimeOffset>("""SELECT pg_catalog.clock_timestamp() AS "Value" """)
                .SingleAsync(ct);
            // 预览从首次复算到提交前共用此时钟。报价和各项来源可能同时到期，先报告报价本身。
            if (Preview != null && at >= Preview.ValidUntil) throw Invalid("QUOTE_EXPIRED", 409);
            return at;
        }

        internal QuoteTotalsV1 Recalculate(QuoteBodyV1 body, QuoteSourcesV1 sources, DateTimeOffset at)
        {
            if (Preview != null && sources.ValidUntil <= at) throw Invalid("QUOTE_SOURCE_EXPIRED", 409);
            return Calculate(body, sources, at);
        }

        internal async Task<DateTimeOffset> Validate(Guid actor, CancellationToken ct)
        {
            if (CheckTerms == null && SourceTerms == null && finance.Count == 0) return default;
            DateTimeOffset[] expiries = [];
            if (finance.Count != 0)
            {
                var ids = finance.ToArray();
                expiries = await context.Database.SqlQuery<DateTimeOffset>($"""
                    SELECT expires_at AS "Value" FROM cp6_fin_mfg_v1.contexts
                    WHERE tenant_id={context.CurrentTenantId} AND subject_id={actor} AND token=ANY({ids})
                    """).ToArrayAsync(ct);
                if (expiries.Length != ids.Length) throw Missing();
            }
            if (CheckStaff != null) await CheckStaff(ct);
            if (Mapping?.CheckRenewal is { } checkRenewal) await checkRenewal(ct);
            var at = await DatabaseTime(ct);
            if (expiries.Any(end => end <= at)) throw Missing();
            foreach (var expiry in expiries) LimitSales(expiry);
            SourceTerms?.Invoke(at);
            CheckTerms?.Invoke(at);
            ValidatedAt = at;
            return at;
        }
    }

    // 只披露已定位的原件。签发内嵌用途和独立用途共用读门，不在历史读取中递入命令会话。
    private async Task DisclosePartner(OfferSession session, QuotePartnerResultV1 prior, CancellationToken ct, bool audit = false)
    {
        var access = session.Access;
        if (!audit && prior.Actor != access.ActorId || prior.Environment != scope.EnvironmentId || prior.Mode != Mode || partners == null)
            throw Missing();
        var historical = await ReadSeal(access, session.Store, prior.Command, ct);
        if (historical.Receipt.State.Version!.Digest != prior.Command.SealDigest ||
            historical.Receipt.ETag != prior.Command.IfMatch) throw OriginalUnavailable();
        if (prior.Origin.IsIntake)
        {
            if (intake is not CommercialIntakeService service) throw Missing();
            await service.HoldQuoteAsync(db, Native, access, prior.Origin, null, session.Validation, ct);
            await partners.ReadQuoteMapping(access, prior.Origin.Legal, ct);
        }
        await partners.QuoteProfile(access, prior.Receipt.Bp.BpId, prior.Origin.Legal,
            historical.Receipt.State.Body.BaseCd, prior.Receipt.Bp, ct);
        foreach (var dependency in prior.Receipt.DependencyRefs)
        {
            if (dependency.Purpose == "BP_ROLE_DEPENDENCY")
                await partners.QuoteProfile(access, Guid.Parse(dependency.Id), prior.Origin.Legal, null, null, ct);
        }
        await partners.ReadQuoteFinance(access, Native, prior, financeContext, session.Validation, ct);
        if (historical.Receipt.State.Version.Usages.Length != 0)
            await (estimates ?? throw Missing()).ReadQuoteUses(access, historical.Receipt.State.Version, ct);
        await new BpUseParticipant(db, protection, time).RequireQuoteReceipt(prior, ct);
    }

    // 报价外层只在既有锁序的三个位置参加。伙伴独立入口不提供这些步骤。
    internal sealed record IssueGates(string Voters,
        Func<OperationsAccessV1, QuoteOfferBindingV1, CommercialIntakeService.QuoteSource?, CancellationToken, Task> Publication,
        Func<CancellationToken, Task> Template, Func<CancellationToken, Task> Document,
        Action<string, BpUseReceipt>? Capture = null, QuotePartnerResultV1? Current = null,
        bool HiddenCollision = false, bool Checking = false);

    internal async Task<QuotePartnerCheckV1> PartnerSession(OperationsOwnerV1 outer, CP6Context context,
        OperationsAccessV1 access, Guid key, QuotePartnerCommandV1? command, QuotePartnerContinuationV1? continuation,
        bool inspect, PartnerValidation validation, CancellationToken ct, IssueGates? issue = null)
    {
        if (!ReferenceEquals(context, db) || !ReferenceEquals(outer, authority) || !access.OwnsContext(db) ||
            Native.IsolationLevel != System.Data.IsolationLevel.ReadCommitted || !scope.Owns(db)) throw Unavailable();
        var lease = await scope.AcquireAsync(ct);
        access.AtCommit(last => scope.ValidateAsync(lease, last));
        await RequireDisclosure(access, null, ct);
        var actor = access.ActorId;
        var store = new FormalQuoteStoreV1(db, scope.EnvironmentId, Mode, protection);
        var offerStore = new QuoteIssueStoreV1(db, scope.EnvironmentId, Mode, protection);
        var session = new OfferSession(access, validation, store, offerStore);
        var participant = new BpUseParticipant(db, protection, time);
        var operation = PhysicalOperation(actor, key);
        await EngineeringQuoteStoreV1.RequireCommitted(db, ct);
        var candidate = command == null ? null : await store.Version(command.QuoteId, command.VersionNo, ct);
        // 预读只定位应先保护的审批主体。原键命中不要求保留新交易的审批资格。
        string? plannedVoters = issue?.Voters;
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? refusal = null;
        if (issue == null && candidate != null)
        {
            try
            {
                var selected = await Visible(access, candidate, ct);
                plannedVoters = await approval.CheckQuoteVoters(selected.State, ct);
            }
            catch (Exception e) when (e is OrderPriceCorrectionException or ScopeAuthorizationExceptionV1 or CommercialProtocolException)
            {
                refusal = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e);
            }
        }
        // 外层签发已持共同原号。独立入口也必须先持该号，再按旧地址持伙伴原号。
        if (issue == null) await store.Hold("offer-command", QuoteIssueStoreV1.Address(actor, key), ct);
        await store.Hold("partner-command", operation, ct);
        await EngineeringQuoteStoreV1.RequireCommitted(db, ct);
        var prior = await PartnerOriginal(db, protection, actor, key, ct);
        if (command == null && (prior == null || await offerStore.OriginalIssue(actor, key, ct) != null ||
            await Acceptances(session).Original(actor, key, ct) != null)) throw Missing();
        var hidden = issue == null && command != null &&
            await HiddenCommandCollision(session, key, CommandEntry.Partner, ct, hasUse: prior != null);
        if (prior != null && !hidden && issue?.HiddenCollision != true)
        {
            await DisclosePartner(session, prior, ct);
            // 独立伙伴原号也必须先核原件读权，不能按新签发目标推断旧原件可见。
            if (issue != null) return new("CONFLICT", "COMMAND_KEY_REUSED", null);
            if (command != null && command != prior.Command)
            {
                if (inspect) return new("CONFLICT", "ORIGINAL_OPERATION_INPUT_CONFLICT", null);
                throw Invalid("ORIGINAL_OPERATION_INPUT_CONFLICT", 409);
            }
            return new("REGISTERED", null, prior);
        }
        if (command == null || candidate == null) throw Missing();
        refusal?.Throw();
        var seal = await ReadSeal(access, store, command, ct);
        var state = seal.Receipt.State;
        var version = state.Version!;
        if (!access.HoldsWriteFence || command.CommandKey != key || command.UseKey == Guid.Empty ||
            command.EffectId == Guid.Empty || command.VersionNo <= 0 || !Hash(command.SealDigest) ||
            command.Action is not ("ISSUE" or "ACCEPT")) throw Invalid("QUOTE_COMMAND_INVALID", 400);
        // 只有正式签发的外层事务可为 ISSUE 指定续证。独立伙伴用途保留原边界。
        if (issue == null && command.Action == "ISSUE" && command.MappingRenewalId != null)
            throw BpUseScopeGate.Unproven();
        var currentUse = issue?.Current;
        if (currentUse != null && (!inspect || command.Action != "ACCEPT")) throw BpUseScopeGate.Unproven();
        var write = currentUse == null
            ? await access.ActionAsync(Resource, command.Action == "ISSUE" ? "issue" : "customer.decide", ct) : access;
        if (currentUse == null)
        {
            write.RequireAmountWrite();
            write.RequirePriceWrite();
        }
        if (!CanReadPrices(write) || !await write.CanAccessEstimateDraft(state.Creator, state.Department, ct)) throw Missing();
        if (partners == null || commercial is not IQuotePartnerOriginV1 origins || Mode != "REAL") throw Unavailable();
        if (continuation != ExpectedEffect(command)) throw BpUseScopeGate.Unproven();
        Match(seal.Receipt, command.IfMatch);
        if (command.SealDigest != version.Digest || candidate.Receipt.ETag != seal.Receipt.ETag) throw Invalid("QUOTE_STALE", 412);
        var orderPreview = validation.Preview != null;
        var voters = await approval.CheckQuoteVoters(state, ct, orderPreview);
        if (plannedVoters != voters) throw BpUseScopeGate.LockUnproven();
        if (issue != null) await store.Hold("offer-business", command.QuoteId, ct);
        var chain = await store.Trace(seal, ct);
        var creation = chain.Creation;
        if (creation.Origin is not { } origin || (!origin.IsManual && !origin.IsIntake) ||
            origin.Id == Guid.Empty || origin.Version <= 0 || origin.Mode != Mode || origin.Tenant != state.TenantId ||
            origin.Environment != state.EnvironmentId || origin.Creator != creation.Actor ||
            origin.Creation != creation.Command.OperationId || origin.Quote != state.QuoteId || origin.Legal != state.Body.LegalEntityKey ||
            origin.Customer != state.Body.Customer?.Id || origin.Offer != state.Body.OfferKey ||
            origin.ReasonDigest != Digest(state.Body.ManualOriginReason) ||
            origin.IsManual && origin.Digest != Digest(creation.Receipt.State.Body) ||
            creation.Command.LegacyNo != null) throw Unavailable();
        QuoteOfferBindingV1? binding = null;
        if (await store.Registered(state.QuoteId, ct))
        {
            binding = await offerStore.Binding(state.QuoteId, ct) ?? throw QuoteIssueStoreV1.Required();
            if (binding.Origin != origin) throw QuoteIssueStoreV1.Required();
            await offerStore.VerifyClaim(binding, ct);
            access.AtCommit(last => offerStore.VerifyClaim(binding, last));
        }
        var trusted = binding?.Authority ?? origin;
        CommercialIntakeService.QuoteSource? source = null;
        if (origin.IsIntake)
        {
            if (intake is not CommercialIntakeService service ||
                creation.Command.Action != "CREATE" && (creation.Command.Action != "COPY" || binding == null ||
                    creation.Command.CopyFrom != state.CopiedFrom || creation.Command.CopyVersion != state.CopiedVersion) ||
                creation.Receipt.State.Body.OfferKey != origin.Offer || creation.Receipt.State.Body.LegalEntityKey != origin.Legal ||
                creation.Receipt.State.Body.ManualOriginReason != state.Body.ManualOriginReason) throw Unavailable();
            source = await service.HoldQuoteAsync(db, Native, write, origin, creation, validation, ct) ?? throw Unavailable();
            if (binding != null && (source.Request != binding.Request || source.Result != binding.Result ||
                binding.Route == null || await service.QuoteRoute(db, Native, write, source, ct) != binding.Route))
                throw QuoteIssueStoreV1.Required();
        }
        if (issue != null) await issue.Publication(write, binding ?? throw QuoteIssueStoreV1.Required(), source, ct);
        var prepared = currentUse == null
            ? await participant.PrepareQuote(Native, write, partners, seal, command, financeContext, validation, ct, source)
            : await participant.HoldAcceptedQuote(Native, write, partners, seal, currentUse, financeContext, validation, ct, source);
        await authority.LockQuotePartnerGraphAsync(ct);
        // 员工不在 BP 法人门内。普通报价角色只有读权，按同一员工主键和行版本做乐观复核。
        var staff = MasterDataService.ActiveStaffs(db).Where(s => s.StaffCd == state.Body.StaffCd &&
            s.BaseCd == state.Body.BaseCd && s.TenantId == state.TenantId).Select(s => new { s.Id, s.RowVersion });
        OrderPriceCorrectionException StaffRefusal(bool inactive) => !orderPreview ? Missing() :
            Invalid(inactive ? "QUOTE_SALESPERSON_DISABLED" : "QUOTE_SALESPERSON_CHANGED", 409);
        var initial = await staff.SingleOrDefaultAsync(ct) ?? throw StaffRefusal(true);
        if (initial.RowVersion is not { Length: 8 }) throw StaffRefusal(false);
        validation.CheckStaff = async last =>
        {
            var current = await staff.SingleOrDefaultAsync(last);
            if (current == null || current.Id != initial.Id || !initial.RowVersion.AsSpan().SequenceEqual(current.RowVersion))
                throw StaffRefusal(current == null);
        };

        async Task<string> Recheck(CancellationToken token)
        {
            await EngineeringQuoteStoreV1.RequireCommitted(db, token);
            if (await origins.HoldOriginAsync(db, Native, trusted.Quote, trusted.Creation, token) != trusted)
                throw Unavailable();
            var observed = await Prepare(write, state, state.Body, token, validation);
            if (Digest(observed.Observation.Sources) != Digest(state.Sources) || observed.Observation.Watermark != state.Watermark ||
                Digest(observed.Totals) != Digest(version.Content.Totals)) throw Invalid("QUOTE_SOURCE_STALE", 412);
            if (state.Sources!.Fx is { } fx) await CheckPartnerRate(write, state, fx, validation, token);
            await approval.RecheckSealed(write, store, chain, state, token);
            var engineering = version.Content.Engineering;
            var current = await Technical(write, observed, new(engineering.Policy, engineering.Proof), command.Action, token, partnerUse: true);
            if (state.Body.Lines.Any(l => l.Estimate != null) || version.Corrections.Length != 0)
                await (estimates ?? throw Unavailable()).RecheckQuoteUse(write, seal, token);
            else if (version.Usages.Length != 0 || version.Content.Disclosures.Length != 0) throw OriginalUnavailable();
            validation.LimitSales(origin.ValidUntil);
            validation.LimitSales(trusted.ValidUntil);
            validation.LimitSales(observed.Observation.Sources.ValidUntil);
            validation.LimitSales(current.Basis!.ValidUntil);
            foreach (var line in observed.Observation.Sources.Lines)
                if (line.Price?.ValidUntil is { } end) validation.LimitSales(end);
            validation.CheckTerms = at =>
            {
                if (origin.ValidUntil <= at) throw Unavailable();
                validation.Recalculate(state.Body, observed.Observation.Sources, at);
                if (at < current.ObservedAt || current.Basis!.ValidUntil <= at)
                    throw Invalid("QUOTE_ENGINEERING_CHANGED", 412);
            };
            return Digest(new { origin, version.Digest, version.Usages, version.Corrections, current.Policy, current.Proof,
                voters, observed.Observation.Watermark });
        }

        var evidence = await Recheck(ct);
        if (issue != null) await issue.Template(ct);
        await store.Hold("root", state.QuoteId, ct);
        // 仅整版接受及其当前性复核按最新封存版办理。签发和独立伙伴用途仍要求当前工作头。
        var head = issue != null && command.Action == "ACCEPT"
            ? await store.LatestSeal(state.QuoteId, ct)
            : await store.Head(state.QuoteId, ct);
        if (head?.Receipt.ETag != seal.Receipt.ETag ||
            (await ReadSeal(access, store, command, ct)).Receipt.ETag != seal.Receipt.ETag)
            throw Invalid("QUOTE_STALE", 412);
        if (await Recheck(ct) != evidence) throw BpUseScopeGate.LockUnproven();
        await prepared.Verify(ct);
        if (issue != null)
        {
            await offerStore.VerifyClaim(binding!, ct);
            await issue.Document(ct);
        }
        await EngineeringQuoteStoreV1.RequireCommitted(db, ct);
        // 先完成自写检查，再取得本次插入所需的锁，避免把用途账的预锁与上次残留计数配对。
        if (!inspect) await db.Database.ExecuteSqlRawAsync("LOCK TABLE main_bp.use_receipts IN ROW EXCLUSIVE MODE", ct);
        var at = await validation.Validate(actor, ct);
        access.AtCommit(async last =>
        {
            await prepared.Verify(last);
            if (await origins.HoldOriginAsync(db, Native, trusted.Quote, trusted.Creation, last) != trusted ||
                await approval.CheckQuoteVoters(state, last, orderPreview) != voters) throw BpUseScopeGate.Unproven();
        });
        issue?.Capture?.Invoke(evidence, prepared.At(at));
        if (issue?.HiddenCollision == true && prior != null)
        {
            if (issue.Checking) throw new OfferCheckRollback();
            throw Missing();
        }
        if (inspect) return new("NOT_OBSERVED", null, null);
        if (hidden) throw Missing();
        var receipt = prepared.At(at);
        var result = new QuotePartnerResultV1(db.CurrentTenantId, scope.EnvironmentId, Mode, actor, command, continuation,
            origin, Digest(new { evidence, receipt.ReceiptHash }), receipt, at);
        var protector = UseProtector(protection, result.Tenant, actor);
        var payload = new ProtectedUse(protector.Protect(MainOwnerOperationJournalV1.Encode(result)));
        await new MainOwnerOperationJournalV1(db).Store(QuotePartnerResultV1.Owner, QuotePartnerResultV1.Contract,
            operation, actor, protector.Protect(MainOwnerOperationJournalV1.Encode(command)), payload,
            [command.QuoteId, result.Environment, command.UseKey, command.EffectId],
            new { action = command.Action, command.VersionNo, command.SealDigest, result.EvidenceDigest, result.RecordedAt,
                command.CommandKey, command.EffectId, command.UseKey, receiptHash = result.Receipt.ReceiptHash,
                authority = Digest(write.ReadScopeVersion), digest = Digest(payload) }, ct);
        await prepared.Complete(result, ct);
        access.AtCommit(async last =>
        {
            if (!await HasQuoteEffect(db, protection, result, last)) throw BpUseScopeGate.Unproven();
            await participant.RequireQuoteReceipt(result, last);
        });
        return new("REGISTERED", null, result);
    }

    private async Task CheckPartnerRate(OperationsAccessV1 access, QuoteStateV1 state, QuoteFxBasisV1 fx,
        PartnerValidation validation, CancellationToken ct)
    {
        // Prepare 已经用原币种版本执行 FX 准入读。这里只在同一已持有的账套门内核币对、用途和日期。
        var context = await (financeContext ?? throw Unavailable()).CurrentAsync(db, Native, access.ActorId,
            state.Body.LegalEntityKey, ct);
        var ledger = await new ManufacturingFinanceScopeV1(db, scope.EnvironmentId.ToString("D"))
            .RequireContextAsync(context, access.ActorId, ct);
        validation.IncludeFinance(context);
        var store = new FxPublicationStoreV1(db, ledger.Id, committedHistory: true);
        var series = await store.Series().SingleOrDefaultAsync(s => s.Id == fx.Root, ct);
        var version = await store.Latest<FxVersion>(fx.Root, "RATE", fx.RateVersion.Id, ct);
        var timeline = await store.Latest<FxTimeline>(fx.Root, "TIMELINE", fx.Root, ct);
        var control = await store.Latest<FxControl>(fx.Root, "CONTROL", fx.Root, ct);
        if (ledger.LegalEntityKey != state.Body.LegalEntityKey || series?.BaseCurrency != fx.BaseCurrency ||
            series.QuoteCurrency != fx.QuoteCurrency || control?.State != "ENABLED" || version == null ||
            version.Content.Rate != fx.Rate || !version.Content.AllowedUses.Contains("QUOTE_ESTIMATE") ||
            version.Content.RateDate > fx.BusinessDate || version.Content.ValidFrom > fx.BusinessDate ||
            version.Content.ToExclusive <= fx.BusinessDate || timeline?.Segments.SingleOrDefault(s => s.From <= fx.BusinessDate &&
                (s.ToExclusive == null || s.ToExclusive > fx.BusinessDate))?.VersionId != fx.RateVersion.Id)
            throw Invalid("QUOTE_RATE_CHANGED", 412);
    }
}
