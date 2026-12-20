using System.ComponentModel.DataAnnotations;
using System.Net;
using Emplyo.Application.Common.Interfaces;
using Emplyo.Infrastructure.Identity;
using Emplyo.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Emplyo.Web.Controllers;

public class LoginViewModel
{
    [Required, EmailAddress, StringLength(256)]
    [Display(Name = "Email address")]
    public string Email { get; set; } = string.Empty;

    [Required, StringLength(100), DataType(DataType.Password)]
    public string Password { get; set; } = string.Empty;

    [Display(Name = "Remember me")]
    public bool RememberMe { get; set; }

    public string? ReturnUrl { get; set; }
}

public class ForgotPasswordViewModel
{
    [Required, EmailAddress, StringLength(256)]
    [Display(Name = "Email address")]
    public string Email { get; set; } = string.Empty;
}

public class ResetPasswordViewModel
{
    [Required, EmailAddress, StringLength(256)]
    public string Email { get; set; } = string.Empty;

    [Required, StringLength(4096)]
    public string Token { get; set; } = string.Empty;

    [Required, StringLength(100, MinimumLength = 12), DataType(DataType.Password)]
    [Display(Name = "New password")]
    public string Password { get; set; } = string.Empty;

    [DataType(DataType.Password)]
    [Display(Name = "Confirm password")]
    [Compare(nameof(Password), ErrorMessage = "The passwords do not match.")]
    public string ConfirmPassword { get; set; } = string.Empty;
}

public class TwoFactorSetupViewModel
{
    public bool IsEnabled { get; set; }
    public bool HasAuthenticator { get; set; }
    public int RemainingRecoveryCodes { get; set; }
}

public class EnableTwoFactorViewModel
{
    [Required, StringLength(10)]
    [Display(Name = "Authenticator code")]
    public string Code { get; set; } = string.Empty;
}

public class RecoveryCodesViewModel
{
    public IReadOnlyList<string> Codes { get; set; } = Array.Empty<string>();
}

public class LoginTwoFactorViewModel
{
    [StringLength(10)]
    [Display(Name = "Authenticator code")]
    public string? Code { get; set; }

    [StringLength(64)]
    [Display(Name = "Recovery code")]
    public string? RecoveryCode { get; set; }

    public bool RememberMe { get; set; }
    public string? ReturnUrl { get; set; }
}

public class AccountController : Controller
{
    private const string InvalidResetLinkMessage =
        "This password reset link is invalid or has expired. Request a new link and try again.";

    private readonly SignInManager<ApplicationUser> _signInManager;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly IIdentityService _identity;
    private readonly IAppEmailSender _email;
    private readonly IEmailQueue _emailQueue;
    private readonly ILogger<AccountController> _logger;
    private readonly IConfiguration _configuration;
    private readonly IWebHostEnvironment _environment;

    public AccountController(
        SignInManager<ApplicationUser> signInManager,
        UserManager<ApplicationUser> userManager,
        IIdentityService identity,
        IAppEmailSender email,
        IEmailQueue emailQueue,
        ILogger<AccountController> logger,
        IConfiguration configuration,
        IWebHostEnvironment environment)
    {
        _signInManager = signInManager;
        _userManager = userManager;
        _identity = identity;
        _email = email;
        _emailQueue = emailQueue;
        _logger = logger;
        _configuration = configuration;
        _environment = environment;
    }

    [HttpGet]
    [AllowAnonymous]
    public IActionResult Login(string? returnUrl = null)
    {
        if (User.Identity?.IsAuthenticated == true)
            return RedirectToAction("Index", "Home");

        ViewData["Heading"] = "Welcome back";
        ViewData["Subheading"] = "Sign in to your Emplyo account";
        PopulateDemoAccounts();
        return View(new LoginViewModel { ReturnUrl = returnUrl });
    }

    [HttpPost]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Login(LoginViewModel model)
    {
        ViewData["Heading"] = "Welcome back";
        ViewData["Subheading"] = "Sign in to your Emplyo account";
        PopulateDemoAccounts();

        if (!ModelState.IsValid) return View(model);

        var result = await _signInManager.PasswordSignInAsync(model.Email, model.Password, model.RememberMe, lockoutOnFailure: true);

        if (result.RequiresTwoFactor)
        {
            return RedirectToAction(nameof(LoginWithTwoFactor), new { rememberMe = model.RememberMe, returnUrl = model.ReturnUrl });
        }

        if (result.Succeeded)
        {
            var user = await _userManager.FindByEmailAsync(model.Email);
            if (user is null || !user.IsActive)
            {
                await _signInManager.SignOutAsync();
                ModelState.AddModelError(string.Empty, "Invalid sign-in attempt. Check your email and password.");
                _logger.LogWarning("Sign-in rejected for an inactive or missing account.");
                return View(model);
            }

            await _identity.RecordLoginAsync(user.Id);
            _logger.LogInformation("Successful sign-in for {Email}.", model.Email);
            return RedirectToLocal(model.ReturnUrl);
        }

        ModelState.AddModelError(string.Empty, "Invalid sign-in attempt. Check your email and password.");
        if (result.IsLockedOut)
            _logger.LogWarning("Locked-out sign-in attempt for {Email}.", model.Email);
        else
            _logger.LogWarning("Failed sign-in attempt for {Email}.", model.Email);

        return View(model);
    }

    [HttpPost]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> DemoLogin(string? account, string? returnUrl = null)
    {
        if (!IsDemoModeEnabled) return NotFound();

        var demoAccount = DemoAccountCatalog.Find(account);
        if (demoAccount is null) return NotFound();

        // The demo password is server-side configuration; it is never rendered to the client.
        var result = await _signInManager.PasswordSignInAsync(
            demoAccount.Email, _configuration["Demo:Password"]!, isPersistent: false, lockoutOnFailure: false);

        if (result.Succeeded)
        {
            var user = await _userManager.FindByEmailAsync(demoAccount.Email);
            if (user is not null && user.IsActive)
            {
                await _identity.RecordLoginAsync(user.Id);
                _logger.LogInformation("Successful demo sign-in for {Email}.", demoAccount.Email);
                return RedirectToLocal(returnUrl);
            }

            await _signInManager.SignOutAsync();
        }

        _logger.LogWarning(
            "Demo sign-in failed for {Email}. Verify the demo data is seeded and Demo:Password matches the seed password.",
            demoAccount.Email);
        TempData["DemoError"] = "That demo account could not sign in. Make sure the demo data is seeded with the configured password.";
        return RedirectToAction(nameof(Login), new { returnUrl });
    }

    [HttpPost]
    [Authorize]
    public async Task<IActionResult> Logout()
    {
        await _signInManager.SignOutAsync();
        return RedirectToAction(nameof(Login));
    }

    [HttpGet]
    [AllowAnonymous]
    public IActionResult ForgotPassword()
    {
        ViewData["Heading"] = "Reset your password";
        ViewData["Subheading"] = "We will send reset instructions if the account exists";
        return View(new ForgotPasswordViewModel());
    }

    [HttpPost]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> ForgotPassword(ForgotPasswordViewModel model)
    {
        ViewData["Heading"] = "Reset your password";
        ViewData["Subheading"] = "We will send reset instructions if the account exists";

        if (!ModelState.IsValid) return View(model);

        var user = await _userManager.FindByEmailAsync(model.Email);
        if (user is not null && user.IsActive)
        {
            var token = await _userManager.GeneratePasswordResetTokenAsync(user);
            var link = BuildPasswordResetLink(user.Email!, token);
            if (link is not null)
            {
                var encodedLink = WebUtility.HtmlEncode(link);
                // The token is never logged. Delivery goes through the durable
                // outbox: the row is committed with the request and a background
                // processor retries with backoff if SMTP is unavailable.
                await _emailQueue.EnqueueAsync(user.Email!, "Reset your Emplyo password",
                    $"<p>Use the following link to reset your password:</p><p><a href=\"{encodedLink}\">Reset password</a></p>");
            }
            else if (_email.IsEnabled)
            {
                _logger.LogError(
                    "Password reset email was not sent because App:PublicBaseUrl is missing or invalid. " +
                    "Configure an absolute HTTPS base URL for this environment.");
            }
        }

        return RedirectToAction(nameof(ForgotPasswordConfirmation));
    }

    [HttpGet]
    [AllowAnonymous]
    public IActionResult ForgotPasswordConfirmation()
    {
        ViewData["Heading"] = "Check your inbox";
        ViewData["Subheading"] = "If an account exists, reset instructions have been sent";
        ViewData["EmailEnabled"] = _email.IsEnabled;
        return View();
    }

    [HttpGet]
    [AllowAnonymous]
    public IActionResult ResetPassword(string? email, string? token)
    {
        if (string.IsNullOrEmpty(email) || string.IsNullOrEmpty(token))
        {
            return RedirectToAction(nameof(Login));
        }

        ViewData["Heading"] = "Choose a new password";
        ViewData["Subheading"] = "Enter a strong password for your account";
        return View(new ResetPasswordViewModel { Email = email, Token = token });
    }

    [HttpPost]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> ResetPassword(ResetPasswordViewModel model)
    {
        ViewData["Heading"] = "Choose a new password";
        ViewData["Subheading"] = "Enter a strong password for your account";

        if (!ModelState.IsValid) return View(model);

        var user = await _userManager.FindByEmailAsync(model.Email);
        if (user is null)
        {
            ModelState.AddModelError(string.Empty, InvalidResetLinkMessage);
            return View(model);
        }

        var result = await _userManager.ResetPasswordAsync(user, model.Token, model.Password);
        if (result.Succeeded)
        {
            TempData["Success"] = "Your password has been reset. You can now sign in.";
            return RedirectToAction(nameof(Login));
        }

        var invalidLinkReported = false;
        foreach (var error in result.Errors)
        {
            if (error.Code == "InvalidToken")
            {
                if (invalidLinkReported) continue;
                ModelState.AddModelError(string.Empty, InvalidResetLinkMessage);
                invalidLinkReported = true;
            }
            else
            {
                ModelState.AddModelError(string.Empty, error.Description);
            }
        }

        return View(model);
    }

    [HttpGet]
    [AllowAnonymous]
    public IActionResult LoginWithTwoFactor(bool rememberMe = false, string? returnUrl = null)
    {
        ViewData["Heading"] = "Two-factor verification";
        ViewData["Subheading"] = "Enter the code from your authenticator app";
        return View(new LoginTwoFactorViewModel { RememberMe = rememberMe, ReturnUrl = returnUrl });
    }

    [HttpPost]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> LoginWithTwoFactor(LoginTwoFactorViewModel model)
    {
        ViewData["Heading"] = "Two-factor verification";
        ViewData["Subheading"] = "Enter the code from your authenticator app";

        if (!ModelState.IsValid) return View(model);

        var code = (model.Code ?? string.Empty).Trim().Replace(" ", string.Empty);
        if (code.Length == 0)
        {
            ModelState.AddModelError(nameof(model.Code), "Enter the authenticator code.");
            return View(model);
        }

        var twoFactorUser = await _signInManager.GetTwoFactorAuthenticationUserAsync();
        var result = await _signInManager.TwoFactorAuthenticatorSignInAsync(code, model.RememberMe, rememberClient: false);
        if (result.Succeeded)
        {
            if (twoFactorUser is not null && twoFactorUser.IsActive)
                await _identity.RecordLoginAsync(twoFactorUser.Id);
            _logger.LogInformation("Successful two-factor sign-in.");
            return RedirectToLocal(model.ReturnUrl);
        }

        if (result.IsLockedOut)
        {
            _logger.LogWarning("Locked-out two-factor sign-in attempt.");
            ModelState.AddModelError(string.Empty, "This account is temporarily locked. Try again later.");
        }
        else
        {
            ModelState.AddModelError(string.Empty, "Invalid authenticator code.");
        }
        return View(model);
    }

    [HttpPost]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> LoginWithRecoveryCode(LoginTwoFactorViewModel model)
    {
        ViewData["Heading"] = "Two-factor verification";
        ViewData["Subheading"] = "Enter a recovery code";

        if (string.IsNullOrWhiteSpace(model.RecoveryCode))
        {
            ModelState.AddModelError(nameof(model.RecoveryCode), "Enter a recovery code.");
            return View("LoginWithTwoFactor", model);
        }

        var twoFactorUser = await _signInManager.GetTwoFactorAuthenticationUserAsync();
        var result = await _signInManager.TwoFactorRecoveryCodeSignInAsync(model.RecoveryCode!.Trim());
        if (result.Succeeded)
        {
            if (twoFactorUser is not null && twoFactorUser.IsActive)
                await _identity.RecordLoginAsync(twoFactorUser.Id);
            _logger.LogInformation("Successful two-factor recovery-code sign-in.");
            return RedirectToLocal(model.ReturnUrl);
        }

        ModelState.AddModelError(string.Empty, "Invalid recovery code.");
        return View("LoginWithTwoFactor", model);
    }

    [HttpGet]
    [AllowAnonymous]
    public IActionResult AccessDenied()
    {
        ViewData["Title"] = "Access denied";
        return View();
    }

    [HttpGet]
    [Authorize]
    public async Task<IActionResult> TwoFactorSetup()
    {
        var user = await _userManager.GetUserAsync(User);
        if (user is null) return RedirectToAction(nameof(Login));

        ViewData["Title"] = "Two-factor authentication";

        var hasTokens = await _identity.CountRecoveryCodesAsync(user.Id);
        return View(new TwoFactorSetupViewModel
        {
            IsEnabled = await _userManager.GetTwoFactorEnabledAsync(user),
            HasAuthenticator = !string.IsNullOrWhiteSpace(await _userManager.GetAuthenticatorKeyAsync(user)),
            RemainingRecoveryCodes = hasTokens
        });
    }

    /// <summary>
    /// Starts authenticator enrollment: generates (or regenerates) the shared key,
    /// never enables two-factor yet, and returns the QR payload for the user's app.
    /// </summary>
    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> GenerateAuthenticatorKey()
    {
        var user = await _userManager.GetUserAsync(User);
        if (user is null) return RedirectToAction(nameof(Login));

        await _userManager.ResetAuthenticatorKeyAsync(user);
        var key = await _userManager.GetAuthenticatorKeyAsync(user);
        if (string.IsNullOrWhiteSpace(key))
        {
            TempData["Error"] = "The authenticator key could not be generated. Try again.";
            return RedirectToAction(nameof(TwoFactorSetup));
        }

        var email = System.Net.WebUtility.UrlEncode(user.Email);
        var issuer = System.Net.WebUtility.UrlEncode("Emplyo");
        return Json(new
        {
            secret = key,
            // The otpauth URI is the standard payload authenticator apps scan.
            otpauthUri = $"otpauth://totp/{issuer}:{email}?secret={key}&issuer={issuer}&digits=6"
        });
    }

    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> EnableTwoFactor(string code)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user is null) return RedirectToAction(nameof(Login));

        code = (code ?? string.Empty).Trim().Replace(" ", string.Empty);
        if (code.Length == 0)
        {
            TempData["Error"] = "Enter the six-digit code from your authenticator app.";
            return RedirectToAction(nameof(TwoFactorSetup));
        }

        var isValid = await _userManager.VerifyTwoFactorTokenAsync(user, _userManager.Options.Tokens.AuthenticatorTokenProvider, code);
        if (!isValid)
        {
            TempData["Error"] = "That code was not valid. Check your authenticator app and try again.";
            return RedirectToAction(nameof(TwoFactorSetup));
        }

        await _userManager.SetTwoFactorEnabledAsync(user, true);
        var recoveryCodes = await _userManager.GenerateNewTwoFactorRecoveryCodesAsync(user, 10);
        await _identity.RefreshSecurityStampAsync(user.Id);

        TempData["Success"] = "Two-factor authentication is now enabled for your account.";
        return View("RecoveryCodes", new RecoveryCodesViewModel { Codes = recoveryCodes?.ToList() ?? new List<string>() });
    }

    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DisableTwoFactor()
    {
        var user = await _userManager.GetUserAsync(User);
        if (user is null) return RedirectToAction(nameof(Login));

        // The last active administrator/HR user cannot leave the privileged surface
        // without MFA; keep the floor at one MFA-capable privileged account.
        if (await IsLastPrivilegedMfaUserAsync(user))
        {
            TempData["Error"] = "You are the only privileged user with two-factor enabled. Enable it for another administrator or HR manager before disabling yours.";
            return RedirectToAction(nameof(TwoFactorSetup));
        }

        await _userManager.SetTwoFactorEnabledAsync(user, false);
        await _identity.RefreshSecurityStampAsync(user.Id);
        TempData["Success"] = "Two-factor authentication has been disabled for your account.";
        return RedirectToAction(nameof(TwoFactorSetup));
    }

    private async Task<bool> IsLastPrivilegedMfaUserAsync(ApplicationUser user)
    {
        var roles = await _userManager.GetRolesAsync(user);
        if (!roles.Contains(Domain.Authorization.AppRoles.Administrator)
            && !roles.Contains(Domain.Authorization.AppRoles.HrManager))
            return false;

        // Users store a security-stamp-updated TwoFactor flag; Identity keeps the
        // authoritative list in the user record. If this user is the last enabled
        // privileged one, refuse.
        var privileged = new[]
        {
            Domain.Authorization.AppRoles.Administrator,
            Domain.Authorization.AppRoles.HrManager
        };
        foreach (var role in privileged)
        {
            var usersInRole = await _userManager.GetUsersInRoleAsync(role);
            foreach (var candidate in usersInRole)
            {
                if (candidate.Id == user.Id) continue;
                if (candidate.TwoFactorEnabled && candidate.IsActive) return false;
            }
        }
        return true;
    }

    private bool IsDemoModeEnabled =>
        _configuration.GetValue<bool>("Demo:Enabled") &&
        !string.IsNullOrWhiteSpace(_configuration["Demo:Password"]);

    private void PopulateDemoAccounts()
    {
        ViewData["DemoAccounts"] = IsDemoModeEnabled
            ? DemoAccountCatalog.All
            : Array.Empty<DemoAccount>();
    }

    /// <summary>
    /// Builds the password-reset URL from an explicitly configured public base URL.
    /// In non-development environments the request Host header is never trusted, which
    /// prevents an attacker from poisoning the reset link sent to a victim.
    /// </summary>
    private string? BuildPasswordResetLink(string email, string token)
    {
        var action = Url.Action(nameof(ResetPassword), "Account", new { email, token });
        if (string.IsNullOrEmpty(action)) return null;

        var configured = _configuration["App:PublicBaseUrl"];
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var candidate = configured.Trim().TrimEnd('/') + "/";
            if (!Uri.TryCreate(candidate, UriKind.Absolute, out var baseUri) ||
                (baseUri.Scheme != Uri.UriSchemeHttps && baseUri.Scheme != Uri.UriSchemeHttp) ||
                baseUri.UserInfo.Length > 0 ||
                !string.IsNullOrEmpty(baseUri.Query) ||
                !string.IsNullOrEmpty(baseUri.Fragment))
            {
                return null;
            }

            if (!_environment.IsDevelopment() && baseUri.Scheme != Uri.UriSchemeHttps)
                return null;

            return new Uri(baseUri, action.TrimStart('/')).AbsoluteUri;
        }

        return _environment.IsDevelopment()
            ? $"{Request.Scheme}://{Request.Host}{action}"
            : null;
    }

    private IActionResult RedirectToLocal(string? returnUrl)
        => !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl)
            ? Redirect(returnUrl)
            : RedirectToAction("Index", "Home");
}
