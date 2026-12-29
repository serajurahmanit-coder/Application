namespace Application.Identity.Models;

public sealed record RolePermission(string Role, string Permission, string Description);

public static class RolePermissions
{
    public const string SuperAdmin = "Super Admin";
    public const string Admin = "Admin";
    public const string RolePattern = "^(Super Admin|Admin|Manager|Support|Accountant|User)$";

    public static IReadOnlyList<RolePermission> Catalog { get; } = Array.AsReadOnly<RolePermission>([
        new(SuperAdmin, "FullAccess", "Full access"),
        new(Admin, "ManageUsers", "Manage users"),
        new("Manager", "ManageCustomers", "Manage customers"),
        new("Support", "HandleTickets", "Handle tickets"),
        new("Accountant", "PaymentsReports", "Payments & Reports"),
        new("User", "GeneralUser", "General user")
    ]);

    public static bool CanManageUsers(IReadOnlyList<string>? roles) =>
        roles?.Any(role => role is SuperAdmin or Admin) == true;

    public static IReadOnlyList<string> ForRoles(IReadOnlyList<string> roles) =>
        Catalog.Where(item => roles.Contains(item.Role, StringComparer.Ordinal))
            .Select(item => item.Permission).ToArray();
}
