using Emplyo.Domain.Authorization;
using Emplyo.Domain.Entities;
using Emplyo.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Emplyo.Infrastructure.Persistence;

public partial class DatabaseInitializer
{
    public static readonly string[] Roles = { AppRoles.Administrator, AppRoles.HrManager, AppRoles.Employee };

    private readonly AppDbContext _db;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly RoleManager<IdentityRole> _roleManager;
    private readonly ILogger<DatabaseInitializer> _logger;

    public DatabaseInitializer(AppDbContext db, UserManager<ApplicationUser> userManager,
        RoleManager<IdentityRole> roleManager, ILogger<DatabaseInitializer> logger)
    {
        _db = db;
        _userManager = userManager;
        _roleManager = roleManager;
        _logger = logger;
    }

    public async Task EnsureRolesAsync(CancellationToken ct = default)
    {
        foreach (var role in Roles)
        {
            if (!await _roleManager.RoleExistsAsync(role))
            {
                await _roleManager.CreateAsync(new IdentityRole(role));
                _logger.LogInformation("Created role {Role}.", role);
            }
        }
    }

    public async Task EnsureDefaultSettingsAsync(CancellationToken ct = default)
    {
        var defaults = new (string Key, string Value, string Description)[]
        {
            ("Organization.Name", "Emplyo", "The organization's display name."),
            ("Organization.TimeZone", "UTC", "IANA time zone used for displaying dates and computing attendance days."),
            ("Attendance.WorkDayStart", "09:00", "Daily start time (HH:mm) used to flag late arrivals.")
        };

        foreach (var (key, value, description) in defaults)
        {
            if (!await _db.AppSettings.AnyAsync(s => s.Key == key, ct))
            {
                _db.AppSettings.Add(new AppSetting { Key = key, Value = value, Description = description });
            }
        }
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Provisions the initial administrator. Will not overwrite an existing account with
    /// the same email and will not create a second administrator if one already exists.
    /// </summary>
    public async Task<(bool Created, string Message)> EnsureAdministratorAsync(string email, string password, string displayName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
            return (false, "Administrator email and password are required.");

        await EnsureRolesAsync(ct);

        var existingUser = await _userManager.FindByEmailAsync(email);
        if (existingUser is not null)
            return (false, $"A user with email '{email}' already exists. No changes were made.");

        var admins = await _userManager.GetUsersInRoleAsync(AppRoles.Administrator);
        if (admins.Count > 0)
            return (false, "An administrator account already exists. Provisioning was skipped to avoid duplicate privileged accounts.");

        var user = new ApplicationUser
        {
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? AppRoles.Administrator : displayName,
            IsActive = true,
            CreatedAtUtc = DateTime.UtcNow
        };

        var result = await _userManager.CreateAsync(user, password);
        if (!result.Succeeded)
            return (false, "Failed to create administrator: " + string.Join("; ", result.Errors.Select(e => e.Description)));

        await _userManager.AddToRoleAsync(user, AppRoles.Administrator);
        _logger.LogInformation("Initial administrator account provisioned.");
        return (true, "Administrator account created successfully.");
    }

    /// <summary>
    /// Seeds fictional development data for a small company: 20 employees across five
    /// departments with staggered hire dates, mixed employment types, an open leave
    /// request, an employee currently on leave, a completed offboarding, and onboarding
    /// tasks in progress. Idempotent: safe to run repeatedly. Never run in production.
    /// </summary>
    public async Task SeedDevelopmentDataAsync(string defaultPassword, CancellationToken ct = default)
    {
        await EnsureRolesAsync(ct);

        var year = DateTime.UtcNow.Year;
        await SeedOrganizationDataAsync(year, ct);

        var departments = await _db.Departments.ToDictionaryAsync(d => d.Name, ct);
        var positions = await _db.Positions.ToDictionaryAsync(p => p.Title, ct);
        await SeedEmployeesAsync(departments, positions, ct);

        var employees = await _db.Employees.ToDictionaryAsync(e => e.EmployeeNumber, ct);
        await SeedReportingLinesAndPhotosAsync(departments, employees, ct);
        await SeedLeaveBalancesAsync(employees, year, ct);

        var leaveTypes = await _db.LeaveTypes.ToDictionaryAsync(t => t.Name, ct);
        await EnsureDemoUsersAsync(defaultPassword, ct);

        var now = DateTime.UtcNow;
        await SeedSampleLeaveAsync(leaveTypes, employees, now, ct);
        await SeedSampleAttendanceAsync(ct);
        await SeedLifecycleAsync(employees, now, ct);
        await SeedAnnouncementsAsync(now, ct);

        _logger.LogInformation("Development seed data ensured. Fictional data only.");
    }
}
