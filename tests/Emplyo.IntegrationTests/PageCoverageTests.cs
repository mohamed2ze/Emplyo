using System.Net;
using Emplyo.Domain.Enums;
using Emplyo.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Emplyo.IntegrationTests;

[Collection("integration")]
public class PageCoverageTests
{
    private readonly EmplyoWebAppFactory _factory;

    public PageCoverageTests(EmplyoWebAppFactory factory)
    {
        _factory = factory;
        _factory.InitializeDatabaseAsync().GetAwaiter().GetResult();
    }

    [Fact]
    public async Task Administrator_management_pages_render()
    {
        var ids = await ReadIdsAsync();
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await LoginHelper.LoginAsync(client, EmplyoWebAppFactory.AdminEmail, EmplyoWebAppFactory.AdminPassword);

        var urls = new List<string>
        {
            "/",
            "/Employees",
            "/Employees?search=Lena&status=Active&sortBy=name&sortDir=desc",
            "/Employees/Create",
            "/Employees/Import",
            $"/Employees/Details/{ids.EmployeeId}",
            $"/Employees/Edit/{ids.EmployeeId}",
            "/Departments",
            "/Departments?search=Eng&active=true",
            "/Departments/Create",
            $"/Departments/Details/{ids.DepartmentId}",
            $"/Departments/Edit/{ids.DepartmentId}",
            "/Positions",
            $"/Positions?departmentId={ids.DepartmentId}&active=true",
            "/Positions/Create",
            $"/Positions/Edit/{ids.PositionId}",
            "/LeaveTypes",
            "/LeaveTypes/Create",
            $"/LeaveTypes/Edit/{ids.LeaveTypeId}",
            "/Holidays",
            $"/Holidays?year={DateTime.UtcNow.Year}",
            "/Holidays/Create",
            $"/Holidays/Edit/{ids.HolidayId}",
            "/Announcements",
            "/Announcements?search=Welcome&published=true",
            "/Announcements/Create",
            $"/Announcements/Details/{ids.AnnouncementId}",
            $"/Announcements/Edit/{ids.AnnouncementId}",
            "/Onboarding",
            "/Onboarding?search=EMP",
            $"/Onboarding/Details/{ids.OnboardingEmployeeId}",
            "/Offboarding",
            "/Offboarding?search=EMP",
            $"/Offboarding/Details/{ids.OffboardingId}",
            $"/Offboarding/Initiate?employeeId={ids.EmployeeId}",
            "/Attendance",
            "/Attendance?status=Present",
            $"/Attendance/Correct?employeeId={ids.EmployeeId}",
            $"/Attendance/Correct?id={ids.AttendanceId}",
            "/Leave",
            "/Leave?status=Pending",
            $"/Leave/Details/{ids.LeaveRequestId}",
            $"/Leave/Preview?leaveTypeId={ids.LeaveTypeId}&startDate={DateTime.UtcNow:yyyy}-01-05&endDate={DateTime.UtcNow:yyyy}-01-06&dayPortion=FullDay",
            "/Leave/Preview",
            "/Documents",
            $"/Documents?employeeId={ids.EmployeeId}",
            $"/Documents/Upload?employeeId={ids.EmployeeId}",
            "/Reports",
            $"/Reports?year={DateTime.UtcNow.Year}&departmentId={ids.DepartmentId}",
            "/Reports/Attendance",
            $"/Reports/Attendance?from={DateTime.UtcNow.AddDays(-30):yyyy-MM-dd}&to={DateTime.UtcNow:yyyy-MM-dd}",
            "/Reports/ExportHeadcount",
            "/Reports/ExportEmployees?status=Active",
            $"/Reports/ExportLeaveUtilization?year={DateTime.UtcNow.Year}",
            "/Reports/ExportAttendance",
            "/Audit",
            "/Audit?action=Employee",
            "/Users",
            "/Users?search=admin&role=Administrator",
            "/Users/Create",
            $"/Users/Edit/{ids.AdminUserId}",
            $"/Users/ResetPassword/{ids.AdminUserId}",
            "/Settings",
            "/Notifications",
            "/Account/TwoFactorSetup",
            "/Profile"
        };

        foreach (var url in urls)
        {
            var response = await client.GetAsync(url);
            Assert.True(response.IsSuccessStatusCode,
                $"GET {url} returned {(int)response.StatusCode} ({response.StatusCode}).");
        }
    }

    [Fact]
    public async Task Employee_personal_pages_render()
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await LoginHelper.LoginAsync(client, "employee@emplyo.local", EmplyoWebAppFactory.EmployeePassword);

        var urls = new[]
        {
            "/",
            "/Profile",
            "/Profile/EditContact",
            "/Profile/ChangePassword",
            "/Leave/My",
            "/Leave/Create",
            "/Attendance/My",
            "/Documents/My",
            "/Announcements",
            "/Notifications",
            "/Holidays",
            "/Account/TwoFactorSetup",
            "/Search?q=leave",
            "/Search"
        };

        foreach (var url in urls)
        {
            var response = await client.GetAsync(url);
            Assert.True(response.IsSuccessStatusCode,
                $"GET {url} returned {(int)response.StatusCode} ({response.StatusCode}).");
        }
    }

    [Fact]
    public async Task Anonymous_auth_error_and_health_pages_render()
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var urls = new[]
        {
            "/Account/Login",
            "/Account/ForgotPassword",
            "/Account/ForgotPasswordConfirmation",
            "/Account/LoginWithTwoFactor",
            "/Account/AccessDenied",
            "/Account/ResetPassword?email=user@emplyo.test&token=fake-token",
            "/Home/Error",
            "/Home/StatusCode?code=404",
            "/health",
            "/health/live",
            "/health/ready"
        };

        foreach (var url in urls)
        {
            var response = await client.GetAsync(url);
            Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.NotFound or HttpStatusCode.ServiceUnavailable,
                $"GET {url} returned {(int)response.StatusCode} ({response.StatusCode}).");
            if (url.StartsWith("/health", StringComparison.Ordinal))
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            else if (!url.Contains("StatusCode", StringComparison.Ordinal))
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    private async Task<SeedIds> ReadIdsAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var employeeId = await db.Employees.Where(e => e.EmployeeNumber == "EMP-0003")
            .Select(e => e.Id).FirstAsync();
        var onboardingEmployeeId = await db.OnboardingTasks.Select(t => t.EmployeeId).FirstAsync();
        var offboardingId = await db.OffboardingCases.Select(c => c.Id).FirstAsync();
        var attendanceId = await db.AttendanceRecords.Select(a => a.Id).FirstAsync();
        var leaveRequestId = await db.LeaveRequests.Where(l => l.EmployeeId == employeeId)
            .Select(l => l.Id).FirstOrDefaultAsync();
        if (leaveRequestId == 0)
            leaveRequestId = await db.LeaveRequests.Select(l => l.Id).FirstAsync();
        var adminId = await db.Users.Where(u => u.Email == EmplyoWebAppFactory.AdminEmail)
            .Select(u => u.Id).FirstAsync();

        return new SeedIds
        {
            EmployeeId = employeeId,
            DepartmentId = await db.Departments.Select(d => d.Id).FirstAsync(),
            PositionId = await db.Positions.Select(p => p.Id).FirstAsync(),
            LeaveTypeId = await db.LeaveTypes.Select(t => t.Id).FirstAsync(),
            HolidayId = await db.Holidays.Select(h => h.Id).FirstAsync(),
            AnnouncementId = await db.Announcements.OrderByDescending(a => a.Id).Select(a => a.Id).FirstAsync(),
            OnboardingEmployeeId = onboardingEmployeeId,
            OffboardingId = offboardingId,
            AttendanceId = attendanceId,
            LeaveRequestId = leaveRequestId,
            AdminUserId = adminId
        };
    }

    private sealed class SeedIds
    {
        public int EmployeeId { get; init; }
        public int DepartmentId { get; init; }
        public int PositionId { get; init; }
        public int LeaveTypeId { get; init; }
        public int HolidayId { get; init; }
        public int AnnouncementId { get; init; }
        public int OnboardingEmployeeId { get; init; }
        public int OffboardingId { get; init; }
        public int AttendanceId { get; init; }
        public int LeaveRequestId { get; init; }
        public string AdminUserId { get; init; } = string.Empty;
    }
}
