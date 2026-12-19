using System.ComponentModel.DataAnnotations.Schema;
using UNAFinal.Core.Common;

namespace UNAFinal.Core.Domain;

/// <summary>Dedicated authorization role entity stored in dbo.Roles.</summary>
public class Role
{
    public string RoleId { get; set; } = "";
    public string RoleName { get; set; } = "";
    public string? Description { get; set; }
    public DateTime CreatedAt { get; set; }

    public List<User> Users { get; set; } = new();
}

public class User
{
    public string Id { get; set; } = "";
    /// <summary>Auto-generated immutable system Staff ID (e.g., STF-0001).</summary>
    public string StaffId { get; set; } = "";
    /// <summary>Unique lowercase username used for authentication alongside Email.</summary>
    public string Username { get; set; } = "";
    public string FirstName { get; set; } = "";
    public string MiddleName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string Suffix { get; set; } = "";
    public string Name { get; set; } = "";
    public string Email { get; set; } = "";
    public string ContactNumber { get; set; } = "";
    /// <summary>BCrypt hash (work factor 12) or supported legacy hash pending login upgrade. Never plaintext.</summary>
    public string PasswordHash { get; set; } = "";
    /// <summary>Foreign key to dbo.Roles.RoleId (R00001 = Administrator, R00002 = Focal Person).</summary>
    public string RoleId { get; set; } = RoleIds.FocalPerson;
    public Role? RoleNavigation { get; set; }

    /// <summary>Convenience role enum mapped strictly via RoleId; not persisted as a duplicate column in dbo.Users.</summary>
    [NotMapped]
    public UserRole Role
    {
        get => RoleCatalog.ToEnum(RoleId);
        set => RoleId = RoleCatalog.ToRoleId(value);
    }

    public string Position { get; set; } = "";
    /// <summary>Current single active sector assignment for Focal Persons; null for administrators.</summary>
    public string? Sector { get; set; }
    public bool IsActive { get; set; } = true;
    /// <summary>True when created with or reset to a temporary password requiring change upon next sign-in.</summary>
    public bool RequiresPasswordChange { get; set; }
    public DateTime? LastLoginAt { get; set; }
    public DateTime? PasswordChangedAt { get; set; }
    public DateTime? DeactivatedAt { get; set; }
    /// <summary>Monotonically incremented on deactivation or password reset/change to invalidate active sessions.</summary>
    public int SessionVersion { get; set; } = 1;
    public DateTime CreatedAt { get; set; }

    public static string FormatStaffId(string userId)
    {
        var numeric = PrefixedIdRules.ExtractTrailingDigitsOrDefault(userId, 0);
        return numeric >= 10_000
            ? $"STF-{numeric}"
            : $"STF-{numeric:0000}";
    }
}

/// <summary>History of sector assignments. The current one mirrors User.Sector.</summary>
public class SectorAssignment
{
    public string Id { get; set; } = "";
    public string UserId { get; set; } = "";
    public string Sector { get; set; } = "";
    public string? PreviousSector { get; set; }
    public string AssignedById { get; set; } = "";
    public string AssignedByName { get; set; } = "";
    public DateTime AssignedAt { get; set; }
    public bool IsCurrent { get; set; }
}

public class Client
{
    public string Id { get; set; } = "";
    public string Pcn { get; set; } = "";
    public string FirstName { get; set; } = "";
    public string MiddleName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string Extension { get; set; } = "";
    public string FullName { get; set; } = "";
    public DateTime? DateOfBirth { get; set; }
    public bool BirthdateUnknown { get; set; }
    public int Age { get; set; }
    public string Sex { get; set; } = "";
    public string CivilStatus { get; set; } = "";
    public string Address { get; set; } = "";
    public string HouseNumberStreet { get; set; } = "";
    public string Barangay { get; set; } = "";
    public string CityMunicipality { get; set; } = "";
    public string ProvinceDistrict { get; set; } = "";
    public string Region { get; set; } = "";
    public string ContactNumber { get; set; } = "";
    public string Sector { get; set; } = "";
    public string Concern { get; set; } = "";
    public DateTime RegisteredDate { get; set; }
    public string AssignedFocalPersonId { get; set; } = "";
    public CaseStatus Status { get; set; } = CaseStatus.PendingDocuments;
    public DateTime? ConfirmedDate { get; set; }
    public DateTime? ClosedDate { get; set; }
    public string CaseNotes { get; set; } = "";
    public double ServiceHours { get; set; }
    /// <summary>Individual accomplishment remarks written by the Focal Person.</summary>
    public string AccomplishmentRemarks { get; set; } = "";
    public string RepresentativeName { get; set; } = "";
    public DateTime CreatedAt { get; set; }

    public List<DocumentItem> Documents { get; set; } = new();
    /// <summary>Every visit creates a separate IntakeForm record; earlier visits are preserved.</summary>
    public List<IntakeForm> Intakes { get; set; } = new();
    public List<Communication> Communications { get; set; } = new();
    public List<Referral> Referrals { get; set; } = new();
    public List<CaseStatusHistory> StatusHistory { get; set; } = new();

    public static string DisplayId(string id) => string.IsNullOrWhiteSpace(id) ? "" : id;
}

public class DocumentItem
{
    public string Id { get; set; } = "";
    public string ClientId { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsComplete { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public string? UpdatedByName { get; set; }
}

public class IntakeForm
{
    public string Id { get; set; } = "";
    public string ClientId { get; set; } = "";
    /// <summary>Unique generated visit intake identifier (e.g. INT-20261218-0001).</summary>
    public string IntakeCode { get; set; } = "";
    public IntakeWorkflowStatus Status { get; set; } = IntakeWorkflowStatus.Draft;
    public bool IsCompleted { get; set; }
    public DateTime? CompletedAt { get; set; }
    public DateTime? SubmittedAt { get; set; }
    public DateTime? ReviewedAt { get; set; }
    public string? ReviewedById { get; set; }
    public string? ReviewedByName { get; set; }
    public string? EncodedByUserId { get; set; }
    public string EncodedByName { get; set; } = "";
    public DateTime UpdatedAt { get; set; }

    public VisitDetails Visit { get; set; } = new();
    public InformationSheet Information { get; set; } = new();
    public BeneficiaryInfo Beneficiary { get; set; } = new();
    public PurposeAssistance Purpose { get; set; } = new();
    public IncomeResources Income { get; set; } = new();
    public BudgetExpenses Budget { get; set; } = new();
    public CrisisSeverity Crisis { get; set; } = new();
    public SupportSystems Support { get; set; } = new();
    public ExternalResources External { get; set; } = new();
    public SelfHelp SelfHelp { get; set; } = new();
    public RiskFactors Risks { get; set; } = new();
    public SectorClassification SectorClass { get; set; } = new();
    public Assessment Assessment { get; set; } = new();
    public AssistancePlan Plan { get; set; } = new();
    public ConsentInfo Consent { get; set; } = new();

    public List<PreviousAidEntry> PreviousAidEntries { get; set; } = new();
    public List<AssistanceEntry> AssistanceEntries { get; set; } = new();
    public List<SixMonthIncomeEntry> SixMonthIncomes { get; set; } = new();

    public List<FamilyMember> FamilyMembers { get; set; } = new();
    public List<IncomeSource> IncomeSources { get; set; } = new();

    /// <summary>Chronological formal referrals loaded separately from verified Previous DSWD Assistance Received.</summary>
    [NotMapped]
    public List<HistoricalReferralSummary> HistoricalReferrals { get; set; } = new();
}

public sealed record HistoricalReferralSummary(
    string ReferralId,
    string? IntakeFormId,
    string? IntakeCode,
    string ReceivingOffice,
    DateTime ReferralDate,
    string Notes,
    string StatusLabel = "Formal Referral Recorded (Receipt Not Assumed)");

public class FamilyMember
{
    public string Id { get; set; } = "";
    public string IntakeFormId { get; set; } = "";
    public int SortOrder { get; set; }
    public string Name { get; set; } = "";
    public string Relationship { get; set; } = "";
    public int? Age { get; set; }
    public string Occupation { get; set; } = "";
    public decimal? Income { get; set; }
}

public class IncomeSource
{
    public string Id { get; set; } = "";
    public string IntakeFormId { get; set; } = "";
    public int SortOrder { get; set; }
    public string Source { get; set; } = "";
    public decimal? Amount { get; set; }
}

public class Communication
{
    public string Id { get; set; } = "";
    public string ClientId { get; set; } = "";
    public DateTime Date { get; set; }
    public CommunicationType Type { get; set; }
    public string Notes { get; set; } = "";
    public string RecordedById { get; set; } = "";
    public string RecordedByName { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}

public class Referral
{
    public string Id { get; set; } = "";
    public string ClientId { get; set; } = "";
    /// <summary>Optional link to the specific intake visit that originated this referral; null for legacy unlinked referrals.</summary>
    public string? IntakeFormId { get; set; }
    public string ReceivingOffice { get; set; } = "";
    public DateTime ReferralDate { get; set; }
    public string Notes { get; set; } = "";
    public string CreatedById { get; set; } = "";
    public string CreatedByName { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}

public class CaseStatusHistory
{
    public string Id { get; set; } = "";
    public string ClientId { get; set; } = "";
    public CaseStatus? FromStatus { get; set; }
    public CaseStatus ToStatus { get; set; }
    public string ChangedById { get; set; } = "";
    public string ChangedByName { get; set; } = "";
    public DateTime ChangedAt { get; set; }
    public string Note { get; set; } = "";
}

public class AccomplishmentReport
{
    public string Id { get; set; } = "";
    public string FocalPersonId { get; set; } = "";
    public string FocalPersonName { get; set; } = "";
    public string Sector { get; set; } = "";
    public string Period { get; set; } = "";
    public ReportType Type { get; set; }
    public int TotalClients { get; set; }
    public double TotalServiceHours { get; set; }
    public int ClosedCases { get; set; }
    public string OverallRemarks { get; set; } = "";
    public ReportStatus Status { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? SubmittedAt { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public string? ApprovedById { get; set; }
    public string? ApprovedByName { get; set; }

    public List<AccomplishmentReportClient> Clients { get; set; } = new();
}

/// <summary>Saved snapshot of a client at the time the report was saved or submitted.</summary>
public class AccomplishmentReportClient
{
    public string Id { get; set; } = "";
    public string ReportId { get; set; } = "";
    public string SourceClientId { get; set; } = "";
    public string ClientName { get; set; } = "";
    public string Sector { get; set; } = "";
    public string Concern { get; set; } = "";
    public CaseStatus StatusAtSubmission { get; set; }
    public DateTime RegisteredDate { get; set; }
    public double ServiceHours { get; set; }
    public string Remarks { get; set; } = "";
}

public class AuditEntry
{
    public string Id { get; set; } = "";
    public DateTime Timestamp { get; set; }
    public string? UserId { get; set; }
    public string UserName { get; set; } = "";
    public string Role { get; set; } = "";
    public string Action { get; set; } = "";
    public string EntityType { get; set; } = "";
    public string EntityId { get; set; } = "";
    /// <summary>Description. The token {client} is replaced at read time with a role-appropriate name.</summary>
    public string Description { get; set; } = "";
    /// <summary>Client referenced by {client}; names are never stored in the description.</summary>
    public string? ClientId { get; set; }
    public string? PreviousState { get; set; }
    public string? NewState { get; set; }
}

/// <summary>Versioned predictive model metadata and serialized non-PII artifact (Phase 5K).</summary>
public class MlModelArtifact
{
    public string Id { get; set; } = "";
    public string ModelKey { get; set; } = "";
    public string ModelName { get; set; } = "";
    public string Algorithm { get; set; } = "";
    public string TargetVariable { get; set; } = "";
    public string FeatureSchemaVersion { get; set; } = "una-ml-v1";
    public string ArtifactVersion { get; set; } = "1.0.0";
    public string DatasetSource { get; set; } = "";
    public string DatasetVersion { get; set; } = "";
    public string ValidationStatus { get; set; } = "Demonstration Only";
    public bool IsActive { get; set; }
    public DateTime TrainedAtUtc { get; set; }
    public string? TrainedByUserId { get; set; }
    public string TrainedByName { get; set; } = "";
    public int TrainingRecordCount { get; set; }
    public int TestingRecordCount { get; set; }
    public int? RandomSeed { get; set; }
    public string ParametersJson { get; set; } = "{}";
    public string BaselineSummary { get; set; } = "";
    public string EvaluationMetricsJson { get; set; } = "{}";
    public string KnownLimitations { get; set; } = "";
    public string ArtifactFilePath { get; set; } = "";
    public string ArtifactChecksum { get; set; } = "";
    public string SerializedPayloadJson { get; set; } = "{}";
}

/// <summary>Persisted non-PII analytical forecast / evaluation snapshot log (Phase 5K).</summary>
public class AnalyticsPredictionLog
{
    public string Id { get; set; } = "";
    public string ModelArtifactId { get; set; } = "";
    public string PredictionKind { get; set; } = "";
    public string ForecastHorizon { get; set; } = "";
    public string ForecastPeriodLabel { get; set; } = "";
    public DateTime PredictedAtUtc { get; set; }
    public string ArtifactVersion { get; set; } = "";
    public string FeatureSchemaVersion { get; set; } = "";
    public string RecommendationRuleVersion { get; set; } = "";
    public bool IsDemonstration { get; set; }
    public string? GeneratedByUserId { get; set; }
    public string OutputSummaryJson { get; set; } = "{}";
}

public static class AuditActions
{
    public const string LoginSuccess = "Login Successful";
    public const string LoginFailed = "Login Failed";
    public const string Logout = "Logout";
    public const string ClientCreated = "Client Created";
    public const string ClientUpdated = "Client Updated";
    public const string DocumentUpdated = "Document Updated";
    public const string IntakeCompleted = "Intake Completed";
    public const string IntakeSaved = "Intake Saved";
    public const string IntakeReviewed = "Intake Reviewed";
    public const string ReferralCreated = "Referral Created";
    public const string ReferralUpdated = "Referral Updated";
    public const string CommunicationCreated = "Communication Created";
    public const string CaseNoteUpdated = "Case Note Updated";
    public const string ServiceHoursUpdated = "Service Hours Updated";
    public const string StatusTransition = "Case Status Transition";
    public const string CaseClosed = "Case Closed";
    public const string ClientRemarksUpdated = "Client Remarks Updated";
    public const string DraftCreated = "Report Draft Created";
    public const string DraftUpdated = "Report Draft Updated";
    public const string ReportSubmitted = "Report Submitted";
    public const string ReportApproved = "Report Approved";
    public const string FocalAccountCreated = "Focal Account Created";
    public const string FocalAccountUpdated = "Focal Account Updated";
    public const string FocalAssigned = "Focal Person Assigned";
    public const string FocalSectorReassigned = "Focal Sector Reassigned";
    public const string FocalPasswordReset = "Focal Password Reset";
    public const string PasswordChanged = "Password Changed";
    public const string FocalDeactivated = "Focal Account Deactivated";
    public const string FocalReactivated = "Focal Account Reactivated";
    public const string ExcelExport = "Excel Export";
    public const string PdfExport = "PDF Export";
    public const string ModelTrained = "ML Model Trained";
    public const string ModelActivated = "ML Model Activated";
    public const string ExternalDatasetImported = "External Dataset Imported";
    public const string ForecastGenerated = "Demand Forecast Generated";
    public const string RecommendationGenerated = "Advisory Recommendation Reviewed";

    public static readonly string[] All =
    {
        LoginSuccess, LoginFailed, Logout, ClientCreated, ClientUpdated, DocumentUpdated, IntakeSaved,
        IntakeCompleted, IntakeReviewed, ReferralCreated, ReferralUpdated, CommunicationCreated, CaseNoteUpdated, ServiceHoursUpdated,
        StatusTransition, CaseClosed, ClientRemarksUpdated, DraftCreated, DraftUpdated, ReportSubmitted,
        ReportApproved, FocalAccountCreated, FocalAccountUpdated, FocalAssigned, FocalSectorReassigned,
        FocalPasswordReset, PasswordChanged, FocalDeactivated, FocalReactivated, ExcelExport, PdfExport,
        ModelTrained, ModelActivated, ExternalDatasetImported, ForecastGenerated, RecommendationGenerated
    };
}
