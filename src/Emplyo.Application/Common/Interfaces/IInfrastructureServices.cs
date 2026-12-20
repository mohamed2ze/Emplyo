using System.Data;
using Emplyo.Application.Common.Models;
using Emplyo.Domain.Enums;

namespace Emplyo.Application.Common.Interfaces;

/// <summary>
/// Thrown when a request loses an optimistic-concurrency race or conflicts with
/// an existing record. Mapped to HTTP 409 by the web layer.
/// </summary>
public interface ITransactionRunner
{
    Task<T> ExecuteAsync<T>(
        Func<CancellationToken, Task<T>> action,
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        CancellationToken ct = default);

    Task ExecuteAsync(
        Func<CancellationToken, Task> action,
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        CancellationToken ct = default);
}

public sealed record MalwareScanResult(bool IsClean, string? ThreatName = null)
{
    public static MalwareScanResult Clean { get; } = new(true);
    public static MalwareScanResult Infected(string? threatName) => new(false, threatName);
}

public interface IMalwareScanner
{
    Task<MalwareScanResult> ScanAsync(Stream content, string fileName, CancellationToken ct = default);
}

/// <summary>
/// Durable outbound email queue. Messages are persisted first and delivered
/// asynchronously by a background processor with retry/backoff.
/// </summary>
public interface IEmailQueue
{
    Task EnqueueAsync(string toEmail, string subject, string htmlBody, CancellationToken ct = default);
    Task<int> ProcessPendingAsync(int maxMessages = 20, CancellationToken ct = default);
}

/// <summary>
/// Pushes a freshly persisted notification to any connected client for the user
/// (implemented with SignalR in the web layer). Failures must never break the
/// originating business operation; the notification is already stored in the DB.
/// </summary>
public interface IRealtimeNotifier
{
    Task NotifyUserAsync(string userId, string title, string message, string? url, NotificationType type,
        CancellationToken ct = default);
}
