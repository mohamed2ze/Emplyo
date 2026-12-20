using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using Xunit;

namespace Emplyo.E2ETests;

/// <summary>
/// WCAG 2.1 AA checks driven by the vendored axe-core bundle. Every page is
/// scanned with the playwright-driven browser against the running app.
/// </summary>
[Collection("e2e")]
public class AccessibilityTests
{
    private readonly EmplyoE2EFixture _fixture;

    public AccessibilityTests(EmplyoE2EFixture fixture) => _fixture = fixture;

    public static IEnumerable<object[]> Pages()
    {
        yield return new object[] { "login", "/Account/Login", string.Empty };
        yield return new object[] { "employee-dashboard", "/", "employee@emplyo.local" };
        yield return new object[] { "leave-create", "/Leave/Create", "employee@emplyo.local" };
        yield return new object[] { "employee-directory", "/Employees", "hr@emplyo.local" };
    }

    [Theory]
    [MemberData(nameof(Pages))]
    public async Task Page_has_no_wcag_2_1_aa_violations(string name, string path, string email)
    {
        await using var context = await _fixture.Browser.NewContextAsync();
        var axePath = Path.Combine(AppContext.BaseDirectory, "Assets", "axe.min.js");
        Assert.True(File.Exists(axePath), $"Missing axe-core bundle at {axePath}");
        var axeSource = await File.ReadAllTextAsync(axePath);
        // The app ships a strict script-src 'self' CSP; serve axe from the
        // page origin via request interception rather than injecting inline JS.
        await context.RouteAsync("**/__axe.min.js", route => route.FulfillAsync(new RouteFulfillOptions
        {
            Status = 200,
            ContentType = "application/javascript",
            Body = axeSource
        }));
        var page = await context.NewPageAsync();
        if (email.Length > 0) await LoginAsync(page, email, EmplyoE2EFixture.SeedPassword);
        await page.GotoAsync($"{_fixture.BaseUrl}{path}");
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);

        await page.AddScriptTagAsync(new PageAddScriptTagOptions { Url = $"{_fixture.BaseUrl}/__axe.min.js" });

        var results = await page.EvaluateAsync<JsonElement>(@"async () => {
            return await window.axe.run(document, {
                runOnly: { type: 'tag', values: ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa'] },
                resultTypes: ['violations']
            });
        }");

        var violations = new List<string>();
        foreach (var violation in results.GetProperty("violations").EnumerateArray())
        {
            var id = violation.GetProperty("id").GetString();
            var impact = violation.GetProperty("impact").GetString();
            var help = violation.GetProperty("help").GetString();
            var targets = string.Join(", ", violation.GetProperty("nodes").EnumerateArray()
                .Take(5)
                .Select(n => n.GetProperty("target").EnumerateArray().FirstOrDefault().GetString()));
            violations.Add($"{id} ({impact}): {help} -> {targets}");
        }

        Assert.True(violations.Count == 0, $"{name} has axe violations:\n{string.Join("\n", violations)}");
    }

    private async Task LoginAsync(IPage page, string email, string password)
    {
        await page.GotoAsync($"{_fixture.BaseUrl}/Account/Login");
        await page.GetByLabel("Email address").FillAsync(email);
        await page.GetByLabel("Password", new PageGetByLabelOptions { Exact = true }).FillAsync(password);
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Sign in" }).ClickAsync();
        await page.WaitForURLAsync(new Regex($"{Regex.Escape(_fixture.BaseUrl)}/$"));
    }
}
