using System.Text.RegularExpressions;
using Microsoft.Playwright;
using Xunit;

namespace Emplyo.E2ETests;

[Collection("e2e")]
public class UiEnhancementTests
{
    private readonly EmplyoE2EFixture _fixture;

    public UiEnhancementTests(EmplyoE2EFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Employee_global_search_scopes_results_and_navigates_with_keyboard()
    {
        await using var context = await _fixture.Browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await LoginAsync(page, "employee@emplyo.local", EmplyoE2EFixture.SeedPassword);

        await page.Keyboard.PressAsync("Control+K");
        var dialog = page.Locator("#global-search");
        await dialog.WaitForAsync();
        Assert.True(await dialog.EvaluateAsync<bool>("el => el.open"));

        var input = page.Locator("#global-search-input");
        Assert.True(await input.EvaluateAsync<bool>("el => document.activeElement === el"));

        await input.FillAsync("Settings");
        await page.WaitForFunctionAsync(
            "() => document.querySelector('#global-search-status')?.textContent?.includes('No results')");
        Assert.Equal(0, await page.Locator("#global-search-results [role='option']").CountAsync());

        await page.Keyboard.PressAsync("Escape");
        await page.WaitForFunctionAsync("() => !document.getElementById('global-search').open");

        await page.Keyboard.PressAsync("Control+K");
        await page.Locator("#global-search").WaitForAsync();
        await page.Locator("#global-search-input").FillAsync("leave");
        var myLeave = page.Locator("#global-search-results [role='option']").Filter(new() { HasText = "My leave" });
        await myLeave.WaitForAsync();
        await myLeave.ClickAsync();

        await page.WaitForURLAsync("**/Leave/My");
        Assert.Equal("My leave", await page.Locator("h1").InnerTextAsync());
    }

    [Fact]
    public async Task Hr_global_search_finds_an_employee_and_opens_it_with_arrow_keys()
    {
        await using var context = await _fixture.Browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await LoginAsync(page, "hr@emplyo.local", EmplyoE2EFixture.SeedPassword);

        await page.Keyboard.PressAsync("Control+K");
        var input = page.Locator("#global-search-input");
        await input.WaitForAsync();
        await input.FillAsync("Lena Haddad");
        var option = page.Locator("#global-search-results [role='option']")
            .Filter(new() { HasText = "EMP-0003" });
        await option.WaitForAsync();
        Assert.Contains("Lena Haddad", await option.InnerTextAsync());

        await page.Keyboard.PressAsync("ArrowDown");
        Assert.Equal("search-option-0", await input.GetAttributeAsync("aria-activedescendant"));
        Assert.Equal("true", await option.GetAttributeAsync("aria-selected"));
        await page.Keyboard.PressAsync("Enter");

        await page.WaitForURLAsync("**/Employees/Details/*");
        Assert.Equal("Lena Haddad", await page.Locator("h1").InnerTextAsync());
    }

    [Fact]
    public async Task Mobile_navigation_panel_manages_focus_and_closes_on_escape()
    {
        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 390, Height = 844 }
        });
        var page = await context.NewPageAsync();
        await LoginAsync(page, "employee@emplyo.local", EmplyoE2EFixture.SeedPassword);

        var sidebar = page.Locator("#app-sidebar");
        var toggle = page.Locator("[data-nav-toggle]");
        Assert.True(await sidebar.EvaluateAsync<bool>("el => el.inert"));
        Assert.Equal("false", await toggle.GetAttributeAsync("aria-expanded"));

        await toggle.ClickAsync();
        await page.WaitForFunctionAsync("() => document.querySelector('#app-sidebar').classList.contains('open')");
        Assert.False(await sidebar.EvaluateAsync<bool>("el => el.inert"));
        Assert.Equal("true", await toggle.GetAttributeAsync("aria-expanded"));
        Assert.Equal("Close navigation menu", await toggle.GetAttributeAsync("aria-label"));
        Assert.True(await page.EvaluateAsync<bool>(
            "() => document.getElementById('app-sidebar').contains(document.activeElement)"));

        await page.Keyboard.PressAsync("Escape");
        await page.WaitForFunctionAsync("() => !document.querySelector('#app-sidebar').classList.contains('open')");
        Assert.True(await sidebar.EvaluateAsync<bool>("el => el.inert"));
        Assert.Equal("false", await toggle.GetAttributeAsync("aria-expanded"));
        Assert.True(await page.EvaluateAsync<bool>(
            "() => document.activeElement === document.querySelector('[data-nav-toggle]')"));
    }

    [Fact]
    public async Task Login_password_toggle_and_caps_lock_hint_work()
    {
        await using var context = await _fixture.Browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{_fixture.BaseUrl}/Account/Login");

        var password = page.GetByLabel("Password", new PageGetByLabelOptions { Exact = true });
        await password.FillAsync("Secret123!");
        var toggle = page.Locator("[data-password-toggle]");
        Assert.Equal("Show password", await toggle.GetAttributeAsync("aria-label"));
        await page.GetByRole(AriaRole.Button, new() { Name = "Show password" }).ClickAsync();

        Assert.Equal("text", await password.GetAttributeAsync("type"));
        Assert.Equal("true", await toggle.GetAttributeAsync("aria-pressed"));
        Assert.Equal("Hide password", await toggle.GetAttributeAsync("aria-label"));

        await toggle.ClickAsync();
        Assert.Equal("password", await password.GetAttributeAsync("type"));
        Assert.Equal("false", await toggle.GetAttributeAsync("aria-pressed"));

        await password.FocusAsync();
        await password.EvaluateAsync(@"el => {
            const ev = new KeyboardEvent('keydown', { key: 'a', bubbles: true });
            Object.defineProperty(ev, 'getModifierState', { value: key => key === 'CapsLock' });
            el.dispatchEvent(ev);
        }");
        var hint = page.Locator("[data-caps-hint]");
        Assert.False(await hint.EvaluateAsync<bool>("el => el.hidden"));

        await password.EvaluateAsync("el => el.blur()");
        Assert.True(await hint.EvaluateAsync<bool>("el => el.hidden"));
    }

    [Fact]
    public async Task Static_images_use_webp_picture_sources_with_dimensions()
    {
        await using var context = await _fixture.Browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{_fixture.BaseUrl}/Account/Login");

        var webp = page.Locator("picture source[srcset$='.webp']");
        Assert.True(await webp.CountAsync() >= 2);
        var image = page.Locator(".auth-brand__art img");
        await image.WaitForAsync();
        Assert.True(await image.EvaluateAsync<bool>("img => img.complete && img.naturalWidth > 0"));
        Assert.Equal("1152", await image.GetAttributeAsync("width"));
        Assert.Equal("864", await image.GetAttributeAsync("height"));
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
