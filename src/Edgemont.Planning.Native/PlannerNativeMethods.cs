using System.Runtime.InteropServices;

namespace Edgemont.Planning.Native;

/// <summary>
/// Blittable POD structs and source-generated <see cref="LibraryImportAttribute"/> declarations
/// matching <c>native/engine/include/planner_ffi.h</c>.
/// </summary>
internal static unsafe partial class PlannerNativeMethods
{
    private const string LibraryName = "gravity_planner";

    static PlannerNativeMethods() => NativeLibraryBootstrap.EnsureRegistered();

    [StructLayout(LayoutKind.Sequential)]
    internal struct GravityRiskSummary
    {
        public double Alpha;
        public double Var;
        public double Cvar;
        public double MeanLoss;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GravityCvarMilpResult
    {
        public double ExpectedUtility;
        public double VarAlpha;
        public double CvarAlpha;
        public double RiskAdjustedObjective;
        public uint NodesExplored;
        public int IsOptimal;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GravityEvpiReport
    {
        public double Evpi;
        public double ExpectedValueWithPerfectInfo;
        public double ExpectedValueWithoutInfo;
        public uint BestPriorAlternative;
        public int ProceedToEvsi;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GravityPostureCandidate
    {
        public ulong CandidateId;
        public double ExpectedGain;
        public double StressDownside;
        public double DiversificationScore;
        public int Feasible;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GravityRankedPosture
    {
        public ulong CandidateId;
        public double CompositeScore;
        public uint Rank;
        public int Feasible;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GravityProjectionResult
    {
        public double TotalSpend;
        public double Multiplier;
        public int BudgetBound;
    }

    [LibraryImport(LibraryName, EntryPoint = "gravity_plan_abi_version")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial uint AbiVersion();

    [LibraryImport(LibraryName, EntryPoint = "gravity_plan_eval_var_cvar")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int EvalVarCvar(
        double* losses,
        double* probs,
        nuint n,
        double alpha,
        GravityRiskSummary* outSummary,
        byte* scratchBuf,
        nuint scratchBytes);

    [LibraryImport(LibraryName, EntryPoint = "gravity_plan_project_box_budget")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int ProjectBoxBudget(
        double* xRaw,
        double* lower,
        double* upper,
        double* cost,
        nuint n,
        double budget,
        byte mode,
        double* outX,
        GravityProjectionResult* outResult);

    [LibraryImport(LibraryName, EntryPoint = "gravity_plan_solve_cvar_milp")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int SolveCvarMilp(
        nuint numVars,
        double* expectedUtilityCoeffs,
        double* lowerBounds,
        double* upperBounds,
        byte* varKinds,
        nuint numScenarios,
        double* scenarioLossesRowMajor,
        double* scenarioOffsets,
        double* scenarioProbs,
        double alpha,
        double riskAversion,
        int hasCvarCap,
        double cvarCap,
        nuint numInequalities,
        double* ineqCoeffsRowMajor,
        double* ineqRhs,
        uint maxBbNodes,
        double* outX,
        GravityCvarMilpResult* outResult);

    [LibraryImport(LibraryName, EntryPoint = "gravity_plan_eval_evpi_gate")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int EvalEvpiGate(
        double* utilitiesRowMajor,
        nuint numAlternatives,
        nuint numScenarios,
        double proposedInfoCost,
        GravityEvpiReport* outReport);

    [LibraryImport(LibraryName, EntryPoint = "gravity_plan_generate_sobol_normals")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int GenerateSobolNormals(
        nuint numSamples,
        nuint numDims,
        ulong seed,
        double* outNormalsRowMajor);

    [LibraryImport(LibraryName, EntryPoint = "gravity_plan_rank_postures")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int RankPostures(
        GravityPostureCandidate* candidates,
        nuint numCandidates,
        double weightGain,
        double weightDownside,
        double weightDiversification,
        GravityRankedPosture* outRanked,
        uint* outRecommendedIndex);
}
