using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using UNAFinal.Core.Common;
using UNAFinal.Core.Data;
using UNAFinal.Core.Domain;

namespace UNAFinal.Core.Services;

internal static class DocumentVerification
{
    public static bool AreAllRequiredComplete(Client client, IntakeOfficeConfig? config = null)
    {
        var required = config?.GetRequiredDocumentsForSector(client.Sector) ?? Lists.RequiredDocuments;
        return client.Documents.Count > 0
            && required.Count > 0
            && required.All(req => client.Documents.Any(d => d.Name == req && d.IsComplete))
            && client.Documents.All(d => d.IsComplete);
    }

    public static CaseStatus DisplayedReadinessStatus(
        CaseStatus status,
        int complete,
        int total,
        bool intakeCompleted,
        bool requireDocVerification = true)
    {
        if (!requireDocVerification)
            return status;
        if (status == CaseStatus.ReadyForIntake && !intakeCompleted && (total == 0 || complete < total))
            return CaseStatus.PendingDocuments;
        return status;
    }
}

internal static class CaseTransitions
{
    public static readonly IReadOnlyDictionary<CaseStatus, CaseStatus> DirectAdvance = new Dictionary<CaseStatus, CaseStatus>
    {
        [CaseStatus.Referred] = CaseStatus.InProgress,
        [CaseStatus.InProgress] = CaseStatus.Confirmed
    };

    public static void Apply(UnaDbContext db, IClock clock, User actor, Client client, CaseStatus to, string note, string auditAction)
    {
        var from = client.Status;
        client.Status = to;
        if (to == CaseStatus.Confirmed) client.ConfirmedDate = clock.Today;
        if (to == CaseStatus.Closed) client.ClosedDate = clock.Today;

        db.CaseStatusHistory.Add(new CaseStatusHistory
        {
            ClientId = client.Id, FromStatus = from, ToStatus = to, ChangedById = actor.Id,
            ChangedByName = actor.Name, ChangedAt = clock.UtcNow, Note = note
        });
        AuditLog.Add(db, clock, actor, auditAction, "Client", client.Id,
            $"Case for {{client}} moved from {from.Label()} to {to.Label()}.", client.Id, from.Label(), to.Label());
    }
}

public static class CaseRules
{
    public static CaseStatus? NextDirectStatus(CaseStatus s) =>
        s switch { CaseStatus.Referred => CaseStatus.InProgress, CaseStatus.InProgress => CaseStatus.Confirmed, _ => null };

    public static bool CanClose(CaseStatus s) => s == CaseStatus.Confirmed;

    public static CaseStatus DisplayedReadinessStatus(
        CaseStatus status,
        int complete,
        int total,
        bool intakeCompleted,
        bool requireDocVerification = true)
        => DocumentVerification.DisplayedReadinessStatus(status, complete, total, intakeCompleted, requireDocVerification);
}

public sealed record CloseOutcome(string ClientId, string ReportPeriod, string NextRoute);

public sealed class CaseService
{
    private readonly IDbContextFactory<UnaDbContext> _factory;
    private readonly AccessService _access;
    private readonly IClock _clock;
    private readonly IntakeOfficeConfig _config;

    public CaseService(IDbContextFactory<UnaDbContext> factory, AccessService access, IClock clock, IntakeOfficeConfig? config = null)
    {
        _factory = factory; _access = access; _clock = clock; _config = config ?? new IntakeOfficeConfig();
    }

    public async Task<ServiceResult> AdvanceAsync(string clientId, CaseStatus target)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var (actor, client, error) = await ClientService.LoadForFocalAsync(db, _access, clientId, includeChildren: true);
        if (error is not null) return error;

        if (target == CaseStatus.Closed)
            return ServiceResult.Fail(ErrorCode.InvalidState, "Use Close Case to close a confirmed case.");

        if (_config.RequireDocumentVerification && !DocumentVerification.AreAllRequiredComplete(client!, _config))
            return ServiceResult.Fail(ErrorCode.InvalidState,
                "All required documents must be verified complete before advancing this case.");

        if (client!.Status == CaseStatus.ReadyForIntake && target == CaseStatus.InProgress)
        {
            if (!_config.AllowDirectAssistanceWithoutReferral)
                return ServiceResult.Fail(ErrorCode.InvalidState,
                    "A case in 'Ready for Intake' cannot be moved to 'In Progress' without a formal referral until CBSS confirms the direct-assistance transition rule.");

            var eligibleForDirect = client.Intakes.Any(i => i.IsCompleted && !i.Plan.OnwardReferral);
            if (!eligibleForDirect)
                return ServiceResult.Fail(ErrorCode.InvalidState,
                    "Complete an intake without external onward referral before advancing directly to In Progress.");

            CaseTransitions.Apply(db, _clock, actor!, client, CaseStatus.InProgress,
                "Direct in-house assistance started without external referral.", AuditActions.StatusTransition);
            await db.SaveChangesAsync();
            return ServiceResult.Ok();
        }

        if (!CaseTransitions.DirectAdvance.TryGetValue(client.Status, out var allowed) || allowed != target)
            return ServiceResult.Fail(ErrorCode.InvalidState,
                $"A case in '{client.Status.Label()}' cannot be moved to '{target.Label()}'.");

        CaseTransitions.Apply(db, _clock, actor!, client, target, "Status advanced by Focal Person.", AuditActions.StatusTransition);
        await db.SaveChangesAsync();
        return ServiceResult.Ok();
    }

    public async Task<ServiceResult<CloseOutcome>> CloseAsync(string clientId)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var (actor, client, error) = await ClientService.LoadForFocalAsync(db, _access, clientId, includeChildren: true);
        if (error is not null) return ServiceResult<CloseOutcome>.From(error);

        if (client!.Status == CaseStatus.Closed)
            return ServiceResult<CloseOutcome>.Fail(ErrorCode.InvalidState, "This case is already closed.");
        if (!CaseRules.CanClose(client.Status))
            return ServiceResult<CloseOutcome>.Fail(ErrorCode.InvalidState,
                $"Only a Confirmed case can be closed. This case is '{client.Status.Label()}'.");
        if (_config.RequireDocumentVerification && !DocumentVerification.AreAllRequiredComplete(client, _config))
            return ServiceResult<CloseOutcome>.Fail(ErrorCode.InvalidState,
                "All required documents must be verified complete before closing this case.");

        CaseTransitions.Apply(db, _clock, actor!, client, CaseStatus.Closed, "Case closed.", AuditActions.CaseClosed);
        await db.SaveChangesAsync();

        var period = ReportPeriods.MonthLabel(client.ClosedDate!.Value);
        return ServiceResult<CloseOutcome>.Ok(new CloseOutcome(client.Id, period, "/focal/report"));
    }
}

public sealed class DocumentService
{
    private readonly IDbContextFactory<UnaDbContext> _factory;
    private readonly AccessService _access;
    private readonly IClock _clock;
    private readonly IntakeOfficeConfig _config;

    public DocumentService(IDbContextFactory<UnaDbContext> factory, AccessService access, IClock clock, IntakeOfficeConfig? config = null)
    {
        _factory = factory; _access = access; _clock = clock; _config = config ?? new IntakeOfficeConfig();
    }

    public async Task<ServiceResult<List<DocumentRow>>> GetChecklistAsync(string clientId)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var (_, client, error) = await ClientService.LoadForFocalAsync(db, _access, clientId, includeChildren: true);
        if (error is not null) return ServiceResult<List<DocumentRow>>.From(error);
        return ServiceResult<List<DocumentRow>>.Ok(client!.Documents.OrderBy(d => d.Id)
            .Select(d => new DocumentRow(d.Id, d.Name, d.IsComplete, d.UpdatedAt, d.UpdatedByName)).ToList());
    }

    public async Task<ServiceResult<CaseStatus>> SetCompleteAsync(string clientId, string documentId, bool complete)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var (actor, client, error) = await ClientService.LoadForFocalAsync(db, _access, clientId, includeChildren: true);
        if (error is not null) return ServiceResult<CaseStatus>.From(error);

        var doc = client!.Documents.FirstOrDefault(d => d.Id == documentId);
        if (doc is null) return ServiceResult<CaseStatus>.Fail(ErrorCode.NotFound, "Document not found for this client.");
        if (client.Status == CaseStatus.Closed)
            return ServiceResult<CaseStatus>.Fail(ErrorCode.InvalidState, "Documents cannot be changed on a closed case.");

        if (doc.IsComplete != complete)
        {
            doc.IsComplete = complete;
            doc.UpdatedAt = _clock.UtcNow;
            doc.UpdatedByName = actor!.Name;
            AuditLog.Add(db, _clock, actor, AuditActions.DocumentUpdated, "Document", doc.Id,
                $"Marked '{doc.Name}' {(complete ? "complete" : "incomplete")} for {{client}}.", client.Id,
                (!complete).ToString(), complete.ToString());
        }

        if (client.Status == CaseStatus.PendingDocuments && DocumentVerification.AreAllRequiredComplete(client, _config))
            CaseTransitions.Apply(db, _clock, actor!, client, CaseStatus.ReadyForIntake,
                "All required documents complete.", AuditActions.StatusTransition);

        await db.SaveChangesAsync();
        return ServiceResult<CaseStatus>.Ok(client.Status);
    }
}

public sealed record ReferralVisitOption(
    string IntakeId,
    string IntakeCode,
    DateTime? VisitDate,
    string Program,
    string PurposeOfAssistance,
    decimal? RequestedAmount,
    bool HasOnwardReferral,
    string ReceivingOffice,
    string ReferralNotes,
    bool AlreadyReferred);

public sealed record ReferralPrefill(
    string ClientId,
    string ClientDisplayId,
    string ClientDisplayName,
    string Sector,
    CaseStatus CaseStatus,
    string? SelectedIntakeFormId,
    string ReceivingOffice,
    DateTime SuggestedDate,
    string Notes,
    string PurposeOfAssistance,
    decimal? RequestedAmount,
    List<ReferralVisitOption> EligibleVisits,
    string ClientPcn = "");

public sealed class ReferralService
{
    private static readonly ConcurrentDictionary<(string DbKey, string ClientId), SemaphoreSlim> ReferralWriteGates = new();
    private readonly IDbContextFactory<UnaDbContext> _factory;
    private readonly AccessService _access;
    private readonly IClock _clock;
    private readonly IntakeOfficeConfig _config;

    public ReferralService(IDbContextFactory<UnaDbContext> factory, AccessService access, IClock clock, IntakeOfficeConfig? config = null)
    {
        _factory = factory; _access = access; _clock = clock; _config = config ?? new IntakeOfficeConfig();
    }

    public async Task<ServiceResult<ReferralPrefill>> GetPrefillAsync(string clientId, string? intakeFormId = null)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var (actor, client, error) = await ClientService.LoadForFocalAsync(db, _access, clientId, includeChildren: true);
        if (error is not null) return ServiceResult<ReferralPrefill>.From(error);

        var existingReferrals = await db.Referrals.AsNoTracking()
            .Where(r => r.ClientId == clientId)
            .ToListAsync();

        var completed = client!.Intakes
            .Where(i => i.IsCompleted || i.Status != IntakeWorkflowStatus.Draft)
            .OrderByDescending(i => i.Visit.VisitDate ?? i.SubmittedAt ?? i.UpdatedAt)
            .ThenByDescending(i => i.Id)
            .ToList();

        var options = completed.Select(i => new ReferralVisitOption(
            i.Id,
            string.IsNullOrWhiteSpace(i.IntakeCode) ? $"INT-{PrefixedIdRules.ExtractTrailingDigitsOrDefault(i.Id):0000}" : i.IntakeCode,
            i.Visit.VisitDate ?? i.SubmittedAt,
            i.Visit.Program == "Others" && !string.IsNullOrWhiteSpace(i.Visit.ProgramOtherName) ? $"Others ({i.Visit.ProgramOtherName})" : i.Visit.Program,
            i.Purpose.PurposeOfAssistance,
            i.Purpose.AmountNeeded,
            i.Plan.OnwardReferral,
            i.Plan.ReferredToOffice,
            i.Plan.ReferralNotes,
            existingReferrals.Any(r => r.IntakeFormId == i.Id)))
            .ToList();

        ReferralVisitOption? chosen = null;
        if (!string.IsNullOrWhiteSpace(intakeFormId))
        {
            var rawTarget = client.Intakes.FirstOrDefault(i => i.Id == intakeFormId);
            if (rawTarget is null)
                return ServiceResult<ReferralPrefill>.Fail(ErrorCode.NotFound, "Selected intake visit does not belong to this client.");
            if (!rawTarget.IsCompleted && rawTarget.Status == IntakeWorkflowStatus.Draft)
                return ServiceResult<ReferralPrefill>.Fail(ErrorCode.InvalidState, "Complete or submit the selected intake visit before creating a formal referral.");
            chosen = options.FirstOrDefault(o => o.IntakeId == intakeFormId);
        }
        else
        {
            chosen = options.FirstOrDefault(o => !o.AlreadyReferred && o.HasOnwardReferral)
                  ?? options.FirstOrDefault(o => !o.AlreadyReferred)
                  ?? options.FirstOrDefault();
        }

        var suggestedDate = _clock.Today < client.RegisteredDate.Date ? client.RegisteredDate.Date : _clock.Today;
        var prefillOffice = chosen is { HasOnwardReferral: true } ? chosen.ReceivingOffice : "";
        var prefillNotes = chosen is { HasOnwardReferral: true } ? chosen.ReferralNotes : "";

        return ServiceResult<ReferralPrefill>.Ok(new ReferralPrefill(
            client.Id,
            Client.DisplayId(client.Id),
            client.FullName,
            client.Sector,
            client.Status,
            chosen?.IntakeId,
            prefillOffice,
            suggestedDate,
            prefillNotes,
            chosen?.PurposeOfAssistance ?? client.Concern,
            chosen?.RequestedAmount,
            options,
            client.Pcn));
    }

    public async Task<ServiceResult> CreateAsync(string clientId, string? receivingOffice, DateTime? referralDate, string? notes, string? intakeFormId = null)
    {
        var res = await CreateForVisitAsync(clientId, receivingOffice, referralDate, notes, intakeFormId);
        return res.Success ? ServiceResult.Ok() : res;
    }

    public async Task<ServiceResult<string>> CreateForVisitAsync(string clientId, string? receivingOffice, DateTime? referralDate, string? notes, string? intakeFormId = null)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var gateKey = (db.Database.GetConnectionString() ?? "", clientId);
        var gate = ReferralWriteGates.GetOrAdd(gateKey, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            return await CreateForVisitCoreAsync(db, clientId, receivingOffice, referralDate, notes, intakeFormId);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<ServiceResult<string>> CreateForVisitCoreAsync(UnaDbContext db, string clientId, string? receivingOffice, DateTime? referralDate, string? notes, string? intakeFormId)
    {
        var (actor, client, error) = await ClientService.LoadForFocalAsync(db, _access, clientId, includeChildren: true);
        if (error is not null) return ServiceResult<string>.From(error);

        if (client!.Status == CaseStatus.Closed)
            return ServiceResult<string>.Fail(ErrorCode.InvalidState, "Referrals cannot be created for a closed case.");

        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(receivingOffice)) errors.Add("Receiving office is required.");
        else if (receivingOffice.Trim().Length > 200) errors.Add("Receiving office must be 200 characters or fewer.");
        if (referralDate is null) errors.Add("Referral date is required.");
        else if (referralDate.Value.Date > _clock.Today) errors.Add("Referral date cannot be in the future.");
        else if (referralDate.Value.Date < client.RegisteredDate.Date) errors.Add("Referral date cannot be before the registration date.");
        if ((notes ?? "").Length > 2000) errors.Add("Referral notes must be 2000 characters or fewer.");
        if (errors.Count > 0) return ServiceResult<string>.Fail(ErrorCode.Validation, errors);

        if (client.Status == CaseStatus.PendingDocuments)
            return ServiceResult<string>.Fail(ErrorCode.InvalidState,
                $"A referral can only be created after required documents and intake are completed. This case is '{client.Status.Label()}'.");
        if (_config.RequireDocumentVerification && !DocumentVerification.AreAllRequiredComplete(client, _config))
            return ServiceResult<string>.Fail(ErrorCode.InvalidState,
                "All required documents must be verified complete before creating a referral.");

        var completedIntakes = client.Intakes
            .Where(i => i.IsCompleted || i.Status != IntakeWorkflowStatus.Draft)
            .OrderByDescending(i => i.Visit.VisitDate ?? i.SubmittedAt ?? i.UpdatedAt)
            .ThenByDescending(i => i.Id)
            .ToList();
        if (completedIntakes.Count == 0)
            return ServiceResult<string>.Fail(ErrorCode.InvalidState, "Complete the intake interview before creating a referral.");

        var existingReferrals = await db.Referrals.AsNoTracking()
            .Where(r => r.ClientId == client.Id)
            .ToListAsync();

        IntakeForm? targetIntake;
        if (!string.IsNullOrWhiteSpace(intakeFormId))
        {
            targetIntake = client.Intakes.FirstOrDefault(i => i.Id == intakeFormId);
            if (targetIntake is null)
                return ServiceResult<string>.Fail(ErrorCode.NotFound, "Selected intake visit does not belong to this client.");
            if (!targetIntake.IsCompleted && targetIntake.Status == IntakeWorkflowStatus.Draft)
                return ServiceResult<string>.Fail(ErrorCode.InvalidState, "Complete or submit the selected intake visit before creating its referral.");
        }
        else
        {
            targetIntake = completedIntakes.FirstOrDefault(i => existingReferrals.All(r => r.IntakeFormId != i.Id))
                        ?? completedIntakes.First();
        }

        if (existingReferrals.Any(r => r.IntakeFormId == targetIntake.Id))
            return ServiceResult<string>.Fail(ErrorCode.Conflict,
                $"A formal referral already exists for visit {targetIntake.IntakeCode}. Duplicate referrals for the same visit are blocked.");

        // Legacy compatibility: if only 1 visit exists and case already left ReadyForIntake with an existing unlinked referral, do not double-refer.
        if (completedIntakes.Count == 1 && client.Status != CaseStatus.ReadyForIntake && existingReferrals.Count > 0)
            return ServiceResult<string>.Fail(ErrorCode.Conflict,
                "A referral has already been recorded for this client's intake visit.");

        var cleanOffice = receivingOffice!.Trim();
        var cleanNotes = (notes ?? "").Trim();
        var refDate = referralDate!.Value.Date;
        if (targetIntake.Visit.VisitDate is { } visitDate && refDate < visitDate.Date)
            return ServiceResult<string>.Fail(ErrorCode.Validation,
                $"Referral date cannot be before the linked intake visit date ({visitDate:MM/dd/yyyy}).");
        var recentDup = existingReferrals.Any(r =>
            string.Equals(r.ReceivingOffice, cleanOffice, StringComparison.OrdinalIgnoreCase)
            && r.ReferralDate.Date == refDate
            && string.Equals(r.Notes, cleanNotes, StringComparison.Ordinal)
            && r.CreatedAt >= _clock.UtcNow.AddSeconds(-30));
        if (recentDup)
            return ServiceResult<string>.Fail(ErrorCode.Conflict, "This referral was just saved. Duplicate submission ignored.");

        await using var tx = await db.Database.BeginTransactionAsync();
        var referral = new Referral
        {
            ClientId = client.Id,
            IntakeFormId = targetIntake.Id,
            ReceivingOffice = cleanOffice,
            ReferralDate = refDate,
            Notes = cleanNotes,
            CreatedById = actor!.Id,
            CreatedByName = actor.Name,
            CreatedAt = _clock.UtcNow
        };
        db.Referrals.Add(referral);
        await db.SaveChangesAsync();

        var visitCode = string.IsNullOrWhiteSpace(targetIntake.IntakeCode) ? $"INT-{PrefixedIdRules.ExtractTrailingDigitsOrDefault(targetIntake.Id):0000}" : targetIntake.IntakeCode;
        AuditLog.Add(db, _clock, actor, AuditActions.ReferralCreated, "Referral", referral.Id,
            $"Referred {{client}} to {referral.ReceivingOffice} for visit {visitCode}.", client.Id, null, visitCode);

        if (client.Status == CaseStatus.ReadyForIntake)
        {
            CaseTransitions.Apply(db, _clock, actor, client, CaseStatus.Referred,
                $"Referral created for visit {visitCode}.", AuditActions.StatusTransition);
        }

        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return ServiceResult<string>.Ok(referral.Id);
    }

    public async Task<ServiceResult> UpdateAsync(string referralId, string? receivingOffice, DateTime? referralDate, string? notes)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var referral = await db.Referrals.FirstOrDefaultAsync(r => r.Id == referralId);
        if (referral is null)
            return ServiceResult.Fail(ErrorCode.NotFound, "Referral record not found.");

        var (actor, client, error) = await ClientService.LoadForFocalAsync(db, _access, referral.ClientId);
        if (error is not null) return error;

        if (client!.Status == CaseStatus.Closed)
            return ServiceResult.Fail(ErrorCode.InvalidState, "Referrals cannot be modified on a closed case.");

        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(receivingOffice)) errors.Add("Receiving office is required.");
        else if (receivingOffice.Trim().Length > 200) errors.Add("Receiving office must be 200 characters or fewer.");
        if (referralDate is null) errors.Add("Referral date is required.");
        else if (referralDate.Value.Date > _clock.Today) errors.Add("Referral date cannot be in the future.");
        else if (referralDate.Value.Date < client.RegisteredDate.Date) errors.Add("Referral date cannot be before the registration date.");
        if (referral.IntakeFormId is { Length: > 0 } linkedIntakeId)
        {
            var linkedVisit = await db.IntakeForms.AsNoTracking()
                .Where(i => i.Id == linkedIntakeId)
                .Select(i => i.Visit)
                .FirstOrDefaultAsync();
            if (linkedVisit?.VisitDate is { } visitDate && referralDate is { } rd && rd.Date < visitDate.Date)
                errors.Add($"Referral date cannot be before the linked intake visit date ({visitDate:MM/dd/yyyy}).");
        }
        if ((notes ?? "").Length > 2000) errors.Add("Referral notes must be 2000 characters or fewer.");
        if (errors.Count > 0) return ServiceResult.Fail(ErrorCode.Validation, errors);

        var prevOffice = referral.ReceivingOffice;
        var nextOffice = receivingOffice!.Trim();
        var nextDate = referralDate!.Value.Date;
        var nextNotes = (notes ?? "").Trim();

        referral.ReceivingOffice = nextOffice;
        referral.ReferralDate = nextDate;
        referral.Notes = nextNotes;

        AuditLog.Add(db, _clock, actor, AuditActions.ReferralUpdated, "Referral", referral.Id,
            $"Updated referral #{referral.Id} for {{client}} to {nextOffice}.", client.Id, prevOffice, nextOffice);
        await db.SaveChangesAsync();
        return ServiceResult.Ok();
    }
}
