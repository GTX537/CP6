using CP6.Core.Services.Wms;
using static CP6.Core.Services.Wms.RmaRangeSetV1;
using static CP6.Core.Services.Wms.WebRollRulesV1;

namespace CP6.Tests.Wms;

// 以下签发者、批准、收货和当前切点均为假设已核实的单测输入，不是生产工程依据。
public sealed class WebRollRulesV1Tests
{
    private static Guid Id(int n) => new(n, 0xab, 0xcd, 0, 0, 0, 0, 0, 0, 0, 1);
    private static Reference Ref(int n, string owner = "TEST") => new(owner, Id(n), "1", new string('a', 64));
    private static readonly Material Paper = new("PAPER", "K280", "T", new("K", 280));
    private static readonly Demand Need = new(new(Id(1), Id(2)), Id(3), Ref(4), Ref(5), Ref(6), Id(7),
        new(Ref(8), Ref(9), Ref(10), new("M", "1")), Ref(11), Paper, new(905, "MM"), new(250, "M"), true);

    private static Exact Sample(int n = 1, decimal width = 905, decimal remaining = 1000,
        decimal? available = null, Demand? request = null)
    {
        var demand = request ?? Need;
        var source = new Source(demand.Scope, "TEST-IN", $"physical-{n}", Ref(100 + n, "WMS_IN"),
            $"line-{n}", Id(200 + n), Id(300 + n), demand.Dimensions, 1000);
        var profile = new Profile(demand.Profile, "WEB_ROLL_LENGTH", true, demand.Material,
            demand.Dimensions.BaseUom, "MM", 3, "M", 8, "TEST-MAP");
        var identity = new Identity(Id(400 + n), source, demand.Purpose, profile, Ref(500 + n, "TEST-MAP"),
            demand.Material, new(width, "MM"), new(1000, "M"), new(40, "M"), Id(600 + n), DateTimeOffset.UnixEpoch);
        var map = new LengthMap(identity, [new(0, 1000)], "UNIFORM_OVER_DECLARED_SPANS", "COMPLETE",
            demand.Dimensions.BaseUom, "M", 1, 1);
        static Stock Qty(decimal q) => new(q, q == 0 ? [] : [new(0, q)]);
        var facts = new Current(demand, identity, demand.LocationId, Qty(remaining), Qty(available ?? remaining),
            Authorized: true, SourceVerified: true, ApprovalCurrent: true, QualityAllowed: true,
            LocationAllowed: true, OwnerAllowed: true, TechnicalAllowed: true);
        return new(identity.RollId, identity, source, map, facts);
    }

    // 在三份输入同时换掉一个字段，验证即使两侧同缺也不能通过。
    private static Exact Rebind(Exact x, Identity identity) => x with
    {
        RollId = identity.RollId, Identity = identity, Inbound = identity.Source,
        Map = x.Map! with { Subject = identity }, Facts = x.Facts! with { Subject = identity }
    };

    private static Decision One(Exact x, Demand? request = null) => Assert.Single(Evaluate(request ?? Need, x));

    private static void Reject(Decision result, string status, string? reason = null)
    {
        Assert.Equal(status, result.Status);
        Assert.False(string.IsNullOrWhiteSpace(result.Reason));
        if (reason != null) Assert.Equal(reason, result.Reason);
        Assert.Null(result.Selection);
        Assert.False(result.RequiredSlit);
    }

    [Fact]
    public void ObservationNeverCreatesIdentityOrCurrentQuantity()
    {
        var result = Assert.Single(Evaluate(Need, new Observation(Id(20), new(1000, "M"))));
        Reject(result, "QUARANTINED", "OBSERVATION_ONLY");
        Assert.Equal(new Measure(1000, "M"), result.ObservedLength);
        Assert.Null(result.Identity);
        Assert.Null(result.Balance);
    }

    [Fact]
    public void PaperMapsOnceAndUsesFreeSharesNotLocalRemaining()
    {
        var x = Sample();
        var result = One(x with { Map = x.Map! with { Spans = [new(0, 400), new(400, 1000)] } });
        Assert.Equal("MATCH", result.Status);
        Assert.Equal("DIRECT", result.Reason);
        Assert.False(result.RequiredSlit);
        Assert.Equal(new Balance(1000, 1000, 1000, 1000, 1000, "ACTIVE"), result.Balance);
        var limited = One(Sample(remaining: 700, available: 249));
        Reject(limited, "EXCLUDED", "INSUFFICIENT_AVAILABLE");
        Assert.Equal(new Balance(1000, 700, 700, 249, 249, "IN_USE"), limited.Balance);
        Assert.Equal("MATCH", One(Sample(remaining: 700, available: 250)).Status);
    }

    [Fact]
    public void FilmUsesExplicitProfileAndExactUnitsWithoutPaperDefaults()
    {
        var d = Need with { Material = new("FILM", "PET12", "MD", null), Profile = Ref(77),
            Width = new(0.905m, "M"), Length = new(250000, "MM"),
            Dimensions = Need.Dimensions with { BaseUom = new("MM", "1") } };
        var x = Sample(request: d);
        var film = Rebind(x, x.Identity with { Source = x.Identity.Source with { Quantity = 1000000 } });
        film = film with { Map = film.Map! with { Spans = [new(0, 1000000)], Numerator = 2, Denominator = 2000 },
            Facts = film.Facts! with { Physical = new(700000, [new(300000, 1000000)]),
                Free = new(250000, [new(350000, 600000)]) } };
        var result = One(film, d);
        Assert.Equal("MATCH", result.Status);
        Assert.Equal(905m, result.WidthMm);
        Assert.Equal(new Balance(1000, 700000, 700, 250000, 250, "IN_USE"), result.Balance);
        Assert.Null(result.Identity!.Material.Paper);
        Assert.Equal("MD", result.Identity.Material.Direction);
        foreach (var bad in new[] { d.Material with { Direction = "" }, d.Material with { Specification = " " },
                     d.Material with { Paper = new("K", 280) }, d.Material with { Kind = "OTHER" } })
            Reject(One(Sample(request: d with { Material = bad }), d with { Material = bad }), "QUARANTINED");
    }

    [Fact]
    public void RankingIsDirectThenShortestRemainingThenWidthThenRollId()
    {
        var rows = new Intake[] { Sample(6, 950, 260), Sample(5, 930, 260), Sample(4, 990, 250),
            Sample(3, 905, 500, 250), Sample(2, 905, 300), Sample(1, 905, 300), Sample(7, 904) };
        var expected = new[] { 1, 2, 3, 4, 5, 6, 7 }.Select(n => Id(400 + n)).ToArray();
        foreach (var batch in new[] { rows, rows.Reverse().ToArray() })
        {
            var results = Evaluate(Need, batch);
            Assert.Equal(expected, results.Select(r => r.RollId));
            Assert.All(results.Take(3), r => Assert.Equal("DIRECT", r.Reason));
            Assert.All(results.Skip(3).Take(3), r =>
            {
                Assert.Equal("MATCH", r.Status);
                Assert.Equal("REQUIRED_SLIT", r.Reason);
                Assert.True(r.RequiredSlit);
            });
            Reject(results.Last(), "EXCLUDED", "TOO_NARROW");
        }
        var noCut = Need with { AllowSlit = false };
        Reject(One(Sample(width: 906, request: noCut), noCut), "EXCLUDED", "SLIT_FORBIDDEN");
        Assert.Equal("DIRECT", One(Sample(request: noCut), noCut).Reason);
        var reverse = Need with { Material = Paper with { Direction = "Y" } };
        var x = Sample();
        Reject(One(x with { Facts = x.Facts! with { Request = reverse } }, reverse), "EXCLUDED", "DIRECTION");
    }

    [Fact]
    public void ThresholdOnlyClassifiesAndExhaustedDoesNotMeanDisposed()
    {
        var d = Need with { Length = new(40, "M") };
        var x = Sample(remaining: 40, request: d);
        var remnant = One(x, d);
        Assert.Equal("MATCH", remnant.Status);
        Assert.Equal("REMNANT_CANDIDATE", remnant.Balance!.State);
        Assert.Equal(40m, remnant.Balance.RemainingM);
        var empty = One(Sample(remaining: 0));
        Reject(empty, "EXCLUDED", "EXHAUSTED");
        Assert.Equal("EXHAUSTED", empty.Balance!.State);
        foreach (var edge in new[] { 0, 1000 })
            Assert.Equal("MATCH", One(Rebind(x, x.Identity with { Threshold = new(edge, "M") }), d).Status);
        foreach (var bad in new[] { -1, 1001 })
            Reject(One(Rebind(x, x.Identity with { Threshold = new(bad, "M") }), d), "QUARANTINED");
    }

    [Fact]
    public void AreaUsesDimensionsAndNeverAddsChildLengths()
    {
        static decimal Area(decimal width) => AreaM2(new(width, "MM"), new(500, "M"))!.Value;
        Assert.Equal(655m, Area(1310));
        Assert.Equal(452.5m, Area(905));
        Assert.Equal(195m, Area(390));
        Assert.Equal(7.5m, Area(15));
        Assert.Equal(Area(1310), Area(905) + Area(390) + Area(15));
        Assert.Equal(Area(1310), AreaM2(new(1.31m, "M"), new(500000, "MM")));
        Assert.Null(AreaM2(new(decimal.MaxValue, "M"), new(2, "M")));
        Assert.Null(AreaM2(new(0.001m, "MM"), new(0.001m, "M")));
        Assert.Null(AreaM2(new(1, "KG"), new(1, "M")));
        Assert.Null(AreaM2(new(0, "MM"), new(1, "M")));
    }

    [Fact]
    public void InboundAndMapMustBindEveryFieldOfTheSameIdentity()
    {
        var x = Sample();
        var i = x.Identity;
        var s = i.Source;
        var dim = s.Dimensions;
        foreach (var other in new[]
        {
            s with { Scope = s.Scope with { TenantId = Id(999) } },
            s with { Scope = s.Scope with { EnvironmentId = Id(999) } },
            s with { Producer = "other" }, s with { PhysicalKey = "other" },
            s with { Receipt = s.Receipt with { Owner = "other" } },
            s with { Receipt = s.Receipt with { Id = Id(999) } },
            s with { Receipt = s.Receipt with { Version = "2" } },
            s with { Receipt = s.Receipt with { Digest = new string('b', 64) } },
            s with { LineKey = "other" }, s with { MovementId = Id(999) }, s with { RootId = Id(999) },
            s with { Quantity = 999 }, s with { Dimensions = dim with { Owner = Ref(999) } },
            s with { Dimensions = dim with { Technical = Ref(999) } },
            s with { Dimensions = dim with { Product = Ref(999) } },
            s with { Dimensions = dim with { BaseUom = new("M", "2") } }
        })
        {
            Reject(One(x with { Inbound = other }), "QUARANTINED");
            Reject(One(x with { Map = x.Map! with { Subject = i with { Source = other } } }), "QUARANTINED");
        }
        foreach (var other in new[]
        {
            i with { RollId = Id(999) }, i with { Purpose = Ref(999) },
            i with { MeasuredAt = i.MeasuredAt.AddTicks(1) }, i with { MeasurementCut = Id(999) },
            i with { Mapping = i.Mapping with { Version = "2" } },
            i with { Profile = i.Profile with { Approval = i.Profile.Approval with { Version = "2" } } },
            i with { Width = new(906, "MM") }, i with { OriginalLength = new(999, "M") },
            i with { Material = Paper with { Specification = "K200" } }
        })
            Reject(One(x with { Map = x.Map! with { Subject = other } }), "QUARANTINED");
        Reject(One(x with { Inbound = null }), "QUARANTINED");
        Reject(One(x with { Map = null }), "QUARANTINED");
        Reject(One(x with { RollId = Id(999) }), "QUARANTINED");
    }

    [Fact]
    public void MissingOrWrongOwnerIsNotEvidenceEvenWhenBothSidesAgree()
    {
        var x = Sample();
        var i = x.Identity;
        var s = i.Source;
        foreach (var bad in new[]
        {
            null!, s.Receipt with { Owner = "OTHER" }, s.Receipt with { Owner = "" },
            s.Receipt with { Id = Guid.Empty }, s.Receipt with { Version = " " },
            s.Receipt with { Digest = null! }, s.Receipt with { Digest = "x" }
        })
            Reject(One(Rebind(x, i with { Source = s with { Receipt = bad } })), "QUARANTINED");
        foreach (var bad in new[]
        {
            i with { Mapping = i.Mapping with { Owner = "OTHER" } }, i with { Mapping = null! },
            i with { MeasuredAt = default }, i with { MeasurementCut = Guid.Empty },
            i with { Source = s with { PhysicalKey = " " } }, i with { Source = s with { LineKey = null! } },
            i with { Source = s with { Producer = "" } }, i with { Source = s with { RootId = Guid.Empty } },
            i with { Profile = i.Profile with { Approval = null! } }, i with { Purpose = null! }
        })
            Reject(One(Rebind(x, bad)), "QUARANTINED");
    }

    [Fact]
    public void DuplicateRootPhysicalSourceLineOrRollBlocksEveryCopyRegardlessOfOrder()
    {
        var x = Sample();
        var y = Sample(2);
        var source = y.Identity.Source;
        var first = x.Identity.Source;
        foreach (var other in new[]
        {
            Rebind(y, y.Identity with { Source = source with { RootId = first.RootId } }),
            Rebind(y, y.Identity with { Source = source with { PhysicalKey = first.PhysicalKey } }),
            Rebind(y, y.Identity with { Source = source with { Receipt = first.Receipt, LineKey = first.LineKey } }),
            Rebind(y, y.Identity with { Source = source with { MovementId = first.MovementId } }),
            Rebind(y, y.Identity with { RollId = x.RollId }), x with { Facts = null }
        })
        {
            var decisions = Evaluate(Need, other, x, Sample(3));
            Assert.Equal(3, decisions.Count);
            Assert.Equal(Id(403), decisions[0].RollId);
            Assert.All(decisions.Skip(1), r =>
            {
                Reject(r, "UNKNOWN", "DUPLICATE_COVERAGE");
                Assert.Null(r.Balance);
            });
            Assert.False(IsCurrent(One(x).Selection!, Need, x, other));
        }
    }

    [Fact]
    public void MapRejectsGapsOverlapDriftInexactRatioAndOverflow()
    {
        var x = Sample();
        var m = x.Map!;
        foreach (var bad in new[]
        {
            m with { Spans = default }, m with { Spans = [] }, m with { Spans = [new(-1, 999)] },
            m with { Spans = [new(0, 500), new(501, 1000)] }, m with { Spans = [new(0, 999)] },
            m with { Spans = [new(0, 600), new(500, 1000)] }, m with { Spans = [new(0, 1001)] },
            m with { Spans = [new(0, 500), new(500, 500), new(500, 1000)] },
            m with { Coverage = "PARTIAL" }, m with { Distribution = "OTHER" },
            m with { BaseUom = new("MM", "1") }, m with { LengthUom = "MM" },
            m with { Numerator = -1 }, m with { Denominator = 0 }, m with { Denominator = 3 },
            m with { Numerator = 2 }, m with { Numerator = decimal.MaxValue },
            m with { Numerator = 1.0000000000000000000000000001m }
        })
            Reject(One(x with { Map = bad }), "QUARANTINED");
        var thirds = Rebind(x, x.Identity with { Source = x.Identity.Source with { Quantity = 3000 } });
        thirds = thirds with { Map = thirds.Map! with { Spans = [new(0, 3000)], Denominator = 3 } };
        Reject(One(thirds), "UNKNOWN", "CURRENT_QUANTITY");
        var precise = thirds with { Facts = thirds.Facts! with { Physical = new(900, [new(0, 900)]),
            Free = new(750, [new(0, 750)]) } };
        Assert.Equal(250m, One(precise).Balance!.AvailableM);
    }

    [Fact]
    public void ProfileRejectsIllegalShapePrecisionMaterialAndStockUnits()
    {
        var x = Sample();
        var i = x.Identity;
        var p = i.Profile;
        foreach (var bad in new[]
        {
            i with { Profile = p with { Kind = "OTHER" } }, i with { Profile = p with { UniformWidth = false } },
            i with { Profile = p with { LengthScale = 9 } }, i with { Profile = p with { WidthScale = -1 } },
            i with { Width = new(905.0001m, "MM") }, i with { Width = new(905, "M") },
            i with { Width = new(0, "MM") }, i with { Threshold = new(0.000000001m, "M") },
            i with { OriginalLength = new(1000, "KG") }, i with { Material = Paper with { Paper = null } },
            i with { Material = Paper with { Direction = "Y" } }, i with { Profile = p with { BaseUom = new("M", "2") } },
            i with { Source = i.Source with { Quantity = 10000000000000m } }
        })
            Reject(One(Rebind(x, bad)), "QUARANTINED");
        foreach (var unit in new[] { "KG", "SHT", "M2", "", "m" })
        {
            var req = Need with { Dimensions = Need.Dimensions with { BaseUom = new(unit, "1") } };
            Reject(One(Sample(request: req), req), "QUARANTINED");
        }
    }

    [Fact]
    public void CurrentSharesCannotExceedOverlapOrInventFreeStock()
    {
        var x = Sample(remaining: 700);
        var f = x.Facts!;
        foreach (var bad in new[]
        {
            f with { Physical = new(700, [new(0, 600), new(500, 600)]) },
            f with { Physical = new(700, [new(301, 1001)]) },
            f with { Physical = new(700, [new(0, 699)]) },
            f with { Physical = new(700, [new(0, 0.000000001m), new(0.000000001m, 700)]) },
            f with { Free = new(600, [new(200, 800)]) }, f with { Free = new(700, default) },
            f with { Free = new(0, [new(0, 1)]) }, f with { Free = null },
            f with { Physical = null }, f with { Free = new(-1, []) }
        })
        {
            var unknown = One(x with { Facts = bad });
            Reject(unknown, "UNKNOWN");
            Assert.Null(unknown.Balance);
        }
        Reject(One(Sample(available: 0)), "EXCLUDED", "INSUFFICIENT_AVAILABLE");
        var split = f with { Physical = new(700, [new(0, 300), new(600, 1000)]),
            Free = new(260, [new(600, 860)]) };
        Assert.Equal("MATCH", One(x with { Facts = split }).Status);
    }

    [Fact]
    public void SameCutAndAllCurrentGatesAreRequiredUnknownIsNotDenial()
    {
        var x = Sample();
        var f = x.Facts!;
        Reject(One(x with { Facts = null }), "UNKNOWN");
        foreach (var unknown in new[]
        {
            f with { Request = Need with { CutId = Id(999) } }, f with { Request = Need with { Purpose = Ref(999) } },
            f with { Subject = Sample(2).Identity }, f with { Authorized = null }, f with { ApprovalCurrent = null },
            f with { SourceVerified = null }, f with { TechnicalAllowed = null }, f with { QualityAllowed = null },
            f with { OwnerAllowed = null }, f with { LocationAllowed = null }, f with { LocationId = Guid.Empty }
        })
            Reject(One(x with { Facts = unknown }), "UNKNOWN");
        foreach (var (denied, reason) in new[]
        {
            (f with { Authorized = false }, "UNAUTHORIZED"), (f with { ApprovalCurrent = false }, "REVOKED"),
            (f with { QualityAllowed = false }, "QUALITY"), (f with { OwnerAllowed = false }, "OWNER"),
            (f with { TechnicalAllowed = false }, "TECHNICAL"), (f with { LocationAllowed = false }, "LOCATION"),
            (f with { LocationId = Id(999) }, "LOCATION")
        })
            Reject(One(x with { Facts = denied }), "EXCLUDED", reason);
        Reject(One(x with { Facts = f with { SourceVerified = false } }), "QUARANTINED");
        foreach (var d in new[]
        {
            Need with { Purpose = null! }, Need with { DemandRef = null! }, Need with { Rule = null! },
            Need with { CutId = Guid.Empty }, Need with { Width = new(905, "KG") },
            Need with { Length = new(0, "M") }, Need with { Length = new(0.000000001m, "M") }
        })
            Reject(One(x with { Facts = f with { Request = d } }, d), "UNKNOWN");
        foreach (var d in new[]
        {
            Need with { Purpose = Ref(999) }, Need with { Profile = Ref(999) },
            Need with { Scope = Need.Scope with { TenantId = Id(999) } },
            Need with { Scope = Need.Scope with { EnvironmentId = Id(999) } },
            Need with { Dimensions = Need.Dimensions with { Owner = Ref(999) } },
            Need with { Dimensions = Need.Dimensions with { Technical = Ref(999) } },
            Need with { Material = Paper with { Specification = "K200" } }
        })
            Reject(One(x with { Facts = f with { Request = d } }, d), "EXCLUDED");
    }

    [Fact]
    public void SelectionRechecksExactInputsByValueNeverSubstitutesAnotherRoll()
    {
        var x = Sample();
        var pick = Assert.IsType<Selection>(One(x).Selection);
        var reloaded = Sample();
        var upper = Guid.Parse(x.Identity.Source.RootId.ToString("N").ToUpperInvariant());
        Assert.True(IsCurrent(pick, Need, Rebind(reloaded, reloaded.Identity with
            { Source = reloaded.Identity.Source with { RootId = upper } })));
        foreach (var next in new[]
        {
            Sample(2), Sample(remaining: 0), Sample(remaining: 999), Sample(available: 999),
            x with { Facts = x.Facts! with { Authorized = false } },
            x with { Facts = x.Facts! with { ApprovalCurrent = false } },
            x with { Map = x.Map! with { Spans = [new(0, 300), new(300, 1000)] } },
            Rebind(x, x.Identity with { Source = x.Identity.Source with { RootId = Id(901) } }),
            Rebind(x, x.Identity with { Mapping = x.Identity.Mapping with { Version = "2" } })
        })
            Assert.False(IsCurrent(pick, Need, next, Sample(3)));
        foreach (var d in new[] { Need with { CutId = Id(999) }, Need with { Rule = Ref(99) },
                     Need with { DemandRef = Ref(99) }, Need with { AllowSlit = false },
                     Need with { Length = new(200, "M") }, Need with { Purpose = Ref(99) } })
            Assert.False(IsCurrent(pick, d, Sample(request: d)));
    }
}
