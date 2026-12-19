using System.Data;
using System.Globalization;
using System.Text;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using UNAFinal.Core.Common;
using UNAFinal.Core.Data;

namespace UnaDbMigrator;

internal static class Program
{
    private static readonly string[] CanonicalTableOrder =
    [
        "Roles",
        "Users",
        "SectorAssignments",
        "Clients",
        "Documents",
        "IntakeForms",
        "FamilyMembers",
        "IncomeSources",
        "Communications",
        "Referrals",
        "CaseStatusHistory",
        "Reports",
        "ReportClients",
        "MlModelArtifacts",
        "AnalyticsPredictions",
        "AuditEntries"
    ];

    public static async Task<int> Main(string[] args)
    {
        try
        {
            var opts = ParseArgs(args);
            if (opts.ShowHelp)
            {
                PrintHelp();
                return 0;
            }

            Console.WriteLine($"Target SQL Server: {UnaConnectionResolver.SanitizeConnectionString(opts.TargetConnection)}");

            if (opts.InitOnly)
            {
                await InitializeSchemaOnlyAsync(opts.TargetConnection);
                Console.WriteLine("SQL Server schema initialization via EF Core MigrateAsync succeeded.");
                return 0;
            }

            if (string.IsNullOrWhiteSpace(opts.SourceSqlitePath))
            {
                Console.Error.WriteLine("ERROR: --source <sqlite-db-path> is required unless --init-only is specified.");
                PrintHelp();
                return 1;
            }

            var fullSourcePath = Path.GetFullPath(opts.SourceSqlitePath);
            if (!File.Exists(fullSourcePath))
            {
                Console.Error.WriteLine($"ERROR: Source SQLite database not found: {fullSourcePath}");
                return 1;
            }

            Console.WriteLine($"Source SQLite DB: {fullSourcePath}");

            if (opts.VerifyOnly)
            {
                var verifyReport = await VerifyParityAsync(fullSourcePath, opts.TargetConnection);
                await WriteReportIfRequestedAsync(opts.ReportPath, verifyReport.Markdown);
                Console.WriteLine(verifyReport.Markdown);
                return verifyReport.AllPassed ? 0 : 3;
            }

            var migrated = await MigrateSqliteToSqlServerAsync(fullSourcePath, opts.TargetConnection);
            if (!migrated.Proceeded)
            {
                Console.Error.WriteLine(migrated.Message);
                return migrated.ExitCode;
            }

            Console.WriteLine(migrated.Message);
            var postVerify = await VerifyParityAsync(fullSourcePath, opts.TargetConnection);
            var combinedReport = migrated.Markdown + Environment.NewLine + postVerify.Markdown;
            await WriteReportIfRequestedAsync(opts.ReportPath, combinedReport);
            Console.WriteLine(postVerify.Markdown);
            return postVerify.AllPassed ? 0 : 3;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"FATAL: {ex.GetType().Name}: {ex.Message}");
            return 1;
        }
    }

    private static async Task InitializeSchemaOnlyAsync(string targetConn)
    {
        await using var db = CreateSqlContext(targetConn);
        await db.Database.MigrateAsync();
        var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();
        if (pending.Count > 0)
            throw new InvalidOperationException($"Pending migrations remain after MigrateAsync: {string.Join(", ", pending)}");
    }

    private static async Task<(bool Proceeded, int ExitCode, string Message, string Markdown)> MigrateSqliteToSqlServerAsync(
        string sourcePath,
        string targetConn)
    {
        await using var sqlDb = CreateSqlContext(targetConn);
        await sqlDb.Database.MigrateAsync();

        var entityMap = BuildValidatedEntityMap(sqlDb.Model);
        var sqliteConnStr = new SqliteConnectionStringBuilder
        {
            DataSource = sourcePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();

        await using var sqliteConn = new SqliteConnection(sqliteConnStr);
        await sqliteConn.OpenAsync();
        await EnsureSqliteIntegrityAsync(sqliteConn);

        await using var sqlConn = new SqlConnection(targetConn);
        await sqlConn.OpenAsync();

        // Guard against duplicate import on an already-populated database (Roles is structural migration metadata).
        var nonEmptyTables = new List<(string Table, long Count)>();
        foreach (var table in CanonicalTableOrder.Where(t => !string.Equals(t, "Roles", StringComparison.Ordinal)))
        {
            var count = await GetSqlServerCountAsync(sqlConn, null, table);
            if (count > 0)
                nonEmptyTables.Add((table, count));
        }

        if (nonEmptyTables.Count > 0)
        {
            var summary = string.Join(", ", nonEmptyTables.Select(x => $"{x.Table}={x.Count}"));
            return (
                false,
                2,
                $"ABORTED (Idempotent Guard): Target SQL Server database is not empty ({summary}). " +
                "No records were modified or duplicated. Run with --verify-only to compare parity.",
                string.Empty);
        }

        var log = new StringBuilder();
        log.AppendLine("# UNA SQLite-to-SQL Server Data Transfer Log");
        log.AppendLine($"- Executed UTC: {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC");
        log.AppendLine($"- Source SQLite: `{Path.GetFileName(sourcePath)}`");
        log.AppendLine($"- Target SQL Server: `{UnaConnectionResolver.SanitizeConnectionString(targetConn)}`");
        log.AppendLine();

        await using var tx = (SqlTransaction)await sqlConn.BeginTransactionAsync();
        try
        {
            foreach (var table in CanonicalTableOrder)
            {
                var meta = entityMap[table];
                var transferred = await CopyTableAsync(sqliteConn, sqlConn, tx, meta);
                log.AppendLine($"- `{table}`: transferred **{transferred}** row(s) (sequence preserved={meta.SequenceName is not null})");
            }

            // Re-validate all FK and check constraints before committing.
            var constraintIssues = await CheckSqlConstraintsAsync(sqlConn, tx);
            if (constraintIssues.Count > 0)
                throw new InvalidOperationException("SQL Server constraint check failed: " + string.Join("; ", constraintIssues));

            await tx.CommitAsync();
            log.AppendLine();
            log.AppendLine("- Transaction Status: **Committed** (DBCC CHECKCONSTRAINTS: 0 violations)");
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }

        return (true, 0, "SQLite-to-SQL Server migration committed cleanly.", log.ToString());
    }

    private static async Task<int> CopyTableAsync(
        SqliteConnection sqliteConn,
        SqlConnection sqlConn,
        SqlTransaction tx,
        TableMeta meta)
    {
        var sqliteCols = await GetSqliteColumnsAsync(sqliteConn, meta.TableName);
        foreach (var col in meta.Columns)
        {
            if (!sqliteCols.Contains(col.ColumnName))
            {
                throw new InvalidOperationException(
                    $"Column mismatch in source SQLite table '{meta.TableName}': missing '{col.ColumnName}'.");
            }
        }

        var selectSql = $"SELECT {string.Join(", ", meta.Columns.Select(c => $"\"{c.ColumnName}\""))} FROM \"{meta.TableName}\"";
        await using var readCmd = sqliteConn.CreateCommand();
        readCmd.CommandText = selectSql;

        var rows = new List<object?[]>();
        await using (var reader = await readCmd.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                var row = new object?[meta.Columns.Count];
                for (var i = 0; i < meta.Columns.Count; i++)
                {
                    row[i] = ConvertValue(reader.GetValue(i), meta.Columns[i], meta.TableName);
                }
                rows.Add(row);
            }
        }

        if (rows.Count == 0)
            return 0;

        var colList = string.Join(", ", meta.Columns.Select(c => $"[{c.ColumnName}]"));
        var paramList = string.Join(", ", meta.Columns.Select((_, i) => $"@p{i}"));
        var pkIdx = meta.Columns.FindIndex(c => string.Equals(c.ColumnName, meta.PkColumnName, StringComparison.Ordinal));
        var insertSql = meta.TableName == "Roles" && pkIdx >= 0
            ? $"IF NOT EXISTS (SELECT 1 FROM [dbo].[Roles] WHERE [{meta.PkColumnName}] = @p{pkIdx}) INSERT INTO [dbo].[{meta.TableName}] ({colList}) VALUES ({paramList});"
            : $"INSERT INTO [dbo].[{meta.TableName}] ({colList}) VALUES ({paramList});";

        if (meta.HasIdentityPk)
        {
            await ExecuteNonQueryAsync(sqlConn, tx, $"SET IDENTITY_INSERT [dbo].[{meta.TableName}] ON;");
        }

        try
        {
            foreach (var row in rows)
            {
                await using var insertCmd = new SqlCommand(insertSql, sqlConn, tx);
                for (var i = 0; i < meta.Columns.Count; i++)
                {
                    insertCmd.Parameters.Add(CreateSqlParameter($"@p{i}", row[i], meta.Columns[i]));
                }
                await insertCmd.ExecuteNonQueryAsync();
            }
        }
        finally
        {
            if (meta.HasIdentityPk)
            {
                await ExecuteNonQueryAsync(sqlConn, tx, $"SET IDENTITY_INSERT [dbo].[{meta.TableName}] OFF;");
            }
        }

        if (meta.HasIdentityPk && meta.PkColumnName is not null)
        {
            var maxId = await GetSqlServerMaxIntIdAsync(sqlConn, tx, meta.TableName, meta.PkColumnName);
            if (maxId > 0)
            {
                await ExecuteNonQueryAsync(sqlConn, tx, $"DBCC CHECKIDENT ('dbo.{meta.TableName}', RESEED, {maxId});");
            }
        }
        else if (meta.SequenceName is not null && meta.PkColumnName is not null)
        {
            var spec = PrefixedIdCatalog.ForTable(meta.TableName);
            var maxNum = await GetSqlServerMaxPrefixedNumberAsync(sqlConn, tx, meta.TableName, meta.PkColumnName, spec.Prefix);
            var nextVal = Math.Max(spec.DefaultStartAt, maxNum + 1);
            await ExecuteNonQueryAsync(sqlConn, tx, $"ALTER SEQUENCE [dbo].[{meta.SequenceName}] RESTART WITH {nextVal};");
        }

        return rows.Count;
    }

    private static async Task<(bool AllPassed, string Markdown)> VerifyParityAsync(string sourcePath, string targetConn)
    {
        await using var sqlDb = CreateSqlContext(targetConn);
        var entityMap = BuildValidatedEntityMap(sqlDb.Model);

        var sqliteConnStr = new SqliteConnectionStringBuilder
        {
            DataSource = sourcePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();

        await using var sqliteConn = new SqliteConnection(sqliteConnStr);
        await sqliteConn.OpenAsync();
        await using var sqlConn = new SqlConnection(targetConn);
        await sqlConn.OpenAsync();

        var sb = new StringBuilder();
        var allPassed = true;
        sb.AppendLine("# UNA Migration Parity Verification Report");
        sb.AppendLine($"- Verified UTC: {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC");
        sb.AppendLine($"- Applied EF Migrations: {string.Join(", ", await sqlDb.Database.GetAppliedMigrationsAsync())}");
        sb.AppendLine();
        sb.AppendLine("## 1. Table Row Count, ID Range & Sequence Parity");
        sb.AppendLine("| Table | SQLite Rows | SQL Server Rows | Source Max ID | Target Max ID | Seq / Ident | Status |");
        sb.AppendLine("|---|---:|---:|---:|---:|---:|---|");

        foreach (var table in CanonicalTableOrder)
        {
            var meta = entityMap[table];
            var srcCount = await GetSqliteCountAsync(sqliteConn, table);
            var dstCount = await GetSqlServerCountAsync(sqlConn, null, table);

            string srcMax = "-";
            string dstMax = "-";
            string identCur = "-";
            var rowOk = srcCount == dstCount;

            if (meta.HasIdentityPk && meta.PkColumnName is not null)
            {
                var sMax = await GetSqliteMaxIdAsync(sqliteConn, table, meta.PkColumnName);
                var dMax = await GetSqlServerMaxIntIdAsync(sqlConn, null, table, meta.PkColumnName);
                var ident = await GetSqlServerIdentCurrentAsync(sqlConn, table);
                srcMax = sMax.ToString(CultureInfo.InvariantCulture);
                dstMax = dMax.ToString(CultureInfo.InvariantCulture);
                identCur = ident?.ToString(CultureInfo.InvariantCulture) ?? "NULL";
                if (sMax != dMax) rowOk = false;
                if (srcCount > 0 && (ident is null || ident.Value < dMax)) rowOk = false;
            }
            else if (meta.SequenceName is not null && meta.PkColumnName is not null)
            {
                var spec = PrefixedIdCatalog.ForTable(table);
                var sNum = await GetSqliteMaxPrefixedNumberAsync(sqliteConn, table, meta.PkColumnName, spec.Prefix);
                var dNum = await GetSqlServerMaxPrefixedNumberAsync(sqlConn, null, table, meta.PkColumnName, spec.Prefix);
                var seqCur = await GetSqlServerSequenceCurrentAsync(sqlConn, meta.SequenceName);
                srcMax = sNum > 0 ? PrefixedIdRules.Format(spec.Prefix, sNum) : "-";
                dstMax = dNum > 0 ? PrefixedIdRules.Format(spec.Prefix, dNum) : "-";
                identCur = seqCur?.ToString(CultureInfo.InvariantCulture) ?? "NULL";
                if (sNum != dNum) rowOk = false;
                if (srcCount > 0 && (seqCur is null || seqCur.Value < dNum)) rowOk = false;
            }

            if (!rowOk) allPassed = false;
            sb.AppendLine($"| `{table}` | {srcCount} | {dstCount} | {srcMax} | {dstMax} | {identCur} | {(rowOk ? "PASS" : "FAIL")} |");
        }

        sb.AppendLine();
        sb.AppendLine("## 2. Domain, Identifier & Financial Totals Parity");
        sb.AppendLine("| Check | SQLite | SQL Server | Status |");
        sb.AppendLine("|---|---|---|---|");

        var checks = new List<(string Name, string Src, string Dst, bool Pass)>();

        async Task AddScalarCheckAsync(string name, string sqliteSql, string sqlServerSql, bool decimalCompare = false)
        {
            var sVal = await ExecuteScalarStringAsync(sqliteConn, sqliteSql);
            var dVal = await ExecuteScalarStringAsync(sqlConn, sqlServerSql);
            bool ok;
            if (decimalCompare)
            {
                var sd = decimal.Parse(sVal, CultureInfo.InvariantCulture);
                var dd = decimal.Parse(dVal, CultureInfo.InvariantCulture);
                ok = Math.Abs(sd - dd) < 0.0001m;
                sVal = sd.ToString("0.00", CultureInfo.InvariantCulture);
                dVal = dd.ToString("0.00", CultureInfo.InvariantCulture);
            }
            else
            {
                ok = string.Equals(sVal, dVal, StringComparison.Ordinal);
            }
            checks.Add((name, sVal, dVal, ok));
        }

        await AddScalarCheckAsync("Users non-empty StaffId count",
            "SELECT COUNT(*) FROM \"Users\" WHERE COALESCE(\"StaffId\", '') <> ''",
            "SELECT COUNT(*) FROM [dbo].[Users] WHERE [StaffId] <> N''");
        await AddScalarCheckAsync("Users non-empty Username count",
            "SELECT COUNT(*) FROM \"Users\" WHERE COALESCE(\"Username\", '') <> ''",
            "SELECT COUNT(*) FROM [dbo].[Users] WHERE [Username] <> N''");
        await AddScalarCheckAsync("Clients non-empty PCN count",
            "SELECT COUNT(*) FROM \"Clients\" WHERE COALESCE(\"Pcn\", '') <> ''",
            "SELECT COUNT(*) FROM [dbo].[Clients] WHERE [Pcn] <> N''");
        await AddScalarCheckAsync("IntakeForms non-empty IntakeCode count",
            "SELECT COUNT(*) FROM \"IntakeForms\" WHERE COALESCE(\"IntakeCode\", '') <> ''",
            "SELECT COUNT(*) FROM [dbo].[IntakeForms] WHERE [IntakeCode] <> N''");
        await AddScalarCheckAsync("Sum(FamilyMembers.Income)",
            "SELECT COALESCE(SUM(CAST(\"Income\" AS REAL)), 0) FROM \"FamilyMembers\"",
            "SELECT COALESCE(SUM([Income]), 0) FROM [dbo].[FamilyMembers]",
            decimalCompare: true);
        await AddScalarCheckAsync("Sum(IncomeSources.Amount)",
            "SELECT COALESCE(SUM(CAST(\"Amount\" AS REAL)), 0) FROM \"IncomeSources\"",
            "SELECT COALESCE(SUM([Amount]), 0) FROM [dbo].[IncomeSources]",
            decimalCompare: true);
        await AddScalarCheckAsync("Sum(Reports.TotalClients)",
            "SELECT COALESCE(SUM(\"TotalClients\"), 0) FROM \"Reports\"",
            "SELECT COALESCE(SUM([TotalClients]), 0) FROM [dbo].[Reports]");
        await AddScalarCheckAsync("Sum(Reports.ClosedCases)",
            "SELECT COALESCE(SUM(\"ClosedCases\"), 0) FROM \"Reports\"",
            "SELECT COALESCE(SUM([ClosedCases]), 0) FROM [dbo].[Reports]");
        await AddScalarCheckAsync("Sum(Reports.TotalServiceHours)",
            "SELECT COALESCE(SUM(\"TotalServiceHours\"), 0) FROM \"Reports\"",
            "SELECT COALESCE(SUM([TotalServiceHours]), 0) FROM [dbo].[Reports]",
            decimalCompare: true);
        await AddScalarCheckAsync("Admin password hash exact match",
            "SELECT COALESCE(\"PasswordHash\", '') FROM \"Users\" WHERE \"Email\" = 'admin@una.dswd.gov.ph'",
            "SELECT COALESCE([PasswordHash], N'') FROM [dbo].[Users] WHERE [Email] = N'admin@una.dswd.gov.ph'");
        await AddScalarCheckAsync("Sample IntakeForm Visit JSON equality (MIN Id)",
            "SELECT COALESCE(\"Visit\", '') FROM \"IntakeForms\" ORDER BY \"Id\" LIMIT 1",
            "SELECT TOP 1 COALESCE([Visit], N'') FROM [dbo].[IntakeForms] ORDER BY [Id]");

        var fkIssues = await CheckSqlConstraintsAsync(sqlConn, null);
        checks.Add(("SQL Server DBCC CHECKCONSTRAINTS violations", "0", fkIssues.Count.ToString(CultureInfo.InvariantCulture), fkIssues.Count == 0));

        foreach (var c in checks)
        {
            if (!c.Pass) allPassed = false;
            var srcDisplay = c.Name.Contains("hash", StringComparison.OrdinalIgnoreCase) ? "(64+ char hash)" :
                c.Src.Length > 48 ? c.Src[..48] + "..." : c.Src;
            var dstDisplay = c.Name.Contains("hash", StringComparison.OrdinalIgnoreCase) ? "(exact match)" :
                c.Dst.Length > 48 ? c.Dst[..48] + "..." : c.Dst;
            sb.AppendLine($"| {c.Name} | `{srcDisplay}` | `{dstDisplay}` | {(c.Pass ? "PASS" : "FAIL")} |");
        }

        if (fkIssues.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("### Constraint Violations");
            foreach (var issue in fkIssues) sb.AppendLine($"- {issue}");
        }

        sb.AppendLine();
        sb.AppendLine($"**OVERALL PARITY VERDICT:** {(allPassed ? "ALL CHECKS PASSED" : "PARITY FAILURE DETECTED")}");
        return (allPassed, sb.ToString());
    }

    private static UnaDbContext CreateSqlContext(string targetConn)
    {
        var builder = new DbContextOptionsBuilder<UnaDbContext>();
        builder.UseSqlServer(targetConn);
        return new UnaDbContext(builder.Options);
    }

    private static Dictionary<string, TableMeta> BuildValidatedEntityMap(IModel model)
    {
        var result = new Dictionary<string, TableMeta>(StringComparer.Ordinal);
        foreach (var entity in model.GetEntityTypes())
        {
            var tableName = entity.GetTableName()
                ?? throw new InvalidOperationException($"Entity {entity.Name} has no table name.");

            var pk = entity.FindPrimaryKey();
            var pkProp = pk?.Properties.Count == 1 ? pk.Properties[0] : null;
            var underlyingPk = pkProp is null ? null : (Nullable.GetUnderlyingType(pkProp.ClrType) ?? pkProp.ClrType);
            var hasIdentityPk = pkProp is not null
                && pkProp.ValueGenerated == ValueGenerated.OnAdd
                && (underlyingPk == typeof(int) || underlyingPk == typeof(long));
            var seqName = PrefixedIdCatalog.Tables.TryGetValue(tableName, out var spec)
                ? spec.SequenceName
                : null;
            var cols = new List<ColumnMeta>();

            foreach (var prop in entity.GetProperties())
            {
                var colName = prop.GetColumnName(StoreObjectIdentifier.Table(tableName, entity.GetSchema()))
                    ?? prop.Name;
                var providerType = prop.GetProviderClrType()
                    ?? prop.GetValueConverter()?.ProviderClrType
                    ?? prop.FindTypeMapping()?.Converter?.ProviderClrType
                    ?? prop.ClrType;
                var underlying = Nullable.GetUnderlyingType(providerType) ?? providerType;

                cols.Add(new ColumnMeta(
                    colName,
                    underlying,
                    prop.IsNullable,
                    prop.GetMaxLength(),
                    prop.GetColumnType(),
                    prop.IsUnicode() == false));
            }

            result[tableName] = new TableMeta(tableName, hasIdentityPk, seqName, pkProp?.GetColumnName(), cols);
        }

        var missing = CanonicalTableOrder.Where(t => !result.ContainsKey(t)).ToList();
        var extra = result.Keys.Where(t => !CanonicalTableOrder.Contains(t, StringComparer.Ordinal)).ToList();
        if (missing.Count > 0 || extra.Count > 0)
        {
            throw new InvalidOperationException(
                $"EF model tables diverge from migrator order. Missing=[{string.Join(",", missing)}], Extra=[{string.Join(",", extra)}]");
        }

        return result;
    }

    private static object? ConvertValue(object raw, ColumnMeta col, string tableName)
    {
        if (raw == DBNull.Value)
        {
            if (!col.IsNullable)
                throw new InvalidOperationException($"Null value encountered in non-nullable column {tableName}.{col.ColumnName}.");
            return DBNull.Value;
        }

        var t = col.TargetClrType;
        if (t == typeof(string))
        {
            var str = Convert.ToString(raw, CultureInfo.InvariantCulture) ?? string.Empty;
            if (col.MaxLength is > 0 && str.Length > col.MaxLength.Value)
            {
                throw new InvalidOperationException(
                    $"Value in {tableName}.{col.ColumnName} exceeds MaxLength({col.MaxLength.Value}) (actual {str.Length}).");
            }
            return str;
        }
        if (t == typeof(int)) return Convert.ToInt32(raw, CultureInfo.InvariantCulture);
        if (t == typeof(long)) return Convert.ToInt64(raw, CultureInfo.InvariantCulture);
        if (t == typeof(double)) return Convert.ToDouble(raw, CultureInfo.InvariantCulture);
        if (t == typeof(decimal)) return Convert.ToDecimal(raw, CultureInfo.InvariantCulture);
        if (t == typeof(bool))
        {
            return raw switch
            {
                bool b => b,
                long l => l != 0,
                int i => i != 0,
                _ => raw.ToString()?.Trim() is "1" or "true" or "True"
            };
        }
        if (t == typeof(DateTime))
        {
            var dt = raw is DateTime d
                ? d
                : DateTime.Parse(raw.ToString()!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
            return string.Equals(col.SqlTypeName, "date", StringComparison.OrdinalIgnoreCase) ? dt.Date : dt;
        }
        if (t == typeof(Guid))
        {
            return raw is Guid g ? g : Guid.Parse(raw.ToString()!);
        }
        if (t.IsEnum)
        {
            return Convert.ToInt32(raw, CultureInfo.InvariantCulture);
        }

        throw new NotSupportedException($"Unsupported column CLR type {t.FullName} on {tableName}.{col.ColumnName}.");
    }

    private static SqlParameter CreateSqlParameter(string name, object? value, ColumnMeta col)
    {
        var t = col.TargetClrType;
        var p = new SqlParameter(name, value ?? DBNull.Value);

        if (t == typeof(string))
        {
            p.SqlDbType = col.IsAnsi ? SqlDbType.VarChar : SqlDbType.NVarChar;
            p.Size = col.MaxLength is > 0 ? col.MaxLength.Value : -1;
        }
        else if (t == typeof(int) || t.IsEnum)
        {
            p.SqlDbType = SqlDbType.Int;
        }
        else if (t == typeof(long))
        {
            p.SqlDbType = SqlDbType.BigInt;
        }
        else if (t == typeof(double))
        {
            p.SqlDbType = SqlDbType.Float;
        }
        else if (t == typeof(decimal))
        {
            p.SqlDbType = SqlDbType.Decimal;
            p.Precision = 18;
            p.Scale = 2;
        }
        else if (t == typeof(bool))
        {
            p.SqlDbType = SqlDbType.Bit;
        }
        else if (t == typeof(DateTime))
        {
            p.SqlDbType = string.Equals(col.SqlTypeName, "date", StringComparison.OrdinalIgnoreCase)
                ? SqlDbType.Date
                : SqlDbType.DateTime2;
        }
        else if (t == typeof(Guid))
        {
            p.SqlDbType = SqlDbType.UniqueIdentifier;
        }

        return p;
    }

    private static async Task EnsureSqliteIntegrityAsync(SqliteConnection sqliteConn)
    {
        var integrity = await ExecuteScalarStringAsync(sqliteConn, "PRAGMA integrity_check;");
        if (!string.Equals(integrity, "ok", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Source SQLite failed integrity_check: {integrity}");

        await using var fkCmd = sqliteConn.CreateCommand();
        fkCmd.CommandText = "PRAGMA foreign_key_check;";
        await using var reader = await fkCmd.ExecuteReaderAsync();
        if (await reader.ReadAsync())
            throw new InvalidOperationException("Source SQLite contains foreign key violations.");
    }

    private static async Task<HashSet<string>> GetSqliteColumnsAsync(SqliteConnection sqliteConn, string tableName)
    {
        var cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var cmd = sqliteConn.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info(\"{tableName}\");";
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            cols.Add(reader.GetString(1));
        }
        return cols;
    }

    private static async Task<long> GetSqliteCountAsync(SqliteConnection conn, string table)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM \"{table}\"";
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }

    private static async Task<long> GetSqliteMaxIdAsync(SqliteConnection conn, string table, string pkCol)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT COALESCE(MAX(\"{pkCol}\"), 0) FROM \"{table}\"";
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }

    private static async Task<long> GetSqlServerCountAsync(SqlConnection conn, SqlTransaction? tx, string table)
    {
        await using var cmd = new SqlCommand($"SELECT COUNT_BIG(*) FROM [dbo].[{table}]", conn, tx);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }

    private static async Task<long> GetSqlServerMaxIntIdAsync(SqlConnection conn, SqlTransaction? tx, string table, string pkCol)
    {
        await using var cmd = new SqlCommand($"SELECT COALESCE(MAX([{pkCol}]), 0) FROM [dbo].[{table}]", conn, tx);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }

    private static async Task<long> GetSqliteMaxPrefixedNumberAsync(SqliteConnection conn, string table, string pkCol, string prefix)
    {
        var max = 0L;
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT \"{pkCol}\" FROM \"{table}\"";
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            var id = r.IsDBNull(0) ? "" : r.GetString(0);
            if (PrefixedIdRules.TryParseNumber(prefix, id, out var n) && n > max)
                max = n;
        }
        return max;
    }

    private static async Task<long> GetSqlServerMaxPrefixedNumberAsync(SqlConnection conn, SqlTransaction? tx, string table, string pkCol, string prefix)
    {
        var max = 0L;
        await using var cmd = new SqlCommand($"SELECT [{pkCol}] FROM [dbo].[{table}]", conn, tx);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            var id = r.IsDBNull(0) ? "" : r.GetString(0);
            if (PrefixedIdRules.TryParseNumber(prefix, id, out var n) && n > max)
                max = n;
        }
        return max;
    }

    private static async Task<long?> GetSqlServerSequenceCurrentAsync(SqlConnection conn, string sequenceName)
    {
        await using var cmd = new SqlCommand(
            $"SELECT CAST(current_value AS bigint) FROM sys.sequences WHERE name = N'{sequenceName}' AND SCHEMA_NAME(schema_id) = N'dbo';",
            conn);
        var val = await cmd.ExecuteScalarAsync();
        return val is null || val == DBNull.Value ? null : Convert.ToInt64(val, CultureInfo.InvariantCulture);
    }

    private static async Task<long?> GetSqlServerIdentCurrentAsync(SqlConnection conn, string table)
    {
        await using var cmd = new SqlCommand($"SELECT IDENT_CURRENT('dbo.{table}')", conn);
        var val = await cmd.ExecuteScalarAsync();
        return val is null || val == DBNull.Value ? null : Convert.ToInt64(val, CultureInfo.InvariantCulture);
    }

    private static async Task<List<string>> CheckSqlConstraintsAsync(SqlConnection conn, SqlTransaction? tx)
    {
        var issues = new List<string>();
        await using var cmd = new SqlCommand("DBCC CHECKCONSTRAINTS WITH ALL_CONSTRAINTS;", conn, tx);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            issues.Add($"{reader[0]}.{reader[1]}: {reader[2]}");
        }
        return issues;
    }

    private static async Task ExecuteNonQueryAsync(SqlConnection conn, SqlTransaction tx, string sql)
    {
        await using var cmd = new SqlCommand(sql, conn, tx);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<string> ExecuteScalarStringAsync(SqliteConnection conn, string sql)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        var val = await cmd.ExecuteScalarAsync();
        return val is null || val == DBNull.Value ? string.Empty : Convert.ToString(val, CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private static async Task<string> ExecuteScalarStringAsync(SqlConnection conn, string sql)
    {
        await using var cmd = new SqlCommand(sql, conn);
        var val = await cmd.ExecuteScalarAsync();
        return val is null || val == DBNull.Value ? string.Empty : Convert.ToString(val, CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private static async Task WriteReportIfRequestedAsync(string? path, string content)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(path, content, Encoding.UTF8);
    }

    private static CliOptions ParseArgs(string[] args)
    {
        string? source = null;
        string? target = null;
        string? report = null;
        var verifyOnly = false;
        var initOnly = false;
        var help = false;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--source":
                case "-s":
                    if (i + 1 < args.Length) source = args[++i];
                    break;
                case "--target":
                case "-t":
                    if (i + 1 < args.Length) target = args[++i];
                    break;
                case "--report":
                case "-r":
                    if (i + 1 < args.Length) report = args[++i];
                    break;
                case "--verify-only":
                    verifyOnly = true;
                    break;
                case "--init-only":
                    initOnly = true;
                    break;
                case "--help":
                case "-h":
                    help = true;
                    break;
            }
        }

        if (string.IsNullOrWhiteSpace(target))
        {
            var resolved = UnaConnectionResolver.Resolve(AppContext.BaseDirectory, null, "UnaDatabase");
            if (resolved.Provider != UnaDatabaseProvider.SqlServer)
            {
                throw new InvalidOperationException("Resolved connection is not SQL Server. Supply --target explicitly.");
            }
            target = resolved.ConnectionString;
        }

        return new CliOptions(source, target, report, verifyOnly, initOnly, help);
    }

    private static void PrintHelp()
    {
        Console.WriteLine("UnaDbMigrator — Controlled SQLite -> SQL Server Migration & Parity Utility");
        Console.WriteLine("Usage:");
        Console.WriteLine("  UnaDbMigrator --source <sqlite-path> [--target <sqlserver-conn>] [--report <md-path>]");
        Console.WriteLine("  UnaDbMigrator --verify-only --source <sqlite-path> [--target <sqlserver-conn>] [--report <md-path>]");
        Console.WriteLine("  UnaDbMigrator --init-only [--target <sqlserver-conn>]");
    }

    private sealed record CliOptions(
        string? SourceSqlitePath,
        string TargetConnection,
        string? ReportPath,
        bool VerifyOnly,
        bool InitOnly,
        bool ShowHelp);

    private sealed record ColumnMeta(
        string ColumnName,
        Type TargetClrType,
        bool IsNullable,
        int? MaxLength,
        string? SqlTypeName,
        bool IsAnsi);

    private sealed record TableMeta(
        string TableName,
        bool HasIdentityPk,
        string? SequenceName,
        string? PkColumnName,
        List<ColumnMeta> Columns);
}
