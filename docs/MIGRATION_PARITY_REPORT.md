# UNA SQLite-to-SQL Server Data Transfer Log
- Executed UTC: 2026-12-19 09:30:58 UTC
- Source SQLite: `una_cbss_pre_sqlserver_backup_20261219_171238.db`
- Target SQL Server: `server=.\SQLEXPRESS;database=UNA_DB;trusted_connection=True;encrypt=True;trustservercertificate=True;multipleactiveresultsets=True`

- `Users`: transferred **6** row(s) (identity preserved=True)
- `SectorAssignments`: transferred **7** row(s) (identity preserved=True)
- `Clients`: transferred **102** row(s) (identity preserved=True)
- `Documents`: transferred **510** row(s) (identity preserved=True)
- `IntakeForms`: transferred **117** row(s) (identity preserved=True)
- `FamilyMembers`: transferred **152** row(s) (identity preserved=True)
- `IncomeSources`: transferred **76** row(s) (identity preserved=True)
- `Communications`: transferred **163** row(s) (identity preserved=True)
- `Referrals`: transferred **73** row(s) (identity preserved=True)
- `CaseStatusHistory`: transferred **395** row(s) (identity preserved=True)
- `Reports`: transferred **25** row(s) (identity preserved=True)
- `ReportClients`: transferred **70** row(s) (identity preserved=True)
- `MlModelArtifacts`: transferred **1** row(s) (identity preserved=True)
- `AnalyticsPredictions`: transferred **1** row(s) (identity preserved=True)
- `AuditEntries`: transferred **823** row(s) (identity preserved=False)

- Transaction Status: **Committed** (DBCC CHECKCONSTRAINTS: 0 violations)

# UNA Migration Parity Verification Report
- Verified UTC: 2026-12-19 09:31:00 UTC
- Applied EF Migrations: 20261219092716_InitialSqlServer

## 1. Table Row Count, ID Range & Identity Seed Parity
| Table | SQLite Rows | SQL Server Rows | Source Max ID | Target Max ID | IDENT_CURRENT | Status |
|---|---:|---:|---:|---:|---:|---|
| `Users` | 6 | 6 | 6 | 6 | 6 | PASS |
| `SectorAssignments` | 7 | 7 | 7 | 7 | 7 | PASS |
| `Clients` | 102 | 102 | 102 | 102 | 102 | PASS |
| `Documents` | 510 | 510 | 510 | 510 | 510 | PASS |
| `IntakeForms` | 117 | 117 | 117 | 117 | 117 | PASS |
| `FamilyMembers` | 152 | 152 | 156 | 156 | 156 | PASS |
| `IncomeSources` | 76 | 76 | 78 | 78 | 78 | PASS |
| `Communications` | 163 | 163 | 163 | 163 | 163 | PASS |
| `Referrals` | 73 | 73 | 73 | 73 | 73 | PASS |
| `CaseStatusHistory` | 395 | 395 | 395 | 395 | 395 | PASS |
| `Reports` | 25 | 25 | 25 | 25 | 25 | PASS |
| `ReportClients` | 70 | 70 | 70 | 70 | 70 | PASS |
| `MlModelArtifacts` | 1 | 1 | 1 | 1 | 1 | PASS |
| `AnalyticsPredictions` | 1 | 1 | 1 | 1 | 1 | PASS |
| `AuditEntries` | 823 | 823 | - | - | - | PASS |

## 2. Domain, Identifier & Financial Totals Parity
| Check | SQLite | SQL Server | Status |
|---|---|---|---|
| Users non-empty StaffId count | `6` | `6` | PASS |
| Users non-empty Username count | `6` | `6` | PASS |
| Clients non-empty PCN count | `4` | `4` | PASS |
| IntakeForms non-empty IntakeCode count | `17` | `17` | PASS |
| Sum(FamilyMembers.Income) | `735000.00` | `735000.00` | PASS |
| Sum(IncomeSources.Amount) | `735000.00` | `735000.00` | PASS |
| Sum(Reports.TotalClients) | `70` | `70` | PASS |
| Sum(Reports.ClosedCases) | `44` | `44` | PASS |
| Sum(Reports.TotalServiceHours) | `519.00` | `519.00` | PASS |
| Admin password hash exact match | `(64+ char hash)` | `(exact match)` | PASS |
| Sample IntakeForm Visit JSON equality (MIN Id) | `{}` | `{}` | PASS |
| SQL Server DBCC CHECKCONSTRAINTS violations | `0` | `0` | PASS |

**OVERALL PARITY VERDICT:** ALL CHECKS PASSED
