namespace Emplyo.Domain.Authorization;

/// <summary>
/// Canonical application role names shared by every layer. The web layer
/// re-exports these through <c>Emplyo.Web.Authorization.Roles</c> for policies
/// and views.
/// </summary>
public static class AppRoles
{
    public const string Administrator = "Administrator";
    public const string HrManager = "HRManager";
    public const string Employee = "Employee";
}
