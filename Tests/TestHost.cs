using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UNAFinal.Core;
using UNAFinal.Core.Common;
using UNAFinal.Core.Data;
using UNAFinal.Core.Domain;
using UNAFinal.Core.Services;

namespace UNAFinal.Tests;

public sealed class FakeClock : IClock
{
    public DateTime UtcNow { get; set; } = new(2025, 10, 5, 10, 0, 0, DateTimeKind.Utc);
    public DateTime Today => UtcNow.Date;
}

public sealed class TestHost : IAsyncDisposable
{
    private readonly string? _dbPath;
    private readonly string? _sqlServerDropDbName;
    private readonly string? _sqlServerConn;
    private readonly ServiceProvider _provider;
    public FakeClock Clock { get; }

    private TestHost(string? dbPath, string? sqlServerConn, string? sqlServerDropDbName, ServiceProvider provider, FakeClock clock)
    {
        _dbPath = dbPath;
        _sqlServerConn = sqlServerConn;
        _sqlServerDropDbName = sqlServerDropDbName;
        _provider = provider;
        Clock = clock;
    }

    public static async Task<TestHost> CreateAsync()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"una-test-{Guid.NewGuid():N}.db");
        var services = new ServiceCollection();
        services.AddUnaCore(dbPath);
        var clock = new FakeClock();
        services.AddSingleton<IClock>(clock);
        var provider = services.BuildServiceProvider();

        var factory = provider.GetRequiredService<IDbContextFactory<UnaDbContext>>();
        await DatabaseSeeder.InitializeAsync(factory);

        return new TestHost(dbPath, null, null, provider, clock);
    }

    public static async Task<TestHost> CreateSqlServerAsync(string? databaseName = null, bool initialize = true)
    {
        var resolvedBase = UnaConnectionResolver.Resolve(AppContext.BaseDirectory, null, "UnaTestDatabase");
        var targetDbName = string.IsNullOrWhiteSpace(databaseName)
            ? $"UNA_Test_{Guid.NewGuid():N}"[..24]
            : databaseName;

        if (!targetDbName.StartsWith("UNA_Test", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Refusing non-test SQL Server database name '{targetDbName}'.");

        var connStr = UnaConnectionResolver.BuildDatabaseConnection(resolvedBase.ConnectionString, targetDbName);
        var mlDir = Path.Combine(Path.GetTempPath(), $"una-ml-{Guid.NewGuid():N}");
        Directory.CreateDirectory(mlDir);

        var services = new ServiceCollection();
        services.AddUnaSqlServer(connStr, mlDir);
        var clock = new FakeClock();
        services.AddSingleton<IClock>(clock);
        var provider = services.BuildServiceProvider();

        if (initialize)
        {
            var factory = provider.GetRequiredService<IDbContextFactory<UnaDbContext>>();
            await DatabaseSeeder.InitializeAsync(factory);
        }

        return new TestHost(null, connStr, targetDbName, provider, clock);
    }

    public ServiceProvider Services => _provider;
    public string? DbPath => _dbPath;
    public string? SqlServerConnectionString => _sqlServerConn;

    public T Get<T>() where T : notnull => _provider.GetRequiredService<T>();
    public IDbContextFactory<UnaDbContext> DbFactory => Get<IDbContextFactory<UnaDbContext>>();
    public ISessionContext Session => Get<ISessionContext>();
    public AuthService Auth => Get<AuthService>();
    public ClientService Clients => Get<ClientService>();
    public DocumentService Documents => Get<DocumentService>();
    public IntakeService Intakes => Get<IntakeService>();
    public ReferralService Referrals => Get<ReferralService>();
    public CaseService Cases => Get<CaseService>();
    public ReportService Reports => Get<ReportService>();
    public AssignmentService Assignments => Get<AssignmentService>();
    public UserManagementService UserManagement => Get<UserManagementService>();
    public AuditService Audit => Get<AuditService>();
    public DashboardService Dashboards => Get<DashboardService>();
    public ExportService Exports => Get<ExportService>();

    public async Task LoginAdminAsync()
    {
        var res = await Auth.LoginAsync(DatabaseSeeder.AdminEmail, DatabaseSeeder.AdminPassword);
        Assert.True(res.Success, res.Message);
    }

    public async Task LoginRosaAsync()
    {
        var res = await Auth.LoginAsync(DatabaseSeeder.RosaEmail, DatabaseSeeder.FocalPassword);
        Assert.True(res.Success, res.Message);
    }

    public async Task LoginFocalAsync(string email)
    {
        var res = await Auth.LoginAsync(email, DatabaseSeeder.FocalPassword);
        Assert.True(res.Success, res.Message);
    }

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
        if (!string.IsNullOrWhiteSpace(_dbPath))
        {
            using (var c = new SqliteConnection($"Data Source={_dbPath}"))
                SqliteConnection.ClearPool(c);
            try { if (File.Exists(_dbPath)) File.Delete(_dbPath); } catch { }
        }

        if (!string.IsNullOrWhiteSpace(_sqlServerConn) && !string.IsNullOrWhiteSpace(_sqlServerDropDbName))
        {
            try
            {
                using (var appConn = new SqlConnection(_sqlServerConn))
                    SqlConnection.ClearPool(appConn);
                var masterConn = UnaConnectionResolver.BuildDatabaseConnection(_sqlServerConn, "master");
                await using var conn = new SqlConnection(masterConn);
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = $"""
                    IF DB_ID(N'{_sqlServerDropDbName}') IS NOT NULL
                    BEGIN
                        ALTER DATABASE [{_sqlServerDropDbName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                        DROP DATABASE [{_sqlServerDropDbName}];
                    END
                    """;
                await cmd.ExecuteNonQueryAsync();
            }
            catch { }
        }
    }
}
