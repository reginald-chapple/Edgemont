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
}
