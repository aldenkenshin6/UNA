# UNA Req 1–3 Database Restructuring & Migration Verification Report

**Executed:** 2026-12-19  
**Instance:** `.\SQLEXPRESS` (`Microsoft SQL Server` `17.0.1000.7`)  
**Primary Database:** `UNA_DB`  
**Demo Database:** `UNA_Demo_DB` (recreated cleanly from updated schema & seeder)  
**Pre-Migration Verified Backup:** `C:\SQLBackups\UNA_DB_pre_req123_backup_20261219.bak` (1,378 pages, verified via `RESTORE VERIFYONLY`)

---

## 1. Migration Scope & Strategy

1. **BCrypt Password Hashing (`BCrypt.Net-Next` `4.2.0`, Work Factor 12):**
   - `Users.PasswordHash` standardized to `NVARCHAR(255) NOT NULL` (`MAX(LEN)` in live `UNA_DB` pre-migration was `76` characters).
   - Existing valid UNA legacy PBKDF2-SHA256 hashes (`100000.<salt>.<hash>`) were **preserved untouched** without double-hashing and automatically upgrade to BCrypt WF=12 on each user's next successful authentication via `AuthService.LoginAsync`.
2. **Prefixed Alphanumeric Primary & Foreign Keys (`VARCHAR(32)` + 16 SQL Server `SEQUENCE` Objects):**
   - Replaced all 16 table PKs (`15` integer `IDENTITY` + `AuditEntries` `uniqueidentifier`) and referencing FKs with `VARCHAR(32)` prefixed IDs backed by atomic `[dbo].[Seq_<Table>]` SQL Server sequences.
   - Normalized legacy numeric JSON `"LinkedFromVisitId"` references inside `IntakeForms.Visit` (e.g., `100` → `"IF00100"`) and added `PrefixedVisitIdJsonConverter` for deserialization safety.
   - Enforced composite uniqueness `[IX_ReportClients_ReportId_SourceClientId]` on `dbo.ReportClients` alongside surrogate PK `RCxxxxx`.
3. **Dedicated `dbo.Roles` Table & Normalized `Users.RoleId`:**
   - Created `dbo.Roles` (`RoleId VARCHAR(32) PK`, `RoleName NVARCHAR(50) UNIQUE`, `Description NVARCHAR(255)`, `CreatedAt DATETIME2`) and idempotently seeded `R00001` (`Administrator`) and `R00002` (`Focal Person`).
   - Added `Users.RoleId VARCHAR(32) NOT NULL` FK (`ON DELETE NO ACTION`), mapped all 6 existing accounts accurately after strict role validation, and dropped the redundant persisted `Users.Role` column.

---

## 2. Isolated Rehearsal & Rollback Verification (`UNA_DB_Rehearsal`)

1. Restored `C:\SQLBackups\UNA_DB_pre_req123_backup_20261219.bak` into isolated `UNA_DB_Rehearsal` (`WITH MOVE`).
2. Rehearsed `docs\sql\UNA_DB_Upgrade_Req123.sql`; identified two real operational edge cases in rehearsal before touching live `UNA_DB`:
   - `sqlcmd` without `-I` defaults `QUOTED_IDENTIFIER OFF`, blocking filtered index creation → resolved by adding explicit `SET QUOTED_IDENTIFIER ON; SET ANSI_NULLS ON;` at script entry and EF migration batch headers.
   - Pre-upgrade `IntakeForms.Visit` JSON contained numeric `"LinkedFromVisitId"` values → resolved in both SQL upgrade JSON mapping (`JSON_MODIFY`) and C# `PrefixedVisitIdJsonConverter`.
3. Verified **rollback & re-upgrade** via `RESTORE DATABASE [UNA_DB_Rehearsal] ... WITH REPLACE` (0.023s), re-ran `UNA_DB_Upgrade_Req123.sql`, tested idempotent second execution (`Migration 20261219110021_BCryptRolesAndPrefixedKeys is already applied. Skipping.`), verified `UnaDemoPrep.dll --verify-only` (`ForeignKeyErrors=0`), and dropped `UNA_DB_Rehearsal` cleanly after live migration.
4. Verified `docs\sql\UNA_DB_SSMS_CreateSchema.sql` idempotently from scratch (2 runs) on isolated scratch DB `UNA_Test_SSMS` (dropped afterward).

---

## 3. Live `UNA_DB` Pre/Post Parity & Old-to-New Mapping Summary

### 3.1 Table Row Counts, Prefixed Ranges & Next Sequence Values

| Table | Prefix | Sequence (`dbo.Seq_*`) | Mapped Rows | First New ID | Last New ID |
|---|---|---|---:|---|---|
| `Roles` | `R` | `Seq_Roles` (starts at `3`) | 2 | `R00001` | `R00002` |
| `Users` | `U` | `Seq_Users` | 6 | `U00001` | `U00006` |
| `SectorAssignments` | `SA` | `Seq_SectorAssignments` | 7 | `SA00001` | `SA00007` |
| `Clients` | `C` | `Seq_Clients` | 102 | `C00001` | `C00102` |
| `Documents` | `D` | `Seq_Documents` | 510 | `D00001` | `D00510` |
| `IntakeForms` | `IF` | `Seq_IntakeForms` | 117 | `IF00001` | `IF00117` |
| `FamilyMembers` | `FM` | `Seq_FamilyMembers` | 152 | `FM00001` | `FM00156` |
| `IncomeSources` | `IS` | `Seq_IncomeSources` | 76 | `IS00001` | `IS00078` |
| `Communications` | `COM` | `Seq_Communications` | 163 | `COM00001` | `COM00163` |
| `Referrals` | `RF` | `Seq_Referrals` | 73 | `RF00001` | `RF00073` |
| `CaseStatusHistory` | `CSH` | `Seq_CaseStatusHistory` | 395 | `CSH00001` | `CSH00395` |
| `Reports` | `RP` | `Seq_Reports` | 25 | `RP00001` | `RP00025` |
| `ReportClients` | `RC` | `Seq_ReportClients` | 70 | `RC00001` | `RC00070` |
| `MlModelArtifacts` | `MMA` | `Seq_MlModelArtifacts` | 1 | `MMA00001` | `MMA00001` |
| `AnalyticsPredictions` | `AP` | `Seq_AnalyticsPredictions` | 1 | `AP00001` | `AP00001` |
| `AuditEntries` | `AU` | `Seq_AuditEntries` | 823 | `AU00001` | `AU00823` |

### 3.2 User Account Old-to-New Mapping & Legacy Hash Preservation (`UNA_DB`)

*(Password hashes omitted intentionally for security.)*

| Old `Id` | New `Id` | `StaffId` | `Username` | `RoleId` | `RoleName` | Legacy Hash State |
|---:|---|---|---|---|---|---|
| `1` | `U00001` | `STF-0001` | `admin` | `R00001` | `Administrator` | 76-char PBKDF2 (`100000.`); upgrades to BCrypt WF=12 on next login |
| `2` | `U00002` | `STF-0002` | `r.santos` | `R00002` | `Focal Person` | 76-char PBKDF2 (`100000.`); upgrades to BCrypt WF=12 on next login |
| `3` | `U00003` | `STF-0003` | `m.villanueva` | `R00002` | `Focal Person` | 76-char PBKDF2 (`100000.`); upgrades to BCrypt WF=12 on next login |
| `4` | `U00004` | `STF-0004` | `j.aquino` | `R00002` | `Focal Person` | 76-char PBKDF2 (`100000.`); upgrades to BCrypt WF=12 on next login |
| `5` | `U00005` | `STF-0005` | `a.delacruz` | `R00002` | `Focal Person` | 76-char PBKDF2 (`100000.`); upgrades to BCrypt WF=12 on next login |
| `6` | `U00006` | `STF-0006` | `r.bautista` | `R00002` | `Focal Person` | 76-char PBKDF2 (`100000.`); upgrades to BCrypt WF=12 on next login |

### 3.3 Scalar & Financial Totals Reconciliation (`UNA_DB`)

| Metric | Pre-Migration | Post-Migration | Status |
|---|---:|---:|---|
| `Users` count | `6` | `6` | PASS |
| `Clients` count | `102` | `102` | PASS |
| `IntakeForms` count | `117` | `117` | PASS |
| `Referrals` count | `73` | `73` | PASS |
| `Documents` count | `510` | `510` | PASS |
| `AuditEntries` count | `823` | `823` | PASS |
| `SUM(FamilyMembers.Income)` | `735000.00` | `735000.00` | PASS |
| `SUM(IncomeSources.Amount)` | `735000.00` | `735000.00` | PASS |
| `SUM(Reports.TotalServiceHours)` | `519.0` | `519.0` | PASS |
| Active Foreign Keys (`NO_ACTION`) | `21` | `24` | PASS |
| Sequence Objects (`dbo.Seq_*`) | `0` | `16` | PASS |
| `DBCC CHECKCONSTRAINTS` violations | `0` | `0` | PASS |
| Applied EF Core Migrations | `20261219092716_InitialSqlServer` | `+ 20261219110021_BCryptRolesAndPrefixedKeys` | PASS |

---

## 4. Refreshed Isolated Demo Database (`UNA_Demo_DB`)

- `Tools\UnaDemoPrep\bin\Debug\net10.0\UnaDemoPrep.dll` recreated `UNA_Demo_DB` cleanly on `.\SQLEXPRESS` (`Users=6` with freshly salted BCrypt WF=12 hashes, `Clients=98`, `Intakes=102`, `Referrals=75`, `Reports=25`, `Integrity=ok`, `ForeignKeyErrors=0`).

---

## 5. Measured BCrypt Work Factor 12 Benchmark (`.NET 10.0`, 5 Iterations Post-Warmup)

| Metric | Min (ms) | Average (ms) | Max (ms) | Format Prefix |
|---|---:|---:|---:|---|
| `BCryptPasswordHasher.Hash(...)` (WF=12) | `221.2` | `227.4` | `233.3` | `$2a$12$` |
| `BCryptPasswordHasher.Verify(...)` (WF=12) | `220.4` | `224.9` | `229.7` | `$2a$12$` |

---

## 6. Post-Migration Backup & Final Automated Verification

- **Verified Post-Migration Backup:** `C:\SQLBackups\UNA_DB_post_req123_backup_20261219.bak` (1,618 pages, verified via `RESTORE VERIFYONLY` → `The backup set on file 1 is valid.`).
- **Final SQL Server Instances Cleanliness (`.\SQLEXPRESS`):** Only `UNA_DB` (`ONLINE`) and `UNA_Demo_DB` (`ONLINE`) exist for UNA; all temporary rehearsal/test databases (`UNA_DB_Rehearsal`, `UNA_Test_*`) removed cleanly.
- **Full Clean Builds (0 Warnings, 0 Errors):**
  - `Core\UNAFinal.Core.csproj` (`net10.0`)
  - `Tools\UnaDbMigrator\UnaDbMigrator.csproj` (`net10.0`, rebuilt after final edit)
  - `Tools\UnaDemoPrep\UnaDemoPrep.csproj` (`net10.0`)
  - `Tests\UNAFinal.Tests.csproj` (`net10.0`)
  - `UNAFinal.csproj` (`net10.0-windows10.0.19041.0`)
- **Complete Automated Test Suite (`dotnet test Tests\UNAFinal.Tests.csproj --no-build --nologo`):**
  - **Passed: `104` | Failed: `0` | Skipped: `0` | Total: `104`** (Duration: `1m 31s`), covering all existing SQLite workflow/privacy/analytics suites plus SQLite + live SQL Server tests for BCrypt WF=12, 72 UTF-8 byte checks, double-hash rejection, transparent legacy PBKDF2 upgrade on login, unsupported format rejection, `dbo.Roles` seed & protection, prefixed alphanumeric IDs across all 16 tables, sequence monotonicity under concurrent load (`Task.WhenAll`), deleted-ID non-reuse, PK immutability, `ReportClients` composite uniqueness, and SQLite-to-SQL Server parity migration.
