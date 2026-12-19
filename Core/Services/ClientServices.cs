using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using UNAFinal.Core.Common;
using UNAFinal.Core.Data;
using UNAFinal.Core.Domain;

namespace UNAFinal.Core.Services;

public sealed class AuthService
{
    private static readonly string DummyHash = PasswordHasher.Hash("not-a-real-password");

    private readonly IDbContextFactory<UnaDbContext> _factory;
    private readonly ISessionContext _session;
    private readonly IClock _clock;
    private readonly IPasswordHasher _hasher;

    public AuthService(
        IDbContextFactory<UnaDbContext> factory,
        ISessionContext session,
        IClock clock,
        IPasswordHasher? hasher = null)
    {
        _factory = factory;
        _session = session;
        _clock = clock;
        _hasher = hasher ?? new BcryptPasswordHasher();
    }

    public async Task<ServiceResult<UserContext>> LoginAsync(string? emailOrUsername, string? password)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(emailOrUsername)) errors.Add("Email address or username is required.");
        if (string.IsNullOrEmpty(password)) errors.Add("Password is required.");
        if (errors.Count > 0) return ServiceResult<UserContext>.Fail(ErrorCode.Validation, errors);

        await using var db = await _factory.CreateDbContextAsync();
        var normalized = emailOrUsername!.Trim().ToLowerInvariant();
        var user = await db.Users
            .Include(u => u.RoleNavigation)
            .FirstOrDefaultAsync(u =>
                u.Email.ToLower() == normalized || (u.Username != "" && u.Username.ToLower() == normalized));

        var outcome = _hasher.VerifyDetailed(password!, user?.PasswordHash ?? DummyHash);

        if (user is not null && outcome == PasswordVerifyResult.UnsupportedFormat)
        {
            var staffRef = string.IsNullOrWhiteSpace(user.StaffId) ? User.FormatStaffId(user.Id) : user.StaffId;
            AuditLog.Add(db, _clock, null, AuditActions.LoginFailed, "User", staffRef,
                $"Sign-in blocked for {staffRef}: unsupported credential format requires a secure password reset.");
            await db.SaveChangesAsync();
            return ServiceResult<UserContext>.Fail(ErrorCode.Validation,
                "This account's credentials require a secure password reset by an Administrator before signing in.");
        }

        if (user is null || outcome is PasswordVerifyResult.Failed or PasswordVerifyResult.UnsupportedFormat)
        {
            AuditLog.Add(db, _clock, null, AuditActions.LoginFailed, "Session", "",
                $"Unsuccessful sign-in attempt for '{Truncate(normalized, 80)}'.");
            await db.SaveChangesAsync();
            return ServiceResult<UserContext>.Fail(ErrorCode.Validation, "Invalid email or password.");
        }

        if (!user.IsActive)
        {
            var staffRef = string.IsNullOrWhiteSpace(user.StaffId) ? user.Id : user.StaffId;
            AuditLog.Add(db, _clock, null, AuditActions.LoginFailed, "User", staffRef,
                $"Blocked sign-in attempt for deactivated account {staffRef} ({user.Username}).");
            await db.SaveChangesAsync();
            return ServiceResult<UserContext>.Fail(ErrorCode.Forbidden,
                "This account is deactivated and cannot sign in. Contact an Administrator.");
        }

        if (user.RoleNavigation is null || !RoleCatalog.IsValidRoleId(user.RoleId))
        {
            return ServiceResult<UserContext>.Fail(ErrorCode.Forbidden,
                "Account does not have a valid role assignment in dbo.Roles.");
        }

        if (outcome == PasswordVerifyResult.VerifiedNeedsRehash)
        {
            user.PasswordHash = _hasher.Hash(password!);
        }

        user.LastLoginAt = _clock.UtcNow;
        var ctx = UserContext.From(user);
        AuditLog.Add(db, _clock, user, AuditActions.LoginSuccess, "User", user.Id,
            outcome == PasswordVerifyResult.VerifiedNeedsRehash
                ? "User signed in and legacy credential was upgraded to BCrypt."
                : user.RequiresPasswordChange
                    ? $"Staff {user.StaffId} signed in with temporary password (password change required)."
                    : "User signed in.");
        await db.SaveChangesAsync();
        _session.SignIn(ctx);
        return ServiceResult<UserContext>.Ok(ctx);
    }

    public async Task<ServiceResult<UserContext>> ChangePasswordAsync(
        string? currentPassword,
        string? newPassword,
        string? confirmPassword)
    {
        var cur = _session.CurrentUser;
        if (cur is null) return ServiceResult<UserContext>.From(AccessService.NotSignedIn());

        var errors = new List<string>();
        if (string.IsNullOrEmpty(currentPassword)) errors.Add("Current password is required.");
        errors.AddRange(AccountCredentialRules.ValidateNewPassword(newPassword));
        if (string.IsNullOrEmpty(confirmPassword)) errors.Add("Confirm new password is required.");
        else if (!string.Equals(newPassword, confirmPassword, StringComparison.Ordinal))
            errors.Add("New password and confirmation password do not match.");
        if (errors.Count > 0) return ServiceResult<UserContext>.Fail(ErrorCode.Validation, errors);

        await using var db = await _factory.CreateDbContextAsync();
        var user = await db.Users.Include(u => u.RoleNavigation).FirstOrDefaultAsync(u => u.Id == cur.Id);
        if (user is not { IsActive: true } || user.SessionVersion != cur.SessionVersion)
        {
            _session.SignOut();
            return ServiceResult<UserContext>.From(AccessService.NotSignedIn());
        }

        if (!_hasher.Verify(currentPassword!, user.PasswordHash))
            return ServiceResult<UserContext>.Fail(ErrorCode.Validation, "Current password is incorrect.");

        if (_hasher.Verify(newPassword!, user.PasswordHash))
            return ServiceResult<UserContext>.Fail(ErrorCode.Validation,
                "New password must be different from your current or temporary password.");

        var now = _clock.UtcNow;
        user.PasswordHash = _hasher.Hash(newPassword!);
        user.RequiresPasswordChange = false;
        user.PasswordChangedAt = now;
        user.SessionVersion++;

        var staffRef = string.IsNullOrWhiteSpace(user.StaffId) ? User.FormatStaffId(user.Id) : user.StaffId;
        AuditLog.Add(db, _clock, user, AuditActions.PasswordChanged, "User", user.Id,
            $"Account {staffRef} ({user.Name}) updated account password; prior sessions invalidated.");
        await db.SaveChangesAsync();

        var refreshed = UserContext.From(user);
        _session.Refresh(refreshed);
        return ServiceResult<UserContext>.Ok(refreshed);
    }

    public async Task LogoutAsync()
    {
        var current = _session.CurrentUser;
        if (current is not null)
        {
            await using var db = await _factory.CreateDbContextAsync();
            var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == current.Id);
            AuditLog.Add(db, _clock, user, AuditActions.Logout, "User", current.Id, "User signed out.");
            await db.SaveChangesAsync();
        }
        _session.SignOut();
    }

    public static string HomeRoute(UserRole role) => role == UserRole.Administrator ? "/admin" : "/focal";

    public static string HomeRoute(UserContext user) =>
        user.RequiresPasswordChange ? "/focal/change-password" : HomeRoute(user.Role);

    private static string Truncate(string s, int n) => s.Length <= n ? s : s[..n];
}

public sealed class RepresentativeInfo
{
    public string FirstName { get; set; } = "";
    public string MiddleName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string Extension { get; set; } = "";
    public string Relationship { get; set; } = "";
    public string ContactNumber { get; set; } = "";
}

public sealed class RegisterClientRequest
{
    public string Pcn { get; set; } = "";
    public string FirstName { get; set; } = "";
    public string MiddleName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string Extension { get; set; } = "";
    public DateTime? DateOfBirth { get; set; }
    public bool BirthdateUnknown { get; set; }
    public int? Age { get; set; }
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
    public DateTime? RegisteredDate { get; set; }
    public RepresentativeInfo? Representative { get; set; }
    public bool ConfirmPotentialDuplicate { get; set; }
}

public sealed class UpdateClientProfileRequest
{
    public string Pcn { get; set; } = "";
    public string FirstName { get; set; } = "";
    public string MiddleName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string Extension { get; set; } = "";
    public DateTime? DateOfBirth { get; set; }
    public bool BirthdateUnknown { get; set; }
    public int? Age { get; set; }
    public string Sex { get; set; } = "";
    public string CivilStatus { get; set; } = "";
    public string Address { get; set; } = "";
    public string HouseNumberStreet { get; set; } = "";
    public string Barangay { get; set; } = "";
    public string CityMunicipality { get; set; } = "";
    public string ProvinceDistrict { get; set; } = "";
    public string Region { get; set; } = "";
    public string ContactNumber { get; set; } = "";
}

public sealed class ClientQuery
{
    public string? Search { get; set; }
    public CaseStatus? Status { get; set; }
    public IntakeWorkflowStatus? IntakeStatus { get; set; }
    public string? Sector { get; set; }
    public string? FocalPersonId { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = Paging.DefaultPageSize;
}

public class ClientSummary
{
    public string Id { get; set; } = "";
    public string Pcn { get; set; } = "";
    public string DisplayId { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public int Age { get; set; }
    public string Sex { get; set; } = "";
    public string Sector { get; set; } = "";
    public string Concern { get; set; } = "";
    public CaseStatus Status { get; set; }
    public CaseStatus EffectiveStatus { get; set; }
    public DateTime RegisteredDate { get; set; }
    public string AssignedFocalPersonId { get; set; } = "";
    public string AssignedFocalPersonName { get; set; } = "";
    public double ServiceHours { get; set; }
    public int DocumentsComplete { get; set; }
    public int DocumentsTotal { get; set; }
    public bool IntakeCompleted { get; set; }
    public IntakeWorkflowStatus? LatestIntakeStatus { get; set; }
    public bool HasSubmittedIntake { get; set; }
    public int VisitCount { get; set; }
    public bool HasRemarks { get; set; }
}

public sealed class ClientDetail : ClientSummary
{
    public string FirstName { get; set; } = "";
    public string MiddleName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string Extension { get; set; } = "";
    public DateTime? DateOfBirth { get; set; }
    public bool BirthdateUnknown { get; set; }
    public string CivilStatus { get; set; } = "";
    public string? Address { get; set; }
    public string HouseNumberStreet { get; set; } = "";
    public string Barangay { get; set; } = "";
    public string CityMunicipality { get; set; } = "";
    public string ProvinceDistrict { get; set; } = "";
    public string Region { get; set; } = "";
    public string? ContactNumber { get; set; }
    public string? RepresentativeName { get; set; }
    public DateTime? ConfirmedDate { get; set; }
    public DateTime? ClosedDate { get; set; }
    public string CaseNotes { get; set; } = "";
    public string AccomplishmentRemarks { get; set; } = "";
    public List<DocumentRow> Documents { get; set; } = new();
    public List<VisitHistoryItem> Visits { get; set; } = new();
    public List<ReferralRow> Referrals { get; set; } = new();
    public List<CommunicationRow> Communications { get; set; } = new();
    public List<StatusHistoryRow> StatusHistory { get; set; } = new();
}

public sealed record DocumentRow(string Id, string Name, bool IsComplete, DateTime? UpdatedAt, string? UpdatedByName);
public sealed record ReferralRow(string Id, string ReceivingOffice, DateTime ReferralDate, string Notes, string CreatedByName,
    string? IntakeFormId = null, string? IntakeCode = null);
public sealed record VisitHistoryItem(
    string IntakeId,
    string IntakeCode,
    DateTime? VisitDate,
    string VisitTime,
    string ClientType,
    string Program,
    string PurposeOfAssistance,
    decimal? RequestedAmount,
    string AssignedFocalPersonName,
    IntakeWorkflowStatus IntakeStatus,
    string ReferralStatus,
    bool HasOnwardReferral,
    bool HasFormalReferral,
    string PreselectedReferralOffice,
    string PreselectedReferralNotes,
    DateTime? SubmittedAt,
    DateTime? ReviewedAt,
    string? ReviewedByName,
    string RecordedAssistanceSummary = "");
public sealed record CommunicationRow(string Id, DateTime Date, CommunicationType Type, string Notes, string RecordedByName);
public sealed record StatusHistoryRow(CaseStatus? From, CaseStatus To, DateTime ChangedAt, string ChangedByName);
public sealed record ClientSummaryStats(
    int TotalClients,
    int ActiveCases,
    int PendingDocuments,
    int ReadyForIntake,
    int Referred,
    int InProgress,
    int ConfirmedCases,
    int ClosedCases,
    int IntakeCompleted,
    double TotalServiceHours);

public sealed class ClientService
{
    private readonly IDbContextFactory<UnaDbContext> _factory;
    private readonly AccessService _access;
    private readonly IClock _clock;
    private readonly IntakeOfficeConfig _config;

    public ClientService(
        IDbContextFactory<UnaDbContext> factory,
        AccessService access,
        IClock clock,
        IntakeOfficeConfig? config = null)
    {
        _factory = factory;
        _access = access;
        _clock = clock;
        _config = config ?? new IntakeOfficeConfig();
    }

    public async Task<ServiceResult<string>> RegisterAsync(RegisterClientRequest r)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var reg = await RegisterCoreAsync(db, _access, _clock, _config, r, fromIntakeFlow: false);
        if (!reg.Success) return ServiceResult<string>.From(reg);
        return ServiceResult<string>.Ok(reg.Value.ClientId);
    }

    internal static async Task<ServiceResult<(string ClientId, string IntakeId)>> RegisterCoreAsync(
        UnaDbContext db,
        AccessService access,
        IClock clock,
        IntakeOfficeConfig config,
        RegisterClientRequest r,
        bool fromIntakeFlow)
    {
        var actor = await access.ActorAsync(db);
        if (actor is null) return ServiceResult<(string, string)>.From(access.MissingActorError());
        if (actor.Role != UserRole.FocalPerson) return ServiceResult<(string, string)>.From(AccessService.FocalOnly());

        var errors = Validate(r, clock.Today);
        if (errors.Count > 0) return ServiceResult<(string, string)>.Fail(ErrorCode.Validation, errors);

        var first = Text.NormalizeSpaces(r.FirstName);
        var middle = Text.NormalizeSpaces(r.MiddleName);
        var last = Text.NormalizeSpaces(r.LastName);
        var ext = Text.NormalizeSpaces(r.Extension);
        var baseName = Text.Join(first, middle, last);
        var fullName = string.IsNullOrWhiteSpace(ext) ? baseName : $"{baseName} {ext}";
        var pcn = "";
        var concern = Text.NormalizeSpaces(r.Concern);
        var regDate = (r.RegisteredDate ?? clock.Today).Date;
        var dob = r.BirthdateUnknown ? null : r.DateOfBirth?.Date;
        var age = dob is not null
            ? IntakeCalculations.CompletedYears(dob, regDate)!.Value
            : r.Age!.Value;
        var addrSync = AddressHelper.NormalizeAndSync(
            r.Address, r.HouseNumberStreet, r.Barangay, r.CityMunicipality, r.ProvinceDistrict, r.Region);
        var now = clock.UtcNow;

        // 1. Short-window accidental double-click check
        var since = now.AddSeconds(-30);
        var doubleClick = await db.Clients.AnyAsync(c => c.AssignedFocalPersonId == actor.Id
            && c.FullName == fullName && c.Age == age && c.Concern == concern
            && c.RegisteredDate == regDate && c.CreatedAt >= since);
        if (doubleClick)
            return ServiceResult<(string, string)>.Fail(ErrorCode.Conflict, "This client was just registered. Duplicate submission ignored.");

        bool IsAuthorizedToView(Client c) =>
            c.AssignedFocalPersonId == actor.Id || (actor.Sector is not null && c.Sector == actor.Sector);
        string DuplicateDisplayName(Client c) =>
            IsAuthorizedToView(c) ? c.FullName : NameMasker.Mask(c.FullName);

        string DuplicateRef(Client c) =>
            IsAuthorizedToView(c) && !string.IsNullOrWhiteSpace(c.Pcn) ? $"PCN {c.Pcn}" : "Restricted — different sector";

        // 2. Duplicate check by normalized name + birthdate (hard) or name + age (staff confirmation)
        var candidates = await db.Clients.AsNoTracking()
            .Include(c => c.Intakes)
            .Where(c => c.FirstName.ToLower() == first.ToLower() && c.LastName.ToLower() == last.ToLower())
            .ToListAsync();

        var potentialMatches = new List<PotentialDuplicateClient>();
        foreach (var existing in candidates)
        {
            var middleMatches = string.IsNullOrWhiteSpace(middle)
                || string.IsNullOrWhiteSpace(existing.MiddleName)
                || string.Equals(Text.NormalizeSpaces(existing.MiddleName), middle, StringComparison.OrdinalIgnoreCase);
            if (!middleMatches) continue;

            var extMatches = string.IsNullOrWhiteSpace(ext)
                || string.IsNullOrWhiteSpace(existing.Extension)
                || string.Equals(Text.NormalizeSpaces(existing.Extension), ext, StringComparison.OrdinalIgnoreCase);
            if (!extMatches) continue;

            var existingDob = existing.DateOfBirth?.Date ?? existing.Intakes
                .Select(i => i.Beneficiary.SameAsClient || string.IsNullOrWhiteSpace(existing.RepresentativeName)
                    ? i.Information.DateOfBirth ?? i.Beneficiary.DateOfBirth
                    : i.Beneficiary.DateOfBirth)
                .FirstOrDefault(d => d is not null)?.Date;

            if (dob is not null && existingDob is not null && dob.Value == existingDob.Value)
            {
                return ServiceResult<(string, string)>.Fail(ErrorCode.Conflict,
                    $"A client with the same name and birthdate already exists: '{DuplicateDisplayName(existing)}' ({DuplicateRef(existing)}). Use Returning Client search to start a new visit instead.");
            }

            if ((dob is null || existingDob is null) && existing.Age == age)
            {
                potentialMatches.Add(new PotentialDuplicateClient(
                    existing.Id,
                    Client.DisplayId(existing.Id),
                    DuplicateDisplayName(existing),
                    IsAuthorizedToView(existing) ? existing.Pcn : "",
                    IsAuthorizedToView(existing) ? existingDob : null,
                    existing.Age,
                    existing.Sector));
            }
        }

        if (potentialMatches.Count > 0 && !r.ConfirmPotentialDuplicate)
        {
            var matchSummary = string.Join(", ", potentialMatches.Select(m =>
                $"{m.DisplayName} ({(string.IsNullOrWhiteSpace(m.Pcn) ? "Different sector" : $"PCN {m.Pcn}")}, Age {m.Age})"));
            return ServiceResult<(string, string)>.PotentialDuplicate(
                $"Possible duplicate client with the same name and age found: {matchSummary}. Verify whether this is a returning client before creating a new record.",
                potentialMatches);
        }

        var sector = SectorCatalog.NormalizeAssignable(r.Sector)!;
        var client = new Client
        {
            Pcn = pcn,
            FirstName = first,
            MiddleName = middle,
            LastName = last,
            Extension = ext,
            FullName = fullName,
            DateOfBirth = dob,
            BirthdateUnknown = r.BirthdateUnknown,
            Age = age,
            Sex = r.Sex,
            CivilStatus = r.CivilStatus,
            Address = addrSync.CompleteAddress,
            HouseNumberStreet = addrSync.Street,
            Barangay = addrSync.Barangay,
            CityMunicipality = addrSync.City,
            ProvinceDistrict = addrSync.Province,
            Region = addrSync.Region,
            ContactNumber = PhoneRules.Normalize(r.ContactNumber),
            Sector = sector,
            Concern = concern,
            RegisteredDate = regDate,
            AssignedFocalPersonId = actor.Id,
            Status = CaseStatus.PendingDocuments,
            CreatedAt = now,
            RepresentativeName = r.Representative is null ? ""
                : ConfirmedRepDisplayName(r.Representative)
        };

        foreach (var doc in config.GetRequiredDocumentsForSector(sector))
            client.Documents.Add(new DocumentItem { Name = doc });

        var intake = BuildIntakeShell(client, r, actor, config, clock, ext);
        client.Intakes.Add(intake);
        client.StatusHistory.Add(new CaseStatusHistory
        {
            FromStatus = null,
            ToStatus = CaseStatus.PendingDocuments,
            ChangedById = actor.Id,
            ChangedByName = actor.Name,
            ChangedAt = now,
            Note = fromIntakeFlow ? "Client registered via New Intake." : "Client registered."
        });

        try
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            db.Clients.Add(client);
            await db.SaveChangesAsync();

            client.Pcn = PcnRules.Generate(regDate, client.Id);
            var intakeSeq = PrefixedIdRules.ExtractTrailingDigitsOrDefault(intake.Id, 1);
            intake.IntakeCode = intakeSeq >= 10_000
                ? $"INT-{regDate:yyyyMMdd}-{intakeSeq}"
                : $"INT-{regDate:yyyyMMdd}-{intakeSeq:0000}";
            intake.Visit.Pcn = client.Pcn;
            intake.Information.Pcn = client.Pcn;
            await db.SaveChangesAsync();

            AuditLog.Add(db, clock, actor, AuditActions.ClientCreated, "Client", client.Id,
                $"Registered client {{client}} under sector '{client.Sector}'.", client.Id, null, CaseStatus.PendingDocuments.Label());
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return ServiceResult<(string, string)>.Ok((client.Id, intake.Id));
        }
        catch (DbUpdateException ex) when (DatabaseExceptionHelper.IsUniqueViolation(ex))
        {
            return ServiceResult<(string, string)>.Fail(ErrorCode.Conflict,
                "A duplicate Program Client Number (PCN) conflict occurred while registering this client. Retry registration cleanly.");
        }
    }

    private static string ConfirmedRepDisplayName(RepresentativeInfo rep)
    {
        var baseName = Text.Join(rep.FirstName, rep.MiddleName, rep.LastName);
        var ext = Text.NormalizeSpaces(rep.Extension);
        return string.IsNullOrWhiteSpace(ext) ? baseName : $"{baseName} {ext}";
    }

    internal static async Task<ServiceResult?> CheckPcnConflictAsync(
        UnaDbContext db,
        User actor,
        string? pcn,
        string? excludeClientId = null)
    {
        var pcnKey = PcnRules.NormalizeKey(pcn);
        if (pcnKey.Length == 0) return null;

        var existingWithPcn = await db.Clients.AsNoTracking()
            .Where(c => c.Pcn != "" && (string.IsNullOrEmpty(excludeClientId) || c.Id != excludeClientId))
            .Select(c => new { c.Id, c.Pcn, c.FullName, c.AssignedFocalPersonId, c.Sector })
            .ToListAsync();

        var match = existingWithPcn.FirstOrDefault(c => PcnRules.NormalizeKey(c.Pcn) == pcnKey);
        if (match is null) return null;

        var canView = actor.Role != UserRole.Administrator
            && (match.AssignedFocalPersonId == actor.Id || (actor.Sector is not null && match.Sector == actor.Sector));
        var dupName = canView ? match.FullName : NameMasker.Mask(match.FullName);
        var refLabel = canView ? $"PCN {match.Pcn}" : "Restricted — different sector";

        return ServiceResult.Fail(ErrorCode.Conflict,
            $"A client with PCN '{PcnRules.Clean(pcn)}' already exists ({refLabel} — {dupName}). An existing client's Program Client Number (PCN) cannot be assigned to another client. Use Returning Client search to link a new visit.");
    }

    private static IntakeForm BuildIntakeShell(Client c, RegisterClientRequest r, User actor, IntakeOfficeConfig config, IClock clock, string extension)
    {
        var intake = new IntakeForm
        {
            UpdatedAt = clock.UtcNow,
            EncodedByUserId = actor.Id,
            EncodedByName = actor.Name,
            SixMonthIncomes = IntakeCalculations.DefaultSixMonthIncomes()
        };
        intake.Visit.Office = config.DefaultOffice;
        intake.Visit.VisitDate = c.RegisteredDate;
        intake.Visit.VisitTime = PhTime.FromUtc(clock.UtcNow).ToString("HH:mm");
        intake.Visit.Pcn = c.Pcn;
        intake.Information.Pcn = c.Pcn;

        var parsedAddr = AddressHelper.NormalizeAndSync(
            c.Address, c.HouseNumberStreet, c.Barangay, c.CityMunicipality, c.ProvinceDistrict, c.Region);

        if (r.Representative is { } rep)
        {
            intake.Information = new InformationSheet
            {
                Pcn = c.Pcn,
                FirstName = Text.NormalizeSpaces(rep.FirstName),
                MiddleName = Text.NormalizeSpaces(rep.MiddleName),
                LastName = Text.NormalizeSpaces(rep.LastName),
                Extension = Text.NormalizeSpaces(rep.Extension),
                MobileNumber = PhoneRules.Normalize(rep.ContactNumber)
            };
            intake.Beneficiary = new BeneficiaryInfo
            {
                SameAsClient = false,
                FirstName = c.FirstName,
                MiddleName = c.MiddleName,
                LastName = c.LastName,
                Extension = extension,
                DateOfBirth = c.DateOfBirth,
                BirthdateUnknown = c.BirthdateUnknown,
                ReportedAge = c.BirthdateUnknown ? c.Age : null,
                Sex = c.Sex,
                Age = c.Age,
                CivilStatus = c.CivilStatus,
                MobileNumber = c.ContactNumber,
                CompleteAddress = parsedAddr.CompleteAddress,
                HouseNumberStreet = parsedAddr.Street,
                Barangay = parsedAddr.Barangay,
                CityMunicipality = parsedAddr.City,
                ProvinceDistrict = parsedAddr.Province,
                Region = parsedAddr.Region,
                RelationshipToRepresentative = Text.NormalizeSpaces(rep.Relationship)
            };
        }
        else
        {
            intake.Information = new InformationSheet
            {
                Pcn = c.Pcn,
                FirstName = c.FirstName,
                MiddleName = c.MiddleName,
                LastName = c.LastName,
                Extension = extension,
                DateOfBirth = c.DateOfBirth,
                BirthdateUnknown = c.BirthdateUnknown,
                ReportedAge = c.BirthdateUnknown ? c.Age : null,
                Sex = c.Sex,
                Age = c.Age,
                CivilStatus = c.CivilStatus,
                MobileNumber = c.ContactNumber,
                CompleteAddress = parsedAddr.CompleteAddress,
                HouseNumberStreet = parsedAddr.Street,
                Barangay = parsedAddr.Barangay,
                CityMunicipality = parsedAddr.City,
                ProvinceDistrict = parsedAddr.Province,
                Region = parsedAddr.Region
            };
            intake.Beneficiary = new BeneficiaryInfo
            {
                SameAsClient = true,
                FirstName = c.FirstName,
                MiddleName = c.MiddleName,
                LastName = c.LastName,
                Extension = extension,
                DateOfBirth = c.DateOfBirth,
                BirthdateUnknown = c.BirthdateUnknown,
                ReportedAge = c.BirthdateUnknown ? c.Age : null,
                Sex = c.Sex,
                Age = c.Age,
                CivilStatus = c.CivilStatus,
                MobileNumber = c.ContactNumber,
                CompleteAddress = parsedAddr.CompleteAddress,
                HouseNumberStreet = parsedAddr.Street,
                Barangay = parsedAddr.Barangay,
                CityMunicipality = parsedAddr.City,
                ProvinceDistrict = parsedAddr.Province,
                Region = parsedAddr.Region,
                RelationshipToRepresentative = "Self"
            };
        }

        intake.Consent.PrintedName = IntakeService.ConfirmedSignerPrintedName(intake.Information);
        intake.Purpose.PurposeOfAssistance = c.Concern;
        intake.Purpose.IsMedicalCase = c.Concern.Contains("medical", StringComparison.OrdinalIgnoreCase);
        intake.Purpose.IsFuneralCase = c.Concern.Contains("burial", StringComparison.OrdinalIgnoreCase)
                                    || c.Concern.Contains("funeral", StringComparison.OrdinalIgnoreCase);
        intake.Assessment.ProblemPresented = c.Concern;
        intake.SectorClass.Categories.Add(c.Sector);
        if (IntakeLists.DefaultTargetSectorFor(c.Sector) is { } code)
        {
            intake.SectorClass.TargetSectors.Add(code);
            if (code == "PWD") intake.SectorClass.ShowDisabilityTypes = true;
        }
        return intake;
    }

    public static List<string> Validate(RegisterClientRequest r) => Validate(r, PhTime.Today(DateTime.UtcNow));

    public static List<string> Validate(RegisterClientRequest r, DateTime today)
    {
        var e = new List<string>();
        if (!string.IsNullOrWhiteSpace(r.Pcn)) e.Add("Program Client Number (PCN) is system-generated and cannot be entered manually.");
        if (string.IsNullOrWhiteSpace(r.FirstName)) e.Add("First name is required.");
        if (string.IsNullOrWhiteSpace(r.LastName)) e.Add("Last name is required.");

        DateRules.ValidateVisitOrActionDate(e, r.RegisteredDate, "Registration date", today);
        var refDate = (r.RegisteredDate ?? today).Date;

        if (!r.BirthdateUnknown && r.DateOfBirth is { } dob)
        {
            if (dob.Date > refDate) e.Add("Birthdate cannot be after the registration date.");
            else if (dob.Year < 1900) e.Add("Enter a valid birthdate.");
            else
            {
                var calc = IntakeCalculations.CompletedYears(dob, refDate);
                if (calc is null or < 0 or > 120) e.Add("Computed age from birthdate must be between 0 and 120.");
            }
        }
        else
        {
            if (r.Age is null) e.Add(r.BirthdateUnknown ? "Reported age is required when birthdate is unknown." : "Age or birthdate is required.");
            else if (r.Age < 0 || r.Age > 120) e.Add("Age must be a whole number between 0 and 120.");
        }

        if (!Lists.SexOptions.Contains(r.Sex)) e.Add("Sex is required.");
        if (!Lists.CivilStatuses.Contains(r.CivilStatus)) e.Add("Civil status is required.");
        var resolvedAddr = AddressHelper.NormalizeAndSync(
            r.Address, r.HouseNumberStreet, r.Barangay, r.CityMunicipality, r.ProvinceDistrict, r.Region);
        if (string.IsNullOrWhiteSpace(resolvedAddr.CompleteAddress)) e.Add("Address is required.");
        if (string.IsNullOrWhiteSpace(r.ContactNumber)) e.Add("Contact number is required.");
        else if (!IsValidContact(r.ContactNumber)) e.Add(PhoneRules.InvalidMessage);
        if (SectorCatalog.NormalizeAssignable(r.Sector) is null) e.Add("Sector is required.");
        if (string.IsNullOrWhiteSpace(r.Concern)) e.Add("Presenting concern is required.");
        else if (r.Concern.Trim().Length > 500) e.Add("Presenting concern must be 500 characters or fewer.");

        if (r.Representative is { } rep)
        {
            if (string.IsNullOrWhiteSpace(rep.FirstName) || string.IsNullOrWhiteSpace(rep.LastName))
                e.Add("Representative first and last name are required.");
            if (string.IsNullOrWhiteSpace(rep.Relationship))
                e.Add("Representative's relationship to the beneficiary is required.");
            if (!string.IsNullOrWhiteSpace(rep.ContactNumber) && !IsValidContact(rep.ContactNumber))
                e.Add($"Representative contact number invalid. {PhoneRules.InvalidMessage}");
        }
        return e;
    }

    public static bool IsValidContact(string? s) => PhoneRules.IsValid(s);
    public static string NormalizeContact(string? s) => PhoneRules.Normalize(s);

    public async Task<ServiceResult<ClientDetail>> GetAsync(string clientId)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var actor = await _access.ActorAsync(db);
        if (actor is null) return ServiceResult<ClientDetail>.From(_access.MissingActorError());

        var client = await AccessService.Scope(db.Clients.AsNoTracking(), actor)
            .Include(c => c.Documents).Include(c => c.Intakes)
            .Include(c => c.Referrals).Include(c => c.Communications).Include(c => c.StatusHistory)
            .AsSplitQuery()
            .FirstOrDefaultAsync(c => c.Id == clientId);

        if (client is null)
        {
            var exists = await db.Clients.AnyAsync(c => c.Id == clientId);
            return exists
                ? ServiceResult<ClientDetail>.From(AccessService.ClientForbidden())
                : ServiceResult<ClientDetail>.Fail(ErrorCode.NotFound, "Client not found.");
        }

        var focalName = await db.Users.Where(u => u.Id == client.AssignedFocalPersonId)
            .Select(u => u.Name).FirstOrDefaultAsync() ?? "";
        return ServiceResult<ClientDetail>.Ok(ToDetail(client, actor, focalName, _config.RequireDocumentVerification));
    }

    public async Task<ServiceResult<ClientDetail>> UpdateProfileAsync(string clientId, UpdateClientProfileRequest r)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var (actor, client, error) = await LoadForFocalActionAsync(db, clientId, includeChildren: true);
        if (error is not null) return ServiceResult<ClientDetail>.From(error);
        if (client!.Status == CaseStatus.Closed)
            return ServiceResult<ClientDetail>.Fail(ErrorCode.InvalidState, "A closed client's profile cannot be modified without an authorized case-reopening workflow.");

        var errors = ValidateProfileUpdate(r, client.RegisteredDate, _clock.Today);
        var expectedPcn = !string.IsNullOrWhiteSpace(client.Pcn)
            ? client.Pcn
            : PcnRules.Generate(client.RegisteredDate, client.Id);
        if (!string.IsNullOrWhiteSpace(r.Pcn)
            && (string.IsNullOrWhiteSpace(client.Pcn) || !PcnRules.Matches(r.Pcn, expectedPcn)))
        {
            errors.Add("Program Client Number (PCN) is system-generated and cannot be altered.");
        }
        if (errors.Count > 0) return ServiceResult<ClientDetail>.Fail(ErrorCode.Validation, errors);

        var pcn = expectedPcn;

        var first = Text.NormalizeSpaces(r.FirstName);
        var middle = Text.NormalizeSpaces(r.MiddleName);
        var last = Text.NormalizeSpaces(r.LastName);
        var ext = Text.NormalizeSpaces(r.Extension);
        var baseName = Text.Join(first, middle, last);
        var fullName = string.IsNullOrWhiteSpace(ext) ? baseName : $"{baseName} {ext}";
        var dob = r.BirthdateUnknown ? null : r.DateOfBirth?.Date;
        var age = dob is not null
            ? IntakeCalculations.CompletedYears(dob, client.RegisteredDate.Date) ?? IntakeCalculations.CompletedYears(dob, _clock.Today)!.Value
            : r.Age!.Value;
        var addrSync = AddressHelper.NormalizeAndSync(
            r.Address, r.HouseNumberStreet, r.Barangay, r.CityMunicipality, r.ProvinceDistrict, r.Region);
        var phone = PhoneRules.Normalize(r.ContactNumber);

        // Reject updating to another existing client's identical Name + Birthdate
        if (dob is not null)
        {
            var nameCandidates = await db.Clients.AsNoTracking()
                .Where(c => c.Id != clientId && c.FirstName.ToLower() == first.ToLower() && c.LastName.ToLower() == last.ToLower())
                .ToListAsync();
            foreach (var other in nameCandidates)
            {
                var middleMatch = string.IsNullOrWhiteSpace(middle) || string.IsNullOrWhiteSpace(other.MiddleName)
                    || string.Equals(Text.NormalizeSpaces(other.MiddleName), middle, StringComparison.OrdinalIgnoreCase);
                var extMatch = string.IsNullOrWhiteSpace(ext) || string.IsNullOrWhiteSpace(other.Extension)
                    || string.Equals(Text.NormalizeSpaces(other.Extension), ext, StringComparison.OrdinalIgnoreCase);
                if (middleMatch && extMatch && other.DateOfBirth?.Date == dob.Value)
                {
                    var canView = other.AssignedFocalPersonId == actor!.Id || (actor.Sector is not null && other.Sector == actor.Sector);
                    var disp = canView ? other.FullName : NameMasker.Mask(other.FullName);
                    var otherRef = canView && !string.IsNullOrWhiteSpace(other.Pcn) ? $"PCN {other.Pcn} — " : "";
                    return ServiceResult<ClientDetail>.Fail(ErrorCode.Conflict,
                        $"Another client with the same name and birthdate already exists ({otherRef}{disp}).");
                }
            }
        }

        var prevFirst = client.FirstName;
        var prevMiddle = client.MiddleName;
        var prevLast = client.LastName;
        var prevExt = client.Extension;
        var prevAddr = client.Address;
        var prevPhone = client.ContactNumber;

        client.Pcn = pcn;
        client.FirstName = first;
        client.MiddleName = middle;
        client.LastName = last;
        client.Extension = ext;
        client.FullName = fullName;
        client.DateOfBirth = dob;
        client.BirthdateUnknown = r.BirthdateUnknown;
        client.Age = age;
        client.Sex = r.Sex;
        client.CivilStatus = r.CivilStatus;
        client.Address = addrSync.CompleteAddress;
        client.HouseNumberStreet = addrSync.Street;
        client.Barangay = addrSync.Barangay;
        client.CityMunicipality = addrSync.City;
        client.ProvinceDistrict = addrSync.Province;
        client.Region = addrSync.Region;
        client.ContactNumber = phone;

        // Only refresh un-submitted Draft intakes whose recipient fields still matched prior registered client values;
        // never alter any SubmittedForReview or Reviewed historical snapshots.
        foreach (var draft in client.Intakes.Where(i => i.Status == IntakeWorkflowStatus.Draft))
        {
            draft.Visit.Pcn = pcn;
            draft.Information.Pcn = pcn;
            if (draft.Beneficiary.SameAsClient)
            {
                if (string.Equals(draft.Information.FirstName, prevFirst, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(draft.Information.MiddleName, prevMiddle, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(draft.Information.LastName, prevLast, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(draft.Information.Extension, prevExt, StringComparison.OrdinalIgnoreCase))
                {
                    draft.Information.FirstName = first;
                    draft.Information.MiddleName = middle;
                    draft.Information.LastName = last;
                    draft.Information.Extension = ext;
                    draft.Information.Sex = r.Sex;
                    draft.Information.CivilStatus = r.CivilStatus;
                    draft.Information.DateOfBirth = dob;
                    draft.Information.BirthdateUnknown = r.BirthdateUnknown;
                    draft.Information.ReportedAge = r.BirthdateUnknown ? age : null;
                    draft.Information.Age = age;
                    if (string.Equals(draft.Information.MobileNumber, prevPhone, StringComparison.OrdinalIgnoreCase))
                        draft.Information.MobileNumber = phone;
                    if (string.Equals(draft.Information.CompleteAddress, prevAddr, StringComparison.OrdinalIgnoreCase))
                    {
                        draft.Information.CompleteAddress = addrSync.CompleteAddress;
                        draft.Information.HouseNumberStreet = addrSync.Street;
                        draft.Information.Barangay = addrSync.Barangay;
                        draft.Information.CityMunicipality = addrSync.City;
                        draft.Information.ProvinceDistrict = addrSync.Province;
                        draft.Information.Region = addrSync.Region;
                    }
                    IntakeService.ApplyCalculatedFields(draft);
                    draft.Consent.PrintedName = IntakeService.ConfirmedSignerPrintedName(draft.Information);
                }
            }
            else if (string.Equals(draft.Beneficiary.FirstName, prevFirst, StringComparison.OrdinalIgnoreCase)
                  && string.Equals(draft.Beneficiary.MiddleName, prevMiddle, StringComparison.OrdinalIgnoreCase)
                  && string.Equals(draft.Beneficiary.LastName, prevLast, StringComparison.OrdinalIgnoreCase)
                  && string.Equals(draft.Beneficiary.Extension, prevExt, StringComparison.OrdinalIgnoreCase))
            {
                draft.Beneficiary.FirstName = first;
                draft.Beneficiary.MiddleName = middle;
                draft.Beneficiary.LastName = last;
                draft.Beneficiary.Extension = ext;
                draft.Beneficiary.Sex = r.Sex;
                draft.Beneficiary.CivilStatus = r.CivilStatus;
                draft.Beneficiary.DateOfBirth = dob;
                draft.Beneficiary.BirthdateUnknown = r.BirthdateUnknown;
                draft.Beneficiary.ReportedAge = r.BirthdateUnknown ? age : null;
                draft.Beneficiary.Age = age;
                if (string.Equals(draft.Beneficiary.MobileNumber, prevPhone, StringComparison.OrdinalIgnoreCase))
                    draft.Beneficiary.MobileNumber = phone;
                if (string.Equals(draft.Beneficiary.CompleteAddress, prevAddr, StringComparison.OrdinalIgnoreCase))
                {
                    draft.Beneficiary.CompleteAddress = addrSync.CompleteAddress;
                    draft.Beneficiary.HouseNumberStreet = addrSync.Street;
                    draft.Beneficiary.Barangay = addrSync.Barangay;
                    draft.Beneficiary.CityMunicipality = addrSync.City;
                    draft.Beneficiary.ProvinceDistrict = addrSync.Province;
                    draft.Beneficiary.Region = addrSync.Region;
                }
                IntakeService.ApplyCalculatedFields(draft);
            }
        }

        AuditLog.Add(db, _clock, actor, AuditActions.ClientUpdated, "Client", client.Id,
            "Updated verified profile for {client}.", client.Id);
        await db.SaveChangesAsync();

        var focalName = await db.Users.Where(u => u.Id == client.AssignedFocalPersonId)
            .Select(u => u.Name).FirstOrDefaultAsync() ?? "";
        return ServiceResult<ClientDetail>.Ok(ToDetail(client, actor!, focalName, _config.RequireDocumentVerification));
    }

    public static List<string> ValidateProfileUpdate(UpdateClientProfileRequest r, DateTime referenceDate, DateTime today)
    {
        var e = new List<string>();
        if (string.IsNullOrWhiteSpace(r.FirstName)) e.Add("First name is required.");
        if (string.IsNullOrWhiteSpace(r.LastName)) e.Add("Last name is required.");
        var refDate = referenceDate > today ? today.Date : referenceDate.Date;

        if (!r.BirthdateUnknown && r.DateOfBirth is { } dob)
        {
            if (dob.Date > today.Date) e.Add("Birthdate cannot be in the future.");
            else if (dob.Year < 1900) e.Add("Enter a valid birthdate.");
            else
            {
                var calc = IntakeCalculations.CompletedYears(dob, refDate);
                if (calc is null or < 0 or > 120) e.Add("Computed age from birthdate must be between 0 and 120.");
            }
        }
        else
        {
            if (r.Age is null) e.Add(r.BirthdateUnknown ? "Reported age is required when birthdate is unknown." : "Age or birthdate is required.");
            else if (r.Age < 0 || r.Age > 120) e.Add("Age must be a whole number between 0 and 120.");
        }

        if (!Lists.SexOptions.Contains(r.Sex)) e.Add("Sex is required.");
        if (!Lists.CivilStatuses.Contains(r.CivilStatus)) e.Add("Civil status is required.");
        var resolvedAddr = AddressHelper.NormalizeAndSync(
            r.Address, r.HouseNumberStreet, r.Barangay, r.CityMunicipality, r.ProvinceDistrict, r.Region);
        if (string.IsNullOrWhiteSpace(resolvedAddr.CompleteAddress)) e.Add("Address is required.");
        if (string.IsNullOrWhiteSpace(r.ContactNumber)) e.Add("Contact number is required.");
        else if (!IsValidContact(r.ContactNumber)) e.Add(PhoneRules.InvalidMessage);
        return e;
    }

    private static ClientDetail ToDetail(Client c, User actor, string focalName, bool requireDocVerification = true)
    {
        var isAdmin = actor.Role == UserRole.Administrator;
        var addr = AddressHelper.NormalizeAndSync(
            c.Address, c.HouseNumberStreet, c.Barangay, c.CityMunicipality, c.ProvinceDistrict, c.Region);
        var docsDone = c.Documents.Count(d => d.IsComplete);
        var docsTotal = c.Documents.Count;
        var intakeDone = c.Intakes.Any(i => i.IsCompleted);
        var orderedIntakes = c.Intakes
            .OrderByDescending(i => i.Visit.VisitDate ?? i.SubmittedAt ?? i.UpdatedAt)
            .ThenByDescending(i => i.Id)
            .ToList();
        var intakeCodes = orderedIntakes.ToDictionary(
            i => i.Id,
            i => string.IsNullOrWhiteSpace(i.IntakeCode)
                ? $"INT-{PrefixedIdRules.ExtractTrailingDigitsOrDefault(i.Id):0000}"
                : i.IntakeCode);

        var visits = orderedIntakes.Select(i =>
        {
            var code = intakeCodes[i.Id];
            var linkedRef = c.Referrals.FirstOrDefault(r => r.IntakeFormId == i.Id);
            var refStatus = linkedRef is not null
                ? $"Referred to {linkedRef.ReceivingOffice} ({DateDisplay.Date(linkedRef.ReferralDate)})"
                : i.Plan.OnwardReferral
                    ? $"Onward Referral Ready ({i.Plan.ReferredToOffice})"
                    : i.Status == IntakeWorkflowStatus.Draft
                        ? "Pending Intake Completion"
                        : "Direct Assistance / No Referral";

            var prog = i.Visit.Program == "Others" && !string.IsNullOrWhiteSpace(i.Visit.ProgramOtherName)
                ? $"Others ({i.Visit.ProgramOtherName})"
                : (string.IsNullOrWhiteSpace(i.Visit.Program) ? "AICS" : i.Visit.Program);

            var recordedSummary = isAdmin
                ? ""
                : string.Join("; ", i.AssistanceEntries
                    .Where(a => !string.IsNullOrWhiteSpace(a.Purpose) || a.Amount is > 0 || !string.IsNullOrWhiteSpace(a.FundSource))
                    .Select(a =>
                    {
                        var p = string.IsNullOrWhiteSpace(a.Purpose) ? "Assistance" : a.Purpose.Trim();
                        var amt = a.Amount is > 0 ? $"PHP {a.Amount.Value:N2}" : "No amount";
                        var src = string.IsNullOrWhiteSpace(a.FundSource) ? "Fund source pending" : a.FundSource.Trim();
                        return $"{p}: {amt} ({src})";
                    }));

            return new VisitHistoryItem(
                i.Id,
                code,
                i.Visit.VisitDate ?? i.SubmittedAt ?? i.UpdatedAt.Date,
                string.IsNullOrWhiteSpace(i.Visit.VisitTime) ? "—" : i.Visit.VisitTime,
                string.IsNullOrWhiteSpace(i.Visit.ClientType) ? "New" : i.Visit.ClientType,
                prog,
                isAdmin ? c.Concern : (string.IsNullOrWhiteSpace(i.Purpose.PurposeOfAssistance) ? c.Concern : i.Purpose.PurposeOfAssistance),
                i.Purpose.AmountNeeded,
                focalName,
                i.Status,
                refStatus,
                i.Plan.OnwardReferral,
                linkedRef is not null,
                isAdmin ? "" : i.Plan.ReferredToOffice,
                isAdmin ? "" : i.Plan.ReferralNotes,
                i.SubmittedAt,
                i.ReviewedAt,
                i.ReviewedByName,
                recordedSummary);
        }).ToList();

        return new ClientDetail
        {
            Id = c.Id, DisplayId = Client.DisplayId(c.Id),
            Pcn = isAdmin ? "" : c.Pcn,
            FirstName = isAdmin ? NameMasker.Mask(c.FirstName) : c.FirstName,
            MiddleName = isAdmin ? "" : c.MiddleName,
            LastName = isAdmin ? NameMasker.Mask(c.LastName) : c.LastName,
            Extension = isAdmin ? "" : c.Extension,
            DateOfBirth = isAdmin ? null : c.DateOfBirth,
            BirthdateUnknown = !isAdmin && c.BirthdateUnknown,
            DisplayName = AccessService.DisplayName(actor, c.FullName),
            Age = c.Age, Sex = c.Sex, CivilStatus = c.CivilStatus,
            Sector = c.Sector, Concern = c.Concern,
            Status = c.Status,
            EffectiveStatus = DocumentVerification.DisplayedReadinessStatus(c.Status, docsDone, docsTotal, intakeDone, requireDocVerification),
            RegisteredDate = c.RegisteredDate,
            AssignedFocalPersonId = c.AssignedFocalPersonId, AssignedFocalPersonName = focalName,
            ServiceHours = c.ServiceHours,
            DocumentsComplete = docsDone, DocumentsTotal = docsTotal,
            IntakeCompleted = intakeDone,
            LatestIntakeStatus = orderedIntakes.FirstOrDefault()?.Status,
            HasSubmittedIntake = orderedIntakes.Any(i => i.Status is IntakeWorkflowStatus.SubmittedForReview or IntakeWorkflowStatus.Reviewed),
            VisitCount = orderedIntakes.Count,
            HasRemarks = !string.IsNullOrWhiteSpace(c.AccomplishmentRemarks),
            Address = isAdmin ? null : addr.CompleteAddress,
            HouseNumberStreet = isAdmin ? "" : addr.Street,
            Barangay = isAdmin ? "" : addr.Barangay,
            CityMunicipality = isAdmin ? "" : addr.City,
            ProvinceDistrict = isAdmin ? "" : addr.Province,
            Region = isAdmin ? "" : addr.Region,
            ContactNumber = isAdmin ? null : c.ContactNumber,
            RepresentativeName = isAdmin ? null : c.RepresentativeName,
            ConfirmedDate = c.ConfirmedDate, ClosedDate = c.ClosedDate,
            CaseNotes = c.CaseNotes, AccomplishmentRemarks = c.AccomplishmentRemarks,
            Documents = c.Documents.OrderBy(d => d.Id)
                .Select(d => new DocumentRow(d.Id, d.Name, d.IsComplete, d.UpdatedAt, d.UpdatedByName)).ToList(),
            Visits = visits,
            Referrals = c.Referrals.OrderBy(x => x.ReferralDate).ThenBy(x => x.Id)
                .Select(x => new ReferralRow(
                    x.Id,
                    x.ReceivingOffice,
                    x.ReferralDate,
                    isAdmin ? "" : x.Notes,
                    x.CreatedByName,
                    x.IntakeFormId,
                    x.IntakeFormId is { } iid && intakeCodes.TryGetValue(iid, out var code) ? code : null)).ToList(),
            Communications = c.Communications.OrderByDescending(x => x.Date).ThenByDescending(x => x.Id)
                .Select(x => new CommunicationRow(x.Id, x.Date, x.Type, x.Notes, x.RecordedByName)).ToList(),
            StatusHistory = c.StatusHistory.OrderBy(x => x.ChangedAt).ThenBy(x => x.Id)
                .Select(x => new StatusHistoryRow(x.FromStatus, x.ToStatus, x.ChangedAt, x.ChangedByName)).ToList()
        };
    }

    public async Task<ServiceResult<PagedResult<ClientSummary>>> ListAsync(ClientQuery q)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var actor = await _access.ActorAsync(db);
        if (actor is null) return ServiceResult<PagedResult<ClientSummary>>.From(_access.MissingActorError());

        var query = AccessService.Scope(db.Clients.AsNoTracking(), actor);
        if (q.Status is { } st) query = query.Where(c => c.Status == st);
        if (!string.IsNullOrWhiteSpace(q.Sector)) query = query.Where(c => c.Sector == q.Sector);
        if (actor.Role == UserRole.Administrator && !string.IsNullOrWhiteSpace(q.FocalPersonId))
            query = query.Where(c => c.AssignedFocalPersonId == q.FocalPersonId);
        if (q.IntakeStatus is { } ist)
            query = query.Where(c => c.Intakes.OrderByDescending(i => i.Id)
                .Select(i => (IntakeWorkflowStatus?)i.Status).FirstOrDefault() == ist);

        var term = (q.Search ?? "").Trim();
        var pageSize = Math.Max(1, q.PageSize);
        if (term.Length == 0)
        {
            var total = await query.CountAsync();
            var totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
            var page = Math.Clamp(q.Page < 1 ? 1 : q.Page, 1, totalPages);

            var pagedRows = await query.OrderBy(c => c.FullName)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .Select(c => new
                {
                    c.Id, c.Pcn, c.FullName, c.Age, c.Sex, c.Sector, c.Concern, c.Status, c.RegisteredDate,
                    c.AssignedFocalPersonId, c.ServiceHours, c.AccomplishmentRemarks,
                    DocsDone = c.Documents.Count(d => d.IsComplete), DocsTotal = c.Documents.Count(),
                    IntakeDone = c.Intakes.Any(i => i.IsCompleted),
                    VisitCount = c.Intakes.Count(),
                    LatestIntakeStatus = c.Intakes.OrderByDescending(i => i.Id).Select(i => (IntakeWorkflowStatus?)i.Status).FirstOrDefault(),
                    HasSubmittedIntake = c.Intakes.Any(i => i.Status == IntakeWorkflowStatus.SubmittedForReview || i.Status == IntakeWorkflowStatus.Reviewed)
                }).ToListAsync();

            var focalIds = pagedRows.Select(r => r.AssignedFocalPersonId).Distinct().ToList();
            var pagedFocalNames = await db.Users.AsNoTracking()
                .Where(u => focalIds.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id, u => u.Name);

            var isAdmin = actor.Role == UserRole.Administrator;
            var items = pagedRows.Select(c => new ClientSummary
            {
                Id = c.Id,
                Pcn = isAdmin ? "" : c.Pcn,
                DisplayId = Client.DisplayId(c.Id),
                DisplayName = AccessService.DisplayName(actor, c.FullName),
                Age = c.Age, Sex = c.Sex, Sector = c.Sector, Concern = c.Concern,
                Status = c.Status,
                EffectiveStatus = DocumentVerification.DisplayedReadinessStatus(c.Status, c.DocsDone, c.DocsTotal, c.IntakeDone, _config.RequireDocumentVerification),
                RegisteredDate = c.RegisteredDate, AssignedFocalPersonId = c.AssignedFocalPersonId,
                AssignedFocalPersonName = pagedFocalNames.GetValueOrDefault(c.AssignedFocalPersonId, ""),
                ServiceHours = c.ServiceHours, DocumentsComplete = c.DocsDone, DocumentsTotal = c.DocsTotal,
                IntakeCompleted = c.IntakeDone,
                LatestIntakeStatus = c.LatestIntakeStatus,
                HasSubmittedIntake = c.HasSubmittedIntake,
                VisitCount = c.VisitCount,
                HasRemarks = !string.IsNullOrWhiteSpace(c.AccomplishmentRemarks)
            }).ToList();

            return ServiceResult<PagedResult<ClientSummary>>.Ok(
                new PagedResult<ClientSummary>(items, new PageInfo(page, pageSize, total)));
        }

        var rows = await query.OrderBy(c => c.FullName).Select(c => new
        {
            c.Id, c.Pcn, c.FullName, c.Age, c.Sex, c.Sector, c.Concern, c.Status, c.RegisteredDate,
            c.AssignedFocalPersonId, c.ServiceHours, c.AccomplishmentRemarks,
            DocsDone = c.Documents.Count(d => d.IsComplete), DocsTotal = c.Documents.Count(),
            IntakeDone = c.Intakes.Any(i => i.IsCompleted),
            VisitCount = c.Intakes.Count(),
            LatestIntakeStatus = c.Intakes.OrderByDescending(i => i.Id).Select(i => (IntakeWorkflowStatus?)i.Status).FirstOrDefault(),
            HasSubmittedIntake = c.Intakes.Any(i => i.Status == IntakeWorkflowStatus.SubmittedForReview || i.Status == IntakeWorkflowStatus.Reviewed)
        }).ToListAsync();

        var focalNames = await db.Users.AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.Name);
        var isAdminViewer = actor.Role == UserRole.Administrator;
        var termPcnKey = PcnRules.NormalizeKey(term);
        var summaries = rows.Select(c => new ClientSummary
        {
            Id = c.Id,
            Pcn = isAdminViewer ? "" : c.Pcn,
            DisplayId = Client.DisplayId(c.Id),
            DisplayName = AccessService.DisplayName(actor, c.FullName),
            Age = c.Age, Sex = c.Sex, Sector = c.Sector, Concern = c.Concern,
            Status = c.Status,
            EffectiveStatus = DocumentVerification.DisplayedReadinessStatus(c.Status, c.DocsDone, c.DocsTotal, c.IntakeDone, _config.RequireDocumentVerification),
            RegisteredDate = c.RegisteredDate, AssignedFocalPersonId = c.AssignedFocalPersonId,
            AssignedFocalPersonName = focalNames.GetValueOrDefault(c.AssignedFocalPersonId, ""),
            ServiceHours = c.ServiceHours, DocumentsComplete = c.DocsDone, DocumentsTotal = c.DocsTotal,
            IntakeCompleted = c.IntakeDone,
            LatestIntakeStatus = c.LatestIntakeStatus,
            HasSubmittedIntake = c.HasSubmittedIntake,
            VisitCount = c.VisitCount,
            HasRemarks = !string.IsNullOrWhiteSpace(c.AccomplishmentRemarks)
        }).Where(s =>
            Contains(s.DisplayName, term) || Contains(s.Concern, term) || Contains(s.Sector, term) ||
            (!isAdminViewer && (Contains(s.Pcn, term) || (termPcnKey.Length > 0 && PcnRules.NormalizeKey(s.Pcn).Contains(termPcnKey, StringComparison.Ordinal)))) ||
            Contains(s.DisplayId, term) || Contains($"#{s.Id}", term) || Contains(s.AssignedFocalPersonName, term)).ToList();

        return ServiceResult<PagedResult<ClientSummary>>.Ok(Paging.Page(summaries, q.Page, q.PageSize));
    }

    public async Task<ServiceResult<ClientSummaryStats>> GetSummaryStatsAsync(ClientQuery? filter = null)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var actor = await _access.ActorAsync(db);
        if (actor is null) return ServiceResult<ClientSummaryStats>.From(_access.MissingActorError());

        var query = AccessService.Scope(db.Clients.AsNoTracking(), actor);
        if (filter is not null)
        {
            if (filter.Status is { } st) query = query.Where(c => c.Status == st);
            if (!string.IsNullOrWhiteSpace(filter.Sector)) query = query.Where(c => c.Sector == filter.Sector);
            if (actor.Role == UserRole.Administrator && !string.IsNullOrWhiteSpace(filter.FocalPersonId))
                query = query.Where(c => c.AssignedFocalPersonId == filter.FocalPersonId);
        }

        var rows = await query.Select(c => new
        {
            c.Id,
            c.Pcn,
            c.FullName,
            c.Sector,
            c.Concern,
            c.Status,
            c.AssignedFocalPersonId,
            c.ServiceHours,
            IntakeDone = c.Intakes.Any(i => i.IsCompleted)
        }).ToListAsync();

        var term = (filter?.Search ?? "").Trim();
        if (term.Length > 0)
        {
            var focalNames = await db.Users.AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.Name);
            var isAdminSummary = actor.Role == UserRole.Administrator;
            var termPcnKey = PcnRules.NormalizeKey(term);
            rows = rows.Where(c =>
            {
                var displayName = AccessService.DisplayName(actor, c.FullName);
                var displayId = Client.DisplayId(c.Id);
                var focalName = focalNames.GetValueOrDefault(c.AssignedFocalPersonId, "");
                return Contains(displayName, term) || Contains(c.Concern, term) || Contains(c.Sector, term) ||
                       (!isAdminSummary && (Contains(c.Pcn, term) || (termPcnKey.Length > 0 && PcnRules.NormalizeKey(c.Pcn).Contains(termPcnKey, StringComparison.Ordinal)))) ||
                       Contains(displayId, term) || Contains($"#{c.Id}", term) || Contains(focalName, term);
            }).ToList();
        }

        var pendingDocs = rows.Count(r => r.Status == CaseStatus.PendingDocuments);
        var readyIntake = rows.Count(r => r.Status == CaseStatus.ReadyForIntake);
        var referred = rows.Count(r => r.Status == CaseStatus.Referred);
        var inProgress = rows.Count(r => r.Status == CaseStatus.InProgress);
        var confirmed = rows.Count(r => r.Status == CaseStatus.Confirmed);
        var closed = rows.Count(r => r.Status == CaseStatus.Closed);

        return ServiceResult<ClientSummaryStats>.Ok(new ClientSummaryStats(
            TotalClients: rows.Count,
            ActiveCases: rows.Count(r => r.Status.IsActive()),
            PendingDocuments: pendingDocs,
            ReadyForIntake: readyIntake,
            Referred: referred,
            InProgress: inProgress,
            ConfirmedCases: confirmed,
            ClosedCases: closed,
            IntakeCompleted: rows.Count(r => r.IntakeDone),
            TotalServiceHours: Math.Round(rows.Sum(r => r.ServiceHours), 2)));
    }

    private static bool Contains(string source, string term) =>
        source.Contains(term, StringComparison.OrdinalIgnoreCase);

    public async Task<ServiceResult> UpdateCaseNotesAsync(string clientId, string? notes)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var (actor, client, error) = await LoadForFocalActionAsync(db, clientId);
        if (error is not null) return error;
        if (client!.Status == CaseStatus.Closed)
            return ServiceResult.Fail(ErrorCode.InvalidState, "Case notes cannot be changed on a closed case.");
        var clean = (notes ?? "").Trim();
        if (clean.Length > 4000) return ServiceResult.Fail(ErrorCode.Validation, "Case notes must be 4000 characters or fewer.");

        client.CaseNotes = clean;
        AuditLog.Add(db, _clock, actor, AuditActions.CaseNoteUpdated, "Client", client.Id,
            "Updated case notes for {client}.", client.Id);
        await db.SaveChangesAsync();
        return ServiceResult.Ok();
    }

    public async Task<ServiceResult> UpdateServiceHoursAsync(string clientId, double? hours)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var (actor, client, error) = await LoadForFocalActionAsync(db, clientId);
        if (error is not null) return error;
        if (client!.Status == CaseStatus.Closed)
            return ServiceResult.Fail(ErrorCode.InvalidState, "Service hours cannot be changed on a closed case.");
        if (hours is null || double.IsNaN(hours.Value) || double.IsInfinity(hours.Value))
            return ServiceResult.Fail(ErrorCode.Validation, "Service hours must be a number.");
        if (hours < 0) return ServiceResult.Fail(ErrorCode.Validation, "Service hours cannot be negative.");
        if (hours > 1000) return ServiceResult.Fail(ErrorCode.Validation, "Service hours must be 1000 or fewer.");

        var previous = client.ServiceHours;
        client.ServiceHours = Math.Round(hours.Value, 2);
        AuditLog.Add(db, _clock, actor, AuditActions.ServiceHoursUpdated, "Client", client.Id,
            "Updated service hours for {client}.", client.Id, previous.ToString("0.##"), client.ServiceHours.ToString("0.##"));
        await db.SaveChangesAsync();
        return ServiceResult.Ok();
    }

    public async Task<ServiceResult> AddCommunicationAsync(string clientId, DateTime? date, CommunicationType type, string? notes)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var (actor, client, error) = await LoadForFocalActionAsync(db, clientId);
        if (error is not null) return error;

        var errors = new List<string>();
        if (date is null) errors.Add("Communication date is required.");
        else if (date.Value.Date > _clock.Today) errors.Add("Communication date cannot be in the future.");
        else if (date.Value.Date < client!.RegisteredDate.Date) errors.Add("Communication date cannot be before the registration date.");
        if (!Enum.IsDefined(type)) errors.Add("Communication type is required.");
        if (string.IsNullOrWhiteSpace(notes)) errors.Add("Communication notes are required.");
        else if (notes.Trim().Length > 2000) errors.Add("Communication notes must be 2000 characters or fewer.");
        if (errors.Count > 0) return ServiceResult.Fail(ErrorCode.Validation, errors);

        db.Communications.Add(new Communication
        {
            ClientId = client!.Id, Date = date!.Value.Date, Type = type, Notes = notes!.Trim(),
            RecordedById = actor!.Id, RecordedByName = actor.Name, CreatedAt = _clock.UtcNow
        });
        AuditLog.Add(db, _clock, actor, AuditActions.CommunicationCreated, "Client", client.Id,
            $"Recorded a {type.Label()} communication for {{client}}.", client.Id);
        await db.SaveChangesAsync();
        return ServiceResult.Ok();
    }

    internal async Task<(User? actor, Client? client, ServiceResult? error)> LoadForFocalActionAsync(
        UnaDbContext db, string clientId, bool includeChildren = false)
        => await LoadForFocalAsync(db, _access, clientId, includeChildren);

    internal static async Task<(User? actor, Client? client, ServiceResult? error)> LoadForFocalAsync(
        UnaDbContext db, AccessService access, string clientId, bool includeChildren = false)
    {
        var actor = await access.ActorAsync(db);
        if (actor is null) return (null, null, access.MissingActorError());
        if (actor.Role != UserRole.FocalPerson) return (actor, null, AccessService.FocalOnly());

        IQueryable<Client> q = AccessService.Scope(db.Clients, actor);
        if (includeChildren)
            q = q.Include(c => c.Documents).Include(c => c.Intakes).ThenInclude(i => i.FamilyMembers)
                 .Include(c => c.Intakes).ThenInclude(i => i.IncomeSources);
        var client = await q.FirstOrDefaultAsync(c => c.Id == clientId);
        if (client is null)
        {
            var exists = await db.Clients.AnyAsync(c => c.Id == clientId);
            return (actor, null, exists ? AccessService.ClientForbidden()
                                        : ServiceResult.Fail(ErrorCode.NotFound, "Client not found."));
        }
        return (actor, client, null);
    }
}
