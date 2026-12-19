using UNAFinal.Core.Domain;
using UNAFinal.Core.Services;

namespace UNAFinal.Services;

public sealed record BreadcrumbItem(string Label, string? Href);

/// <summary>Maintains role-aware breadcrumbs (including masked client names for Administrators).</summary>
public sealed class BreadcrumbService
{
    public IReadOnlyList<BreadcrumbItem> Items { get; private set; } = Array.Empty<BreadcrumbItem>();
    public event Action? Changed;

    public void Set(params BreadcrumbItem[] items)
    {
        Items = items;
        Changed?.Invoke();
    }

    public void SetForRole(UserRole role, params BreadcrumbItem[] tail)
    {
        var home = role == UserRole.Administrator
            ? new BreadcrumbItem("Admin Dashboard", "/admin")
            : new BreadcrumbItem("Dashboard", "/focal");

        if (tail.Length == 0)
        {
            Set(new BreadcrumbItem(home.Label, null));
            return;
        }

        var list = new List<BreadcrumbItem> { home };
        list.AddRange(tail);
        Set(list.ToArray());
    }
}
