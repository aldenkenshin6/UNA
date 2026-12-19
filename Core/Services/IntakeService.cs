using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using UNAFinal.Core.Common;
using UNAFinal.Core.Data;
using UNAFinal.Core.Domain;

namespace UNAFinal.Core.Services;

public sealed record ReturningClientMatch(
    string ClientId,
    string DisplayId,
    string DisplayName,
    string Pcn,
    DateTime? DateOfBirth,
    int Age,
    string Sex,
    string Sector,
    CaseStatus Status,
    int DocumentsComplete,
    int DocumentsTotal,
    int VisitCount,
    DateTime? LastVisitDate,
    bool HasCompletedIntake = false)
{
    public CaseStatus EffectiveStatus => DocumentVerification.DisplayedReadinessStatus(
        Status, DocumentsComplete, DocumentsTotal, HasCompletedIntake);
}

public sealed record IntakeVisitSummary(
    string Id,
    string ClientId,
    string ClientDisplayName,
    string IntakeCode,
    IntakeWorkflowStatus Status,
    DateTime? VisitDate,
    string Program,
    string ClientType,
    string QueueNumber,
    string EncodedByName,
    DateTime UpdatedAt,
    DateTime? SubmittedAt,
    DateTime? ReviewedAt,
    string? ReviewedByName);

public sealed class IntakeReviewQuery
{
    public string? Search { get; set; }
    public IntakeWorkflowStatus? Status { get; set; }
    public string? Sector { get; set; }
    public string? FocalPersonId { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = Paging.DefaultPageSize;
}

public sealed record AdminIntakeReviewSummary(int Total, int PendingReview, int Reviewed);

public sealed record AdminIntakeReviewRow(
    string IntakeId,
    string ClientId,
    string ClientDisplayId,
    string IntakeCode,
    string MaskedClientName,
    string ClientSector,
    string TargetSectors,
    string Program,
    string AssignedFocalPersonId,
    string AssignedFocalPersonName,
    DateTime? VisitDate,
    DateTime? SubmittedAt,
    DateTime? ReviewedAt,
    string? ReviewedByName,
    IntakeWorkflowStatus Status);

public sealed record AdminIntakeReviewResult(AdminIntakeReviewSummary Summary, PagedResult<AdminIntakeReviewRow> Rows);

public sealed class StartNewClientIntakeRequest
{
    public string Pcn { get; set; } = "";
    public string FirstName { get; set; } = "";
    public string MiddleName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string Extension { get; set; } = "";
    public DateTime? DateOfBirth { get; set; }
    public int? Age { get; set; }
    public bool BirthdateUnknown { get; set; }
    public string Sex { get; set; } = "";
    public string CivilStatus { get; set; } = "";
    public string Address { get; set; } = "";
    public string ContactNumber { get; set; } = "";
    public string Sector { get; set; } = "";
    public string Concern { get; set; } = "";
    public DateTime? VisitDate { get; set; }
    public RepresentativeInfo? Representative { get; set; }
    public bool ConfirmPotentialDuplicate { get; set; }
}

public sealed class IntakeService
{
    private readonly IDbContextFactory<UnaDbContext> _factory;
    private readonly AccessService _access;
    private readonly IClock _clock;
    private readonly IntakeOfficeConfig _config;

    public IntakeService(IDbContextFactory<UnaDbContext> factory, AccessService access, IClock clock, IntakeOfficeConfig? config = null)
    {
        _factory = factory;
        _access = access;
        _clock = clock;
        _config = config ?? new IntakeOfficeConfig();
    }

    public IntakeOfficeConfig Config => _config;
    private static readonly ConcurrentDictionary<(string DbKey, string ClientId), SemaphoreSlim> ClientWriteGates = new();

    private static string ResolveClientPcn(Client client) =>
        !string.IsNullOrWhiteSpace(client.Pcn)
            ? client.Pcn
            : PcnRules.Generate(client.RegisteredDate, client.Id);

    private static void ValidateLockedIdentifiers(
        List<string> errors,
        Client client,
        IntakeForm? existingIntake,
        IntakeForm candidate)
    {
        var expectedPcn = ResolveClientPcn(client);
        var visitPcn = PcnRules.Clean(candidate.Visit.Pcn);
        var infoPcn = PcnRules.Clean(candidate.Information.Pcn);

        if ((!string.IsNullOrWhiteSpace(visitPcn) && !PcnRules.Matches(visitPcn, expectedPcn))
            || (!string.IsNullOrWhiteSpace(infoPcn) && !PcnRules.Matches(infoPcn, expectedPcn)))
        {
            errors.Add("Program Client Number (PCN) is system-generated and cannot be altered.");
        }
    }

    // ---------- Legacy single-client helpers (preserved for existing workflow compatibility) ----------

    public async Task<ServiceResult<IntakeForm>> GetAsync(string clientId)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var (actor, client, error) = await ClientService.LoadForFocalAsync(db, _access, clientId, includeChildren: true);
        if (error is not null) return ServiceResult<IntakeForm>.From(error);

        var referrals = await db.Referrals.AsNoTracking()
            .Where(r => r.ClientId == clientId)
            .OrderBy(r => r.ReferralDate)
            .ThenBy(r => r.Id)
            .ToListAsync();
        var intake = client!.Intakes
            .OrderByDescending(i => i.Status == IntakeWorkflowStatus.Draft)
            .ThenByDescending(i => i.Id)
            .FirstOrDefault() ?? NewShellForClient(client, actor, referrals);

        NormalizeLoaded(intake, client, actor, referrals);
        ApplyCalculatedFields(intake, _clock.Today);
        return ServiceResult<IntakeForm>.Ok(intake);
    }

    public async Task<ServiceResult> SaveAsync(string clientId, IntakeForm data, bool complete)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var (actor, client, error) = await ClientService.LoadForFocalAsync(db, _access, clientId, includeChildren: true);
        if (error is not null) return error;

        if (_config.RequireDocumentVerification && (client!.Status == CaseStatus.PendingDocuments || !DocumentVerification.AreAllRequiredComplete(client, _config)))
            return ServiceResult.Fail(ErrorCode.InvalidState,
                "Complete and verify all required documents in the Document Checklist before completing the intake interview.");
        if (client!.Status == CaseStatus.Closed)
            return ServiceResult.Fail(ErrorCode.InvalidState, "The intake of a closed case cannot be changed.");

        if (data.Visit.VisitDate is null) data.Visit.VisitDate = _clock.Today;
        ApplyCalculatedFields(data, _clock.Today);

        var intake = !string.IsNullOrWhiteSpace(data.Id)
            ? client.Intakes.FirstOrDefault(i => i.Id == data.Id)
            : client.Intakes.OrderByDescending(i => i.Status == IntakeWorkflowStatus.Draft).ThenByDescending(i => i.Id).FirstOrDefault();

        var errors = ValidateCommon(data, data.Visit.VisitDate.Value, _clock.Today);
        ValidateLockedIdentifiers(errors, client, intake, data);
        if (complete) errors.AddRange(ValidateForCompletion(data, client));
        if (errors.Count > 0) return ServiceResult.Fail(ErrorCode.Validation, errors);

        var lockedPcn = ResolveClientPcn(client);
        client.Pcn = lockedPcn;
        data.Visit.Pcn = lockedPcn;
        data.Information.Pcn = lockedPcn;

        if (intake is null)
        {
            intake = new IntakeForm { ClientId = client.Id, EncodedByUserId = actor!.Id, EncodedByName = actor.Name };
            db.IntakeForms.Add(intake);
            client.Intakes.Add(intake);
        }

        // Preserve existing historical queue value in DB JSON without generating new queue numbers.
        var historicalQueue = (intake.Visit.QueueNumber ?? "").Trim();
        CopyAndSanitize(db, intake, data, actor!, submitForReview: complete, isLegacyComplete: complete);
        if (!string.IsNullOrWhiteSpace(historicalQueue))
            intake.Visit.QueueNumber = historicalQueue;

        SyncVerifiedClientFromIntake(client, intake, complete, _clock.Today);
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.SaveChangesAsync();
        await EnsureIntakeCodeAsync(db, intake, _clock.Today);

        var wasCompleted = intake.IsCompleted;
        AuditLog.Add(db, _clock, actor, complete ? AuditActions.IntakeCompleted : AuditActions.IntakeSaved,
            "Intake", intake.Id,
            complete ? $"Completed intake {intake.IntakeCode} for {{client}}." : $"Saved intake draft {intake.IntakeCode} for {{client}}.",
            client.Id, wasCompleted.ToString(), intake.IsCompleted.ToString());
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return ServiceResult.Ok();
    }

    // ---------- 6-Step Multi-Visit Operations ----------

    public async Task<ServiceResult<List<ReturningClientMatch>>> SearchReturningClientsAsync(string? query, DateTime? birthdate = null)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var actor = await _access.ActorAsync(db);
        if (actor is null) return ServiceResult<List<ReturningClientMatch>>.From(_access.MissingActorError());

        var clients = await AccessService.Scope(db.Clients.AsNoTracking(), actor)
            .OrderBy(c => c.FullName)
            .Select(c => new
            {
                c.Id,
                c.FullName,
                c.Pcn,
                c.DateOfBirth,
                c.Age,
                c.Sex,
                c.Sector,
                c.Status,
                c.RepresentativeName,
                DocsDone = c.Documents.Count(d => d.IsComplete),
                DocsTotal = c.Documents.Count(),
                VisitCount = c.Intakes.Count(),
                HasCompletedIntake = c.Intakes.Any(i => i.IsCompleted),
                Latest = c.Intakes
                    .OrderByDescending(i => i.Id)
                    .Select(i => new { i.Visit, i.Information, i.Beneficiary, i.UpdatedAt })
                    .FirstOrDefault()
            })
            .ToListAsync();

        var term = (query ?? "").Trim();
        var isAdmin = actor.Role == UserRole.Administrator;
        var termPcnKey = PcnRules.NormalizeKey(term);
        var matches = new List<ReturningClientMatch>();

        foreach (var c in clients)
        {
            var rawPcn = !string.IsNullOrWhiteSpace(c.Pcn) ? c.Pcn : (c.Latest?.Visit.Pcn ?? c.Latest?.Information.Pcn ?? "");
            var rawDob = c.DateOfBirth ?? (c.Latest is null ? null
                : (c.Latest.Beneficiary.SameAsClient || string.IsNullOrWhiteSpace(c.RepresentativeName)
                    ? c.Latest.Information.DateOfBirth ?? c.Latest.Beneficiary.DateOfBirth
                    : c.Latest.Beneficiary.DateOfBirth));

            var displayName = AccessService.DisplayName(actor, c.FullName);

            bool termMatch = term.Length == 0 ||
                             (!isAdmin && (rawPcn.Contains(term, StringComparison.OrdinalIgnoreCase)
                                           || (termPcnKey.Length > 0 && PcnRules.NormalizeKey(rawPcn).Contains(termPcnKey, StringComparison.Ordinal)))) ||
                             Client.DisplayId(c.Id).Contains(term, StringComparison.OrdinalIgnoreCase) ||
                             (!isAdmin && c.FullName.Contains(term, StringComparison.OrdinalIgnoreCase));

            bool dobMatch = isAdmin
                ? birthdate is null
                : (birthdate is null || (rawDob is { } d && d.Date == birthdate.Value.Date));

            if (termMatch && dobMatch)
            {
                var lastVisit = c.Latest?.Visit.VisitDate ?? c.Latest?.UpdatedAt;

                matches.Add(new ReturningClientMatch(
                    c.Id,
                    Client.DisplayId(c.Id),
                    displayName,
                    isAdmin ? "" : rawPcn,
                    isAdmin ? null : rawDob,
                    c.Age,
                    c.Sex,
                    c.Sector,
                    c.Status,
                    c.DocsDone,
                    c.DocsTotal,
                    c.VisitCount,
                    lastVisit,
                    c.HasCompletedIntake));
            }
        }

        return ServiceResult<List<ReturningClientMatch>>.Ok(matches);
    }

    public async Task<ServiceResult<List<IntakeVisitSummary>>> ListVisitsAsync(string clientId)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var actor = await _access.ActorAsync(db);
        if (actor is null) return ServiceResult<List<IntakeVisitSummary>>.From(_access.MissingActorError());

        var client = await AccessService.Scope(db.Clients.AsNoTracking(), actor)
            .Include(c => c.Intakes)
            .FirstOrDefaultAsync(c => c.Id == clientId);

        if (client is null)
        {
            var exists = await db.Clients.AnyAsync(c => c.Id == clientId);
            return exists
                ? ServiceResult<List<IntakeVisitSummary>>.From(AccessService.ClientForbidden())
                : ServiceResult<List<IntakeVisitSummary>>.Fail(ErrorCode.NotFound, "Client not found.");
        }

        var name = AccessService.DisplayName(actor, client.FullName);
        var list = client.Intakes
            .OrderByDescending(i => i.Id)
            .Select(i => ToSummary(i, name))
            .ToList();
        return ServiceResult<List<IntakeVisitSummary>>.Ok(list);
    }

    public async Task<ServiceResult<List<IntakeVisitSummary>>> ListDraftsAsync()
    {
        await using var db = await _factory.CreateDbContextAsync();
        var actor = await _access.ActorAsync(db);
        if (actor is null) return ServiceResult<List<IntakeVisitSummary>>.From(_access.MissingActorError());

        var scopedClients = AccessService.Scope(db.Clients.AsNoTracking(), actor);
        var rows = await (from i in db.IntakeForms.AsNoTracking()
                          join c in scopedClients on i.ClientId equals c.Id
                          where i.Status == IntakeWorkflowStatus.Draft
                          orderby i.UpdatedAt descending
                          select new { Intake = i, c.FullName }).ToListAsync();

        var summaries = rows.Select(r => ToSummary(r.Intake, AccessService.DisplayName(actor, r.FullName))).ToList();
        return ServiceResult<List<IntakeVisitSummary>>.Ok(summaries);
    }

    public async Task<ServiceResult<IntakeForm>> GetVisitAsync(string intakeId)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var actor = await _access.ActorAsync(db);
        if (actor is null) return ServiceResult<IntakeForm>.From(_access.MissingActorError());

        var intake = await db.IntakeForms.AsNoTracking()
            .Include(i => i.FamilyMembers)
            .Include(i => i.IncomeSources)
            .FirstOrDefaultAsync(i => i.Id == intakeId);

        if (intake is null)
            return ServiceResult<IntakeForm>.Fail(ErrorCode.NotFound, "Intake visit record not found.");

        var client = await AccessService.Scope(db.Clients.AsNoTracking(), actor)
            .Include(c => c.Intakes)
            .FirstOrDefaultAsync(c => c.Id == intake.ClientId);

        if (client is null)
            return ServiceResult<IntakeForm>.From(AccessService.ClientForbidden());

        var referrals = await db.Referrals.AsNoTracking()
            .Where(r => r.ClientId == client.Id)
            .OrderBy(r => r.ReferralDate)
            .ThenBy(r => r.Id)
            .ToListAsync();
        NormalizeLoaded(intake, client, actor, referrals);
        ApplyCalculatedFields(intake, _clock.Today);
        if (actor.Role == UserRole.Administrator)
            ApplyAdminPrivacy(intake);

        return ServiceResult<IntakeForm>.Ok(intake);
    }

    public async Task<ServiceResult<AdminIntakeReviewResult>> ListForAdminReviewAsync(IntakeReviewQuery q)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var actor = await _access.ActorAsync(db);
        if (actor is null) return ServiceResult<AdminIntakeReviewResult>.From(AccessService.NotSignedIn());
        if (actor.Role != UserRole.Administrator)
            return ServiceResult<AdminIntakeReviewResult>.From(AccessService.AdminOnly());

        var rows = await (from i in db.IntakeForms.AsNoTracking()
                          join c in db.Clients.AsNoTracking() on i.ClientId equals c.Id
                          where i.Status == IntakeWorkflowStatus.SubmittedForReview || i.Status == IntakeWorkflowStatus.Reviewed
                          select new
                          {
                              i.Id,
                              i.ClientId,
                              i.IntakeCode,
                              i.Status,
                              i.EncodedByName,
                              i.Visit,
                              i.SectorClass,
                              i.CompletedAt,
                              i.SubmittedAt,
                              i.ReviewedAt,
                              i.ReviewedByName,
                              i.UpdatedAt,
                              ClientFullName = c.FullName,
                              ClientSector = c.Sector,
                              c.AssignedFocalPersonId
                          }).ToListAsync();

        var focalNames = await db.Users.AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.Name);
        var mapped = rows
            .OrderBy(x => x.Status == IntakeWorkflowStatus.SubmittedForReview ? 0 : 1)
            .ThenByDescending(x => x.SubmittedAt ?? x.UpdatedAt)
            .ThenByDescending(x => x.Id)
            .Select(x =>
            {
                var targetStr = x.SectorClass.TargetSectors.Count > 0
                    ? string.Join(", ", x.SectorClass.TargetSectors)
                    : x.ClientSector;
                var prog = x.Visit.Program == "Others" && !string.IsNullOrWhiteSpace(x.Visit.ProgramOtherName)
                    ? $"Others ({x.Visit.ProgramOtherName})"
                    : (string.IsNullOrWhiteSpace(x.Visit.Program) ? "AICS" : x.Visit.Program);
                var focalName = !string.IsNullOrWhiteSpace(x.EncodedByName)
                    ? x.EncodedByName
                    : focalNames.GetValueOrDefault(x.AssignedFocalPersonId, "");

                return new AdminIntakeReviewRow(
                    x.Id,
                    x.ClientId,
                    Client.DisplayId(x.ClientId),
                    string.IsNullOrWhiteSpace(x.IntakeCode) ? $"INT-{PrefixedIdRules.ExtractTrailingDigitsOrDefault(x.Id):0000}" : x.IntakeCode,
                    AccessService.DisplayName(actor, x.ClientFullName),
                    x.ClientSector,
                    targetStr,
                    prog,
                    x.AssignedFocalPersonId,
                    focalName,
                    x.Visit.VisitDate,
                    x.SubmittedAt ?? x.CompletedAt ?? x.UpdatedAt,
                    x.ReviewedAt,
                    x.ReviewedByName,
                    x.Status);
            })
            .ToList();

        var summary = new AdminIntakeReviewSummary(
            Total: mapped.Count,
            PendingReview: mapped.Count(r => r.Status == IntakeWorkflowStatus.SubmittedForReview),
            Reviewed: mapped.Count(r => r.Status == IntakeWorkflowStatus.Reviewed));

        IEnumerable<AdminIntakeReviewRow> filtered = mapped;
        if (q.Status is { } st) filtered = filtered.Where(r => r.Status == st);
        if (!string.IsNullOrWhiteSpace(q.Sector)) filtered = filtered.Where(r => r.ClientSector == q.Sector);
        if (!string.IsNullOrWhiteSpace(q.FocalPersonId)) filtered = filtered.Where(r => r.AssignedFocalPersonId == q.FocalPersonId);
        var term = (q.Search ?? "").Trim();
        if (term.Length > 0)
        {
            filtered = filtered.Where(r =>
                r.IntakeCode.Contains(term, StringComparison.OrdinalIgnoreCase)
                || r.ClientDisplayId.Contains(term, StringComparison.OrdinalIgnoreCase)
                || r.MaskedClientName.Contains(term, StringComparison.OrdinalIgnoreCase)
                || r.TargetSectors.Contains(term, StringComparison.OrdinalIgnoreCase)
                || r.Program.Contains(term, StringComparison.OrdinalIgnoreCase)
                || r.AssignedFocalPersonName.Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        return ServiceResult<AdminIntakeReviewResult>.Ok(
            new AdminIntakeReviewResult(summary, Paging.Page(filtered.ToList(), q.Page, q.PageSize)));
    }

    /// <summary>
    /// Creates a separate new IntakeForm visit linked to an existing verified client,
    /// preserving every earlier visit record unchanged.
    /// </summary>
    public async Task<ServiceResult<IntakeForm>> StartNewVisitForReturningClientAsync(string clientId)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var (actor, client, error) = await ClientService.LoadForFocalAsync(db, _access, clientId, includeChildren: true);
        if (error is not null) return ServiceResult<IntakeForm>.From(error);

        if (client!.Status == CaseStatus.Closed)
            return ServiceResult<IntakeForm>.Fail(ErrorCode.InvalidState,
                "This case is closed. Reopening a closed case or starting a new visit requires an authorized CBSS reopening workflow.");

        if (_config.RequireDocumentVerification && (client.Status == CaseStatus.PendingDocuments || !DocumentVerification.AreAllRequiredComplete(client, _config)))
            return ServiceResult<IntakeForm>.Fail(ErrorCode.InvalidState,
                "Verify all required documents in the Document Checklist before starting a new intake visit.");

        var referrals = await db.Referrals.AsNoTracking()
            .Where(r => r.ClientId == clientId)
            .OrderBy(r => r.ReferralDate)
            .ThenBy(r => r.Id)
            .ToListAsync();
        var latest = client!.Intakes.OrderByDescending(i => i.Id).FirstOrDefault();
        var visit = NewShellForClient(client, actor, referrals);
        visit.Visit.ClientType = "Returning";
        visit.Purpose.ClientType = "Returning";

        if (latest is not null)
        {
            var pcn = !string.IsNullOrWhiteSpace(client.Pcn) ? client.Pcn
                : (!string.IsNullOrWhiteSpace(latest.Visit.Pcn) ? latest.Visit.Pcn : latest.Information.Pcn);
            visit.Visit.Pcn = pcn;
            visit.Visit.LinkedFromVisitId = latest.Id;
            visit.Information.Pcn = pcn;

            if (!latest.Beneficiary.SameAsClient)
            {
                // Keep latest visit representative separate and carry over only representative/occupation context,
                // while refreshing beneficiary identity from the verified Client registration profile.
                visit.Information.LastName = latest.Information.LastName;
                visit.Information.FirstName = latest.Information.FirstName;
                visit.Information.MiddleName = latest.Information.MiddleName;
                visit.Information.Extension = latest.Information.Extension;
                visit.Information.DateOfBirth = latest.Information.DateOfBirth;
                visit.Information.BirthdateUnknown = latest.Information.BirthdateUnknown;
                visit.Information.ReportedAge = latest.Information.ReportedAge;
                visit.Information.Sex = latest.Information.Sex;
                visit.Information.CivilStatus = latest.Information.CivilStatus;
                visit.Information.HouseNumberStreet = latest.Information.HouseNumberStreet;
                visit.Information.Barangay = latest.Information.Barangay;
                visit.Information.CityMunicipality = latest.Information.CityMunicipality;
                visit.Information.ProvinceDistrict = latest.Information.ProvinceDistrict;
                visit.Information.Region = latest.Information.Region;
                visit.Information.MobileNumber = latest.Information.MobileNumber;
                visit.Information.Occupation = latest.Information.Occupation;
                visit.Information.MonthlyIncome = latest.Information.MonthlyIncome;
                visit.Information.CompleteAddress = latest.Information.CompleteAddress;

                var regAddr = AddressHelper.NormalizeAndSync(
                    client.Address, client.HouseNumberStreet, client.Barangay,
                    client.CityMunicipality, client.ProvinceDistrict, client.Region);
                visit.Beneficiary = new BeneficiaryInfo
                {
                    SameAsClient = false,
                    LastName = client.LastName,
                    FirstName = client.FirstName,
                    MiddleName = client.MiddleName,
                    Extension = client.Extension,
                    DateOfBirth = client.DateOfBirth,
                    BirthdateUnknown = client.BirthdateUnknown,
                    ReportedAge = client.BirthdateUnknown ? client.Age : null,
                    Age = client.Age,
                    Sex = client.Sex,
                    CivilStatus = client.CivilStatus,
                    CompleteAddress = regAddr.CompleteAddress,
                    HouseNumberStreet = regAddr.Street,
                    Barangay = regAddr.Barangay,
                    CityMunicipality = regAddr.City,
                    ProvinceDistrict = regAddr.Province,
                    Region = regAddr.Region,
                    MobileNumber = client.ContactNumber,
                    Occupation = latest.Beneficiary.Occupation,
                    MonthlyIncome = latest.Beneficiary.MonthlyIncome,
                    RelationshipToRepresentative = latest.Beneficiary.RelationshipToRepresentative
                };
            }
            else
            {
                // Self-applying returning client: leave "Has a separate beneficiary" unchecked and load
                // verified registration identity directly, carrying over occupation/income context.
                visit.Information.Occupation = latest.Information.Occupation;
                visit.Information.MonthlyIncome = latest.Information.MonthlyIncome;
            }
        }

        HydrateFromRegistration(visit, client);
        NormalizeLoaded(visit, client, actor, referrals);
        PopulateHistoricalAssistance(visit, client);
        PopulateHistoricalReferrals(visit, client, actor, referrals);

        ApplyCalculatedFields(visit, _clock.Today);
        visit.Consent.PrintedName = ConfirmedSignerPrintedName(visit.Information);
        if (string.IsNullOrWhiteSpace(client.Pcn))
        {
            client.Pcn = ResolveClientPcn(client);
            visit.Visit.Pcn = client.Pcn;
            visit.Information.Pcn = client.Pcn;
        }
        await using var tx = await db.Database.BeginTransactionAsync();
        db.IntakeForms.Add(visit);
        await db.SaveChangesAsync();
        await EnsureIntakeCodeAsync(db, visit, _clock.Today);

        AuditLog.Add(db, _clock, actor, AuditActions.IntakeSaved, "Intake", visit.Id,
            $"Started returning-client intake visit {visit.IntakeCode} for {{client}}.", client.Id);
        await db.SaveChangesAsync();
        await tx.CommitAsync();

        return ServiceResult<IntakeForm>.Ok(visit);
    }

    /// <summary>
    /// Registers a brand-new client via the centralized registration validator and duplicate-check pipeline,
    /// initializing the existing sector-specific document verification checklist and initial intake draft.
    /// </summary>
    public async Task<ServiceResult<(string ClientId, string IntakeId)>> RegisterAndStartVisitAsync(StartNewClientIntakeRequest r)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var req = new RegisterClientRequest
        {
            Pcn = r.Pcn,
            FirstName = r.FirstName,
            MiddleName = r.MiddleName,
            LastName = r.LastName,
            Extension = r.Extension,
            DateOfBirth = r.DateOfBirth,
            BirthdateUnknown = r.BirthdateUnknown,
            Age = r.Age,
            Sex = r.Sex,
            CivilStatus = r.CivilStatus,
            Address = r.Address,
            ContactNumber = r.ContactNumber,
            Sector = r.Sector,
            Concern = r.Concern,
            RegisteredDate = r.VisitDate ?? _clock.Today,
            Representative = r.Representative,
            ConfirmPotentialDuplicate = r.ConfirmPotentialDuplicate
        };
        return await ClientService.RegisterCoreAsync(db, _access, _clock, _config, req, fromIntakeFlow: true);
    }

    public async Task<ServiceResult<IntakeForm>> SaveVisitAsync(IntakeForm data, bool submitForReview)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var gateKey = (db.Database.GetConnectionString() ?? "", data.ClientId);
        var gate = ClientWriteGates.GetOrAdd(gateKey, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            var (actor, client, error) = await ClientService.LoadForFocalAsync(db, _access, data.ClientId, includeChildren: true);
            if (error is not null) return ServiceResult<IntakeForm>.From(error);

            if (client!.Status == CaseStatus.Closed)
                return ServiceResult<IntakeForm>.Fail(ErrorCode.InvalidState,
                    "This case is closed. Closed client and intake records cannot be modified without an authorized case-reopening workflow.");

            if (_config.RequireDocumentVerification && submitForReview
                && (client.Status == CaseStatus.PendingDocuments || !DocumentVerification.AreAllRequiredComplete(client, _config)))
                return ServiceResult<IntakeForm>.Fail(ErrorCode.InvalidState,
                    "Complete and verify all required documents in the Document Checklist before submitting this intake for review.");

            IntakeForm? intake = null;
            if (!string.IsNullOrWhiteSpace(data.Id))
            {
                intake = client!.Intakes.FirstOrDefault(i => i.Id == data.Id);
                if (intake is null)
                    return ServiceResult<IntakeForm>.Fail(ErrorCode.NotFound, "Intake visit record not found for this client.");
                if (intake.Status != IntakeWorkflowStatus.Draft)
                    return ServiceResult<IntakeForm>.Fail(ErrorCode.InvalidState,
                        $"Intake {intake.IntakeCode} has status '{intake.Status.Label()}' and can no longer be edited.");
            }
            else if (submitForReview)
            {
                var recentDuplicate = client.Intakes.Any(i =>
                    i.Status != IntakeWorkflowStatus.Draft
                    && i.SubmittedAt is { } subAt
                    && subAt >= _clock.UtcNow.AddSeconds(-5)
                    && string.Equals(i.Visit.Program, data.Visit.Program, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(i.Purpose.PurposeOfAssistance, data.Purpose.PurposeOfAssistance, StringComparison.OrdinalIgnoreCase));
                if (recentDuplicate)
                    return ServiceResult<IntakeForm>.Fail(ErrorCode.Conflict,
                        "This intake visit was just submitted. Duplicate submission ignored.");
            }

            if (data.Visit.VisitDate is null) data.Visit.VisitDate = _clock.Today;
            ApplyCalculatedFields(data, _clock.Today);

            var errors = ValidateCommon(data, data.Visit.VisitDate.Value, _clock.Today);
            ValidateLockedIdentifiers(errors, client, intake, data);
            if (submitForReview) errors.AddRange(ValidateSixStepSubmission(data, client!));
            if (errors.Count > 0) return ServiceResult<IntakeForm>.Fail(ErrorCode.Validation, errors);

            var lockedPcn = ResolveClientPcn(client);
            client.Pcn = lockedPcn;
            data.Visit.Pcn = lockedPcn;
            data.Information.Pcn = lockedPcn;

            if (intake is null)
            {
                intake = new IntakeForm
                {
                    ClientId = client!.Id,
                    EncodedByUserId = actor!.Id,
                    EncodedByName = actor.Name
                };
                db.IntakeForms.Add(intake);
                client.Intakes.Add(intake);
            }

            // Preserve any historical queue value and original EncodedByUserId/EncodedByName attribution on already-persisted records.
            var historicalQueue = (intake.Visit.QueueNumber ?? "").Trim();
            CopyAndSanitize(db, intake, data, actor!, submitForReview, isLegacyComplete: submitForReview);
            if (!string.IsNullOrWhiteSpace(historicalQueue))
                intake.Visit.QueueNumber = historicalQueue;

            // Synchronize verified recipient corrections without letting an incomplete draft or representative overwrite verified client identity
            SyncVerifiedClientFromIntake(client!, intake, submitForReview, _clock.Today);

            await using var tx = await db.Database.BeginTransactionAsync();
            await db.SaveChangesAsync();
            await EnsureIntakeCodeAsync(db, intake, _clock.Today);
            data.Id = intake.Id;

            var action = submitForReview ? AuditActions.IntakeCompleted : AuditActions.IntakeSaved;
            var prev = IntakeWorkflowStatus.Draft.Label();
            var next = intake.Status.Label();
            // Keep sensitive intake answers out of routine activity logs.
            AuditLog.Add(db, _clock, actor, action, "Intake", intake.Id,
                submitForReview
                    ? $"Submitted intake {intake.IntakeCode} for review for {{client}}."
                    : $"Saved intake draft {intake.IntakeCode} for {{client}}.",
                client!.Id, prev, next);
            await db.SaveChangesAsync();
            await tx.CommitAsync();

            var allRefs = await db.Referrals.AsNoTracking()
                .Where(r => r.ClientId == client.Id)
                .OrderBy(r => r.ReferralDate)
                .ThenBy(r => r.Id)
                .ToListAsync();
            NormalizeLoaded(intake, client, actor, allRefs);
            return ServiceResult<IntakeForm>.Ok(intake);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Records authorized reviewer sign-off when review actually occurs.
    /// Restricted to Administrators; Focal Persons cannot self-approve or disburse.
    /// </summary>
    public async Task<ServiceResult<IntakeForm>> SignOffReviewAsync(string intakeId, string? signedFormReference)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var actor = await _access.ActorAsync(db);
        if (actor is null) return ServiceResult<IntakeForm>.From(_access.MissingActorError());
        if (actor.Role != UserRole.Administrator)
            return ServiceResult<IntakeForm>.Fail(ErrorCode.Forbidden,
                "Only an authorized reviewing official (Administrator) can sign off on an intake review.");

        var intake = await db.IntakeForms
            .Include(i => i.FamilyMembers)
            .Include(i => i.IncomeSources)
            .FirstOrDefaultAsync(i => i.Id == intakeId);

        if (intake is null)
            return ServiceResult<IntakeForm>.Fail(ErrorCode.NotFound, "Intake visit record not found.");
        if (intake.Status == IntakeWorkflowStatus.Draft)
            return ServiceResult<IntakeForm>.Fail(ErrorCode.InvalidState, "A draft intake must be submitted for review before sign-off.");
        if (intake.Status == IntakeWorkflowStatus.Reviewed)
            return ServiceResult<IntakeForm>.Fail(ErrorCode.InvalidState, "This intake has already been reviewed.");
        if (intake.EncodedByUserId == actor.Id)
            return ServiceResult<IntakeForm>.Fail(ErrorCode.Forbidden, "The encoding staff member cannot review their own intake.");

        await using var tx = await db.Database.BeginTransactionAsync();
        var now = _clock.UtcNow;
        intake.Status = IntakeWorkflowStatus.Reviewed;
        intake.ReviewedAt = now;
        intake.ReviewedById = actor.Id;
        intake.ReviewedByName = actor.Name;
        intake.Consent.ReviewerName = actor.Name;
        intake.Consent.ReviewerSignatureConfirmed = true;
        intake.Consent.ReviewerSignedFormReference = (signedFormReference ?? "").Trim();
        intake.UpdatedAt = now;

        AuditLog.Add(db, _clock, actor, AuditActions.IntakeReviewed, "Intake", intake.Id,
            $"Reviewed intake {intake.IntakeCode} for {{client}}.",
            intake.ClientId, IntakeWorkflowStatus.SubmittedForReview.Label(), IntakeWorkflowStatus.Reviewed.Label());
        await db.SaveChangesAsync();
        await tx.CommitAsync();

        // Detach before redacting so stored entity data is never overwritten in the database.
        db.ChangeTracker.Clear();
        ApplyAdminPrivacy(intake);
        return ServiceResult<IntakeForm>.Ok(intake);
    }

    /// <summary>
    /// Masks restricted personal names and strips addresses, mobile numbers, birthdates,
    /// PCNs, and document references before returning an intake view to an Administrator.
    /// Never modifies stored database records.
    /// </summary>
    internal static void ApplyAdminPrivacy(IntakeForm intake)
    {
        intake.Visit.Pcn = "";
        intake.Information.Pcn = "";
        intake.Information.FirstName = NameMasker.Mask(intake.Information.FirstName);
        intake.Information.MiddleName = "";
        intake.Information.LastName = NameMasker.Mask(intake.Information.LastName);
        intake.Information.Extension = "";
        intake.Information.DateOfBirth = null;
        intake.Information.BirthdateUnknown = false;
        intake.Information.MobileNumber = "";
        intake.Information.CompleteAddress = "";
        intake.Information.HouseNumberStreet = "";
        intake.Information.Barangay = "";
        intake.Information.CityMunicipality = "";
        intake.Information.ProvinceDistrict = "";
        intake.Information.Region = "";

        intake.Beneficiary.FirstName = NameMasker.Mask(intake.Beneficiary.FirstName);
        intake.Beneficiary.MiddleName = "";
        intake.Beneficiary.LastName = NameMasker.Mask(intake.Beneficiary.LastName);
        intake.Beneficiary.Extension = "";
        intake.Beneficiary.DateOfBirth = null;
        intake.Beneficiary.BirthdateUnknown = false;
        intake.Beneficiary.MobileNumber = "";
        intake.Beneficiary.CompleteAddress = "";
        intake.Beneficiary.HouseNumberStreet = "";
        intake.Beneficiary.Barangay = "";
        intake.Beneficiary.CityMunicipality = "";
        intake.Beneficiary.ProvinceDistrict = "";
        intake.Beneficiary.Region = "";

        foreach (var fm in intake.FamilyMembers)
            fm.Name = NameMasker.Mask(fm.Name);

        intake.Consent.PrintedName = NameMasker.Mask(intake.Consent.PrintedName);
        intake.Consent.SignedFormReference = "";
        intake.HistoricalReferrals = intake.HistoricalReferrals
            .Select(hr => hr with { Notes = "" })
            .ToList();
    }

    // ---------- Helpers, Calculations & Sanitization ----------

    private static void SyncVerifiedClientFromIntake(Client client, IntakeForm intake, bool isConfirmedSubmission, DateTime today)
    {
        var visitDate = intake.Visit.VisitDate?.Date ?? today.Date;
        var pcn = PcnRules.Clean(!string.IsNullOrWhiteSpace(intake.Visit.Pcn) ? intake.Visit.Pcn : intake.Information.Pcn);

        var sameAsClient = intake.Beneficiary.SameAsClient;
        var first = Text.NormalizeSpaces(sameAsClient ? intake.Information.FirstName : intake.Beneficiary.FirstName);
        var middle = Text.NormalizeSpaces(sameAsClient ? intake.Information.MiddleName : intake.Beneficiary.MiddleName);
        var last = Text.NormalizeSpaces(sameAsClient ? intake.Information.LastName : intake.Beneficiary.LastName);
        var ext = Text.NormalizeSpaces(sameAsClient ? intake.Information.Extension : intake.Beneficiary.Extension);
        var sex = sameAsClient ? intake.Information.Sex : intake.Beneficiary.Sex;
        var civil = sameAsClient ? intake.Information.CivilStatus : intake.Beneficiary.CivilStatus;
        var dobUnknown = sameAsClient ? intake.Information.BirthdateUnknown : intake.Beneficiary.BirthdateUnknown;
        var dob = dobUnknown ? null : (sameAsClient ? intake.Information.DateOfBirth : intake.Beneficiary.DateOfBirth)?.Date;
        var age = dob is not null
            ? IntakeCalculations.CompletedYears(dob, visitDate)
            : (sameAsClient ? (intake.Information.ReportedAge ?? intake.Information.Age) : (intake.Beneficiary.ReportedAge ?? intake.Beneficiary.Age));
        var phone = PhoneRules.Normalize(sameAsClient ? intake.Information.MobileNumber : intake.Beneficiary.MobileNumber);
        var addrSync = sameAsClient
            ? AddressHelper.NormalizeAndSync(
                intake.Information.CompleteAddress, intake.Information.HouseNumberStreet, intake.Information.Barangay,
                intake.Information.CityMunicipality, intake.Information.ProvinceDistrict, intake.Information.Region)
            : AddressHelper.NormalizeAndSync(
                intake.Beneficiary.CompleteAddress, intake.Beneficiary.HouseNumberStreet, intake.Beneficiary.Barangay,
                intake.Beneficiary.CityMunicipality, intake.Beneficiary.ProvinceDistrict, intake.Beneficiary.Region);

        var step2Complete = !string.IsNullOrWhiteSpace(first)
            && !string.IsNullOrWhiteSpace(last)
            && Lists.SexOptions.Contains(sex)
            && Lists.CivilStatuses.Contains(civil)
            && !string.IsNullOrWhiteSpace(addrSync.CompleteAddress)
            && PhoneRules.IsValid(phone)
            && age is >= 0 and <= 120;

        if (!isConfirmedSubmission)
        {
            // Incomplete drafts must never overwrite verified client identity or blank out existing client details.
            if (!step2Complete) return;

            if (string.IsNullOrWhiteSpace(client.Pcn) && !string.IsNullOrWhiteSpace(pcn))
                client.Pcn = pcn;
            if (!string.IsNullOrWhiteSpace(addrSync.CompleteAddress))
            {
                client.Address = addrSync.CompleteAddress;
                client.HouseNumberStreet = addrSync.Street;
                client.Barangay = addrSync.Barangay;
                client.CityMunicipality = addrSync.City;
                client.ProvinceDistrict = addrSync.Province;
                client.Region = addrSync.Region;
            }
            if (PhoneRules.IsValid(phone))
                client.ContactNumber = phone;
            return;
        }

        // Confirmed submission: synchronize all verified client identity & contact fields without ever copying representative info onto client.
        if (string.IsNullOrWhiteSpace(client.Pcn) && !string.IsNullOrWhiteSpace(pcn))
            client.Pcn = pcn;
        if (!string.IsNullOrWhiteSpace(first) && !string.IsNullOrWhiteSpace(last))
        {
            client.FirstName = first;
            client.MiddleName = middle;
            client.LastName = last;
            client.Extension = ext;
            var baseName = Text.Join(first, middle, last);
            client.FullName = string.IsNullOrWhiteSpace(ext) ? baseName : $"{baseName} {ext}";
        }
        if (Lists.SexOptions.Contains(sex)) client.Sex = sex;
        if (Lists.CivilStatuses.Contains(civil)) client.CivilStatus = civil;
        client.DateOfBirth = dob;
        client.BirthdateUnknown = dobUnknown;
        if (age is >= 0 and <= 120) client.Age = age.Value;
        if (PhoneRules.IsValid(phone)) client.ContactNumber = phone;
        if (!string.IsNullOrWhiteSpace(addrSync.CompleteAddress))
        {
            client.Address = addrSync.CompleteAddress;
            client.HouseNumberStreet = addrSync.Street;
            client.Barangay = addrSync.Barangay;
            client.CityMunicipality = addrSync.City;
            client.ProvinceDistrict = addrSync.Province;
            client.Region = addrSync.Region;
        }

        client.RepresentativeName = sameAsClient
            ? ""
            : ConfirmedSignerPrintedName(intake.Information);
    }

    private IntakeForm NewShellForClient(Client c, User? actor, IReadOnlyList<Referral>? referrals = null)
    {
        var intake = new IntakeForm
        {
            ClientId = c.Id,
            Status = IntakeWorkflowStatus.Draft,
            EncodedByUserId = actor?.Id,
            EncodedByName = actor?.Name ?? "",
            UpdatedAt = _clock.UtcNow,
            SixMonthIncomes = IntakeCalculations.DefaultSixMonthIncomes()
        };
        intake.Visit.Office = _config.DefaultOffice;
        intake.Visit.VisitDate = _clock.Today;
        intake.Visit.VisitTime = PhTime.FromUtc(_clock.UtcNow).ToString("HH:mm");
        intake.Visit.Pcn = c.Pcn;
        intake.Information.Pcn = c.Pcn;

        var hasRep = !string.IsNullOrWhiteSpace(c.RepresentativeName);
        if (hasRep)
        {
            var priorRep = c.Intakes.OrderByDescending(i => i.Id)
                .FirstOrDefault(i => !i.Beneficiary.SameAsClient && (!string.IsNullOrWhiteSpace(i.Information.FirstName) || !string.IsNullOrWhiteSpace(i.Information.LastName)));
            if (priorRep is not null)
            {
                intake.Information.FirstName = priorRep.Information.FirstName;
                intake.Information.MiddleName = priorRep.Information.MiddleName;
                intake.Information.LastName = priorRep.Information.LastName;
                intake.Information.Extension = priorRep.Information.Extension;
                intake.Information.MobileNumber = priorRep.Information.MobileNumber;
            }
            else
            {
                intake.Information.FirstName = c.RepresentativeName;
            }
            intake.Beneficiary.SameAsClient = false;
            intake.Beneficiary.FirstName = c.FirstName;
            intake.Beneficiary.MiddleName = c.MiddleName;
            intake.Beneficiary.LastName = c.LastName;
            intake.Beneficiary.Extension = c.Extension;
            intake.Beneficiary.DateOfBirth = c.DateOfBirth;
            intake.Beneficiary.BirthdateUnknown = c.BirthdateUnknown;
            intake.Beneficiary.ReportedAge = c.BirthdateUnknown ? c.Age : null;
            intake.Beneficiary.Sex = c.Sex;
            intake.Beneficiary.Age = c.Age;
            intake.Beneficiary.CivilStatus = c.CivilStatus;
            intake.Beneficiary.MobileNumber = c.ContactNumber;
        }
        else
        {
            intake.Information.FirstName = c.FirstName;
            intake.Information.MiddleName = c.MiddleName;
            intake.Information.LastName = c.LastName;
            intake.Information.Extension = c.Extension;
            intake.Information.DateOfBirth = c.DateOfBirth;
            intake.Information.BirthdateUnknown = c.BirthdateUnknown;
            intake.Information.ReportedAge = c.BirthdateUnknown ? c.Age : null;
            intake.Information.Sex = c.Sex;
            intake.Information.Age = c.Age;
            intake.Information.CivilStatus = c.CivilStatus;
            intake.Information.MobileNumber = c.ContactNumber;
            intake.Beneficiary.SameAsClient = true;
            intake.Beneficiary.FirstName = c.FirstName;
            intake.Beneficiary.MiddleName = c.MiddleName;
            intake.Beneficiary.LastName = c.LastName;
            intake.Beneficiary.Extension = c.Extension;
            intake.Beneficiary.DateOfBirth = c.DateOfBirth;
            intake.Beneficiary.BirthdateUnknown = c.BirthdateUnknown;
            intake.Beneficiary.ReportedAge = c.BirthdateUnknown ? c.Age : null;
            intake.Beneficiary.Sex = c.Sex;
            intake.Beneficiary.Age = c.Age;
            intake.Beneficiary.CivilStatus = c.CivilStatus;
            intake.Beneficiary.MobileNumber = c.ContactNumber;
            intake.Beneficiary.RelationshipToRepresentative = "Self";
        }

        PopulateAddressFromRegistration(c, intake.Information, intake.Beneficiary.SameAsClient ? null : intake.Beneficiary);

        intake.Purpose.PurposeOfAssistance = c.Concern;
        if (c.Concern.Contains("medical", StringComparison.OrdinalIgnoreCase))
            intake.Purpose.IsMedicalCase = true;
        if (c.Concern.Contains("burial", StringComparison.OrdinalIgnoreCase) || c.Concern.Contains("funeral", StringComparison.OrdinalIgnoreCase))
            intake.Purpose.IsFuneralCase = true;

        intake.Assessment.ProblemPresented = c.Concern;
        intake.SectorClass.Categories.Add(c.Sector);
        if (IntakeLists.DefaultTargetSectorFor(c.Sector) is { } code)
        {
            intake.SectorClass.TargetSectors.Add(code);
            if (code == "PWD") intake.SectorClass.ShowDisabilityTypes = true;
        }

        PopulateHistoricalAssistance(intake, c);
        PopulateHistoricalReferrals(intake, c, actor, referrals);
        ApplyCalculatedFields(intake, _clock.Today);
        return intake;
    }

    private void NormalizeLoaded(IntakeForm intake, Client client, User? actor = null, IReadOnlyList<Referral>? referrals = null)
    {
        intake.FamilyMembers = intake.FamilyMembers.OrderBy(f => f.SortOrder).ToList();
        intake.IncomeSources = intake.IncomeSources.OrderBy(s => s.SortOrder).ToList();
        if (intake.SixMonthIncomes.Count == 0)
            intake.SixMonthIncomes = IntakeCalculations.DefaultSixMonthIncomes();
        if (string.IsNullOrWhiteSpace(intake.Visit.Office))
            intake.Visit.Office = _config.DefaultOffice;
        if (intake.Visit.VisitDate is null)
            intake.Visit.VisitDate = client.RegisteredDate;
        if (string.IsNullOrWhiteSpace(intake.Visit.Pcn) && !string.IsNullOrWhiteSpace(intake.Information.Pcn))
            intake.Visit.Pcn = intake.Information.Pcn;
        if (string.IsNullOrWhiteSpace(intake.Visit.Pcn) && !string.IsNullOrWhiteSpace(client.Pcn))
            intake.Visit.Pcn = client.Pcn;
        if (string.IsNullOrWhiteSpace(intake.Information.Pcn) && !string.IsNullOrWhiteSpace(intake.Visit.Pcn))
            intake.Information.Pcn = intake.Visit.Pcn;

        if (intake.Status == IntakeWorkflowStatus.Draft)
        {
            if (string.IsNullOrWhiteSpace(intake.Visit.VisitTime))
                intake.Visit.VisitTime = PhTime.FromUtc(_clock.UtcNow).ToString("HH:mm");
            if (string.IsNullOrWhiteSpace(intake.EncodedByName) && actor?.Role == UserRole.FocalPerson)
            {
                intake.EncodedByUserId ??= actor.Id;
                intake.EncodedByName = actor.Name;
            }

            HydrateFromRegistration(intake, client);

            if (intake.SectorClass.Categories.Count == 0 && !string.IsNullOrWhiteSpace(client.Sector))
                intake.SectorClass.Categories.Add(client.Sector);
            if (intake.SectorClass.TargetSectors.Count == 0 && IntakeLists.DefaultTargetSectorFor(client.Sector) is { } code)
                intake.SectorClass.TargetSectors.Add(code);
            if (intake.SectorClass.TargetSectors.Contains("PWD"))
                intake.SectorClass.ShowDisabilityTypes = true;
            if (string.IsNullOrWhiteSpace(intake.Purpose.PurposeOfAssistance) && !string.IsNullOrWhiteSpace(client.Concern))
                intake.Purpose.PurposeOfAssistance = client.Concern;
            if (string.IsNullOrWhiteSpace(intake.Assessment.ProblemPresented) && !string.IsNullOrWhiteSpace(client.Concern))
                intake.Assessment.ProblemPresented = client.Concern;

            if (intake.PreviousAidEntries.Count == 0 && intake.Information.HasPreviousDswdAssistance is null)
                PopulateHistoricalAssistance(intake, client);
        }

        PopulateHistoricalReferrals(intake, client, actor, referrals);
    }

    /// <summary>
    /// Fills blank Step 2/Step 6 fields from previously saved New Client registration data
    /// without overwriting intentional draft edits or modifying prior visits.
    /// </summary>
    private static void HydrateFromRegistration(IntakeForm intake, Client client)
    {
        if (intake.Beneficiary.SameAsClient)
        {
            if (string.IsNullOrWhiteSpace(intake.Information.LastName)) intake.Information.LastName = client.LastName;
            if (string.IsNullOrWhiteSpace(intake.Information.FirstName)) intake.Information.FirstName = client.FirstName;
            if (string.IsNullOrWhiteSpace(intake.Information.MiddleName)) intake.Information.MiddleName = client.MiddleName;
            if (string.IsNullOrWhiteSpace(intake.Information.Extension)) intake.Information.Extension = client.Extension;
            if (string.IsNullOrWhiteSpace(intake.Information.Sex)) intake.Information.Sex = client.Sex;
            if (intake.Information.DateOfBirth is null && !intake.Information.BirthdateUnknown)
            {
                if (client.DateOfBirth is not null) intake.Information.DateOfBirth = client.DateOfBirth;
                else if (client.BirthdateUnknown)
                {
                    intake.Information.BirthdateUnknown = true;
                    intake.Information.ReportedAge ??= client.Age;
                }
            }
            if (intake.Information.Age is null && intake.Information.DateOfBirth is null && client.Age >= 0)
                intake.Information.Age = client.Age;
            if (string.IsNullOrWhiteSpace(intake.Information.CivilStatus)) intake.Information.CivilStatus = client.CivilStatus;
            if (string.IsNullOrWhiteSpace(intake.Information.MobileNumber)) intake.Information.MobileNumber = client.ContactNumber;

            PopulateAddressFromRegistration(client, intake.Information, null);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(intake.Beneficiary.LastName)) intake.Beneficiary.LastName = client.LastName;
            if (string.IsNullOrWhiteSpace(intake.Beneficiary.FirstName)) intake.Beneficiary.FirstName = client.FirstName;
            if (string.IsNullOrWhiteSpace(intake.Beneficiary.MiddleName)) intake.Beneficiary.MiddleName = client.MiddleName;
            if (string.IsNullOrWhiteSpace(intake.Beneficiary.Extension)) intake.Beneficiary.Extension = client.Extension;
            if (string.IsNullOrWhiteSpace(intake.Beneficiary.Sex)) intake.Beneficiary.Sex = client.Sex;
            if (intake.Beneficiary.DateOfBirth is null && !intake.Beneficiary.BirthdateUnknown)
            {
                if (client.DateOfBirth is not null) intake.Beneficiary.DateOfBirth = client.DateOfBirth;
                else if (client.BirthdateUnknown)
                {
                    intake.Beneficiary.BirthdateUnknown = true;
                    intake.Beneficiary.ReportedAge ??= client.Age;
                }
            }
            if (intake.Beneficiary.Age is null && intake.Beneficiary.DateOfBirth is null && client.Age >= 0)
                intake.Beneficiary.Age = client.Age;
            if (string.IsNullOrWhiteSpace(intake.Beneficiary.CivilStatus)) intake.Beneficiary.CivilStatus = client.CivilStatus;
            if (string.IsNullOrWhiteSpace(intake.Beneficiary.MobileNumber)) intake.Beneficiary.MobileNumber = client.ContactNumber;

            if (string.IsNullOrWhiteSpace(intake.Information.FirstName)
                && string.IsNullOrWhiteSpace(intake.Information.LastName)
                && !string.IsNullOrWhiteSpace(client.RepresentativeName))
            {
                var priorRep = client.Intakes.OrderByDescending(i => i.Id)
                    .FirstOrDefault(i => i.Id != intake.Id && !i.Beneficiary.SameAsClient
                        && (!string.IsNullOrWhiteSpace(i.Information.FirstName) || !string.IsNullOrWhiteSpace(i.Information.LastName)));
                if (priorRep is not null)
                {
                    intake.Information.FirstName = priorRep.Information.FirstName;
                    intake.Information.MiddleName = priorRep.Information.MiddleName;
                    intake.Information.LastName = priorRep.Information.LastName;
                    intake.Information.Extension = priorRep.Information.Extension;
                    if (string.IsNullOrWhiteSpace(intake.Information.MobileNumber))
                        intake.Information.MobileNumber = priorRep.Information.MobileNumber;
                }
                else
                {
                    intake.Information.FirstName = client.RepresentativeName;
                }
            }

            PopulateAddressFromRegistration(client, null, intake.Beneficiary);
        }

        if (string.IsNullOrWhiteSpace(intake.Consent.PrintedName))
            intake.Consent.PrintedName = ConfirmedSignerPrintedName(intake.Information);
    }

    public static string ConfirmedSignerPrintedName(InformationSheet info)
    {
        var baseName = Text.Join(info.FirstName, info.MiddleName, info.LastName);
        if (string.IsNullOrWhiteSpace(baseName)) return "";
        return string.IsNullOrWhiteSpace(info.Extension) ? baseName : $"{baseName} {Text.Clean(info.Extension)}";
    }

    private static void PopulateAddressFromRegistration(Client client, InformationSheet? info, BeneficiaryInfo? ben)
    {
        var regAddr = AddressHelper.NormalizeAndSync(
            client.Address, client.HouseNumberStreet, client.Barangay,
            client.CityMunicipality, client.ProvinceDistrict, client.Region);
        var cleanedRaw = regAddr.CompleteAddress;

        if (info is not null)
        {
            if (string.IsNullOrWhiteSpace(info.CompleteAddress) && !string.IsNullOrWhiteSpace(cleanedRaw))
                info.CompleteAddress = cleanedRaw;
            var useStoredComponents = string.IsNullOrWhiteSpace(info.CompleteAddress)
                || string.Equals(Text.NormalizeSpaces(info.CompleteAddress), cleanedRaw, StringComparison.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(info.Barangay) && string.IsNullOrWhiteSpace(info.CityMunicipality))
            {
                if (useStoredComponents && (!string.IsNullOrWhiteSpace(regAddr.Barangay) || !string.IsNullOrWhiteSpace(regAddr.City)))
                {
                    info.HouseNumberStreet = regAddr.Street;
                    info.Barangay = regAddr.Barangay;
                    info.CityMunicipality = regAddr.City;
                    info.ProvinceDistrict = regAddr.Province;
                    info.Region = regAddr.Region;
                }
                else if (!string.IsNullOrWhiteSpace(info.CompleteAddress))
                {
                    var p = AddressHelper.Parse(info.CompleteAddress);
                    info.HouseNumberStreet = p.Street;
                    info.Barangay = p.Barangay;
                    info.CityMunicipality = p.City;
                    info.ProvinceDistrict = p.Province;
                    info.Region = p.Region;
                }
            }
        }

        if (ben is not null)
        {
            if (string.IsNullOrWhiteSpace(ben.CompleteAddress) && !string.IsNullOrWhiteSpace(cleanedRaw))
                ben.CompleteAddress = cleanedRaw;
            var useStoredComponents = string.IsNullOrWhiteSpace(ben.CompleteAddress)
                || string.Equals(Text.NormalizeSpaces(ben.CompleteAddress), cleanedRaw, StringComparison.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(ben.Barangay) && string.IsNullOrWhiteSpace(ben.CityMunicipality))
            {
                if (useStoredComponents && (!string.IsNullOrWhiteSpace(regAddr.Barangay) || !string.IsNullOrWhiteSpace(regAddr.City)))
                {
                    ben.HouseNumberStreet = regAddr.Street;
                    ben.Barangay = regAddr.Barangay;
                    ben.CityMunicipality = regAddr.City;
                    ben.ProvinceDistrict = regAddr.Province;
                    ben.Region = regAddr.Region;
                }
                else if (!string.IsNullOrWhiteSpace(ben.CompleteAddress))
                {
                    var p = AddressHelper.Parse(ben.CompleteAddress);
                    ben.HouseNumberStreet = p.Street;
                    ben.Barangay = p.Barangay;
                    ben.CityMunicipality = p.City;
                    ben.ProvinceDistrict = p.Province;
                    ben.Region = p.Region;
                }
            }
        }
    }

    /// <summary>
    /// Automatically retrieves previously recorded DSWD assistance received from prior intake records,
    /// without duplicating entries and without assuming unconfirmed referrals mean assistance was received.
    /// </summary>
    private static void PopulateHistoricalAssistance(IntakeForm target, Client client)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<PreviousAidEntry>();

        void AddUnique(string desc, DateTime? date)
        {
            var clean = Text.Clean(desc);
            if (string.IsNullOrWhiteSpace(clean)) return;
            var key = $"{clean}|{date?.Date:yyyy-MM-dd}";
            if (!seen.Add(key)) return;
            entries.Add(new PreviousAidEntry
            {
                SortOrder = entries.Count,
                Description = clean,
                DateReceived = date?.Date
            });
        }

        foreach (var existing in target.PreviousAidEntries)
            AddUnique(existing.Description, existing.DateReceived);

        foreach (var prior in client.Intakes
            .Where(i => i.Id != target.Id && i.Status != IntakeWorkflowStatus.Draft)
            .OrderBy(i => i.Visit.VisitDate ?? i.SubmittedAt ?? i.UpdatedAt)
            .ThenBy(i => i.Id))
        {
            foreach (var p in prior.PreviousAidEntries)
                AddUnique(p.Description, p.DateReceived);

            var visitDate = (prior.Visit.VisitDate ?? prior.SubmittedAt ?? prior.CompletedAt)?.Date;
            foreach (var a in prior.AssistanceEntries.Where(x => !string.IsNullOrWhiteSpace(x.Purpose) || x.Amount is > 0))
            {
                var label = string.IsNullOrWhiteSpace(a.Purpose) ? "DSWD Assistance (Recorded Row)" : a.Purpose.Trim();
                if (a.Amount is > 0) label = $"{label} (PHP {a.Amount.Value:N2})";
                AddUnique(label, visitDate);
            }
        }

        if (entries.Count > 0)
        {
            target.PreviousAidEntries = entries;
            target.Information.HasPreviousDswdAssistance = true;
            target.Information.PreviousDswdAssistance = true;
        }
    }

    /// <summary>
    /// Loads all historical formal referrals chronologically into a separate non-persisted collection
    /// so referrals remain visible without falsely marking Previous DSWD Assistance Received as Yes.
    /// </summary>
    private static void PopulateHistoricalReferrals(IntakeForm target, Client client, User? viewer, IReadOnlyList<Referral>? referrals)
    {
        if (referrals is null || referrals.Count == 0)
        {
            target.HistoricalReferrals = new();
            return;
        }

        var isAdmin = viewer?.Role == UserRole.Administrator;
        var codes = client.Intakes.ToDictionary(
            i => i.Id,
            i => string.IsNullOrWhiteSpace(i.IntakeCode) ? $"INT-{PrefixedIdRules.ExtractTrailingDigitsOrDefault(i.Id):0000}" : i.IntakeCode);

        target.HistoricalReferrals = referrals
            .OrderBy(r => r.ReferralDate)
            .ThenBy(r => r.Id)
            .Select(r => new HistoricalReferralSummary(
                ReferralId: r.Id,
                IntakeFormId: r.IntakeFormId,
                IntakeCode: r.IntakeFormId is { Length: > 0 } iid && codes.TryGetValue(iid, out var code) ? code : null,
                ReceivingOffice: r.ReceivingOffice,
                ReferralDate: r.ReferralDate,
                Notes: isAdmin ? "" : r.Notes))
            .ToList();
    }

    private IntakeVisitSummary ToSummary(IntakeForm i, string clientDisplayName) =>
        new(i.Id, i.ClientId, clientDisplayName,
            string.IsNullOrWhiteSpace(i.IntakeCode) ? $"INT-{PrefixedIdRules.ExtractTrailingDigitsOrDefault(i.Id):0000}" : i.IntakeCode,
            i.Status, i.Visit.VisitDate,
            i.Visit.Program == "Others" && !string.IsNullOrWhiteSpace(i.Visit.ProgramOtherName)
                ? $"Others ({i.Visit.ProgramOtherName})"
                : i.Visit.Program,
            i.Visit.ClientType, i.Visit.QueueNumber, i.EncodedByName,
            i.UpdatedAt, i.SubmittedAt, i.ReviewedAt, i.ReviewedByName);

    private static async Task EnsureIntakeCodeAsync(UnaDbContext db, IntakeForm intake, DateTime today)
    {
        if (!string.IsNullOrWhiteSpace(intake.IntakeCode)) return;
        var datePart = (intake.Visit.VisitDate ?? today).ToString("yyyyMMdd");
        var seq = PrefixedIdRules.ExtractTrailingDigitsOrDefault(intake.Id, 1);
        intake.IntakeCode = seq >= 10_000
            ? $"INT-{datePart}-{seq}"
            : $"INT-{datePart}-{seq:0000}";
        await db.SaveChangesAsync();
    }

    public static void ApplyCalculatedFields(IntakeForm d, DateTime? todayOverride = null)
    {
        var visitDate = (d.Visit.VisitDate ?? todayOverride ?? PhTime.Today(DateTime.UtcNow)).Date;

        if (!string.IsNullOrWhiteSpace(d.Information.MobileNumber))
            d.Information.MobileNumber = PhoneRules.Normalize(d.Information.MobileNumber);
        if (!string.IsNullOrWhiteSpace(d.Beneficiary.MobileNumber))
            d.Beneficiary.MobileNumber = PhoneRules.Normalize(d.Beneficiary.MobileNumber);

        // Calculate completed years from birthdate when available, or keep reported age when unknown
        if (d.Information.BirthdateUnknown)
        {
            d.Information.DateOfBirth = null;
            if (d.Information.ReportedAge is { } repAge)
                d.Information.Age = repAge;
            else if (d.Information.Age is { } ageOnly)
                d.Information.ReportedAge = ageOnly;
        }
        else if (d.Information.DateOfBirth is { } infoDob && infoDob.Date <= visitDate)
        {
            d.Information.Age = IntakeCalculations.CompletedYears(infoDob, visitDate);
            d.Information.ReportedAge = null;
        }

        if (!string.IsNullOrWhiteSpace(d.Visit.Pcn))
            d.Visit.Pcn = PcnRules.Clean(d.Visit.Pcn);
        if (!string.IsNullOrWhiteSpace(d.Information.Pcn))
            d.Information.Pcn = PcnRules.Clean(d.Information.Pcn);
        if (!string.IsNullOrWhiteSpace(d.Visit.Pcn))
            d.Information.Pcn = d.Visit.Pcn;
        else if (!string.IsNullOrWhiteSpace(d.Information.Pcn))
            d.Visit.Pcn = d.Information.Pcn;

        SyncAddress(
            () => d.Information.CompleteAddress, v => d.Information.CompleteAddress = v,
            () => d.Information.HouseNumberStreet, v => d.Information.HouseNumberStreet = v,
            () => d.Information.Barangay, v => d.Information.Barangay = v,
            () => d.Information.CityMunicipality, v => d.Information.CityMunicipality = v,
            () => d.Information.ProvinceDistrict, v => d.Information.ProvinceDistrict = v,
            () => d.Information.Region, v => d.Information.Region = v);

        if (d.Beneficiary.SameAsClient)
        {
            d.Beneficiary.LastName = d.Information.LastName;
            d.Beneficiary.FirstName = d.Information.FirstName;
            d.Beneficiary.MiddleName = d.Information.MiddleName;
            d.Beneficiary.Extension = d.Information.Extension;
            d.Beneficiary.DateOfBirth = d.Information.DateOfBirth;
            d.Beneficiary.BirthdateUnknown = d.Information.BirthdateUnknown;
            d.Beneficiary.ReportedAge = d.Information.ReportedAge;
            d.Beneficiary.Age = d.Information.Age;
            d.Beneficiary.Sex = d.Information.Sex;
            d.Beneficiary.CivilStatus = d.Information.CivilStatus;
            d.Beneficiary.Occupation = d.Information.Occupation;
            d.Beneficiary.MonthlyIncome = d.Information.MonthlyIncome;
            d.Beneficiary.CompleteAddress = d.Information.CompleteAddress;
            d.Beneficiary.HouseNumberStreet = d.Information.HouseNumberStreet;
            d.Beneficiary.Barangay = d.Information.Barangay;
            d.Beneficiary.CityMunicipality = d.Information.CityMunicipality;
            d.Beneficiary.ProvinceDistrict = d.Information.ProvinceDistrict;
            d.Beneficiary.Region = d.Information.Region;
            d.Beneficiary.MobileNumber = d.Information.MobileNumber;
            d.Beneficiary.RelationshipToRepresentative = "Self";
        }
        else
        {
            SyncAddress(
                () => d.Beneficiary.CompleteAddress, v => d.Beneficiary.CompleteAddress = v,
                () => d.Beneficiary.HouseNumberStreet, v => d.Beneficiary.HouseNumberStreet = v,
                () => d.Beneficiary.Barangay, v => d.Beneficiary.Barangay = v,
                () => d.Beneficiary.CityMunicipality, v => d.Beneficiary.CityMunicipality = v,
                () => d.Beneficiary.ProvinceDistrict, v => d.Beneficiary.ProvinceDistrict = v,
                () => d.Beneficiary.Region, v => d.Beneficiary.Region = v);

            if (d.Beneficiary.BirthdateUnknown)
            {
                d.Beneficiary.DateOfBirth = null;
                if (d.Beneficiary.ReportedAge is { } benRepAge)
                    d.Beneficiary.Age = benRepAge;
                else if (d.Beneficiary.Age is { } benAgeOnly)
                    d.Beneficiary.ReportedAge = benAgeOnly;
            }
            else if (d.Beneficiary.DateOfBirth is { } benDob && benDob.Date <= visitDate)
            {
                d.Beneficiary.Age = IntakeCalculations.CompletedYears(benDob, visitDate);
                d.Beneficiary.ReportedAge = null;
            }
        }

        // Centralize interviewer synchronization between Step 6 and Plan
        if (!string.IsNullOrWhiteSpace(d.Consent.InterviewerName))
            d.Plan.Interviewer = d.Consent.InterviewerName.Trim();
        else if (!string.IsNullOrWhiteSpace(d.Plan.Interviewer))
            d.Consent.InterviewerName = d.Plan.Interviewer.Trim();

        if (d.Status == IntakeWorkflowStatus.Draft && string.IsNullOrWhiteSpace(d.Consent.PrintedName))
            d.Consent.PrintedName = ConfirmedSignerPrintedName(d.Information);
    }

    private static void SyncAddress(
        Func<string> getComplete, Action<string> setComplete,
        Func<string> getStreet, Action<string> setStreet,
        Func<string> getBrgy, Action<string> setBrgy,
        Func<string> getCity, Action<string> setCity,
        Func<string> getProv, Action<string> setProv,
        Func<string> getReg, Action<string> setReg)
    {
        var complete = getComplete();
        var street = getStreet();
        var brgy = getBrgy();
        var city = getCity();
        var prov = getProv();
        var reg = getReg();

        if (string.IsNullOrWhiteSpace(complete))
        {
            var composed = AddressHelper.Compose(street, brgy, city, prov, reg);
            if (!string.IsNullOrWhiteSpace(composed)) setComplete(composed);
        }
        else if (string.IsNullOrWhiteSpace(street) && string.IsNullOrWhiteSpace(brgy)
              && string.IsNullOrWhiteSpace(city) && string.IsNullOrWhiteSpace(prov) && string.IsNullOrWhiteSpace(reg))
        {
            var p = AddressHelper.Parse(complete);
            setStreet(p.Street); setBrgy(p.Barangay); setCity(p.City); setProv(p.Province); setReg(p.Region);
        }
    }

    /// <summary>Excludes inactive conditional answers and clears unused subfields before saving.</summary>
    public static void SanitizeConditionalFields(IntakeForm d)
    {
        if (d.Visit.Program != "Others")
            d.Visit.ProgramOtherName = "";

        if (!string.IsNullOrWhiteSpace(d.Visit.Pcn))
            d.Information.Pcn = d.Visit.Pcn;
        else if (!string.IsNullOrWhiteSpace(d.Information.Pcn))
            d.Visit.Pcn = d.Information.Pcn;

        if (d.Information.HasPreviousDswdAssistance == false || (d.Information.HasPreviousDswdAssistance is null && !d.Information.PreviousDswdAssistance))
        {
            d.Information.PreviousDswdAssistance = false;
            d.PreviousAidEntries.Clear();
            d.Information.PreviousAssistanceCount = null;
        }
        else
        {
            d.Information.PreviousDswdAssistance = true;
            d.PreviousAidEntries = d.PreviousAidEntries
                .Where(p => !string.IsNullOrWhiteSpace(p.Description) || p.DateReceived is not null)
                .Select((p, i) => new PreviousAidEntry
                {
                    SortOrder = i,
                    Description = p.Description.Trim(),
                    DateReceived = p.DateReceived?.Date
                }).ToList();
        }

        if (!d.Purpose.IsMedicalCase) d.Purpose.Diagnosis = "";
        if (!d.Purpose.IsFuneralCase) d.Purpose.CauseOfDeath = "";

        if (d.Income.HasInsurance == false || (d.Income.HasInsurance is null && !d.Income.Insurance))
        {
            d.Income.Insurance = false;
            d.Income.InsuranceAmount = null;
            d.Income.InsuranceDetails = "";
        }
        else if (d.Income.HasInsurance == true) d.Income.Insurance = true;

        if (d.Income.HasSavings == false || (d.Income.HasSavings is null && !d.Income.Savings))
        {
            d.Income.Savings = false;
            d.Income.SavingsAmount = null;
        }
        else if (d.Income.HasSavings == true) d.Income.Savings = true;

        if (d.Budget.HasEmergencyFund == false || (d.Budget.HasEmergencyFund is null && !d.Budget.EmergencyFund))
        {
            d.Budget.EmergencyFund = false;
            d.Budget.EmergencyFundAmount = null;
        }
        else if (d.Budget.HasEmergencyFund == true) d.Budget.EmergencyFund = true;

        if (d.Crisis.HadRecentCrisis == false || (d.Crisis.HadRecentCrisis is null && !d.Crisis.PreviousCrisis))
        {
            d.Crisis.PreviousCrisis = false;
            d.Crisis.Hospitalization = false;
            d.Crisis.CatastrophicIllness = false;
            d.Crisis.Death = false;
            d.Crisis.Disablement = false;
            d.Crisis.LossOfLivelihood = false;
            d.Crisis.CrisisOther = false;
            d.Crisis.OtherDetails = "";
        }
        else
        {
            if (d.Crisis.HadRecentCrisis == true) d.Crisis.PreviousCrisis = true;
            if (!d.Crisis.CrisisOther) d.Crisis.OtherDetails = "";
        }

        if (d.External.NotApplicable)
        {
            d.External.PhilHealth = false;
            d.External.HealthCard = false;
            d.External.GuaranteeLetter = false;
            d.External.MedicalSocialService = false;
            d.External.SeniorCitizenBenefits = false;
            d.External.PwdBenefits = false;
            d.External.ExternalOther = false;
            d.External.Other = "";
        }
        else if (!d.External.ExternalOther)
        {
            d.External.Other = "";
        }

        if (d.SelfHelp.SoughtWorkOrExtraIncome == false || (d.SelfHelp.SoughtWorkOrExtraIncome is null && !d.SelfHelp.EmploymentRelated))
        {
            d.SelfHelp.EmploymentRelated = false;
            d.SelfHelp.EmploymentDetails = "";
        }
        else if (d.SelfHelp.SoughtWorkOrExtraIncome == true) d.SelfHelp.EmploymentRelated = true;

        if (d.SelfHelp.ContactedRelevantOrg == false || (d.SelfHelp.ContactedRelevantOrg is null && !d.SelfHelp.OrganizationalCommunity))
        {
            d.SelfHelp.OrganizationalCommunity = false;
            d.SelfHelp.OrganizationalDetails = "";
        }
        else if (d.SelfHelp.ContactedRelevantOrg == true) d.SelfHelp.OrganizationalCommunity = true;

        if (d.Risks.HasVulnerableMember == false || d.Risks.HasVulnerableMember is null)
        {
            d.Risks.ElderlyHouseholdMembers = false;
            d.Risks.ChildInNeed = false;
            d.Risks.PersonWithDisability = false;
            d.Risks.PregnantMember = false;
        }
        if (d.Risks.HasUnableToWorkMember == true) d.Risks.IncapacitatedHouseholdMembers = true;
        else if (d.Risks.HasUnableToWorkMember == false) d.Risks.IncapacitatedHouseholdMembers = false;
        if (d.Risks.HardToSecureEmployment == true) d.Risks.Unemployment = true;
        else if (d.Risks.HardToSecureEmployment == false) d.Risks.Unemployment = false;

        if (!d.SectorClass.Subcategories.Contains("Below Minimum Wage Earner"))
            d.SectorClass.BelowMinimumMonthlyIncome = null;
        if (!d.SectorClass.Subcategories.Contains("Others"))
            d.SectorClass.Other = "";

        if (!d.SectorClass.TargetSectors.Contains("PWD") && !d.SectorClass.ShowDisabilityTypes)
            d.SectorClass.DisabilityTypes.Clear();

        foreach (var s in d.SixMonthIncomes)
        {
            if (!s.IsSelected)
            {
                s.Amount = null;
                s.OtherDescription = "";
            }
            else if (s.Order != 7)
            {
                s.OtherDescription = "";
            }
        }

        if (!d.Plan.OtherFoodItems) d.Plan.OtherFoodAssistance = "";
        if (!d.Plan.OnwardReferral)
        {
            d.Plan.ReferredToOffice = "";
            d.Plan.ReferralNotes = "";
        }

        // Round monetary fields to 2 decimal places without overwriting null (missing) vs 0 (zero)
        d.Information.MonthlyIncome = MoneyRules.Round(d.Information.MonthlyIncome);
        d.Beneficiary.MonthlyIncome = MoneyRules.Round(d.Beneficiary.MonthlyIncome);
        d.Purpose.AmountNeeded = MoneyRules.Round(d.Purpose.AmountNeeded);
        d.Income.EmployedIncome = MoneyRules.Round(d.Income.EmployedIncome);
        d.Income.SeasonalIncome = MoneyRules.Round(d.Income.SeasonalIncome);
        d.Income.SelfEmployedIncome = MoneyRules.Round(d.Income.SelfEmployedIncome);
        d.Income.CombinedFamilyIncome = MoneyRules.Round(d.Income.CombinedFamilyIncome);
        d.Income.InsuranceAmount = MoneyRules.Round(d.Income.InsuranceAmount);
        d.Income.SavingsAmount = MoneyRules.Round(d.Income.SavingsAmount);
        d.Budget.MonthlyExpenses = MoneyRules.Round(d.Budget.MonthlyExpenses);
        d.Budget.EmergencyFundAmount = MoneyRules.Round(d.Budget.EmergencyFundAmount);
        d.Budget.SavingsAmount = MoneyRules.Round(d.Budget.SavingsAmount);
        d.SectorClass.BelowMinimumMonthlyIncome = MoneyRules.Round(d.SectorClass.BelowMinimumMonthlyIncome);
        d.Plan.CbssGrantAmount = MoneyRules.Round(d.Plan.CbssGrantAmount);
        foreach (var s6 in d.SixMonthIncomes.Where(x => x.IsSelected))
            s6.Amount = MoneyRules.Round(s6.Amount);

        d.AssistanceEntries = d.AssistanceEntries
            .Where(a => !string.IsNullOrWhiteSpace(a.Purpose)
                     || a.Amount is not null
                     || !string.IsNullOrWhiteSpace(a.FundSource)
                     || a.FundSourceIsOther)
            .Select((a, i) => new AssistanceEntry
            {
                SortOrder = i,
                Purpose = Text.NormalizeSpaces(a.Purpose),
                Amount = MoneyRules.Round(a.Amount),
                FundSource = Text.NormalizeSpaces(a.FundSource),
                FundSourceIsOther = a.FundSourceIsOther
            }).ToList();
    }

    private void CopyAndSanitize(UnaDbContext db, IntakeForm target, IntakeForm source, User actor, bool submitForReview, bool isLegacyComplete)
    {
        ApplyCalculatedFields(source, _clock.Today);
        SanitizeConditionalFields(source);

        target.Visit = source.Visit;
        target.Information = source.Information;
        target.Beneficiary = source.Beneficiary;
        target.Purpose = source.Purpose;
        target.Income = source.Income;
        target.Budget = source.Budget;
        target.Crisis = source.Crisis;
        target.Support = source.Support;
        target.External = source.External;
        target.SelfHelp = source.SelfHelp;
        target.Risks = source.Risks;
        target.SectorClass = source.SectorClass;
        target.Assessment = source.Assessment;
        target.Plan = source.Plan;
        target.Consent = source.Consent;
        target.PreviousAidEntries = source.PreviousAidEntries;
        target.AssistanceEntries = source.AssistanceEntries
            .Select((a, i) =>
            {
                var matched = _config.TryMatchConfiguredFundSource(a.FundSource);
                var cleanFund = matched ?? Text.NormalizeSpaces(a.FundSource);
                return new AssistanceEntry
                {
                    SortOrder = i,
                    Purpose = Text.NormalizeSpaces(a.Purpose),
                    Amount = MoneyRules.Round(a.Amount),
                    FundSource = cleanFund,
                    FundSourceIsOther = matched is null && (a.FundSourceIsOther || cleanFund.Length > 0)
                };
            }).ToList();
        target.SixMonthIncomes = source.SixMonthIncomes;

        if (target.EncodedByUserId is null)
        {
            target.EncodedByUserId = actor.Id;
            target.EncodedByName = actor.Name;
        }
        target.UpdatedAt = _clock.UtcNow;

        if (target.FamilyMembers.Count > 0)
            db.FamilyMembers.RemoveRange(target.FamilyMembers);
        if (target.IncomeSources.Count > 0)
            db.IncomeSources.RemoveRange(target.IncomeSources);
        target.FamilyMembers.Clear();
        target.IncomeSources.Clear();
        foreach (var (f, i) in source.FamilyMembers
            .Where(x => !string.IsNullOrWhiteSpace(x.Name)
                     || !string.IsNullOrWhiteSpace(x.Relationship)
                     || x.Age is not null
                     || !string.IsNullOrWhiteSpace(x.Occupation)
                     || x.Income is not null)
            .Select((x, idx) => (x, idx)))
        {
            target.FamilyMembers.Add(new FamilyMember
            {
                SortOrder = i,
                Name = f.Name?.Trim() ?? "",
                Relationship = f.Relationship?.Trim() ?? "",
                Age = f.Age,
                Occupation = f.Occupation?.Trim() ?? "",
                Income = MoneyRules.Round(f.Income)
            });
        }
        foreach (var (s, i) in source.IncomeSources
            .Where(x => !string.IsNullOrWhiteSpace(x.Source) || x.Amount is not null)
            .Select((x, idx) => (x, idx)))
        {
            target.IncomeSources.Add(new IncomeSource
            {
                SortOrder = i,
                Source = s.Source?.Trim() ?? "",
                Amount = MoneyRules.Round(s.Amount)
            });
        }

        // Submission never auto-approves or records reviewer sign-off.
        if (submitForReview || isLegacyComplete)
        {
            target.Status = IntakeWorkflowStatus.SubmittedForReview;
            target.IsCompleted = true;
            target.CompletedAt ??= _clock.UtcNow;
            target.SubmittedAt ??= _clock.UtcNow;
            target.Consent.ReviewerName = "";
            target.Consent.ReviewerSignatureConfirmed = false;
            target.Consent.ReviewerSignedFormReference = "";
        }
        else
        {
            target.Status = IntakeWorkflowStatus.Draft;
        }
    }

    // ---------- Validations ----------

    public static List<string> ValidateCommon(IntakeForm d, DateTime? referenceVisitDate = null, DateTime? todayOverride = null)
    {
        var e = new List<string>();
        var today = (todayOverride ?? referenceVisitDate ?? PhTime.Today(DateTime.UtcNow)).Date;
        var visitDate = (referenceVisitDate ?? d.Visit.VisitDate ?? today).Date;

        DateRules.ValidateVisitOrActionDate(e, d.Visit.VisitDate ?? referenceVisitDate, "Visit date", today);

        if (!string.IsNullOrWhiteSpace(d.Visit.Office) && !IntakeLists.Offices.Contains(d.Visit.Office))
            e.Add("Step 1: Select an authorized Office.");
        if (!string.IsNullOrWhiteSpace(d.Visit.ClientType) && d.Visit.ClientType is not ("New" or "Returning"))
            e.Add("Step 1: Client type must be New or Returning.");
        if (!string.IsNullOrWhiteSpace(d.Visit.Program) && !IntakeLists.Programs.Contains(d.Visit.Program))
            e.Add("Step 1: Select an authorized Program.");
        if (!string.IsNullOrWhiteSpace(d.Visit.ServiceLocation) && !IntakeLists.ServiceLocations.Contains(d.Visit.ServiceLocation))
            e.Add("Step 1: Select an authorized Service Location.");
        if (!string.IsNullOrWhiteSpace(d.Visit.ModeOfVisit) && !IntakeLists.VisitModes.Contains(d.Visit.ModeOfVisit))
            e.Add("Step 1: Select an authorized Mode of Visit.");

        if (!string.IsNullOrWhiteSpace(d.Information.Sex) && !Lists.SexOptions.Contains(d.Information.Sex))
            e.Add("Step 2: Client/Representative sex must be Male or Female.");
        if (!string.IsNullOrWhiteSpace(d.Information.CivilStatus) && !Lists.CivilStatuses.Contains(d.Information.CivilStatus))
            e.Add("Step 2: Client/Representative civil status is not in the authorized list.");
        if (!d.Beneficiary.SameAsClient)
        {
            if (!string.IsNullOrWhiteSpace(d.Beneficiary.Sex) && !Lists.SexOptions.Contains(d.Beneficiary.Sex))
                e.Add("Step 2: Beneficiary sex must be Male or Female.");
            if (!string.IsNullOrWhiteSpace(d.Beneficiary.CivilStatus) && !Lists.CivilStatuses.Contains(d.Beneficiary.CivilStatus))
                e.Add("Step 2: Beneficiary civil status is not in the authorized list.");
        }

        if (!string.IsNullOrWhiteSpace(d.Crisis.DiseaseDuration) && !IntakeLists.DiseaseDurations.Contains(d.Crisis.DiseaseDuration))
            e.Add("Step 4: Disease duration selection is not valid.");

        var allowedTargetSectors = IntakeLists.TargetSectors.Select(t => t.Code).ToHashSet(StringComparer.Ordinal);
        if (d.SectorClass.TargetSectors.Any(ts => !allowedTargetSectors.Contains(ts)))
            e.Add("Step 5: Target Sector contains an unauthorized value.");
        if (d.SectorClass.Subcategories.Any(sc => !IntakeLists.Subcategories.Contains(sc)))
            e.Add("Step 5: Subcategory contains an unauthorized value.");
        if (d.SectorClass.DisabilityTypes.Any(dt => !IntakeLists.DisabilityTypes.Contains(dt)))
            e.Add("Step 5: Disability type contains an unauthorized value.");

        if (!string.IsNullOrWhiteSpace(d.Consent.VerificationMethod) && !IntakeLists.VerificationMethods.Contains(d.Consent.VerificationMethod))
            e.Add("Step 6: Signature / thumbmark verification method is not valid.");

        if (!d.Information.BirthdateUnknown && d.Information.DateOfBirth is { } infoDob)
        {
            if (infoDob.Date > visitDate) e.Add("Client/Representative birthdate cannot be after the visit date.");
            else if (infoDob.Year < 1900) e.Add("Client/Representative birthdate is not valid.");
        }
        if (!d.Beneficiary.SameAsClient && !d.Beneficiary.BirthdateUnknown && d.Beneficiary.DateOfBirth is { } benDob)
        {
            if (benDob.Date > visitDate) e.Add("Beneficiary birthdate cannot be after the visit date.");
            else if (benDob.Year < 1900) e.Add("Beneficiary birthdate is not valid.");
        }

        CheckAge(e, d.Information.Age, "Client/Representative age");
        CheckAge(e, d.Information.ReportedAge, "Client/Representative reported age");
        if (!d.Beneficiary.SameAsClient)
        {
            CheckAge(e, d.Beneficiary.Age, "Beneficiary age");
            CheckAge(e, d.Beneficiary.ReportedAge, "Beneficiary reported age");
        }
        foreach (var f in d.FamilyMembers) CheckAge(e, f.Age, $"Age of family member '{f.Name}'");

        if (d.Income.EmployedCount is < 0) e.Add("Employed worker count cannot be negative.");
        if (d.Income.SeasonalWorkerCount is < 0) e.Add("Seasonal worker count cannot be negative.");

        foreach (var aid in d.PreviousAidEntries.Where(p => p.DateReceived is not null))
        {
            if (aid.DateReceived!.Value.Date > visitDate)
                e.Add($"Previous DSWD assistance '{aid.Description}' date cannot be after the visit date.");
        }

        void Money(decimal? v, string label) { if (v is < 0) e.Add($"{label} cannot be negative."); }
        Money(d.Information.MonthlyIncome, "Client/Representative monthly income");
        Money(d.Beneficiary.MonthlyIncome, "Beneficiary monthly income");
        Money(d.Purpose.AmountNeeded, "Amount needed");
        Money(d.Income.EmployedIncome, "Employed income");
        Money(d.Income.SeasonalIncome, "Seasonal income");
        Money(d.Income.SelfEmployedIncome, "Self-employed income");
        Money(d.Income.CombinedFamilyIncome, "Combined family income");
        Money(d.Income.InsuranceAmount, "Insurance amount");
        Money(d.Income.SavingsAmount, "Savings amount");
        Money(d.Budget.MonthlyExpenses, "Monthly expenses");
        Money(d.Budget.EmergencyFundAmount, "Emergency fund");
        Money(d.Budget.SavingsAmount, "Budget savings");
        Money(d.SectorClass.BelowMinimumMonthlyIncome, "Below minimum wage monthly income");
        Money(d.Plan.CbssGrantAmount, "CBSS grant amount");
        foreach (var f in d.FamilyMembers) Money(f.Income, $"Income of family member '{f.Name}'");
        foreach (var s in d.IncomeSources) Money(s.Amount, $"Amount for income source '{s.Source}'");
        foreach (var s6 in d.SixMonthIncomes.Where(x => x.IsSelected)) Money(s6.Amount, $"6-month income ({s6.Category})");
        foreach (var a in d.AssistanceEntries) Money(a.Amount, $"Assistance amount ({a.Purpose})");
        if (d.Information.PreviousAssistanceCount is < 0) e.Add("Number of previous assistance cannot be negative.");

        if (!string.IsNullOrWhiteSpace(d.Information.MobileNumber) && !PhoneRules.IsValid(d.Information.MobileNumber))
            e.Add($"Client/Representative mobile number invalid. {PhoneRules.InvalidMessage}");
        if (!d.Beneficiary.SameAsClient && !string.IsNullOrWhiteSpace(d.Beneficiary.MobileNumber) && !PhoneRules.IsValid(d.Beneficiary.MobileNumber))
            e.Add($"Beneficiary mobile number invalid. {PhoneRules.InvalidMessage}");

        return e;
    }

    private static void CheckAge(List<string> e, int? age, string label)
    {
        if (age is < 0 or > 120) e.Add($"{label} must be between 0 and 120.");
    }

    /// <summary>Aligned legacy completion validation supporting conditional medical/funeral rules, unknown birthdates, and partial row checks.</summary>
    public static List<string> ValidateForCompletion(IntakeForm d, Client client)
    {
        var e = new List<string>();
        void Req(string value, string message) { if (string.IsNullOrWhiteSpace(value)) e.Add(message); }

        var i = d.Information;
        Req(i.LastName, "Information Sheet: last name is required.");
        Req(i.FirstName, "Information Sheet: first name is required.");
        Req(i.Sex, "Information Sheet: sex is required.");
        if (i.BirthdateUnknown)
        {
            if (i.ReportedAge is null && i.Age is null)
                e.Add("Information Sheet: reported age is required when birthdate is unknown.");
        }
        else if (i.DateOfBirth is null && i.Age is null)
        {
            e.Add("Information Sheet: birthdate or age is required.");
        }
        Req(i.CivilStatus, "Information Sheet: civil status is required.");
        if (string.IsNullOrWhiteSpace(i.CompleteAddress) && (string.IsNullOrWhiteSpace(i.Barangay) || string.IsNullOrWhiteSpace(i.CityMunicipality)))
            e.Add("Information Sheet: complete address (or barangay and city/municipality) is required.");
        Req(i.MobileNumber, "Information Sheet: mobile number is required.");
        if (i.PreviousDswdAssistance && i.PreviousAssistanceCount is null or <= 0 && d.PreviousAidEntries.Count == 0)
            e.Add("Information Sheet: enter the previous assistance history.");

        if (!d.Beneficiary.SameAsClient)
        {
            var b = d.Beneficiary;
            Req(b.LastName, "Beneficiary: last name is required.");
            Req(b.FirstName, "Beneficiary: first name is required.");
            Req(b.Sex, "Beneficiary: sex is required.");
            Req(b.CivilStatus, "Beneficiary: civil status is required.");
            if (b.BirthdateUnknown)
            {
                if (b.ReportedAge is null && b.Age is null)
                    e.Add("Beneficiary: reported age is required when birthdate is unknown.");
            }
            else if (b.DateOfBirth is null && b.Age is null)
            {
                e.Add("Beneficiary: birthdate or age is required.");
            }
            if (string.IsNullOrWhiteSpace(b.CompleteAddress) && (string.IsNullOrWhiteSpace(b.Barangay) || string.IsNullOrWhiteSpace(b.CityMunicipality)))
                e.Add("Beneficiary: complete address (or barangay and city/municipality) is required.");
            Req(b.RelationshipToRepresentative, "Beneficiary: relationship to the representative is required.");
        }

        Req(d.Purpose.ClientType, "Purpose: select new or returning client.");
        Req(d.Purpose.ClientSource, "Purpose: select walk-in or referral.");
        Req(d.Purpose.Mode, "Purpose: select the assistance mode.");
        if (d.Purpose.IsMedicalCase) Req(d.Purpose.Diagnosis, "Purpose: diagnosis is required for medical cases.");
        if (d.Purpose.IsFuneralCase) Req(d.Purpose.CauseOfDeath, "Purpose: cause of death is required for funeral cases.");

        if (d.SectorClass.Categories.Count == 0 && d.SectorClass.TargetSectors.Count == 0)
            e.Add("Client sector: select at least one classification.");

        if (d.Crisis.HadRecentCrisis == true && d.Crisis.CrisisOther)
            Req(d.Crisis.OtherDetails, "Crisis assessment: specify details for 'Others'.");
        if (!d.External.NotApplicable && d.External.ExternalOther)
            Req(d.External.Other, "External resources: specify details for 'Others'.");
        if (d.SectorClass.Subcategories.Contains("Below Minimum Wage Earner") && d.SectorClass.BelowMinimumMonthlyIncome is null)
            e.Add("Client sector: enter approximate monthly income for 'Below Minimum Wage Earner'.");
        if (d.SectorClass.Subcategories.Contains("Others"))
            Req(d.SectorClass.Other, "Client sector: specify details for Subcategory 'Others'.");

        if (d.Plan.OtherFoodItems) Req(d.Plan.OtherFoodAssistance, "Assistance plan: specify 'Other Food Items'.");
        if (d.Plan.OnwardReferral)
        {
            Req(d.Plan.ReferredToOffice, "Assistance plan: enter where the client is being referred.");
            Req(d.Plan.ReferralNotes, "Assistance plan: enter referral details.");
        }

        ValidatePopulatedDynamicRows(e, d);

        Req(d.Assessment.ProblemPresented, "Assessment: problem presented is required.");
        Req(d.Assessment.SocialWorkerAssessment, "Assessment: social worker assessment is required.");
        if (string.IsNullOrWhiteSpace(d.Plan.Interviewer) && string.IsNullOrWhiteSpace(d.Consent.InterviewerName))
            e.Add("Assistance plan: interviewer is required.");
        return e;
    }

    private static void ValidatePopulatedDynamicRows(List<string> e, IntakeForm d)
    {
        foreach (var fm in d.FamilyMembers.Where(x => !string.IsNullOrWhiteSpace(x.Name) || !string.IsNullOrWhiteSpace(x.Relationship)
            || x.Age is not null || !string.IsNullOrWhiteSpace(x.Occupation) || x.Income is not null))
        {
            if (string.IsNullOrWhiteSpace(fm.Name) || string.IsNullOrWhiteSpace(fm.Relationship))
                e.Add("Step 3: Each populated family composition row needs a full name and relationship.");
        }

        foreach (var inc in d.IncomeSources.Where(x => !string.IsNullOrWhiteSpace(x.Source) || x.Amount is not null))
        {
            if (string.IsNullOrWhiteSpace(inc.Source))
                e.Add("Step 5: Each populated income source row requires a source description.");
        }

        foreach (var (a, idx) in d.AssistanceEntries
            .Where(x => !string.IsNullOrWhiteSpace(x.Purpose)
                     || x.Amount is not null
                     || !string.IsNullOrWhiteSpace(x.FundSource)
                     || x.FundSourceIsOther)
            .Select((x, i) => (x, i + 1)))
        {
            var rowLabel = string.IsNullOrWhiteSpace(a.Purpose) ? $"Row #{idx}" : $"'{a.Purpose.Trim()}'";
            if (string.IsNullOrWhiteSpace(a.Purpose))
                e.Add("Step 6: Each assistance row must specify a Purpose of Assistance.");

            var cleanFund = Text.NormalizeSpaces(a.FundSource);
            if (IntakeOfficeConfig.IsReservedOtherFundSourceText(cleanFund))
            {
                e.Add($"Step 6: Specify Other Fund Source for assistance row {rowLabel} (cannot save '{cleanFund}' as the fund source).");
            }
            else if (a.FundSourceIsOther && cleanFund.Length == 0)
            {
                e.Add($"Step 6: Specify Other Fund Source for assistance row {rowLabel} (blank or whitespace-only entries are not allowed).");
            }
            else if (a.Amount is > 0 && cleanFund.Length == 0)
            {
                e.Add($"Step 6: Select a Fund Source for assistance row {rowLabel}.");
            }
            else if ((a.Amount is null or <= 0) && cleanFund.Length == 0 && !string.IsNullOrWhiteSpace(a.Purpose))
            {
                e.Add($"Step 6: Partial assistance row '{a.Purpose.Trim()}' must include an amount and fund source, or remove the row for referral-only visits.");
            }
        }
    }

    /// <summary>Full 6-step submission validation (unused rows and inactive conditional fields are never required).</summary>
    public List<string> ValidateSixStepSubmission(IntakeForm d, Client client)
    {
        var e = new List<string>();
        void Req(string value, string message) { if (string.IsNullOrWhiteSpace(value)) e.Add(message); }

        // Step 1 — Visit Details
        Req(d.Visit.Office, "Step 1: Office is required.");
        if (d.Visit.VisitDate is null) e.Add("Step 1: Visit date is required.");
        Req(d.Visit.ClientType, "Step 1: Client type (New or Returning) is required.");
        Req(d.Visit.Program, "Step 1: Program is required.");
        if (d.Visit.Program == "Others") Req(d.Visit.ProgramOtherName, "Step 1: Specify the program name when Others is selected.");
        Req(d.Visit.ServiceLocation, "Step 1: Service location is required.");
        Req(d.Visit.ModeOfVisit, "Step 1: Mode of visit is required.");

        // Step 2 — Client Verification & Beneficiary
        var i = d.Information;
        Req(i.LastName, "Step 2: Client/Representative last name is required.");
        Req(i.FirstName, "Step 2: Client/Representative first name is required.");
        Req(i.Sex, "Step 2: Client/Representative sex is required.");
        if (i.BirthdateUnknown)
        {
            if (i.ReportedAge is null && i.Age is null)
                e.Add("Step 2: Client/Representative reported age is required when birthdate is unknown.");
        }
        else if (i.DateOfBirth is null && i.Age is null)
        {
            e.Add("Step 2: Client/Representative birthdate or age is required.");
        }
        Req(i.CivilStatus, "Step 2: Client/Representative civil status is required.");
        if (string.IsNullOrWhiteSpace(i.CompleteAddress) && (string.IsNullOrWhiteSpace(i.Barangay) || string.IsNullOrWhiteSpace(i.CityMunicipality)))
            e.Add("Step 2: Client/Representative complete address (or barangay and city/municipality) is required.");
        Req(i.MobileNumber, "Step 2: Client/Representative mobile number is required.");

        if (!d.Beneficiary.SameAsClient)
        {
            var b = d.Beneficiary;
            Req(b.LastName, "Step 2: Beneficiary last name is required.");
            Req(b.FirstName, "Step 2: Beneficiary first name is required.");
            Req(b.Sex, "Step 2: Beneficiary sex is required.");
            Req(b.CivilStatus, "Step 2: Beneficiary civil status is required.");
            if (b.BirthdateUnknown)
            {
                if (b.ReportedAge is null && b.Age is null)
                    e.Add("Step 2: Beneficiary reported age is required when birthdate is unknown.");
            }
            else if (b.DateOfBirth is null && b.Age is null)
            {
                e.Add("Step 2: Beneficiary birthdate or age is required.");
            }
            if (string.IsNullOrWhiteSpace(b.CompleteAddress) && (string.IsNullOrWhiteSpace(b.Barangay) || string.IsNullOrWhiteSpace(b.CityMunicipality)))
                e.Add("Step 2: Beneficiary complete address (or barangay and city/municipality) is required.");
            Req(b.RelationshipToRepresentative, "Step 2: Representative's relationship to beneficiary is required.");
        }

        // Step 3 — Previous DSWD Aid & Current Need
        if (i.HasPreviousDswdAssistance is null)
            e.Add("Step 3: Indicate Yes or No for previous DSWD assistance.");
        else if (i.HasPreviousDswdAssistance == true)
        {
            if (d.PreviousAidEntries.Count == 0)
                e.Add("Step 3: Add at least one previous DSWD assistance row when Yes is selected.");
            foreach (var row in d.PreviousAidEntries)
            {
                if (string.IsNullOrWhiteSpace(row.Description) || row.DateReceived is null)
                    e.Add("Step 3: Each populated previous assistance row needs both description and date received.");
            }
        }

        Req(d.Purpose.PurposeOfAssistance, "Step 3: Purpose of assistance is required.");
        if (d.Purpose.IsMedicalCase) Req(d.Purpose.Diagnosis, "Step 3: Diagnosis is required for medical cases.");
        if (d.Purpose.IsFuneralCase) Req(d.Purpose.CauseOfDeath, "Step 3: Cause of death is required for funeral cases.");

        // Step 4 — Conditional 'Others' descriptions
        if (d.Crisis.HadRecentCrisis == true && d.Crisis.CrisisOther)
            Req(d.Crisis.OtherDetails, "Step 4: Specify details for 'Others' under Recent Crisis.");
        if (!d.External.NotApplicable && d.External.ExternalOther)
            Req(d.External.Other, "Step 4: Specify details for 'Others' under External Resources.");

        // Step 5 — Client Sector, Six-Month Income & Assessment
        if (d.SectorClass.TargetSectors.Count == 0)
            e.Add("Step 5: Select at least one Target Sector.");
        if (d.SectorClass.Subcategories.Contains("Below Minimum Wage Earner") && d.SectorClass.BelowMinimumMonthlyIncome is null)
            e.Add("Step 5: Enter approximate monthly income for 'Below Minimum Wage Earner'.");
        if (d.SectorClass.Subcategories.Contains("Others"))
            Req(d.SectorClass.Other, "Step 5: Specify details for Subcategory 'Others'.");

        foreach (var s6 in d.SixMonthIncomes.Where(x => x.IsSelected))
        {
            if (s6.Amount is null)
                e.Add($"Step 5: Enter the 6-month amount for selected income source '{s6.Category}'.");
            if (s6.Order == 7 && string.IsNullOrWhiteSpace(s6.OtherDescription))
                e.Add("Step 5: Describe 'Other income' when selected.");
        }

        Req(d.Assessment.ProblemPresented, "Step 5: Problem Presented (Section IX) is required.");
        Req(d.Assessment.SocialWorkerAssessment, "Step 5: Social Worker's Assessment (Section X) is required.");

        // Step 6 — Assistance, Referral, Consent & Signatures
        if (d.Plan.OtherFoodItems)
            Req(d.Plan.OtherFoodAssistance, "Step 6: Specify 'Other Food Items'.");
        if (d.Plan.OnwardReferral)
        {
            Req(d.Plan.ReferredToOffice, "Step 6: Enter where the client is being referred.");
            Req(d.Plan.ReferralNotes, "Step 6: Enter referral details.");
        }

        ValidatePopulatedDynamicRows(e, d);

        Req(d.Consent.PrintedName, "Step 6: Client or authorized representative printed name is required for consent.");
        if (!d.Consent.ConsentAcknowledged)
            e.Add("Step 6: Client or authorized representative declaration & consent acknowledgment must be checked.");
        if (d.Consent.VerificationMethod == "None" && string.IsNullOrWhiteSpace(d.Consent.SignedFormReference))
            e.Add("Step 6: Record whether signature or thumbmark is documented (or provide a signed-form reference).");
        Req(d.Consent.InterviewerName, "Step 6: Interviewing social worker name is required.");

        return e;
    }
}
