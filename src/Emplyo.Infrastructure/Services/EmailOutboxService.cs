using System.Data;
using Emplyo.Application.Common.Interfaces;
using Emplyo.Domain.Entities;
using Emplyo.Domain.Enums;
using Emplyo.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Emplyo.Infrastructure.Services;

public class EmailOutboxOptions
{
    public int MaxAttempts { get; set; } = 5;
    public int BatchSize { get; set; } = 20;
    public int PollIntervalSeconds { get; set; } = 10;
    public int BaseRetryDelaySeconds { get; set; } = 60;
    public int ProcessingTimeoutMinutes { get; set; } = 5;
}

public sealed class EmailOutboxService : IEmailQueue
{
    private readonly AppDbContext _db;
    private readonly IAppEmailSender _sender;
    private readonly IDateTimeProvider _clock;
    private readonly ITransactionRunner _transactions;
    private readonly EmailOutboxOptions _options;
    private readonly ILogger<EmailOutboxService> _logger;

    public EmailOutboxService(
        AppDbContext db,
        IAppEmailSender sender,
        IDateTimeProvider clock,
        ITransactionRunner transactions,
        EmailOutboxOptions options,
        ILogger<EmailOutboxService> logger)
    {
        _db = db;
        _sender = sender;
        _clock = clock;
        _transactions = transactions;
        _options = options;
        _logger = logger;
    }

    public async Task EnqueueAsync(string toEmail, string subject, string htmlBody, CancellationToken ct = default)
    {
        var now = _clock.UtcNow;
        _db.EmailOutboxMessages.Add(new EmailOutboxMessage
        {
            ToEmail = toEmail,
            Subject = subject,
            HtmlBody = htmlBody,
            Status = EmailOutboxStatus.Pending,
            NextAttemptAtUtc = now,
            CreatedAtUtc = now
        });
        await _db.SaveChangesAsync(ct);
    }

    public async Task<int> ProcessPendingAsync(int maxMessages = 20, CancellationToken ct = default)
    {
        if (!_sender.IsEnabled) return 0;

        var batchSize = maxMessages > 0 ? maxMessages : Math.Max(1, _options.BatchSize);
        var now = _clock.UtcNow;
        var leaseUntil = now.AddMinutes(Math.Max(1, _options.ProcessingTimeoutMinutes));

        var claimed = await _transactions.ExecuteAsync(async token =>
        {
            var messages = await _db.EmailOutboxMessages
                .Where(m => (m.Status == EmailOutboxStatus.Pending || m.Status == EmailOutboxStatus.Processing)
                    && m.NextAttemptAtUtc <= now)
                .OrderBy(m => m.Id)
                .Take(batchSize)
                .ToListAsync(token);

            foreach (var message in messages)
            {
                message.Status = EmailOutboxStatus.Processing;
                message.NextAttemptAtUtc = leaseUntil;
            }
            if (messages.Count > 0)
                await _db.SaveChangesAsync(token);

            return messages.Select(m => new ClaimedMessage(m.Id, m.ToEmail, m.Subject, m.HtmlBody, m.Attempts)).ToList();
        }, IsolationLevel.Serializable, ct);

        if (claimed.Count == 0) return 0;

        var sentCount = 0;
        foreach (var message in claimed)
        {
            try
            {
                await _sender.SendAsync(message.ToEmail, message.Subject, message.HtmlBody, ct);
                await CompleteAsync(message.Id, succeeded: true, error: null, message.Attempts + 1, ct);
                sentCount++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Email outbox delivery failed for message {MessageId}.", message.Id);
                var attempts = message.Attempts + 1;
                await CompleteAsync(message.Id, succeeded: false, error: ex.Message, attempts, ct);
            }
        }

        return sentCount;
    }

    private async Task CompleteAsync(int id, bool succeeded, string? error, int attempts, CancellationToken ct)
    {
        var message = await _db.EmailOutboxMessages.FirstOrDefaultAsync(m => m.Id == id, ct);
        if (message is null) return;

        var now = _clock.UtcNow;
        message.Attempts = attempts;
        message.LastError = error is null ? null : error.Length > 1000 ? error[..1000] : error;

        if (succeeded)
        {
            message.Status = EmailOutboxStatus.Sent;
            message.SentAtUtc = now;
            message.ProcessedAtUtc = now;
            message.NextAttemptAtUtc = now;
        }
        else if (attempts >= Math.Max(1, _options.MaxAttempts))
        {
            message.Status = EmailOutboxStatus.Failed;
            message.ProcessedAtUtc = now;
            message.NextAttemptAtUtc = now;
        }
        else
        {
            message.Status = EmailOutboxStatus.Pending;
            var delaySeconds = Math.Max(1, _options.BaseRetryDelaySeconds) * Math.Pow(2, Math.Max(0, attempts - 1));
            message.NextAttemptAtUtc = now.AddSeconds(Math.Min(delaySeconds, TimeSpan.FromDays(1).TotalSeconds));
        }

        await _db.SaveChangesAsync(ct);
    }

    private sealed record ClaimedMessage(int Id, string ToEmail, string Subject, string HtmlBody, int Attempts);
}
