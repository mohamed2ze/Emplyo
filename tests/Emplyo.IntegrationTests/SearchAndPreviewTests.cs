using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Emplyo.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Emplyo.IntegrationTests;

[Collection("integration")]
public class SearchAndPreviewTests
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly EmplyoWebAppFactory _factory;

    public SearchAndPreviewTests(EmplyoWebAppFactory factory)
    {
        _factory = factory;
        _factory.InitializeDatabaseAsync().GetAwaiter().GetResult();
    }

    [Fact]
    public async Task Search_requires_authentication()
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var response = await client.GetAsync("/Search?q=leave");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/Account/Login", response.Headers.Location!.ToString());
    }

    [Fact]
    public async Task Hr_search_returns_matching_employees_and_their_leave_requests()
    {
        var client = await SignedInAsync("hr@emplyo.local", EmplyoWebAppFactory.EmployeePassword);
        var lenaId = await TestData.EmployeeIdByNumberAsync(_factory, "EMP-0003");

        var payload = await SearchAsync(client, "Lena");

        Assert.Equal("Lena", payload.Query);
        Assert.Contains(payload.Items, i =>
            i.Group == "Employees"
            && i.Title.Contains("Lena Haddad")
            && i.Url.Contains($"/Employees/Details/{lenaId}"));
        Assert.Contains(payload.Items, i => i.Group == "Leave requests" && i.Url.StartsWith("/Leave/Details/", StringComparison.Ordinal));

        var fullName = await SearchAsync(client, "Lena Haddad");
        Assert.Equal("Lena Haddad", fullName.Query);
        Assert.Contains(fullName.Items, i =>
            i.Group == "Employees"
            && i.Title.Contains("Lena Haddad")
            && i.Url.Contains($"/Employees/Details/{lenaId}"));
    }

    [Fact]
    public async Task Search_limits_management_pages_by_role()
    {
        var hrClient = await SignedInAsync("hr@emplyo.local", EmplyoWebAppFactory.EmployeePassword);
        var adminClient = await SignedInAsync(EmplyoWebAppFactory.AdminEmail, EmplyoWebAppFactory.AdminPassword);

        var hrSettings = await SearchAsync(hrClient, "Settings");
        Assert.DoesNotContain(hrSettings.Items, i => i.Url.StartsWith("/Settings", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(hrSettings.Items, i => i.Url.StartsWith("/Users", StringComparison.OrdinalIgnoreCase));

        var adminSettings = await SearchAsync(adminClient, "Settings");
        Assert.Contains(adminSettings.Items, i => i.Group == "Pages" && i.Url.Equals("/Settings", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Employee_search_is_scoped_to_personal_pages_and_own_leave()
    {
        var client = await SignedInAsync("employee@emplyo.local", EmplyoWebAppFactory.EmployeePassword);

        var otherEmployee = await SearchAsync(client, "Marcus");
        Assert.DoesNotContain(otherEmployee.Items, i => i.Group == "Employees");
        Assert.DoesNotContain(otherEmployee.Items, i => i.Url.StartsWith("/Employees", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(otherEmployee.Items, i => i.Group == "Leave requests");

        var adminPages = await SearchAsync(client, "Settings");
        Assert.DoesNotContain(adminPages.Items, i => i.Url.StartsWith("/Settings", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(adminPages.Items, i => i.Url.StartsWith("/Users", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(adminPages.Items, i => i.Url.StartsWith("/Audit", StringComparison.OrdinalIgnoreCase));

        var leavePage = await SearchAsync(client, "leave");
        Assert.Contains(leavePage.Items, i => i.Group == "Pages" && i.Url.Equals("/Leave/My", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(leavePage.Items, i => i.Url.Equals("/Leave", StringComparison.OrdinalIgnoreCase));

        var lenaId = await TestData.EmployeeIdByNumberAsync(_factory, "EMP-0003");
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var ownTypeName = await db.LeaveRequests
            .Where(l => l.EmployeeId == lenaId)
            .Select(l => l.LeaveType.Name)
            .FirstAsync();

        var ownLeave = await SearchAsync(client, ownTypeName);
        var results = ownLeave.Items.Where(i => i.Group == "Leave requests").ToList();
        Assert.NotEmpty(results);
        foreach (var result in results)
        {
            var requestId = int.Parse(result.Url.Split('/').Last());
            var ownerId = await db.LeaveRequests.Where(l => l.Id == requestId).Select(l => l.EmployeeId).SingleAsync();
            Assert.Equal(lenaId, ownerId);
        }
    }

    [Fact]
    public async Task Search_with_blank_or_very_long_query_is_safe()
    {
        var client = await SignedInAsync("hr@emplyo.local", EmplyoWebAppFactory.EmployeePassword);

        var blank = await SearchAsync(client, "   ");
        Assert.Empty(blank.Items);

        var longQuery = new string('a', 500);
        var longResult = await client.GetAsync($"/Search?q={longQuery}");
        Assert.Equal(HttpStatusCode.OK, longResult.StatusCode);
        var payload = await longResult.Content.ReadFromJsonAsync<SearchPayload>(JsonOptions);
        Assert.NotNull(payload);
        Assert.Equal(100, payload!.Query.Length);
    }

    [Fact]
    public async Task Leave_preview_returns_working_days_and_validates_input_for_the_signed_in_employee()
    {
        var client = await SignedInAsync("employee@emplyo.local", EmplyoWebAppFactory.EmployeePassword);
        var leaveTypeId = await TestData.FirstLeaveTypeIdAsync(_factory);
        var start = NextWorkingWeekStart();

        var response = await client.GetAsync(
            $"/Leave/Preview?leaveTypeId={leaveTypeId}&startDate={start:yyyy-MM-dd}&endDate={start.AddDays(4):yyyy-MM-dd}&isHalfDay=false");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var preview = await response.Content.ReadFromJsonAsync<PreviewPayload>(JsonOptions);
        Assert.NotNull(preview);
        Assert.True(preview!.Ok);
        Assert.True(preview.WorkingDays >= 1m);
        Assert.Equal(preview.WorkingDays, preview.TotalDays);
        Assert.False(string.IsNullOrWhiteSpace(preview.LeaveTypeName));

        var invalidRange = await client.GetAsync(
            $"/Leave/Preview?leaveTypeId={leaveTypeId}&startDate={start.AddDays(4):yyyy-MM-dd}&endDate={start:yyyy-MM-dd}&isHalfDay=false");
        var invalid = await invalidRange.Content.ReadFromJsonAsync<PreviewPayload>(JsonOptions);
        Assert.NotNull(invalid);
        Assert.False(invalid!.Ok);
        Assert.False(string.IsNullOrWhiteSpace(invalid.Error));

        var halfDay = await client.GetAsync(
            $"/Leave/Preview?leaveTypeId={leaveTypeId}&startDate={start:yyyy-MM-dd}&endDate={start:yyyy-MM-dd}&isHalfDay=true");
        var halfPreview = await halfDay.Content.ReadFromJsonAsync<PreviewPayload>(JsonOptions);
        Assert.NotNull(halfPreview);
        Assert.True(halfPreview!.Ok);
        Assert.Equal(0.5m, halfPreview.TotalDays);
    }

    [Fact]
    public async Task Leave_preview_requires_authentication()
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var response = await client.GetAsync("/Leave/Preview?leaveTypeId=1&startDate=2030-01-07&endDate=2030-01-08&isHalfDay=false");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/Account/Login", response.Headers.Location!.ToString());
    }

    private async Task<HttpClient> SignedInAsync(string email, string password)
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var response = await LoginHelper.LoginAsync(client, email, password);
        Assert.True(response.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.OK,
            $"Sign-in for {email} returned {response.StatusCode}.");
        return client;
    }

    private static async Task<SearchPayload> SearchAsync(HttpClient client, string query)
    {
        var response = await client.GetAsync($"/Search?q={Uri.EscapeDataString(query)}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        var payload = await response.Content.ReadFromJsonAsync<SearchPayload>(JsonOptions);
        Assert.NotNull(payload);
        return payload!;
    }

    private static DateOnly NextWorkingWeekStart()
    {
        var date = DateOnly.FromDateTime(DateTime.UtcNow.Date.AddDays(21));
        while (date.DayOfWeek != DayOfWeek.Monday) date = date.AddDays(1);
        return date;
    }

    private sealed class SearchPayload
    {
        public string Query { get; set; } = string.Empty;
        public List<SearchItemPayload> Items { get; set; } = new();
    }

    private sealed class SearchItemPayload
    {
        public string Group { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string? Subtitle { get; set; }
        public string Url { get; set; } = string.Empty;
    }

    private sealed class PreviewPayload
    {
        public bool Ok { get; set; }
        public string? Error { get; set; }
        public string LeaveTypeName { get; set; } = string.Empty;
        public decimal WorkingDays { get; set; }
        public decimal TotalDays { get; set; }
    }
}
