using CP6.Core.EFDbContext;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Integration;
using Npgsql;
using CP6.Entity.DomainModels.Erp;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Erp;

public sealed partial class BusinessPartnerWorkspaceV1
{
    // 历史只核当前披露权和指定档案原件，不借当前交易资格决定过去的事实能否恢复。
    internal async Task<(long Revision, string Digest)> QuoteProfile(OperationsAccessV1 access, Guid id, string legal,
        string? site, BpUseReference? prior, CancellationToken ct)
    {
        if (!access.OwnsContext(db)) throw Missing();
        var read = await access.ActionAsync(Resource, View, ct);
        var (row, known) = await VisibleAsync(read, id, false, ct);
        var head = Adopted(known);
        if (head.Legal != legal || site != null && Base(row) != site ||
            !read.CanReadPartnerField("Relations") || !read.CanReadPartnerField("FinanceLinks") ||
            !await (await access.SourceAsync(Resource, ct)).BusinessPartners(includeDeleted: true).AnyAsync(x => x.Id == id, ct))
            throw Missing();
        if (prior != null && (prior.BpId != id || prior.LegalEntityKey != legal || prior.BpCd != Code(row) ||
            !await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM main_bp.profile_revisions WHERE tenant_id={Tenant} AND bp_id={id}
                    AND legal_entity_key={legal} AND revision::text={prior.Revision} AND content_hash={prior.ContentHash}) AS "Value"
                """).SingleAsync(ct))) throw Missing();
        return (head.Revision, head.Hash);
    }

    internal async Task ReadQuoteFinance(OperationsAccessV1 access, NpgsqlTransaction tx, QuotePartnerResultV1 result,
        IQuoteFinanceContextV1? contexts, FormalQuoteOwnerV1.PartnerValidation validation, CancellationToken ct)
    {
        var guards = result.Receipt.DependencyRefs.Where(r => r.Purpose == "BP_FINANCE_GUARD").ToArray();
        if (guards.Length == 0) return;
        if (contexts == null || !access.OwnsContext(db)) throw Missing();
        var legal = result.Origin.Legal;
        var fields = await access.ActionAsync(Resource, BusinessPartnerFinanceReferenceReader.ReadAction, ct);
        var context = await contexts.CurrentAsync(db, tx, access.ActorId, legal, ct);
        await db.Database.ExecuteSqlRawAsync("""
            LOCK TABLE cp6_fin_mfg_v1.ledgers,cp6_fin_mfg_v1.members,cp6_fin_mfg_v1.contexts IN SHARE MODE NOWAIT
            """, ct);
        var scope = new ManufacturingFinanceScopeV1(db, result.Environment.ToString("D"));
        var ledger = await scope.RequireContextAsync(context, access.ActorId, ct);
        if (ledger.LegalEntityKey != legal) throw Missing();
        validation.IncludeFinance(context);
        foreach (var guard in guards)
        {
            var id = Guid.ParseExact(guard.Id, "D");
            var revision = id == result.Receipt.Bp.BpId ? result.Receipt.Bp.Revision :
                result.Receipt.DependencyRefs.Single(r => r.Id == guard.Id && r.Purpose == "BP_ROLE_DEPENDENCY").Version;
            var head = await db.Database.SqlQuery<Head>($"""
                SELECT bp_id AS "Id",legal_entity_key AS "Legal",revision AS "Revision",'' AS "Registration",
                    row_version AS "RowVersion",content_hash AS "Hash",protected_body AS "Body"
                FROM main_bp.profile_revisions WHERE tenant_id={Tenant} AND bp_id={id} AND legal_entity_key={legal}
                  AND revision::text={revision}
                """).SingleOrDefaultAsync(ct) ?? throw Missing();
            var links = PriorFinance(head).Where(item => item.Reference != null)
                .Select(item => new BusinessPartnerFinanceUseV1("finance." + item.Kind, item.Reference!)).ToArray();
            if (links.Length == 0 || links.Any(item => !fields.CanReadBusinessPartnerFinance(item.Field)) ||
                FormalQuoteRulesV1.Digest(new { ledger.Id, head.Revision, Links = links }) != guard.Digest) throw Missing();
        }
        access.AtCommit(async last =>
        {
            if ((await scope.RequireContextAsync(context, access.ActorId, last)).Id != ledger.Id) throw Missing();
        });
    }

    internal async Task<BpUseSourceRef[]> QuoteDependencies(OperationsAccessV1 access, NpgsqlTransaction tx,
        UsePartner partner, Guid customer, Guid environment, IQuoteFinanceContextV1? contexts,
        FormalQuoteOwnerV1.PartnerValidation validation, CancellationToken ct)
    {
        var read = await access.SourceAsync(Resource, ct);
        var references = partner.Dependencies.ToList();
        var identities = new Dictionary<Guid, string>();
        foreach (var id in partner.Dependencies.Select(r => Guid.ParseExact(r.Id, "D")).Append(customer).Order())
        {
            var current = await QuoteProfile(access, id, partner.Legal, null, null, ct);
            if (id != customer && !partner.Dependencies.Any(item => item.Id == id.ToString("D") &&
                item.Version == Revision(current.Revision) && item.Digest == current.Digest)) throw BpUseScopeGate.Unproven();
            var identity = await BusinessPartnerIdentityOwnerV1.ReadOwnedAsync(db, read, id, null, ct);
            if (!identity.SourcePresent || !identity.IsCurrent || identity.Reference.Id != id) throw BpUseScopeGate.Unproven();
            var original = identity.Reference;
            identities.Add(id, original.Version);
            references.Add(new(original.Owner, id.ToString("D"), original.Version, original.Digest, "BP_IDENTITY"));
        }
        if (partner.FinanceGroups.Length == 0) return references.ToArray();
        if (contexts == null) throw BpUseScopeGate.Unproven();
        var context = await contexts.CurrentAsync(db, tx, access.ActorId, partner.Legal, ct);
        var scope = new ManufacturingFinanceScopeV1(db, environment.ToString("D"));
        var ledger = await scope.RequireContextAsync(context, access.ActorId, ct);
        if (ledger.LegalEntityKey != partner.Legal) throw BpUseScopeGate.Unproven();
        validation.IncludeFinance(context);
        foreach (var group in partner.FinanceGroups)
        {
            var proof = await financeReader.EnlistAsync(access, tx, group.BpId, context, identities[group.BpId], group.Links, ct);
            if (proof is not { Decision: "VALID", HeldUntilTransactionEnd: true, Observations: { } observations } ||
                observations.Count != group.Links.Length || string.IsNullOrWhiteSpace(proof.GuardRevision))
                throw BpUseScopeGate.Unproven();
            foreach (var link in group.Links)
            {
                var r = link.Reference;
                if (!observations.Any(o => o is { Availability: "FOUND", Enabled: true, Scope: { Mode: "REAL" } s } &&
                    o.Reference == r && s.EnvironmentId == environment.ToString("D") && s.TenantId == Tenant &&
                    s.LegalEntityKey == partner.Legal && s.LedgerKey == ledger.LedgerKey)) throw BpUseScopeGate.Unproven();
                references.Add(new(r.Owner, r.Id, r.Version, r.Digest, r.Purpose));
            }
            references.Add(new("Main.BP", group.BpId.ToString("D"), proof.GuardRevision,
                FormalQuoteRulesV1.Digest(new { ledger.Id, group.Revision, group.Links }), "BP_FINANCE_GUARD"));
        }
        access.AtCommit(async last =>
        {
            if ((await scope.RequireContextAsync(context, access.ActorId, last)).Id != ledger.Id ||
                await contexts.CurrentAsync(db, tx, access.ActorId, partner.Legal, last) != context) throw BpUseScopeGate.Unproven();
        });
        return references.ToArray();
    }

    internal sealed record UsePartner(string Legal, string Code, long Revision, string Hash, string Currency,
        Dictionary<string, bool> Roles, BpUseSourceRef[] Dependencies, BpUseFinanceGroup[] FinanceGroups);
    internal sealed record UseCoordinates
    {
        public Guid Id { get; init; }
        public string Legal { get; init; } = "";
        public long Revision { get; init; }
    }

    internal static Task<UseCoordinates?> FindUseCoordinatesAsync(CP6Context db, string code, CancellationToken ct)
        => db.Database.SqlQuery<UseCoordinates>($"""
            SELECT h.bp_id AS "Id",h.legal_entity_key AS "Legal",h.revision AS "Revision" FROM main_bp.heads h
              JOIN public."T_WebBusinessPartner" p ON p."TenantId"=h.tenant_id AND p."Id"=h.bp_id
            WHERE h.tenant_id={db.CurrentTenantId} AND p."BpCd"=CAST({code} AS bpchar)
            """).SingleOrDefaultAsync(ct);

    internal static async Task<UsePartner> ReadUsePartnerAsync(CP6Context context, IDataProtectionProvider protection,
        Guid bp, string legal, string role, long expectedRevision, CancellationToken ct)
    {
        var options = await ReadOptions(context, legal, ct);
        var candidates = new Queue<(Guid Partner, string Role)>();
        var visited = new HashSet<(Guid, string)>();
        var snapshots = new Dictionary<Guid, (BusinessPartner Row, Head Version, Dictionary<string, Guid?> Slots)>();
        candidates.Enqueue((bp, role));
        while (candidates.TryDequeue(out var work))
        {
            if (!visited.Add(work)) continue;
            if (visited.Count > 4096) throw BpUseScopeGate.LockUnproven();
            if (!snapshots.TryGetValue(work.Partner, out var current))
            {
                var row = await context.BusinessPartners.AsNoTracking().SingleOrDefaultAsync(p => p.Id == work.Partner, ct);
                var head = await ReadHead(context, work.Partner, ct);
                if (row is null || head is null || row.TenantId != context.CurrentTenantId || head.Legal != legal ||
                    row.RowVersion is null || !row.RowVersion.SequenceEqual(head.RowVersion))
                    throw BpUseScopeGate.Unproven();
                if (row.IsDeleted || row.Status == 9) throw Rejected("BP_RETIRED", 409);
                if (row.IsFrozen) throw Rejected("BP_FROZEN", 409);
                if (head.Registration != Registered || row.Status != 1) throw Rejected("BP_NOT_REGISTERED", 409);
                if (!HasRole(row, work.Role)) throw Rejected("BP_ROLE_MISSING", 409);
                if (work.Partner == bp && head.Revision != expectedRevision)
                    throw Rejected("BP_VERSION_STALE", 412);
                if (row.CurrencyCd is not { } currency || !CurrencyCode.IsMatch(currency.TrimEnd()) ||
                    !await CurrentUseBaseAsync(context, legal, Base(row), ct))
                    throw BpUseScopeGate.Unproven();
                var slots = (await ReadSlotRows(context, row.Id, ct)).ToDictionary(x => x.Slot, x => x.TargetId, StringComparer.Ordinal);
                if (Consistency(row).Length != 0 || CodeIssues(row, options).Length != 0 || MissingRequirements(row, slots).Length != 0)
                    throw BpUseScopeGate.Unproven();
                current = (row, head, slots);
                snapshots.Add(row.Id, current);
            }

            if (!HasRole(current.Row, work.Role)) throw Rejected("BP_ROLE_MISSING", 409);
            foreach (var slot in Slots.Where(slot => slot.Source == work.Role))
            {
                if (current.Slots.GetValueOrDefault(slot.Key) is not { } target) continue;
                foreach (var required in slot.Targets) candidates.Enqueue((target, required));
            }
        }

        var start = snapshots[bp];
        var sources = snapshots.Values.Where(value => value.Row.Id != bp)
            .OrderBy(value => value.Row.Id)
            .Select(value => new BpUseSourceRef(ProfileOwner, value.Row.Id.ToString("D"), Revision(value.Version.Revision),
                value.Version.Hash, "BP_ROLE_DEPENDENCY")).ToArray();
        var finance = snapshots.Values.OrderBy(value => value.Row.Id).Select(value =>
        {
            var id = value.Row.Id;
            var protector = protection.CreateProtector(ProfileOwner, context.CurrentTenantId.ToString("D"), "revision", id.ToString("D"));
            var links = ReadFinance(value.Version, protector).Where(link => link.Reference is not null)
                .Select(link => new BusinessPartnerFinanceUseV1("finance." + link.Kind, link.Reference!)).ToArray();
            return new BpUseFinanceGroup(id, value.Version.Revision, links);
        }).Where(value => value.Links.Length != 0).ToArray();
        return new(legal, Code(start.Row), start.Version.Revision, start.Version.Hash, start.Row.CurrencyCd!.TrimEnd(),
            RoleSet(start.Row), sources, finance);
    }

    internal static Task<bool> CurrentUseBaseAsync(CP6Context context, string legal, string bpBase, CancellationToken ct)
        => context.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT FROM main_bp.bases b
                JOIN public."M_Base" m ON m."TenantId"=b.tenant_id AND rtrim(m."BaseCd"::text) COLLATE "C"=b.base_cd
                WHERE b.tenant_id={context.CurrentTenantId} AND b.legal_entity_key={legal}
                  AND b.base_cd={bpBase} AND b.enabled AND NOT m."IsDeleted" FOR SHARE OF m) AS "Value"
            """).SingleAsync(ct);
}
