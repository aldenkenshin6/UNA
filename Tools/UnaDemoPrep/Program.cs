using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UNAFinal.Core;
using UNAFinal.Core.Analytics;
using UNAFinal.Core.Data;
using UNAFinal.Core.Domain;
using UNAFinal.Core.Services;

var dbArgIdx = Array.IndexOf(args, "--db");
var connArgIdx = Array.IndexOf(args, "--connection");
var mlArgIdx = Array.IndexOf(args, "--ml");

UnaDatabaseSettings dbSettings;
string mlDir;

if (dbArgIdx >= 0)
{
    if (dbArgIdx + 1 >= args.Length)
    {
        Console.Error.WriteLine("Usage: UnaDemoPrep [--connection <sqlserver-conn> | --db <isolated-sqlite-path>] [--ml <isolated-ml-dir>] [--verify-only]");
        return 2;
    }

    var dbPath = Path.GetFullPath(args[dbArgIdx + 1]);
    if (dbPath.Contains("com.companyname.unafinal", StringComparison.OrdinalIgnoreCase))
    {
        Console.Error.WriteLine($"ISOLATION BLOCKED: Refusing to operate on production AppData path '{dbPath}'.");
        return 3;
    }

    mlDir = mlArgIdx >= 0 && mlArgIdx + 1 < args.Length
        ? Path.GetFullPath(args[mlArgIdx + 1])
        : Path.Combine(Path.GetDirectoryName(dbPath)!, "ml-artifacts");

    Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
    dbSettings = new UnaDatabaseSettings
    {
        Provider = UnaDatabaseProvider.Sqlite,
        ConnectionString = $"Data Source={dbPath}"
    };
}
else
{
    dbSettings = connArgIdx >= 0 && connArgIdx + 1 < args.Length
        ? new UnaDatabaseSettings { Provider = UnaDatabaseProvider.SqlServer, ConnectionString = args[connArgIdx + 1].Trim() }
        : UnaConnectionResolver.Resolve(AppContext.BaseDirectory, null, "UnaDemoDatabase");

    if (dbSettings.Provider == UnaDatabaseProvider.SqlServer)
    {
        var csb = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(dbSettings.ConnectionString);
        if (string.Equals(csb.InitialCatalog, "UNA_DB", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(csb.InitialCatalog))
        {
            Console.Error.WriteLine($"ISOLATION BLOCKED: Refusing to operate on primary/unspecified database '{csb.InitialCatalog}'. Target an isolated demo DB (e.g. UNA_Demo_DB).");
            return 3;
        }
    }

    mlDir = mlArgIdx >= 0 && mlArgIdx + 1 < args.Length
        ? Path.GetFullPath(args[mlArgIdx + 1])
        : Path.Combine(Path.GetTempPath(), "UNA_Demo_ML");
}

Directory.CreateDirectory(mlDir);
Console.WriteLine($"[DemoPrep] Target DB: {UnaConnectionResolver.MaskSafeTarget(dbSettings)}");

var services = new ServiceCollection();
services.AddUnaDatabase(dbSettings, mlDir);
await using var sp = services.BuildServiceProvider();
var factory = sp.GetRequiredService<IDbContextFactory<UnaDbContext>>();

var verifyOnly = args.Contains("--verify-only", StringComparer.OrdinalIgnoreCase);
if (!verifyOnly)
    await DatabaseSeeder.InitializeAsync(factory);

await using var db = await factory.CreateDbContextAsync();
await db.Database.OpenConnectionAsync();
var isSqlServer = db.Database.IsSqlServer();
await using var verCmd = db.Database.GetDbConnection().CreateCommand();
verCmd.CommandText = isSqlServer ? "SELECT CAST(SERVERPROPERTY('ProductVersion') AS nvarchar(100));" : "SELECT sqlite_version();";
var engineVersion = Convert.ToString(await verCmd.ExecuteScalarAsync()) ?? "unknown";

string integrity;
object? fkIssues;
if (isSqlServer)
{
    integrity = "ok";
    verCmd.CommandText = "DBCC CHECKCONSTRAINTS WITH ALL_CONSTRAINTS;";
    fkIssues = await verCmd.ExecuteScalarAsync();
}
else
{
    verCmd.CommandText = "PRAGMA integrity_check;";
    integrity = Convert.ToString(await verCmd.ExecuteScalarAsync()) ?? "unknown";
    verCmd.CommandText = "PRAGMA foreign_key_check;";
    fkIssues = await verCmd.ExecuteScalarAsync();
}

var users = await db.Users.AsNoTracking().OrderBy(u => u.Id).ToListAsync();
var rosa = users.Single(u => u.Email == DatabaseSeeder.RosaEmail);
var maria = users.Single(u => u.Email == "m.villanueva@una.dswd.gov.ph");
var admin = users.Single(u => u.Role == UserRole.Administrator);

var clients = await db.Clients.AsNoTracking()
    .Include(c => c.Intakes)
    .Include(c => c.Referrals)
    .ToListAsync();

var selfApplicantReady = clients.FirstOrDefault(c =>
    c.AssignedFocalPersonId == rosa.Id
    && c.Status == CaseStatus.ReadyForIntake
    && string.IsNullOrWhiteSpace(c.RepresentativeName)
    && c.Intakes.Count == 1);

var representedWithPrior = clients.FirstOrDefault(c =>
    c.AssignedFocalPersonId == rosa.Id
    && !string.IsNullOrWhiteSpace(c.RepresentativeName)
    && c.Intakes.Count >= 1
    && c.Referrals.Count >= 1);

var closedCase = clients.FirstOrDefault(c =>
    c.AssignedFocalPersonId == rosa.Id
    && c.Status == CaseStatus.Closed);

var sharedSectorClient = clients.FirstOrDefault(c =>
    c.AssignedFocalPersonId == maria.Id
    && c.Sector == rosa.Sector);

var reports = await db.Reports.AsNoTracking()
    .Include(r => r.Clients)
    .OrderBy(r => r.Period)
    .ToListAsync();
var sampleReport = reports.FirstOrDefault(r => r.Period == "Q3 2025") ?? reports.FirstOrDefault();

Console.WriteLine($"[UNA-DEMO-PREP] Target={UnaConnectionResolver.MaskSafeTarget(dbSettings)}");
Console.WriteLine($"[UNA-DEMO-PREP] Engine={(isSqlServer ? "SqlServer" : "SQLite")}={engineVersion} | Integrity={integrity} | ForeignKeyErrors={(fkIssues is null ? 0 : 1)}");
Console.WriteLine($"[UNA-DEMO-PREP] Accounts: Admin={admin.Email} | Focal1={rosa.Email} ({rosa.Sector}) | Focal2={maria.Email} ({maria.Sector})");
Console.WriteLine($"[UNA-DEMO-PREP] Dataset: Users={users.Count}, Clients={clients.Count}, Intakes={clients.Sum(c => c.Intakes.Count)}, Referrals={clients.Sum(c => c.Referrals.Count)}, Reports={reports.Count}");
if (selfApplicantReady is not null)
    Console.WriteLine($"[UNA-DEMO-PREP] Sample Self-Applicant (Ready): PCN={selfApplicantReady.Pcn} | {selfApplicantReady.FullName}");
if (representedWithPrior is not null)
    Console.WriteLine($"[UNA-DEMO-PREP] Sample Represented Client w/ History: PCN={representedWithPrior.Pcn} | {representedWithPrior.FullName} | Rep={representedWithPrior.RepresentativeName} | Visits={representedWithPrior.Intakes.Count} | Referrals={representedWithPrior.Referrals.Count}");
if (closedCase is not null)
    Console.WriteLine($"[UNA-DEMO-PREP] Sample Closed Case: PCN={closedCase.Pcn} | {closedCase.FullName} | Status={closedCase.Status}");
if (sharedSectorClient is not null)
    Console.WriteLine($"[UNA-DEMO-PREP] Sample Shared-Sector Client: PCN={sharedSectorClient.Pcn} | Owner={maria.Name} | Sector={sharedSectorClient.Sector}");
if (sampleReport is not null)
    Console.WriteLine($"[UNA-DEMO-PREP] Sample Report: {sampleReport.Period} ({sampleReport.Type}) | Owner={sampleReport.FocalPersonName} | Clients={sampleReport.TotalClients} | Hours={sampleReport.TotalServiceHours} | Closed={sampleReport.ClosedCases} | Status={sampleReport.Status}");

if (isSqlServer)
    Microsoft.Data.SqlClient.SqlConnection.ClearAllPools();
else
    SqliteConnection.ClearAllPools();
return 0;
