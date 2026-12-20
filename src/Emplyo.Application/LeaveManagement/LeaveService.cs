using System.Data;
using Emplyo.Application.Common.Interfaces;
using Emplyo.Application.Common.Models;
using Emplyo.Domain.Authorization;
using Emplyo.Domain.Entities;
using Emplyo.Domain.Enums;
using Emplyo.Domain.Exceptions;
using Emplyo.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;

namespace Emplyo.Application.LeaveManagement;

public class LeaveService : ILeaveService
{
    private readonly IApplicationDbContext _db;
    private readonly IAuditService _audit;
    private readonly ICurrentUserService _currentUser;
    private readonly INotificationService _notifications;
    private readonly IDateTimeProvider _clock;
    private readonly IAppSettingsService _settings;
    private readonly ITransactionRunner _transactions;

    public LeaveService(IApplicationDbContext db, IAuditService audit, ICurrentUserService currentUser,
        INotificationService notifications, IDateTimeProvider clock, IAppSettingsService settings,
        ITransactionRunner transactions)
    {
        _db = db;
        _audit = audit;
        _currentUser = currentUser;
        _notifications = notifications;
        _clock = clock;
        _settings = settings;
        _transactions = transactions;
    }

    public async Task<PagedResult<LeaveRequestListItemDto>> GetPagedAsync(LeaveFilter filter, CancellationToken ct = default)
    {
        var (page, pageSize) = Paging.Normalize(filter.Page, filter.PageSize);
        var query = _db.LeaveRequests.AsNoTracking()
            .Include(l => l.Employee).ThenInclude(e => e.Department)
            .Include(l => l.LeaveType)
            .AsQueryable();

        if (filter.EmployeeId.HasValue)
            query = query.Where(l => l.EmployeeId == filter.EmployeeId);
        if (filter.LeaveTypeId.HasValue)
            query = query.Where(l => l.LeaveTypeId == filter.LeaveTypeId);
        if (filter.Status.HasValue)
            query = query.Where(l => l.Status == filter.Status);
        if (filter.From.HasValue)
            query = query.Where(l => l.EndDate >= filter.From);
        if (filter.To.HasValue)
            query = query.Where(l => l.StartDate <= filter.To);
        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var term = filter.Search.Trim();
            query = query.Where(l => l.Employee.FirstName.Contains(term)
                || l.Employee.LastName.Contains(term)
                || (l.Employee.FirstName + " " + l.Employee.LastName).Contains(term)
                || l.Employee.EmployeeNumber.Contains(term));
        }

        var desc = string.Equals(filter.SortDir, "desc", StringComparison.OrdinalIgnoreCase);
        query = (filter.SortBy?.ToLowerInvariant()) switch
        {
            "employee" => desc ? query.OrderByDescending(l => l.Employee.FirstName) : query.OrderBy(l => l.Employee.FirstName),
            "status" => desc ? query.OrderByDescending(l => l.Status) : query.OrderBy(l => l.Status),
            "startdate" => desc ? query.OrderByDescending(l => l.StartDate) : query.OrderBy(l => l.StartDate),
            _ => desc ? query.OrderByDescending(l => l.CreatedAtUtc) : query.OrderBy(l => l.CreatedAtUtc)
        };

        var total = await query.CountAsync(ct);
        var items = await query.Skip((page - 1) * pageSize).Take(pageSize)
            .Select(l => new LeaveRequestListItemDto
            {
                Id = l.Id,
                EmployeeId = l.EmployeeId,
                EmployeeName = l.Employee.FirstName + " " + l.Employee.LastName,
                EmployeeNumber = l.Employee.EmployeeNumber,
                DepartmentName = l.Employee.Department != null ? l.Employee.Department.Name : null,
                LeaveTypeName = l.LeaveType.Name,
                StartDate = l.StartDate,
                EndDate = l.EndDate,
                TotalDays = l.TotalDays,
                Status = l.Status,
                CreatedAtUtc = l.CreatedAtUtc
            })
            .ToListAsync(ct);

        return PagedResult<LeaveRequestListItemDto>.Create(items, page, pageSize, total);
    }

    public async Task<LeaveRequestDetailDto?> GetByIdAsync(int id, CancellationToken ct = default)
    {
        return await _db.LeaveRequests.AsNoTracking()
            .Include(l => l.Employee).ThenInclude(e => e.Department)
            .Include(l => l.LeaveType)
            .Where(l => l.Id == id)
            .Select(l => new LeaveRequestDetailDto
            {
                Id = l.Id,
                EmployeeId = l.EmployeeId,
                EmployeeName = l.Employee.FirstName + " " + l.Employee.LastName,
                EmployeeNumber = l.Employee.EmployeeNumber,
                DepartmentName = l.Employee.Department != null ? l.Employee.Department.Name : null,
                LeaveTypeName = l.LeaveType.Name,
                StartDate = l.StartDate,
                EndDate = l.EndDate,
                TotalDays = l.TotalDays,
                Status = l.Status,
                CreatedAtUtc = l.CreatedAtUtc,
                IsHalfDay = l.DayPortion == LeaveDayPortion.HalfDay,
                DayPortion = l.DayPortion,
                DaySession = l.DaySession,
                Reason = l.Reason,
                DecisionByName = l.DecisionByName,
                DecisionAtUtc = l.DecisionAtUtc,
                DecisionComments = l.DecisionComments,
                UpdatedAtUtc = l.UpdatedAtUtc
            })
            .FirstOrDefaultAsync(ct);
    }

    public async Task<int> SubmitAsync(int employeeId, LeaveRequestFormDto dto, CancellationToken ct = default)
    {
        var today = await GetTodayAsync(ct);
        if (dto.EndDate < dto.StartDate)
            throw new BusinessRuleException("The end date cannot be before the start date.");
        if (dto.StartDate < today.AddDays(-1))
            throw new BusinessRuleException("Leave cannot be requested for a date in the past.");

        var leaveType = await _db.LeaveTypes.AsNoTracking().FirstOrDefaultAsync(t => t.Id == dto.LeaveTypeId, ct)
            ?? throw new BusinessRuleException("Selected leave type does not exist.");
        if (!leaveType.IsActive)
            throw new BusinessRuleException("Selected leave type is not available.");

        var portion = ResolvePortion(dto);
        ValidatePortion(dto.StartDate, dto.EndDate, portion, dto.DaySession);

        var workingDays = await CountWorkingDaysAsync(dto.StartDate, dto.EndDate, ct);
        if (workingDays <= 0m)
            throw new BusinessRuleException("The selected dates contain no working days.");

        var allocations = await CalculateAllocationsAsync(dto.StartDate, dto.EndDate, portion, ct);
        var totalDays = allocations.Values.Sum();

        var requestId = await _transactions.ExecuteAsync(async token =>
        {
            var overlapping = await _db.LeaveRequests.AsNoTracking()
                .AnyAsync(l => l.EmployeeId == employeeId
                    && l.Status != LeaveRequestStatus.Rejected
                    && l.Status != LeaveRequestStatus.Cancelled
                    && l.StartDate <= dto.EndDate && dto.StartDate <= l.EndDate, token);
            if (overlapping)
                throw new ConflictException("You already have a leave request that overlaps these dates.");

            await EnsureSufficientBalanceAsync(employeeId, leaveType, allocations, token);

            var now = _clock.UtcNow;
            var request = new LeaveRequest
            {
                EmployeeId = employeeId,
                LeaveTypeId = leaveType.Id,
                StartDate = dto.StartDate,
                EndDate = dto.EndDate,
                DayPortion = portion,
                DaySession = portion == LeaveDayPortion.FullDay ? LeaveDaySession.None : dto.DaySession,
                TotalDays = totalDays,
                Reason = dto.Reason,
                Status = LeaveRequestStatus.Pending,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };

            _db.LeaveRequests.Add(request);
            await _db.SaveChangesAsync(token);
            return request.Id;
        }, IsolationLevel.Serializable, ct);

        await _audit.RecordAsync(new AuditEntry
        {
            Action = "Leave.Submitted",
            TargetType = nameof(LeaveRequest),
            TargetId = requestId.ToString(),
            Metadata = $"EmployeeId={employeeId};Days={totalDays}"
        }, ct);

        await _notifications.NotifyRolesAsync(new[] { AppRoles.HrManager, AppRoles.Administrator },
            "New leave request",
            $"{totalDays} day(s) {leaveType.Name} request awaiting review.",
            $"/Leave/Details/{requestId}", NotificationType.LeaveSubmitted, ct);

        return requestId;
    }

    public async Task ApproveAsync(int id, LeaveDecisionDto decision, CancellationToken ct = default)
    {
        var approved = await _transactions.ExecuteAsync(async token =>
        {
            var request = await _db.LeaveRequests
                .Include(l => l.Employee)
                .Include(l => l.LeaveType)
                .FirstOrDefaultAsync(l => l.Id == id, token)
                ?? throw new NotFoundException("Leave request not found.");

            if (request.Status != LeaveRequestStatus.Pending)
                throw new BusinessRuleException($"Only pending requests can be approved. Current status: {request.Status}.");

            if (IsSelf(request.Employee.UserId))
                throw new ForbiddenException("You cannot approve your own leave request.");

            var allocations = await CalculateAllocationsAsync(request.StartDate, request.EndDate, request.DayPortion, token);
            await ApplyBalanceChangeAsync(request, allocations, deduct: true, token);

            var now = _clock.UtcNow;
            request.Status = LeaveRequestStatus.Approved;
            request.DecisionByUserId = _currentUser.UserId;
            request.DecisionByName = _currentUser.DisplayName;
            request.DecisionAtUtc = now;
            request.DecisionComments = decision.Comments;
            request.UpdatedAtUtc = now;

            await _db.SaveChangesAsync(token);
            return new ApprovedLeave(request.Id, request.Employee.UserId, request.LeaveType.Name);
        }, IsolationLevel.Serializable, ct);

        await _audit.RecordAsync(new AuditEntry
        {
            Action = "Leave.Approved",
            TargetType = nameof(LeaveRequest),
            TargetId = id.ToString()
        }, ct);

        if (!string.IsNullOrEmpty(approved.EmployeeUserId))
        {
            await _notifications.NotifyUserAsync(approved.EmployeeUserId, "Leave approved",
                $"Your {approved.LeaveTypeName} request was approved.",
                $"/Leave/Details/{id}", NotificationType.LeaveApproved, ct);
        }
    }

    public async Task RejectAsync(int id, LeaveDecisionDto decision, CancellationToken ct = default)
    {
        var rejected = await _transactions.ExecuteAsync(async token =>
        {
            var request = await _db.LeaveRequests
                .Include(l => l.Employee)
                .Include(l => l.LeaveType)
                .FirstOrDefaultAsync(l => l.Id == id, token)
                ?? throw new NotFoundException("Leave request not found.");

            if (request.Status != LeaveRequestStatus.Pending)
                throw new BusinessRuleException($"Only pending requests can be rejected. Current status: {request.Status}.");

            if (IsSelf(request.Employee.UserId))
                throw new ForbiddenException("You cannot reject your own leave request.");

            if (string.IsNullOrWhiteSpace(decision.Comments))
                throw new BusinessRuleException("A rejection reason is required.");

            var now = _clock.UtcNow;
            request.Status = LeaveRequestStatus.Rejected;
            request.DecisionByUserId = _currentUser.UserId;
            request.DecisionByName = _currentUser.DisplayName;
            request.DecisionAtUtc = now;
            request.DecisionComments = decision.Comments;
            request.UpdatedAtUtc = now;

            await _db.SaveChangesAsync(token);
            return new ApprovedLeave(request.Id, request.Employee.UserId, request.LeaveType.Name);
        }, IsolationLevel.Serializable, ct);

        await _audit.RecordAsync(new AuditEntry
        {
            Action = "Leave.Rejected",
            TargetType = nameof(LeaveRequest),
            TargetId = id.ToString()
        }, ct);

        if (!string.IsNullOrEmpty(rejected.EmployeeUserId))
        {
            await _notifications.NotifyUserAsync(rejected.EmployeeUserId, "Leave rejected",
                $"Your {rejected.LeaveTypeName} request was rejected.",
                $"/Leave/Details/{id}", NotificationType.LeaveRejected, ct);
        }
    }

    public async Task CancelAsync(int id, int? actingEmployeeId, bool isPrivileged, CancellationToken ct = default)
    {
        var today = await GetTodayAsync(ct);
        await _transactions.ExecuteAsync(async token =>
        {
            var request = await _db.LeaveRequests
                .Include(l => l.Employee)
                .Include(l => l.LeaveType)
                .FirstOrDefaultAsync(l => l.Id == id, token)
                ?? throw new NotFoundException("Leave request not found.");

            if (!isPrivileged && actingEmployeeId != request.EmployeeId)
                throw new ForbiddenException("You may only cancel your own leave requests.");

            if (request.Status is LeaveRequestStatus.Rejected or LeaveRequestStatus.Cancelled)
                throw new BusinessRuleException($"This request cannot be cancelled. Current status: {request.Status}.");

            if (request.Status == LeaveRequestStatus.Approved)
            {
                if (request.StartDate <= today)
                    throw new BusinessRuleException("An approved request that has already started cannot be cancelled online.");

                var allocations = await CalculateAllocationsAsync(request.StartDate, request.EndDate, request.DayPortion, token);
                await ApplyBalanceChangeAsync(request, allocations, deduct: false, token);
            }

            request.Status = LeaveRequestStatus.Cancelled;
            request.UpdatedAtUtc = _clock.UtcNow;
            await _db.SaveChangesAsync(token);
            return true;
        }, IsolationLevel.Serializable, ct);

        await _audit.RecordAsync(new AuditEntry
        {
            Action = "Leave.Cancelled",
            TargetType = nameof(LeaveRequest),
            TargetId = id.ToString()
        }, ct);
    }

    public async Task<IReadOnlyList<LeaveBalanceDto>> GetBalancesAsync(int employeeId, int? year = null, CancellationToken ct = default)
    {
        var y = year ?? (await GetTodayAsync(ct)).Year;
        return await _db.LeaveBalances.AsNoTracking()
            .Include(b => b.LeaveType)
            .Where(b => b.EmployeeId == employeeId && b.Year == y && b.LeaveType.IsPaid)
            .OrderBy(b => b.LeaveType.Name)
            .Select(b => new LeaveBalanceDto
            {
                LeaveTypeId = b.LeaveTypeId,
                LeaveTypeName = b.LeaveType.Name,
                Entitlement = b.Entitlement + b.CarriedOverDays,
                Used = b.Used,
                Remaining = b.Entitlement + b.CarriedOverDays - b.Used,
                Year = b.Year
            })
            .ToListAsync(ct);
    }

    public Task<int> GetPendingCountAsync(int? employeeId = null, CancellationToken ct = default)
        => _db.LeaveRequests.CountAsync(l => l.Status == LeaveRequestStatus.Pending
            && (!employeeId.HasValue || l.EmployeeId == employeeId), ct);

    private bool IsSelf(string? ownerUserId)
        => !string.IsNullOrEmpty(ownerUserId) && ownerUserId == _currentUser.UserId;

    public async Task<LeavePreviewDto> PreviewAsync(int employeeId, LeaveRequestFormDto dto, CancellationToken ct = default)
    {
        var today = await GetTodayAsync(ct);
        if (dto.EndDate < dto.StartDate)
            return new LeavePreviewDto { Ok = false, Error = "The end date cannot be before the start date." };
        if (dto.StartDate < today.AddDays(-1))
            return new LeavePreviewDto { Ok = false, Error = "Leave cannot be requested for a date in the past." };

        var leaveType = await _db.LeaveTypes.AsNoTracking().FirstOrDefaultAsync(t => t.Id == dto.LeaveTypeId, ct);
        if (leaveType is null || !leaveType.IsActive)
            return new LeavePreviewDto { Ok = false, Error = "Selected leave type is not available." };

        var portion = ResolvePortion(dto);
        try
        {
            ValidatePortion(dto.StartDate, dto.EndDate, portion, dto.DaySession);
        }
        catch (BusinessRuleException ex)
        {
            return new LeavePreviewDto { Ok = false, Error = ex.Message };
        }

        var workingDays = await CountWorkingDaysAsync(dto.StartDate, dto.EndDate, ct);
        if (workingDays <= 0m)
            return new LeavePreviewDto { Ok = false, Error = "The selected dates contain no working days." };

        var allocations = await CalculateAllocationsAsync(dto.StartDate, dto.EndDate, portion, ct);
        var totalDays = allocations.Values.Sum();

        decimal? remaining = null;
        string? warning = null;

        if (leaveType.IsPaid)
        {
            foreach (var (year, days) in allocations.OrderBy(a => a.Key))
            {
                var balance = await _db.LeaveBalances.AsNoTracking()
                    .FirstOrDefaultAsync(b => b.EmployeeId == employeeId && b.LeaveTypeId == leaveType.Id && b.Year == year, ct);
                var available = balance?.Remaining ?? leaveType.DefaultAnnualEntitlement;

                if (allocations.Count == 1)
                    remaining = available;

                if (available < days)
                {
                    warning = allocations.Count == 1
                        ? $"Only {available:0.#} day(s) of {leaveType.Name} remain; this request needs {days:0.#}."
                        : $"Only {available:0.#} day(s) of {leaveType.Name} remain for {year}; this request needs {days:0.#}.";
                    break;
                }
            }
        }

        return new LeavePreviewDto
        {
            Ok = true,
            LeaveTypeName = leaveType.Name,
            IsPaid = leaveType.IsPaid,
            IsHalfDay = portion == LeaveDayPortion.HalfDay,
            DayPortion = portion,
            DaySession = dto.DaySession,
            WorkingDays = workingDays,
            TotalDays = totalDays,
            Remaining = remaining,
            BalanceWarning = warning
        };
    }

    private async Task<DateOnly> GetTodayAsync(CancellationToken ct)
    {
        var tz = await _settings.GetOrganizationTimeZoneAsync(ct);
        var local = TimeZoneInfo.ConvertTimeFromUtc(_clock.UtcNow, tz);
        return DateOnly.FromDateTime(local);
    }

    private static LeaveDayPortion ResolvePortion(LeaveRequestFormDto dto) => dto.EffectivePortion;

    private static void ValidatePortion(DateOnly start, DateOnly end, LeaveDayPortion portion, LeaveDaySession session)
    {
        if (!Enum.IsDefined(portion))
            throw new BusinessRuleException("Selected working-day portion is not valid.");
        if (session != LeaveDaySession.None && !Enum.IsDefined(session))
            throw new BusinessRuleException("Selected leave session is not valid.");
        if (portion != LeaveDayPortion.FullDay && start != end)
            throw new BusinessRuleException("A partial-day request must start and end on the same date.");
        if (portion == LeaveDayPortion.FullDay && session != LeaveDaySession.None)
            throw new BusinessRuleException("A session can only be selected for a partial-day request.");
    }

    private async Task<decimal> CountWorkingDaysAsync(DateOnly start, DateOnly end, CancellationToken ct)
    {
        var holidayDates = await GetHolidayDatesAsync(start, end, ct);
        return WorkingDayCalculator.CountWorkingDays(start, end, holidayDates);
    }

    private async Task<Dictionary<int, decimal>> CalculateAllocationsAsync(
        DateOnly start, DateOnly end, LeaveDayPortion portion, CancellationToken ct)
    {
        var holidays = await GetHolidayDatesAsync(start, end, ct);
        var factor = (decimal)(int)portion / 100m;
        var allocations = new Dictionary<int, decimal>();

        for (var year = start.Year; year <= end.Year; year++)
        {
            var yearStart = new DateOnly(year, 1, 1);
            if (yearStart < start) yearStart = start;
            var yearEnd = new DateOnly(year, 12, 31);
            if (yearEnd > end) yearEnd = end;
            if (yearStart > yearEnd) continue;

            var days = WorkingDayCalculator.CountWorkingDays(yearStart, yearEnd, holidays);
            if (days > 0) allocations[year] = days * factor;
        }

        return allocations;
    }

    private async Task EnsureSufficientBalanceAsync(int employeeId, LeaveType leaveType,
        IReadOnlyDictionary<int, decimal> allocations, CancellationToken ct)
    {
        if (!leaveType.IsPaid) return;

        foreach (var (year, days) in allocations.OrderBy(a => a.Key))
        {
            var balance = await _db.LeaveBalances.AsNoTracking()
                .FirstOrDefaultAsync(b => b.EmployeeId == employeeId && b.LeaveTypeId == leaveType.Id && b.Year == year, ct);
            var available = balance?.Remaining ?? leaveType.DefaultAnnualEntitlement;
            if (available < days)
            {
                var message = allocations.Count == 1
                    ? $"Insufficient {leaveType.Name} balance. Available: {available} day(s), requested: {days}."
                    : $"Insufficient {leaveType.Name} balance for {year}. Available: {available} day(s), requested: {days}.";
                throw new BusinessRuleException(message);
            }
        }
    }

    private async Task<IReadOnlyList<DateOnly>> GetHolidayDatesAsync(DateOnly start, DateOnly end, CancellationToken ct)
    {
        var holidays = await _db.Holidays.AsNoTracking()
            .Where(h => h.IsRecurringAnnually || (h.Date >= start && h.Date <= end))
            .Select(h => new { h.Date, h.IsRecurringAnnually })
            .ToListAsync(ct);

        var dates = new HashSet<DateOnly>();
        foreach (var holiday in holidays)
        {
            if (!holiday.IsRecurringAnnually)
            {
                dates.Add(holiday.Date);
                continue;
            }

            for (var year = start.Year; year <= end.Year; year++)
            {
                var day = Math.Min(holiday.Date.Day, DateTime.DaysInMonth(year, holiday.Date.Month));
                var occurrence = new DateOnly(year, holiday.Date.Month, day);
                if (occurrence >= start && occurrence <= end) dates.Add(occurrence);
            }
        }

        return dates.ToList();
    }

    private async Task ApplyBalanceChangeAsync(LeaveRequest request,
        IReadOnlyDictionary<int, decimal> allocations, bool deduct, CancellationToken ct)
    {
        if (!request.LeaveType.IsPaid) return;

        foreach (var (year, days) in allocations.OrderBy(a => a.Key))
        {
            var balance = await _db.LeaveBalances
                .FirstOrDefaultAsync(b => b.EmployeeId == request.EmployeeId
                    && b.LeaveTypeId == request.LeaveTypeId && b.Year == year, ct);

            if (balance is null)
            {
                if (!deduct) continue;

                balance = new LeaveBalance
                {
                    EmployeeId = request.EmployeeId,
                    LeaveTypeId = request.LeaveTypeId,
                    Year = year,
                    Entitlement = request.LeaveType.DefaultAnnualEntitlement,
                    Used = 0m,
                    CreatedAtUtc = _clock.UtcNow,
                    UpdatedAtUtc = _clock.UtcNow
                };
                _db.LeaveBalances.Add(balance);
            }

            if (deduct)
            {
                if (balance.Remaining < days)
                    throw new BusinessRuleException(
                        $"Insufficient balance to approve. Available: {balance.Remaining} day(s), requested: {days}.");
                balance.Used += days;
            }
            else
            {
                balance.Used = Math.Max(0m, balance.Used - days);
            }

            balance.UpdatedAtUtc = _clock.UtcNow;
        }
    }

    private sealed record ApprovedLeave(int Id, string? EmployeeUserId, string LeaveTypeName);
}
