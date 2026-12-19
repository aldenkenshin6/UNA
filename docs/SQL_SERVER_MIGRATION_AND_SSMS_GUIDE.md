# UNA Microsoft SQL Server Migration & SSMS Operations Guide

## 1. Environment & Configuration Summary

The UNA (`Unified Network for Assistance`) `.NET MAUI Blazor Hybrid` desktop application now defaults to **Microsoft SQL Server** (`UNA_DB`) using Entity Framework Core (`Microsoft.EntityFrameworkCore.SqlServer` `10.0.9`).

| Target Purpose | Default Database | Configuration Source |
|---|---|---|
| Primary Application | `UNA_DB` | `appsettings.json` (`ConnectionStrings:UnaDatabase`), `appsettings.Local.json` (git-ignored), or `UNA_DB_CONNECTION` / `ConnectionStrings__UnaDatabase` |
| Isolated Demo Session | `UNA_Demo_DB` | `appsettings.json` (`ConnectionStrings:UnaDemoDatabase`), `UNA_DEMO_DB_CONNECTION`, or `scripts/launch-una-demo.ps1` |
| Automated SQL Server Tests | `UNA_Test_*` (ephemeral per test) | `appsettings.json` (`ConnectionStrings:UnaTestDatabase`) or `UNA_TEST_DB_CONNECTION` |
| Legacy SQLite Source / Rollback | `una_cbss.db` | Preserved untouched; rollback via `appsettings.Local.json` or `UNA_DB_PATH` |

Default local development `appsettings.json` uses **Windows Authentication** against local SQL Server Express (`.\SQLEXPRESS`):

```json
{
  "Database": {
    "Provider": "SqlServer"
  },
  "ConnectionStrings": {
    "UnaDatabase": "Server=.\\SQLEXPRESS;Database=UNA_DB;Trusted_Connection=True;Encrypt=True;TrustServerCertificate=True;MultipleActiveResultSets=True",
    "UnaDemoDatabase": "Server=.\\SQLEXPRESS;Database=UNA_Demo_DB;Trusted_Connection=True;Encrypt=True;TrustServerCertificate=True;MultipleActiveResultSets=True",
    "UnaTestDatabase": "Server=.\\SQLEXPRESS;Database=UNA_Test_DB;Trusted_Connection=True;Encrypt=True;TrustServerCertificate=True;MultipleActiveResultSets=True"
  }
}
```

### Security & Credential Handling

- **Zero hardcoded credentials:** No SQL passwords or keys are stored in source code or tracked configuration files.
- **`appsettings.Local.json` is git-ignored** (`.gitignore`) for machine-specific connection strings or SQL Authentication overrides during deployment.
- **Sanitized diagnostics:** `UnaConnectionResolver.SanitizeConnectionString` and `UnaConnectionResolver.MaskSafeTarget` redact `Password` / `Pwd` fields before writing any console output or diagnostic text.
- **Audit isolation:** `AuditEntries` records domain events without SQL connection strings or secrets.

### Optional Least-Privilege SQL Authentication Login (Non-`sa`)

For environments that do not use Windows Authentication, provision a least-privilege application account instead of `sa`:

```sql
USE [master];
GO
CREATE LOGIN [una_app_user] WITH PASSWORD = N'<STRONG_UNIQUE_PASSWORD>', CHECK_POLICY = ON, CHECK_EXPIRATION = ON;
GO
USE [UNA_DB];
GO
CREATE USER [una_app_user] FOR LOGIN [una_app_user];
ALTER ROLE [db_datareader] ADD MEMBER [una_app_user];
ALTER ROLE [db_datawriter] ADD MEMBER [una_app_user];
GO
```

*(Grant `db_ddladmin` temporarily only while running first-time schema setup or EF Core migrations.)*

---

## 2. Connecting & Inspecting `UNA_DB` in SSMS

1. Open **SQL Server Management Studio (SSMS)**.
2. In **Connect to Server**:
   - **Server type:** `Database Engine`
   - **Server name:** `.\SQLEXPRESS` *(or `(local)\SQLEXPRESS`)*
   - **Authentication:** `Windows Authentication`
   - **Encryption / Certificate:** Check **Trust server certificate** if prompted on local development instances.
3. Click **Connect**.
4. Expand **Databases** → **`UNA_DB`** → **Tables** to view the **16 application tables** (`Roles`, `Users`, `SectorAssignments`, `Clients`, `Documents`, `IntakeForms`, `FamilyMembers`, `IncomeSources`, `Communications`, `Referrals`, `CaseStatusHistory`, `Reports`, `ReportClients`, `MlModelArtifacts`, `AnalyticsPredictions`, `AuditEntries`) plus `[dbo].[__EFMigrationsHistory]`, and expand **Programmability** → **Sequences** to inspect the 16 `dbo.Seq_*` ID sequence generators.
5. To deploy on a brand-new SQL Server instance in SSMS:
   - Open [`docs/sql/UNA_DB_SSMS_CreateSchema.sql`](sql/UNA_DB_SSMS_CreateSchema.sql) and press **Execute (`F5`)**.
   - To upgrade an existing pre-Req123 populated `UNA_DB` in-place safely, follow [`docs/sql/UNA_DB_Upgrade_Req123.sql`](sql/UNA_DB_Upgrade_Req123.sql) after creating a full backup and rehearsing on a restored copy.

### Quick SSMS Verification Queries

```sql
USE [UNA_DB];
GO

-- 1. Confirm applied EF Core migrations
SELECT [MigrationId], [ProductVersion] FROM [dbo].[__EFMigrationsHistory];

-- 2. Verify physical row counts across all 16 UNA tables
SELECT
    t.[name] AS TableName,
    SUM(p.[rows]) AS [RowCount]
FROM sys.tables AS t
INNER JOIN sys.partitions AS p ON t.[object_id] = p.[object_id]
WHERE t.[is_ms_shipped] = 0
  AND t.[name] <> N'__EFMigrationsHistory'
  AND p.[index_id] IN (0, 1)
GROUP BY t.[name]
ORDER BY t.[name];

-- 3. Verify all 16 sequences and 24 NO_ACTION foreign keys
SELECT [name], CAST([current_value] AS bigint) AS NextOrCurrentSeq
FROM sys.sequences WHERE [schema_id] = SCHEMA_ID(N'dbo') ORDER BY [name];

DBCC CHECKCONSTRAINTS WITH ALL_CONSTRAINTS;
```

---

## 3. SQL Server Schema, Security & Entity Relationship Reference

All 16 entity tables use monotonic uppercase-prefixed `VARCHAR(32)` primary keys allocated atomically by SQL Server `SEQUENCE` objects (`dbo.Seq_<Table>`) and configure `DeleteBehavior.Restrict` (`ON DELETE NO ACTION`) on all 24 foreign keys to prevent cascading history/audit loss and avoid SQL Server multiple-cascade-path cycles.

| Table | Prefix & Sequence | Primary Key | Foreign Keys (`ON DELETE NO ACTION`) | Key SQL Server Types, Auth & Constraints |
|---|---|---|---|---|
| `Roles` | `R` (`Seq_Roles`) | `RoleId` (`varchar(32)`) | — | Seeded: `R00001` (`Administrator`), `R00002` (`Focal Person`); unique `RoleName` (`nvarchar(50)`) |
| `Users` | `U` (`Seq_Users`) | `Id` (`varchar(32)`) | `RoleId` → `Roles(RoleId)` | `PasswordHash` (`nvarchar(255) NOT NULL`, BCrypt WF=12; max 72 UTF-8 bytes; legacy PBKDF2 auto-upgrades on login); unique `Email`, filtered unique `StaffId`/`Username`; redundant `Role` column removed |
| `SectorAssignments` | `SA` (`Seq_SectorAssignments`) | `Id` (`varchar(32)`) | `UserId` → `Users`, `AssignedById` → `Users` | Indexed `(UserId, IsCurrent)`, `AssignedById`; `datetime2`, `bit` |
| `Clients` | `C` (`Seq_Clients`) | `Id` (`varchar(32)`) | `AssignedFocalPersonId` → `Users` | Filtered unique `Pcn` (`WHERE [Pcn] <> N''`); `date` DOB/Dates; `float` `ServiceHours` |
| `Documents` | `D` (`Seq_Documents`) | `Id` (`varchar(32)`) | `ClientId` → `Clients` | `bit` `IsComplete`, `datetime2` `UpdatedAt` |
| `IntakeForms` | `IF` (`Seq_IntakeForms`) | `Id` (`varchar(32)`) | `ClientId` → `Clients`, `ReviewedById` → `Users` (null), `EncodedByUserId` → `Users` (null) | Filtered unique `IntakeCode` (`WHERE [IntakeCode] <> N''`); 18 JSON columns (`nvarchar(max)`) |
| `FamilyMembers` | `FM` (`Seq_FamilyMembers`) | `Id` (`varchar(32)`) | `IntakeFormId` → `IntakeForms` | `decimal(18,2)` `Income` |
| `IncomeSources` | `IS` (`Seq_IncomeSources`) | `Id` (`varchar(32)`) | `IntakeFormId` → `IntakeForms` | `decimal(18,2)` `Amount` |
| `Communications` | `COM` (`Seq_Communications`) | `Id` (`varchar(32)`) | `ClientId` → `Clients`, `RecordedById` → `Users` | `date` `Date`, `datetime2` `CreatedAt` |
| `Referrals` | `RF` (`Seq_Referrals`) | `Id` (`varchar(32)`) | `ClientId` → `Clients`, `IntakeFormId` → `IntakeForms` (null), `CreatedById` → `Users` | `date` `ReferralDate`, `datetime2` `CreatedAt` |
| `CaseStatusHistory` | `CSH` (`Seq_CaseStatusHistory`) | `Id` (`varchar(32)`) | `ClientId` → `Clients`, `ChangedById` → `Users` | `nvarchar(50)` `FromStatus`/`ToStatus`, `datetime2` `ChangedAt` |
| `Reports` | `RP` (`Seq_Reports`) | `Id` (`varchar(32)`) | `FocalPersonId` → `Users`, `ApprovedById` → `Users` (null) | Unique `(FocalPersonId, Period)`, `float` `TotalServiceHours` |
| `ReportClients` | `RC` (`Seq_ReportClients`) | `Id` (`varchar(32)`) | `ReportId` → `Reports`, `SourceClientId` → `Clients` | Unique `(ReportId, SourceClientId)`; `date` `RegisteredDate`, `float` `ServiceHours` |
| `MlModelArtifacts` | `MMA` (`Seq_MlModelArtifacts`) | `Id` (`varchar(32)`) | `TrainedByUserId` → `Users` (null) | Indexed `(ModelKey, IsActive)`, `nvarchar(max)` payload/metrics JSON |
| `AnalyticsPredictions` | `AP` (`Seq_AnalyticsPredictions`) | `Id` (`varchar(32)`) | `ModelArtifactId` → `MlModelArtifacts`, `GeneratedByUserId` → `Users` (null) | `datetime2` `PredictedAtUtc`, `nvarchar(max)` `OutputSummaryJson` |
| `AuditEntries` | `AU` (`Seq_AuditEntries`) | `Id` (`varchar(32)`) | *(None by design — logs survive user/case state changes)* | Nullable `UserId` (`varchar(32)`), `ClientId` (`varchar(32)`); indexed `(EntityType, EntityId)`, `Timestamp` |

- **Password Security & Benchmark Summary:** `BcryptPasswordHasher` (`BCrypt.Net-Next` `4.2.0`) uses work factor **12** (~`227.4 ms` avg hash, ~`224.9 ms` avg verify over 5 iterations on this machine), unique automatic salts, explicit rejection of >72 UTF-8 byte inputs, double-hash prevention, transparent post-login upgrade of valid legacy PBKDF2 hashes, and administrator-reset rejection for unsupported credential formats. See [`docs/REQ123_MIGRATION_REPORT.md`](REQ123_MIGRATION_REPORT.md).

---

## 4. Data Migration Utility (`Tools/UnaDbMigrator`)

`UnaDbMigrator` transfers prefixed SQLite databases into SQL Server inside a single `SqlTransaction` in topological FK order, advances all 16 SQL Server `dbo.Seq_*` sequences above existing `MAX` IDs (`ALTER SEQUENCE [dbo].[Seq_<Table>] RESTART WITH ...`), handles `Roles` idempotently, and validates parity across row counts, sequence floors, unique identifiers, financial sums (`FamilyMembers.Income`, `IncomeSources.Amount`, `Reports.*`), JSON payloads, password hashes, and `DBCC CHECKCONSTRAINTS`.

- **Refuses duplicate imports:** If any target table is non-empty, `UnaDbMigrator` exits cleanly with code `2` (`ABORTED (Idempotent Guard)`) without altering target data.
- **Usage:**
  - Initialize schema only: `UnaDbMigrator --init-only`
  - Migrate SQLite → SQL Server: `UnaDbMigrator --source "<sqlite-path>" --report "docs\MIGRATION_PARITY_REPORT.md"`
  - Re-verify parity read-only: `UnaDbMigrator --verify-only --source "<sqlite-path>"`
- Full verified parity output for the migrated live backup is recorded in [`docs/MIGRATION_PARITY_REPORT.md`](MIGRATION_PARITY_REPORT.md).

---

## 5. Backup & Restore Instructions

### T-SQL Full Backup

```sql
BACKUP DATABASE [UNA_DB]
TO DISK = N'C:\SQLBackups\UNA_DB_Full.bak'
WITH FORMAT, INIT, NAME = N'UNA_DB-Full Database Backup', STATS = 10;
GO
```

### T-SQL Restore

```sql
USE [master];
GO
ALTER DATABASE [UNA_DB] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
RESTORE DATABASE [UNA_DB]
FROM DISK = N'C:\SQLBackups\UNA_DB_Full.bak'
WITH REPLACE, RECOVERY, STATS = 10;
ALTER DATABASE [UNA_DB] SET MULTI_USER;
GO
```

### SSMS GUI

- **Backup:** Right-click **`UNA_DB`** → **Tasks** → **Back Up...** → select **Full** backup type → choose destination `.bak` path → **OK**.
- **Restore:** Right-click **Databases** → **Restore Database...** → choose **Device** → select `.bak` file → under **Options**, enable **Overwrite the existing database (WITH REPLACE)** only when intentionally restoring → **OK**.

---

## 6. Safe Rollback Procedure to SQLite

The original SQLite prototype file and verified pre-migration backup remain untouched:
- Live original SQLite file: `%LOCALAPPDATA%\User Name\com.companyname.unafinal\Data\una_cbss.db`
- Pre-migration verified backup: `%LOCALAPPDATA%\User Name\com.companyname.unafinal\Backups\una_cbss_pre_sqlserver_backup_20261219_171238.db`

To switch the desktop application back to SQLite without code changes:
1. Create or update git-ignored `appsettings.Local.json` next to `UNAFinal.exe` (or repo root during debug runs):
   ```json
   {
     "Database": {
       "Provider": "Sqlite"
     }
   }
   ```
   *(Alternatively, set environment variable `UNA_DB_PATH` to the exact `.db` file path.)*
2. Restart `UNAFinal.exe`. `Core/Data/DatabaseIntegrityMigrator.cs` and SQLite `EnsureCreatedAsync` remain intact for SQLite execution.

---

## 7. Multi-Computer Production Architecture Recommendation

Connecting multiple workstation `.NET MAUI Blazor Hybrid` desktop apps directly over a LAN to Microsoft SQL Server works for prototype testing on a single machine or trusted local network, **but is not recommended for multi-computer DSWD production deployment** because:
1. Every workstation would otherwise require SQL Server network credentials or domain database permissions directly against all tables.
2. Direct DB clients bypass centralized rate limiting, API gateway auditing, and TLS-terminated REST/gRPC boundary controls.
3. Long-lived desktop client connections reduce SQL Server connection-pool efficiency across dozens of stations.

**Recommended production topology:** Place an **ASP.NET Core Web API** application tier on the server beside `UNA_DB` (authenticating users via short-lived JWT/session tokens and enforcing role/privacy rules server-side), and update UNA desktop clients to call the authenticated HTTPS API rather than opening direct port `1433` SQL connections.
