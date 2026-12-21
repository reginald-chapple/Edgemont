using Edgemont.Planning.Native;
using Edgemont.SharedKernel;
using Xunit;

namespace Edgemont.Planning.Native.Tests;

public sealed class NativeInteropTests
{
    private readonly NativePlanningMathEngine _planner = new();
    private readonly NativeWheelMathEngine _wheel = new();

    [Fact]
    public void BothNativeSharedLibrariesLoadAndReportAbiVersions()
    {
        Assert.Equal(1U, _planner.GetAbiVersion());
        (uint major, uint minor, uint patch, uint boostVer) = _wheel.GetAbiVersion();
        Assert.Equal(0U, major);
        Assert.Equal(1U, minor);
        Assert.Equal(0U, patch);
        Assert.True(boostVer > 100000U);
    }

    [Fact]
    public void CvarMilpSolvesEventSelectionAndRespectsBudgetAndCvarCap()
    {
        // 3 events: [d0, d1, d2 (Integer dollars), y0, y1, y2 (Binary)]
        CvarMilpRequest req = new(
            ExpectedUtilityCoeffs: [0.18, 0.14, 0.10, 0.05, 0.05, 0.05],
            LowerBounds: [0, 0, 0, 0, 0, 0],
            UpperBounds: [10, 10, 10, 1, 1, 1],
            VariableKinds:
            [
                CvarVariableKind.Integral,
                CvarVariableKind.Integral,
                CvarVariableKind.Integral,
                CvarVariableKind.Binary,
                CvarVariableKind.Binary,
                CvarVariableKind.Binary,
            ],
            NumScenarios: 4,
            ScenarioLossesRowMajor:
            [
                 0.80,  0.30,  0.10, 0, 0, 0,
                 0.20,  0.10,  0.05, 0, 0, 0,
                -0.25, -0.20, -0.10, 0, 0, 0,
                -0.45, -0.30, -0.15, 0, 0, 0,
            ],
            Alpha: 0.75,
            RiskAversion: 0.25,
            CvarCap: 9.0,
            NumInequalities: 8,
            InequalityCoeffsRowMajor:
            [
                1, 1, 1, 0, 0, 0,     // budget <= 20
                0, 0, 0, 1, 1, 1,     // max picks <= 2
                1, 0, 0, -10, 0, 0,   // d0 <= 10 y0
                0, 1, 0, 0, -10, 0,   // d1 <= 10 y1
                0, 0, 1, 0, 0, -10,   // d2 <= 10 y2
                -1, 0, 0, 4, 0, 0,    // d0 >= 4 y0
                0, -1, 0, 0, 4, 0,    // d1 >= 4 y1
                0, 0, -1, 0, 0, 4,    // d2 >= 4 y2
            ],
            InequalityRhs: [20, 2, 0, 0, 0, 0, 0, 0]);

        Result<CvarMilpSolution> solved = _planner.SolveCvarMilp(req);
        Assert.True(solved.IsSuccess);
        Assert.True(solved.Value.IsOptimal);
        Assert.True(solved.Value.X[0] + solved.Value.X[1] + solved.Value.X[2] <= 20.0 + 1e-6);
        Assert.True(solved.Value.X[3] + solved.Value.X[4] + solved.Value.X[5] <= 2.0 + 1e-6);
        Assert.True(solved.Value.CvarAlpha <= 9.0 + 1e-6);
    }

    [Fact]
    public void WheelMathOddsAndKellyRunConcurrentlyWithoutLocking()
    {
        Parallel.For(0, 32, _ =>
        {
            Result<ImpliedProbabilitiesResult> implied = _wheel.ExtractImpliedProbabilities(
                [0.50, 0.34, 0.20],
                [0.52, 0.36, 0.22],
                [0.0, 0.0, 0.0],
                FeeScheduleKind.None,
                QuoteBasisKind.Mid,
                OverroundRemovalMethod.Shin);
            Assert.True(implied.IsSuccess);
            Assert.InRange(implied.Value.ImpliedProbabilities.Sum(), 0.999999, 1.000001);

            Result<MultiOutcomeKellyResult> kelly = _wheel.OptimizeMultiOutcomeKelly(
                [0.43, 0.33, 0.23],
                [0.45, 0.35, 0.25],
                [0.0, 0.0, 0.0],
                [0.60, 0.25, 0.15],
                [0.0025, 0.0025, 0.0025],
                FeeScheduleKind.None,
                uncertaintyAversion: 0.5,
                kellyFraction: 0.5,
                maxTotalFraction: 0.25);
            Assert.True(kelly.IsSuccess);
            Assert.True(kelly.Value.KellyFractions[0] > 0.0);
            Assert.True(kelly.Value.TotalAllocatedFraction <= 0.25 + 1e-9);
        });
    }

    [Fact]
    public void WheelMathAllDomainArchetypeBindingsExecuteCleanlyAndProduceCoherentSimplexes()
    {
        // Sports ratings & scores
        Result<double> elo = _wheel.ComputeEloWinProbability(1620, 1520, homeAdvantage: 40);
        Assert.True(elo.IsSuccess);
        Assert.InRange(elo.Value, 0.65, 0.75);

        Result<double> pyth = _wheel.ComputePythagoreanExpectation(450, 380, 2.37);
        Assert.True(pyth.IsSuccess);
        Assert.InRange(pyth.Value, 0.55, 0.65);

        Result<double> log5 = _wheel.ComputeLog5WinProbability(0.62, 0.48, 0.54);
        Assert.True(log5.IsSuccess);
        Assert.InRange(log5.Value, 0.60, 0.75);

        Result<double> glicko = _wheel.ComputeGlicko1WinProbability(1600, 60, 1500, 80);
        Assert.True(glicko.IsSuccess);
        Assert.InRange(glicko.Value, 0.55, 0.70);

        Result<double[]> pl = _wheel.ComputePlackettLuceWinProbabilities([0.8, 0.4, 0.1, -0.3]);
        Assert.True(pl.IsSuccess);
        Assert.InRange(pl.Value.Sum(), 0.999999, 1.000001);

        Result<ThreeWayOutcomeResult> btd = _wheel.ComputeBradleyTerryDavidson(0.5, 0.2, 0.15, 0.4);
        Assert.True(btd.IsSuccess);
        Assert.InRange(btd.Value.ProbHomeWin + btd.Value.ProbDraw + btd.Value.ProbAwayWin, 0.999999, 1.000001);

        Result<ThreeWayOutcomeResult> dc = _wheel.ComputeDixonColesMatchProbabilities(1.6, 1.1, -0.05);
        Assert.True(dc.IsSuccess);
        Assert.InRange(dc.Value.ProbHomeWin + dc.Value.ProbDraw + dc.Value.ProbAwayWin, 0.999999, 1.000001);

        Result<ThreeWayOutcomeResult> skellam = _wheel.ComputeSkellamMatchProbabilities(1.5, 1.2);
        Assert.True(skellam.IsSuccess);
        Assert.InRange(skellam.Value.ProbHomeWin + skellam.Value.ProbDraw + skellam.Value.ProbAwayWin, 0.999999, 1.000001);

        // Elections & polling
        Result<DirichletPollPosteriorResult> pollPost = _wheel.ComputeDirichletPollPosterior([2.0, 2.0], [0.53, 0.47], 1200);
        Assert.True(pollPost.IsSuccess);
        Result<double[]> plurality = _wheel.ComputeDirichletPluralityWinProbabilities(pollPost.Value.PosteriorAlphas);
        Assert.True(plurality.IsSuccess);
        Assert.InRange(plurality.Value.Sum(), 0.999999, 1.000001);
        Assert.True(plurality.Value[0] > 0.5);

        Result<double[]> mnl = _wheel.ComputeMnlAggregateShares([0.6, 0.3, 0.1, 0.2, 0.5, 0.3], [0.55, 0.45], 2, 3);
        Assert.True(mnl.IsSuccess);
        Assert.InRange(mnl.Value.Sum(), 0.999999, 1.000001);

        Result<CorrelatedElectionResult> multiState = _wheel.SimulateCorrelatedElection(
            [0.15, -0.05, 0.20],
            [0.04, 0.02, 0.02, 0.02, 0.04, 0.02, 0.02, 0.02, 0.04],
            [19.0, 16.0, 15.0],
            majorityThreshold: 26.0,
            studentTDf: 5.0,
            numSimulations: 2000,
            seed: 42);
        Assert.True(multiState.IsSuccess);
        Assert.InRange(multiState.Value.MajorityWinProbability, 0.0, 1.0);

        // Macroecon
        Result<double[]> ordProbit = _wheel.ComputeOrderedProbit(0.2, 1.0, [-1.0, 0.0, 1.0]);
        Assert.True(ordProbit.IsSuccess);
        Assert.InRange(ordProbit.Value.Sum(), 0.999999, 1.000001);

        Result<double[]> hj = _wheel.ComputeHamiltonJordaMpp(0.65, 0.1, 1.0, [-0.5, 0.5], holdIndex: 1);
        Assert.True(hj.IsSuccess);
        Assert.InRange(hj.Value.Sum(), 0.999999, 1.000001);

        Result<double[]> gauss = _wheel.ComputeGaussianBrackets(2.8, 0.3, [2.5, 2.8, 3.1]);
        Assert.True(gauss.IsSuccess);
        Assert.InRange(gauss.Value.Sum(), 0.999999, 1.000001);

        Result<double[]> skew = _wheel.ComputeSkewNormalBrackets(2.8, 0.3, 1.5, [2.5, 2.8, 3.1]);
        Assert.True(skew.IsSuccess);
        Assert.InRange(skew.Value.Sum(), 0.999999, 1.000001);

        // Assets & barriers
        Result<double[]> gbm = _wheel.ComputeGbmTerminalBrackets(100.0, 0.08, 0.35, 0.25, [90.0, 100.0, 110.0]);
        Assert.True(gbm.IsSuccess);
        Assert.InRange(gbm.Value.Sum(), 0.999999, 1.000001);

        Result<double> touch = _wheel.ComputeSingleBarrierTouchProbability(100.0, 115.0, 0.08, 0.45, 0.25);
        Assert.True(touch.IsSuccess);
        Assert.InRange(touch.Value, 0.0, 1.0);

        Result<DoubleBarrierResult> dbl = _wheel.ComputeDoubleBarrierFirstExit(100.0, 85.0, 115.0, 0.05, 0.40, 0.25);
        Assert.True(dbl.IsSuccess);
        Assert.InRange(dbl.Value.ProbUpperFirst + dbl.Value.ProbLowerFirst + dbl.Value.ProbNeither, 0.999999, 1.000001);

        // Weather, counts, and deadlines
        Result<EmosTemperatureResult> emos = _wheel.ComputeEmosTemperatureBrackets([72.0, 74.0, 73.5, 75.0], 0.0, 2.0, 1.0, [71, 74, 77]);
        Assert.True(emos.IsSuccess);
        Assert.InRange(emos.Value.Probabilities.Sum(), 0.999999, 1.000001);

        Result<double[]> poisson = _wheel.ComputePoissonCountBrackets(4.2, [2U, 4U, 6U]);
        Assert.True(poisson.IsSuccess);
        Assert.InRange(poisson.Value.Sum(), 0.999999, 1.000001);

        Result<double[]> negbin = _wheel.ComputeNegbinCountBrackets(4.2, 3.0, [2U, 4U, 6U]);
        Assert.True(negbin.IsSuccess);
        Assert.InRange(negbin.Value.Sum(), 0.999999, 1.000001);

        Result<double> weibull = _wheel.ComputeWeibullConditionalCompletion(30.0, 1.4, 5.0, 25.0);
        Assert.True(weibull.IsSuccess);
        Assert.InRange(weibull.Value, 0.0, 1.0);

        Result<double[]> cif = _wheel.ComputeCompetingRisksCif([25.0, 35.0], [1.2, 1.1], 20.0);
        Assert.True(cif.IsSuccess);
        Assert.InRange(cif.Value.Sum(), 0.999999, 1.000001);

        // Coherence & binary Brier
        Result<double[]> luce = _wheel.NormalizeLuce([3.0, 2.0, 1.0]);
        Assert.True(luce.IsSuccess);
        Assert.InRange(luce.Value.Sum(), 0.999999, 1.000001);

        Result<double> brier = _wheel.ComputeBinaryBrierScore(0.75, outcomeOccurred: true);
        Assert.True(brier.IsSuccess);
        Assert.InRange(brier.Value, 0.062499, 0.062501);
    }
}
