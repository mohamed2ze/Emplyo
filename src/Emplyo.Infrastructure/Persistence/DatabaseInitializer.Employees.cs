using Emplyo.Domain.Entities;
using Emplyo.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace Emplyo.Infrastructure.Persistence;

public partial class DatabaseInitializer
{
    private async Task SeedEmployeesAsync(
        Dictionary<string, Department> departments,
        Dictionary<string, Position> positions,
        CancellationToken ct)
    {
        if (await _db.Employees.AnyAsync(ct)) return;

        var roster = new (string Number, string First, string Last, string? Phone, string Dept, string Position,
            EmploymentStatus Status, EmploymentType Type, DateOnly HireDate, DateOnly? Termination,
            string? Location, string? City, string? Country, decimal? Salary, string? EmergencyName)[]
        {
            ("EMP-0001", "Amina", "Yusuf", "202-555-0147", "Human Resources", "HR Manager", EmploymentStatus.Active, EmploymentType.FullTime, new DateOnly(2018, 3, 5), null, "Head Office", "Lisbon", "Portugal", 91250, "Karim Yusuf"),
            ("EMP-0002", "Daniel", "Okafor", "202-555-0163", "Engineering", "Engineering Manager", EmploymentStatus.Active, EmploymentType.FullTime, new DateOnly(2019, 1, 14), null, "Head Office", null, null, 118400, "Ngozi Okafor"),
            ("EMP-0003", "Lena", "Haddad", "202-555-0128", "Engineering", "Software Engineer", EmploymentStatus.Active, EmploymentType.FullTime, new DateOnly(2021, 9, 6), null, "Remote", null, null, 87450, null),
            ("EMP-0004", "Marcus", "Berg", null, "Finance", "Finance Manager", EmploymentStatus.Active, EmploymentType.FullTime, new DateOnly(2019, 11, 18), null, "Head Office", "Stockholm", "Sweden", 105300, "Elin Berg"),
            ("EMP-0005", "Priya", "Nair", "202-555-0171", "Sales", "Sales Manager", EmploymentStatus.Active, EmploymentType.FullTime, new DateOnly(2020, 5, 4), null, "Head Office", null, null, 98700, null),
            ("EMP-0006", "Tomas", "Novak", "202-555-0192", "Engineering", "QA Engineer", EmploymentStatus.Pending, EmploymentType.FullTime, new DateOnly(2026, 10, 1), null, "Head Office", "Prague", "Czech Republic", 68900, null),
            ("EMP-0007", "Sofia", "Reyes", "202-555-0135", "Customer Support", "Support Team Lead", EmploymentStatus.Active, EmploymentType.FullTime, new DateOnly(2020, 2, 17), null, "Remote", null, null, 76400, "Marco Reyes"),
            ("EMP-0008", "Hassan", "Farouk", null, "Engineering", "Senior Software Engineer", EmploymentStatus.OnLeave, EmploymentType.FullTime, new DateOnly(2019, 6, 24), null, "Head Office", null, null, 112250, "Dalia Farouk"),
            ("EMP-0009", "Grace", "Kim", "202-555-0189", "Human Resources", "HR Specialist", EmploymentStatus.Active, EmploymentType.FullTime, new DateOnly(2022, 4, 11), null, "Head Office", null, null, 67350, null),
            ("EMP-0010", "Oliver", "Smith", "202-555-0154", "Engineering", "Software Engineer", EmploymentStatus.Active, EmploymentType.FullTime, new DateOnly(2023, 1, 9), null, "Remote", null, null, 92180, null),
            ("EMP-0011", "Fatima", "Zahra", null, "Finance", "Accountant", EmploymentStatus.Active, EmploymentType.FullTime, new DateOnly(2022, 8, 22), null, "Head Office", null, null, 71450, "Yasmine Zahra"),
            ("EMP-0012", "Nikolai", "Petrov", null, "Engineering", "Software Engineer", EmploymentStatus.Active, EmploymentType.FullTime, new DateOnly(2021, 3, 15), null, "Remote", null, null, null, null),
            ("EMP-0013", "Aisha", "Bello", "202-555-0116", "Customer Support", "Support Specialist", EmploymentStatus.Active, EmploymentType.Intern, new DateOnly(2024, 2, 5), null, "Head Office", null, null, 32400, null),
            ("EMP-0014", "Jakub", "Kowalski", "202-555-0143", "Engineering", "Software Engineer", EmploymentStatus.Active, EmploymentType.FullTime, new DateOnly(2024, 6, 10), null, "Head Office", "Krakow", "Poland", 85375, null),
            ("EMP-0015", "Mei", "Chen", null, "Sales", "Sales Representative", EmploymentStatus.Active, EmploymentType.Contract, new DateOnly(2023, 9, 18), null, "Remote", null, null, 61250, null),
            ("EMP-0016", "Carlos", "Mendes", "202-555-0178", "Sales", "Account Executive", EmploymentStatus.Active, EmploymentType.FullTime, new DateOnly(2022, 1, 31), null, "Head Office", "Porto", "Portugal", 79950, "Ines Mendes"),
            ("EMP-0017", "Ingrid", "Larsen", null, "Customer Support", "Support Specialist", EmploymentStatus.Active, EmploymentType.PartTime, new DateOnly(2025, 3, 3), null, "Remote", null, null, 31800, null),
            ("EMP-0018", "Youssef", "Mansour", "202-555-0122", "Engineering", "Software Engineer", EmploymentStatus.Active, EmploymentType.FullTime, new DateOnly(2025, 8, 25), null, "Head Office", null, null, 82600, null),
            ("EMP-0019", "Elena", "Popescu", "202-555-0108", "Sales", "Sales Representative", EmploymentStatus.Active, EmploymentType.FullTime, new DateOnly(2026, 1, 12), null, "Head Office", null, null, 58400, null),
            ("EMP-0020", "Ravi", "Sharma", null, "Engineering", "Software Engineer", EmploymentStatus.Terminated, EmploymentType.FullTime, new DateOnly(2020, 10, 5), new DateOnly(2025, 11, 28), "Head Office", null, null, 90750, null)
        };

        foreach (var r in roster)
        {
            if (await _db.Employees.AnyAsync(x => x.EmployeeNumber == r.Number, ct)) continue;
            _db.Employees.Add(new Employee
            {
                EmployeeNumber = r.Number,
                FirstName = r.First,
                LastName = r.Last,
                WorkEmail = $"{r.First}.{r.Last}@emplyo.local".ToLowerInvariant(),
                PhoneNumber = r.Phone,
                DepartmentId = departments[r.Dept].Id,
                PositionId = positions[r.Position].Id,
                EmploymentType = r.Type,
                EmploymentStatus = r.Status,
                HireDate = r.HireDate,
                TerminationDate = r.Termination,
                WorkLocation = r.Location,
                City = r.City,
                Country = r.Country,
                AnnualCompensation = r.Salary,
                CompensationCurrency = r.Salary.HasValue ? "USD" : null,
                EmergencyContactName = r.EmergencyName,
                EmergencyContactPhone = r.EmergencyName is null ? null : "202-555-0110",
                CreatedAtUtc = DateTime.UtcNow,
                UpdatedAtUtc = DateTime.UtcNow
            });
        }
        await _db.SaveChangesAsync(ct);
    }

    private async Task SeedReportingLinesAndPhotosAsync(
        Dictionary<string, Department> departments,
        Dictionary<string, Employee> employees,
        CancellationToken ct)
    {
        var managerByDepartment = new Dictionary<string, string>
        {
            ["Engineering"] = "EMP-0002",
            ["Sales"] = "EMP-0005",
            ["Customer Support"] = "EMP-0007",
            ["Finance"] = "EMP-0004",
            ["Human Resources"] = "EMP-0001"
        };

        foreach (var (departmentName, managerNumber) in managerByDepartment)
        {
            if (!employees.TryGetValue(managerNumber, out var head)) continue;
            var department = departments[departmentName];
            if (department.DepartmentHeadId != head.Id)
                department.DepartmentHeadId = head.Id;

            var reports = await _db.Employees
                .Where(e => e.DepartmentId == department.Id && e.Id != head.Id && e.ManagerId != head.Id)
                .ToListAsync(ct);
            foreach (var report in reports) report.ManagerId = head.Id;
        }
        await _db.SaveChangesAsync(ct);

        // Seeded demo employees reference embedded resources that are served only
        // through the authorized photo action, never as public static files.
        var photoPaths = Enumerable.Range(1, 20)
            .Select(n =>
            {
                var number = $"EMP-{n:0000}";
                return (Number: number, Path: $"img/employees/{number}.jpeg");
            })
            .ToList();

        foreach (var (number, path) in photoPaths)
        {
            if (!employees.TryGetValue(number, out var employee)) continue;
            if (string.IsNullOrWhiteSpace(employee.ProfilePhotoPath))
                employee.ProfilePhotoPath = path;
        }

        await _db.SaveChangesAsync(ct);
    }

    private async Task SeedLeaveBalancesAsync(
        Dictionary<string, Employee> employees,
        int year,
        CancellationToken ct)
    {
        var leaveTypes = await _db.LeaveTypes.ToDictionaryAsync(t => t.Name, ct);
        foreach (var employee in employees.Values)
        {
            foreach (var type in leaveTypes.Values)
            {
                if (await _db.LeaveBalances.AnyAsync(b => b.EmployeeId == employee.Id && b.LeaveTypeId == type.Id && b.Year == year, ct))
                    continue;
                _db.LeaveBalances.Add(new LeaveBalance
                {
                    EmployeeId = employee.Id,
                    LeaveTypeId = type.Id,
                    Year = year,
                    Entitlement = type.DefaultAnnualEntitlement,
                    Used = 0
                });
            }
        }
        await _db.SaveChangesAsync(ct);
    }

    private async Task SeedAnnouncementsAsync(DateTime now, CancellationToken ct)
    {
        if (await _db.Announcements.AnyAsync(ct)) return;

        var hrUser = await _userManager.FindByEmailAsync("hr@emplyo.local");
        _db.Announcements.AddRange(
            new Announcement
            {
                Title = "Head office closed this Saturday for maintenance",
                Body = "The head office will be closed this Saturday for scheduled electrical maintenance.\n\nBuilding access will be disabled for the day. Badge access resumes on Monday morning. Please take any equipment you need home on Friday.",
                Audience = AnnouncementAudience.Everyone,
                IsPublished = true,
                PublishAtUtc = now,
                CreatedByUserId = hrUser?.Id ?? "system",
                CreatedByName = "Amina Yusuf"
            },
            new Announcement
            {
                Title = "Performance review cycle opens next month",
                Body = "The next performance review cycle opens on the first working day of next month.\n\nManagers: complete your team's reviews before the closing date. Draft notes can be stored in the Documents library under Performance.",
                Audience = AnnouncementAudience.Everyone,
                IsPublished = true,
                PublishAtUtc = now.AddDays(-2),
                CreatedByUserId = hrUser?.Id ?? "system",
                CreatedByName = "Amina Yusuf"
            });
        await _db.SaveChangesAsync(ct);
    }
}
