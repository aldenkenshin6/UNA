using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UNAFinal.Core.Analytics;
using UNAFinal.Core.Common;
using UNAFinal.Core.Data;
using UNAFinal.Core.Services;

namespace UNAFinal.Core;

public static class ServiceCollectionExtensions
{
    /// <summary>Configures SQL Server as the primary application database provider.</summary>
    public static IServiceCollection AddUnaSqlServer(
        this IServiceCollection services,
        string connectionString,
        string? mlArtifactDirectory = null)
    {
        services.AddSingleton(new UnaDatabaseSettings
        {
            Provider = UnaDatabaseProvider.SqlServer,
            ConnectionString = connectionString
        });
        services.AddDbContextFactory<UnaDbContext>(o =>
            o.UseSqlServer(connectionString, sql =>
                sql.MigrationsAssembly(typeof(UnaDbContext).Assembly.FullName)
                   .CommandTimeout(60)));
        return services.AddUnaServices(mlArtifactDirectory);
    }

    /// <summary>Configures SQLite for migration source inspection or isolated test execution.</summary>
    public static IServiceCollection AddUnaSqlite(
        this IServiceCollection services,
        string databasePath,
        string? mlArtifactDirectory = null)
    {
        var conn = $"Data Source={databasePath}";
        services.AddSingleton(new UnaDatabaseSettings
        {
            Provider = UnaDatabaseProvider.Sqlite,
            ConnectionString = conn
        });
        services.AddDbContextFactory<UnaDbContext>(o => o.UseSqlite(conn));
        return services.AddUnaServices(mlArtifactDirectory);
    }

    public static IServiceCollection AddUnaDatabase(
        this IServiceCollection services,
        UnaDatabaseSettings settings,
        string? mlArtifactDirectory = null)
    {
        if (settings.Provider == UnaDatabaseProvider.Sqlite)
        {
            var rawPath = settings.ConnectionString.StartsWith("Data Source=", StringComparison.OrdinalIgnoreCase)
                ? settings.ConnectionString["Data Source=".Length..].Trim()
                : settings.ConnectionString;
            return services.AddUnaSqlite(rawPath, mlArtifactDirectory);
        }
        return services.AddUnaSqlServer(settings.ConnectionString, mlArtifactDirectory);
    }

    /// <summary>Legacy isolated SQLite helper preserved for existing isolated test harnesses.</summary>
    public static IServiceCollection AddUnaCore(this IServiceCollection services, string databasePath, string? mlArtifactDirectory = null) =>
        services.AddUnaSqlite(databasePath, mlArtifactDirectory);

    public static IServiceCollection AddUnaServices(this IServiceCollection services, string? mlArtifactDirectory = null)
    {
        services.AddSingleton<IClock, SystemClock>();
        services.AddSingleton<IPasswordHasher, BcryptPasswordHasher>();
        services.AddSingleton<IntakeOfficeConfig>();
        services.AddSingleton<ISessionContext, SessionContext>();
        services.AddSingleton<AccessService>();
        services.AddSingleton<AuthService>();
        services.AddSingleton<ClientService>();
        services.AddSingleton<DocumentService>();
        services.AddSingleton<IntakeService>();
        services.AddSingleton<ReferralService>();
        services.AddSingleton<CaseService>();
        services.AddSingleton<ReportService>();
        services.AddSingleton<AssignmentService>();
        services.AddSingleton<UserManagementService>();
        services.AddSingleton<AuditService>();
        services.AddSingleton<DashboardService>();
        services.AddSingleton<ExportService>();
        services.AddSingleton(new AnalyticsStorageOptions
        {
            ArtifactDirectory = string.IsNullOrWhiteSpace(mlArtifactDirectory)
                ? Path.Combine(AppContext.BaseDirectory, "ml-artifacts")
                : mlArtifactDirectory
        });
        services.AddSingleton<RecommendationThresholdsConfig>();
        services.AddSingleton<PredictiveAnalyticsService>();
        return services;
    }
}
