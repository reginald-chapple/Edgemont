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

    [StructLayout(LayoutKind.Sequential)]
    internal struct WheelBtdResult
    {
        public double WorthHome;
        public double WorthAway;
        public double TieTerm;
        public double PartitionSum;
        public double ProbHomeWin;
        public double ProbDraw;
        public double ProbAwayWin;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WheelDavidson4Result
    {
        public double ProbRegWin;
        public double ProbOtWin;
        public double ProbOtLoss;
        public double ProbRegLoss;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WheelThreeWayResult
    {
        public double ProbHomeWin;
        public double ProbDraw;
        public double ProbAwayWin;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WheelDirichletPollSummary
    {
        public double DeffKish;
        public double TotalVarianceDivisor;
        public double EffectiveSampleSize;
        public double PosteriorAlphaSum;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WheelMultiRaceSimResult
    {
        public double MajorityWinProb;
        public double ExpectedElectoralVotes;
        public double StddevElectoralVotes;
        public double McStandardError;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WheelMjdCumulants
    {
        public double Variance;
        public double ThirdCumulant;
        public double FourthCumulant;
        public double ExpectedRelJumpKappa;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WheelDoubleBarrierResult
    {
        public double ProbUpperFirst;
        public double ProbLowerFirst;
        public double ProbNeither;
    }

    /* -------------------------------------------------------------------------- */
    /* ABI & Market Microstructure / Odds (abi.h, odds.h)                         */
    /* -------------------------------------------------------------------------- */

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

    /* -------------------------------------------------------------------------- */
    /* Simplex Coherence & Proper Scoring Rules (coherence.h)                     */
    /* -------------------------------------------------------------------------- */

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_luce_normalize")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int LuceNormalize(
        double* worths,
        nuint count,
        double* outProbs);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_softmax")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int Softmax(
        double* logits,
        nuint count,
        double inverseTemperature,
        double* outProbs,
        double* outLse);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_brier_binary")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int BrierBinary(
        double* probs,
        double* outcomes,
        nuint numEvents,
        double* outBrier);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_brier_multi")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int BrierMulti(
        double* probsFlat,
        double* outcomesFlat,
        nuint numEvents,
        nuint numClasses,
        double* outBrier);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_log_loss")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int LogLoss(
        double* probsFlat,
        double* outcomesFlat,
        nuint numEvents,
        nuint numClasses,
        double minProbClamp,
        double* outLogLoss);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_crps_gaussian")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int CrpsGaussian(
        double mean,
        double stddev,
        double observation,
        double* outCrps);

    /* -------------------------------------------------------------------------- */
    /* Sports Ratings & Matchups (sports_ratings.h)                               */
    /* -------------------------------------------------------------------------- */

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_pythagorean_expectation")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int PythagoreanExpectation(
        double pointsFor,
        double pointsAgainst,
        double exponent,
        double weibullShift,
        double* outWinProb);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_log5")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int Log5(
        double probA,
        double probB,
        double homeWinRate,
        double* outProbAWins);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_elo_win_probability")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int EloWinProbability(
        double ratingA,
        double ratingB,
        double scale,
        double* outProbA);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_glicko1_win_probability")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int Glicko1WinProbability(
        double ratingA,
        double rdA,
        double ratingB,
        double rdB,
        double* outProbA);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_glicko2_win_probability")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int Glicko2WinProbability(
        double ratingA,
        double rdA,
        double volatilityA,
        double ratingB,
        double rdB,
        double volatilityB,
        double* outProbA);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_plackett_luce_win_probs")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int PlackettLuceWinProbs(
        double* logAbilities,
        nuint count,
        double* outProbs);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_bradley_terry_davidson")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int BradleyTerryDavidson(
        double logStrengthHome,
        double logStrengthAway,
        double homeAdvantage,
        double tieParameter,
        WheelBtdResult* outResult);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_davidson_four_way")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int DavidsonFourWay(
        double logStrengthHome,
        double logStrengthAway,
        double homeAdvantage,
        double tieParameter,
        WheelDavidson4Result* outResult);

    /* -------------------------------------------------------------------------- */
    /* Sports Discrete Scores (sports_scores.h)                                   */
    /* -------------------------------------------------------------------------- */

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_dixon_coles_match_probs")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int DixonColesMatchProbs(
        double lambdaHome,
        double muAway,
        double rho,
        WheelThreeWayResult* outResult);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_skellam_match_probs")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int SkellamMatchProbs(
        double lambda1,
        double lambda2,
        WheelThreeWayResult* outResult);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_negbin_match_probs")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int NegbinMatchProbs(
        double meanHome,
        double rHome,
        double meanAway,
        double rAway,
        WheelThreeWayResult* outResult);

    /* -------------------------------------------------------------------------- */
    /* Elections & Polling (elections.h)                                          */
    /* -------------------------------------------------------------------------- */

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_mnl_aggregate_shares")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int MnlAggregateShares(
        double* utilitiesFlat,
        double* voterWeights,
        nuint numVoters,
        nuint numCandidates,
        double* outShares);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_dirichlet_poll_posterior")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int DirichletPollPosterior(
        double* priorAlphas,
        double* pollShares,
        nuint numCandidates,
        double rawSampleSize,
        double weightCv,
        double clusterAndNsMultiplier,
        WheelDirichletPollSummary* outSummary,
        double* outPosteriorAlphas,
        double* outExpectedShares,
        double* outMarginalSds);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_dirichlet_plurality_win_probs")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int DirichletPluralityWinProbs(
        double* alphas,
        nuint numCandidates,
        ulong mcSamples,
        ulong seed,
        double* outWinProbs);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_simulate_correlated_election")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int SimulateCorrelatedElection(
        double* stateLogitMeans,
        double* scaleMatrixFlat,
        double* electoralWeights,
        nuint numStates,
        double majorityThreshold,
        double studentTDf,
        ulong numSimulations,
        ulong seed,
        WheelMultiRaceSimResult* outResult,
        double* outStateWinProbs);

    /* -------------------------------------------------------------------------- */
    /* Macroeconomics & Policy Decisions (macro.h)                                */
    /* -------------------------------------------------------------------------- */

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_ordered_probit")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int OrderedProbit(
        double latentIndex,
        double errorScale,
        double* cutpoints,
        nuint numCutpoints,
        double* outProbs);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_ordered_logit")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int OrderedLogit(
        double latentIndex,
        double errorScale,
        double* cutpoints,
        nuint numCutpoints,
        double* outProbs);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_hamilton_jorda_mpp")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int HamiltonJordaMpp(
        double moveHazard,
        double latentIndex,
        double errorScale,
        double* activeCutpoints,
        nuint numActiveCutpoints,
        nuint holdIndex,
        double* outProbs);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_gaussian_brackets")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int GaussianBrackets(
        double mean,
        double stddev,
        double* boundaries,
        nuint numBoundaries,
        double boundaryShift,
        double* outProbs);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_skew_normal_moment_match")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int SkewNormalMomentMatch(
        double targetMean,
        double targetStddev,
        double slantAlpha,
        double* outLocationXi,
        double* outScaleOmega);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_skew_normal_brackets")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int SkewNormalBrackets(
        double locationXi,
        double scaleOmega,
        double slantAlpha,
        double* boundaries,
        nuint numBoundaries,
        double boundaryShift,
        double* outProbs);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_student_t_brackets")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int StudentTBrackets(
        double locationMu,
        double scaleS,
        double dfNu,
        double* boundaries,
        nuint numBoundaries,
        double boundaryShift,
        double* outProbs);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_skewed_t_brackets")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int SkewedTBrackets(
        double locationXi,
        double scaleOmega,
        double slantAlpha,
        double dfNu,
        double* boundaries,
        nuint numBoundaries,
        double boundaryShift,
        double* outProbs);

    /* -------------------------------------------------------------------------- */
    /* Assets & First-Passage Barriers (assets.h)                                 */
    /* -------------------------------------------------------------------------- */

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_gbm_terminal_brackets")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int GbmTerminalBrackets(
        double spot,
        double physicalDrift,
        double volatility,
        double horizon,
        double* boundaries,
        nuint numBoundaries,
        double* outProbs);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_merton_jump_diffusion_brackets")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int MertonJumpDiffusionBrackets(
        double spot,
        double physicalDrift,
        double volatility,
        double horizon,
        double jumpIntensity,
        double jumpMeanLog,
        double jumpVolLog,
        double* boundaries,
        nuint numBoundaries,
        double* outProbs,
        WheelMjdCumulants* outCumulants);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_single_barrier_touch_prob")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int SingleBarrierTouchProb(
        double spot,
        double barrier,
        double physicalDrift,
        double volatility,
        double horizon,
        uint monitoringSteps,
        double* outTouchProb);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_double_barrier_first_exit")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int DoubleBarrierFirstExit(
        double spot,
        double lowerBarrier,
        double upperBarrier,
        double physicalDrift,
        double volatility,
        double horizon,
        uint monitoringSteps,
        WheelDoubleBarrierResult* outResult);

    /* -------------------------------------------------------------------------- */
    /* Weather, Counts & Competing-Risks Deadlines (weather_counts.h)             */
    /* -------------------------------------------------------------------------- */

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_emos_temperature_brackets")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int EmosTemperatureBrackets(
        double* ensembleForecasts,
        double* memberWeights,
        nuint numMembers,
        double biasA,
        double spreadC,
        double spreadD,
        int* upperBoundsInclusive,
        nuint numUpperBounds,
        double* outProbs,
        double* outEmosMean,
        double* outEmosStddev);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_gev_brackets")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int GevBrackets(
        double locationMu,
        double scaleSigma,
        double shapeXi,
        double* boundaries,
        nuint numBoundaries,
        double* outProbs);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_poisson_count_brackets")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int PoissonCountBrackets(
        double integratedRate,
        uint* upperBoundsInclusive,
        nuint numUpperBounds,
        double* outProbs);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_negbin_count_brackets")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int NegbinCountBrackets(
        double mean,
        double dispersionR,
        uint* upperBoundsInclusive,
        nuint numUpperBounds,
        double* outProbs);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_cmp_count_brackets")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int CmpCountBrackets(
        double theta,
        double dispersionEta,
        uint* upperBoundsInclusive,
        nuint numUpperBounds,
        double* outProbs,
        double* outLogZ);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_weibull_conditional_completion")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int WeibullConditionalCompletion(
        double scaleLambda,
        double shapeK,
        double elapsedT0,
        double deadlineT,
        double* outProbOccur);

    [LibraryImport(LibraryName, EntryPoint = "wheel_math_competing_risks_cif")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int CompetingRisksCif(
        double* scalesLambda,
        double* shapesK,
        nuint numMilestones,
        double deadlineT,
        double* outProbs);
}
