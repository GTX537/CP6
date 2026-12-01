using CP6.Core.Auth;
using CP6.Entity.DomainModels;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.FxPublicationRules;

namespace CP6.Core.Services.Fin;

public sealed partial class FxPublicationOwnerV1
{
    internal Task<object> Legacy(string action, Guid? id, string? currency, FxRate? input,
        Func<Task<object>> body, Func<CancellationToken, Task<Guid>> actor, CancellationToken ct) =>
        Run(actor, async (current, token) =>
        {
            Allow(current, "read", "source-read", action);
            var write = action is "add" or "edit" or "del";
            if (write) Require(Fields.All(field => Access(current, field.Name) == 1), "FX_FIELD_READ_ONLY", 403);
            Require(input == null || input.TenantId == Guid.Empty || input.TenantId == db.CurrentTenantId, "FX_FORBIDDEN", 403);
            var tenant = db.CurrentTenantId;
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT cp6_fin_fx_v1.gate({tenant})", token);
            var old = id.HasValue ? await db.FxRates.AsNoTracking().Where(r => r.Id == id && !r.IsDeleted)
                .Select(r => r.CurrencyCd).SingleOrDefaultAsync(token) : null;
            var selected = string.IsNullOrWhiteSpace(currency) ? null : currency.Trim().ToUpperInvariant();
            var governed = await db.Database.SqlQuery<bool>($"""
                SELECT cp6_fin_fx_v1.legacy_registered({tenant},{selected},{old},{selected == null && id == null}) AS "Value"
                """).SingleAsync(token);
            Require(!governed, "FX_OWNER_REQUIRED", 409);
            try { return await body(); }
            catch (InvalidOperationException e) when (e.Message.StartsWith("PA-MSG-FX-", StringComparison.Ordinal))
            { throw Error(e.Message.Split(':')[0], 400); }
        }, ct);
}
