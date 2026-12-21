using System.Globalization;
using System.Text;
using Edgemont.Modules.Ledger.Contracts;
using Edgemont.Modules.Ledger.Domain;
using Edgemont.Modules.Ledger.Persistence;
using Edgemont.Persistence;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.Ledger.Application;

/// <summary>
/// Thread-safe application service implementing <see cref="ILedgerModule"/>.
/// Coordinates domain validation, zero-sum double-entry persistence through <see cref="ILedgerRepository"/>
/// (<see cref="InMemoryLedgerRepository"/> or <see cref="PostgresLedgerRepository"/>), and immutable
/// plain-English CSV statement archival into <see cref="IArtifactObjectStore"/>.
/// </summary>
public sealed class LedgerModuleService : ILedgerModule, IDisposable
{
    private readonly ILedgerRepository _repository;
    private readonly bool _ownsRepository;
    private readonly IArtifactObjectStore _artifactStore;
    private readonly IClock _clock;

    /// <summary>
    /// Initializes a new instance of <see cref="LedgerModuleService"/> with an explicit repository.
    /// </summary>
    /// <param name="repository">Ledger persistence repository (PostgreSQL or in-memory).</param>
    /// <param name="artifactStore">Private object store for statement archives.</param>
    /// <param name="clock">Deterministic UTC clock.</param>
    public LedgerModuleService(ILedgerRepository repository, IArtifactObjectStore artifactStore, IClock clock)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(artifactStore);
        ArgumentNullException.ThrowIfNull(clock);
        _repository = repository;
        _ownsRepository = false;
        _artifactStore = artifactStore;
        _clock = clock;
    }

    /// <summary>
    /// Initializes a new instance of <see cref="LedgerModuleService"/> backed by a dedicated
    /// <see cref="InMemoryLedgerRepository"/> for self-contained unit tests.
    /// </summary>
    /// <param name="artifactStore">Private object store for statement archives.</param>
    /// <param name="clock">Deterministic UTC clock.</param>
    public LedgerModuleService(IArtifactObjectStore artifactStore, IClock clock)
        : this(new InMemoryLedgerRepository(), artifactStore, clock)
    {
        _ownsRepository = true;
    }

    /// <inheritdoc />
    public Task<Result<StrategyBalancesDto>> ProvisionBookAsync(
        ProvisionBookRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (request.StartingBudget.Currency != request.Currency ||
            request.ProtectedReserve.Currency != request.Currency)
        {
            return Task.FromResult(Result<StrategyBalancesDto>.Failure(
                DomainError.Validation("ledger.currency_mismatch", "Starting budget and reserve must match the strategy currency.")));
        }

        if (request.StartingBudget.AmountMinor <= 0)
        {
            return Task.FromResult(Result<StrategyBalancesDto>.Failure(
                DomainError.Validation("ledger.invalid_budget", "Starting budget must be greater than zero.")));
        }

        if (request.ProtectedReserve.AmountMinor < 0 ||
            request.ProtectedReserve.AmountMinor >= request.StartingBudget.AmountMinor)
        {
            return Task.FromResult(Result<StrategyBalancesDto>.Failure(
                DomainError.Validation("ledger.invalid_reserve", "Protected reserve must be non-negative and less than your starting budget.")));
        }

        DateTimeOffset now = _clock.UtcNow;
        Result<LedgerBook> bookResult = LedgerBook.Create(request.StrategyId, request.Currency, now);
        if (bookResult.IsFailure)
        {
            return Task.FromResult(Result<StrategyBalancesDto>.Failure(bookResult.Error!));
        }

        IReadOnlyList<LedgerAccount> roots = LedgerAccount.CreateSystemRootAccounts(request.StrategyId, request.Currency);
        Dictionary<SystemAccountRole, AccountId> rootIds = roots.ToDictionary(a => a.SystemRole!.Value, a => a.Id);

        long availMinor = checked(request.StartingBudget.AmountMinor - request.ProtectedReserve.AmountMinor);
        List<LedgerSplit> splits =
        [
            new(Guid.CreateVersion7(), rootIds[SystemAccountRole.AvailableCash], null, new Money(availMinor, request.Currency), SplitStatus.Cleared, "Opening available cash"),
            new(Guid.CreateVersion7(), rootIds[SystemAccountRole.Deposits], null, new Money(-request.StartingBudget.AmountMinor, request.Currency), SplitStatus.Cleared, "Initial strategy deposit"),
        ];
        if (request.ProtectedReserve.AmountMinor > 0)
        {
            splits.Add(new LedgerSplit(
                Guid.CreateVersion7(),
                rootIds[SystemAccountRole.ProtectedReserve],
                null,
                request.ProtectedReserve,
                SplitStatus.Cleared,
                "Initial protected reserve"));
        }

        Result<LedgerTransaction> txResult = LedgerTransaction.Create(
            request.StrategyId,
            request.Currency,
            LedgerEntryKind.OpeningFunding,
            request.Description,
            now,
            splits);

        if (txResult.IsFailure)
        {
            return Task.FromResult(Result<StrategyBalancesDto>.Failure(txResult.Error!));
        }

        return _repository.ProvisionBookAsync(bookResult.Value, roots, txResult.Value, cancellationToken);
    }

    /// <inheritdoc />
    public Task<Result<StrategyBalancesDto>> GetStrategyBalancesAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default) =>
        _repository.GetStrategyBalancesAsync(strategyId, cancellationToken);

    /// <inheritdoc />
    public Task<Result<IReadOnlyList<AccountTreeNodeDto>>> GetAccountTreeAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default) =>
        _repository.GetAccountTreeAsync(strategyId, cancellationToken);

    /// <inheritdoc />
    public Task<Result<IReadOnlyList<LedgerRegisterRowDto>>> GetRegisterRowsAsync(
        StrategyId strategyId,
        int limit = 100,
        CancellationToken cancellationToken = default) =>
        _repository.GetRegisterRowsAsync(strategyId, limit, cancellationToken);

    /// <inheritdoc />
    public Task<Result<IReadOnlyList<PositionLotDto>>> GetPositionLotsAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default) =>
        _repository.GetPositionLotsAsync(strategyId, cancellationToken);

    /// <inheritdoc />
    public Task<Result<AccountTreeNodeDto>> CreateSubAccountAsync(
        CreateSubAccountRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return _repository.CreateSubAccountAsync(request, cancellationToken);
    }

    /// <inheritdoc />
    public Task<Result<TransactionId>> RecordCapitalTransferAsync(
        CapitalTransferRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return _repository.RecordCapitalTransferAsync(request, _clock.UtcNow, cancellationToken);
    }

    /// <inheritdoc />
    public Task<Result<PositionLotDto>> RecordTradeOpenAsync(
        RecordTradeOpenRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return _repository.RecordTradeOpenAsync(request, _clock.UtcNow, cancellationToken);
    }

    /// <inheritdoc />
    public Task<Result<PositionLotDto>> RecordTradeSaleAsync(
        RecordTradeSaleRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return _repository.RecordTradeSaleAsync(request, _clock.UtcNow, cancellationToken);
    }

    /// <inheritdoc />
    public Task<Result<PositionLotDto>> StageSettlementAsync(
        StageSettlementRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return _repository.StageSettlementAsync(request, _clock.UtcNow, cancellationToken);
    }

    /// <inheritdoc />
    public Task<Result<PositionLotDto>> ConfirmSettlementAsync(
        ConfirmSettlementRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return _repository.ConfirmSettlementAsync(request, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<Result<string>> ExportStatementArchiveAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default)
    {
        Result<IReadOnlyList<LedgerRegisterRowDto>> rowsResult =
            await _repository.GetRegisterRowsAsync(strategyId, 500, cancellationToken).ConfigureAwait(false);
        if (rowsResult.IsFailure)
        {
            return Result<string>.Failure(rowsResult.Error!);
        }

        StringBuilder csv = new();
        csv.AppendLine("Date,Description,Account,Money In,Money Out,Status");
        foreach (LedgerRegisterRowDto row in rowsResult.Value)
        {
            string desc = EscapeCsvCell(row.Description);
            string acct = EscapeCsvCell(row.AccountName);
            string moneyIn = row.MoneyIn?.FormatPlain() ?? string.Empty;
            string moneyOut = row.MoneyOut?.FormatPlain() ?? string.Empty;
            csv.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"{row.PostedAt:O},\"{desc}\",\"{acct}\",{moneyIn},{moneyOut},{row.Status}"));
        }

        string key = string.Create(
            CultureInfo.InvariantCulture,
            $"ledger-statements/{strategyId}/{_clock.UtcNow:yyyyMMddHHmmss}.csv");
        byte[] bytes = Encoding.UTF8.GetBytes(csv.ToString());

        Result put = await _artifactStore.PutBytesAsync(key, "text/csv", bytes, cancellationToken).ConfigureAwait(false);
        return put.IsSuccess
            ? Result<string>.Success(key)
            : Result<string>.Failure(put.Error!);
    }

    /// <summary>
    /// Neutralizes spreadsheet formula injection (leading <c>=</c>, <c>+</c>, <c>-</c>, <c>@</c>, tab, CR)
    /// and escapes embedded double quotes per RFC 4180.
    /// </summary>
    internal static string EscapeCsvCell(string value)
    {
        string raw = value ?? string.Empty;
        if (raw.Length > 0 && raw[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            raw = "'" + raw;
        }

        return raw.Replace("\"", "\"\"", StringComparison.Ordinal);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_ownsRepository && _repository is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }
}
