using System.Data;
using System.Data.Common;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using UNAFinal.Core.Common;
using UNAFinal.Core.Domain;

namespace UNAFinal.Core.Data;

public sealed record ForeignKeyExpectation(string FromColumn, string ToTable, string ToColumn, string OnDelete = "RESTRICT");

public sealed class DatabaseIntegrityReport
{
    public List<string> ColumnsAdded { get; } = new();
    public List<string> TablesRebuilt { get; } = new();
    public List<string> OrphanWarnings { get; } = new();
    public List<string> PcnWarnings { get; } = new();
    public int MissingPcnCount { get; set; }
    public bool UniquePcnConstraintApplied { get; set; }
    public bool ForeignKeyCheckPassed { get; set; }
    public bool IntegrityCheckPassed { get; set; }
    public string IntegrityMessage { get; set; } = "";
}

/// <summary>
/// Safe, idempotent, transaction-guarded SQLite schema upgrade and integrity verifier.
/// Handles both modern prefixed-ID TEXT schemas (with dbo.Roles) and backward-compatible
/// upgrades from legacy integer-PK SQLite schemas, while enforcing non-destructive orphan
/// and PCN anomaly reporting.
/// </summary>
public static class DatabaseIntegrityMigrator
{
    private sealed record TableSpec(
        string Name,
        string CreateColumnsSql,
        IReadOnlyList<string> OrderedColumns,
        IReadOnlyList<ForeignKeyExpectation> ForeignKeys,
        IReadOnlyList<string> IndexStatements);

    private static readonly TableSpec[] Specs =
    {
        new("Roles",
            """
            "RoleId" TEXT NOT NULL CONSTRAINT "PK_Roles" PRIMARY KEY,
            "RoleName" TEXT NOT NULL,
            "Description" TEXT NULL,
            "CreatedAt" TEXT NOT NULL
            """,
            new[] { "RoleId", "RoleName", "Description", "CreatedAt" },
            Array.Empty<ForeignKeyExpectation>(),
            new[] { "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_Roles_RoleName\" ON \"Roles\" (\"RoleName\");" }),

        new("Users",
            """
            "Id" TEXT NOT NULL CONSTRAINT "PK_Users" PRIMARY KEY,
            "StaffId" TEXT NOT NULL DEFAULT '',
            "Username" TEXT NOT NULL DEFAULT '',
            "FirstName" TEXT NOT NULL DEFAULT '',
            "MiddleName" TEXT NOT NULL DEFAULT '',
            "LastName" TEXT NOT NULL DEFAULT '',
            "Suffix" TEXT NOT NULL DEFAULT '',
            "Name" TEXT NOT NULL,
            "Email" TEXT NOT NULL,
            "ContactNumber" TEXT NOT NULL DEFAULT '',
            "PasswordHash" TEXT NOT NULL,
            "RoleId" TEXT NOT NULL,
            "Position" TEXT NOT NULL,
            "Sector" TEXT NULL,
            "IsActive" INTEGER NOT NULL DEFAULT 1,
            "RequiresPasswordChange" INTEGER NOT NULL DEFAULT 0,
            "LastLoginAt" TEXT NULL,
            "PasswordChangedAt" TEXT NULL,
            "DeactivatedAt" TEXT NULL,
            "SessionVersion" INTEGER NOT NULL DEFAULT 1,
            "CreatedAt" TEXT NOT NULL
            """,
            new[]
            {
                "Id", "StaffId", "Username", "FirstName", "MiddleName", "LastName", "Suffix",
                "Name", "Email", "ContactNumber", "PasswordHash", "RoleId", "Position", "Sector",
                "IsActive", "RequiresPasswordChange", "LastLoginAt", "PasswordChangedAt",
                "DeactivatedAt", "SessionVersion", "CreatedAt"
            },
            new ForeignKeyExpectation[] { new("RoleId", "Roles", "RoleId") },
            new[]
            {
                "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_Users_Email\" ON \"Users\" (\"Email\");",
                "CREATE INDEX IF NOT EXISTS \"IX_Users_RoleId\" ON \"Users\" (\"RoleId\");"
            }),

        new("SectorAssignments",
            """
            "Id" TEXT NOT NULL CONSTRAINT "PK_SectorAssignments" PRIMARY KEY,
            "UserId" TEXT NOT NULL,
            "Sector" TEXT NOT NULL,
            "PreviousSector" TEXT NULL,
            "AssignedById" TEXT NOT NULL,
            "AssignedByName" TEXT NOT NULL,
            "AssignedAt" TEXT NOT NULL,
            "IsCurrent" INTEGER NOT NULL
            """,
            new[] { "Id", "UserId", "Sector", "PreviousSector", "AssignedById", "AssignedByName", "AssignedAt", "IsCurrent" },
            new ForeignKeyExpectation[]
            {
                new("UserId", "Users", "Id"),
                new("AssignedById", "Users", "Id")
            },
            new[]
            {
                "CREATE INDEX IF NOT EXISTS \"IX_SectorAssignments_UserId_IsCurrent\" ON \"SectorAssignments\" (\"UserId\", \"IsCurrent\");",
                "CREATE INDEX IF NOT EXISTS \"IX_SectorAssignments_AssignedById\" ON \"SectorAssignments\" (\"AssignedById\");"
            }),

        new("Clients",
            """
            "Id" TEXT NOT NULL CONSTRAINT "PK_Clients" PRIMARY KEY,
            "Pcn" TEXT NOT NULL DEFAULT '',
            "FirstName" TEXT NOT NULL,
            "MiddleName" TEXT NOT NULL DEFAULT '',
            "LastName" TEXT NOT NULL,
            "Extension" TEXT NOT NULL DEFAULT '',
            "FullName" TEXT NOT NULL,
            "DateOfBirth" TEXT NULL,
            "BirthdateUnknown" INTEGER NOT NULL DEFAULT 0,
            "Age" INTEGER NOT NULL,
            "Sex" TEXT NOT NULL,
            "CivilStatus" TEXT NOT NULL,
            "Address" TEXT NOT NULL,
            "HouseNumberStreet" TEXT NOT NULL DEFAULT '',
            "Barangay" TEXT NOT NULL DEFAULT '',
            "CityMunicipality" TEXT NOT NULL DEFAULT '',
            "ProvinceDistrict" TEXT NOT NULL DEFAULT '',
            "Region" TEXT NOT NULL DEFAULT '',
            "ContactNumber" TEXT NOT NULL,
            "Sector" TEXT NOT NULL,
            "Concern" TEXT NOT NULL,
            "RegisteredDate" TEXT NOT NULL,
            "AssignedFocalPersonId" TEXT NOT NULL,
            "Status" TEXT NOT NULL,
            "ConfirmedDate" TEXT NULL,
            "ClosedDate" TEXT NULL,
            "CaseNotes" TEXT NOT NULL DEFAULT '',
            "ServiceHours" REAL NOT NULL DEFAULT 0.0,
            "AccomplishmentRemarks" TEXT NOT NULL DEFAULT '',
            "RepresentativeName" TEXT NOT NULL DEFAULT '',
            "CreatedAt" TEXT NOT NULL
            """,
            new[]
            {
                "Id", "Pcn", "FirstName", "MiddleName", "LastName", "Extension", "FullName",
                "DateOfBirth", "BirthdateUnknown", "Age", "Sex", "CivilStatus", "Address",
                "HouseNumberStreet", "Barangay", "CityMunicipality", "ProvinceDistrict", "Region",
                "ContactNumber", "Sector", "Concern", "RegisteredDate", "AssignedFocalPersonId",
                "Status", "ConfirmedDate", "ClosedDate", "CaseNotes", "ServiceHours",
                "AccomplishmentRemarks", "RepresentativeName", "CreatedAt"
            },
            new ForeignKeyExpectation[] { new("AssignedFocalPersonId", "Users", "Id") },
            new[]
            {
                "CREATE INDEX IF NOT EXISTS \"IX_Clients_AssignedFocalPersonId\" ON \"Clients\" (\"AssignedFocalPersonId\");",
                "CREATE INDEX IF NOT EXISTS \"IX_Clients_Sector\" ON \"Clients\" (\"Sector\");"
            }),

        new("Documents",
            """
            "Id" TEXT NOT NULL CONSTRAINT "PK_Documents" PRIMARY KEY,
            "ClientId" TEXT NOT NULL,
            "Name" TEXT NOT NULL,
            "IsComplete" INTEGER NOT NULL,
            "UpdatedAt" TEXT NULL,
            "UpdatedByName" TEXT NULL
            """,
            new[] { "Id", "ClientId", "Name", "IsComplete", "UpdatedAt", "UpdatedByName" },
            new ForeignKeyExpectation[] { new("ClientId", "Clients", "Id") },
            new[] { "CREATE INDEX IF NOT EXISTS \"IX_Documents_ClientId\" ON \"Documents\" (\"ClientId\");" }),

        new("IntakeForms",
            """
            "Id" TEXT NOT NULL CONSTRAINT "PK_IntakeForms" PRIMARY KEY,
            "ClientId" TEXT NOT NULL,
            "IntakeCode" TEXT NOT NULL DEFAULT '',
            "Status" TEXT NOT NULL DEFAULT 'Draft',
            "IsCompleted" INTEGER NOT NULL,
            "CompletedAt" TEXT NULL,
            "SubmittedAt" TEXT NULL,
            "ReviewedAt" TEXT NULL,
            "ReviewedById" TEXT NULL,
            "ReviewedByName" TEXT NULL,
            "EncodedByUserId" TEXT NULL,
            "EncodedByName" TEXT NOT NULL DEFAULT '',
            "UpdatedAt" TEXT NOT NULL,
            "Visit" TEXT NOT NULL DEFAULT '{}',
            "Information" TEXT NOT NULL DEFAULT '{}',
            "Beneficiary" TEXT NOT NULL DEFAULT '{}',
            "Purpose" TEXT NOT NULL DEFAULT '{}',
            "Income" TEXT NOT NULL DEFAULT '{}',
            "Budget" TEXT NOT NULL DEFAULT '{}',
            "Crisis" TEXT NOT NULL DEFAULT '{}',
            "Support" TEXT NOT NULL DEFAULT '{}',
            "External" TEXT NOT NULL DEFAULT '{}',
            "SelfHelp" TEXT NOT NULL DEFAULT '{}',
            "Risks" TEXT NOT NULL DEFAULT '{}',
            "SectorClass" TEXT NOT NULL DEFAULT '{}',
            "Assessment" TEXT NOT NULL DEFAULT '{}',
            "Plan" TEXT NOT NULL DEFAULT '{}',
            "Consent" TEXT NOT NULL DEFAULT '{}',
            "PreviousAidEntries" TEXT NOT NULL DEFAULT '[]',
            "AssistanceEntries" TEXT NOT NULL DEFAULT '[]',
            "SixMonthIncomes" TEXT NOT NULL DEFAULT '[]'
            """,
            new[]
            {
                "Id", "ClientId", "IntakeCode", "Status", "IsCompleted", "CompletedAt", "SubmittedAt",
                "ReviewedAt", "ReviewedById", "ReviewedByName", "EncodedByUserId", "EncodedByName",
                "UpdatedAt", "Visit", "Information", "Beneficiary", "Purpose", "Income", "Budget",
                "Crisis", "Support", "External", "SelfHelp", "Risks", "SectorClass", "Assessment",
                "Plan", "Consent", "PreviousAidEntries", "AssistanceEntries", "SixMonthIncomes"
            },
            new ForeignKeyExpectation[]
            {
                new("ClientId", "Clients", "Id"),
                new("ReviewedById", "Users", "Id"),
                new("EncodedByUserId", "Users", "Id")
            },
            new[]
            {
                "DROP INDEX IF EXISTS \"IX_IntakeForms_ClientId\"; CREATE INDEX \"IX_IntakeForms_ClientId\" ON \"IntakeForms\" (\"ClientId\");",
                "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_IntakeForms_IntakeCode\" ON \"IntakeForms\" (\"IntakeCode\") WHERE \"IntakeCode\" <> '';",
                "CREATE INDEX IF NOT EXISTS \"IX_IntakeForms_ReviewedById\" ON \"IntakeForms\" (\"ReviewedById\");",
                "CREATE INDEX IF NOT EXISTS \"IX_IntakeForms_EncodedByUserId\" ON \"IntakeForms\" (\"EncodedByUserId\");"
            }),

        new("FamilyMembers",
            """
            "Id" TEXT NOT NULL CONSTRAINT "PK_FamilyMembers" PRIMARY KEY,
            "IntakeFormId" TEXT NOT NULL,
            "SortOrder" INTEGER NOT NULL,
            "Name" TEXT NOT NULL,
            "Relationship" TEXT NOT NULL,
            "Age" INTEGER NULL,
            "Occupation" TEXT NOT NULL,
            "Income" TEXT NULL
            """,
            new[] { "Id", "IntakeFormId", "SortOrder", "Name", "Relationship", "Age", "Occupation", "Income" },
            new ForeignKeyExpectation[] { new("IntakeFormId", "IntakeForms", "Id") },
            new[] { "CREATE INDEX IF NOT EXISTS \"IX_FamilyMembers_IntakeFormId\" ON \"FamilyMembers\" (\"IntakeFormId\");" }),

        new("IncomeSources",
            """
            "Id" TEXT NOT NULL CONSTRAINT "PK_IncomeSources" PRIMARY KEY,
            "IntakeFormId" TEXT NOT NULL,
            "SortOrder" INTEGER NOT NULL,
            "Source" TEXT NOT NULL,
            "Amount" TEXT NULL
            """,
            new[] { "Id", "IntakeFormId", "SortOrder", "Source", "Amount" },
            new ForeignKeyExpectation[] { new("IntakeFormId", "IntakeForms", "Id") },
            new[] { "CREATE INDEX IF NOT EXISTS \"IX_IncomeSources_IntakeFormId\" ON \"IncomeSources\" (\"IntakeFormId\");" }),

        new("Referrals",
            """
            "Id" TEXT NOT NULL CONSTRAINT "PK_Referrals" PRIMARY KEY,
            "ClientId" TEXT NOT NULL,
            "IntakeFormId" TEXT NULL,
            "ReceivingOffice" TEXT NOT NULL,
            "ReferralDate" TEXT NOT NULL,
            "Notes" TEXT NOT NULL,
            "CreatedById" TEXT NOT NULL,
            "CreatedByName" TEXT NOT NULL,
            "CreatedAt" TEXT NOT NULL
            """,
            new[] { "Id", "ClientId", "IntakeFormId", "ReceivingOffice", "ReferralDate", "Notes", "CreatedById", "CreatedByName", "CreatedAt" },
            new ForeignKeyExpectation[]
            {
                new("ClientId", "Clients", "Id"),
                new("IntakeFormId", "IntakeForms", "Id"),
                new("CreatedById", "Users", "Id")
            },
            new[]
            {
                "CREATE INDEX IF NOT EXISTS \"IX_Referrals_ClientId\" ON \"Referrals\" (\"ClientId\");",
                "CREATE INDEX IF NOT EXISTS \"IX_Referrals_IntakeFormId\" ON \"Referrals\" (\"IntakeFormId\");",
                "CREATE INDEX IF NOT EXISTS \"IX_Referrals_CreatedById\" ON \"Referrals\" (\"CreatedById\");"
            }),

        new("Communications",
            """
            "Id" TEXT NOT NULL CONSTRAINT "PK_Communications" PRIMARY KEY,
            "ClientId" TEXT NOT NULL,
            "Date" TEXT NOT NULL,
            "Type" TEXT NOT NULL,
            "Notes" TEXT NOT NULL,
            "RecordedById" TEXT NOT NULL,
            "RecordedByName" TEXT NOT NULL,
            "CreatedAt" TEXT NOT NULL
            """,
            new[] { "Id", "ClientId", "Date", "Type", "Notes", "RecordedById", "RecordedByName", "CreatedAt" },
            new ForeignKeyExpectation[]
            {
                new("ClientId", "Clients", "Id"),
                new("RecordedById", "Users", "Id")
            },
            new[]
            {
                "CREATE INDEX IF NOT EXISTS \"IX_Communications_ClientId\" ON \"Communications\" (\"ClientId\");",
                "CREATE INDEX IF NOT EXISTS \"IX_Communications_RecordedById\" ON \"Communications\" (\"RecordedById\");"
            }),

        new("CaseStatusHistory",
            """
            "Id" TEXT NOT NULL CONSTRAINT "PK_CaseStatusHistory" PRIMARY KEY,
            "ClientId" TEXT NOT NULL,
            "FromStatus" TEXT NULL,
            "ToStatus" TEXT NOT NULL,
            "ChangedById" TEXT NOT NULL,
            "ChangedByName" TEXT NOT NULL,
            "ChangedAt" TEXT NOT NULL,
            "Note" TEXT NOT NULL
            """,
            new[] { "Id", "ClientId", "FromStatus", "ToStatus", "ChangedById", "ChangedByName", "ChangedAt", "Note" },
            new ForeignKeyExpectation[]
            {
                new("ClientId", "Clients", "Id"),
                new("ChangedById", "Users", "Id")
            },
            new[]
            {
                "CREATE INDEX IF NOT EXISTS \"IX_CaseStatusHistory_ClientId\" ON \"CaseStatusHistory\" (\"ClientId\");",
                "CREATE INDEX IF NOT EXISTS \"IX_CaseStatusHistory_ChangedById\" ON \"CaseStatusHistory\" (\"ChangedById\");"
            }),

        new("Reports",
            """
            "Id" TEXT NOT NULL CONSTRAINT "PK_Reports" PRIMARY KEY,
            "FocalPersonId" TEXT NOT NULL,
            "FocalPersonName" TEXT NOT NULL,
            "Sector" TEXT NOT NULL,
            "Period" TEXT NOT NULL,
            "Type" TEXT NOT NULL,
            "TotalClients" INTEGER NOT NULL,
            "TotalServiceHours" REAL NOT NULL,
            "ClosedCases" INTEGER NOT NULL,
            "OverallRemarks" TEXT NOT NULL,
            "Status" TEXT NOT NULL,
            "CreatedAt" TEXT NOT NULL,
            "UpdatedAt" TEXT NOT NULL,
            "SubmittedAt" TEXT NULL,
            "ApprovedAt" TEXT NULL,
            "ApprovedById" TEXT NULL,
            "ApprovedByName" TEXT NULL
            """,
            new[]
            {
                "Id", "FocalPersonId", "FocalPersonName", "Sector", "Period", "Type",
                "TotalClients", "TotalServiceHours", "ClosedCases", "OverallRemarks",
                "Status", "CreatedAt", "UpdatedAt", "SubmittedAt", "ApprovedAt", "ApprovedById", "ApprovedByName"
            },
            new ForeignKeyExpectation[]
            {
                new("FocalPersonId", "Users", "Id"),
                new("ApprovedById", "Users", "Id")
            },
            new[]
            {
                "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_Reports_FocalPersonId_Period\" ON \"Reports\" (\"FocalPersonId\", \"Period\");",
                "CREATE INDEX IF NOT EXISTS \"IX_Reports_FocalPersonId\" ON \"Reports\" (\"FocalPersonId\");",
                "CREATE INDEX IF NOT EXISTS \"IX_Reports_ApprovedById\" ON \"Reports\" (\"ApprovedById\");"
            }),

        new("ReportClients",
            """
            "Id" TEXT NOT NULL CONSTRAINT "PK_ReportClients" PRIMARY KEY,
            "ReportId" TEXT NOT NULL,
            "SourceClientId" TEXT NOT NULL,
            "ClientName" TEXT NOT NULL,
            "Sector" TEXT NOT NULL,
            "Concern" TEXT NOT NULL,
            "StatusAtSubmission" TEXT NOT NULL,
            "RegisteredDate" TEXT NOT NULL,
            "ServiceHours" REAL NOT NULL,
            "Remarks" TEXT NOT NULL
            """,
            new[] { "Id", "ReportId", "SourceClientId", "ClientName", "Sector", "Concern", "StatusAtSubmission", "RegisteredDate", "ServiceHours", "Remarks" },
            new ForeignKeyExpectation[]
            {
                new("ReportId", "Reports", "Id"),
                new("SourceClientId", "Clients", "Id")
            },
            new[]
            {
                "CREATE INDEX IF NOT EXISTS \"IX_ReportClients_ReportId\" ON \"ReportClients\" (\"ReportId\");",
                "CREATE INDEX IF NOT EXISTS \"IX_ReportClients_SourceClientId\" ON \"ReportClients\" (\"SourceClientId\");",
                "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_ReportClients_ReportId_SourceClientId\" ON \"ReportClients\" (\"ReportId\", \"SourceClientId\");"
            }),

        new("MlModelArtifacts",
            """
            "Id" TEXT NOT NULL CONSTRAINT "PK_MlModelArtifacts" PRIMARY KEY,
            "ModelKey" TEXT NOT NULL DEFAULT '',
            "ModelName" TEXT NOT NULL DEFAULT '',
            "Algorithm" TEXT NOT NULL DEFAULT '',
            "TargetVariable" TEXT NOT NULL DEFAULT '',
            "FeatureSchemaVersion" TEXT NOT NULL DEFAULT 'una-ml-v1',
            "ArtifactVersion" TEXT NOT NULL DEFAULT '1.0.0',
            "DatasetSource" TEXT NOT NULL DEFAULT '',
            "DatasetVersion" TEXT NOT NULL DEFAULT '',
            "ValidationStatus" TEXT NOT NULL DEFAULT 'Demonstration Only',
            "IsActive" INTEGER NOT NULL DEFAULT 0,
            "TrainedAtUtc" TEXT NOT NULL,
            "TrainedByUserId" TEXT NULL,
            "TrainedByName" TEXT NOT NULL DEFAULT '',
            "TrainingRecordCount" INTEGER NOT NULL DEFAULT 0,
            "TestingRecordCount" INTEGER NOT NULL DEFAULT 0,
            "RandomSeed" INTEGER NULL,
            "ParametersJson" TEXT NOT NULL DEFAULT '{}',
            "BaselineSummary" TEXT NOT NULL DEFAULT '',
            "EvaluationMetricsJson" TEXT NOT NULL DEFAULT '{}',
            "KnownLimitations" TEXT NOT NULL DEFAULT '',
            "ArtifactFilePath" TEXT NOT NULL DEFAULT '',
            "ArtifactChecksum" TEXT NOT NULL DEFAULT '',
            "SerializedPayloadJson" TEXT NOT NULL DEFAULT '{}'
            """,
            new[]
            {
                "Id", "ModelKey", "ModelName", "Algorithm", "TargetVariable", "FeatureSchemaVersion", "ArtifactVersion",
                "DatasetSource", "DatasetVersion", "ValidationStatus", "IsActive", "TrainedAtUtc", "TrainedByUserId",
                "TrainedByName", "TrainingRecordCount", "TestingRecordCount", "RandomSeed", "ParametersJson",
                "BaselineSummary", "EvaluationMetricsJson", "KnownLimitations", "ArtifactFilePath",
                "ArtifactChecksum", "SerializedPayloadJson"
            },
            new ForeignKeyExpectation[] { new("TrainedByUserId", "Users", "Id") },
            new[]
            {
                "CREATE INDEX IF NOT EXISTS \"IX_MlModelArtifacts_ModelKey_IsActive\" ON \"MlModelArtifacts\" (\"ModelKey\", \"IsActive\");",
                "CREATE INDEX IF NOT EXISTS \"IX_MlModelArtifacts_TrainedByUserId\" ON \"MlModelArtifacts\" (\"TrainedByUserId\");"
            }),

        new("AnalyticsPredictions",
            """
            "Id" TEXT NOT NULL CONSTRAINT "PK_AnalyticsPredictions" PRIMARY KEY,
            "ModelArtifactId" TEXT NOT NULL,
            "PredictionKind" TEXT NOT NULL DEFAULT '',
            "ForecastHorizon" TEXT NOT NULL DEFAULT '',
            "ForecastPeriodLabel" TEXT NOT NULL DEFAULT '',
            "PredictedAtUtc" TEXT NOT NULL,
            "ArtifactVersion" TEXT NOT NULL DEFAULT '',
            "FeatureSchemaVersion" TEXT NOT NULL DEFAULT '',
            "RecommendationRuleVersion" TEXT NOT NULL DEFAULT '',
            "IsDemonstration" INTEGER NOT NULL DEFAULT 1,
            "GeneratedByUserId" TEXT NULL,
            "OutputSummaryJson" TEXT NOT NULL DEFAULT '{}'
            """,
            new[]
            {
                "Id", "ModelArtifactId", "PredictionKind", "ForecastHorizon", "ForecastPeriodLabel", "PredictedAtUtc",
                "ArtifactVersion", "FeatureSchemaVersion", "RecommendationRuleVersion", "IsDemonstration",
                "GeneratedByUserId", "OutputSummaryJson"
            },
            new ForeignKeyExpectation[]
            {
                new("ModelArtifactId", "MlModelArtifacts", "Id"),
                new("GeneratedByUserId", "Users", "Id")
            },
            new[]
            {
                "CREATE INDEX IF NOT EXISTS \"IX_AnalyticsPredictions_ModelArtifactId\" ON \"AnalyticsPredictions\" (\"ModelArtifactId\");",
                "CREATE INDEX IF NOT EXISTS \"IX_AnalyticsPredictions_GeneratedByUserId\" ON \"AnalyticsPredictions\" (\"GeneratedByUserId\");",
                "CREATE INDEX IF NOT EXISTS \"IX_AnalyticsPredictions_PredictedAtUtc\" ON \"AnalyticsPredictions\" (\"PredictedAtUtc\");"
            })
    };

    private static readonly string[] AuditIndexes =
    {
        "CREATE INDEX IF NOT EXISTS \"IX_AuditEntries_Timestamp\" ON \"AuditEntries\" (\"Timestamp\");",
        "CREATE INDEX IF NOT EXISTS \"IX_AuditEntries_Action\" ON \"AuditEntries\" (\"Action\");",
        "CREATE INDEX IF NOT EXISTS \"IX_AuditEntries_UserId\" ON \"AuditEntries\" (\"UserId\");",
        "CREATE INDEX IF NOT EXISTS \"IX_AuditEntries_ClientId\" ON \"AuditEntries\" (\"ClientId\");"
    };

    public static async Task<DatabaseIntegrityReport> EnsureSchemaAndIntegrityAsync(UnaDbContext db)
    {
        var report = new DatabaseIntegrityReport();
        var conn = db.Database.GetDbConnection();
        if (conn.State != ConnectionState.Open)
            await conn.OpenAsync();

        var isLegacySchema = !await IsModernPrefixedSchemaAsync(conn);
        if (isLegacySchema)
        {
            await EnsureLegacySchemaAdditiveAndConvertAsync(conn, report);
        }
        else
        {
            await EnsureSeededRolesSqliteAsync(conn, null);
        }

        var hasExactDuplicatePcn = await DetectPcnAnomaliesNonDestructivelyAsync(conn, report);
        await EnsurePcnIndexAsync(conn, report, hasExactDuplicatePcn);
        await EnsureUserIndexesAsync(conn);
        foreach (var auditIdxSql in AuditIndexes)
            await ExecAsync(conn, auditIdxSql);

        await PrefixedIdSequenceAllocator.EnsureSqliteSequencesAsync(db);

        await ExecAsync(conn, "PRAGMA foreign_keys = ON;");
        var postFkViolations = await CountForeignKeyCheckViolationsAsync(conn, null);
        report.ForeignKeyCheckPassed = postFkViolations == 0;
        report.IntegrityMessage = await ReadScalarStringAsync(conn, "PRAGMA integrity_check;") ?? "";
        report.IntegrityCheckPassed = string.Equals(report.IntegrityMessage, "ok", StringComparison.OrdinalIgnoreCase);
        return report;
    }

    public static async Task<IReadOnlyDictionary<string, List<ForeignKeyExpectation>>> InspectActualForeignKeysAsync(UnaDbContext db)
    {
        var conn = db.Database.GetDbConnection();
        if (conn.State != ConnectionState.Open)
            await conn.OpenAsync();

        var result = new Dictionary<string, List<ForeignKeyExpectation>>(StringComparer.OrdinalIgnoreCase);
        foreach (var spec in Specs)
            result[spec.Name] = await ReadForeignKeysAsync(conn, spec.Name);
        result["AuditEntries"] = await ReadForeignKeysAsync(conn, "AuditEntries");
        return result;
    }

    private static async Task<bool> IsModernPrefixedSchemaAsync(DbConnection conn)
    {
        var hasRoles = Convert.ToInt64(await ExecuteScalarAsync(conn, null,
            "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='Roles';"), CultureInfo.InvariantCulture) > 0;
        if (!hasRoles) return false;

        var userCols = await GetColumnTypesAsync(conn, "Users");
        if (!userCols.TryGetValue("Id", out var userIdType)
            || !userIdType.Contains("TEXT", StringComparison.OrdinalIgnoreCase)
            || !userCols.ContainsKey("RoleId")
            || userCols.ContainsKey("Role"))
        {
            return false;
        }

        var clientCols = await GetColumnTypesAsync(conn, "Clients");
        if (!clientCols.TryGetValue("Id", out var clientIdType)
            || !clientIdType.Contains("TEXT", StringComparison.OrdinalIgnoreCase)
            || !clientCols.ContainsKey("Pcn"))
        {
            return false;
        }

        var intakeCols = await GetColumnTypesAsync(conn, "IntakeForms");
        if (!intakeCols.TryGetValue("Id", out var intakeIdType)
            || !intakeIdType.Contains("TEXT", StringComparison.OrdinalIgnoreCase)
            || !intakeCols.ContainsKey("IntakeCode")
            || await HasUniqueIndexAsync(conn, "IntakeForms", "IX_IntakeForms_ClientId"))
        {
            return false;
        }

        return true;
    }

    private static async Task EnsureLegacySchemaAdditiveAndConvertAsync(DbConnection conn, DatabaseIntegrityReport report)
    {
        await EnsureRolesTableExistsAsync(conn, null);
        await EnsureSeededRolesSqliteAsync(conn, null);
        await EnsureAnalyticsTablesIfMissingAsync(conn);
        await EnsureLegacyMissingColumnsAsync(conn, report);
        await EnsureLegacyUserIdentityBackfillAsync(conn);

        var candidateSpecs = Specs.Where(s => s.Name != "Roles").ToList();
        var blockedTables = await DetectOrphansNonDestructivelyAsync(conn, candidateSpecs, report);
        await DetectPcnAnomaliesNonDestructivelyAsync(conn, new DatabaseIntegrityReport());

        await ExecAsync(conn, "PRAGMA foreign_keys = OFF;");
        try
        {
            await using var tx = conn.BeginTransaction();
            try
            {
                await ConvertLegacyTablesToPrefixedAsync(conn, tx, blockedTables, report);
                var fkViolations = await CountForeignKeyCheckViolationsAsync(conn, tx);
                if (fkViolations > 0)
                {
                    await tx.RollbackAsync();
                    throw new InvalidOperationException($"SQLite migration detected {fkViolations} foreign key violation(s); rolled back safely.");
                }
                await tx.CommitAsync();
            }
            catch
            {
                try { await tx.RollbackAsync(); } catch { }
                throw;
            }
        }
        finally
        {
            await ExecAsync(conn, "PRAGMA foreign_keys = ON;");
        }
    }

    private static async Task ConvertLegacyTablesToPrefixedAsync(
        DbConnection conn,
        DbTransaction tx,
        HashSet<string> blockedTables,
        DatabaseIntegrityReport report)
    {
        var tableOrder = new[]
        {
            "Users", "SectorAssignments", "Clients", "Documents", "IntakeForms",
            "FamilyMembers", "IncomeSources", "Referrals", "Communications",
            "CaseStatusHistory", "Reports", "ReportClients", "MlModelArtifacts", "AnalyticsPredictions"
        };

        foreach (var tableName in tableOrder)
        {
            var spec = Specs.First(s => s.Name == tableName);
            var existingCols = await GetColumnTypesAsync(conn, tableName, tx);
            var tempTable = $"__una_pref_{tableName}";
            var fks = blockedTables.Contains(tableName) ? Array.Empty<ForeignKeyExpectation>() : spec.ForeignKeys;
            var fkSql = string.Join(",\n", fks.Select(fk =>
                $"CONSTRAINT \"FK_{spec.Name}_{fk.ToTable}_{fk.FromColumn}\" FOREIGN KEY (\"{fk.FromColumn}\") REFERENCES \"{fk.ToTable}\" (\"{fk.ToColumn}\") ON DELETE {fk.OnDelete}"));

            var createBody = fks.Count > 0 ? $"{spec.CreateColumnsSql},\n{fkSql}" : spec.CreateColumnsSql;
            await ExecAsync(conn, $"DROP TABLE IF EXISTS \"{tempTable}\";", tx);
            await ExecAsync(conn, $"CREATE TABLE \"{tempTable}\" (\n{createBody}\n);", tx);

            var selectExprs = new List<string>();
            var targetCols = new List<string>();

            foreach (var col in spec.OrderedColumns)
            {
                if (tableName == "Users" && col == "RoleId")
                {
                    targetCols.Add("\"RoleId\"");
                    if (existingCols.ContainsKey("RoleId"))
                    {
                        selectExprs.Add(existingCols.ContainsKey("Role")
                            ? "CASE WHEN \"RoleId\" IN ('R00001','R00002') THEN \"RoleId\" ELSE CASE WHEN LOWER(COALESCE(\"Role\",'')) = 'administrator' THEN 'R00001' ELSE 'R00002' END END"
                            : "\"RoleId\"");
                    }
                    else
                    {
                        selectExprs.Add("CASE WHEN LOWER(COALESCE(\"Role\",'')) = 'administrator' THEN 'R00001' WHEN LOWER(COALESCE(\"Role\",'')) IN ('focalperson','focal person') THEN 'R00002' ELSE '__INVALID_ROLE__' END");
                    }
                    continue;
                }

                if (!existingCols.ContainsKey(col)) continue;

                targetCols.Add($"\"{col}\"");
                var mapped = FormatIdSelectExpression(tableName, col);
                selectExprs.Add(mapped);
            }

            if (tableName == "Users")
            {
                await ValidateLegacyUserRolesAsync(conn, tx);
            }

            await ExecAsync(conn,
                $"INSERT INTO \"{tempTable}\" ({string.Join(", ", targetCols)}) SELECT {string.Join(", ", selectExprs)} FROM \"{tableName}\";",
                tx);
            await ExecAsync(conn, $"DROP TABLE \"{tableName}\";", tx);
            await ExecAsync(conn, $"ALTER TABLE \"{tempTable}\" RENAME TO \"{tableName}\";", tx);

            foreach (var idxSql in spec.IndexStatements)
            {
                if (idxSql.Contains("IX_ReportClients_ReportId_SourceClientId", StringComparison.Ordinal))
                {
                    var dupRc = Convert.ToInt64(await ExecuteScalarAsync(conn, tx,
                        "SELECT COUNT(*) FROM (SELECT \"ReportId\", \"SourceClientId\" FROM \"ReportClients\" GROUP BY \"ReportId\", \"SourceClientId\" HAVING COUNT(*) > 1);"), CultureInfo.InvariantCulture);
                    if (dupRc > 0) continue;
                }
                await ExecAsync(conn, idxSql, tx);
            }

            report.TablesRebuilt.Add(tableName);
        }

        // Convert AuditEntries to prefixed AU00001 PK and prefixed UserId/ClientId
        var auditTemp = "__una_pref_AuditEntries";
        await ExecAsync(conn, $"DROP TABLE IF EXISTS \"{auditTemp}\";", tx);
        await ExecAsync(conn, $"""
            CREATE TABLE "{auditTemp}" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_AuditEntries" PRIMARY KEY,
                "Timestamp" TEXT NOT NULL,
                "UserId" TEXT NULL,
                "UserName" TEXT NOT NULL,
                "Role" TEXT NOT NULL,
                "Action" TEXT NOT NULL,
                "EntityType" TEXT NOT NULL,
                "EntityId" TEXT NOT NULL,
                "Description" TEXT NOT NULL,
                "ClientId" TEXT NULL,
                "PreviousState" TEXT NULL,
                "NewState" TEXT NULL
            );
            """, tx);

        var auditRows = new List<(string OldId, string Ts, object? UserId, string UserName, string Role, string Action, string EntityType, string EntityId, string Desc, object? ClientId, string? Prev, string? Next)>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT \"Id\", \"Timestamp\", \"UserId\", \"UserName\", \"Role\", \"Action\", \"EntityType\", \"EntityId\", \"Description\", \"ClientId\", \"PreviousState\", \"NewState\" FROM \"AuditEntries\" ORDER BY \"Timestamp\", \"Id\";";
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                auditRows.Add((
                    Convert.ToString(reader.GetValue(0)) ?? "",
                    reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetValue(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetString(5),
                    reader.GetString(6),
                    reader.GetString(7),
                    reader.GetString(8),
                    reader.IsDBNull(9) ? null : reader.GetValue(9),
                    reader.IsDBNull(10) ? null : reader.GetString(10),
                    reader.IsDBNull(11) ? null : reader.GetString(11)));
            }
        }

        long auSeq = 1;
        foreach (var row in auditRows)
        {
            var newId = PrefixedIdRules.IsValid("AU", row.OldId) ? row.OldId : PrefixedIdRules.Format("AU", auSeq++);
            var mappedUserId = FormatScalarForeignId("U", row.UserId);
            var mappedClientId = FormatScalarForeignId("C", row.ClientId);
            await using var ins = conn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = $"""
                INSERT INTO "{auditTemp}" ("Id","Timestamp","UserId","UserName","Role","Action","EntityType","EntityId","Description","ClientId","PreviousState","NewState")
                VALUES (@id,@ts,@uid,@un,@role,@act,@et,@eid,@desc,@cid,@prev,@next);
                """;
            AddParam(ins, "@id", newId);
            AddParam(ins, "@ts", row.Ts);
            AddParam(ins, "@uid", (object?)mappedUserId ?? DBNull.Value);
            AddParam(ins, "@un", row.UserName);
            AddParam(ins, "@role", row.Role == "FocalPerson" ? "Focal Person" : row.Role);
            AddParam(ins, "@act", row.Action);
            AddParam(ins, "@et", row.EntityType);
            AddParam(ins, "@eid", row.EntityId);
            AddParam(ins, "@desc", row.Desc);
            AddParam(ins, "@cid", (object?)mappedClientId ?? DBNull.Value);
            AddParam(ins, "@prev", (object?)row.Prev ?? DBNull.Value);
            AddParam(ins, "@next", (object?)row.Next ?? DBNull.Value);
            await ins.ExecuteNonQueryAsync();
        }
        await ExecAsync(conn, "DROP TABLE \"AuditEntries\";", tx);
        await ExecAsync(conn, $"ALTER TABLE \"{auditTemp}\" RENAME TO \"AuditEntries\";", tx);
        foreach (var auditIdx in AuditIndexes)
            await ExecAsync(conn, auditIdx, tx);
        report.TablesRebuilt.Add("AuditEntries");
    }

    private static string FormatIdSelectExpression(string tableName, string col)
    {
        if (col == "Id")
        {
            var p = PrefixedIdCatalog.ForTable(tableName).Prefix;
            return SqliteFormatPrefixedExpr(p, "\"Id\"");
        }

        string? fkPrefix = (tableName, col) switch
        {
            ("SectorAssignments", "UserId") => "U",
            ("SectorAssignments", "AssignedById") => "U",
            ("Clients", "AssignedFocalPersonId") => "U",
            ("Documents", "ClientId") => "C",
            ("IntakeForms", "ClientId") => "C",
            ("IntakeForms", "ReviewedById") => "U",
            ("IntakeForms", "EncodedByUserId") => "U",
            ("FamilyMembers", "IntakeFormId") => "IF",
            ("IncomeSources", "IntakeFormId") => "IF",
            ("Referrals", "ClientId") => "C",
            ("Referrals", "IntakeFormId") => "IF",
            ("Referrals", "CreatedById") => "U",
            ("Communications", "ClientId") => "C",
            ("Communications", "RecordedById") => "U",
            ("CaseStatusHistory", "ClientId") => "C",
            ("CaseStatusHistory", "ChangedById") => "U",
            ("Reports", "FocalPersonId") => "U",
            ("Reports", "ApprovedById") => "U",
            ("ReportClients", "ReportId") => "RP",
            ("ReportClients", "SourceClientId") => "C",
            ("MlModelArtifacts", "TrainedByUserId") => "U",
            ("AnalyticsPredictions", "ModelArtifactId") => "MMA",
            ("AnalyticsPredictions", "GeneratedByUserId") => "U",
            _ => null
        };

        return fkPrefix is null ? $"\"{col}\"" : SqliteFormatPrefixedExpr(fkPrefix, $"\"{col}\"");
    }

    private static string SqliteFormatPrefixedExpr(string prefix, string colSql) =>
        $"CASE WHEN {colSql} IS NULL THEN NULL " +
        $"WHEN CAST({colSql} AS TEXT) LIKE '{prefix}%' THEN CAST({colSql} AS TEXT) " +
        $"ELSE '{prefix}' || CASE WHEN LENGTH(CAST({colSql} AS TEXT)) >= 5 THEN CAST({colSql} AS TEXT) ELSE SUBSTR('00000' || CAST({colSql} AS TEXT), -5) END END";

    private static string? FormatScalarForeignId(string prefix, object? raw)
    {
        if (raw is null || raw == DBNull.Value) return null;
        var s = Convert.ToString(raw, CultureInfo.InvariantCulture)?.Trim() ?? "";
        if (s.Length == 0) return null;
        if (PrefixedIdRules.IsValid(prefix, s)) return s;
        return long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var num) && num > 0
            ? PrefixedIdRules.Format(prefix, num)
            : s;
    }

    private static async Task ValidateLegacyUserRolesAsync(DbConnection conn, DbTransaction tx)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        var cols = await GetColumnTypesAsync(conn, "Users", tx);
        if (!cols.ContainsKey("Role")) return;

        cmd.CommandText = "SELECT DISTINCT COALESCE(\"Role\", '') FROM \"Users\";";
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var rawRole = reader.GetString(0);
            if (!RoleCatalog.TryMapLegacyRoleValue(rawRole, out _))
                throw new InvalidOperationException($"Unrecognized legacy user role value '{rawRole}' encountered during Roles migration.");
        }
    }

    private static async Task EnsureRolesTableExistsAsync(DbConnection conn, DbTransaction? tx)
    {
        var roleSpec = Specs.First(s => s.Name == "Roles");
        await ExecAsync(conn, $"CREATE TABLE IF NOT EXISTS \"Roles\" (\n{roleSpec.CreateColumnsSql}\n);", tx);
        foreach (var idx in roleSpec.IndexStatements) await ExecAsync(conn, idx, tx);
    }

    private static async Task EnsureSeededRolesSqliteAsync(DbConnection conn, DbTransaction? tx)
    {
        foreach (var (roleId, roleName, desc) in RoleCatalog.SeedRoles)
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT OR IGNORE INTO \"Roles\" (\"RoleId\", \"RoleName\", \"Description\", \"CreatedAt\") VALUES (@id, @name, @desc, @ts);";
            AddParam(cmd, "@id", roleId);
            AddParam(cmd, "@name", roleName);
            AddParam(cmd, "@desc", desc);
            AddParam(cmd, "@ts", "2025-01-01 00:00:00");
            await cmd.ExecuteNonQueryAsync();
        }
    }

    private static async Task EnsureAnalyticsTablesIfMissingAsync(DbConnection conn)
    {
        var mlExists = Convert.ToInt64(await ExecuteScalarAsync(conn, null,
            "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='MlModelArtifacts';"), CultureInfo.InvariantCulture) > 0;
        if (!mlExists)
        {
            await ExecAsync(conn, """
                CREATE TABLE IF NOT EXISTS "MlModelArtifacts" (
                    "Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                    "ModelKey" TEXT NOT NULL DEFAULT '',
                    "ModelName" TEXT NOT NULL DEFAULT '',
                    "Algorithm" TEXT NOT NULL DEFAULT '',
                    "TargetVariable" TEXT NOT NULL DEFAULT '',
                    "FeatureSchemaVersion" TEXT NOT NULL DEFAULT 'una-ml-v1',
                    "ArtifactVersion" TEXT NOT NULL DEFAULT '1.0.0',
                    "DatasetSource" TEXT NOT NULL DEFAULT '',
                    "DatasetVersion" TEXT NOT NULL DEFAULT '',
                    "ValidationStatus" TEXT NOT NULL DEFAULT 'Demonstration Only',
                    "IsActive" INTEGER NOT NULL DEFAULT 0,
                    "TrainedAtUtc" TEXT NOT NULL,
                    "TrainedByUserId" INTEGER NULL,
                    "TrainedByName" TEXT NOT NULL DEFAULT '',
                    "TrainingRecordCount" INTEGER NOT NULL DEFAULT 0,
                    "TestingRecordCount" INTEGER NOT NULL DEFAULT 0,
                    "RandomSeed" INTEGER NULL,
                    "ParametersJson" TEXT NOT NULL DEFAULT '{}',
                    "BaselineSummary" TEXT NOT NULL DEFAULT '',
                    "EvaluationMetricsJson" TEXT NOT NULL DEFAULT '{}',
                    "KnownLimitations" TEXT NOT NULL DEFAULT '',
                    "ArtifactFilePath" TEXT NOT NULL DEFAULT '',
                    "ArtifactChecksum" TEXT NOT NULL DEFAULT '',
                    "SerializedPayloadJson" TEXT NOT NULL DEFAULT '{}'
                );
                """);
        }

        var predExists = Convert.ToInt64(await ExecuteScalarAsync(conn, null,
            "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='AnalyticsPredictions';"), CultureInfo.InvariantCulture) > 0;
        if (!predExists)
        {
            await ExecAsync(conn, """
                CREATE TABLE IF NOT EXISTS "AnalyticsPredictions" (
                    "Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                    "ModelArtifactId" INTEGER NOT NULL,
                    "PredictionKind" TEXT NOT NULL DEFAULT '',
                    "ForecastHorizon" TEXT NOT NULL DEFAULT '',
                    "ForecastPeriodLabel" TEXT NOT NULL DEFAULT '',
                    "PredictedAtUtc" TEXT NOT NULL,
                    "ArtifactVersion" TEXT NOT NULL DEFAULT '',
                    "FeatureSchemaVersion" TEXT NOT NULL DEFAULT '',
                    "RecommendationRuleVersion" TEXT NOT NULL DEFAULT '',
                    "IsDemonstration" INTEGER NOT NULL DEFAULT 1,
                    "GeneratedByUserId" INTEGER NULL,
                    "OutputSummaryJson" TEXT NOT NULL DEFAULT '{}'
                );
                """);
        }
    }

    private static async Task EnsureLegacyMissingColumnsAsync(DbConnection conn, DatabaseIntegrityReport report)
    {
        async Task<HashSet<string>> ColumnsAsync(string table)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"PRAGMA table_info('{table}');";
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync()) set.Add(reader.GetString(1));
            return set;
        }

        async Task AddColumnIfMissingAsync(HashSet<string> cols, string table, string col, string def)
        {
            if (cols.Contains(col)) return;
            await ExecAsync(conn, $"ALTER TABLE \"{table}\" ADD COLUMN \"{col}\" {def};");
            cols.Add(col);
            report.ColumnsAdded.Add($"{table}.{col}");
        }

        var userCols = await ColumnsAsync("Users");
        await AddColumnIfMissingAsync(userCols, "Users", "StaffId", "TEXT NOT NULL DEFAULT ''");
        await AddColumnIfMissingAsync(userCols, "Users", "Username", "TEXT NOT NULL DEFAULT ''");
        await AddColumnIfMissingAsync(userCols, "Users", "FirstName", "TEXT NOT NULL DEFAULT ''");
        await AddColumnIfMissingAsync(userCols, "Users", "MiddleName", "TEXT NOT NULL DEFAULT ''");
        await AddColumnIfMissingAsync(userCols, "Users", "LastName", "TEXT NOT NULL DEFAULT ''");
        await AddColumnIfMissingAsync(userCols, "Users", "Suffix", "TEXT NOT NULL DEFAULT ''");
        await AddColumnIfMissingAsync(userCols, "Users", "ContactNumber", "TEXT NOT NULL DEFAULT ''");
        await AddColumnIfMissingAsync(userCols, "Users", "IsActive", "INTEGER NOT NULL DEFAULT 1");
        await AddColumnIfMissingAsync(userCols, "Users", "RequiresPasswordChange", "INTEGER NOT NULL DEFAULT 0");
        await AddColumnIfMissingAsync(userCols, "Users", "LastLoginAt", "TEXT NULL");
        await AddColumnIfMissingAsync(userCols, "Users", "PasswordChangedAt", "TEXT NULL");
        await AddColumnIfMissingAsync(userCols, "Users", "DeactivatedAt", "TEXT NULL");
        await AddColumnIfMissingAsync(userCols, "Users", "SessionVersion", "INTEGER NOT NULL DEFAULT 1");

        var assignCols = await ColumnsAsync("SectorAssignments");
        await AddColumnIfMissingAsync(assignCols, "SectorAssignments", "PreviousSector", "TEXT NULL");

        var clientCols = await ColumnsAsync("Clients");
        await AddColumnIfMissingAsync(clientCols, "Clients", "Pcn", "TEXT NOT NULL DEFAULT ''");
        await AddColumnIfMissingAsync(clientCols, "Clients", "Extension", "TEXT NOT NULL DEFAULT ''");
        await AddColumnIfMissingAsync(clientCols, "Clients", "DateOfBirth", "TEXT NULL");
        await AddColumnIfMissingAsync(clientCols, "Clients", "BirthdateUnknown", "INTEGER NOT NULL DEFAULT 0");
        await AddColumnIfMissingAsync(clientCols, "Clients", "HouseNumberStreet", "TEXT NOT NULL DEFAULT ''");
        await AddColumnIfMissingAsync(clientCols, "Clients", "Barangay", "TEXT NOT NULL DEFAULT ''");
        await AddColumnIfMissingAsync(clientCols, "Clients", "CityMunicipality", "TEXT NOT NULL DEFAULT ''");
        await AddColumnIfMissingAsync(clientCols, "Clients", "ProvinceDistrict", "TEXT NOT NULL DEFAULT ''");
        await AddColumnIfMissingAsync(clientCols, "Clients", "Region", "TEXT NOT NULL DEFAULT ''");
        await AddColumnIfMissingAsync(clientCols, "Clients", "RepresentativeName", "TEXT NOT NULL DEFAULT ''");

        var intakeCols = await ColumnsAsync("IntakeForms");
        await AddColumnIfMissingAsync(intakeCols, "IntakeForms", "IntakeCode", "TEXT NOT NULL DEFAULT ''");
        await AddColumnIfMissingAsync(intakeCols, "IntakeForms", "Status", "TEXT NOT NULL DEFAULT 'Draft'");
        await AddColumnIfMissingAsync(intakeCols, "IntakeForms", "SubmittedAt", "TEXT NULL");
        await AddColumnIfMissingAsync(intakeCols, "IntakeForms", "ReviewedAt", "TEXT NULL");
        await AddColumnIfMissingAsync(intakeCols, "IntakeForms", "ReviewedById", "INTEGER NULL");
        await AddColumnIfMissingAsync(intakeCols, "IntakeForms", "ReviewedByName", "TEXT NULL");
        await AddColumnIfMissingAsync(intakeCols, "IntakeForms", "EncodedByUserId", "INTEGER NULL");
        await AddColumnIfMissingAsync(intakeCols, "IntakeForms", "EncodedByName", "TEXT NOT NULL DEFAULT ''");
        await AddColumnIfMissingAsync(intakeCols, "IntakeForms", "Visit", "TEXT NOT NULL DEFAULT '{}'");
        await AddColumnIfMissingAsync(intakeCols, "IntakeForms", "Consent", "TEXT NOT NULL DEFAULT '{}'");
        await AddColumnIfMissingAsync(intakeCols, "IntakeForms", "PreviousAidEntries", "TEXT NOT NULL DEFAULT '[]'");
        await AddColumnIfMissingAsync(intakeCols, "IntakeForms", "AssistanceEntries", "TEXT NOT NULL DEFAULT '[]'");
        await AddColumnIfMissingAsync(intakeCols, "IntakeForms", "SixMonthIncomes", "TEXT NOT NULL DEFAULT '[]'");

        var referralCols = await ColumnsAsync("Referrals");
        await AddColumnIfMissingAsync(referralCols, "Referrals", "IntakeFormId", "INTEGER NULL");
    }

    private static async Task<HashSet<string>> DetectOrphansNonDestructivelyAsync(
        DbConnection conn,
        IReadOnlyList<TableSpec> candidates,
        DatabaseIntegrityReport report)
    {
        var blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var spec in candidates)
        {
            foreach (var fk in spec.ForeignKeys)
            {
                if (fk.ToTable == "Roles") continue;
                var sql = $"""
                    SELECT COUNT(*) FROM "{spec.Name}" t
                    WHERE t."{fk.FromColumn}" IS NOT NULL
                      AND NOT EXISTS (SELECT 1 FROM "{fk.ToTable}" p WHERE p."{fk.ToColumn}" = t."{fk.FromColumn}");
                    """;
                var orphanCount = Convert.ToInt32(await ExecuteScalarAsync(conn, null, sql), CultureInfo.InvariantCulture);
                if (orphanCount > 0)
                {
                    blocked.Add(spec.Name);
                    report.OrphanWarnings.Add(
                        $"Detected {orphanCount} orphaned record(s) in {spec.Name}.{fk.FromColumn} missing parent {fk.ToTable}.{fk.ToColumn}; preserved records without forcing destructive cleanup.");
                }
            }

            if (spec.Name == "Referrals")
            {
                var crossClientCount = Convert.ToInt32(await ExecuteScalarAsync(conn, null, """
                    SELECT COUNT(*) FROM "Referrals" r
                    INNER JOIN "IntakeForms" i ON i."Id" = r."IntakeFormId"
                    WHERE r."IntakeFormId" IS NOT NULL AND r."ClientId" <> i."ClientId";
                    """), CultureInfo.InvariantCulture);
                if (crossClientCount > 0)
                {
                    blocked.Add("Referrals");
                    report.OrphanWarnings.Add(
                        $"Detected {crossClientCount} referral record(s) whose ClientId mismatches IntakeForm.ClientId; preserved for manual review.");
                }
            }
        }

        return blocked;
    }

    private static async Task<bool> DetectPcnAnomaliesNonDestructivelyAsync(
        DbConnection conn,
        DatabaseIntegrityReport report)
    {
        var missingIds = new List<string>();
        var nonEmpty = new List<(string Id, string Pcn)>();

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT \"Id\", \"Pcn\" FROM \"Clients\" ORDER BY \"Id\";";
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var id = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? "";
                var pcn = reader.IsDBNull(1) ? "" : reader.GetString(1).Trim();
                if (pcn.Length == 0)
                    missingIds.Add(id);
                else
                    nonEmpty.Add((id, pcn));
            }
        }

        report.MissingPcnCount = missingIds.Count;
        if (missingIds.Count > 0)
        {
            var sampleIds = string.Join(", ", missingIds.Take(10));
            var suffix = missingIds.Count > 10 ? ", ..." : "";
            report.PcnWarnings.Add(
                $"Detected {missingIds.Count} client record(s) with missing Program Client Number (PCN) (Client Id(s): {sampleIds}{suffix}); preserved records without auto-regeneration.");
        }

        var exactDupGroups = nonEmpty
            .GroupBy(x => x.Pcn, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .ToList();

        foreach (var g in exactDupGroups)
        {
            report.PcnWarnings.Add(
                $"Detected exact duplicate PCN '{g.Key}' across client record Id(s): {string.Join(", ", g.Select(x => x.Id))}; preserved existing records and deferred unique DB index enforcement.");
        }

        var exactKeys = exactDupGroups.Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        var normalizedDupGroups = nonEmpty
            .GroupBy(x => PcnRules.NormalizeKey(x.Pcn), StringComparer.Ordinal)
            .Where(g => g.Key.Length > 0 && g.Count() > 1)
            .ToList();

        foreach (var g in normalizedDupGroups)
        {
            if (g.Select(x => x.Pcn).Distinct(StringComparer.Ordinal).Count() > 1 || !exactKeys.Contains(g.First().Pcn))
            {
                report.PcnWarnings.Add(
                    $"Detected formatted duplicate PCN variants ({string.Join(", ", g.Select(x => $"#{x.Id}: '{x.Pcn}'"))}); preserved records without automatic merge.");
            }
        }

        return exactDupGroups.Count > 0;
    }

    private static async Task EnsurePcnIndexAsync(DbConnection conn, DatabaseIntegrityReport report, bool hasExactDuplicatePcn)
    {
        if (!hasExactDuplicatePcn)
        {
            if (await HasIndexAsync(conn, "Clients", "IX_Clients_Pcn") && !await HasUniqueIndexAsync(conn, "Clients", "IX_Clients_Pcn"))
                await ExecAsync(conn, "DROP INDEX IF EXISTS \"IX_Clients_Pcn\";");

            await ExecAsync(conn, "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_Clients_Pcn\" ON \"Clients\" (\"Pcn\") WHERE \"Pcn\" <> '';");
            report.UniquePcnConstraintApplied = true;
        }
        else
        {
            if (!await HasIndexAsync(conn, "Clients", "IX_Clients_Pcn"))
                await ExecAsync(conn, "CREATE INDEX IF NOT EXISTS \"IX_Clients_Pcn\" ON \"Clients\" (\"Pcn\");");
            report.UniquePcnConstraintApplied = false;
        }
    }

    private static async Task EnsureLegacyUserIdentityBackfillAsync(DbConnection conn)
    {
        var users = new List<(string RawId, long NumId, string StaffId, string Username, string First, string Last, string Name, string Email)>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT \"Id\", \"StaffId\", \"Username\", \"FirstName\", \"LastName\", \"Name\", \"Email\" FROM \"Users\" ORDER BY \"Id\";";
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var rawId = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? "";
                var numId = PrefixedIdRules.ExtractTrailingDigitsOrDefault(rawId, 0);
                users.Add((
                    rawId,
                    numId,
                    reader.IsDBNull(1) ? "" : reader.GetString(1).Trim(),
                    reader.IsDBNull(2) ? "" : reader.GetString(2).Trim(),
                    reader.IsDBNull(3) ? "" : reader.GetString(3).Trim(),
                    reader.IsDBNull(4) ? "" : reader.GetString(4).Trim(),
                    reader.IsDBNull(5) ? "" : reader.GetString(5).Trim(),
                    reader.IsDBNull(6) ? "" : reader.GetString(6).Trim()));
            }
        }

        if (users.Count == 0) return;

        var usedStaffIds = users.Where(u => u.StaffId.Length > 0).Select(u => u.StaffId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var usedUsernames = users.Where(u => u.Username.Length > 0).Select(u => u.Username.ToLowerInvariant()).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var u in users)
        {
            var nextStaffId = u.StaffId;
            if (nextStaffId.Length == 0)
            {
                nextStaffId = $"STF-{u.NumId:0000}";
                if (!usedStaffIds.Add(nextStaffId))
                    nextStaffId = $"STF-{u.NumId:0000}-{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}";
                usedStaffIds.Add(nextStaffId);
            }

            var nextUsername = u.Username;
            if (nextUsername.Length == 0)
            {
                var at = u.Email.IndexOf('@');
                var rawBase = (at > 0 ? u.Email[..at] : $"user{u.NumId}").ToLowerInvariant();
                var sanitized = new string(rawBase.Where(ch => char.IsLetterOrDigit(ch) || ch is '.' or '_' or '-').ToArray());
                if (sanitized.Length < 3) sanitized = $"staff{u.NumId:000}";
                nextUsername = sanitized;
                if (!usedUsernames.Add(nextUsername))
                {
                    nextUsername = $"{sanitized}.{u.NumId}";
                    usedUsernames.Add(nextUsername);
                }
            }

            var nextFirst = u.First;
            var nextLast = u.Last;
            if (nextFirst.Length == 0 && nextLast.Length == 0 && u.Name.Length > 0)
            {
                (nextFirst, _, nextLast, _) = AccountCredentialRules.ParseLegacyFullName(u.Name);
            }

            if (nextStaffId != u.StaffId || nextUsername != u.Username || nextFirst != u.First || nextLast != u.Last)
            {
                await using var upd = conn.CreateCommand();
                upd.CommandText = "UPDATE \"Users\" SET \"StaffId\" = @sid, \"Username\" = @un, \"FirstName\" = @fn, \"LastName\" = @ln WHERE CAST(\"Id\" AS TEXT) = @id;";
                AddParam(upd, "@sid", nextStaffId);
                AddParam(upd, "@un", nextUsername);
                AddParam(upd, "@fn", nextFirst);
                AddParam(upd, "@ln", nextLast);
                AddParam(upd, "@id", u.RawId);
                await upd.ExecuteNonQueryAsync();
            }
        }
    }

    private static async Task EnsureUserIndexesAsync(DbConnection conn)
    {
        var dupStaff = Convert.ToInt32(await ExecuteScalarAsync(conn, null,
            "SELECT COUNT(*) FROM (SELECT \"StaffId\" FROM \"Users\" WHERE \"StaffId\" <> '' GROUP BY \"StaffId\" HAVING COUNT(*) > 1);"), CultureInfo.InvariantCulture);
        if (dupStaff == 0)
            await ExecAsync(conn, "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_Users_StaffId\" ON \"Users\" (\"StaffId\") WHERE \"StaffId\" <> '';");

        var dupUsername = Convert.ToInt32(await ExecuteScalarAsync(conn, null,
            "SELECT COUNT(*) FROM (SELECT \"Username\" FROM \"Users\" WHERE \"Username\" <> '' GROUP BY \"Username\" HAVING COUNT(*) > 1);"), CultureInfo.InvariantCulture);
        if (dupUsername == 0)
            await ExecAsync(conn, "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_Users_Username\" ON \"Users\" (\"Username\") WHERE \"Username\" <> '';");
    }

    private static async Task<Dictionary<string, string>> GetColumnTypesAsync(DbConnection conn, string table, DbTransaction? tx = null)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"PRAGMA table_info('{table}');";
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            dict[reader.GetString(1)] = reader.IsDBNull(2) ? "" : reader.GetString(2);
        }
        return dict;
    }

    private static async Task<List<ForeignKeyExpectation>> ReadForeignKeysAsync(DbConnection conn, string table)
    {
        var list = new List<ForeignKeyExpectation>();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"PRAGMA foreign_key_list('{table}');";
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var toTable = reader.GetString(2);
            var fromCol = reader.GetString(3);
            var toCol = reader.GetString(4);
            var onDelete = reader.GetString(6).ToUpperInvariant();
            list.Add(new ForeignKeyExpectation(fromCol, toTable, toCol, onDelete));
        }
        return list;
    }

    private static async Task<bool> HasIndexAsync(DbConnection conn, string table, string indexName)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"PRAGMA index_list('{table}');";
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            if (string.Equals(reader.GetString(1), indexName, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static async Task<bool> HasUniqueIndexAsync(DbConnection conn, string table, string indexName)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"PRAGMA index_list('{table}');";
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            if (string.Equals(reader.GetString(1), indexName, StringComparison.OrdinalIgnoreCase)
                && reader.GetInt32(2) == 1)
                return true;
        }
        return false;
    }

    private static async Task<int> CountForeignKeyCheckViolationsAsync(DbConnection conn, DbTransaction? tx)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "PRAGMA foreign_key_check;";
        var count = 0;
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync()) count++;
        return count;
    }

    private static void AddParam(DbCommand cmd, string name, object value)
    {
        var p = cmd.CreateParameter();
        p.ParameterName = name;
        p.Value = value;
        cmd.Parameters.Add(p);
    }

    private static async Task ExecAsync(DbConnection conn, string sql, DbTransaction? tx = null)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<object?> ExecuteScalarAsync(DbConnection conn, DbTransaction? tx, string sql)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        return await cmd.ExecuteScalarAsync();
    }

    private static async Task<string?> ReadScalarStringAsync(DbConnection conn, string sql)
    {
        var obj = await ExecuteScalarAsync(conn, null, sql);
        return obj?.ToString();
    }
}
