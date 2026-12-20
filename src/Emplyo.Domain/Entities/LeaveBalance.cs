namespace Emplyo.Domain.Entities;

public class LeaveBalance
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public Employee Employee { get; set; } = null!;
    public int LeaveTypeId { get; set; }
    public LeaveType LeaveType { get; set; } = null!;
    public int Year { get; set; }
    public decimal Entitlement { get; set; }

    /// <summary>Unused days carried over from <see cref="CarriedOverFromYear"/>.</summary>
    public decimal CarriedOverDays { get; set; }

    /// <summary>Source year of the current carry-over, used to make rollover idempotent.</summary>
    public int? CarriedOverFromYear { get; set; }

    public decimal Used { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public byte[]? RowVersion { get; set; }

    public decimal Remaining => Entitlement + CarriedOverDays - Used;
}
