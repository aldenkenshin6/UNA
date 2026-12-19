using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using UNAFinal.Core.Common;

namespace UNAFinal.Core.Domain;

// Section classes persisted as JSON columns on IntakeForm.

public sealed class PrefixedVisitIdJsonConverter : JsonConverter<string?>
{
    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Null:
                return null;
            case JsonTokenType.String:
            {
                var raw = reader.GetString();
                if (string.IsNullOrWhiteSpace(raw)) return null;
                return long.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var num) && num > 0
                    ? PrefixedIdRules.Format("IF", num)
                    : raw;
            }
            case JsonTokenType.Number:
                return reader.TryGetInt64(out var n) && n > 0 ? PrefixedIdRules.Format("IF", n) : null;
            default:
                throw new JsonException($"Unexpected JSON token {reader.TokenType} for LinkedFromVisitId.");
        }
    }

    public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options)
    {
        if (string.IsNullOrWhiteSpace(value)) writer.WriteNullValue();
        else writer.WriteStringValue(value);
    }
}

public class VisitDetails
{
    public string Office { get; set; } = "Field Office XI";
    public DateTime? VisitDate { get; set; }
    public string VisitTime { get; set; } = "";
    public string QueueNumber { get; set; } = "";
    public string ClientType { get; set; } = "New";          // New | Returning
    public string Pcn { get; set; } = "";                    // stored as text to preserve leading zeroes
    public string Program { get; set; } = "AICS";            // AICS | AKAP | Others
    public string ProgramOtherName { get; set; } = "";
    public string ServiceLocation { get; set; } = "Onsite";  // Onsite | Malasakit Center | Offsite
    public string ModeOfVisit { get; set; } = "Walk-in";     // Walk-in | Referral
    [JsonConverter(typeof(PrefixedVisitIdJsonConverter))]
    public string? LinkedFromVisitId { get; set; }
}

public class InformationSheet
{
    public string Pcn { get; set; } = "";
    public string LastName { get; set; } = "";
    public string FirstName { get; set; } = "";
    public string MiddleName { get; set; } = "";
    public string Extension { get; set; } = "";
    public string Sex { get; set; } = "";
    public int? Age { get; set; }
    public bool BirthdateUnknown { get; set; }
    public int? ReportedAge { get; set; }
    public DateTime? DateOfBirth { get; set; }
    public string CivilStatus { get; set; } = "";
    public string Occupation { get; set; } = "";
    public decimal? MonthlyIncome { get; set; }
    public string CompleteAddress { get; set; } = "";
    public string HouseNumberStreet { get; set; } = "";
    public string Barangay { get; set; } = "";
    public string CityMunicipality { get; set; } = "";
    public string ProvinceDistrict { get; set; } = "";
    public string Region { get; set; } = "";
    public string MobileNumber { get; set; } = "";
    public bool? HasPreviousDswdAssistance { get; set; }
    public bool PreviousDswdAssistance { get; set; }
    public int? PreviousAssistanceCount { get; set; }
}

public class BeneficiaryInfo
{
    public bool SameAsClient { get; set; }
    public string LastName { get; set; } = "";
    public string FirstName { get; set; } = "";
    public string MiddleName { get; set; } = "";
    public string Extension { get; set; } = "";
    public string Sex { get; set; } = "";
    public int? Age { get; set; }
    public bool BirthdateUnknown { get; set; }
    public int? ReportedAge { get; set; }
    public DateTime? DateOfBirth { get; set; }
    public string CivilStatus { get; set; } = "";
    public string Occupation { get; set; } = "";
    public decimal? MonthlyIncome { get; set; }
    public string CompleteAddress { get; set; } = "";
    public string HouseNumberStreet { get; set; } = "";
    public string Barangay { get; set; } = "";
    public string CityMunicipality { get; set; } = "";
    public string ProvinceDistrict { get; set; } = "";
    public string Region { get; set; } = "";
    public string MobileNumber { get; set; } = "";
    public string RelationshipToRepresentative { get; set; } = "";
}

public class PreviousAidEntry
{
    public int SortOrder { get; set; }
    public string Description { get; set; } = "";
    public DateTime? DateReceived { get; set; }
}

public class PurposeAssistance
{
    public bool Aics { get; set; }
    public string AicsPurpose { get; set; } = "";
    public bool Akap { get; set; }
    public string AkapPurpose { get; set; } = "";
    public string OtherPurpose { get; set; } = "";
    public string PurposeOfAssistance { get; set; } = "";
    public string ClientType { get; set; } = "New";            // New | Returning
    public string ClientSource { get; set; } = "Walk-in";      // Walk-in | Referral
    public string Mode { get; set; } = "Onsite";               // Onsite | Malasakit Center | Offsite
    public bool IsMedicalCase { get; set; }
    public bool IsFuneralCase { get; set; }
    public string Diagnosis { get; set; } = "";
    public string CauseOfDeath { get; set; } = "";
    public decimal? AmountNeeded { get; set; }
    public bool OutrightCash { get; set; }
    public bool GuaranteeLetter { get; set; }
    public bool MaterialAssistance { get; set; }
    public bool PsychosocialSupport { get; set; }
    public bool ReferralService { get; set; }
}

public class IncomeResources
{
    public int? EmployedCount { get; set; }
    public bool Employed { get; set; }
    public decimal? EmployedIncome { get; set; }
    public int? SeasonalWorkerCount { get; set; }
    public bool SeasonalEmployee { get; set; }
    public decimal? SeasonalIncome { get; set; }
    public bool SelfEmployed { get; set; }
    public decimal? SelfEmployedIncome { get; set; }
    public decimal? CombinedFamilyIncome { get; set; }
    public bool? HasInsurance { get; set; }
    public bool Insurance { get; set; }
    public decimal? InsuranceAmount { get; set; }
    public string InsuranceDetails { get; set; } = "";
    public bool? HasSavings { get; set; }
    public bool Savings { get; set; }
    public decimal? SavingsAmount { get; set; }
}

public class BudgetExpenses
{
    public decimal? MonthlyExpenses { get; set; }
    public bool? HasEmergencyFund { get; set; }
    public bool EmergencyFund { get; set; }
    public decimal? EmergencyFundAmount { get; set; }
    public decimal? SavingsAmount { get; set; }
}

public class CrisisSeverity
{
    public string DiseaseDuration { get; set; } = "";
    public string Duration { get; set; } = "";
    public bool? HadRecentCrisis { get; set; }
    public bool PreviousCrisis { get; set; }
    public bool Hospitalization { get; set; }
    public bool CatastrophicIllness { get; set; }
    public bool Death { get; set; }
    public bool Disablement { get; set; }
    public bool LossOfLivelihood { get; set; }
    public bool CrisisOther { get; set; }
    public string OtherDetails { get; set; } = "";
}

public class SupportSystems
{
    public bool Family { get; set; }
    public bool Relatives { get; set; }
    public bool Friends { get; set; }
    public bool Employer { get; set; }
    public bool ChurchFaith { get; set; }
    public bool PsychosocialServices { get; set; }
    public bool ReferralServices { get; set; }
    public string Notes { get; set; } = "";
}

public class ExternalResources
{
    public bool PhilHealth { get; set; }
    public bool HealthCard { get; set; }
    public bool GuaranteeLetter { get; set; }
    public bool MedicalSocialService { get; set; }
    public bool SeniorCitizenBenefits { get; set; }
    public bool PwdBenefits { get; set; }
    public bool ExternalOther { get; set; }
    public string Other { get; set; } = "";
    public bool NotApplicable { get; set; }
}

public class SelfHelp
{
    public bool? SoughtWorkOrExtraIncome { get; set; }
    public bool EmploymentRelated { get; set; }
    public string EmploymentDetails { get; set; } = "";
    public bool? ContactedRelevantOrg { get; set; }
    public bool OrganizationalCommunity { get; set; }
    public string OrganizationalDetails { get; set; } = "";
}

public class RiskFactors
{
    public bool? HasVulnerableMember { get; set; }
    public bool ElderlyHouseholdMembers { get; set; }
    public bool ChildInNeed { get; set; }
    public bool PersonWithDisability { get; set; }
    public bool PregnantMember { get; set; }
    public bool? HasUnableToWorkMember { get; set; }
    public bool IncapacitatedHouseholdMembers { get; set; }
    public bool? HardToSecureEmployment { get; set; }
    public bool Unemployment { get; set; }
    public string Other { get; set; } = "";
}

public class SectorClassification
{
    public List<string> Categories { get; set; } = new();
    public List<string> TargetSectors { get; set; } = new();
    public List<string> Subcategories { get; set; } = new();
    public decimal? BelowMinimumMonthlyIncome { get; set; }
    public List<string> DisabilityTypes { get; set; } = new();
    public bool ShowDisabilityTypes { get; set; }
    public string Other { get; set; } = "";
}

public class SixMonthIncomeEntry
{
    public int Order { get; set; }
    public string Group { get; set; } = "";
    public string Category { get; set; } = "";
    public bool IsSelected { get; set; }
    public decimal? Amount { get; set; }
    public string OtherDescription { get; set; } = "";
}

public class Assessment
{
    public string ProblemPresented { get; set; } = "";
    public string SocialWorkerAssessment { get; set; } = "";
}

public class AssistanceEntry
{
    public int SortOrder { get; set; }
    public string Purpose { get; set; } = "";
    public decimal? Amount { get; set; }
    public string FundSource { get; set; } = "";
    public bool FundSourceIsOther { get; set; }
}

public class AssistancePlan
{
    public bool FoodAssistance { get; set; }
    public bool CashRelief { get; set; }
    public bool MedicalAssistance { get; set; }
    public bool FuneralAssistance { get; set; }
    public bool TransportationAssistance { get; set; }
    public bool EducationalAssistance { get; set; }
    public bool FoodPacks { get; set; }
    public bool OtherFoodItems { get; set; }
    public string OtherFoodAssistance { get; set; } = "";
    public bool HygieneKits { get; set; }
    public bool AssistiveDevices { get; set; }
    public bool RiceAssistance { get; set; }
    public bool PsychologicalFirstAid { get; set; }
    public bool Counseling { get; set; }
    public bool OnwardReferral { get; set; }
    public string ReferredToOffice { get; set; } = "";
    public string ReferralNotes { get; set; } = "";
    public string AssistancePurposes { get; set; } = "";
    public string FundSource { get; set; } = "";
    public decimal? CbssGrantAmount { get; set; }
    public string Interviewer { get; set; } = "";
}

public class ConsentInfo
{
    public string PrintedName { get; set; } = "";
    public bool ConsentAcknowledged { get; set; }
    public string VerificationMethod { get; set; } = "None"; // None | Signature | Thumbmark
    public string SignedFormReference { get; set; } = "";
    public string InterviewerName { get; set; } = "";
    public bool InterviewerSignatureConfirmed { get; set; }
    public string InterviewerSignedFormReference { get; set; } = "";
    public string ReviewerName { get; set; } = "";
    public bool ReviewerSignatureConfirmed { get; set; }
    public string ReviewerSignedFormReference { get; set; } = "";
}

public static class IntakeCalculations
{
    /// <summary>Calculates completed years of age on the visit date (or null when birthdate is null or after visit date).</summary>
    public static int? CompletedYears(DateTime? birthDate, DateTime visitDate)
    {
        if (birthDate is null) return null;
        var dob = birthDate.Value.Date;
        var refDate = visitDate.Date;
        if (dob > refDate) return null;
        var age = refDate.Year - dob.Year;
        if (dob > refDate.AddYears(-age)) age--;
        return age;
    }

    /// <summary>Sums only the selected 6-month income source amounts once.</summary>
    public static decimal SixMonthTotal(IEnumerable<SixMonthIncomeEntry>? entries) =>
        entries is null ? 0m : entries.Where(e => e.IsSelected && e.Amount is > 0).Sum(e => e.Amount!.Value);

    /// <summary>
    /// Computes known household monthly income counting client and beneficiary only once when SameAsClient is true.
    /// Does not include 6-month income totals.
    /// </summary>
    public static decimal HouseholdMonthlyIncome(InformationSheet info, BeneficiaryInfo ben, IEnumerable<FamilyMember> members)
    {
        var total = info.MonthlyIncome ?? 0m;
        if (!ben.SameAsClient) total += ben.MonthlyIncome ?? 0m;
        total += members.Where(m => m.Income is > 0).Sum(m => m.Income!.Value);
        return total;
    }

    public static List<SixMonthIncomeEntry> DefaultSixMonthIncomes() =>
        IntakeLists.SixMonthIncomeCategories
            .Select(c => new SixMonthIncomeEntry { Order = c.Order, Group = c.Group, Category = c.Label })
            .ToList();
}
