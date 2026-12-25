using System.Text.Json;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Fin.FundsEvidenceAdapters;

namespace CP6.Tests.Fin;

/// <summary>仅在隔离宿主签发模拟原件。登记、原件和当前控制可独立变化，不从核验请求拼出证明。</summary>
internal sealed class SimulatedFundsSourceV1 : IFundsSourceV1
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private static readonly Guid Institution = Guid.NewGuid(), Issuer = Guid.NewGuid(), Own = Guid.NewGuid(),
        Other = Guid.NewGuid(), AccountVersion = Guid.NewGuid();
    internal FundsObservationV1? Observation;
    internal Func<Task>? BeforeReturn;
    internal int Calls;

    public async Task<FundsObservationV1?> ReadAsync(FundsLocatorV1 locator, CancellationToken ct)
    {
        Calls++;
        ct.ThrowIfCancellationRequested();
        if (BeforeReturn != null) await BeforeReturn();
        return Observation;
    }

    internal static FundsObservationV1 Issue(FundsSubjectV1 subject, string method)
    {
        var outgoing = subject.Direction == "OUT";
        var purpose = (method == "REFUND", outgoing) switch
        {
            (true, false) => "SUPPLIER_REFUND",
            (true, true) => "CUSTOMER_REFUND",
            (false, true) => "SUPPLIER_PAYMENT",
            _ => "CUSTOMER_RECEIPT"
        };
        var cash = method == "CASH";
        var owner = cash ? "CASH" : "BANK";
        var source = new FundsRegistrationV1("SIMULATED", "FUNDS-EVIDENCE-V1", subject.Locator.Scope,
            Institution, Issuer, owner, purpose, "OWN_FUNDS", Own, subject.Locator.AccountId, AccountVersion,
            cash ? "OWN_CASH" : "OWN_BANK", "CNY", 2, Now.AddHours(-2), Now.AddHours(1), true);
        var claim = new FundsClaimV1("SIMULATED", "FUNDS-EVIDENCE-V1", Guid.NewGuid(), Guid.NewGuid(), subject,
            Institution, Issuer, owner, AccountVersion, source.AccountKind, method, purpose,
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), outgoing ? Own : Other, outgoing ? Other : Own,
            "98.00000000", "0.00000000", "98.00000000",
            method switch { "CASH" => "DELIVERED", "CHECK" => "CLEARED", _ => "SETTLED" });
        FundsObservationV1? prior = null;
        if (method == "REFUND")
            prior = Issue(subject with { Locator = subject.Locator with { LineId = Guid.NewGuid() },
                Direction = outgoing ? "IN" : "OUT" }, "TRANSFER");
        object detail = method switch
        {
            "TRANSFER" => new TransferV1(Guid.NewGuid()),
            "CHECK" => new CheckV1(Guid.NewGuid(), Now.AddMinutes(-50), Guid.NewGuid(), Now.AddMinutes(-40),
                Guid.NewGuid(), Now.AddMinutes(-30), null, null),
            "CASH" => new CashV1(Guid.NewGuid(), "CNY", "100.00000000", Guid.NewGuid(), Now.AddMinutes(-20),
                claim.Payee, null, Guid.NewGuid(), Guid.NewGuid(), true, true, true, Guid.NewGuid(), true,
                Guid.NewGuid(), "HANDOVER"),
            "REFUND" => new RefundV1(Guid.NewGuid(), prior!.Control.Reference, prior.Expected.TransactionRoot, prior.Expected.Leg),
            _ => throw new ArgumentOutOfRangeException(nameof(method))
        };
        var proof = new FundsProofV1(claim, Now.AddHours(-1), Now.AddMinutes(45), JsonSerializer.SerializeToElement(detail));
        var raw = JsonSerializer.Serialize(proof);
        return new(source, claim, raw, new(new(owner, claim.Id, claim.Version, Digest(raw)), true, false, Now.AddMinutes(35)), prior);
    }

    internal static string Digest(string raw) => GlAccountWorkflowStoreV1.Digest(raw);

    internal static FundsObservationV1 Reissue(FundsObservationV1 observation, FundsProofV1 proof)
    {
        var raw = JsonSerializer.Serialize(proof);
        return observation with { Original = raw, Control = observation.Control with
            { Reference = observation.Control.Reference with { Digest = Digest(raw) } } };
    }
}
