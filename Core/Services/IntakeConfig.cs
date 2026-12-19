using UNAFinal.Core.Common;
using UNAFinal.Core.Domain;

namespace UNAFinal.Core.Services;

public enum ReportingOwnershipMode
{
    AssignedFocalPersonOnly,
    IncludePermittedSectorCaseload
}

/// <summary>
/// Configurable office policy rules for DSWD Field Office XI CBSS intake.
/// Rules not yet formally finalized by CBSS remain configurable here and are listed for confirmation.
/// </summary>
public sealed class IntakeOfficeConfig
{
    public string DefaultOffice { get; set; } = "Field Office XI";

    /// <summary>Enforce existing sector-specific document verification before intake completion.</summary>
    public bool RequireDocumentVerification { get; set; } = true;

    /// <summary>
    /// Configurable sector-specific document requirements confirmed by CBSS.
    /// Empty by default; falls back to <see cref="Lists.RequiredDocuments"/> until CBSS confirms per-sector lists.
    /// </summary>
    public Dictionary<string, string[]> SectorDocumentRequirements { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<string> GetRequiredDocumentsForSector(string? sector)
    {
        if (!string.IsNullOrWhiteSpace(sector)
            && SectorDocumentRequirements.TryGetValue(sector, out var configured)
            && configured is { Length: > 0 })
        {
            var normalized = configured
                .Select(Text.NormalizeSpaces)
                .Where(x => x.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (normalized.Count > 0)
                return normalized;
        }
        return Lists.RequiredDocuments;
    }

    public bool HasConfirmedSectorDocuments(string? sector) =>
        !string.IsNullOrWhiteSpace(sector)
        && SectorDocumentRequirements.TryGetValue(sector, out var configured)
        && configured is { Length: > 0 };

    /// <summary>
    /// Controls who claims accomplishment reporting credit when a Focal Person views or assists a client
    /// within their assigned sector. Default AssignedFocalPersonOnly prevents cross-focal duplicate counting.
    /// </summary>
    public ReportingOwnershipMode ReportingOwnership { get; set; } = ReportingOwnershipMode.AssignedFocalPersonOnly;

    /// <summary>
    /// Whether a case with completed intake (and no required external referral) may advance directly from
    /// Ready for Intake to In Progress without creating an external referral.
    /// Remains disabled (false) until formally confirmed by CBSS.
    /// </summary>
    public bool AllowDirectAssistanceWithoutReferral { get; set; } = false;

    /// <summary>Whether UNA automatically assigns a system-generated PCN for new clients upon registration.</summary>
    public bool AutoAssignTemporaryPcnForNewClient { get; set; } = true;

    /// <summary>Minimum row capacity presented across Page 1 (1-5) and Page 2 (6-20).</summary>
    public int ContinuationRowTarget { get; set; } = 20;

    /// <summary>
    /// Centrally configurable official DSWD Step 6 fund source choices rendered before "Others (Please specify)".
    /// Defaults strictly to "CBSS GRANTS" until CBSS confirms additional official fund sources.
    /// </summary>
    public List<string> FundSourceOptions { get; set; } = new(IntakeLists.DefaultFundSources);

    public IReadOnlyList<string> GetFundSourceOptions() =>
        FundSourceOptions
            .Select(Text.NormalizeSpaces)
            .Where(x => x.Length > 0 && !IsReservedOtherFundSourceText(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    public string? TryMatchConfiguredFundSource(string? value)
    {
        var clean = Text.NormalizeSpaces(value);
        return clean.Length == 0
            ? null
            : GetFundSourceOptions().FirstOrDefault(o => string.Equals(o, clean, StringComparison.OrdinalIgnoreCase));
    }

    public bool IsConfiguredFundSource(string? value) => TryMatchConfiguredFundSource(value) is not null;

    public static bool IsReservedOtherFundSourceText(string? value)
    {
        var clean = Text.NormalizeSpaces(value);
        return string.Equals(clean, "Others", StringComparison.OrdinalIgnoreCase)
            || string.Equals(clean, IntakeLists.FundSourceOtherLabel, StringComparison.OrdinalIgnoreCase)
            || string.Equals(clean, IntakeLists.FundSourceOtherValue, StringComparison.OrdinalIgnoreCase)
            || string.Equals(clean, IntakeLists.FundSourcePlaceholderLabel, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether the exact 3-month overlap falls into '3 months or less' (inclusive) pending CBSS confirmation.</summary>
    public string DiseaseDurationThreeMonthRule { get; set; } = "3 months or less is inclusive (<= 3 months); > 3 to 12 months is '3 months to a year' (confirm with CBSS).";

    /// <summary>Reporting period assumed for Combined Family Income until formally specified by CBSS.</summary>
    public string CombinedIncomePeriod { get; set; } = "Monthly (confirm exact reporting period with CBSS)";

    /// <summary>Permitted target-sector combinations; empty allows any combination selected by staff until CBSS confirms exclusions.</summary>
    public bool RestrictTargetSectorCombinations { get; set; } = false;

    /// <summary>Allow reported integer age when birthdate is unknown.</summary>
    public bool AllowReportedAgeWhenBirthdateUnknown { get; set; } = true;

    /// <summary>Office-approved consent &amp; declaration text displayed in Step 6.</summary>
    public string ConsentDeclarationText { get; set; } =
        "I hereby certify that all information provided in this Information Sheet and General Intake Sheet is true, " +
        "complete, and accurate to the best of my knowledge, and I consent to the processing and verification of my " +
        "personal data by the Department of Social Welfare and Development (DSWD) Field Office XI — Community-Based " +
        "Services Section (CBSS) solely for social welfare assistance assessment and service delivery.";

    /// <summary>Summary of open CBSS policy decisions surfaced in Review &amp; documentation.</summary>
    public static readonly IReadOnlyList<string> PendingCbssConfirmations = new[]
    {
        "Required fields per step and any permitted exceptions (e.g., unknown birthdate, optional middle name/extension).",
        "Program Client Number (PCN) format and retention governance for UNA-registered clients (internal identifier; not linked to PhilSys).",
        "Allowed/disallowed Target Sector code combinations (FHONA, WEDC, PWD, CNSP, SC, YNSP, PLHIV).",
        "Exact reporting period for Combined Family Income in GIS Section I.",
        "Exact 3-month boundary between 'Recently diagnosed (3 months or less)' and '3 months to a year'.",
        "Official office-approved declaration and consent wording and records retention reference format.",
        "Designated reviewing/approving authority roles and sign-off workflow after intake submission.",
        "Accomplishment reporting ownership when Focal Persons share sector visibility (currently AssignedFocalPersonOnly to prevent double counting).",
        "Authorized case-reopening workflow and required approvals when a Closed client returns for new assistance.",
        "Sector-specific documentary requirements (currently using the default 5-item CBSS fallback checklist until confirmed per sector).",
        "Direct assistance transition from Ready for Intake to In Progress without external referral (architected via AllowDirectAssistanceWithoutReferral; disabled until confirmed by CBSS)."
    };
}
