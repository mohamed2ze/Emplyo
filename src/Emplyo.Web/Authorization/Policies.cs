namespace Emplyo.Web.Authorization;

public static class Policies
{
    public const string Administrator = "RequireAdministrator";
    public const string HrManager = "RequireHrManager";
    public const string HrOrAdmin = "RequireHrOrAdmin";
    public const string Authenticated = "RequireAuthenticated";

    /// <summary>
    /// Requires the claim Identity issues when two-factor sign-in is active
    /// (ammf = "amr":"mfa"). Applied to privileged staff pages so administrators
    /// and HR managers must have signed in with MFA to manage other users' data.
    /// </summary>
    public const string RequireMfa = "RequireMfa";

    public const string MfaClaimType = "http://schemas.microsoft.com/claims/authnmethodsreferences";
}
