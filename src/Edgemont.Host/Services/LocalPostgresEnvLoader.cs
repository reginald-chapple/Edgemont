using System.Globalization;
using Npgsql;

namespace Edgemont.Host.Services;

/// <summary>
/// Development-only helper that resolves a local PostgreSQL connection string from the
/// gitignored <c>deploy/.env</c> file so developers can run <c>dotnet run</c> without
/// passing database connection strings or credentials on the command line.
/// </summary>
internal static class LocalPostgresEnvLoader
{
    /// <summary>
    /// Attempts to build a PostgreSQL connection string from <c>deploy/.env</c> located at or
    /// above <paramref name="contentRootPath"/>. Returns <see langword="null"/> if no
    /// <c>deploy/.env</c> file is found or required keys are absent.
    /// </summary>
    /// <param name="contentRootPath">ASP.NET Core host content root path.</param>
    /// <returns>Npgsql connection string built via <see cref="NpgsqlConnectionStringBuilder"/>, or <see langword="null"/>.</returns>
    internal static string? TryLoadConnectionString(string contentRootPath)
    {
        string? envPath = FindDeployEnvFile(contentRootPath);
        if (envPath is null)
        {
            return null;
        }

        Dictionary<string, string> values = ParseEnvFile(envPath);
        if (!values.TryGetValue("POSTGRES_USER", out string? user) || string.IsNullOrWhiteSpace(user) ||
            !values.TryGetValue("POSTGRES_PASSWORD", out string? password) || string.IsNullOrWhiteSpace(password) ||
            !values.TryGetValue("POSTGRES_DB", out string? database) || string.IsNullOrWhiteSpace(database))
        {
            return null;
        }

        string host = values.TryGetValue("POSTGRES_HOST", out string? configuredHost) &&
                      !string.IsNullOrWhiteSpace(configuredHost)
            ? configuredHost
            : "127.0.0.1";

        int port = 5432;
        if (values.TryGetValue("POSTGRES_PORT", out string? portRaw) &&
            int.TryParse(portRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedPort) &&
            parsedPort is > 0 and <= 65535)
        {
            port = parsedPort;
        }

        NpgsqlConnectionStringBuilder csb = new()
        {
            Host = host,
            Port = port,
            Database = database,
            Username = user,
            Password = password,
        };

        return csb.ConnectionString;
    }

    private static string? FindDeployEnvFile(string startDirectory)
    {
        DirectoryInfo? dir = new(startDirectory);
        for (int depth = 0; depth < 6 && dir is not null; depth++)
        {
            string candidate = Path.Combine(dir.FullName, "deploy", ".env");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        return null;
    }

    private static Dictionary<string, string> ParseEnvFile(string path)
    {
        Dictionary<string, string> result = new(StringComparer.Ordinal);
        foreach (string rawLine in File.ReadLines(path))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            int eq = line.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0)
            {
                continue;
            }

            string key = line[..eq].Trim();
            string value = line[(eq + 1)..].Trim();

            if (value.Length >= 2 &&
                ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
            {
                value = value[1..^1];
            }

            result[key] = value;
        }

        return result;
    }
}
