using System.Data.Common;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace UNAFinal.Core.Data;

public enum UnaDatabaseProvider
{
    SqlServer,
    Sqlite
}

public sealed class UnaDatabaseSettings
{
    public UnaDatabaseProvider Provider { get; init; } = UnaDatabaseProvider.SqlServer;
    public string ConnectionString { get; init; } = "";
}

/// <summary>
/// Resolves configurable SQL Server connection settings without hardcoding credentials
/// and strips sensitive fields before displaying or logging database targets.
/// </summary>
public static class UnaConnectionResolver
{
    public const string DefaultLocalSqlServerTemplate =
        "Server=.\\SQLEXPRESS;Database=UNA_DB;Trusted_Connection=True;Encrypt=True;TrustServerCertificate=True;MultipleActiveResultSets=True";

    public const string DefaultDemoSqlServerTemplate =
        "Server=.\\SQLEXPRESS;Database=UNA_Demo_DB;Trusted_Connection=True;Encrypt=True;TrustServerCertificate=True;MultipleActiveResultSets=True";

    public const string DefaultTestSqlServerTemplate =
        "Server=.\\SQLEXPRESS;Database=UNA_Test_DB;Trusted_Connection=True;Encrypt=True;TrustServerCertificate=True;MultipleActiveResultSets=True";

    public static UnaDatabaseSettings Resolve(
        string? baseDirectory = null,
        string? appDataDirectory = null,
        string connectionName = "UnaDatabase",
        Func<string, string?>? envReader = null)
    {
        var readEnv = envReader ?? Environment.GetEnvironmentVariable;
        var envConn = readEnv($"ConnectionStrings__{connectionName}")
                   ?? connectionName switch
                   {
                       "UnaDemoDatabase" => readEnv("UNA_DEMO_DB_CONNECTION"),
                       "UnaTestDatabase" => readEnv("UNA_TEST_DB_CONNECTION"),
                       _ => readEnv("UNA_DB_CONNECTION")
                   };

        if (!string.IsNullOrWhiteSpace(envConn))
        {
            return new UnaDatabaseSettings
            {
                Provider = UnaDatabaseProvider.SqlServer,
                ConnectionString = envConn.Trim()
            };
        }

        // Legacy explicit SQLite test/demo path override remains isolated when explicitly requested
        var sqliteOverride = readEnv("UNA_DB_PATH");
        if (!string.IsNullOrWhiteSpace(sqliteOverride))
        {
            return new UnaDatabaseSettings
            {
                Provider = UnaDatabaseProvider.Sqlite,
                ConnectionString = $"Data Source={sqliteOverride.Trim()}"
            };
        }

        var provider = UnaDatabaseProvider.SqlServer;
        string? resolvedConn = null;

        foreach (var path in CandidateConfigFiles(baseDirectory, appDataDirectory))
        {
            if (!File.Exists(path)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                var root = doc.RootElement;
                if (root.TryGetProperty("Database", out var dbSection)
                    && dbSection.ValueKind == JsonValueKind.Object
                    && dbSection.TryGetProperty("Provider", out var provEl)
                    && provEl.ValueKind == JsonValueKind.String
                    && Enum.TryParse<UnaDatabaseProvider>(provEl.GetString(), ignoreCase: true, out var parsedProv))
                {
                    provider = parsedProv;
                }

                if (root.TryGetProperty("ConnectionStrings", out var csSection)
                    && csSection.ValueKind == JsonValueKind.Object
                    && csSection.TryGetProperty(connectionName, out var connEl)
                    && connEl.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(connEl.GetString()))
                {
                    resolvedConn = connEl.GetString()!.Trim();
                }
            }
            catch
            {
                // Ignore malformed optional override files so fallback stays deterministic
            }
        }

        if (provider == UnaDatabaseProvider.Sqlite)
        {
            var sqliteFile = Path.Combine(appDataDirectory ?? baseDirectory ?? AppContext.BaseDirectory, "una_cbss.db");
            if (string.IsNullOrWhiteSpace(resolvedConn) ||
                resolvedConn.Contains("Server=", StringComparison.OrdinalIgnoreCase) ||
                resolvedConn.Contains("Trusted_Connection=", StringComparison.OrdinalIgnoreCase))
            {
                resolvedConn = $"Data Source={sqliteFile}";
            }
            return new UnaDatabaseSettings
            {
                Provider = UnaDatabaseProvider.Sqlite,
                ConnectionString = resolvedConn
            };
        }

        if (string.IsNullOrWhiteSpace(resolvedConn))
        {
            resolvedConn = connectionName switch
            {
                "UnaDemoDatabase" => DefaultDemoSqlServerTemplate,
                "UnaTestDatabase" => DefaultTestSqlServerTemplate,
                _ => DefaultLocalSqlServerTemplate
            };
        }

        return new UnaDatabaseSettings
        {
            Provider = provider,
            ConnectionString = resolvedConn
        };
    }

    public static string BuildDatabaseConnection(string baseConnectionString, string databaseName)
    {
        var sb = new SqlConnectionStringBuilder(baseConnectionString)
        {
            InitialCatalog = databaseName
        };
        return sb.ConnectionString;
    }

    public static string MaskSafeTarget(UnaDatabaseSettings settings)
    {
        if (settings.Provider == UnaDatabaseProvider.Sqlite)
        {
            var builder = new DbConnectionStringBuilder { ConnectionString = settings.ConnectionString };
            var ds = builder.TryGetValue("Data Source", out var v) ? v?.ToString() : "(sqlite)";
            return $"SQLite ({ds})";
        }

        try
        {
            var sb = new SqlConnectionStringBuilder(settings.ConnectionString);
            var auth = sb.IntegratedSecurity ? "Windows Auth" : "Configured Auth";
            return $"SQL Server ({sb.DataSource} / DB={sb.InitialCatalog} / {auth})";
        }
        catch
        {
            return "SQL Server (configured)";
        }
    }

    public static string SanitizeConnectionString(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) return "";
        try
        {
            var builder = new DbConnectionStringBuilder { ConnectionString = connectionString };
            foreach (var sensitiveKey in new[] { "Password", "Pwd" })
            {
                if (builder.ContainsKey(sensitiveKey))
                    builder[sensitiveKey] = "********";
            }
            return builder.ConnectionString;
        }
        catch
        {
            return "(connection string redacted)";
        }
    }

    private static IEnumerable<string> CandidateConfigFiles(string? baseDirectory, string? appDataDirectory)
    {
        var dirs = new[] { Directory.GetCurrentDirectory(), baseDirectory, appDataDirectory }
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Select(d => Path.GetFullPath(d!))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var d in dirs)
            yield return Path.Combine(d, "appsettings.json");
        foreach (var d in dirs)
            yield return Path.Combine(d, "appsettings.Local.json");
    }
}
