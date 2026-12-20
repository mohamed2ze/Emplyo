using Emplyo.Application.Common.Interfaces;
using Emplyo.Application.Common.Models;
using Emplyo.Domain.Entities;
using Emplyo.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace Emplyo.Application.Auditing;

public class DataRetentionOptions
{
    /// <summary>Days to keep audit-log entries. Default: 730 (2 years).</summary>
    public int AuditLogRetentionDays { get; set; } = 730;

    /// <summary>Days to keep notifications. Default: 180.</summary>
    public int NotificationRetentionDays { get; set; } = 180;
}

public class RetentionResultDto
{
    public int DeletedAuditLogs { get; set; }
    public int DeletedNotifications { get; set; }
    public int DeletedSentOutboxMessages { get; set; }
    public IReadOnlyList<string> Messages { get; set; } = Array.Empty<string>();
}

public class ExportResultDto
{
    public string FileName { get; set; } = string.Empty;
    public byte[] Content { get; set; } = Array.Empty<byte>();
}

public interface IDataRetentionService
{
    /// <summary>
    /// Deletes audit-log entries, notifications, and delivered outbox messages older
    /// than the configured retention windows. Runs only through the maintenance CLI;
    /// never automatically at startup.
    /// </summary>
    Task<RetentionResultDto> ApplyAsync(CancellationToken ct = default);
}

public interface IDataExportService
{
    /// <summary>
    /// Produces a complete GDPR-style export of one employee's stored data as CSV
    /// records, for data-subject access requests. Must be invoked by an operator
    /// with HR/Admin rights on the requesting employee's behalf.
    /// </summary>
    Task<ExportResultDto> ExportEmployeeAsync(int employeeId, CancellationToken ct = default);
}

public class DataRetentionService : IDataRetentionService
{
    private readonly IApplicationDbContext _db;
    private readonly IAuditService _audit;
    private readonly IDateTimeProvider _clock;
    private readonly DataRetentionOptions _options;

    public DataRetentionService(IApplicationDbContext db, IAuditService audit, IDateTimeProvider clock,
        DataRetentionOptions options)
    {
        _db = db;
        _audit = audit;
        _clock = clock;
        _options = options;
    }

    public async Task<RetentionResultDto> ApplyAsync(CancellationToken ct = default)
    {
        var cutoff = _clock.UtcNow;

        var auditCutoff = cutoff.AddDays(-Math.Max(30, _options.AuditLogRetentionDays));
        var oldAuditLogs = await _db.AuditLogs.Where(a => a.TimestampUtc < auditCutoff).ToListAsync(ct);
        _db.AuditLogs.RemoveRange(oldAuditLogs);

        var notificationCutoff = cutoff.AddDays(-Math.Max(30, _options.NotificationRetentionDays));
        var oldNotifications = await _db.Notifications.Where(n => n.CreatedAtUtc < notificationCutoff).ToListAsync(ct);
        _db.Notifications.RemoveRange(oldNotifications);

        // Only delivered (or permanently failed) outbox rows are deletable; pending
        // rows are still owed to their recipients.
        var sentOutbox = await _db.EmailOutboxMessages
            .Where(m => m.SentAtUtc != null && m.SentAtUtc < notificationCutoff)
            .ToListAsync(ct);
        _db.EmailOutboxMessages.RemoveRange(sentOutbox);

        await _db.SaveChangesAsync(ct);

        var result = new RetentionResultDto
        {
            DeletedAuditLogs = oldAuditLogs.Count,
            DeletedNotifications = oldNotifications.Count,
            DeletedSentOutboxMessages = sentOutbox.Count
        };

        await _audit.RecordAsync(new AuditEntry
        {
            Action = "Retention.Applied",
            TargetType = "DataRetention",
            TargetId = "retention",
            Metadata = $"AuditLogs={result.DeletedAuditLogs};Notifications={result.DeletedNotifications};Outbox={result.DeletedSentOutboxMessages}"
        }, ct);

        result.Messages = new[]
        {
            $"Deleted {result.DeletedAuditLogs} audit log(s), {result.DeletedNotifications} notification(s), and " +
            $"{result.DeletedSentOutboxMessages} delivered outbox message(s)."
        };
        return result;
    }
}

public class DataExportService : IDataExportService
{
    private readonly IApplicationDbContext _db;

    public DataExportService(IApplicationDbContext db) => _db = db;

    public async Task<ExportResultDto> ExportEmployeeAsync(int employeeId, CancellationToken ct = default)
    {
        var employee = await _db.Employees.AsNoTracking()
            .Include(e => e.Department)
            .Include(e => e.Position)
            .FirstOrDefaultAsync(e => e.Id == employeeId, ct);
        if (employee is null)
            throw new Emplyo.Domain.Exceptions.NotFoundException("Employee not found.");

        var lines = new List<string>
        {
            "Section,Field,Value",
            Csv("Employee", "EmployeeNumber", employee.EmployeeNumber),
            Csv("Employee", "FirstName", employee.FirstName),
            Csv("Employee", "LastName", employee.LastName),
            Csv("Employee", "WorkEmail", employee.WorkEmail),
            Csv("Employee", "PhoneNumber", employee.PhoneNumber),
            Csv("Employee", "Department", employee.Department?.Name),
            Csv("Employee", "Position", employee.Position?.Title),
            Csv("Employee", "EmploymentType", employee.EmploymentType.ToString()),
            Csv("Employee", "EmploymentStatus", employee.EmploymentStatus.ToString()),
            Csv("Employee", "HireDate", employee.HireDate.ToString("yyyy-MM-dd")),
            Csv("Employee", "TerminationDate", employee.TerminationDate?.ToString("yyyy-MM-dd")),
            Csv("Employee", "WorkLocation", employee.WorkLocation),
            Csv("Employee", "AddressLine", employee.AddressLine),
            Csv("Employee", "City", employee.City),
            Csv("Employee", "Country", employee.Country),
            Csv("Employee", "EmergencyContactName", employee.EmergencyContactName),
            Csv("Employee", "EmergencyContactPhone", employee.EmergencyContactPhone),
            Csv("Employee", "AnnualCompensation", employee.AnnualCompensation?.ToString("0.##"))
        };

        var balances = await _db.LeaveBalances.AsNoTracking()
            .Where(b => b.EmployeeId == employeeId)
            .OrderBy(b => b.Year).ThenBy(b => b.LeaveTypeId)
            .ToListAsync(ct);
        foreach (var balance in balances)
        {
            lines.Add(Csv("LeaveBalance", $"{balance.Year} entitlement", (balance.Entitlement + balance.CarriedOverDays).ToString("0.##")));
            lines.Add(Csv("LeaveBalance", $"{balance.Year} carried over", balance.CarriedOverDays.ToString("0.##")));
            lines.Add(Csv("LeaveBalance", $"{balance.Year} used", balance.Used.ToString("0.##")));
        }

        var leaveRequests = await _db.LeaveRequests.AsNoTracking()
            .Where(l => l.EmployeeId == employeeId)
            .OrderBy(l => l.StartDate)
            .ToListAsync(ct);
        foreach (var request in leaveRequests)
        {
            lines.Add(Csv("LeaveRequest", $"{request.StartDate:yyyy-MM-dd}..{request.EndDate:yyyy-MM-dd}",
                $"{request.LeaveTypeId}|{request.TotalDays:0.##}|{request.Status}"));
        }

        var attendance = await _db.AttendanceRecords.AsNoTracking()
            .Where(a => a.EmployeeId == employeeId)
            .OrderBy(a => a.WorkDate)
            .ToListAsync(ct);
        foreach (var record in attendance)
        {
            lines.Add(Csv("Attendance", record.WorkDate.ToString("yyyy-MM-dd"),
                $"{record.Status}|in={record.ClockInUtc:HH:mm}|out={record.ClockOutUtc:HH:mm}"));
        }

        var documents = await _db.EmployeeDocuments.AsNoTracking()
            .Where(d => d.EmployeeId == employeeId)
            .OrderBy(d => d.UploadedAtUtc)
            .ToListAsync(ct);
        foreach (var document in documents)
        {
            lines.Add(Csv("Document", document.UploadedAtUtc.ToString("yyyy-MM-dd"),
                $"{document.Title}|{document.OriginalFileName}|{document.Category}"));
        }

        var content = System.Text.Encoding.UTF8.GetBytes("\uFEFF" + string.Join("\r\n", lines) + "\r\n");
        return new ExportResultDto
        {
            FileName = $"emplyo-export-{employee.EmployeeNumber}-{DateTime.UtcNow:yyyyMMdd-HHmm}.csv",
            Content = content
        };
    }

    private static string Csv(string section, string field, string? value)
    {
        string Escape(string? text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var needsQuoting = text.Contains(',') || text.Contains('"') || text.Contains('\n') || text.Contains('\r');
            var escaped = text.Replace("\"", "\"\"");
            return needsQuoting ? $"\"{escaped}\"" : escaped;
        }

        return $"{section},{Escape(field)},{Escape(value)}";
    }
}
