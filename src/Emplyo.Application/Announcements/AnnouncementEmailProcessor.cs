using Emplyo.Application.Common.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Emplyo.Application.Announcements;

/// <summary>
/// Drains announcement notification emails into the durable outbox. When email is
/// disabled this processor does nothing; announcements remain visible in-app.
/// </summary>
public sealed class AnnouncementEmailProcessorOptions
{
    /// <summary>Seconds between passes. Default: 60.</summary>
    public int PollIntervalSeconds { get; set; } = 60;

    /// <summary>Maximum announcements processed per pass.</summary>
    public int BatchSize { get; set; } = 10;
}

public sealed class AnnouncementEmailProcessor : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly AnnouncementEmailProcessorOptions _options;
    private readonly ILogger<AnnouncementEmailProcessor> _logger;

    public AnnouncementEmailProcessor(
        IServiceScopeFactory scopeFactory,
        AnnouncementEmailProcessorOptions options,
        ILogger<AnnouncementEmailProcessor> logger)
    {
        _scopeFactory = scopeFactory;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var announcements = scope.ServiceProvider.GetRequiredService<IAnnouncementService>();
                await announcements.QueueNewAnnouncementEmailsAsync(_options.BatchSize, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Announcement email processing cycle failed.");
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, _options.PollIntervalSeconds)), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
