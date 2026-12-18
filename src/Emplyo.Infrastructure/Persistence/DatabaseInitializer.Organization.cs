using Emplyo.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Emplyo.Infrastructure.Persistence;

public partial class DatabaseInitializer
{
    private async Task SeedOrganizationDataAsync(int year, CancellationToken ct)
    {
        if (!await _db.Departments.AnyAsync(ct))
        {
            _db.Departments.AddRange(
                new Department { Name = "Engineering", Description = "Product development, platform and quality" },
                new Department { Name = "Sales", Description = "New business and account management" },
                new Department { Name = "Customer Support", Description = "Customer inquiries and service levels" },
                new Department { Name = "Finance", Description = "Accounting, payroll and reporting" },
                new Department { Name = "Human Resources", Description = "People operations and recruitment" });
            await _db.SaveChangesAsync(ct);
        }

        var departments = await _db.Departments.ToDictionaryAsync(d => d.Name, ct);

        if (!await _db.Positions.AnyAsync(ct))
        {
            _db.Positions.AddRange(
                new Position { Title = "Engineering Manager", DepartmentId = departments["Engineering"].Id },
                new Position { Title = "Senior Software Engineer", DepartmentId = departments["Engineering"].Id },
                new Position { Title = "Software Engineer", DepartmentId = departments["Engineering"].Id },
                new Position { Title = "QA Engineer", DepartmentId = departments["Engineering"].Id },
                new Position { Title = "Sales Manager", DepartmentId = departments["Sales"].Id },
                new Position { Title = "Account Executive", DepartmentId = departments["Sales"].Id },
                new Position { Title = "Sales Representative", DepartmentId = departments["Sales"].Id },
                new Position { Title = "Support Team Lead", DepartmentId = departments["Customer Support"].Id },
                new Position { Title = "Support Specialist", DepartmentId = departments["Customer Support"].Id },
                new Position { Title = "Finance Manager", DepartmentId = departments["Finance"].Id },
                new Position { Title = "Accountant", DepartmentId = departments["Finance"].Id },
                new Position { Title = "HR Manager", DepartmentId = departments["Human Resources"].Id },
                new Position { Title = "HR Specialist", DepartmentId = departments["Human Resources"].Id });
            await _db.SaveChangesAsync(ct);
        }

        if (!await _db.LeaveTypes.AnyAsync(ct))
        {
            _db.LeaveTypes.AddRange(
                new LeaveType { Name = "Annual Leave", IsPaid = true, DefaultAnnualEntitlement = 20, Description = "Paid vacation days, accrued per calendar year." },
                new LeaveType { Name = "Sick Leave", IsPaid = true, DefaultAnnualEntitlement = 10, Description = "Paid days for illness and medical appointments." },
                new LeaveType { Name = "Parental Leave", IsPaid = true, DefaultAnnualEntitlement = 5, Description = "Additional days for parental responsibilities." },
                new LeaveType { Name = "Unpaid Leave", IsPaid = false, DefaultAnnualEntitlement = 0, Description = "Extended time away without pay, subject to approval." });
            await _db.SaveChangesAsync(ct);
        }

        if (!await _db.Holidays.AnyAsync(h => h.Date.Year == year, ct))
        {
            _db.Holidays.AddRange(
                new Holiday { Name = "New Year's Day", Date = new DateOnly(year, 1, 1), IsRecurringAnnually = true, Description = "Public holiday" },
                new Holiday { Name = "Founders' Day", Date = new DateOnly(year, 4, 12), IsRecurringAnnually = true, Description = "Company anniversary, office closed" },
                new Holiday { Name = "Summer Bank Holiday", Date = new DateOnly(year, 8, 24), IsRecurringAnnually = true, Description = "Public holiday" },
                new Holiday { Name = "Year-end Closure", Date = new DateOnly(year, 12, 25), IsRecurringAnnually = true, Description = "Office closed through the end of December" });
            await _db.SaveChangesAsync(ct);
        }
    }
}
