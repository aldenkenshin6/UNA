namespace UNAFinal.Core.Domain;

public enum UserRole
{
    Administrator,
    FocalPerson
}

public enum CaseStatus
{
    PendingDocuments,
    ReadyForIntake,
    Referred,
    InProgress,
    Confirmed,
    Closed
}

public enum ReportStatus
{
    Draft,
    Submitted,
    Approved
}

public enum ReportType
{
    Monthly,
    Quarterly
}

public enum CommunicationType
{
    Call,
    Viber,
    Telephone
}

public enum IntakeWorkflowStatus
{
    Draft,
    SubmittedForReview,
    Reviewed
}

public static class EnumLabels
{
    public static string Label(this UserRole r) => r switch
    {
        UserRole.Administrator => "Administrator",
        _ => "Focal Person"
    };

    public static string Label(this CaseStatus s) => s switch
    {
        CaseStatus.PendingDocuments => "Pending Documents",
        CaseStatus.ReadyForIntake => "Ready for Intake",
        CaseStatus.Referred => "Referred",
        CaseStatus.InProgress => "In Progress",
        CaseStatus.Confirmed => "Confirmed",
        _ => "Closed"
    };

    public static string Label(this IntakeWorkflowStatus s) => s switch
    {
        IntakeWorkflowStatus.Draft => "Draft",
        IntakeWorkflowStatus.SubmittedForReview => "Submitted for Review",
        IntakeWorkflowStatus.Reviewed => "Reviewed",
        _ => s.ToString()
    };

    public static string Label(this ReportStatus s) => s.ToString();
    public static string Label(this ReportType t) => t.ToString();
    public static string Label(this CommunicationType t) => t.ToString();

    public static readonly CaseStatus[] AllStatuses =
        { CaseStatus.PendingDocuments, CaseStatus.ReadyForIntake, CaseStatus.Referred,
          CaseStatus.InProgress, CaseStatus.Confirmed, CaseStatus.Closed };

    /// <summary>Statuses counted as active casework (not yet confirmed or closed).</summary>
    public static bool IsActive(this CaseStatus s) => s != CaseStatus.Confirmed && s != CaseStatus.Closed;
}

/// <summary>Reference lists used by forms and validation.</summary>
public static class Lists
{
    public static readonly string[] Sectors =
    {
        "Families in Need or at Risk",
        "Women in Especially Difficult Circumstances",
        "Persons with Disabilities",
        "Children Needing Special Protection",
        "Individuals in Social Crisis",
        "Victims Needing Special Protection",
        "Persons Living with HIV"
    };

    public static readonly string[] SexOptions = { "Male", "Female" };

    public static readonly string[] CivilStatuses =
        { "Single", "Married", "Widowed", "Separated", "Live-in" };

    public static readonly string[] Concerns =
    {
        "Medical assistance", "Burial / funeral assistance", "Food assistance",
        "Transportation assistance", "Educational assistance", "Livelihood loss",
        "Psychosocial support", "Disaster-related assistance", "Other"
    };

    /// <summary>Documents generated for every new client.</summary>
    public static readonly string[] RequiredDocuments =
    {
        "Valid Government ID",
        "Barangay Certificate of Indigency",
        "Proof of Concern (Medical Certificate, Death Certificate or Incident Report)",
        "Letter of Request",
        "Beneficiary ID or Birth Certificate"
    };
}

/// <summary>Reference lists aligned to the DSWD Information Sheet and General Intake Sheet (Field Office XI).</summary>
public static class IntakeLists
{
    public static readonly string[] Offices = { "Field Office XI", "Central Office" };
    public static readonly string[] Programs = { "AICS", "AKAP", "Others" };
    public static readonly string[] ServiceLocations = { "Onsite", "Malasakit Center", "Offsite" };
    public static readonly string[] VisitModes = { "Walk-in", "Referral" };

    public static readonly string[] DiseaseDurations =
    {
        "Recently diagnosed (3 months or less)",
        "3 months to a year",
        "Chronic or lifelong",
        "Not applicable"
    };

    public static readonly (string Code, string Name)[] TargetSectors =
    {
        ("FHONA", "FHONA — Families/Heads of Family in Need of Assistance"),
        ("WEDC", "WEDC — Women in Especially Difficult Circumstances"),
        ("PWD", "PWD — Persons with Disabilities"),
        ("CNSP", "CNSP — Children in Need of Special Protection"),
        ("SC", "SC — Senior Citizens"),
        ("YNSP", "YNSP — Youth in Need of Special Protection"),
        ("PLHIV", "PLHIV — Persons Living with HIV")
    };

    public static readonly string[] Subcategories =
    {
        "Solo Parent",
        "Indigenous People",
        "Street Dwellers",
        "KIA/WIA",
        "4Ps Beneficiary",
        "Stateless Person",
        "Asylum Seekers",
        "Refugees",
        "Recovering Person Who Used Drugs",
        "Minimum Wage Earner",
        "Below Minimum Wage Earner",
        "No Regular Income",
        "Others"
    };

    public static readonly string[] DisabilityTypes =
    {
        "Speech Impairment",
        "Learning Disability",
        "Psychosocial Disability",
        "Deaf/Hard-of-Hearing",
        "Cancer",
        "Mental Disability",
        "Visual Disability",
        "Intellectual Disability",
        "Physical Disability",
        "Rare Disease"
    };

    public static readonly (int Order, string Group, string Label)[] SixMonthIncomeCategories =
    {
        (1, "Earnings", "Salaries or wages from employment"),
        (2, "Earnings", "Entrepreneurial income or profits"),
        (3, "Cash assistance", "Cash assistance from domestic sources"),
        (4, "Cash assistance", "Cash assistance from abroad"),
        (5, "Other sources", "Government transfers (e.g., 4Ps)"),
        (6, "Other sources", "Pension"),
        (7, "Other sources", "Other income")
    };

    public static readonly string[] VerificationMethods = { "None", "Signature", "Thumbmark" };

    public const string FundSourcePlaceholderLabel = "Select Fund Source";
    public const string FundSourceOtherValue = "__OTHERS__";
    public const string FundSourceOtherLabel = "Others (Please specify)";
    public static readonly string[] DefaultFundSources = { "CBSS GRANTS" };

    public static string? DefaultTargetSectorFor(string? sector) => SectorCatalog.TargetCodeFor(sector);
}

public sealed record SectorOption(string Code, string Name, string StorageValue, bool IsLegacy = false)
{
    public string DisplayLabel => string.IsNullOrWhiteSpace(Code) ? StorageValue : $"{Code} — {Name}";
}

/// <summary>
/// Centralized DSWD target sector configuration uniting the 7 target sectors (FHONA, WEDC, PWD,
/// CNSP, SC, YNSP, PLHIV) with existing CBSS casework sector labels so Focal Person assignments,
/// client registration, intake pre-fill, reporting, and analytics remain consistent.
/// </summary>
public static class SectorCatalog
{
    public static readonly IReadOnlyList<SectorOption> DswdTargetSectors = new[]
    {
        new SectorOption("FHONA", "Families in Need or at Risk", "Families in Need or at Risk"),
        new SectorOption("WEDC", "Women in Especially Difficult Circumstances", "Women in Especially Difficult Circumstances"),
        new SectorOption("PWD", "Persons with Disabilities", "Persons with Disabilities"),
        new SectorOption("CNSP", "Children Needing Special Protection", "Children Needing Special Protection"),
        new SectorOption("SC", "Senior Citizens", "Senior Citizens"),
        new SectorOption("YNSP", "Youth in Need of Special Protection", "Youth in Need of Special Protection"),
        new SectorOption("PLHIV", "Persons Living with HIV", "Persons Living with HIV"),
    };

    public static readonly IReadOnlyList<SectorOption> LegacyCbssSectors = new[]
    {
        new SectorOption("", "Individuals in Social Crisis", "Individuals in Social Crisis", IsLegacy: true),
        new SectorOption("", "Victims Needing Special Protection", "Victims Needing Special Protection", IsLegacy: true),
    };

    public static readonly IReadOnlyList<SectorOption> AssignableOptions =
        DswdTargetSectors.Concat(LegacyCbssSectors).ToArray();

    public static readonly IReadOnlyList<string> AllClientSectors =
        AssignableOptions.Select(o => o.StorageValue).ToArray();

    public static string? NormalizeAssignable(string? input)
    {
        var clean = (input ?? "").Trim();
        if (clean.Length == 0) return null;

        foreach (var opt in AssignableOptions)
        {
            if (string.Equals(opt.StorageValue, clean, StringComparison.OrdinalIgnoreCase)
                || (opt.Code.Length > 0 && string.Equals(opt.Code, clean, StringComparison.OrdinalIgnoreCase))
                || string.Equals(opt.Name, clean, StringComparison.OrdinalIgnoreCase)
                || string.Equals(opt.DisplayLabel, clean, StringComparison.OrdinalIgnoreCase))
            {
                return opt.StorageValue;
            }
        }

        // Accept IntakeLists.TargetSectors display wording too (e.g., "Families/Heads of Family...")
        foreach (var ts in IntakeLists.TargetSectors)
        {
            if (string.Equals(ts.Name, clean, StringComparison.OrdinalIgnoreCase))
                return NormalizeAssignable(ts.Code);
        }

        return null;
    }

    public static string? TargetCodeFor(string? sector)
    {
        var canonical = NormalizeAssignable(sector);
        if (canonical is null) return null;
        return AssignableOptions.FirstOrDefault(o => string.Equals(o.StorageValue, canonical, StringComparison.OrdinalIgnoreCase))?.Code switch
        {
            { Length: > 0 } code => code,
            _ => null
        };
    }

    public static string FormatDisplay(string? sector)
    {
        if (string.IsNullOrWhiteSpace(sector)) return "Unassigned";
        var opt = AssignableOptions.FirstOrDefault(o =>
            string.Equals(o.StorageValue, sector, StringComparison.OrdinalIgnoreCase)
            || (o.Code.Length > 0 && string.Equals(o.Code, sector, StringComparison.OrdinalIgnoreCase)));
        return opt is null ? sector : opt.DisplayLabel;
    }
}
