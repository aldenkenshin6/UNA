using Microsoft.EntityFrameworkCore;
using UNAFinal.Core.Common;
using UNAFinal.Core.Data;
using UNAFinal.Core.Domain;

namespace UNAFinal.Core.Services;

public sealed record UserContext(
    string Id,
    string Name,
    string Email,
    UserRole Role,
    string? Sector,
    string Position,
    string StaffId = "",
    string Username = "",
    bool RequiresPasswordChange = false,
    int SessionVersion = 1,
    string RoleId = "",
    string RoleName = "")
{
    public static UserContext From(User user)
    {
        var roleId = string.IsNullOrWhiteSpace(user.RoleId) ? RoleCatalog.ToRoleId(user.Role) : user.RoleId;
        var roleName = user.RoleNavigation?.RoleName ?? RoleCatalog.RoleNameFor(roleId);
        return new(
            user.Id,
            user.Name,
            user.Email,
            RoleCatalog.ToEnum(roleId),
            user.Sector,
            user.Position,
            user.StaffId,
            user.Username,
            user.RequiresPasswordChange,
            user.SessionVersion,
            roleId,
            roleName);
    }
}

public interface ISessionContext
{
    UserContext? CurrentUser { get; }
    bool IsAuthenticated { get; }
    string? SelectedClientId { get; set; }
    string? SelectedReportPeriod { get; set; }
    string? SelectedReportId { get; set; }
    event Action? Changed;
    void SignIn(UserContext user);
    void Refresh(UserContext user);
    void SignOut();
    void NotifyChanged();
}

public sealed class SessionContext : ISessionContext
{
    public UserContext? CurrentUser { get; private set; }
    public bool IsAuthenticated => CurrentUser is not null;
    public string? SelectedClientId { get; set; }
    public string? SelectedReportPeriod { get; set; }
    public string? SelectedReportId { get; set; }
    public event Action? Changed;

    public void SignIn(UserContext user)
    {
        CurrentUser = user;
        SelectedClientId = null; SelectedReportPeriod = null; SelectedReportId = null;
        Changed?.Invoke();
    }

    public void Refresh(UserContext user)
    {
        CurrentUser = user;
        Changed?.Invoke();
    }

    public void SignOut()
    {
        CurrentUser = null;
        SelectedClientId = null; SelectedReportPeriod = null; SelectedReportId = null;
        Changed?.Invoke();
    }

    public void NotifyChanged() => Changed?.Invoke();
}

public sealed class AccessService
{
    private readonly ISessionContext _session;
    public AccessService(ISessionContext session) => _session = session;

    public ISessionContext Session => _session;

    public async Task<User?> ActorAsync(UnaDbContext db, bool allowPendingPasswordChange = false)
    {
        var cur = _session.CurrentUser;
        if (cur is null) return null;
        var user = await db.Users
            .Include(u => u.RoleNavigation)
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == cur.Id);
        if (user is not { IsActive: true }
            || user.SessionVersion != cur.SessionVersion
            || user.RoleNavigation is null
            || !RoleCatalog.IsValidRoleId(user.RoleId))
        {
            _session.SignOut();
            return null;
        }

        if (!string.Equals(cur.Sector, user.Sector, StringComparison.Ordinal)
            || !string.Equals(cur.Name, user.Name, StringComparison.Ordinal)
            || !string.Equals(cur.Email, user.Email, StringComparison.Ordinal)
            || !string.Equals(cur.Position, user.Position, StringComparison.Ordinal)
            || !string.Equals(cur.StaffId, user.StaffId, StringComparison.Ordinal)
            || !string.Equals(cur.Username, user.Username, StringComparison.Ordinal)
            || !string.Equals(cur.RoleId, user.RoleId, StringComparison.Ordinal)
            || cur.RequiresPasswordChange != user.RequiresPasswordChange)
        {
            _session.Refresh(UserContext.From(user));
        }

        if (!allowPendingPasswordChange && user.RequiresPasswordChange)
            return null;

        return user;
    }

    public async Task<(User? Actor, ServiceResult? Error)> AuthorizeAsync(UnaDbContext db, UserRole? requiredRole = null, bool allowPendingPasswordChange = false)
    {
        var cur = _session.CurrentUser;
        if (cur is null) return (null, NotSignedIn());
        var user = await ActorAsync(db, allowPendingPasswordChange: true);
        if (user is null) return (null, NotSignedIn());
        if (!allowPendingPasswordChange && user.RequiresPasswordChange)
            return (null, PasswordChangeRequired());
        if (requiredRole is { } r && user.Role != r)
            return (user, r == UserRole.Administrator ? AdminOnly() : FocalOnly());
        return (user, null);
    }

    public ServiceResult MissingActorError() =>
        _session.CurrentUser?.RequiresPasswordChange == true ? PasswordChangeRequired() : NotSignedIn();

    public static IQueryable<Client> Scope(IQueryable<Client> clients, User actor)
    {
        if (actor.Role == UserRole.Administrator) return clients;
        var id = actor.Id;
        var sector = actor.Sector;
        return sector is null
            ? clients.Where(c => c.AssignedFocalPersonId == id)
            : clients.Where(c => c.AssignedFocalPersonId == id || c.Sector == sector);
    }

    public static string DisplayName(User actor, string fullName) =>
        actor.Role == UserRole.Administrator ? NameMasker.Mask(fullName) : fullName;

    public static ServiceResult NotSignedIn() =>
        ServiceResult.Fail(ErrorCode.Forbidden, "You must be signed in.");

    public static ServiceResult PasswordChangeRequired() =>
        ServiceResult.Fail(ErrorCode.Forbidden, "You must change your temporary password before accessing UNA modules.");

    public static ServiceResult FocalOnly() =>
        ServiceResult.Fail(ErrorCode.Forbidden, "Only a Focal Person can perform this action.");

    public static ServiceResult AdminOnly() =>
        ServiceResult.Fail(ErrorCode.Forbidden, "Only an Administrator can perform this action.");

    public static ServiceResult ClientForbidden() =>
        ServiceResult.Fail(ErrorCode.Forbidden, "You are not authorized to access this client.");
}

internal static class AuditLog
{
    public static void Add(UnaDbContext db, IClock clock, User? actor, string action, string entityType,
        object? entityId, string description, string? clientId = null, string? previous = null, string? next = null)
    {
        var roleLabel = actor is null
            ? "Unknown"
            : (actor.RoleNavigation?.RoleName ?? RoleCatalog.RoleNameFor(actor.RoleId));
        db.AuditEntries.Add(new AuditEntry
        {
            Timestamp = clock.UtcNow,
            UserId = actor?.Id,
            UserName = actor?.Name ?? "Anonymous",
            Role = roleLabel,
            Action = action,
            EntityType = entityType,
            EntityId = entityId?.ToString() ?? "",
            Description = description,
            ClientId = clientId,
            PreviousState = previous,
            NewState = next
        });
    }
}
