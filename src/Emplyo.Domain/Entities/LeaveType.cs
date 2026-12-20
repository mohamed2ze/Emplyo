namespace Emplyo.Domain.Entities;

public class LeaveType
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public bool IsPaid { get; set; } = true;
    public decimal DefaultAnnualEntitlement { get; set; }
    public bool RequiresApproval { get; set; } = true;
    public bool IsActive { get; set; } = true;

    /// <summary>
    /// Maximum unused days that may be carried into the next calendar year by
    /// the explicit <c>rollover-leave</c> maintenance command. Zero disables carry-over.
    /// </summary>
    public decimal MaxCarryOverDays { get; set; }

    /// <summary>
    /// When true, the initial-year entitlement for employees hired during the
    /// year is prorated by the number of months remaining (including the hire month).
    /// </summary>
    public bool ProrateFirstYear { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;

    public ICollection<LeaveRequest> LeaveRequests { get; set; } = new List<LeaveRequest>();
    public ICollection<LeaveBalance> LeaveBalances { get; set; } = new List<LeaveBalance>();
}
