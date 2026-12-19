using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using UNAFinal.Core.Common;
using UNAFinal.Core.Data;
using UNAFinal.Core.Domain;

namespace UNAFinal.Core.Services;

public sealed record FocalPersonRow(string Id, string Name, string Position, string? Sector, int ClientCount, bool IsActive = true, string StaffId = "");

public sealed class AssignmentService
{
    private readonly IDbContextFactory<UnaDbContext> _factory;
    private readonly AccessService _access;
    private readonly IClock _clock;

    public AssignmentService(IDbContextFactory<UnaDbContext> factory, AccessService access, IClock clock)
    {
        _factory = factory; _access = access; _clock = clock;
    }

    public IReadOnlyList<string> AvailableSectors => SectorCatalog.AllClientSectors;
    public IReadOnlyList<SectorOption> AssignableSectorOptions => SectorCatalog.AssignableOptions;

    public async Task<ServiceResult<List<FocalPersonRow>>> ListFocalPersonsAsync(bool includeInactive = false)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var actor = await _access.ActorAsync(db);
        if (actor is null) return ServiceResult<List<FocalPersonRow>>.From(_access.MissingActorError());
        if (actor.Role != UserRole.Administrator) return ServiceResult<List<FocalPersonRow>>.From(AccessService.AdminOnly());

        var focalQuery = db.Users.AsNoTracking().Where(u => u.RoleId == RoleIds.FocalPerson);
        if (!includeInactive) focalQuery = focalQuery.Where(u => u.IsActive);

        var focals = await focalQuery.OrderBy(u => u.Name).ToListAsync();
        var clients = await db.Clients.AsNoTracking()
            .Select(c => new { c.AssignedFocalPersonId, c.Sector })
            .ToListAsync();
        var rows = focals.Select(f =>
        {
            var count = !f.IsActive || string.IsNullOrWhiteSpace(f.Sector)
                ? clients.Count(c => c.AssignedFocalPersonId == f.Id)
                : clients.Count(c => c.AssignedFocalPersonId == f.Id || c.Sector == f.Sector);
            var labelName = f.IsActive ? f.Name : $"{f.Name} (Inactive)";
            return new FocalPersonRow(f.Id, labelName, f.Position, f.Sector, count, f.IsActive, f.StaffId);
        }).ToList();
        return ServiceResult<List<FocalPersonRow>>.Ok(rows);
    }

    public async Task<ServiceResult> AssignAsync(string focalPersonId, string? sector)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var actor = await _access.ActorAsync(db);
        if (actor is null) return _access.MissingActorError();
        if (actor.Role != UserRole.Administrator) return AccessService.AdminOnly();

        return await AssignSectorCoreAsync(db, actor, focalPersonId, sector, _clock);
    }

    internal static async Task<ServiceResult> AssignSectorCoreAsync(
        UnaDbContext db,
        User actor,
        string focalPersonId,
        string? sectorInput,
        IClock clock)
    {
        var errors = new List<string>();
        var focal = await db.Users.FirstOrDefaultAsync(u => u.Id == focalPersonId && u.RoleId == RoleIds.FocalPerson);
        if (focal is null)
            return ServiceResult.Fail(ErrorCode.Validation, "Select a valid Focal Person account.");
        if (!focal.IsActive)
            return ServiceResult.Fail(ErrorCode.InvalidState,
                $"Inactive account {focal.StaffId} ({focal.Name}) cannot be assigned an active sector. Reactivate the account first.");

        var normalizedSector = SectorCatalog.NormalizeAssignable(sectorInput);
        if (normalizedSector is null) errors.Add("Select a valid target sector.");
        if (errors.Count > 0) return ServiceResult.Fail(ErrorCode.Validation, errors);

        if (string.Equals(focal.Sector, normalizedSector, StringComparison.Ordinal))
            return ServiceResult.Fail(ErrorCode.InvalidState, $"{focal.Name} is already assigned to '{normalizedSector}'.");

        var previous = focal.Sector;
        var hasPriorHistory = !string.IsNullOrWhiteSpace(previous)
            || await db.SectorAssignments.AnyAsync(a => a.UserId == focal.Id);

        foreach (var a in await db.SectorAssignments.Where(a => a.UserId == focal.Id && a.IsCurrent).ToListAsync())
            a.IsCurrent = false;

        db.SectorAssignments.Add(new SectorAssignment
        {
            UserId = focal.Id,
            Sector = normalizedSector!,
            PreviousSector = previous,
            AssignedById = actor.Id,
            AssignedByName = actor.Name,
            AssignedAt = clock.UtcNow,
            IsCurrent = true
        });
        focal.Sector = normalizedSector;

        var staffRef = string.IsNullOrWhiteSpace(focal.StaffId) ? User.FormatStaffId(focal.Id) : focal.StaffId;
        var action = hasPriorHistory && !string.IsNullOrWhiteSpace(previous)
            ? AuditActions.FocalSectorReassigned
            : AuditActions.FocalAssigned;
        var desc = action == AuditActions.FocalSectorReassigned
            ? $"Reassigned sector for Staff {staffRef} ({focal.Name}) from '{previous}' to '{normalizedSector}'."
            : $"Assigned Staff {staffRef} ({focal.Name}) to sector '{normalizedSector}'.";

        AuditLog.Add(db, clock, actor, action, "User", focal.Id, desc, null, previous ?? "(none)", normalizedSector);
        await db.SaveChangesAsync();
        return ServiceResult.Ok();
    }
}

public sealed class FocalUserQuery
{
    public string? Search { get; set; }
    public string? Sector { get; set; }
    public bool? IsActive { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = Paging.ManagementPageSize;
}

public sealed record FocalUserSummaryStats(
    int TotalFocalAccounts,
    int ActiveAccounts,
    int InactiveAccounts,
    int PendingPasswordChange,
    int AssignedSectorsCovered,
    int OpenAssignedCases);

public sealed record FocalUserRow(
    string Id,
    string StaffId,
    string FullName,
    string FirstName,
    string MiddleName,
    string LastName,
    string Suffix,
    string Username,
    string Email,
    string ContactNumber,
    string Position,
    string? Sector,
    bool IsActive,
    bool RequiresPasswordChange,
    DateTime? LastLoginAt,
    DateTime CreatedAt,
    DateTime? DeactivatedAt,
    int DirectClientCount,
    int ActiveCaseCount,
    int DraftIntakeCount,
    int DraftReportCount,
    int PermittedCaseloadCount,
    string RoleId = RoleIds.FocalPerson,
    string RoleName = "Focal Person");

public sealed record SectorAssignmentHistoryRow(
    string Id,
    string Sector,
    string? PreviousSector,
    string AssignedByName,
    DateTime AssignedAt,
    bool IsCurrent);

public sealed record FocalUserDetail(
    FocalUserRow Account,
    int ClosedCasesCount,
    int ConfirmedNotClosedCount,
    int TotalIntakesEncoded,
    int ReferralsRecordedCount,
    int SubmittedOrApprovedReportsCount,
    DateTime? PasswordChangedAt,
    List<SectorAssignmentHistoryRow> SectorHistory);

public sealed record FocalUserListResult(
    FocalUserSummaryStats Summary,
    PagedResult<FocalUserRow> Rows);

public sealed class CreateFocalPersonRequest
{
    public string FirstName { get; set; } = "";
    public string MiddleName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string Suffix { get; set; } = "";
    public string Email { get; set; } = "";
    public string ContactNumber { get; set; } = "";
    public string Username { get; set; } = "";
    public string Position { get; set; } = "Social Welfare Officer I";
    public string? Sector { get; set; }
    public bool IsActive { get; set; } = true;
}

public sealed class UpdateFocalPersonRequest
{
    public string FirstName { get; set; } = "";
    public string MiddleName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string Suffix { get; set; } = "";
    public string Email { get; set; } = "";
    public string ContactNumber { get; set; } = "";
    public string Username { get; set; } = "";
    public string Position { get; set; } = "";
}

public sealed record CreatedFocalPersonOutcome(FocalUserRow Account, string TemporaryPassword);

public sealed record PasswordResetOutcome(
    string UserId,
    string StaffId,
    string FullName,
    string Username,
    string Email,
    string TemporaryPassword);

public sealed record ReplacementFocalOption(
    string Id,
    string StaffId,
    string FullName,
    string? Sector,
    int CurrentDirectCount);

public sealed record DeactivationImpact(
    string UserId,
    string StaffId,
    string FullName,
    string? Sector,
    bool IsCurrentlyActive,
    int ActiveCasesCount,
    int ConfirmedPendingClosureCount,
    int ClosedCasesCount,
    int UnfinishedDraftIntakesCount,
    int DraftReportsCount,
    int SubmittedOrApprovedReportsCount,
    bool IsOnlyActiveFocalInSector,
    bool RequiresReassignment,
    List<ReplacementFocalOption> ReplacementOptions);

public sealed record DeactivationOutcome(
    string DeactivatedUserId,
    string StaffId,
    int ClientsTransferredCount,
    int DraftClientsTransferredCount,
    string? ReassignedToStaffId,
    string? ReassignedToName);

public sealed class UserManagementService
{
    private readonly IDbContextFactory<UnaDbContext> _factory;
    private readonly AccessService _access;
    private readonly IClock _clock;
    private readonly IPasswordHasher _hasher;

    public UserManagementService(
        IDbContextFactory<UnaDbContext> factory,
        AccessService access,
        IClock clock,
        IPasswordHasher? hasher = null)
    {
        _factory = factory;
        _access = access;
        _clock = clock;
        _hasher = hasher ?? new BcryptPasswordHasher();
    }

    public IReadOnlyList<SectorOption> AssignableSectorOptions => SectorCatalog.AssignableOptions;

    public async Task<ServiceResult<FocalUserListResult>> ListAsync(FocalUserQuery q)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var (actor, authErr) = await _access.AuthorizeAsync(db, UserRole.Administrator);
        if (authErr is not null) return ServiceResult<FocalUserListResult>.From(authErr);

        var focals = await db.Users.AsNoTracking()
            .Include(u => u.RoleNavigation)
            .Where(u => u.RoleId == RoleIds.FocalPerson)
            .OrderBy(u => u.Name)
            .ToListAsync();

        var clients = await db.Clients.AsNoTracking()
            .Select(c => new { c.Id, c.AssignedFocalPersonId, c.Sector, c.Status })
            .ToListAsync();
        var clientOwnerById = clients.ToDictionary(c => c.Id, c => c.AssignedFocalPersonId);
        var clientStatusById = clients.ToDictionary(c => c.Id, c => c.Status);

        var draftIntakes = await db.IntakeForms.AsNoTracking()
            .Where(i => i.Status == IntakeWorkflowStatus.Draft)
            .Select(i => new { i.ClientId, i.EncodedByUserId })
            .ToListAsync();

        var draftReportsByFocal = await db.Reports.AsNoTracking()
            .Where(r => r.Status == ReportStatus.Draft)
            .GroupBy(r => r.FocalPersonId)
            .Select(g => new { FocalPersonId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.FocalPersonId, x => x.Count);

        var allRows = focals.Select(f =>
        {
            var direct = clients.Where(c => c.AssignedFocalPersonId == f.Id).ToList();
            var activeCases = direct.Count(c => c.Status.IsActive());
            var draftClientIds = draftIntakes
                .Where(d => clientStatusById.TryGetValue(d.ClientId, out var st)
                            && st != CaseStatus.Closed
                            && (clientOwnerById.GetValueOrDefault(d.ClientId) == f.Id || d.EncodedByUserId == f.Id))
                .Select(d => d.ClientId)
                .Distinct()
                .Count();
            var permitted = !f.IsActive || string.IsNullOrWhiteSpace(f.Sector)
                ? direct.Count
                : clients.Count(c => c.AssignedFocalPersonId == f.Id || c.Sector == f.Sector);

            return new FocalUserRow(
                f.Id,
                string.IsNullOrWhiteSpace(f.StaffId) ? User.FormatStaffId(f.Id) : f.StaffId,
                f.Name,
                f.FirstName,
                f.MiddleName,
                f.LastName,
                f.Suffix,
                f.Username,
                f.Email,
                f.ContactNumber,
                f.Position,
                f.Sector,
                f.IsActive,
                f.RequiresPasswordChange,
                f.LastLoginAt,
                f.CreatedAt,
                f.DeactivatedAt,
                direct.Count,
                activeCases,
                draftClientIds,
                draftReportsByFocal.GetValueOrDefault(f.Id),
                permitted);
        }).ToList();

        var activeFocals = allRows.Where(r => r.IsActive).ToList();
        var summary = new FocalUserSummaryStats(
            TotalFocalAccounts: allRows.Count,
            ActiveAccounts: activeFocals.Count,
            InactiveAccounts: allRows.Count - activeFocals.Count,
            PendingPasswordChange: allRows.Count(r => r.RequiresPasswordChange),
            AssignedSectorsCovered: activeFocals.Where(r => !string.IsNullOrWhiteSpace(r.Sector)).Select(r => r.Sector!).Distinct().Count(),
            OpenAssignedCases: allRows.Sum(r => r.ActiveCaseCount));

        IEnumerable<FocalUserRow> filtered = allRows;
        var term = (q.Search ?? "").Trim();
        if (term.Length > 0)
        {
            filtered = filtered.Where(r =>
                r.StaffId.Contains(term, StringComparison.OrdinalIgnoreCase)
                || r.FullName.Contains(term, StringComparison.OrdinalIgnoreCase)
                || r.Username.Contains(term, StringComparison.OrdinalIgnoreCase)
                || r.Email.Contains(term, StringComparison.OrdinalIgnoreCase)
                || r.Position.Contains(term, StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrWhiteSpace(r.Sector) && r.Sector.Contains(term, StringComparison.OrdinalIgnoreCase)));
        }

        if (!string.IsNullOrWhiteSpace(q.Sector))
        {
            if (q.Sector == "__unassigned__")
                filtered = filtered.Where(r => string.IsNullOrWhiteSpace(r.Sector));
            else
            {
                var normSec = SectorCatalog.NormalizeAssignable(q.Sector) ?? q.Sector;
                filtered = filtered.Where(r => string.Equals(r.Sector, normSec, StringComparison.OrdinalIgnoreCase));
            }
        }

        if (q.IsActive is { } activeFilter)
            filtered = filtered.Where(r => r.IsActive == activeFilter);

        var paged = Paging.Page(filtered.ToList(), q.Page, Math.Max(1, q.PageSize));
        return ServiceResult<FocalUserListResult>.Ok(new FocalUserListResult(summary, paged));
    }

    public async Task<ServiceResult<FocalUserDetail>> GetDetailAsync(string userId)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var (_, authErr) = await _access.AuthorizeAsync(db, UserRole.Administrator);
        if (authErr is not null) return ServiceResult<FocalUserDetail>.From(authErr);

        var user = await db.Users.AsNoTracking().Include(u => u.RoleNavigation).FirstOrDefaultAsync(u => u.Id == userId);
        if (user is null) return ServiceResult<FocalUserDetail>.Fail(ErrorCode.NotFound, "Staff account not found.");
        if (user.RoleId != RoleIds.FocalPerson)
            return ServiceResult<FocalUserDetail>.Fail(ErrorCode.Forbidden, "Administrator accounts cannot be modified from Focal Person User Management.");

        var clients = await db.Clients.AsNoTracking()
            .Where(c => c.AssignedFocalPersonId == userId || (!string.IsNullOrWhiteSpace(user.Sector) && c.Sector == user.Sector))
            .Select(c => new { c.Id, c.AssignedFocalPersonId, c.Sector, c.Status })
            .ToListAsync();

        var direct = clients.Where(c => c.AssignedFocalPersonId == userId).ToList();
        var draftClientCount = await db.IntakeForms.AsNoTracking()
            .Where(i => i.Status == IntakeWorkflowStatus.Draft)
            .Join(db.Clients.AsNoTracking().Where(c => c.Status != CaseStatus.Closed),
                i => i.ClientId, c => c.Id,
                (i, c) => new { i.ClientId, i.EncodedByUserId, c.AssignedFocalPersonId })
            .Where(x => x.AssignedFocalPersonId == userId || x.EncodedByUserId == userId)
            .Select(x => x.ClientId)
            .Distinct()
            .CountAsync();

        var draftReports = await db.Reports.AsNoTracking().CountAsync(r => r.FocalPersonId == userId && r.Status == ReportStatus.Draft);
        var submittedOrApprovedReports = await db.Reports.AsNoTracking()
            .CountAsync(r => r.FocalPersonId == userId && r.Status != ReportStatus.Draft);
        var totalIntakesEncoded = await db.IntakeForms.AsNoTracking().CountAsync(i => i.EncodedByUserId == userId);
        var referralsRecorded = await db.Referrals.AsNoTracking().CountAsync(r => r.CreatedById == userId);

        var history = await db.SectorAssignments.AsNoTracking()
            .Where(a => a.UserId == userId)
            .OrderByDescending(a => a.AssignedAt)
            .ThenByDescending(a => a.Id)
            .Select(a => new SectorAssignmentHistoryRow(a.Id, a.Sector, a.PreviousSector, a.AssignedByName, a.AssignedAt, a.IsCurrent))
            .ToListAsync();

        var row = new FocalUserRow(
            user.Id,
            string.IsNullOrWhiteSpace(user.StaffId) ? User.FormatStaffId(user.Id) : user.StaffId,
            user.Name,
            user.FirstName,
            user.MiddleName,
            user.LastName,
            user.Suffix,
            user.Username,
            user.Email,
            user.ContactNumber,
            user.Position,
            user.Sector,
            user.IsActive,
            user.RequiresPasswordChange,
            user.LastLoginAt,
            user.CreatedAt,
            user.DeactivatedAt,
            direct.Count,
            direct.Count(c => c.Status.IsActive()),
            draftClientCount,
            draftReports,
            user.IsActive ? clients.Count : direct.Count);

        return ServiceResult<FocalUserDetail>.Ok(new FocalUserDetail(
            Account: row,
            ClosedCasesCount: direct.Count(c => c.Status == CaseStatus.Closed),
            ConfirmedNotClosedCount: direct.Count(c => c.Status == CaseStatus.Confirmed),
            TotalIntakesEncoded: totalIntakesEncoded,
            ReferralsRecordedCount: referralsRecorded,
            SubmittedOrApprovedReportsCount: submittedOrApprovedReports,
            PasswordChangedAt: user.PasswordChangedAt,
            SectorHistory: history));
    }

    public async Task<ServiceResult<CreatedFocalPersonOutcome>> CreateAsync(CreateFocalPersonRequest r)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var (actor, authErr) = await _access.AuthorizeAsync(db, UserRole.Administrator);
        if (authErr is not null) return ServiceResult<CreatedFocalPersonOutcome>.From(authErr);

        var first = Text.NormalizeSpaces(r.FirstName);
        var middle = Text.NormalizeSpaces(r.MiddleName);
        var last = Text.NormalizeSpaces(r.LastName);
        var suffix = Text.NormalizeSpaces(r.Suffix);
        var position = string.IsNullOrWhiteSpace(r.Position) ? "Social Welfare Officer I" : Text.NormalizeSpaces(r.Position);
        var email = AccountCredentialRules.NormalizeEmail(r.Email);
        var username = AccountCredentialRules.NormalizeUsername(r.Username);
        var phone = PhoneRules.Normalize(r.ContactNumber);
        var sector = SectorCatalog.NormalizeAssignable(r.Sector);

        var errors = ValidateProfileFields(first, last, email, username, phone, position);
        if (sector is null) errors.Add("Select an assigned DSWD target sector.");
        if (errors.Count > 0) return ServiceResult<CreatedFocalPersonOutcome>.Fail(ErrorCode.Validation, errors);

        if (await db.Users.AsNoTracking().AnyAsync(u => u.Username.ToLower() == username))
            return ServiceResult<CreatedFocalPersonOutcome>.Fail(ErrorCode.Conflict, $"Username '{username}' is already taken. Choose a unique username.");
        if (await db.Users.AsNoTracking().AnyAsync(u => u.Email.ToLower() == email))
            return ServiceResult<CreatedFocalPersonOutcome>.Fail(ErrorCode.Conflict, $"Email address '{email}' is already registered to another user.");

        var tempPassword = AccountCredentialRules.GenerateTemporaryPassword();
        var fullName = AccountCredentialRules.ComposeFullName(first, middle, last, suffix);
        var now = _clock.UtcNow;

        var user = new User
        {
            StaffId = "",
            Username = username,
            FirstName = first,
            MiddleName = middle,
            LastName = last,
            Suffix = suffix,
            Name = fullName,
            Email = email,
            ContactNumber = phone,
            PasswordHash = _hasher.Hash(tempPassword),
            RoleId = RoleIds.FocalPerson, // Role strictly bound to dbo.Roles R00002 (Focal Person); never escalates
            Position = position,
            Sector = sector,
            IsActive = r.IsActive,
            RequiresPasswordChange = true,
            LastLoginAt = null,
            PasswordChangedAt = now,
            DeactivatedAt = r.IsActive ? null : now,
            SessionVersion = 1,
            CreatedAt = now
        };

        try
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            db.Users.Add(user);
            await db.SaveChangesAsync();

            user.StaffId = User.FormatStaffId(user.Id);
            if (r.IsActive)
            {
                db.SectorAssignments.Add(new SectorAssignment
                {
                    UserId = user.Id,
                    Sector = sector!,
                    PreviousSector = null,
                    AssignedById = actor!.Id,
                    AssignedByName = actor.Name,
                    AssignedAt = now,
                    IsCurrent = true
                });
            }

            AuditLog.Add(db, _clock, actor, AuditActions.FocalAccountCreated, "User", user.Id,
                $"Created Focal Person account {user.StaffId} ({user.Name}, username: {user.Username}) with sector '{sector}' ({(user.IsActive ? "Active" : "Inactive")}); temporary password issued (first-login password change required).",
                null, "(new)", $"{user.StaffId} | {sector} | {(user.IsActive ? "Active" : "Inactive")}");

            await db.SaveChangesAsync();
            await tx.CommitAsync();
        }
        catch (DbUpdateException ex) when (DatabaseExceptionHelper.IsUniqueViolation(ex))
        {
            return ServiceResult<CreatedFocalPersonOutcome>.Fail(ErrorCode.Conflict,
                "A duplicate Staff ID, username, or email address prevented creating this account.");
        }

        var row = new FocalUserRow(
            user.Id, user.StaffId, user.Name, user.FirstName, user.MiddleName, user.LastName, user.Suffix,
            user.Username, user.Email, user.ContactNumber, user.Position, user.Sector, user.IsActive,
            user.RequiresPasswordChange, user.LastLoginAt, user.CreatedAt, user.DeactivatedAt,
            0, 0, 0, 0, 0);

        return ServiceResult<CreatedFocalPersonOutcome>.Ok(new CreatedFocalPersonOutcome(row, tempPassword));
    }

    public async Task<ServiceResult<FocalUserRow>> UpdateAsync(string userId, UpdateFocalPersonRequest r)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var (actor, authErr) = await _access.AuthorizeAsync(db, UserRole.Administrator);
        if (authErr is not null) return ServiceResult<FocalUserRow>.From(authErr);

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId);
        if (user is null) return ServiceResult<FocalUserRow>.Fail(ErrorCode.NotFound, "Staff account not found.");
        if (user.Role != UserRole.FocalPerson)
            return ServiceResult<FocalUserRow>.Fail(ErrorCode.Forbidden, "Administrator accounts cannot be edited from Focal Person User Management.");

        var first = Text.NormalizeSpaces(r.FirstName);
        var middle = Text.NormalizeSpaces(r.MiddleName);
        var last = Text.NormalizeSpaces(r.LastName);
        var suffix = Text.NormalizeSpaces(r.Suffix);
        var position = string.IsNullOrWhiteSpace(r.Position) ? user.Position : Text.NormalizeSpaces(r.Position);
        var email = AccountCredentialRules.NormalizeEmail(r.Email);
        var username = AccountCredentialRules.NormalizeUsername(r.Username);
        var phone = PhoneRules.Normalize(r.ContactNumber);

        var errors = ValidateProfileFields(first, last, email, username, phone, position);
        if (errors.Count > 0) return ServiceResult<FocalUserRow>.Fail(ErrorCode.Validation, errors);

        if (await db.Users.AsNoTracking().AnyAsync(u => u.Id != userId && u.Username.ToLower() == username))
            return ServiceResult<FocalUserRow>.Fail(ErrorCode.Conflict, $"Username '{username}' is already taken by another user.");
        if (await db.Users.AsNoTracking().AnyAsync(u => u.Id != userId && u.Email.ToLower() == email))
            return ServiceResult<FocalUserRow>.Fail(ErrorCode.Conflict, $"Email address '{email}' is already registered to another user.");

        var nextName = AccountCredentialRules.ComposeFullName(first, middle, last, suffix);
        var changes = new List<string>();
        if (user.Name != nextName) changes.Add($"Name: '{user.Name}' -> '{nextName}'");
        if (user.Username != username) changes.Add($"Username: '{user.Username}' -> '{username}'");
        if (user.Email != email) changes.Add($"Email: '{user.Email}' -> '{email}'");
        if (user.ContactNumber != phone) changes.Add($"Contact updated");
        if (user.Position != position) changes.Add($"Position: '{user.Position}' -> '{position}'");

        var prevSummary = $"{user.Name} ({user.Username})";
        var nextSummary = $"{nextName} ({username})";

        user.FirstName = first;
        user.MiddleName = middle;
        user.LastName = last;
        user.Suffix = suffix;
        user.Name = nextName;
        user.Username = username;
        user.Email = email;
        user.ContactNumber = phone;
        user.Position = position;
        if (string.IsNullOrWhiteSpace(user.StaffId))
            user.StaffId = User.FormatStaffId(user.Id);

        if (changes.Count > 0)
        {
            AuditLog.Add(db, _clock, actor, AuditActions.FocalAccountUpdated, "User", user.Id,
                $"Updated Focal Person account {user.StaffId} ({user.Name}): {string.Join("; ", changes)}.",
                null, prevSummary, nextSummary);
        }

        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (DatabaseExceptionHelper.IsUniqueViolation(ex))
        {
            return ServiceResult<FocalUserRow>.Fail(ErrorCode.Conflict,
                "A duplicate username or email address prevented saving account changes.");
        }

        var detailRes = await GetDetailAsync(user.Id);
        return detailRes.Success
            ? ServiceResult<FocalUserRow>.Ok(detailRes.Value!.Account)
            : ServiceResult<FocalUserRow>.From(detailRes);
    }

    public async Task<ServiceResult> AssignSectorAsync(string userId, string? sector)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var (actor, authErr) = await _access.AuthorizeAsync(db, UserRole.Administrator);
        if (authErr is not null) return authErr;

        return await AssignmentService.AssignSectorCoreAsync(db, actor!, userId, sector, _clock);
    }

    public async Task<ServiceResult<PasswordResetOutcome>> ResetPasswordAsync(string userId)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var (actor, authErr) = await _access.AuthorizeAsync(db, UserRole.Administrator);
        if (authErr is not null) return ServiceResult<PasswordResetOutcome>.From(authErr);

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId);
        if (user is null) return ServiceResult<PasswordResetOutcome>.Fail(ErrorCode.NotFound, "Staff account not found.");
        if (user.RoleId != RoleIds.FocalPerson)
            return ServiceResult<PasswordResetOutcome>.Fail(ErrorCode.Forbidden, "Administrator passwords cannot be reset through Focal Person User Management.");

        var tempPassword = AccountCredentialRules.GenerateTemporaryPassword();
        var now = _clock.UtcNow;

        user.PasswordHash = _hasher.Hash(tempPassword);
        user.RequiresPasswordChange = true;
        user.PasswordChangedAt = now;
        user.SessionVersion++;
        var staffId = string.IsNullOrWhiteSpace(user.StaffId) ? User.FormatStaffId(user.Id) : user.StaffId;

        AuditLog.Add(db, _clock, actor, AuditActions.FocalPasswordReset, "User", user.Id,
            $"Initiated password reset for Focal Person {staffId} ({user.Name}); temporary password issued, prior credentials invalidated, and password change required upon next login.");

        await db.SaveChangesAsync();

        return ServiceResult<PasswordResetOutcome>.Ok(new PasswordResetOutcome(
            user.Id, staffId, user.Name, user.Username, user.Email, tempPassword));
    }

    public async Task<ServiceResult<DeactivationImpact>> GetDeactivationImpactAsync(string userId)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var (_, authErr) = await _access.AuthorizeAsync(db, UserRole.Administrator);
        if (authErr is not null) return ServiceResult<DeactivationImpact>.From(authErr);

        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
        if (user is null) return ServiceResult<DeactivationImpact>.Fail(ErrorCode.NotFound, "Staff account not found.");
        if (user.RoleId != RoleIds.FocalPerson)
            return ServiceResult<DeactivationImpact>.Fail(ErrorCode.Forbidden, "Administrator accounts cannot be deactivated from Focal Person User Management.");

        var assignedClients = await db.Clients.AsNoTracking()
            .Where(c => c.AssignedFocalPersonId == userId)
            .Select(c => new { c.Id, c.Status })
            .ToListAsync();

        var activeCount = assignedClients.Count(c => c.Status.IsActive());
        var confirmedPendingClosure = assignedClients.Count(c => c.Status == CaseStatus.Confirmed);
        var closedCount = assignedClients.Count(c => c.Status == CaseStatus.Closed);

        var unfinishedDraftClients = await db.IntakeForms.AsNoTracking()
            .Where(i => i.Status == IntakeWorkflowStatus.Draft)
            .Join(db.Clients.AsNoTracking().Where(c => c.Status != CaseStatus.Closed),
                i => i.ClientId, c => c.Id,
                (i, c) => new { i.ClientId, i.EncodedByUserId, c.AssignedFocalPersonId })
            .Where(x => x.AssignedFocalPersonId == userId || x.EncodedByUserId == userId)
            .Select(x => x.ClientId)
            .Distinct()
            .CountAsync();

        var draftReportsCount = await db.Reports.AsNoTracking()
            .CountAsync(r => r.FocalPersonId == userId && r.Status == ReportStatus.Draft);
        var submittedReportsCount = await db.Reports.AsNoTracking()
            .CountAsync(r => r.FocalPersonId == userId && r.Status != ReportStatus.Draft);

        var otherActiveFocals = await db.Users.AsNoTracking()
            .Where(u => u.RoleId == RoleIds.FocalPerson && u.IsActive && u.Id != userId)
            .OrderBy(u => u.Name)
            .ToListAsync();

        var directCounts = await db.Clients.AsNoTracking()
            .Where(c => c.Status != CaseStatus.Closed)
            .GroupBy(c => c.AssignedFocalPersonId)
            .Select(g => new { FocalId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.FocalId, x => x.Count);

        var isOnlyActiveInSector = !string.IsNullOrWhiteSpace(user.Sector)
            && !otherActiveFocals.Any(f => string.Equals(f.Sector, user.Sector, StringComparison.OrdinalIgnoreCase));

        var requiresReassignment = activeCount > 0 || confirmedPendingClosure > 0 || unfinishedDraftClients > 0;
        var staffId = string.IsNullOrWhiteSpace(user.StaffId) ? User.FormatStaffId(user.Id) : user.StaffId;

        var options = otherActiveFocals.Select(f => new ReplacementFocalOption(
            f.Id,
            string.IsNullOrWhiteSpace(f.StaffId) ? User.FormatStaffId(f.Id) : f.StaffId,
            f.Name,
            f.Sector,
            directCounts.GetValueOrDefault(f.Id))).ToList();

        return ServiceResult<DeactivationImpact>.Ok(new DeactivationImpact(
            user.Id,
            staffId,
            user.Name,
            user.Sector,
            user.IsActive,
            activeCount,
            confirmedPendingClosure,
            closedCount,
            unfinishedDraftClients,
            draftReportsCount,
            submittedReportsCount,
            isOnlyActiveInSector,
            requiresReassignment,
            options));
    }

    public async Task<ServiceResult<DeactivationOutcome>> DeactivateAsync(string userId, string? reassignToUserId = null)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var (actor, authErr) = await _access.AuthorizeAsync(db, UserRole.Administrator);
        if (authErr is not null) return ServiceResult<DeactivationOutcome>.From(authErr);

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId);
        if (user is null) return ServiceResult<DeactivationOutcome>.Fail(ErrorCode.NotFound, "Staff account not found.");
        if (user.RoleId != RoleIds.FocalPerson)
            return ServiceResult<DeactivationOutcome>.Fail(ErrorCode.Forbidden, "Administrator accounts cannot be deactivated from Focal Person User Management.");
        if (!user.IsActive)
            return ServiceResult<DeactivationOutcome>.Fail(ErrorCode.InvalidState, $"{user.Name} is already deactivated.");

        var openAssignedClients = await db.Clients
            .Where(c => c.AssignedFocalPersonId == userId && c.Status != CaseStatus.Closed)
            .ToListAsync();

        var draftClientIds = await db.IntakeForms.AsNoTracking()
            .Where(i => i.Status == IntakeWorkflowStatus.Draft)
            .Select(i => new { i.ClientId, i.EncodedByUserId })
            .ToListAsync();

        var openIds = openAssignedClients.Select(c => c.Id).ToHashSet();
        var draftEncodedClientIds = draftClientIds
            .Where(d => d.EncodedByUserId == userId && !openIds.Contains(d.ClientId))
            .Select(d => d.ClientId)
            .Distinct()
            .ToList();

        var extraDraftClients = new List<Client>();
        if (draftEncodedClientIds.Count > 0)
        {
            var inactiveFocalIds = (await db.Users.AsNoTracking()
                .Where(u => !u.IsActive || u.Id == userId)
                .Select(u => u.Id)
                .ToListAsync()).ToHashSet();

            extraDraftClients = await db.Clients
                .Where(c => draftEncodedClientIds.Contains(c.Id)
                         && c.Status != CaseStatus.Closed
                         && inactiveFocalIds.Contains(c.AssignedFocalPersonId))
                .ToListAsync();
        }

        var clientsToTransfer = openAssignedClients.Concat(extraDraftClients).DistinctBy(c => c.Id).ToList();
        User? replacement = null;

        if (clientsToTransfer.Count > 0)
        {
            if (string.IsNullOrWhiteSpace(reassignToUserId) || reassignToUserId == userId)
            {
                return ServiceResult<DeactivationOutcome>.Fail(ErrorCode.InvalidState,
                    $"This Focal Person has {clientsToTransfer.Count} open casework/draft record(s). Select an active replacement Focal Person before deactivating the account.");
            }

            replacement = await db.Users.FirstOrDefaultAsync(u => u.Id == reassignToUserId && u.RoleId == RoleIds.FocalPerson && u.IsActive);
            if (replacement is null)
            {
                return ServiceResult<DeactivationOutcome>.Fail(ErrorCode.Validation,
                    "Selected replacement Focal Person does not exist or is inactive.");
            }
        }
        else if (!string.IsNullOrWhiteSpace(reassignToUserId) && reassignToUserId != userId)
        {
            replacement = await db.Users.FirstOrDefaultAsync(u => u.Id == reassignToUserId && u.RoleId == RoleIds.FocalPerson && u.IsActive);
        }

        var staffId = string.IsNullOrWhiteSpace(user.StaffId) ? User.FormatStaffId(user.Id) : user.StaffId;
        var repStaffId = replacement is null ? null : (string.IsNullOrWhiteSpace(replacement.StaffId) ? User.FormatStaffId(replacement.Id) : replacement.StaffId);
        var now = _clock.UtcNow;

        await using var tx = await db.Database.BeginTransactionAsync();

        var draftClientSet = draftClientIds.Select(d => d.ClientId).ToHashSet();
        var transferredDraftClients = 0;

        if (replacement is not null)
        {
            foreach (var c in clientsToTransfer)
            {
                c.AssignedFocalPersonId = replacement.Id;
                if (draftClientSet.Contains(c.Id))
                    transferredDraftClients++;

                // Preserve historical status while leaving a transparent transfer entry; never overwrite IntakeForm.EncodedByUserId/Name.
                db.CaseStatusHistory.Add(new CaseStatusHistory
                {
                    ClientId = c.Id,
                    FromStatus = c.Status,
                    ToStatus = c.Status,
                    ChangedById = actor!.Id,
                    ChangedByName = actor.Name,
                    ChangedAt = now,
                    Note = $"Open casework reassigned from deactivated Staff {staffId} ({user.Name}) to Staff {repStaffId} ({replacement.Name}). Historical encoding attribution preserved."
                });
            }
        }

        foreach (var sa in await db.SectorAssignments.Where(a => a.UserId == user.Id && a.IsCurrent).ToListAsync())
            sa.IsCurrent = false;

        user.IsActive = false;
        user.DeactivatedAt = now;
        user.SessionVersion++;

        var transferNote = replacement is null
            ? "No open cases required reassignment."
            : $"Transferred {clientsToTransfer.Count} open client/draft record(s) to Staff {repStaffId} ({replacement.Name}) while preserving historical staff attribution.";

        AuditLog.Add(db, _clock, actor, AuditActions.FocalDeactivated, "User", user.Id,
            $"Deactivated Focal Person account {staffId} ({user.Name}); active sessions invalidated. {transferNote}",
            null, "Active", replacement is null ? "Inactive" : $"Inactive -> Reassigned to {repStaffId}");

        await db.SaveChangesAsync();
        await tx.CommitAsync();

        return ServiceResult<DeactivationOutcome>.Ok(new DeactivationOutcome(
            user.Id, staffId, clientsToTransfer.Count, transferredDraftClients, repStaffId, replacement?.Name));
    }

    public async Task<ServiceResult<FocalUserRow>> ReactivateAsync(string userId, string? sector = null)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var (actor, authErr) = await _access.AuthorizeAsync(db, UserRole.Administrator);
        if (authErr is not null) return ServiceResult<FocalUserRow>.From(authErr);

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId);
        if (user is null) return ServiceResult<FocalUserRow>.Fail(ErrorCode.NotFound, "Staff account not found.");
        if (user.RoleId != RoleIds.FocalPerson)
            return ServiceResult<FocalUserRow>.Fail(ErrorCode.Forbidden, "Administrator accounts cannot be modified from Focal Person User Management.");
        if (user.IsActive)
            return ServiceResult<FocalUserRow>.Fail(ErrorCode.InvalidState, $"{user.Name} is already active.");

        var resolvedSector = !string.IsNullOrWhiteSpace(sector)
            ? SectorCatalog.NormalizeAssignable(sector)
            : SectorCatalog.NormalizeAssignable(user.Sector);

        if (!string.IsNullOrWhiteSpace(sector) && resolvedSector is null)
            return ServiceResult<FocalUserRow>.Fail(ErrorCode.Validation, "Select a valid target sector.");

        var prevSector = user.Sector;
        var now = _clock.UtcNow;
        user.IsActive = true;
        user.DeactivatedAt = null;
        user.SessionVersion++;
        var staffId = string.IsNullOrWhiteSpace(user.StaffId) ? User.FormatStaffId(user.Id) : user.StaffId;

        if (!string.IsNullOrWhiteSpace(resolvedSector))
        {
            foreach (var sa in await db.SectorAssignments.Where(a => a.UserId == user.Id && a.IsCurrent).ToListAsync())
                sa.IsCurrent = false;

            db.SectorAssignments.Add(new SectorAssignment
            {
                UserId = user.Id,
                Sector = resolvedSector,
                PreviousSector = prevSector,
                AssignedById = actor!.Id,
                AssignedByName = actor.Name,
                AssignedAt = now,
                IsCurrent = true
            });
            user.Sector = resolvedSector;
        }

        AuditLog.Add(db, _clock, actor, AuditActions.FocalReactivated, "User", user.Id,
            $"Reactivated Focal Person account {staffId} ({user.Name})"
            + (string.IsNullOrWhiteSpace(user.Sector) ? "." : $" with sector '{user.Sector}'."),
            null, "Inactive", $"Active ({user.Sector ?? "Unassigned"})");

        if (!string.IsNullOrWhiteSpace(resolvedSector) && !string.Equals(prevSector, resolvedSector, StringComparison.Ordinal))
        {
            AuditLog.Add(db, _clock, actor, AuditActions.FocalSectorReassigned, "User", user.Id,
                $"Reassigned sector for Staff {staffId} ({user.Name}) from '{prevSector ?? "(none)"}' to '{resolvedSector}' upon reactivation.",
                null, prevSector ?? "(none)", resolvedSector);
        }

        await db.SaveChangesAsync();

        var detailRes = await GetDetailAsync(user.Id);
        return detailRes.Success
            ? ServiceResult<FocalUserRow>.Ok(detailRes.Value!.Account)
            : ServiceResult<FocalUserRow>.From(detailRes);
    }

    public async Task<ServiceResult<PagedResult<AuditRow>>> GetAccountActivityAsync(
        string userId,
        int page = 1,
        int pageSize = Paging.ManagementPageSize)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var (_, authErr) = await _access.AuthorizeAsync(db, UserRole.Administrator);
        if (authErr is not null) return ServiceResult<PagedResult<AuditRow>>.From(authErr);

        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
        if (user is null) return ServiceResult<PagedResult<AuditRow>>.Fail(ErrorCode.NotFound, "Staff account not found.");
        if (user.RoleId != RoleIds.FocalPerson)
            return ServiceResult<PagedResult<AuditRow>>.Fail(ErrorCode.Forbidden, "Administrator account activity is managed in the system Audit Trail.");

        var idStr = user.Id;
        var staffId = user.StaffId;
        var entries = await db.AuditEntries.AsNoTracking()
            .Where(a => a.UserId == userId
                     || (a.EntityType == "User" && (a.EntityId == idStr || (staffId != "" && a.EntityId == staffId))))
            .OrderByDescending(a => a.Timestamp)
            .ToListAsync();

        var clientIds = entries.Where(e => !string.IsNullOrEmpty(e.ClientId)).Select(e => e.ClientId!).Distinct().ToList();
        var names = clientIds.Count == 0
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : await db.Clients.AsNoTracking().Where(c => clientIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.FullName);

        var rows = entries.Select(e => new AuditRow(
            e.Id,
            e.Timestamp,
            e.UserId,
            e.UserName,
            e.Role,
            e.Action,
            e.EntityType,
            e.EntityId,
            !string.IsNullOrEmpty(e.ClientId) && names.TryGetValue(e.ClientId, out var n)
                ? e.Description.Replace("{client}", NameMasker.Mask(n))
                : e.Description.Replace("{client}", "a client"),
            e.PreviousState,
            e.NewState)).ToList();

        return ServiceResult<PagedResult<AuditRow>>.Ok(Paging.Page(rows, page, Math.Max(1, pageSize)));
    }

    private static List<string> ValidateProfileFields(
        string first, string last, string email, string username, string phone, string position)
    {
        var e = new List<string>();
        if (string.IsNullOrWhiteSpace(first)) e.Add("First name is required.");
        else if (first.Length > 100) e.Add("First name must be 100 characters or fewer.");
        if (string.IsNullOrWhiteSpace(last)) e.Add("Last name is required.");
        else if (last.Length > 100) e.Add("Last name must be 100 characters or fewer.");
        if (string.IsNullOrWhiteSpace(email)) e.Add("Email address is required.");
        else if (!AccountCredentialRules.IsValidEmail(email)) e.Add("Enter a valid email address.");
        if (string.IsNullOrWhiteSpace(username)) e.Add("Username is required.");
        else if (!AccountCredentialRules.IsValidUsername(username))
            e.Add("Username must be 3–50 lowercase characters (letters, digits, '.', '_', or '-') and cannot start or end with punctuation.");
        if (string.IsNullOrWhiteSpace(phone)) e.Add("Contact number is required.");
        else if (!PhoneRules.IsValid(phone)) e.Add(PhoneRules.InvalidMessage);
        if (string.IsNullOrWhiteSpace(position)) e.Add("Position / title is required.");
        return e;
    }
}

public sealed class AuditQuery
{
    public string? Search { get; set; }
    public string? Action { get; set; }
    public string? Role { get; set; }
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = Paging.DefaultPageSize;
}

public sealed record AuditRow(string Id, DateTime Timestamp, string? UserId, string UserName, string Role, string Action,
    string EntityType, string EntityId, string Description, string? PreviousState, string? NewState);

public sealed record AuditSummaryStats(
    int TotalEvents,
    int EventsToday,
    int LoginSuccesses,
    int FailedLogins,
    int DistinctActingUsers,
    int CaseworkAndIntakeEvents,
    int ClientEvents,
    int IntakeEvents,
    int ReferralEvents,
    int GovernanceAndExportEvents,
    int ReportEvents,
    int ExportEvents);

public sealed class AuditService
{
    private readonly IDbContextFactory<UnaDbContext> _factory;
    private readonly AccessService _access;
    private readonly IClock _clock;

    public AuditService(IDbContextFactory<UnaDbContext> factory, AccessService access, IClock? clock = null)
    {
        _factory = factory;
        _access = access;
        _clock = clock ?? new SystemClock();
    }

    public async Task<ServiceResult<AuditSummaryStats>> GetSummaryStatsAsync()
    {
        await using var db = await _factory.CreateDbContextAsync();
        var actor = await _access.ActorAsync(db);
        if (actor is null) return ServiceResult<AuditSummaryStats>.From(AccessService.NotSignedIn());
        if (actor.Role != UserRole.Administrator) return ServiceResult<AuditSummaryStats>.From(AccessService.AdminOnly());

        var actionCounts = await db.AuditEntries.AsNoTracking()
            .GroupBy(a => a.Action)
            .Select(g => new { Action = g.Key, Count = g.Count() })
            .ToListAsync();

        var countByAction = actionCounts.ToDictionary(x => x.Action, x => x.Count, StringComparer.Ordinal);
        int CountOf(params string[] actions) => actions.Sum(act => countByAction.GetValueOrDefault(act));

        var todayLocal = PhTime.Today(_clock.UtcNow);
        var utcStart = PhTime.ToUtc(todayLocal);
        var utcEnd = PhTime.ToUtc(todayLocal.AddDays(1));

        var totalEvents = actionCounts.Sum(x => x.Count);
        var eventsToday = await db.AuditEntries.AsNoTracking()
            .CountAsync(a => a.Timestamp >= utcStart && a.Timestamp < utcEnd);
        var distinctUsers = await db.AuditEntries.AsNoTracking()
            .Where(a => !string.IsNullOrEmpty(a.UserId))
            .Select(a => a.UserId!)
            .Distinct()
            .CountAsync();

        var loginSuccesses = CountOf(AuditActions.LoginSuccess);
        var failedLogins = CountOf(AuditActions.LoginFailed);
        var clientEvents = CountOf(
            AuditActions.ClientCreated, AuditActions.ClientUpdated, AuditActions.DocumentUpdated,
            AuditActions.CaseNoteUpdated, AuditActions.ServiceHoursUpdated, AuditActions.StatusTransition,
            AuditActions.CaseClosed, AuditActions.CommunicationCreated);
        var intakeEvents = CountOf(AuditActions.IntakeSaved, AuditActions.IntakeCompleted, AuditActions.IntakeReviewed);
        var referralEvents = CountOf(AuditActions.ReferralCreated, AuditActions.ReferralUpdated);
        var reportEvents = CountOf(
            AuditActions.ClientRemarksUpdated, AuditActions.DraftCreated, AuditActions.DraftUpdated,
            AuditActions.ReportSubmitted, AuditActions.ReportApproved,
            AuditActions.FocalAccountCreated, AuditActions.FocalAccountUpdated, AuditActions.FocalAssigned,
            AuditActions.FocalSectorReassigned, AuditActions.FocalPasswordReset, AuditActions.PasswordChanged,
            AuditActions.FocalDeactivated, AuditActions.FocalReactivated);
        var exportEvents = CountOf(AuditActions.ExcelExport, AuditActions.PdfExport);

        return ServiceResult<AuditSummaryStats>.Ok(new AuditSummaryStats(
            TotalEvents: totalEvents,
            EventsToday: eventsToday,
            LoginSuccesses: loginSuccesses,
            FailedLogins: failedLogins,
            DistinctActingUsers: distinctUsers,
            CaseworkAndIntakeEvents: clientEvents + intakeEvents + referralEvents,
            ClientEvents: clientEvents,
            IntakeEvents: intakeEvents,
            ReferralEvents: referralEvents,
            GovernanceAndExportEvents: reportEvents + exportEvents,
            ReportEvents: reportEvents,
            ExportEvents: exportEvents));
    }

    public async Task<ServiceResult<PagedResult<AuditRow>>> QueryAsync(AuditQuery q)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var actor = await _access.ActorAsync(db);
        if (actor is null) return ServiceResult<PagedResult<AuditRow>>.From(AccessService.NotSignedIn());
        if (actor.Role != UserRole.Administrator) return ServiceResult<PagedResult<AuditRow>>.From(AccessService.AdminOnly());

        var query = db.AuditEntries.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(q.Action)) query = query.Where(a => a.Action == q.Action);
        if (!string.IsNullOrWhiteSpace(q.Role)) query = query.Where(a => a.Role == q.Role);
        if (q.From is { } from) query = query.Where(a => a.Timestamp >= PhTime.ToUtc(from.Date));
        if (q.To is { } to) query = query.Where(a => a.Timestamp < PhTime.ToUtc(to.Date.AddDays(1)));

        var term = (q.Search ?? "").Trim();
        var pageSize = Math.Max(1, q.PageSize);
        if (term.Length == 0)
        {
            var total = await query.CountAsync();
            var totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
            var page = Math.Clamp(q.Page < 1 ? 1 : q.Page, 1, totalPages);
            var pagedEntries = await query.OrderByDescending(a => a.Timestamp)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();

            var pagedClientIds = pagedEntries.Where(e => !string.IsNullOrEmpty(e.ClientId)).Select(e => e.ClientId!).Distinct().ToList();
            var pagedNames = pagedClientIds.Count == 0
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : await db.Clients.AsNoTracking().Where(c => pagedClientIds.Contains(c.Id))
                    .ToDictionaryAsync(c => c.Id, c => c.FullName);

            var pagedRows = pagedEntries.Select(e => new AuditRow(e.Id, e.Timestamp, e.UserId, e.UserName, e.Role, e.Action,
                e.EntityType, e.EntityId,
                !string.IsNullOrEmpty(e.ClientId) && pagedNames.TryGetValue(e.ClientId, out var n)
                    ? e.Description.Replace("{client}", NameMasker.Mask(n))
                    : e.Description.Replace("{client}", "a client"),
                e.PreviousState, e.NewState)).ToList();

            return ServiceResult<PagedResult<AuditRow>>.Ok(
                new PagedResult<AuditRow>(pagedRows, new PageInfo(page, pageSize, total)));
        }

        var entries = await query.OrderByDescending(a => a.Timestamp).ToListAsync();

        var clientIds = entries.Where(e => !string.IsNullOrEmpty(e.ClientId)).Select(e => e.ClientId!).Distinct().ToList();
        var names = clientIds.Count == 0
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : await db.Clients.AsNoTracking().Where(c => clientIds.Contains(c.Id))
                .ToDictionaryAsync(c => c.Id, c => c.FullName);

        var rows = entries.Select(e => new AuditRow(e.Id, e.Timestamp, e.UserId, e.UserName, e.Role, e.Action,
            e.EntityType, e.EntityId,
            !string.IsNullOrEmpty(e.ClientId) && names.TryGetValue(e.ClientId, out var n)
                ? e.Description.Replace("{client}", NameMasker.Mask(n))
                : e.Description.Replace("{client}", "a client"),
            e.PreviousState, e.NewState));

        rows = rows.Where(r => r.Description.Contains(term, StringComparison.OrdinalIgnoreCase)
                            || r.UserName.Contains(term, StringComparison.OrdinalIgnoreCase)
                            || r.Action.Contains(term, StringComparison.OrdinalIgnoreCase)
                            || r.EntityType.Contains(term, StringComparison.OrdinalIgnoreCase)
                            || r.EntityId.Contains(term, StringComparison.OrdinalIgnoreCase)
                            || (r.PreviousState ?? "").Contains(term, StringComparison.OrdinalIgnoreCase)
                            || (r.NewState ?? "").Contains(term, StringComparison.OrdinalIgnoreCase));

        return ServiceResult<PagedResult<AuditRow>>.Ok(Paging.Page(rows.ToList(), q.Page, q.PageSize));
    }
}
