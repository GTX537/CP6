using CP6.Core.Services.Fin.FundsEvidenceAdapters;
using CP6.Platform.AspNetCore;
using CP6.Platform.AspNetCore.HttpV2;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using System.Reflection;
using CP6.Core.Auth;
using CP6.WebApi.Controllers.Fin;
using Microsoft.AspNetCore.Mvc;

namespace CP6.Tests.Fin;

public sealed class FundsEvidenceRegistrationTests
{
    [Fact]
    public void Bank_get_declares_separate_hidden_action_and_keeps_old_constructor()
    {
        var controller = typeof(BankReconciliationController);
        var method = Assert.Single(controller.GetMethods(), m => m.GetCustomAttribute<HttpGetAttribute>()?.Template ==
            "{statementId}/accounts/{accountId}/lines/{lineId}/funds/{context}");
        var permission = Assert.Single(method.GetCustomAttributes<RequirePermissionAttribute>());
        Assert.True(permission.HideDeniedResource);
        var args = method.CustomAttributes.Single(a => a.AttributeType == typeof(RequirePermissionAttribute)).ConstructorArguments;
        Assert.Equal("fin-bank-reconciliation", args[0].Value);
        Assert.Equal("verify-funds", args[1].Value);
        Assert.Single(method.GetParameters(), p => p.IsDefined(typeof(FromServicesAttribute)));
        Assert.Equal("IBankReconService", Assert.Single(Assert.Single(controller.GetConstructors()).GetParameters()).ParameterType.Name);
    }

    [Fact]
    public void Platform_package_exposes_the_read_deadline_and_controlled_retry_contract()
    {
        Assert.True(Enum.IsDefined(Cp6HttpOperationKind.IdempotentRead));
        Assert.True(Enum.IsDefined(Cp6HttpRetryMode.Disabled));
        Assert.True(Enum.IsDefined(Cp6HttpV2Failure.TotalTimeout));
        Assert.NotNull(typeof(Cp6HttpDeadline).GetProperty("Token"));
        Assert.NotNull(typeof(Cp6HttpDeadline).GetMethod("CreateChild"));
        Assert.NotNull(typeof(Cp6RetryDecision).GetMethod("WaitAsync"));
        Assert.NotNull(typeof(Cp6HttpV2Exception).GetProperty("Outcome"));
        Assert.Contains(typeof(Cp6HttpResilienceServiceCollectionExtensions).GetMethods(), m =>
            m.Name == "AddCp6HttpResilience" && m.GetParameters().Any(p => p.ParameterType == typeof(Cp6HttpV2Profile)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Production_startup_rejects_a_mixed_or_replaced_source(bool replace)
    {
        var builder = Host.CreateEmptyApplicationBuilder(null);
        builder.Services.AddLogging();
        UnavailableFundsSourceV1.Register(builder.Services);
        if (replace) builder.Services.RemoveAll<IFundsSourceV1>();
        var simulated = new SimulatedFundsSourceV1();
        builder.Services.AddSingleton<IFundsSourceV1>(simulated);
        using var host = builder.Build();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync());
        Assert.Equal("生产资金来源登记不合法。", error.Message);
        Assert.Equal(0, simulated.Calls);
    }

    [Fact]
    public async Task Production_can_never_use_cached_evidence_and_respects_cancellation()
    {
        var source = new UnavailableFundsSourceV1();
        var key = new FundsLocatorV1(new("BANK-TEST", Guid.NewGuid(), "SIM-LEGAL", "SIM-BOOK", "REAL"),
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        Assert.Null(await source.ReadAsync(key, default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await source.ReadAsync(key, new(true)));
    }
}
