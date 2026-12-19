namespace UNAFinal.Core.Domain;

/// <summary>Canonical fixed primary keys for the dedicated dbo.Roles table.</summary>
public static class RoleIds
{
    public const string Administrator = "R00001";
    public const string FocalPerson = "R00002";
}

/// <summary>Canonical role metadata shared by dbo.Roles, EF Core seeding, and authorization checks.</summary>
public static class RoleCatalog
{
    public static readonly IReadOnlyList<(string RoleId, string RoleName, string Description)> SeedRoles =
    [
        (RoleIds.Administrator, "Administrator",
         "System administrator overseeing user management, intake review, consolidated reporting, decision support analytics, and audit oversight."),
        (RoleIds.FocalPerson, "Focal Person",
         "CBSS focal person assigned to a DSWD target sector managing client intake, document verification, case monitoring, referrals, and accomplishment reports.")
    ];

    public static string ToRoleId(UserRole role) => role switch
    {
        UserRole.Administrator => RoleIds.Administrator,
        UserRole.FocalPerson => RoleIds.FocalPerson,
        _ => throw new ArgumentOutOfRangeException(nameof(role), $"Unsupported application role '{role}'.")
    };

    public static UserRole ToEnum(string? roleId) => roleId switch
    {
        RoleIds.Administrator => UserRole.Administrator,
        RoleIds.FocalPerson => UserRole.FocalPerson,
        _ => throw new InvalidOperationException($"Unrecognized RoleId '{roleId}'. Expected R00001 (Administrator) or R00002 (Focal Person).")
    };

    public static string RoleNameFor(string? roleId) => roleId switch
    {
        RoleIds.Administrator => "Administrator",
        RoleIds.FocalPerson => "Focal Person",
        _ => "Unknown"
    };

    public static bool IsValidRoleId(string? roleId) =>
        string.Equals(roleId, RoleIds.Administrator, StringComparison.Ordinal) ||
        string.Equals(roleId, RoleIds.FocalPerson, StringComparison.Ordinal);

    public static bool TryMapLegacyRoleValue(string? legacyRole, out string roleId)
    {
        var normalized = (legacyRole ?? "").Trim();
        if (string.Equals(normalized, "Administrator", StringComparison.OrdinalIgnoreCase))
        {
            roleId = RoleIds.Administrator;
            return true;
        }
        if (string.Equals(normalized, "FocalPerson", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(normalized, "Focal Person", StringComparison.OrdinalIgnoreCase))
        {
            roleId = RoleIds.FocalPerson;
            return true;
        }

        roleId = "";
        return false;
    }
}
