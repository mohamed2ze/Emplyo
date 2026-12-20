using Emplyo.Application.Common.Interfaces;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using MimeKit;

namespace Emplyo.Infrastructure.Services;

public class EmailOptions
{
    public bool Enabled { get; set; }
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 587;
    public bool UseSsl { get; set; } = true;
    public string? UserName { get; set; }
    public string? Password { get; set; }
    public string FromAddress { get; set; } = "no-reply@emplyo.local";
    public string FromName { get; set; } = "Emplyo";
    public int TimeoutSeconds { get; set; } = 30;
}

/// <summary>
/// MailKit-backed SMTP transport. Delivery failures are logged and rethrown so
/// the durable outbox can retry with backoff. When email is disabled delivery
/// is suppressed as a successful no-op.
/// </summary>
public class MailKitEmailSender : IAppEmailSender
{
    private readonly EmailOptions _options;
    private readonly ILogger<MailKitEmailSender> _logger;

    public MailKitEmailSender(EmailOptions options, ILogger<MailKitEmailSender> logger)
    {
        _options = options;
        _logger = logger;
    }

    public bool IsEnabled => _options.Enabled;

    public async Task SendAsync(string toEmail, string subject, string htmlBody, CancellationToken ct = default)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation(
                "Email delivery is not configured. Suppressed notification email (subject: {Subject}).",
                subject);
            return;
        }

        if (string.IsNullOrWhiteSpace(_options.Host))
        {
            _logger.LogWarning("Email is enabled but no SMTP host is configured. Email not sent.");
            return;
        }

        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(_options.FromName, _options.FromAddress));
        message.To.Add(MailboxAddress.Parse(toEmail));
        message.Subject = subject;

        var body = new BodyBuilder { HtmlBody = htmlBody };
        message.Body = body.ToMessageBody();

        try
        {
            using var client = new SmtpClient
            {
                Timeout = TimeSpan.FromSeconds(Math.Max(1, _options.TimeoutSeconds)).TotalMilliseconds > int.MaxValue
                    ? int.MaxValue
                    : (int)TimeSpan.FromSeconds(Math.Max(1, _options.TimeoutSeconds)).TotalMilliseconds
            };
            await client.ConnectAsync(
                _options.Host,
                _options.Port,
                _options.UseSsl ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.None,
                ct);

            if (!string.IsNullOrEmpty(_options.UserName))
                await client.AuthenticateAsync(_options.UserName, _options.Password ?? string.Empty, ct);

            await client.SendAsync(new MailKit.Net.Smtp.SmtpSendRequest(message), ct);
            await client.DisconnectAsync(true, ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send email to recipient.");
            throw;
        }
    }
}
