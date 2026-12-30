using System.Globalization;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using static CP6.Core.Services.Mes.MaterialValuesV1;
using static CP6.Core.Services.Mes.BackflushReasonV1;

namespace CP6.Tests.Mes;

public sealed class BackflushIncrementTests
{
    private static MatEvidence ProofOf(string name, string owner = "PLM") =>
        new(new(owner, name, "1"), Digest(new { owner, name }));

    private static readonly BackflushRuleV1 UnitRule = new(ProofOf("unit"), ProofOf("usage"), ProofOf("loss"),
        "1", "1", "0", "1", "0", 8);

    // 模拟已冻结的工单位置和按引用取回的工程原值。库存换算故意与用量不同。
    private sealed record Sample(BackflushAccountV1 Account, WorkOrderMaterialPlanV1 Plan, BackflushRuleV1? Confirmed)
    {
        internal ProductionMaterialBasisV1 Basis(string quantity, ProductionMaterialBasisV1? prior = null)
        {
            var version = prior == null ? 1L : long.Parse(prior.Basis.Version, CultureInfo.InvariantCulture) + 1;
            var domain = Account.BasisDomainId;
            var source = new EngineeringSourceRefV1("MES_EXEC", domain, version.ToString(CultureInfo.InvariantCulture),
                Digest(new { domain, version, quantity, previous = prior?.Basis }));
            return new(Account.Binding.MaterialObligationId, source, prior?.Basis, BindingProof(Account.Binding),
                Account.ApplicationId, Account.Selector, domain, quantity);
        }

        internal BackflushResultV1 Calculate(ProductionMaterialBasisV1 basis, string status = "VALID", Guid? operation = null) =>
            BackflushIncrementV1.Calculate(Account, Plan, Confirmed, operation ?? Plan.OperationId, basis, status);
    }

    private static Sample Create(BackflushRuleV1? rule = null)
    {
        rule ??= UnitRule;
        var bom = new EngineeringSourceRefV1(EngineeringBomValuesV1.Owner, Guid.NewGuid(), "1", Digest("bom"));
        var scope = new MatScope("piece", "1", [new("p1", "0", "20")]);
        var unit = new MatRef("UOM", "kg", "1");
        var planned = new MatQuantity("20", unit);
        var origin = ProofOf("source", "PLANNING");
        var plan = new WorkOrderMaterialPlanV1(Guid.NewGuid(), Guid.NewGuid(), bom, Digest("frozen"),
            new("QA", Guid.NewGuid(), "1", Digest("spec")), origin, origin, origin, origin.Ref, scope,
            rule.UnitBasis, rule.Usage, rule.Loss, planned, planned, [new("one", "TRANSFERRED", scope.Ranges[0], planned, origin, origin)],
            new("ITEM", "same-item", "1", Digest("item")), new("kg", "1"), ProofOf("stock"), origin, "7", "4");
        var binding = new MatBinding(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), plan.OperationId, Digest("snapshot"), "PRODUCTION", scope,
            new(bom.Owner, plan.OccurrenceId.ToString("D"), bom.Version), new("ITEM", "same-item", "1"),
            new("SITE", "site", "1"), unit, rule.Usage.Ref, rule.Loss.Ref, null,
            ProofOf("transition", "MES_WO"), [origin]);
        return new(new(binding, Guid.NewGuid(), Guid.NewGuid(), "GOOD", "BACKFLUSH", rule,
            null, 0m, 0m, false, false), plan, rule);
    }

    private static BackflushAccountV1 Accept(BackflushResultV1 result, decimal expected)
    {
        Assert.Equal(Ready, result.Reason);
        Assert.Equal(expected, result.Increment);
        return Assert.IsType<BackflushAccountV1>(result.OnSettlement);
    }

    private static void Block(BackflushResultV1 result, BackflushReasonV1 expected)
    {
        Assert.Equal(expected, result.Reason);
        Assert.Equal(0m, result.Increment);
        Assert.Null(result.OnSettlement);
    }

    [Fact]
    public void SameItemAtTwoOperationsAndTwoObligationsInOneDomainCountIndependently()
    {
        var a = Create();
        var b = Create();
        Assert.Equal(a.Account.Binding.ItemRef, b.Account.Binding.ItemRef);
        Assert.NotEqual(a.Plan.OperationId, b.Plan.OperationId);
        var first = a.Basis("4");
        Accept(a.Calculate(first), 4);
        Accept(b.Calculate(b.Basis("7")), 7);
        Block(a.Calculate(first, operation: b.Plan.OperationId), BindingMismatch);
        Block(a.Calculate(first, operation: a.Plan.OccurrenceId), BindingMismatch);

        var other = a.Account.Binding with { MaterialObligationId = Guid.NewGuid(), MaterialLineId = Guid.NewGuid() };
        var c = a with { Account = a.Account with { Binding = other, ApplicationId = Guid.NewGuid() } };
        var second = c.Basis("4");
        Assert.Equal(first.Basis, second.Basis);
        Accept(c.Calculate(second), 4);
        Block(c.Calculate(first), BindingMismatch);
    }

    [Fact]
    public void TransportAndGenerationNeverResetClaimOrFixedLoss()
    {
        var sample = Create(UnitRule with { FixedLoss = "2" });
        var zero = sample.Basis("0");
        var start = Accept(sample.Calculate(zero), 0);
        Assert.False(start.FixedTriggered);
        sample = sample with { Account = start };
        var first = sample.Basis("3", zero);
        var intent = new ProductionExecutionIntentV1(start.Binding.RootWorkOrderId, start.Binding.SnapshotId,
            start.Binding.SnapshotDigest, Guid.NewGuid(), sample.Plan.OperationId, Guid.NewGuid(), "WO",
            Guid.NewGuid(), Guid.NewGuid(), "1", Digest("event"), new("MES_SITE", Guid.NewGuid(), "1", Digest("site")),
            "REPORT", "CUMULATIVE", "3", "0", "2026-12-30T00:00:00Z", "0", "0", "0",
            [new(first.ObligationId, first.Binding, first.ApplicationId, first.Selector, first.BasisDomainId)]);
        var receipt = new ProductionExecutionReceiptV1(Guid.NewGuid(), intent, "2", "RUNNING", "3", "0", "3", "0", [first], []);
        BackflushResultV1 Read(ProductionExecutionReceiptV1 r) =>
            sample.Calculate(Assert.Single(r.Materials), operation: r.Intent.OccurrenceId);
        var settled = Accept(Read(receipt), 5);
        Assert.True(settled.FixedTriggered);
        sample = sample with { Account = settled };
        var successor = receipt with { OperationId = Guid.NewGuid(), Intent = intent with { Generation = Guid.NewGuid() } };
        Block(Read(successor), Replay);
        var next = sample.Basis("4", first);
        var last = Accept(Read(successor with { Materials = [next] }), 1);
        Assert.Equal(6m, last.SettledTarget);
        Assert.True(last.FixedTriggered);
        Block((sample with { Account = last }).Calculate(first), OlderRevision);
    }

    [Fact]
    public void GapBlocksUntilExactPredecessorIsSettledAndConflictsNeverAdvance()
    {
        var sample = Create();
        var first = sample.Basis("2");
        var next = sample.Basis("5", first);
        var third = sample.Basis("8", next);
        Block(sample.Calculate(next), MissingPredecessor);
        Block(sample.Calculate(first with { Previous = first.Basis }), MissingPredecessor);
        sample = sample with { Account = Accept(sample.Calculate(first), 2) };
        Block(sample.Calculate(first with { Quantity = "7" }), RevisionConflict);
        Block(sample.Calculate(first with { Basis = first.Basis with { Digest = Digest("other") } }), RevisionConflict);
        Block(sample.Calculate(next with { Previous = null }), MissingPredecessor);
        Block(sample.Calculate(next with { Previous = first.Basis with { Digest = Digest("wrong") } }), MissingPredecessor);
        Block(sample.Calculate(third with { Previous = first.Basis }), MissingPredecessor);
        sample = sample with { Account = Accept(sample.Calculate(next), 3) };
        Assert.Equal(8m, Accept(sample.Calculate(third), 3).SettledTarget);
    }

    [Theory]
    [InlineData("CORRECTED", "0")]
    [InlineData("CORRECTED", "10")]
    [InlineData("CORRECTED", "11")]
    [InlineData("RETRACTED", "0")]
    [InlineData("RETRACTED", "11")]
    [InlineData("VALID", "9.99999999")]
    public void NonMonotoneOrRevisedBasisRequiresParentEvenAtSameRoundedTarget(string status, string quantity)
    {
        var sample = Create(UnitRule with { Scale = 0 });
        var first = sample.Basis("10");
        sample = sample with { Account = Accept(sample.Calculate(first), 10) };
        Block(sample.Calculate(sample.Basis(quantity, first), status), ParentCaseRequired);
    }

    [Fact]
    public void UnresolvedResultBlocksWithoutSettlingOrSpendingVariance()
    {
        var sample = Create();
        var first = sample.Basis("10");
        var saved = Accept(sample.Calculate(first), 10) with { Variance = 2m };
        var next = sample.Basis("35", first);
        sample = sample with { Account = saved with { Pending = true } };
        Block(sample.Calculate(next), Unresolved);
        sample = sample with { Account = saved };
        Block(sample.Calculate(next, "UNKNOWN"), Unresolved);
        Block(sample.Calculate(next, "PENDING"), Unresolved);
        var settled = Accept(sample.Calculate(next), 25);
        Assert.Equal(2m, settled.Variance);
        Assert.Equal(37m, settled.SettledTarget + settled.Variance);
        Assert.Equal(saved, sample.Account);
    }

    [Theory]
    [InlineData("1", "3", "1", "2", "0.005", 2, "1", "0.51")]
    [InlineData("1", "3", "1", "2", "0", 8, "2", "1")]
    [InlineData("1", "3", "0", "1", "0", 8, "0.00000001", "0.00000001")]
    [InlineData("1", "1", "1", "1000000000000000000000000000000", "0", 8, "1", "1.00000001")]
    [InlineData("999999999999999999999999999999", "999999999999999999999999999999", "0", "1", "0", 8,
        "9999999999999.99999999", "9999999999999.99999999")]
    public void ExactRationalsRoundUpOnlyOnce(string n, string d, string ln, string ld, string fixedLoss,
        int scale, string basis, string expected)
    {
        var sample = Create(UnitRule with { UsageNumerator = n, UsageDenominator = d, LossNumerator = ln,
            LossDenominator = ld, FixedLoss = fixedLoss, Scale = scale });
        Accept(sample.Calculate(sample.Basis(basis)), Number(expected));
    }

    [Fact]
    public void InvalidQuantitiesAndOverflowCannotBecomeZeroOrPartialConsumption()
    {
        var sample = Create(UnitRule with { FixedLoss = "0.00000001" });
        foreach (var quantity in new[] { "-1", "1e0", "", "0.000000001", "10000000000000", null! })
            Block(sample.Calculate(sample.Basis(quantity)), InvalidQuantity);
        Block(sample.Calculate(sample.Basis("9999999999999.99999999")), QuantityOverflow);
        var scale = Create(UnitRule with { Scale = 0 });
        Block(scale.Calculate(scale.Basis("9999999999999.1")), QuantityOverflow);
    }

    [Fact]
    public void DomainApplicationSelectorModeAndOperationAreFrozen()
    {
        var sample = Create();
        var fact = sample.Basis("12");
        var wrong = Guid.NewGuid();
        foreach (var altered in new[]
        {
            fact with { ObligationId = wrong }, fact with { ApplicationId = wrong },
            fact with { Selector = "PROCESSED" }, fact with { BasisDomainId = wrong },
            fact with { Basis = fact.Basis with { Id = wrong } },
            fact with { Basis = fact.Basis with { Owner = "MES-EXEC" } },
            fact with { Basis = fact.Basis with { Version = "01" } },
            fact with { Basis = fact.Basis with { Digest = "" } }, fact with { Basis = null! },
            fact with { Binding = null! }, fact with { Binding = fact.Binding with { Ref = null! } },
            fact with { Binding = fact.Binding with { Ref = fact.Binding.Ref with { Owner = "MES_WO" } } },
            fact with { Binding = fact.Binding with { Ref = fact.Binding.Ref with { Version = "2" } } },
            fact with { Binding = fact.Binding with { Ref = fact.Binding.Ref with { Id = wrong.ToString("D") } } },
            fact with { Binding = fact.Binding with { Digest = Digest("other") } }
        }) Block(sample.Calculate(altered), BindingMismatch);
        Block((sample with { Account = sample.Account with { Mode = "EXPLICIT" } }).Calculate(fact), BindingMismatch);
        Block((sample with { Plan = sample.Plan with { OperationId = wrong } }).Calculate(fact), BindingMismatch);
        Block((sample with { Plan = sample.Plan with { OccurrenceId = wrong } }).Calculate(fact), BindingMismatch);
        var processed = sample with { Account = sample.Account with { Selector = "PROCESSED" } };
        Accept(processed.Calculate(processed.Basis("12")), 12);
    }

    [Fact]
    public void MatUuidUsesValueForBindingAndReplay()
    {
        var sample = Create();
        var fact = sample.Basis("2");
        var upper = fact.Binding.Ref with { Id = fact.ObligationId.ToString("D").ToUpperInvariant() };
        var alternate = fact with { Binding = fact.Binding with { Ref = upper } };
        var saved = Accept(sample.Calculate(alternate), 2);
        Block((sample with { Account = saved }).Calculate(fact), Replay);
    }

    [Fact]
    public void FrozenProofsMustStillBeConfirmedAndMatchEveryField()
    {
        var sample = Create();
        var fact = sample.Basis("1");
        Block((sample with { Confirmed = null }).Calculate(fact), RuleUnproven);
        foreach (var reference in new[]
        {
            UnitRule.Usage with { Ref = UnitRule.Usage.Ref with { Id = "other" } },
            UnitRule.Usage with { Ref = UnitRule.Usage.Ref with { Version = "2" } },
            UnitRule.Usage with { Ref = UnitRule.Usage.Ref with { Owner = "PLANNING" } },
            UnitRule.Usage with { Digest = Digest("other") }, UnitRule.Usage with { Digest = "" },
            UnitRule.Usage with { Ref = null! }, null!
        })
        {
            var current = UnitRule with { Usage = reference };
            Block((sample with { Confirmed = current }).Calculate(fact), RuleUnproven);
            Block((sample with { Plan = sample.Plan with { Usage = reference } }).Calculate(fact), RuleUnproven);
        }
        foreach (var current in new[]
        {
            UnitRule with { Loss = ProofOf("other") }, UnitRule with { UnitBasis = ProofOf("other") },
            UnitRule with { UsageNumerator = "10" }, UnitRule with { Scale = 5 }, UnitRule with { FixedLoss = "12" }
        }) Block((sample with { Confirmed = current }).Calculate(fact), RuleUnproven);
    }

    [Fact]
    public void EquallyInvalidEvidenceOnBothSidesDoesNotProveARule()
    {
        foreach (var rule in new[]
        {
            UnitRule with { Usage = ProofOf("usage", "PLANNING") },
            UnitRule with { Usage = ProofOf("") }, UnitRule with { UnitBasis = null! },
            UnitRule with { Loss = UnitRule.Loss with { Digest = null! } },
            UnitRule with { Loss = UnitRule.Loss with { Ref = UnitRule.Loss.Ref with { Version = "" } } },
            UnitRule with { UsageDenominator = "0" }, UnitRule with { LossDenominator = "0" },
            UnitRule with { LossNumerator = "-1" }, UnitRule with { UsageNumerator = "0" },
            UnitRule with { FixedLoss = "-1" }, UnitRule with { Scale = -1 }, UnitRule with { Scale = 9 }
        })
        {
            var sample = Create(rule);
            Block(sample.Calculate(sample.Basis("2")), RuleUnproven);
        }
    }

    [Fact]
    public void InconsistentSettlementCannotReopenBudgetOrLoseTrigger()
    {
        var sample = Create(UnitRule with { FixedLoss = "2" });
        var first = sample.Basis("3");
        var saved = Accept(sample.Calculate(first), 5);
        var next = sample.Basis("4", first);
        foreach (var invalid in new[]
        {
            saved with { Head = null }, saved with { FixedTriggered = false }, saved with { SettledTarget = 3 },
            saved with { Head = first with { ApplicationId = Guid.NewGuid() } }
        }) Block((sample with { Account = invalid }).Calculate(next), InvalidSettlement);
        // 父案已将基数更正为零，固定损耗仍在稳定账户中。
        var corrected = sample.Basis("0", first);
        var retained = saved with { Head = corrected, SettledTarget = 2 };
        Accept((sample with { Account = retained }).Calculate(sample.Basis("1", corrected)), 1);
    }

    [Fact]
    public void RandomSplitsMatchSingleReportAndAdvanceAcrossZeroDeltas()
    {
        var random = new Random(806);
        var sawZero = false;
        for (var group = 0; group < 250; group++)
        {
            string Term(int min) => random.Next(min, 1000).ToString(CultureInfo.InvariantCulture);
            var original = Create(UnitRule with { UsageNumerator = Term(1), UsageDenominator = Term(1),
                LossNumerator = Term(0), LossDenominator = Term(1), FixedLoss = Format(random.Next(1000) / 1000m),
                Scale = random.Next(9) });
            var split = original;
            decimal cumulative = 0, total = 0;
            var count = random.Next(2, 24);
            for (var part = 0; part < count; part++)
            {
                cumulative += random.Next(1, 10000) / 100000m;
                var basis = split.Basis(Format(cumulative), split.Account.Head);
                var result = split.Calculate(basis);
                Assert.Equal(Ready, result.Reason);
                Assert.True(result.Increment >= 0);
                sawZero |= result.Increment == 0;
                total += result.Increment;
                split = split with { Account = Assert.IsType<BackflushAccountV1>(result.OnSettlement) };
                Assert.Equal(basis, split.Account.Head);
                Assert.Equal(total, split.Account.SettledTarget);
            }
            Accept(original.Calculate(original.Basis(Format(cumulative))), total);
        }
        Assert.True(sawZero);
    }
}
