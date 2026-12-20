using Emplyo.Domain.Enums;

namespace Emplyo.Domain.Entities;

/// <summary>
/// Durable queue entry for outbound email. The row is the payload; a hosted
/// background service drains it asynchronously with retry/backoff.
/// </summary>
public class EmailOutboxMessage
{
    public int Id { get; set; }
    public string ToEmail { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    public string HtmlBody { get; set; } = string.Empty;

    public EmailOutboxStatus Status { get; set; } = EmailOutboxStatus.Pending;
    public int Attempts { get; set; }
    public DateTime NextAttemptAtUtc { get; set; } = DateTime.UtcNow;
    public string? LastError { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? ProcessedAtUtc { get; set; }
    public DateTime? SentAtUtc { get; set; }
    public byte[]? RowVersion { get; set; }
}
