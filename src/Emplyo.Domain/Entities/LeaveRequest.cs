using Emplyo.Domain.Enums;

namespace Emplyo.Domain.Entities;

public class LeaveRequest
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public Employee Employee { get; set; } = null!;
    public int LeaveTypeId { get; set; }
    public LeaveType LeaveType { get; set; } = null!;

    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }

    /// <summary>
    /// Portion of a working day for single-day requests. Multi-day requests are
    /// always full days. Persisted as an integer percentage.
    /// </summary>
    public LeaveDayPortion DayPortion { get; set; } = LeaveDayPortion.FullDay;

    /// <summary>Optional AM/PM marker for half-day requests.</summary>
    public LeaveDaySession DaySession { get; set; } = LeaveDaySession.None;

    /// <summary>
    /// Backwards-compatible view of <see cref="DayPortion"/> for callers and
    /// older tests. Not mapped to the database.
    /// </summary>
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public bool IsHalfDay
    {
        get => DayPortion == LeaveDayPortion.HalfDay;
        set
        {
            if (value) DayPortion = LeaveDayPortion.HalfDay;
            else if (DayPortion == LeaveDayPortion.HalfDay) DayPortion = LeaveDayPortion.FullDay;
        }
    }

    public decimal TotalDays { get; set; }
    public string? Reason { get; set; }

    public LeaveRequestStatus Status { get; set; } = LeaveRequestStatus.Pending;
    public string? DecisionByUserId { get; set; }
    public string? DecisionByName { get; set; }
    public DateTime? DecisionAtUtc { get; set; }
    public string? DecisionComments { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public byte[]? RowVersion { get; set; }
}
