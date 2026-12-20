using Emplyo.Application.Employees;
using Emplyo.Application.LeaveManagement;
using Emplyo.Domain.Entities;
using Emplyo.Domain.Enums;
using Emplyo.Domain.Exceptions;
using Emplyo.Infrastructure.Persistence;
using Emplyo.UnitTests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Emplyo.UnitTests;

public class LeaveAdministrationServiceTests
{
    private static readonly DateTime Now = new(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);

    private static LeaveAdministrationService Create(AppDbContext db, FakeAudit? audit = null)
        => new(db, audit ?? new FakeAudit(), new FakeClock { UtcNow = Now });

    [Fact]
    public async Task Accrual_creates_balances_for_active_employees_and_prorates_first_year()
    {
        using var db = TestDb.Create();
        var annual = await Seed.LeaveTypeAsync(db, "Annual Leave", 24);
        annual.ProrateFirstYear = true;
        await db.SaveChangesAsync();
        await Seed.LeaveTypeAsync(db, "Unpaid", 0, isPaid: false);
        var existing = await Seed.EmployeeAsync(db, "EMP-1", "old@test.local");
        var newHire = await Seed.EmployeeAsync(db, "EMP-2", "new@test.local");
        newHire.HireDate = new DateOnly(2026, 10, 1);
        var leaver = await Seed.EmployeeAsync(db, "EMP-3", "left@test.local", EmploymentStatus.Terminated);
        await db.SaveChangesAsync();

        var result = await Create(db).AccrueAsync(2026);

        // Only the active Annual Leave type (Entitlement > 0) gets rows; unpaid is skipped.
        Assert.Equal(2, result.CreatedBalances);
        var balances = await db.LeaveBalances.Where(b => b.Year == 2026).ToListAsync();
        Assert.Equal(2, balances.Count);
        Assert.DoesNotContain(balances, b => b.EmployeeId == leaver.Id);
        Assert.Equal(24m, balances.Single(b => b.EmployeeId == existing.Id).Entitlement);
        // Oct, Nov, Dec = 3 of 12 months.
        Assert.Equal(6m, balances.Single(b => b.EmployeeId == newHire.Id).Entitlement);
    }

    [Fact]
    public async Task Accrual_is_idempotent_and_skips_existing_balances()
    {
        using var db = TestDb.Create();
        var type = await Seed.LeaveTypeAsync(db, "Annual Leave", 20);
        var employee = await Seed.EmployeeAsync(db);
        await Seed.BalanceAsync(db, employee.Id, type.Id, 2026, 15m);

        var service = Create(db);
        var result = await service.AccrueAsync(2026);

        Assert.Equal(0, result.CreatedBalances);
        Assert.Equal(15m, (await db.LeaveBalances.SingleAsync()).Entitlement);
    }

    [Fact]
    public async Task Accrual_rejects_an_out_of_range_year()
    {
        using var db = TestDb.Create();
        await Assert.ThrowsAsync<BusinessRuleException>(() => Create(db).AccrueAsync(1999));
    }

    [Fact]
    public async Task Rollover_caps_carried_days_and_is_idempotent()
    {
        using var db = TestDb.Create();
        var type = await Seed.LeaveTypeAsync(db, "Annual Leave", 20);
        type.MaxCarryOverDays = 5m;
        var employee = await Seed.EmployeeAsync(db);
        await Seed.BalanceAsync(db, employee.Id, type.Id, 2025, 20m, used: 8m); // 12 unused, cap 5
        await db.SaveChangesAsync();

        var service = Create(db);
        var first = await service.RolloverAsync(2025);

        Assert.Equal(5m, first.CarriedDays);
        Assert.Equal(1, first.ProcessedBalances);
        var target = await db.LeaveBalances.SingleAsync(b => b.Year == 2026);
        Assert.Equal(20m, target.Entitlement);
        Assert.Equal(5m, target.CarriedOverDays);
        Assert.Equal(25m, target.Remaining);
        Assert.Equal(2025, target.CarriedOverFromYear);

        var second = await service.RolloverAsync(2025);
        Assert.Equal(0m, second.CarriedDays);
        Assert.Equal(5m, (await db.LeaveBalances.SingleAsync(b => b.Year == 2026)).CarriedOverDays);
    }

    [Fact]
    public async Task Rollover_expires_unused_days_when_no_carry_over_is_allowed()
    {
        using var db = TestDb.Create();
        var type = await Seed.LeaveTypeAsync(db, "Sick Leave", 10);
        type.MaxCarryOverDays = 0m;
        var employee = await Seed.EmployeeAsync(db);
        await Seed.BalanceAsync(db, employee.Id, type.Id, 2025, 10m, used: 2m);
        await db.SaveChangesAsync();

        var result = await Create(db).RolloverAsync(2025);

        Assert.Equal(0m, result.CarriedDays);
        Assert.Equal(1, result.ExpiredBalances);
        Assert.Empty(await db.LeaveBalances.Where(b => b.Year == 2026).ToListAsync());
    }

    [Fact]
    public async Task Rollover_skips_terminated_employees_and_exhausted_balances()
    {
        using var db = TestDb.Create();
        var type = await Seed.LeaveTypeAsync(db, "Annual Leave", 20);
        type.MaxCarryOverDays = 5m;
        var active = await Seed.EmployeeAsync(db, "EMP-1", "a@test.local");
        var left = await Seed.EmployeeAsync(db, "EMP-2", "b@test.local", EmploymentStatus.Terminated);
        await Seed.BalanceAsync(db, active.Id, type.Id, 2025, 20m, used: 20m);
        await Seed.BalanceAsync(db, left.Id, type.Id, 2025, 20m, used: 0m);
        await db.SaveChangesAsync();

        var result = await Create(db).RolloverAsync(2025);

        Assert.Equal(0m, result.CarriedDays);
        Assert.Empty(await db.LeaveBalances.Where(b => b.Year == 2026).ToListAsync());
    }

    [Fact]
    public async Task Rollover_rejects_an_invalid_source_year()
    {
        using var db = TestDb.Create();
        await Assert.ThrowsAsync<BusinessRuleException>(() => Create(db).RolloverAsync(2100));
    }
}

public class EmployeeImportServiceTests
{
    private static EmployeeImportService Create(AppDbContext db, FakeAudit? audit = null)
        => new(db, audit ?? new FakeAudit(), new FakeClock());

    [Fact]
    public async Task Import_creates_valid_rows_and_skips_duplicates()
    {
        using var db = TestDb.Create();
        var dept = await Seed.DepartmentAsync(db, "Engineering");
        await Seed.PositionAsync(db, "Developer", dept.Id);
        await Seed.EmployeeAsync(db, "EMP-001", "existing@test.local");

        const string csv = """
            EmployeeNumber,FirstName,LastName,WorkEmail,Department,Position,EmploymentType,HireDate,Status
            EMP-001,Dup,Person,dup@test.local,Engineering,Developer,FullTime,2024-01-01,Active
            EMP-002,Ada,Lovelace,ada@test.local,Engineering,Developer,FullTime,2026-02-01,Active
            EMP-003,"Grace, Hopper",Hopper,grace@test.local,,,PartTime,2026-03-15,
            EMP-004,Bad,Email,not-an-email,,,,2026-04-01,
            """;

        var audit = new FakeAudit();
        var result = await Create(db, audit).ImportAsync(csv);

        Assert.Equal(2, result.Created);
        Assert.Equal(1, result.SkippedExisting);
        Assert.Equal(1, result.Failed);
        var ada = await db.Employees.SingleAsync(e => e.EmployeeNumber == "EMP-002");
        Assert.Equal(dept.Id, ada.DepartmentId);
        Assert.Equal(new DateOnly(2026, 2, 1), ada.HireDate);
        Assert.Equal(EmploymentStatus.Active, ada.EmploymentStatus);
        var grace = await db.Employees.SingleAsync(e => e.EmployeeNumber == "EMP-003");
        Assert.Equal("Grace, Hopper", grace.FirstName);
        Assert.Equal(EmploymentType.PartTime, grace.EmploymentType);
        Assert.Null(grace.DepartmentId);
        Assert.Contains("Employee.Imported", audit.Recorded);
        Assert.NotNull(result.Rows.Single(r => r.Line == 5).Error);
    }

    [Fact]
    public async Task Import_skips_a_row_whose_email_already_exists()
    {
        using var db = TestDb.Create();
        await Seed.EmployeeAsync(db, "EMP-001", "taken@test.local");

        var result = await Create(db).ImportAsync(
            "EmployeeNumber,FirstName,LastName,WorkEmail,HireDate\nEMP-002,New,Person,taken@test.local,2026-01-10");

        Assert.Equal(0, result.Created);
        Assert.Equal(1, result.SkippedExisting);
        Assert.Contains("work email", result.Rows.Single().Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Import_rejects_empty_input_and_missing_required_fields()
    {
        using var db = TestDb.Create();
        await Assert.ThrowsAsync<BusinessRuleException>(() => Create(db).ImportAsync("  "));

        var result = await Create(db).ImportAsync(
            "EmployeeNumber,FirstName,LastName,WorkEmail,HireDate\nEMP-1,OnlyFirst,,x@test.local,not-a-date");
        Assert.Equal(1, result.Failed);
        Assert.NotNull(result.Rows.Single().Error);
    }

    [Fact]
    public async Task Import_handles_blank_lines_and_bom()
    {
        using var db = TestDb.Create();
        var csv = "\uFEFFEmployeeNumber,FirstName,LastName,WorkEmail,HireDate\r\n\r\nEMP-9,Line,One,line@test.local,2026-05-01\r\n";
        var result = await Create(db).ImportAsync(csv);
        Assert.Equal(1, result.Created);
    }
}
