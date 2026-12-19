namespace UNAFinal.Core.Services;

public sealed record NavItem(string Title, string Href, string Icon);

/// <summary>Role-specific navigation and route access rules (shared by the shell and the route guard).</summary>
public static class Navigation
{
    public static readonly IReadOnlyList<NavItem> Focal = new[]
    {
        new NavItem("Dashboard", "/focal", "dashboard"),
        new NavItem("New Client", "/focal/new-client", "person-plus"),
        new NavItem("New Intake", "/focal/intake", "clipboard-plus"),
        new NavItem("Case Monitoring", "/focal/cases", "folder"),
        new NavItem("Accomplishment Report", "/focal/report", "clipboard-check"),
    };

    public static readonly IReadOnlyList<NavItem> Admin = new[]
    {
        new NavItem("Admin Dashboard", "/admin", "dashboard"),
        new NavItem("User Management", "/admin/users", "people"),
        new NavItem("All Clients", "/admin/clients", "folder"),
        new NavItem("Intake Review", "/admin/intake-review", "clipboard-check"),
        new NavItem("Consolidated Reports", "/admin/reports", "clipboard-data"),
        new NavItem("Decision Support", "/admin/decision-support", "graph-up"),
        new NavItem("Audit Trail", "/admin/audit", "journal-text"),
    };

    public static IReadOnlyList<NavItem> ItemsFor(Domain.UserRole role) =>
        role == Domain.UserRole.Administrator ? Admin : Focal;

    private static string Normalize(string path)
    {
        var p = (path ?? "").Trim().Split('?', '#')[0];
        if (!p.StartsWith('/')) p = "/" + p;
        return p.Length > 1 ? p.TrimEnd('/') : p;
    }

    /// <summary>True when a role may open a route. Everything outside the role's area is denied.</summary>
    public static bool CanAccess(Domain.UserRole role, string path)
    {
        var p = Normalize(path);
        var area = role == Domain.UserRole.Administrator ? "/admin" : "/focal";
        return p == area || p.StartsWith(area + "/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The nav item that should be highlighted for a path (history keeps Accomplishment Report active).</summary>
    public static NavItem? ActiveItem(Domain.UserRole role, string path)
    {
        var p = Normalize(path);
        if (role == Domain.UserRole.Administrator
            && (p.Equals("/admin/assign", StringComparison.OrdinalIgnoreCase)
                || p.StartsWith("/admin/assign/", StringComparison.OrdinalIgnoreCase)))
        {
            p = "/admin/users";
        }
        return ItemsFor(role)
            .Where(i => p.Equals(i.Href, StringComparison.OrdinalIgnoreCase) || p.StartsWith(i.Href + "/", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(i => i.Href.Length).FirstOrDefault();
    }
}
