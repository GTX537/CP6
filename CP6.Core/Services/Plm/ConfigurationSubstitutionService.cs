using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using Npgsql;
using static CP6.Core.Services.Plm.EngineeringProductValuesV1;

namespace CP6.Core.Services.Plm;

public sealed partial class ConfigurationSubstitutionService(CP6Context db, OperationsOwnerV1 owner,
    EngineeringBomOwnerV1 boms, OperationalCatalogueEvidenceAdapter units)
{
    private const string Journal = ConfigurationSubstitutionStoreV1.Owner;
    private const string Contract = Journal + ".commands";
    private const string Resource = OperationsOwnerV1.ConfigurationRule;
    private OperationsOwnerV1 Authority => owner.Owns(db) ? owner : throw Error("AUTHORITY_FENCE_UNAVAILABLE", 503);

    public Task<EngineeringProductScopeV1> ScopeAsync(CancellationToken ct = default) =>
        Visible(() => Authority.ExecuteAsync(Resource, "query", false,
            (access, _) => Task.FromResult(new EngineeringProductScopeV1(db.CurrentTenantId, access.ActorId)),
            ct, readOnlyAuthorityFence: true));

    public Task<SubstitutionCatalogueV1> ReadAsync(Guid root, string? version, CancellationToken ct = default)
    {
        if (root == Guid.Empty) throw ConfigurationSubstitutionValuesV1.Invalid();
        var revision = version is null ? (long?)null : Revision(version);
        return Visible(() => Authority.ExecuteAsync(Resource, "query", false, async (access, token) =>
        {
            await Gate(access, root, token);
            return await ObserveCatalogue(access, root, revision, token);
        }, ct));
    }

    public Task<SubstitutionReceiptV1> PublishAsync(SubstitutionPublicationV1 command, CancellationToken ct = default)
    {
        ConfigurationSubstitutionValuesV1.Publication(command);
        var request = OperationsOwnerV1.Freeze(command);
        var normalized = request with
        {
            Rules = request.Rules.OrderBy(rule => rule.Id).Select(rule => rule with
            {
                Scope = rule.Scope with { Options = SortedOptions(rule.Scope.Options) },
                Provided = rule.Provided.OrderBy(member => member.Item.Id).ToArray()
            }).ToArray()
        };
        return ExecuteCommand(normalized.Configuration.Id, normalized.OperationId, "approve", normalized, async (access, token) =>
        {
            await access.RequireConfigurationRule(normalized.Configuration.Id, token);
            access.AtCommit(last => access.RequireConfigurationRule(normalized.Configuration.Id, last));
            var configuration = await Configuration(access, normalized.Configuration, token);
            if (!IsActive(configuration)) throw Error("CFG_CONFIGURATION_CHANGED", 412);
            var store = new ConfigurationSubstitutionStoreV1(db);
            await store.LockRoot(normalized.Configuration.Id, token);
            var head = await ReadCurrent(store, normalized.Configuration.Id, token);
            if (head is not null) await ObserveCatalogue(access, head, token);
            if (normalized.ExpectedTag != (head?.Tag ?? ConfigurationSubstitutionStoreV1.Absent))
                throw Error("CFG_SUBSTITUTION_HEAD_CHANGED", 412);
            foreach (var rule in normalized.Rules)
            {
                var sources = await ObserveRule(access, rule, token);
                if (ConfigurationRuleValuesV1.Evaluate(configuration, rule.Scope.Options).Status != "OPTIONS_VALIDATED" ||
                    await Basis(access, configuration, rule, sources, null, token) is null)
                    throw Error("CFG_COMPATIBILITY_UNPROVEN", 422);
            }
            ValidateMandatoryWindows(normalized.Rules);
            var version = head is null ? 1 : checked(Revision(head.Reference.Version) + 1);
            var saved = await store.Append(normalized, access.ActorId, version, token);
            return new(normalized.OperationId, "PUBLICATION", normalized.Configuration, saved.Reference, null);
        }, ct);
    }

    public Task<SubstitutionReceiptV1> ResolveAsync(SubstitutionResolveV1 query, CancellationToken ct = default)
    {
        ConfigurationSubstitutionValuesV1.Resolve(query);
        var request = OperationsOwnerV1.Freeze(query);
        var normalized = request with
        {
            Options = SortedOptions(request.Options),
            Available = request.Available?.OrderBy(member => member.Material.Item.Owner, StringComparer.Ordinal)
                .ThenBy(member => member.Material.Item.Id).ToArray()
        };
        var action = normalized.Choice is null ? "query" : "edit";
        return ExecuteCommand(normalized.Configuration.Id, normalized.OperationId, action, normalized, async (access, token) =>
        {
            if (normalized.Choice is not null)
            {
                await access.RequireConfigurationRule(normalized.Configuration.Id, token);
                access.AtCommit(last => access.RequireConfigurationRule(normalized.Configuration.Id, last));
            }
            var result = await ResolveOwned(access, normalized, token);
            return new(normalized.OperationId, "RESOLUTION", normalized.Configuration, result.Catalogue, result);
        }, ct);
    }

    internal async Task<SubstitutionResolutionV1> ResolveOwned(OperationsAccessV1 access, SubstitutionResolveV1 query,
        CancellationToken ct, EngineeringSourceCutV1? sourceCut = null)
    {
        await Gate(access, query.Configuration.Id, ct);
        var store = new ConfigurationSubstitutionStoreV1(db);
        var sources = sourceCut ?? new EngineeringSourceCutV1(db, await store.Snapshot(ct));
        var cut = sources.Snapshot;
        var catalogue = await store.Read(query.Configuration.Id, null, cut, ct);
        var observed = await ObserveQuery(access, query, ct, sources);
        var ruleSources = new Dictionary<Guid, RuleSources>();
        if (catalogue is not null)
        {
            await Configuration(access, catalogue.Configuration, ct, sources);
            foreach (var rule in catalogue.Rules)
                ruleSources.Add(rule.Id, await ObserveRule(access, rule, ct, sources));
        }
        if (query.Choice is { } choice)
            await ObserveChoice(access, store, query.Configuration.Id, choice, cut, catalogue, ct);

        SubstitutionResolutionV1 Stop(string status, string reason) => new(status, reason, catalogue?.Reference, null, [],
            ConfigurationSubstitutionRulesV1.Dependencies(query, []), ["REL", "QUALITY", "COMMERCIAL", "EXECUTION"]);

        var (configuration, bom, siteIsCurrent, customerIsCurrent, materialsAreCurrent) = observed;
        if (!IsActive(configuration) || !siteIsCurrent || !customerIsCurrent || !materialsAreCurrent)
            return Stop("UNKNOWN", "CURRENT_SOURCE_UNPROVEN");
        var check = ConfigurationRuleValuesV1.Evaluate(configuration, query.Options);
        if (check.Status != "OPTIONS_VALIDATED") return Stop(check.Status, "CONFIGURATION_OPTIONS_" + check.Status);
        if (bom.Body.ProductRef != configuration.Body.ProductRef || bom.Body.SiteRef != query.Site ||
            !HasDemand(bom, query.Required))
            return Stop("NO_MATCH", "REQUIRED_OCCURRENCE_MISMATCH");
        if (catalogue is null || catalogue.Configuration != query.Configuration)
            return Stop("UNKNOWN", "CATALOGUE_COVERAGE_UNPROVEN");

        var at = EngineeringBomValuesV1.MaterialTime(query.At);
        var bases = new Dictionary<Guid, SubstitutionBasisV1>();
        foreach (var rule in catalogue.Rules.Where(rule => ConfigurationSubstitutionRulesV1.InScope(rule, query, at)))
        {
            var basis = await Basis(access, configuration, rule, ruleSources[rule.Id], at, ct, sources);
            if (basis is not null) bases.Add(rule.Id, basis);
        }
        return ConfigurationSubstitutionRulesV1.Resolve(query, catalogue, bases);
    }

    // WO 以当前读门采用已登记的配置解析输入。现场齐套及实际领用仍由相应 Owner 决定。
    internal async Task<SubstitutionResolutionV1> AdoptResolution(OperationsAccessV1 root,
        EngineeringSourceCutV1 cut, Guid operation, EngineeringSourceRefV1 configuration,
        SubstitutionDemandV1 demand, EngineeringSourceRefV1 site, EngineeringOptionV1[] options, string quantity,
        CancellationToken ct)
    {
        var access = await root.SourceAsync(Resource, ct);
        await Gate(access, configuration.Id, ct);
        var original = await new MainOwnerOperationJournalV1(db).Read(Journal, operation, ct) ?? throw Missing();
        var saved = await ReadOperation(access, original, configuration.Id, operation, ct);
        if (saved.Result is not { Kind: "RESOLUTION", Resolution: { Status: "MATCH" } accepted }
            || original.Input is null)
            throw Error("CFG_SUBSTITUTION_ORIGINAL_UNAVAILABLE", 409);
        var query = JsonSerializer.Deserialize<SubstitutionResolveV1>(original.Input)
            ?? throw Error("CFG_SUBSTITUTION_ORIGINAL_UNAVAILABLE", 503);
        if (query.Configuration != configuration || query.Required != demand || query.Site != site
            || query.Activity != "MANUFACTURE" || !EngineeringBomValuesV1.SameOptions(query.Options, options)
            || query.RequiredQuantity != quantity)
            throw Error("CFG_SUBSTITUTION_SCOPE_CHANGED", 412);
        var observed = await ResolveOwned(access, query with
        {
            At = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", System.Globalization.CultureInfo.InvariantCulture)
        }, ct, cut);
        if (observed.Status != "MATCH" || observed.SelectedRuleId != accepted.SelectedRuleId || observed.Catalogue != accepted.Catalogue)
            throw Error("CFG_SUBSTITUTION_SCOPE_CHANGED", 412);
        return observed;
    }

    public Task<SubstitutionOperationV1> OperationAsync(Guid root, Guid operation, CancellationToken ct = default)
    {
        if (root == Guid.Empty || operation == Guid.Empty) throw ConfigurationSubstitutionValuesV1.Invalid();
        return Visible(() => Authority.ExecuteAsync(Resource, "query", false, async (access, token) =>
        {
            await Gate(access, root, token);
            var journal = new MainOwnerOperationJournalV1(db);
            var original = await journal.Read(Journal, operation, token) ?? throw Missing();
            return await ReadOperation(access, original, root, operation, token);
        }, ct));
    }

    public Task<SubstitutionOperationV1> CloseAsync(Guid root, Guid operation, SubstitutionCloseV1 command, CancellationToken ct = default)
    {
        if (root == Guid.Empty || operation == Guid.Empty || command?.Configuration?.Id != root)
            throw ConfigurationSubstitutionValuesV1.Invalid();
        ConfigurationRuleValuesV1.Ref(command.Configuration);
        return Visible(() => Retry(() => Authority.ExecuteAsync(Resource, "query", true, async (access, token) =>
        {
            await Gate(access, root, token);
            await Configuration(access, command.Configuration, token);
            var journal = new MainOwnerOperationJournalV1(db);
            var existing = await journal.Read(Journal, operation, token);
            if (existing is not null) return await ReadOperation(access, existing, root, operation, token);
            var closed = new SubstitutionReceiptV1(operation, "CLOSED", command.Configuration, null, null);
            await journal.Store(Journal, Contract, operation, access.ActorId, null, closed, [root],
                new { closed.Kind, closed.Configuration }, token);
            return new SubstitutionOperationV1(operation, "CLOSED");
        }, ct), ct));
    }

    private Task<SubstitutionReceiptV1> ExecuteCommand<T>(Guid root, Guid operation, string action, T request,
        Func<OperationsAccessV1, CancellationToken, Task<SubstitutionReceiptV1>> body, CancellationToken ct)
    {
        var journal = new MainOwnerOperationJournalV1(db);
        var bytes = MainOwnerOperationJournalV1.Encode(request);
        return Visible(() => Retry(() => Authority.ExecuteAsync(Resource, "query", true, async (access, token) =>
        {
            await Gate(access, root, token);
            var original = await journal.Read(Journal, operation, token);
            if (original is not null)
            {
                var originalResult = await ReadOperation(access, original, root, operation, token);
                if (originalResult.State == "CLOSED") throw Error("ORIGINAL_OPERATION_CLOSED", 409);
                if (!MainOwnerOperationJournalV1.Matches(original, bytes)) throw Error("ORIGINAL_OPERATION_INPUT_CONFLICT", 409);
                return originalResult.Result!;
            }
            var acting = action == "query" ? access : await access.ActionAsync(Resource, action, token);
            var result = await body(acting, token);
            await journal.Store(Journal, Contract, operation, access.ActorId, bytes, result, [root],
                new { result.Kind, result.Configuration, result.Catalogue, result.Resolution?.Status, result.Resolution?.SelectedRuleId }, token);
            return result;
        }, ct), ct));
    }

    private async Task<SubstitutionOperationV1> ReadOperation(OperationsAccessV1 access, MainOwnerOperationJournalV1.Original original,
        Guid root, Guid operation, CancellationToken ct)
    {
        if (original.Actor != access.ActorId || original.Contract != Contract || !original.Objects.SequenceEqual(new[] { root }))
            throw Missing();
        var result = JsonSerializer.Deserialize<SubstitutionReceiptV1>(original.Result);
        if (result is null || result.OperationId != operation || result.Configuration.Id != root)
            throw Error("CFG_SUBSTITUTION_ORIGINAL_UNAVAILABLE", 503);
        await Configuration(access, result.Configuration, ct);
        if (original.State == "CLOSED" && result.Kind == "CLOSED" && original.Input is null)
            return new(operation, "CLOSED");
        if (original.State != "COMMITTED" || original.Input is null || !MainOwnerOperationJournalV1.Matches(original, original.Input))
            throw Error("CFG_SUBSTITUTION_ORIGINAL_UNAVAILABLE", 503);
        if (result.Catalogue is { } version)
        {
            var stored = await ObserveCatalogue(access, root, Revision(version.Version), ct);
            if (stored.Reference != version) throw Error("CFG_SUBSTITUTION_ORIGINAL_UNAVAILABLE", 503);
        }
        if (result.Kind == "RESOLUTION")
        {
            var query = JsonSerializer.Deserialize<SubstitutionResolveV1>(original.Input)
                ?? throw Error("CFG_SUBSTITUTION_ORIGINAL_UNAVAILABLE", 503);
            await ObserveQuery(access, query, ct);
            if (query.Choice is { } choice)
            {
                var store = new ConfigurationSubstitutionStoreV1(db);
                await ObserveChoice(access, store, root, choice, await store.Snapshot(ct), null, ct);
            }
        }
        return new(operation, "COMMITTED", result);
    }

    private static async Task Gate(OperationsAccessV1 access, Guid root, CancellationToken ct)
    {
        var reader = await access.SourceAsync(Resource, ct);
        await reader.RequireConfigurationRule(root, ct);
        reader.AtCommit(last => reader.RequireConfigurationRule(root, last));
    }

    private Task<ConfigurationRuleSnapshotV1> Configuration(OperationsAccessV1 access, EngineeringSourceRefV1 reference, CancellationToken ct,
        EngineeringSourceCutV1? cut = null) => new ConfigurationRuleOwnerV1(db, owner).Source(access, reference, null, false, ct, cut);

    private static bool IsActive(ConfigurationRuleSnapshotV1 rule) =>
        rule.State == "APPROVED" && rule.IsActive && rule.Missing is { Length: 0 };

    private static EngineeringOptionV1[] SortedOptions(EngineeringOptionV1[] options) =>
        options.OrderBy(option => option.Name, StringComparer.Ordinal).ToArray();

    private static async Task<SubstitutionCatalogueV1?> ReadCurrent(ConfigurationSubstitutionStoreV1 store, Guid root, CancellationToken ct) =>
        await store.Read(root, null, await store.Snapshot(ct), ct);

    private async Task<SubstitutionCatalogueV1> ObserveCatalogue(OperationsAccessV1 access, Guid root, long? revision, CancellationToken ct)
    {
        var store = new ConfigurationSubstitutionStoreV1(db);
        var value = await store.Read(root, revision, await store.Snapshot(ct), ct) ?? throw Missing();
        await ObserveCatalogue(access, value, ct);
        return value;
    }

    private async Task ObserveCatalogue(OperationsAccessV1 access, SubstitutionCatalogueV1 value, CancellationToken ct)
    {
        await Configuration(access, value.Configuration, ct);
        foreach (var rule in value.Rules) await ObserveRule(access, rule, ct);
    }

    private async Task ObserveChoice(OperationsAccessV1 access, ConfigurationSubstitutionStoreV1 store, Guid root,
        SubstitutionChoiceV1 choice, string cut, SubstitutionCatalogueV1? observed, CancellationToken ct)
    {
        if (choice.Catalogue.Id != root) throw Missing();
        var stored = observed?.Reference == choice.Catalogue ? observed
            : await store.Read(root, Revision(choice.Catalogue.Version), cut, ct);
        if (stored is null || stored.Reference != choice.Catalogue || !stored.Rules.Any(rule => rule.Id == choice.RuleId))
            throw Missing();
        if (!ReferenceEquals(stored, observed)) await ObserveCatalogue(access, stored, ct);
    }

    private static void ValidateMandatoryWindows(SubstitutionRuleV1[] rules)
    {
        var mandatory = rules.Where(rule => rule.Disposition == "MANDATORY").ToArray();
        for (var i = 0; i < mandatory.Length; i++)
        for (var j = i + 1; j < mandatory.Length; j++)
        {
            var a = mandatory[i];
            var b = mandatory[j];
            if (a.Required == b.Required && a.Scope.Site == b.Scope.Site && a.Scope.Customer == b.Scope.Customer &&
                a.Scope.Activity == b.Scope.Activity && EngineeringBomValuesV1.SameOptions(a.Scope.Options, b.Scope.Options) &&
                EngineeringBomValuesV1.MaterialTime(a.Scope.ValidFrom) < EngineeringBomValuesV1.MaterialTime(b.Scope.ValidTo) &&
                EngineeringBomValuesV1.MaterialTime(b.Scope.ValidFrom) < EngineeringBomValuesV1.MaterialTime(a.Scope.ValidTo))
                throw Error("CFG_MANDATORY_WINDOW_CONFLICT", 409);
        }
    }

    private static async Task<T> Visible<T>(Func<Task<T>> run)
    {
        try { return await run(); }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404) { throw Missing(); }
    }

    private static async Task<T> Retry<T>(Func<Task<T>> run, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { return await run(); }
            catch (OrderPriceCorrectionException error) when (ConfirmedAbort(error))
            {
                ct.ThrowIfCancellationRequested();
                if (attempt > 0) throw Error("TECHNICAL_RETRY", 503);
            }
        }
    }

    private static bool ConfirmedAbort(OrderPriceCorrectionException error)
    {
        if (error.Message is not ("AUTHORITY_FENCE_UNAVAILABLE" or "OPERATIONS_OUTCOME_UNKNOWN")) return false;
        var cause = error.InnerException;
        if (cause is AggregateException group && group.InnerExceptions.Count == 2)
            cause = group.InnerExceptions[0];
        return cause?.GetBaseException() is PostgresException { SqlState: "40001" or "40P01" };
    }

    private static OrderPriceCorrectionException Missing() => Error("RESOURCE_NOT_FOUND", 404);
}
