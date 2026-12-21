using System.Runtime.InteropServices;

namespace Edgemont.Planning.Native;

/// <summary>
/// Blittable POD structs and source-generated <see cref="LibraryImportAttribute"/> declarations
/// matching <c>native/wheel_math/include/wheel_math/*.h</c>.
/// </summary>
internal static unsafe partial class WheelMathNativeMethods
{
    private const string LibraryName = "wheel_math";

    static WheelMathNativeMethods() => NativeLibraryBootstrap.EnsureRegistered();

    [StructLayout(LayoutKind.Sequential)]
    internal struct WheelAbiVersion
    {
        public uint Major;
        public uint Minor;
        public uint Patch;
        public uint BoostVersion;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WheelEffectiveQuote
    {
        public double EffectiveBid;
        public double EffectiveAsk;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WheelCoherenceReport
    {
        public double SumNetAsk;
        public double SumNetBid;
        public double LongPartitionArb;
        public double ShortPartitionArb;
        public double MaxNegRiskSyntheticSavings;
        public double MaxMonotonicityArb;
        public uint OptimalNegRiskNoLegs;
        public uint MonotonicityViolations;
        public uint BestLowStrikeIdx;
        public uint BestHighStrikeIdx;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WheelKellyConfig
    {
        public double UncertaintyAversion;
        public double KellyFraction;
        public double FMax;
        public double Tol;
        public uint MaxIter;
        public uint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WheelKellyReport
    {
        public double TotalAllocatedFraction;
        public double ExpectedRobustLogGrowth;
        public double ExpectedMeanLogGrowth;
        public uint Iterations;
        public uint Reserved;
    }

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_get_abi_version")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int GetAbiVersion(WheelAbiVersion* outVersion);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_effective_bid_ask")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int EffectiveBidAsk(
        double bid,
        double ask,
        double feeRate,
        int feeModel,
        WheelEffectiveQuote* outQuote);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_extract_implied_probabilities")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int ExtractImpliedProbabilities(
        double* bids,
        double* asks,
        double* feeRates,
        nuint n,
        int feeModel,
        int basis,
        int method,
        double eps,
        double* outImpliedP,
        double* outOverround,
        double* scratch,
        nuint scratchLen);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_check_coherence")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int CheckCoherence(
        double* bids,
        double* asks,
        double* feeRates,
        nuint n,
        int feeModel,
        int topology,
        WheelCoherenceReport* outReport);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_baker_mchale_shrinkage")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int BakerMcHaleShrinkage(
        double posteriorMean,
        double posteriorVar,
        double netAsk,
        double* outShrinkage);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_optimize_multi_outcome_kelly")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int OptimizeMultiOutcomeKelly(
        double* bids,
        double* asks,
        double* feeRates,
        double* posteriorP,
        double* posteriorVar,
        nuint n,
        int feeModel,
        WheelKellyConfig* config,
        double* outKelly,
        double* outEvPerDollar,
        double* outPenalizedEdge,
        WheelKellyReport* outReport,
        double* scratch,
        nuint scratchLen);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_brier_binary")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int BrierBinary(double forecastProbability, int outcome, double* outBrier);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_elo_win_probability")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int EloWinProbability(
        double ratingA,
        double ratingB,
        double homeAdvantage,
        double scale,
        double* outProbA);
}
