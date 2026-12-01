using CP6.Core.Persistence;
using CP6.Core.Services.Plm;
using CP6.Entity.DomainModels;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.FxPublicationRules;

namespace CP6.Core.Services.Fin;

public sealed partial class FxPublicationOwnerV1
{
    internal async Task<object> Legacy(string action, Guid? id, string? currency, FxRate? input,
        Func<Task<object>> body, Func<CancellationToken, Task<Guid>> actor, CancellationToken ct)
    {
        var tenant = db.CurrentTenantId;
        var selected = currency?.Trim().ToUpperInvariant();
        var allCurrencies = action == "read" && string.IsNullOrEmpty(selected);
        var legacy = await EngineeringIterationService.RetrySerialization<object?>(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT cp6_fin_fx_v1.gate({tenant})", ct);
            var old = id.HasValue ? await db.FxRates.AsNoTracking().Where(r => r.Id == id && !r.IsDeleted)
                .Select(r => r.CurrencyCd.Trim().ToUpper()).SingleOrDefaultAsync(ct) : null;
            var governed = await db.Database.SqlQuery<bool>($"""
                SELECT cp6_fin_fx_v1.legacy_registered({tenant},{selected},{old},{allCurrencies}) AS "Value"
                """).SingleAsync(ct);
            if (governed || action == "add")
                Require(input == null || input.TenantId == Guid.Empty || input.TenantId == tenant, "FX_FORBIDDEN", 403);
            if (governed) return null;

            var committing = false;
            try
            {
                var result = await body();
                ct.ThrowIfCancellationRequested();
                committing = true;
                await tx.CommitAsync(ct);
                return result;
            }
            catch (Exception error)
            {
                db.ChangeTracker.Clear();
                if (committing && DatabaseFailureClassifier.Classify(error).SqlState != "40001")
                    throw Error("IAM_OPERATION_UNKNOWN", 503);
                throw;
            }
        }, ct, maxAttempts: 3);
        if (legacy != null) return legacy;

        // Series 登记不可撤销。先释放汇率锁，再按 Owner 的身份锁序给出受管入口的拒绝结果。
        return await Run(actor, (current, _) =>
        {
            Allow(current, "read", "source-read", action);
            if (action is "add" or "edit" or "del")
                Require(Fields.All(field => Access(current, field.Name) == 1), "FX_FIELD_READ_ONLY", 403);
            throw Error("FX_OWNER_REQUIRED", 409);
        }, ct);
    }
}
