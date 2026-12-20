using Emplyo.Infrastructure.Identity;
using Emplyo.Web.Authorization;
using Microsoft.AspNetCore.Identity;

namespace Emplyo.Web.Security;

/// <summary>
/// Optional organization policy (enabled with <c>Security:RequireMfaForPrivileged</c>):
/// administrators and HR managers must enroll in two-factor authentication before
/// using the rest of the application. Disabled by default so existing deployments
/// and tests keep working until an administrator opts in.
/// </summary>
public class MfaEnforcementMiddleware
{
    private readonly RequestDelegate _next;
    private readonly IConfiguration _configuration;

    public MfaEnforcementMiddleware(RequestDelegate next, IConfiguration configuration)
    {
        _next = next;
        _configuration = configuration;
    }

    public async Task InvokeAsync(HttpContext context, UserManager<ApplicationUser> userManager)
    {
        if (!_configuration.GetValue<bool>("Security:RequireMfaForPrivileged")
            || context.User.Identity?.IsAuthenticated != true
            || !(context.User.IsInRole(Roles.Administrator) || context.User.IsInRole(Roles.HrManager)))
        {
            await _next(context);
            return;
        }

        var path = context.Request.Path;
        var allowed = path.StartsWithSegments("/Account/TwoFactorSetup")
            || path.StartsWithSegments("/Account/Logout")
            || path.StartsWithSegments("/Account/Login")
            || path.StartsWithSegments("/health")
            || path.StartsWithSegments("/lib")
            || path.StartsWithSegments("/css")
            || path.StartsWithSegments("/js")
            || path.StartsWithSegments("/img");

        if (allowed)
        {
            await _next(context);
            return;
        }

        var user = await userManager.GetUserAsync(context.User);
        var mfaEnrolled = user is not null && await userManager.GetTwoFactorEnabledAsync(user);
        if (!mfaEnrolled)
        {
            context.Response.Redirect("/Account/TwoFactorSetup");
            return;
        }

        await _next(context);
    }
}

public static class MfaEnforcementExtensions
{
    public static IApplicationBuilder UseMfaEnforcement(this IApplicationBuilder app)
        => app.UseMiddleware<MfaEnforcementMiddleware>();
}
