using Emplyo.Application.Common.Interfaces;
using Emplyo.Application.Common.Models;
using Emplyo.Domain.Entities;
using Emplyo.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace Emplyo.Application.LeaveManagement;

/// <summary>
/// Explicit, operator-driven leave housekeeping (accrual and rollover). These
/// operations are intentionally never run automatically at startup; they are
/// invoked from the maintenance CLI so their effect is auditable and reviewable.
/// </summary>
public class LeaveAdministrationService : ILeaveAdministrationService
{
    private readonly IApplicationDbContext _db;
    private readonly IAuditService _audit;
    private readonly IDateTimeProvider _clock;

    public LeaveAdministrationService(IApplicationDbContext db, IAuditService audit, IDateTimeProvider clock)
    {
        _db = db;
        _audit = audit;
        _clock = clock;
    }

    public async Task<LeaveAccrualResultDto> AccrueAsync(int year, CancellationToken ct = default)
    {
        if (year < 2000 || year > 2100)
            throw new Emplyo.Domain.Exceptions.BusinessRuleException("The accrual year must be between 2000 and 2100.");

        // Unpaid types never get balance rows; types with zero entitlement are skipped too.
        var leaveTypes = await _db.LeaveTypes.AsNoTracking()
            .Where(t => t.IsActive && t.IsPaid && t.DefaultAnnualEntitlement > 0m)
            .ToListAsync(ct);
        if (leaveTypes.Count == 0)
            return new LeaveAccrualResultDto { Messages = new[] { "No active paid leave types to accrue." } };

        var employees = await _db.Employees.AsNoTracking()
            .Where(e => e.EmploymentStatus != EmploymentStatus.Terminated)
            .Select(e => new { e.Id, e.HireDate })
            .ToListAsync(ct);

        var existingKeys = (await _db.LeaveBalances.AsNoTracking()
                .Where(b => b.Year == year)
                .Select(b => new { b.EmployeeId, b.LeaveTypeId })
                .ToListAsync(ct))
            .Select(b => (b.EmployeeId, b.LeaveTypeId))
            .ToHashSet();

        var now = _clock.UtcNow;
        var created = 0;
        foreach (var employee in employees)
        {
            if (employee.HireDate.Year > year) continue; // hired after the accrual year
            foreach (var type in leaveTypes)
            {
                if (existingKeys.Contains((employee.Id, type.Id))) continue;

                var entitlement = type.ProrateFirstYear && employee.HireDate.Year == year
                    ? ProrateFirstYear(type.DefaultAnnualEntitlement, employee.HireDate)
                    : type.DefaultAnnualEntitlement;
                if (entitlement <= 0m) continue;

                _db.LeaveBalances.Add(new LeaveBalance
                {
                    EmployeeId = employee.Id,
                    LeaveTypeId = type.Id,
                    Year = year,
                    Entitlement = entitlement,
                    Used = 0m,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                });
                existingKeys.Add((employee.Id, type.Id));
                created++;
            }
        }

        if (created > 0)
            await _db.SaveChangesAsync(ct);

        await _audit.RecordAsync(new AuditEntry
        {
            Action = "Leave.Accrued",
            TargetType = nameof(LeaveBalance),
            TargetId = year.ToString(),
            Metadata = $"Year={year};Created={created};Employees={employees.Count}"
        }, ct);

        return new LeaveAccrualResultDto
        {
            ProcessedEmployees = employees.Count,
            CreatedBalances = created,
            UpdatedBalances = 0,
            Messages = new[] { $"Year {year}: ensured balances for {employees.Count} employee(s); created {created} row(s)." }
        };
    }

    public async Task<LeaveRolloverResultDto> RolloverAsync(int fromYear, CancellationToken ct = default)
    {
        var toYear = fromYear + 1;
        if (fromYear < 2000 || toYear > 2100)
            throw new Emplyo.Domain.Exceptions.BusinessRuleException("The rollover source year must be between 2000 and 2099.");

        var leaveTypes = await _db.LeaveTypes.AsNoTracking().ToDictionaryAsync(t => t.Id, ct);

        var sourceBalances = await _db.LeaveBalances
            .Where(b => b.Year == fromYear && b.LeaveType.IsPaid)
            .ToListAsync(ct);

        var targetBalances = await _db.LeaveBalances
            .Where(b => b.Year == toYear)
            .ToListAsync(ct);
        var targets = targetBalances
            .GroupBy(b => (b.EmployeeId, b.LeaveTypeId))
            .ToDictionary(g => g.Key, g => g.First());

        var employees = await _db.Employees.AsNoTracking()
            .Where(e => e.EmploymentStatus != EmploymentStatus.Terminated)
            .Select(e => new { e.Id, e.HireDate })
            .ToListAsync(ct);
        var activeEmployeeIds = employees.Select(e => e.Id).ToHashSet();
        var hireDates = employees.ToDictionary(e => e.Id, e => e.HireDate);

        var now = _clock.UtcNow;
        decimal carried = 0m;
        var carriedRows = 0;
        var expiredRows = 0;
        var createdTargets = 0;

        foreach (var source in sourceBalances)
        {
            if (!activeEmployeeIds.Contains(source.EmployeeId)) continue; // departed: nothing to carry
            if (!leaveTypes.TryGetValue(source.LeaveTypeId, out var leaveType)) continue;

            var unused = source.Remaining;
            if (unused <= 0m) continue;

            if (leaveType.MaxCarryOverDays <= 0m)
            {
                expiredRows++;
                continue;
            }

            if (!targets.TryGetValue((source.EmployeeId, source.LeaveTypeId), out var target))
            {
                var baseEntitlement = leaveType.DefaultAnnualEntitlement;
                if (leaveType.ProrateFirstYear
                    && hireDates.TryGetValue(source.EmployeeId, out var hireDate)
                    && hireDate.Year == toYear)
                {
                    baseEntitlement = ProrateFirstYear(baseEntitlement, hireDate);
                }

                target = new LeaveBalance
                {
                    EmployeeId = source.EmployeeId,
                    LeaveTypeId = source.LeaveTypeId,
                    Year = toYear,
                    Entitlement = baseEntitlement,
                    Used = 0m,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                };
                _db.LeaveBalances.Add(target);
                targets[(source.EmployeeId, source.LeaveTypeId)] = target;
                createdTargets++;
            }

            // Idempotency: a balance that already carries days from this source year is left alone.
            if (target.CarriedOverFromYear == fromYear) continue;

            var amount = Math.Min(unused, leaveType.MaxCarryOverDays);
            target.CarriedOverDays = amount;
            target.CarriedOverFromYear = fromYear;
            target.UpdatedAtUtc = now;
            carried += amount;
            carriedRows++;
        }

        if (createdTargets > 0 || carriedRows > 0)
            await _db.SaveChangesAsync(ct);

        await _audit.RecordAsync(new AuditEntry
        {
            Action = "Leave.RolledOver",
            TargetType = nameof(LeaveBalance),
            TargetId = fromYear.ToString(),
            Metadata = $"FromYear={fromYear};ToYear={toYear};CarriedDays={carried:0.##};Rows={carriedRows}"
        }, ct);

        return new LeaveRolloverResultDto
        {
            ProcessedBalances = carriedRows,
            CarriedDays = carried,
            ExpiredBalances = expiredRows,
            Messages = new[]
            {
                $"Carried {carried:0.##} day(s) into {toYear} across {carriedRows} balance(s); " +
                $"{expiredRows} balance(s) had no carry-over allowance and expired."
            }
        };
    }

    /// <summary>Months remaining in the year of hire, including the hire month.</summary>
    private static decimal ProrateFirstYear(decimal entitlement, DateOnly hireDate)
    {
        var months = 12 - hireDate.Month + 1;
        return Math.Round(entitlement * months / 12m, 2);
    }
}
