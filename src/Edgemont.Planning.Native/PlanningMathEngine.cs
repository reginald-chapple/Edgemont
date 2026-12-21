using Edgemont.SharedKernel;

namespace Edgemont.Planning.Native;

/// <summary>Decision variable domain kind for CVaR MILP optimization.</summary>
public enum CvarVariableKind : byte
{
    /// <summary>Continuous real-valued variable.</summary>
    Continuous = 0,

    /// <summary>Whole-number integral variable (e.g., whole-dollar event envelopes).</summary>
    Integral = 1,

    /// <summary>Binary indicator variable in <c>{0, 1}</c>.</summary>
    Binary = 2,
}

/// <summary>Input specification for a mixed-integer Rockafellar-Uryasev CVaR optimization problem.</summary>
/// <param name="ExpectedUtilityCoeffs">Linear objective coefficients (length <c>n</c>, maximized).</param>
/// <param name="LowerBounds">Variable lower bounds (length <c>n</c>).</param>
/// <param name="UpperBounds">Variable upper bounds (length <c>n</c>).</param>
/// <param name="VariableKinds">Variable domain kinds (length <c>n</c>).</param>
/// <param name="NumScenarios">Number of discrete scenarios <c>S &gt;= 1</c>.</param>
/// <param name="ScenarioLossesRowMajor">Row-major <c>S x n</c> scenario loss coefficients.</param>
/// <param name="Alpha">CVaR confidence level strictly in <c>(0, 1)</c>.</param>
/// <param name="RiskAversion">Non-negative CVaR penalty weight.</param>
/// <param name="CvarCap">Optional hard upper bound on CVaR.</param>
/// <param name="NumInequalities">Number of linear inequalities <c>A x &lt;= b</c>.</param>
/// <param name="InequalityCoeffsRowMajor">Row-major <c>m x n</c> inequality matrix (empty if <c>m == 0</c>).</param>
/// <param name="InequalityRhs">Length <c>m</c> right-hand side vector (empty if <c>m == 0</c>).</param>
/// <param name="MaxBranchNodes">Maximum Branch-and-Bound nodes (0 uses native default 4096).</param>
public sealed record CvarMilpRequest(
    double[] ExpectedUtilityCoeffs,
    double[] LowerBounds,
    double[] UpperBounds,
    CvarVariableKind[] VariableKinds,
    int NumScenarios,
    double[] ScenarioLossesRowMajor,
    double Alpha,
    double RiskAversion,
    double? CvarCap,
    int NumInequalities,
    double[] InequalityCoeffsRowMajor,
    double[] InequalityRhs,
    uint MaxBranchNodes = 4096);

/// <summary>Independently audited result of a CVaR MILP solve.</summary>
/// <param name="X">Optimal decision vector (length <c>n</c>).</param>
/// <param name="ExpectedUtility">Expected linear utility <c>c^T x*</c>.</param>
/// <param name="VarAlpha">Empirical VaR at confidence <c>alpha</c>.</param>
/// <param name="CvarAlpha">Empirical CVaR at confidence <c>alpha</c>.</param>
/// <param name="RiskAdjustedObjective">Risk-adjusted objective value.</param>
/// <param name="NodesExplored">Number of Branch-and-Bound nodes evaluated.</param>
/// <param name="IsOptimal">Whether the Branch-and-Bound tree reached proven optimality.</param>
public sealed record CvarMilpSolution(
    double[] X,
    double ExpectedUtility,
    double VarAlpha,
    double CvarAlpha,
    double RiskAdjustedObjective,
    uint NodesExplored,
    bool IsOptimal);

/// <summary>Result of the EVPI fast-reject gate.</summary>
/// <param name="Evpi">Expected Value of Perfect Information (<c>&gt;= 0</c>).</param>
/// <param name="ExpectedValueWithPerfectInfo">Clairvoyant expected utility.</param>
/// <param name="ExpectedValueWithoutInfo">Best prior expected utility.</param>
/// <param name="BestPriorAlternative">Zero-based index of best prior alternative.</param>
/// <param name="ProceedToEvsi">Whether <c>proposedInfoCost &lt; Evpi</c>.</param>
public sealed record EvpiGateResult(
    double Evpi,
    double ExpectedValueWithPerfectInfo,
    double ExpectedValueWithoutInfo,
    uint BestPriorAlternative,
    bool ProceedToEvsi);

/// <summary>Candidate posture metrics submitted for comparative ranking.</summary>
/// <param name="CandidateId">Stable identifier for the candidate posture.</param>
/// <param name="ExpectedGain">Expected dollar gain.</param>
/// <param name="StressDownside">Tail stress downside loss.</param>
/// <param name="DiversificationScore">Portfolio diversification score.</param>
/// <param name="Feasible">Whether all hard constraints passed.</param>
public sealed record PostureCandidateInput(
    ulong CandidateId,
    double ExpectedGain,
    double StressDownside,
    double DiversificationScore,
    bool Feasible);

/// <summary>Ranked posture output from comparative ranking.</summary>
/// <param name="CandidateId">Candidate posture identifier.</param>
/// <param name="CompositeScore">Weighted normalized composite score.</param>
/// <param name="Rank">1-based rank among feasible postures (0 if infeasible).</param>
/// <param name="Feasible">Whether the candidate was feasible.</param>
public sealed record RankedPostureOutput(
    ulong CandidateId,
    double CompositeScore,
    uint Rank,
    bool Feasible);

/// <summary>
/// Stateless, thread-safe managed contract for the native C++23 Universal Mathematical Planning Engine (<c>libgravity_planner</c>).
/// </summary>
public interface IPlanningMathEngine
{
    /// <summary>Returns the compiled native ABI version number for startup diagnostics.</summary>
    uint GetAbiVersion();

    /// <summary>Solves a Rockafellar-Uryasev CVaR MILP with independent post-solve hard-feasibility auditing.</summary>
    /// <param name="request">Validated optimization problem specification.</param>
    /// <returns>Audited solution or a domain error.</returns>
    Result<CvarMilpSolution> SolveCvarMilp(CvarMilpRequest request);

    /// <summary>Evaluates empirical EVPI across <paramref name="numAlternatives"/> x <paramref name="numScenarios"/> utility draws.</summary>
    /// <param name="utilitiesRowMajor">Row-major utility matrix.</param>
    /// <param name="numAlternatives">Number of alternatives (<c>&gt;= 1</c>).</param>
    /// <param name="numScenarios">Number of scenarios (<c>&gt;= 1</c>).</param>
    /// <param name="proposedInfoCost">Non-negative cost of proposed information gathering.</param>
    /// <returns>EVPI gate diagnostics or a domain error.</returns>
    Result<EvpiGateResult> EvaluateEvpiGate(
        ReadOnlySpan<double> utilitiesRowMajor,
        int numAlternatives,
        int numScenarios,
        double proposedInfoCost);

    /// <summary>Generates a deterministic row-major <paramref name="numSamples"/> x <paramref name="numDims"/> matrix of Sobol standard-normal draws.</summary>
    /// <param name="numSamples">Number of sample rows (<c>&gt;= 1</c>).</param>
    /// <param name="numDims">Number of dimensions (<c>&gt;= 1</c>).</param>
    /// <param name="seed">Deterministic 64-bit seed.</param>
    /// <returns>Row-major standard-normal matrix or a domain error.</returns>
    Result<double[]> GenerateSobolNormals(int numSamples, int numDims, ulong seed);

    /// <summary>Comparatively ranks candidate postures while segregating infeasible candidates below feasible ones.</summary>
    /// <param name="candidates">Candidate postures.</param>
    /// <param name="weightGain">Non-negative weight on expected gain.</param>
    /// <param name="weightDownside">Non-negative weight penalizing stress downside.</param>
    /// <param name="weightDiversification">Non-negative weight on diversification.</param>
    /// <returns>Tuple of ranked postures and 0-based recommended index, or a domain error.</returns>
    Result<(RankedPostureOutput[] Ranked, int RecommendedIndex)> RankPostures(
        ReadOnlySpan<PostureCandidateInput> candidates,
        double weightGain,
        double weightDownside,
        double weightDiversification);
}

/// <summary>
/// Thread-safe, stateless <see cref="IPlanningMathEngine"/> backed by <c>libgravity_planner</c> via <c>[LibraryImport]</c>.
/// </summary>
public sealed unsafe class NativePlanningMathEngine : IPlanningMathEngine
{
    /// <inheritdoc />
    public uint GetAbiVersion() => PlannerNativeMethods.AbiVersion();

    /// <inheritdoc />
    public Result<CvarMilpSolution> SolveCvarMilp(CvarMilpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        int n = request.ExpectedUtilityCoeffs.Length;
        if (n <= 0 || request.NumScenarios <= 0 ||
            request.LowerBounds.Length != n ||
            request.UpperBounds.Length != n ||
            request.VariableKinds.Length != n ||
            request.ScenarioLossesRowMajor.Length != request.NumScenarios * n ||
            request.NumInequalities < 0 ||
            request.InequalityCoeffsRowMajor.Length != request.NumInequalities * n ||
            request.InequalityRhs.Length != request.NumInequalities)
        {
            return Result<CvarMilpSolution>.Failure(
                DomainError.Validation("planner.dimension_mismatch", "Planning inputs have mismatched dimensions."));
        }

        byte[] kindBytes = new byte[n];
        for (int i = 0; i < n; i++)
        {
            kindBytes[i] = (byte)request.VariableKinds[i];
        }

        double[] outX = new double[n];
        PlannerNativeMethods.GravityCvarMilpResult nativeResult = default;

        fixed (double* cPtr = request.ExpectedUtilityCoeffs)
        fixed (double* lbPtr = request.LowerBounds)
        fixed (double* ubPtr = request.UpperBounds)
        fixed (byte* kindPtr = kindBytes)
        fixed (double* lossPtr = request.ScenarioLossesRowMajor)
        fixed (double* ineqPtr = request.InequalityCoeffsRowMajor)
        fixed (double* rhsPtr = request.InequalityRhs)
        fixed (double* outXPtr = outX)
        {
            int status = PlannerNativeMethods.SolveCvarMilp(
                (nuint)n,
                cPtr,
                lbPtr,
                ubPtr,
                kindPtr,
                (nuint)request.NumScenarios,
                lossPtr,
                null,
                null,
                request.Alpha,
                request.RiskAversion,
                request.CvarCap.HasValue ? 1 : 0,
                request.CvarCap ?? 0.0,
                (nuint)request.NumInequalities,
                request.NumInequalities > 0 ? ineqPtr : null,
                request.NumInequalities > 0 ? rhsPtr : null,
                request.MaxBranchNodes,
                outXPtr,
                &nativeResult);

            if (status != 0)
            {
                return Result<CvarMilpSolution>.Failure(MapStatus(status));
            }
        }

        return Result<CvarMilpSolution>.Success(new CvarMilpSolution(
            outX,
            nativeResult.ExpectedUtility,
            nativeResult.VarAlpha,
            nativeResult.CvarAlpha,
            nativeResult.RiskAdjustedObjective,
            nativeResult.NodesExplored,
            nativeResult.IsOptimal != 0));
    }

    /// <inheritdoc />
    public Result<EvpiGateResult> EvaluateEvpiGate(
        ReadOnlySpan<double> utilitiesRowMajor,
        int numAlternatives,
        int numScenarios,
        double proposedInfoCost)
    {
        if (numAlternatives <= 0 || numScenarios <= 0 || utilitiesRowMajor.Length != numAlternatives * numScenarios)
        {
            return Result<EvpiGateResult>.Failure(
                DomainError.Validation("planner.evpi_dimensions", "Invalid utility matrix dimensions."));
        }

        PlannerNativeMethods.GravityEvpiReport report = default;
        fixed (double* uPtr = utilitiesRowMajor)
        {
            int status = PlannerNativeMethods.EvalEvpiGate(
                uPtr,
                (nuint)numAlternatives,
                (nuint)numScenarios,
                proposedInfoCost,
                &report);

            if (status != 0)
            {
                return Result<EvpiGateResult>.Failure(MapStatus(status));
            }
        }

        return Result<EvpiGateResult>.Success(new EvpiGateResult(
            report.Evpi,
            report.ExpectedValueWithPerfectInfo,
            report.ExpectedValueWithoutInfo,
            report.BestPriorAlternative,
            report.ProceedToEvsi != 0));
    }

    /// <inheritdoc />
    public Result<double[]> GenerateSobolNormals(int numSamples, int numDims, ulong seed)
    {
        if (numSamples <= 0 || numDims <= 0)
        {
            return Result<double[]>.Failure(
                DomainError.Validation("planner.sobol_dimensions", "Sample count and dimension must be positive."));
        }

        double[] output = new double[checked(numSamples * numDims)];
        fixed (double* outPtr = output)
        {
            int status = PlannerNativeMethods.GenerateSobolNormals(
                (nuint)numSamples,
                (nuint)numDims,
                seed,
                outPtr);

            if (status != 0)
            {
                return Result<double[]>.Failure(MapStatus(status));
            }
        }

        return Result<double[]>.Success(output);
    }

    /// <inheritdoc />
    public Result<(RankedPostureOutput[] Ranked, int RecommendedIndex)> RankPostures(
        ReadOnlySpan<PostureCandidateInput> candidates,
        double weightGain,
        double weightDownside,
        double weightDiversification)
    {
        int k = candidates.Length;
        if (k <= 0 || k > 16)
        {
            return Result<(RankedPostureOutput[], int)>.Failure(
                DomainError.Validation("planner.posture_count", "Candidate posture count must be between 1 and 16."));
        }

        Span<PlannerNativeMethods.GravityPostureCandidate> nativeIn = stackalloc PlannerNativeMethods.GravityPostureCandidate[k];
        Span<PlannerNativeMethods.GravityRankedPosture> nativeOut = stackalloc PlannerNativeMethods.GravityRankedPosture[k];

        for (int i = 0; i < k; i++)
        {
            nativeIn[i] = new PlannerNativeMethods.GravityPostureCandidate
            {
                CandidateId = candidates[i].CandidateId,
                ExpectedGain = candidates[i].ExpectedGain,
                StressDownside = candidates[i].StressDownside,
                DiversificationScore = candidates[i].DiversificationScore,
                Feasible = candidates[i].Feasible ? 1 : 0,
            };
        }

        uint recIdx = 0;
        fixed (PlannerNativeMethods.GravityPostureCandidate* inPtr = nativeIn)
        fixed (PlannerNativeMethods.GravityRankedPosture* outPtr = nativeOut)
        {
            int status = PlannerNativeMethods.RankPostures(
                inPtr,
                (nuint)k,
                weightGain,
                weightDownside,
                weightDiversification,
                outPtr,
                &recIdx);

            if (status != 0)
            {
                return Result<(RankedPostureOutput[], int)>.Failure(MapStatus(status));
            }
        }

        RankedPostureOutput[] ranked = new RankedPostureOutput[k];
        for (int i = 0; i < k; i++)
        {
            ranked[i] = new RankedPostureOutput(
                nativeOut[i].CandidateId,
                nativeOut[i].CompositeScore,
                nativeOut[i].Rank,
                nativeOut[i].Feasible != 0);
        }

        return Result<(RankedPostureOutput[], int)>.Success((ranked, (int)recIdx));
    }

    private static DomainError MapStatus(int nativeStatus) => nativeStatus switch
    {
        5 or 7 => DomainError.Conflict("planner.infeasible", "No plan could satisfy your current budget and safety limits."),
        3 => DomainError.Validation("planner.invalid_input", "One or more planning numbers were invalid."),
        _ => DomainError.Validation("planner.failed", "Unable to build a plan with the current settings."),
    };
}
