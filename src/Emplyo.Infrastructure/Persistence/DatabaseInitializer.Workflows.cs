using Emplyo.Domain.Authorization;
using Emplyo.Domain.Entities;
using Emplyo.Domain.Enums;
using Emplyo.Domain.ValueObjects;
using Emplyo.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Emplyo.Infrastructure.Persistence;

public partial class DatabaseInitializer
{
    private async Task EnsureDemoUsersAsync(string defaultPassword, CancellationToken ct)
    {
        await EnsureDemoUserAsync("admin@emplyo.local", "System Administrator", AppRoles.Administrator, defaultPassword, ct);
        await EnsureDemoUserAsync("hr@emplyo.local", "Amina Yusuf", AppRoles.HrManager, defaultPassword, ct, "EMP-0001");
        await EnsureDemoUserAsync("manager@emplyo.local", "Daniel Okafor", AppRoles.Employee, defaultPassword, ct, "EMP-0002");
        await EnsureDemoUserAsync("employee@emplyo.local", "Lena Haddad", AppRoles.Employee, defaultPassword, ct, "EMP-0003");
    }

    private async Task EnsureDemoUserAsync(string email, string displayName, string role, string password,
        CancellationToken ct, string? employeeNumber = null)
    {
        var user = await _userManager.FindByEmailAsync(email);
        if (user is null)
        {
            user = new ApplicationUser
            {
                UserName = email,
                Email = email,
                EmailConfirmed = true,
                DisplayName = displayName,
                IsActive = true,
                CreatedAtUtc = DateTime.UtcNow
            };
            var result = await _userManager.CreateAsync(user, password);
            if (!result.Succeeded)
            {
                _logger.LogWarning("Could not create demo user {Email}: {Errors}", email,
                    string.Join("; ", result.Errors.Select(e => e.Description)));
                return;
            }
        }

        if (!await _userManager.IsInRoleAsync(user, role))
            await _userManager.AddToRoleAsync(user, role);

        if (employeeNumber is not null)
        {
            var employee = await _db.Employees.FirstOrDefaultAsync(e => e.EmployeeNumber == employeeNumber, ct);
            if (employee is not null && employee.UserId != user.Id)
            {
                employee.UserId = user.Id;
                await _db.SaveChangesAsync(ct);
            }
        }
    }

    private async Task SeedSampleLeaveAsync(Dictionary<string, LeaveType> leaveTypes,
        Dictionary<string, Employee> employees, DateTime now, CancellationToken ct)
    {
        if (employees.Count == 0) return;

        var year = now.Year;
        var today = DateOnly.FromDateTime(now);
        var holidays = await _db.Holidays
            .Where(h => h.Date.Year == year)
            .Select(h => h.Date)
            .ToListAsync(ct);

        var annual = leaveTypes["Annual Leave"];
        var sick = leaveTypes["Sick Leave"];

        async Task AddRequestAsync(string employeeNumber, LeaveType type, DateOnly start, DateOnly end,
            string reason, LeaveRequestStatus status, string? decisionBy, string? decisionComment)
        {
            if (!employees.TryGetValue(employeeNumber, out var employee)) return;
            if (await _db.LeaveRequests.AnyAsync(l => l.EmployeeId == employee.Id, ct)) return;

            var days = WorkingDayCalculator.CountWorkingDays(start, end, holidays);
            if (days <= 0) return;

            _db.LeaveRequests.Add(new LeaveRequest
            {
                EmployeeId = employee.Id,
                LeaveTypeId = type.Id,
                StartDate = start,
                EndDate = end,
                TotalDays = days,
                Reason = reason,
                Status = status,
                DecisionByName = decisionBy,
                DecisionAtUtc = status == LeaveRequestStatus.Pending ? null : now.AddDays(-2),
                DecisionComments = decisionComment,
                CreatedAtUtc = now.AddDays(-3),
                UpdatedAtUtc = now
            });

            if (status == LeaveRequestStatus.Approved)
            {
                var balance = await _db.LeaveBalances.FirstOrDefaultAsync(
                    b => b.EmployeeId == employee.Id && b.LeaveTypeId == type.Id && b.Year == year, ct);
                if (balance is not null)
                {
                    balance.Used += days;
                    balance.UpdatedAtUtc = now;
                }
            }
        }

        await AddRequestAsync("EMP-0003", annual, NextWeekday(today.AddDays(4), DayOfWeek.Monday),
            NextWeekday(today.AddDays(4), DayOfWeek.Monday).AddDays(4), "Family trip", LeaveRequestStatus.Approved,
            "Amina Yusuf", "Approved. Cover arranged with Jakub.");
        await AddRequestAsync("EMP-0008", annual, today.AddDays(-1), today.AddDays(4),
            "Extended leave agreed with your manager", LeaveRequestStatus.Approved, "Amina Yusuf", "Approved.");
        await AddRequestAsync("EMP-0002", sick, NextWeekday(today.AddDays(6), DayOfWeek.Monday),
            NextWeekday(today.AddDays(6), DayOfWeek.Monday).AddDays(1), "Medical appointment", LeaveRequestStatus.Pending,
            null, null);
        await AddRequestAsync("EMP-0013", annual, NextWeekday(today.AddDays(9), DayOfWeek.Wednesday),
            NextWeekday(today.AddDays(9), DayOfWeek.Wednesday).AddDays(2), "University exams", LeaveRequestStatus.Pending,
            null, null);
        await AddRequestAsync("EMP-0010", annual, today.AddDays(-21), today.AddDays(-19),
            "Long weekend", LeaveRequestStatus.Rejected, "Amina Yusuf",
            "Two engineers are already out that week. Please pick another week.");

        await _db.SaveChangesAsync(ct);
    }

    private static DateOnly NextWeekday(DateOnly from, DayOfWeek target)
    {
        var date = from;
        while (date.DayOfWeek != target)
        {
            date = date.AddDays(1);
        }
        return date;
    }

    private async Task SeedSampleAttendanceAsync(CancellationToken ct)
    {
        var employees = await _db.Employees
            .Where(e => e.EmploymentStatus == EmploymentStatus.Active)
            .ToListAsync(ct);
        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(now);

        foreach (var employee in employees)
        {
            for (var offset = 0; offset <= 10; offset++)
            {
                var date = today.AddDays(-offset);
                if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
                if (offset == 0 && now.TimeOfDay < new TimeSpan(9, 5, 0)) continue; // Nobody has clocked in yet.
                if (await _db.AttendanceRecords.AnyAsync(a => a.EmployeeId == employee.Id && a.WorkDate == date, ct)) continue;

                var isRemoteFriday = employee.WorkLocation == "Remote" && date.DayOfWeek == DayOfWeek.Friday;
                var arrivalOffset = isRemoteFriday ? employee.Id % 25 : (employee.Id * 7 + date.DayNumber) % 40 - 12;
                var departureOffset = (employee.Id * 11 + date.DayNumber) % 35 - 10;
                var clockIn = date.ToDateTime(new TimeOnly(9, 0), DateTimeKind.Utc).AddMinutes(arrivalOffset);
                var clockOut = date.ToDateTime(new TimeOnly(17, 30), DateTimeKind.Utc).AddMinutes(departureOffset);

                if (offset == 0)
                {
                    if (clockIn > now) clockIn = now.AddMinutes(-10);
                    if (now.TimeOfDay < new TimeSpan(17, 35, 0)) clockOut = default;
                }

                _db.AttendanceRecords.Add(new AttendanceRecord
                {
                    EmployeeId = employee.Id,
                    WorkDate = date,
                    ClockInUtc = clockIn,
                    ClockOutUtc = clockOut == default ? null : clockOut,
                    Status = isRemoteFriday
                        ? AttendanceStatus.Remote
                        : clockIn.TimeOfDay > new TimeSpan(9, 10, 0) ? AttendanceStatus.Late : AttendanceStatus.Present
                });
            }
        }
        await _db.SaveChangesAsync(ct);
    }

    private async Task SeedLifecycleAsync(Dictionary<string, Employee> employees, DateTime now, CancellationToken ct)
    {
        if (employees.TryGetValue("EMP-0006", out var newHire) && !await _db.OnboardingTasks.AnyAsync(t => t.EmployeeId == newHire.Id, ct))
        {
            var due = DateOnly.FromDateTime(now).AddDays(10);
            _db.OnboardingTasks.AddRange(
                new OnboardingTask { EmployeeId = newHire.Id, Title = "Sign employment contract", Status = TaskItemStatus.Completed, DueDate = due.AddDays(-7), SortOrder = 1, CompletedAtUtc = now.AddDays(-5) },
                new OnboardingTask { EmployeeId = newHire.Id, Title = "Collect identity documents", Description = "Passport or national ID, and tax number.", Status = TaskItemStatus.InProgress, DueDate = due.AddDays(-3), SortOrder = 2 },
                new OnboardingTask { EmployeeId = newHire.Id, Title = "Issue laptop and accounts", Description = "Laptop, email, and access to the engineering toolchain.", Status = TaskItemStatus.Pending, DueDate = due, SortOrder = 3 },
                new OnboardingTask { EmployeeId = newHire.Id, Title = "Schedule induction session", Status = TaskItemStatus.Pending, DueDate = due.AddDays(4), SortOrder = 4 });
        }

        if (employees.TryGetValue("EMP-0020", out var leaver) && !await _db.OffboardingCases.AnyAsync(c => c.EmployeeId == leaver.Id, ct))
        {
            _db.OffboardingCases.Add(new OffboardingCase
            {
                EmployeeId = leaver.Id,
                DepartureDate = leaver.TerminationDate ?? DateOnly.FromDateTime(now),
                Reason = "Resignation for relocation",
                Status = OffboardingStatus.Completed,
                InitiatedByUserId = "seed",
                InitiatedAtUtc = now.AddDays(-45),
                CompletedAtUtc = now.AddDays(-38),
                UpdatedAtUtc = now.AddDays(-38),
                Tasks = new List<OffboardingTask>
                {
                    new() { Title = "Return laptop and access badge", Status = TaskItemStatus.Completed, SortOrder = 1, CompletedAtUtc = now.AddDays(-40) },
                    new() { Title = "Hand over open tickets and projects", Status = TaskItemStatus.Completed, SortOrder = 2, CompletedAtUtc = now.AddDays(-39) },
                    new() { Title = "Revoke system access", Status = TaskItemStatus.Completed, SortOrder = 3, CompletedAtUtc = now.AddDays(-38) },
                    new() { Title = "Final payroll and documents", Status = TaskItemStatus.Completed, SortOrder = 4, CompletedAtUtc = now.AddDays(-38) }
                }
            });
        }

        await _db.SaveChangesAsync(ct);
    }
}
