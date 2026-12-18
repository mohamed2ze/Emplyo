using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace Emplyo.IntegrationTests;

[Collection("integration")]
public class DemoAccountTests
{
    private readonly EmplyoWebAppFactory _factory;

    public DemoAccountTests(EmplyoWebAppFactory factory)
    {
        _factory = factory;
        _factory.InitializeDatabaseAsync().GetAwaiter().GetResult();
    }

    [Fact]
    public async Task Demo_accounts_are_hidden_and_demo_login_is_unavailable_by_default()
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var html = await client.GetStringAsync("/Account/Login");

        Assert.DoesNotContain("Demo accounts", html);
        Assert.DoesNotContain("/Account/DemoLogin", html);

        var token = await Antiforgery.GetTokenAsync(client, "/Account/Login");
        var response = await client.PostAsync("/Account/DemoLogin", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["account"] = "admin",
            ["__RequestVerificationToken"] = token
        }));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Demo_accounts_stay_hidden_when_enabled_without_a_password()
    {
        using var factory = new EmplyoWebAppFactory { DemoEnabled = true };
        await factory.InitializeDatabaseAsync();
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var html = await client.GetStringAsync("/Account/Login");

        Assert.DoesNotContain("Demo accounts", html);

        var token = await Antiforgery.GetTokenAsync(client, "/Account/Login");
        var response = await client.PostAsync("/Account/DemoLogin", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["account"] = "admin",
            ["__RequestVerificationToken"] = token
        }));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Demo_accounts_are_listed_and_one_click_signs_in_when_enabled()
    {
        using var factory = new EmplyoWebAppFactory
        {
            DemoEnabled = true,
            DemoPassword = EmplyoWebAppFactory.EmployeePassword
        };
        await factory.InitializeDatabaseAsync();

        var accounts = new (string Key, string Email, string Heading)[]
        {
            ("admin", "admin@emplyo.local", "Administrator dashboard"),
            ("hr", "hr@emplyo.local", "HR dashboard"),
            ("manager", "manager@emplyo.local", "Welcome, Daniel"),
            ("employee", "employee@emplyo.local", "Welcome, Lena")
        };

        foreach (var (key, email, heading) in accounts)
        {
            var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
            var html = await client.GetStringAsync("/Account/Login");

            Assert.Contains("Demo accounts", html);
            Assert.Contains(email, html);
            Assert.Contains("/Account/DemoLogin", html);
            Assert.DoesNotContain(EmplyoWebAppFactory.EmployeePassword, html);

            var token = await Antiforgery.GetTokenAsync(client, "/Account/Login");
            var response = await client.PostAsync("/Account/DemoLogin", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["account"] = key,
                ["__RequestVerificationToken"] = token
            }));

            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Equal("/", response.Headers.Location!.ToString());

            var dashboard = await client.GetStringAsync("/");
            Assert.Contains(heading, dashboard);
        }
    }
}
