using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Emplyo.Application.Common.Interfaces;
using Emplyo.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Emplyo.IntegrationTests;

[Collection("integration")]
public class MfaFlowTests
{
    private readonly EmplyoWebAppFactory _factory;

    public MfaFlowTests(EmplyoWebAppFactory factory)
    {
        _factory = factory;
        _factory.InitializeDatabaseAsync().GetAwaiter().GetResult();
    }

    [Fact]
    public async Task User_can_enroll_login_with_totp_and_recovery_code_then_disable_mfa()
    {
        var email = $"mfa-{Guid.NewGuid():N}@emplyo.test";
        string userId;
        using (var scope = _factory.Services.CreateScope())
        {
            var identity = scope.ServiceProvider.GetRequiredService<IIdentityService>();
            var created = await identity.CreateUserAsync(email, "MFA Test User", "Mfa!Pass2026!", new[] { "Employee" }, null);
            Assert.True(created.Succeeded, string.Join("; ", created.Errors));
            userId = created.UserId!;
        }

        try
        {
            var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
            var login = await LoginHelper.LoginAsync(client, email, "Mfa!Pass2026!");
            Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);

            // Enrollment page and key generation.
            var setup = await client.GetAsync("/Account/TwoFactorSetup");
            Assert.Equal(HttpStatusCode.OK, setup.StatusCode);
            var setupHtml = await setup.Content.ReadAsStringAsync();
            Assert.Contains("Two-factor authentication", setupHtml);
            var token = await Antiforgery.GetTokenAsync(client, "/Account/TwoFactorSetup");
            var generated = await client.PostAsync("/Account/GenerateAuthenticatorKey",
                new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));
            Assert.Equal(HttpStatusCode.OK, generated.StatusCode);
            using var json = JsonDocument.Parse(await generated.Content.ReadAsStringAsync());
            var secret = json.RootElement.GetProperty("secret").GetString();
            Assert.False(string.IsNullOrWhiteSpace(secret));
            Assert.StartsWith("otpauth://totp/", json.RootElement.GetProperty("otpauthUri").GetString());

            // Blank and wrong codes are rejected without enabling MFA.
            token = await Antiforgery.GetTokenAsync(client, "/Account/TwoFactorSetup");
            var blank = await client.PostAsync("/Account/EnableTwoFactor",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["code"] = "",
                    ["__RequestVerificationToken"] = token
                }));
            Assert.Equal(HttpStatusCode.Redirect, blank.StatusCode);
            Assert.Equal("/Account/TwoFactorSetup", blank.Headers.Location!.OriginalString);

            token = await Antiforgery.GetTokenAsync(client, "/Account/TwoFactorSetup");
            var wrong = await client.PostAsync("/Account/EnableTwoFactor",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["code"] = "000000",
                    ["__RequestVerificationToken"] = token
                }));
            Assert.Equal(HttpStatusCode.Redirect, wrong.StatusCode);
            Assert.Equal("/Account/TwoFactorSetup", wrong.Headers.Location!.OriginalString);

            // A valid TOTP enables MFA and returns recovery codes.
            await WaitForFreshTotpWindowAsync();
            token = await Antiforgery.GetTokenAsync(client, "/Account/TwoFactorSetup");
            var enable = await client.PostAsync("/Account/EnableTwoFactor",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["code"] = ComputeTotp(secret!),
                    ["__RequestVerificationToken"] = token
                }));
            Assert.Equal(HttpStatusCode.OK, enable.StatusCode);
            var enableHtml = await enable.Content.ReadAsStringAsync();
            Assert.Contains("Recovery codes", enableHtml);
            var recoveryCodes = Regex.Matches(enableHtml, "<li><code>([^<]+)</code></li>")
                .Select(m => WebUtility.HtmlDecode(m.Groups[1].Value))
                .ToList();
            Assert.Equal(10, recoveryCodes.Count);

            var enabledSetup = await client.GetAsync("/Account/TwoFactorSetup");
            Assert.Contains("Enabled", await enabledSetup.Content.ReadAsStringAsync());

            // Next sign-in requires the second factor.
            var secondClient = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
            var passwordLogin = await LoginHelper.LoginAsync(secondClient, email, "Mfa!Pass2026!");
            Assert.Equal(HttpStatusCode.Redirect, passwordLogin.StatusCode);
            Assert.StartsWith("/Account/LoginWithTwoFactor", passwordLogin.Headers.Location!.OriginalString);

            var challenge = await secondClient.GetAsync("/Account/LoginWithTwoFactor");
            Assert.Equal(HttpStatusCode.OK, challenge.StatusCode);

            token = await Antiforgery.GetTokenAsync(secondClient, "/Account/LoginWithTwoFactor");
            var badCode = await secondClient.PostAsync("/Account/LoginWithTwoFactor",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["Code"] = "999999",
                    ["__RequestVerificationToken"] = token
                }));
            Assert.Equal(HttpStatusCode.OK, badCode.StatusCode);
            Assert.Contains("Invalid authenticator code", await badCode.Content.ReadAsStringAsync());

            await WaitForFreshTotpWindowAsync();
            token = await Antiforgery.GetTokenAsync(secondClient, "/Account/LoginWithTwoFactor");
            var goodCode = await secondClient.PostAsync("/Account/LoginWithTwoFactor",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["Code"] = ComputeTotp(secret!),
                    ["__RequestVerificationToken"] = token
                }));
            Assert.Equal(HttpStatusCode.Redirect, goodCode.StatusCode);
            Assert.Equal("/", goodCode.Headers.Location!.OriginalString);

            // Recovery-code sign-in path, including validation failures.
            var recoveryClient = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
            await LoginHelper.LoginAsync(recoveryClient, email, "Mfa!Pass2026!");
            token = await Antiforgery.GetTokenAsync(recoveryClient, "/Account/LoginWithTwoFactor");

            var blankRecovery = await recoveryClient.PostAsync("/Account/LoginWithRecoveryCode",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["RecoveryCode"] = "",
                    ["__RequestVerificationToken"] = token
                }));
            Assert.Equal(HttpStatusCode.OK, blankRecovery.StatusCode);
            Assert.Contains("Enter a recovery code", await blankRecovery.Content.ReadAsStringAsync());

            var wrongRecovery = await recoveryClient.PostAsync("/Account/LoginWithRecoveryCode",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["RecoveryCode"] = "XXXX-XXXX",
                    ["__RequestVerificationToken"] = token
                }));
            Assert.Equal(HttpStatusCode.OK, wrongRecovery.StatusCode);
            Assert.Contains("Invalid recovery code", await wrongRecovery.Content.ReadAsStringAsync());

            var recovery = await recoveryClient.PostAsync("/Account/LoginWithRecoveryCode",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["RecoveryCode"] = recoveryCodes[0],
                    ["__RequestVerificationToken"] = token
                }));
            Assert.Equal(HttpStatusCode.Redirect, recovery.StatusCode);
            Assert.Equal("/", recovery.Headers.Location!.OriginalString);

            // Non-privileged users can disable their own MFA.
            var setupToken = await Antiforgery.GetTokenAsync(recoveryClient, "/Account/TwoFactorSetup");
            var disable = await recoveryClient.PostAsync("/Account/DisableTwoFactor",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["__RequestVerificationToken"] = setupToken
                }));
            Assert.Equal(HttpStatusCode.Redirect, disable.StatusCode);

            var afterDisable = await recoveryClient.GetAsync("/Account/TwoFactorSetup");
            Assert.Contains("Not enabled", await afterDisable.Content.ReadAsStringAsync());
        }
        finally
        {
            using var scope = _factory.Services.CreateScope();
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = await userManager.FindByIdAsync(userId);
            if (user is not null) await userManager.DeleteAsync(user);
        }
    }

    private static async Task WaitForFreshTotpWindowAsync()
    {
        while (DateTimeOffset.UtcNow.ToUnixTimeSeconds() % 30 >= 27)
            await Task.Delay(1000);
    }

    private static string ComputeTotp(string base32Secret)
    {
        var key = Base32Decode(base32Secret);
        var counter = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30;
        Span<byte> counterBytes = stackalloc byte[8];
        for (var i = 7; i >= 0; i--)
        {
            counterBytes[i] = (byte)(counter & 0xFF);
            counter >>= 8;
        }
        using var hmac = new HMACSHA1(key);
        var hash = hmac.ComputeHash(counterBytes.ToArray());
        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24)
                     | ((hash[offset + 1] & 0xFF) << 16)
                     | ((hash[offset + 2] & 0xFF) << 8)
                     | (hash[offset + 3] & 0xFF);
        return (binary % 1_000_000).ToString("D6");
    }

    private static byte[] Base32Decode(string input)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var cleaned = input.Trim().TrimEnd('=').Replace(" ", string.Empty).ToUpperInvariant();
        var bytes = new List<byte>();
        var buffer = 0;
        var bitsLeft = 0;
        foreach (var c in cleaned)
        {
            var value = alphabet.IndexOf(c);
            if (value < 0) continue;
            buffer = (buffer << 5) | value;
            bitsLeft += 5;
            if (bitsLeft >= 8)
            {
                bitsLeft -= 8;
                bytes.Add((byte)(buffer >> bitsLeft));
                buffer &= (1 << bitsLeft) - 1;
            }
        }
        return bytes.ToArray();
    }
}
