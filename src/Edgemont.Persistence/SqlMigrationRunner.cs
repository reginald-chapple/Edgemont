using System.Reflection;
using Npgsql;

namespace Edgemont.Persistence;

/// <summary>
/// Idempotent embedded SQL migration runner targeting PostgreSQL 19.
/// Executes ordered embedded <c>Migrations/*.sql</c> scripts transactionally and records applied versions
/// in <c>edgemont_schema_migrations</c>.
/// </summary>
public sealed class SqlMigrationRunner
{
    private readonly NpgsqlDataSource _dataSource;

    /// <summary>
    /// Initializes a new <see cref="SqlMigrationRunner"/> using the configured <see cref="NpgsqlDataSource"/>.
    /// </summary>
    /// <param name="dataSource">PostgreSQL 19 data source.</param>
    public SqlMigrationRunner(NpgsqlDataSource dataSource)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        _dataSource = dataSource;
    }

    /// <summary>
    /// Returns all embedded SQL migration resource names in canonical lexicographical execution order.
    /// </summary>
    /// <returns>Ordered list of embedded migration resource names.</returns>
    public static IReadOnlyList<string> DiscoverMigrations()
    {
        Assembly asm = typeof(SqlMigrationRunner).Assembly;
        return asm.GetManifestResourceNames()
            .Where(name => name.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>
    /// Applies all pending embedded PostgreSQL 19 SQL migrations in order.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Number of newly applied migrations.</returns>
    public async Task<int> MigrateAsync(CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        const string ensureTableSql = """
            CREATE TABLE IF NOT EXISTS edgemont_schema_migrations (
                migration_id TEXT PRIMARY KEY,
                applied_at TIMESTAMPTZ NOT NULL DEFAULT now()
            );
            """;

        await using (NpgsqlCommand ensureCmd = new(ensureTableSql, conn))
        {
            await ensureCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        HashSet<string> applied = new(StringComparer.Ordinal);
        await using (NpgsqlCommand selectCmd = new("SELECT migration_id FROM edgemont_schema_migrations;", conn))
        await using (NpgsqlDataReader reader = await selectCmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                applied.Add(reader.GetString(0));
            }
        }

        Assembly asm = typeof(SqlMigrationRunner).Assembly;
        int appliedCount = 0;

        foreach (string resourceName in DiscoverMigrations())
        {
            if (applied.Contains(resourceName))
            {
                continue;
            }

            await using Stream? stream = asm.GetManifestResourceStream(resourceName)
                ?? throw new InvalidOperationException($"Missing embedded migration resource '{resourceName}'.");
            using StreamReader reader = new(stream);
            string sql = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);

            await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                // CA2100: Migration SQL comes exclusively from compile-time embedded assembly resources.
#pragma warning disable CA2100
                await using NpgsqlCommand execCmd = new(sql, conn, tx);
#pragma warning restore CA2100
                await execCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

                await using NpgsqlCommand recordCmd = new(
                    "INSERT INTO edgemont_schema_migrations (migration_id) VALUES (@id);",
                    conn,
                    tx);
                recordCmd.Parameters.AddWithValue("id", resourceName);
                await recordCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                appliedCount++;
            }
            catch
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                throw;
            }
        }

        return appliedCount;
    }
}
