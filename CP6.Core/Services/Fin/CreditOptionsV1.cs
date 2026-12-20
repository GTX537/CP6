using System.Data;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Fin;

public sealed record CreditBookOptionV1(Guid Context, string LegalEntityKey, string LedgerKey);
public sealed record CreditOptionsV1(Guid OrderId, string Number, string Customer, CreditBookOptionV1[] Books,
    string[] Actions);

public sealed partial class CreditExposureOwnerV1
{
    public async Task<CreditOptionsV1> OptionsAsync(string? number, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(number)) throw GlSourceWireV1.Hidden();
        try
        {
            return await iam.ExecuteWithKnownAbortAsync(null, operations.CurrentSubjectAsync, async (current, token) =>
            {
                var authority = await operations.AuthorityAsync(OperationsOwnerV1.FinCost, "credit-options-read", token);
                var access = new OperationsAccessV1(db, operations, authority);
                if (access.ActorId != current.UserId) throw GlSourceWireV1.Hidden();
                await access.ActionAsync(OperationsOwnerV1.FinCost, ExposureAction, token);
                await store.RequireReader(access.ActorId, token);
                var order = await orderRead.ParticipateOrderReadAsync(async (reader, cancel) =>
                {
                    if (reader.SubjectId != access.ActorId || !reader.Price || !reader.Amount) throw GlSourceWireV1.Hidden();
                    return await reader.Headers.Where(row => row.WebOrderNo == number)
                        .Select(row => new { row.Id, row.CustomerCd }).SingleOrDefaultAsync(cancel) ?? throw GlSourceWireV1.Hidden();
                }, token);
                await sales.Order(order.Id, access.ActorId, token);
                var reader = await access.SourceAsync(OperationsOwnerV1.BusinessPartner, token);
                if (!await reader.BusinessPartners().AnyAsync(p => p.BpCd == order.CustomerCd, token)) throw GlSourceWireV1.Hidden();
                var books = new List<CreditBookOptionV1>();
                foreach (var ledger in await finance.ListAsync(access.ActorId, token))
                {
                    var context = await finance.IssueContextAsync(ledger.Id, access.ActorId, token);
                    books.Add(new(context, ledger.LegalEntityKey, ledger.LedgerKey));
                }
                var actions = new List<string>();
                foreach (var action in new[] { EvaluateAction, ResultAction, ReserveAction, RequestAction, DecideAction })
                {
                    try { await access.ActionAsync(OperationsOwnerV1.FinCost, action, token); }
                    catch (OrderPriceCorrectionException e) when (e.Status == 403) { continue; }
                    actions.Add(action);
                }
                await operations.ValidateFinalAuthorityAsync(access, access.ActorId, token);
                return new CreditOptionsV1(order.Id, number, order.CustomerCd, books.ToArray(), actions.ToArray());
            }, ct, IsolationLevel.Serializable);
        }
        catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404) { throw GlSourceWireV1.Hidden(); }
        catch (CurrentPermissionUnavailableException) { throw GlSourceWireV1.Hidden(); }
        catch (IamAdministrationExceptionV1 e) when (e.Status == 403) { throw GlSourceWireV1.Hidden(); }
        catch (IamAdministrationExceptionV1) { throw CreditIdentityWireV1.Error("OWNER_UNAVAILABLE", 503); }
    }
}
