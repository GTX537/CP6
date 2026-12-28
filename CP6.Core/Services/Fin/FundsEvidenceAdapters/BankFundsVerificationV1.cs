using Microsoft.Extensions.DependencyInjection;

namespace CP6.Core.Services.Fin.FundsEvidenceAdapters;

public sealed class BankFundsVerificationV1
{
    private readonly FundsEvidenceReadGateV1 gate;
    private readonly IFundsSourceV1 source;

    internal BankFundsVerificationV1(FundsEvidenceReadGateV1 gate, IFundsSourceV1 source)
        => (this.gate, this.source) = (gate, source);

    public static void Register(IServiceCollection services) => UnavailableFundsSourceV1.Register(services);

    public async Task<FundsVerificationV1?> VerifyAsync(Guid context, Guid account, Guid statement, Guid line, CancellationToken ct)
    {
        var before = await gate.Resolve(context, account, statement, line, ct);
        if (before == null) return null;
        FundsObservationV1? observation;
        try { observation = await source.ReadAsync(before.Subject.Locator, ct); }
        catch (TimeoutException) { observation = null; }
        catch (HttpRequestException) { observation = null; }
        catch (IOException) { observation = null; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { observation = null; }

        // 包括缺源、撤回、超时在内的所有答复都必须仍有权读取同一版本。
        if (before != await gate.Resolve(context, account, statement, line, ct)) return null;
        if (source is UnavailableFundsSourceV1)
            return new("UNAVAILABLE", null, "UNAVAILABLE", "SOURCE_UNAVAILABLE");
        if (observation == null)
            return new(FundsEvidenceContractV1.Simulated, null, "UNAVAILABLE", "SOURCE_UNAVAILABLE");
        return FundsEvidenceOwnerV1.Verify(before.Subject, observation, await gate.Now(ct));
    }
}
