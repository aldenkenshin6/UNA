using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Globalization;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.ValueGeneration;
using UNAFinal.Core.Domain;

namespace UNAFinal.Core.Common;

/// <summary>
/// Canonical table-to-prefix mapping and SQL Server sequence metadata
/// for standardized UNA alphanumeric primary and foreign keys.
/// </summary>
public static class PrefixedIdCatalog
{
    public const string SequenceSchema = "dbo";
    public const int MinDigits = 5;
    public const int ColumnMaxLength = 32;

    public static readonly IReadOnlyDictionary<string, TableIdSpec> Tables =
        new Dictionary<string, TableIdSpec>(StringComparer.Ordinal)
        {
            ["AnalyticsPredictions"] = new("AnalyticsPredictions", "AP", "Seq_AnalyticsPredictions", 1),
            ["AuditEntries"] = new("AuditEntries", "AU", "Seq_AuditEntries", 1),
            ["CaseStatusHistory"] = new("CaseStatusHistory", "CSH", "Seq_CaseStatusHistory", 1),
            ["Clients"] = new("Clients", "C", "Seq_Clients", 1),
            ["Communications"] = new("Communications", "COM", "Seq_Communications", 1),
            ["Documents"] = new("Documents", "D", "Seq_Documents", 1),
            ["FamilyMembers"] = new("FamilyMembers", "FM", "Seq_FamilyMembers", 1),
            ["IncomeSources"] = new("IncomeSources", "IS", "Seq_IncomeSources", 1),
            ["IntakeForms"] = new("IntakeForms", "IF", "Seq_IntakeForms", 1),
            ["MlModelArtifacts"] = new("MlModelArtifacts", "MMA", "Seq_MlModelArtifacts", 1),
            ["Referrals"] = new("Referrals", "RF", "Seq_Referrals", 1),
            ["ReportClients"] = new("ReportClients", "RC", "Seq_ReportClients", 1),
            ["Reports"] = new("Reports", "RP", "Seq_Reports", 1),
            ["Roles"] = new("Roles", "R", "Seq_Roles", 3),
            ["SectorAssignments"] = new("SectorAssignments", "SA", "Seq_SectorAssignments", 1),
            ["Users"] = new("Users", "U", "Seq_Users", 1)
        };

    public static TableIdSpec ForTable(string tableName) =>
        Tables.TryGetValue(tableName, out var spec)
            ? spec
            : throw new InvalidOperationException($"No prefixed ID specification defined for table '{tableName}'.");
}

public sealed record TableIdSpec(string TableName, string Prefix, string SequenceName, long DefaultStartAt);

public static class PrefixedIdRules
{
    /// <summary>Formats an uppercase alphabetical prefix with at least 5 numeric digits, expanding cleanly past 99,999.</summary>
    public static string Format(string prefix, long number)
    {
        if (string.IsNullOrWhiteSpace(prefix))
            throw new ArgumentException("Prefix is required.", nameof(prefix));
        if (number <= 0)
            throw new ArgumentOutOfRangeException(nameof(number), "Sequence number must be positive.");

        var cleanPrefix = prefix.Trim().ToUpperInvariant();
        return number < 100_000
            ? $"{cleanPrefix}{number:00000}"
            : $"{cleanPrefix}{number.ToString(CultureInfo.InvariantCulture)}";
    }

    public static bool TryParseNumber(string prefix, string? value, out long number)
    {
        number = 0;
        if (string.IsNullOrWhiteSpace(value)) return false;
        if (!value.StartsWith(prefix, StringComparison.Ordinal)) return false;

        var digits = value[prefix.Length..];
        if (digits.Length < PrefixedIdCatalog.MinDigits) return false;
        foreach (var ch in digits)
        {
            if (ch is < '0' or > '9') return false;
        }

        return long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out number) && number > 0;
    }

    public static bool IsValid(string prefix, string? value) =>
        value is { Length: <= PrefixedIdCatalog.ColumnMaxLength } && TryParseNumber(prefix, value, out _);

    public static long ExtractTrailingDigitsOrDefault(string? value, long fallback = 0)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        var idx = value.Length - 1;
        while (idx >= 0 && value[idx] is >= '0' and <= '9')
            idx--;
        var slice = value[(idx + 1)..];
        return slice.Length > 0 && long.TryParse(slice, NumberStyles.None, CultureInfo.InvariantCulture, out var num)
            ? num
            : fallback;
    }
}

/// <summary>
/// Allocates concurrency-safe, monotonic, prefixed IDs backed by SQL Server SEQUENCE objects
/// (or an atomic monotonic counter table for isolated SQLite test/rollback runs).
/// </summary>
public static class PrefixedIdSequenceAllocator
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> SqliteLocks = new(StringComparer.OrdinalIgnoreCase);

    public static string Next(DbContext context, string tableName)
    {
        var spec = PrefixedIdCatalog.ForTable(tableName);

        if (context.Database.IsSqlServer())
        {
            var connStr = context.Database.GetConnectionString()
                ?? throw new InvalidOperationException("SQL Server connection string is unavailable for sequence allocation.");

            using var conn = new SqlConnection(connStr);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT NEXT VALUE FOR [{PrefixedIdCatalog.SequenceSchema}].[{spec.SequenceName}];";
            var seq = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            return PrefixedIdRules.Format(spec.Prefix, seq);
        }

        return NextSqlite(context, spec);
    }

    public static async Task EnsureSqliteSequencesAsync(DbContext context, CancellationToken ct = default)
    {
        if (context.Database.IsSqlServer()) return;

        var conn = context.Database.GetDbConnection();
        var shouldClose = conn.State != ConnectionState.Open;
        if (shouldClose) await conn.OpenAsync(ct);

        try
        {
            await EnsureSqliteSequenceTableAsync(conn, null, ct);

            foreach (var spec in PrefixedIdCatalog.Tables.Values)
            {
                await InitializeSqliteTableSequenceAsync(conn, null, spec, ct);
            }
        }
        finally
        {
            if (shouldClose) await conn.CloseAsync();
        }
    }

    private static string NextSqlite(DbContext context, TableIdSpec spec)
    {
        var connStr = context.Database.GetConnectionString() ?? "default";
        var key = new SqliteConnectionStringBuilder(connStr).DataSource;
        var gate = SqliteLocks.GetOrAdd(key, static _ => new SemaphoreSlim(1, 1));
        gate.Wait();
        try
        {
            var activeTx = context.Database.CurrentTransaction;
            if (activeTx is not null)
            {
                var dbConn = context.Database.GetDbConnection();
                var rawTx = activeTx.GetDbTransaction();
                return AllocateSqliteOnConnection(dbConn, rawTx, spec);
            }

            using var conn = new SqliteConnection(connStr);
            conn.Open();
            using var tx = conn.BeginTransaction();
            var next = AllocateSqliteOnConnection(conn, tx, spec);
            tx.Commit();
            return next;
        }
        finally
        {
            gate.Release();
        }
    }

    private static string AllocateSqliteOnConnection(DbConnection conn, DbTransaction? tx, TableIdSpec spec)
    {
        EnsureSqliteSequenceTable(conn, tx);

        using var checkCmd = conn.CreateCommand();
        checkCmd.Transaction = tx;
        checkCmd.CommandText = "SELECT NextValue FROM \"__UnaSequences\" WHERE TableName = @tbl;";
        var pTbl = checkCmd.CreateParameter();
        pTbl.ParameterName = "@tbl";
        pTbl.Value = spec.TableName;
        checkCmd.Parameters.Add(pTbl);
        var existing = checkCmd.ExecuteScalar();

        long allocated;
        if (existing is null || existing == DBNull.Value)
        {
            var floor = ComputeSqliteMaxExisting(conn, tx, spec);
            allocated = Math.Max(spec.DefaultStartAt, floor + 1);
            using var ins = conn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = "INSERT INTO \"__UnaSequences\" (TableName, NextValue) VALUES (@tbl, @next);";
            var p1 = ins.CreateParameter(); p1.ParameterName = "@tbl"; p1.Value = spec.TableName;
            var p2 = ins.CreateParameter(); p2.ParameterName = "@next"; p2.Value = allocated + 1;
            ins.Parameters.Add(p1);
            ins.Parameters.Add(p2);
            ins.ExecuteNonQuery();
        }
        else
        {
            allocated = Convert.ToInt64(existing, CultureInfo.InvariantCulture);
            using var upd = conn.CreateCommand();
            upd.Transaction = tx;
            upd.CommandText = "UPDATE \"__UnaSequences\" SET NextValue = @next WHERE TableName = @tbl;";
            var p1 = upd.CreateParameter(); p1.ParameterName = "@next"; p1.Value = allocated + 1;
            var p2 = upd.CreateParameter(); p2.ParameterName = "@tbl"; p2.Value = spec.TableName;
            upd.Parameters.Add(p1);
            upd.Parameters.Add(p2);
            upd.ExecuteNonQuery();
        }

        return PrefixedIdRules.Format(spec.Prefix, allocated);
    }

    private static void EnsureSqliteSequenceTable(DbConnection conn, DbTransaction? tx)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS "__UnaSequences" (
                "TableName" TEXT NOT NULL PRIMARY KEY,
                "NextValue" INTEGER NOT NULL
            );
            """;
        cmd.ExecuteNonQuery();
    }

    private static async Task EnsureSqliteSequenceTableAsync(DbConnection conn, DbTransaction? tx, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS "__UnaSequences" (
                "TableName" TEXT NOT NULL PRIMARY KEY,
                "NextValue" INTEGER NOT NULL
            );
            """;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task InitializeSqliteTableSequenceAsync(DbConnection conn, DbTransaction? tx, TableIdSpec spec, CancellationToken ct)
    {
        var maxExisting = ComputeSqliteMaxExisting(conn, tx, spec);
        var minNext = Math.Max(spec.DefaultStartAt, maxExisting + 1);

        await using var checkCmd = conn.CreateCommand();
        checkCmd.Transaction = tx;
        checkCmd.CommandText = "SELECT NextValue FROM \"__UnaSequences\" WHERE TableName = @tbl;";
        var pTbl = checkCmd.CreateParameter();
        pTbl.ParameterName = "@tbl";
        pTbl.Value = spec.TableName;
        checkCmd.Parameters.Add(pTbl);
        var curObj = await checkCmd.ExecuteScalarAsync(ct);

        if (curObj is null || curObj == DBNull.Value)
        {
            await using var ins = conn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = "INSERT INTO \"__UnaSequences\" (TableName, NextValue) VALUES (@tbl, @next);";
            var p1 = ins.CreateParameter(); p1.ParameterName = "@tbl"; p1.Value = spec.TableName;
            var p2 = ins.CreateParameter(); p2.ParameterName = "@next"; p2.Value = minNext;
            ins.Parameters.Add(p1);
            ins.Parameters.Add(p2);
            await ins.ExecuteNonQueryAsync(ct);
        }
        else
        {
            var cur = Convert.ToInt64(curObj, CultureInfo.InvariantCulture);
            if (cur < minNext)
            {
                await using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = "UPDATE \"__UnaSequences\" SET NextValue = @next WHERE TableName = @tbl;";
                var p1 = upd.CreateParameter(); p1.ParameterName = "@next"; p1.Value = minNext;
                var p2 = upd.CreateParameter(); p2.ParameterName = "@tbl"; p2.Value = spec.TableName;
                upd.Parameters.Add(p1);
                upd.Parameters.Add(p2);
                await upd.ExecuteNonQueryAsync(ct);
            }
        }
    }

    private static long ComputeSqliteMaxExisting(DbConnection conn, DbTransaction? tx, TableIdSpec spec)
    {
        var pkCol = spec.TableName == "Roles" ? nameof(Role.RoleId) : "Id";
        using var existsCmd = conn.CreateCommand();
        existsCmd.Transaction = tx;
        existsCmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=@tbl;";
        var pt = existsCmd.CreateParameter();
        pt.ParameterName = "@tbl";
        pt.Value = spec.TableName;
        existsCmd.Parameters.Add(pt);
        if (Convert.ToInt64(existsCmd.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
            return 0;

        using var scanCmd = conn.CreateCommand();
        scanCmd.Transaction = tx;
        scanCmd.CommandText = $"SELECT \"{pkCol}\" FROM \"{spec.TableName}\";";
        using var reader = scanCmd.ExecuteReader();
        long max = 0;
        while (reader.Read())
        {
            if (reader.IsDBNull(0)) continue;
            if (PrefixedIdRules.TryParseNumber(spec.Prefix, reader.GetString(0), out var num) && num > max)
                max = num;
        }
        return max;
    }
}

public class PrefixedIdValueGenerator : ValueGenerator<string>
{
    private readonly string _tableName;

    public PrefixedIdValueGenerator(string tableName) => _tableName = tableName;

    public override bool GeneratesTemporaryValues => false;

    public override string Next(EntityEntry entry) =>
        PrefixedIdSequenceAllocator.Next(entry.Context, _tableName);
}

public sealed class RolesPrefixedIdGenerator : PrefixedIdValueGenerator
{
    public RolesPrefixedIdGenerator() : base("Roles") { }
}
public sealed class UsersPrefixedIdGenerator : PrefixedIdValueGenerator
{
    public UsersPrefixedIdGenerator() : base("Users") { }
}
public sealed class SectorAssignmentsPrefixedIdGenerator : PrefixedIdValueGenerator
{
    public SectorAssignmentsPrefixedIdGenerator() : base("SectorAssignments") { }
}
public sealed class ClientsPrefixedIdGenerator : PrefixedIdValueGenerator
{
    public ClientsPrefixedIdGenerator() : base("Clients") { }
}
public sealed class DocumentsPrefixedIdGenerator : PrefixedIdValueGenerator
{
    public DocumentsPrefixedIdGenerator() : base("Documents") { }
}
public sealed class IntakeFormsPrefixedIdGenerator : PrefixedIdValueGenerator
{
    public IntakeFormsPrefixedIdGenerator() : base("IntakeForms") { }
}
public sealed class FamilyMembersPrefixedIdGenerator : PrefixedIdValueGenerator
{
    public FamilyMembersPrefixedIdGenerator() : base("FamilyMembers") { }
}
public sealed class IncomeSourcesPrefixedIdGenerator : PrefixedIdValueGenerator
{
    public IncomeSourcesPrefixedIdGenerator() : base("IncomeSources") { }
}
public sealed class CommunicationsPrefixedIdGenerator : PrefixedIdValueGenerator
{
    public CommunicationsPrefixedIdGenerator() : base("Communications") { }
}
public sealed class ReferralsPrefixedIdGenerator : PrefixedIdValueGenerator
{
    public ReferralsPrefixedIdGenerator() : base("Referrals") { }
}
public sealed class CaseStatusHistoryPrefixedIdGenerator : PrefixedIdValueGenerator
{
    public CaseStatusHistoryPrefixedIdGenerator() : base("CaseStatusHistory") { }
}
public sealed class ReportsPrefixedIdGenerator : PrefixedIdValueGenerator
{
    public ReportsPrefixedIdGenerator() : base("Reports") { }
}
public sealed class ReportClientsPrefixedIdGenerator : PrefixedIdValueGenerator
{
    public ReportClientsPrefixedIdGenerator() : base("ReportClients") { }
}
public sealed class MlModelArtifactsPrefixedIdGenerator : PrefixedIdValueGenerator
{
    public MlModelArtifactsPrefixedIdGenerator() : base("MlModelArtifacts") { }
}
public sealed class AnalyticsPredictionsPrefixedIdGenerator : PrefixedIdValueGenerator
{
    public AnalyticsPredictionsPrefixedIdGenerator() : base("AnalyticsPredictions") { }
}
public sealed class AuditEntriesPrefixedIdGenerator : PrefixedIdValueGenerator
{
    public AuditEntriesPrefixedIdGenerator() : base("AuditEntries") { }
}
