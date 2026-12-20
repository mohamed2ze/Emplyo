using Emplyo.Application.Auditing;
using Emplyo.Domain.Entities;
using Emplyo.Domain.Enums;
using Emplyo.Domain.Exceptions;
using Emplyo.Infrastructure.Persistence;
using Emplyo.UnitTests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Emplyo.UnitTests;

public class DataRetentionAndExportTests
{
    private static readonly DateTime Now = new(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Retention_deletes_only_expired_rows_and_keeps_pending_outbox()
    {
        using var db = TestDb.Create();
        var audit = new FakeAudit();
        var clock = new FakeClock { UtcNow = Now };
        var service = new DataRetentionService(db, audit, clock,
            new DataRetentionOptions { AuditLogRetentionDays = 30, NotificationRetentionDays = 30 });

        db.AuditLogs.AddRange(
            new AuditLog { Action = "Old.Action", TargetType = "T", TimestampUtc = Now.AddDays(-40) },
            new AuditLog { Action = "New.Action", TargetType = "T", TimestampUtc = Now.AddDays(-5) });
        db.Notifications.AddRange(
            new Notification { UserId = "u1", Title = "Old", Message = "m", CreatedAtUtc = Now.AddDays(-40) },
            new Notification { UserId = "u1", Title = "New", Message = "m", CreatedAtUtc = Now.AddDays(-5) });
        db.EmailOutboxMessages.AddRange(
            new EmailOutboxMessage
            {
                ToEmail = "a@test.local",
                Subject = "s",
                HtmlBody = "b",
                Status = EmailOutboxStatus.Sent,
                CreatedAtUtc = Now.AddDays(-60),
                SentAtUtc = Now.AddDays(-40)
            },
            new EmailOutboxMessage
            {
                ToEmail = "b@test.local",
                Subject = "s",
                HtmlBody = "b",
                Status = EmailOutboxStatus.Pending,
                CreatedAtUtc = Now.AddDays(-60)
            });
        await db.SaveChangesAsync();

        var result = await service.ApplyAsync();

        Assert.Equal(1, result.DeletedAuditLogs);
        Assert.Equal(1, result.DeletedNotifications);
        Assert.Equal(1, result.DeletedSentOutboxMessages);
        Assert.Equal("New.Action", (await db.AuditLogs.SingleAsync()).Action);
        Assert.Equal("New", (await db.Notifications.SingleAsync()).Title);
        Assert.Equal(EmailOutboxStatus.Pending, (await db.EmailOutboxMessages.SingleAsync()).Status);
        Assert.Contains("Retention.Applied", audit.Recorded);
    }

    [Fact]
    public async Task Export_collects_employee_sections_and_escapes_csv()
    {
        using var db = TestDb.Create();
        var dept = await Seed.DepartmentAsync(db, "R&D");
        var position = await Seed.PositionAsync(db, "Engineer", dept.Id);
        var type = await Seed.LeaveTypeAsync(db, "Annual Leave", 20);
        var employee = await Seed.EmployeeAsync(db, "EMP-1", "emp@test.local");
        employee.FirstName = "Ada, \"Countess\"";
        employee.DepartmentId = dept.Id;
        employee.PositionId = position.Id;
        await db.SaveChangesAsync();
        await Seed.BalanceAsync(db, employee.Id, type.Id, 2026, 20m, used: 3m);
        await Seed.LeaveRequestAsync(db, employee.Id, type.Id, new DateOnly(2026, 7, 1), new DateOnly(2026, 7, 3),
            LeaveRequestStatus.Approved, 3m);
        db.AttendanceRecords.Add(new AttendanceRecord
        {
            EmployeeId = employee.Id,
            WorkDate = new DateOnly(2026, 7, 1),
            ClockInUtc = Now.AddHours(-4),
            ClockOutUtc = Now.AddHours(-1),
            Status = AttendanceStatus.Present
        });
        db.EmployeeDocuments.Add(new EmployeeDocument
        {
            EmployeeId = employee.Id,
            Title = "Contract",
            StoredFileName = "stored.pdf",
            OriginalFileName = "contract.pdf",
            ContentType = "application/pdf",
            Category = DocumentCategory.Contract,
            UploadedAtUtc = Now
        });
        await db.SaveChangesAsync();

        var export = await new DataExportService(db).ExportEmployeeAsync(employee.Id);
        var text = System.Text.Encoding.UTF8.GetString(export.Content);

        Assert.StartsWith("\uFEFFSection,Field,Value", text);
        Assert.Contains("Employee,EmployeeNumber,EMP-1", text);
        Assert.Contains("\"Ada, \"\"Countess\"\"\"", text);
        Assert.Contains("LeaveBalance,2026 entitlement,20", text);
        Assert.Contains("LeaveBalance,2026 used,3", text);
        Assert.Contains("LeaveRequest,2026-07-01..2026-07-03", text);
        Assert.Contains("Attendance,2026-07-01", text);
        Assert.Contains("Document,", text);
        Assert.Contains("Contract", text);
        Assert.Contains("EMP-1", export.FileName);
    }

    [Fact]
    public async Task Export_throws_not_found_for_an_unknown_employee()
    {
        using var db = TestDb.Create();
        await Assert.ThrowsAsync<NotFoundException>(() => new DataExportService(db).ExportEmployeeAsync(999));
    }
}
