using Emplyo.Application.Common.Interfaces;
using Emplyo.Domain.Enums;
using Emplyo.Web.Hubs;
using Microsoft.AspNetCore.SignalR;

namespace Emplyo.Web.Services;

/// <summary>
/// Delivers persisted notifications to connected clients through SignalR. Realtime
/// delivery is best-effort: the notification is already stored in the database, so
/// a delivery failure only means the badge updates on the next page load.
/// </summary>
public class SignalRRealtimeNotifier : IRealtimeNotifier
{
    private readonly IHubContext<NotificationHub> _hub;
    private readonly ILogger<SignalRRealtimeNotifier> _logger;

    public SignalRRealtimeNotifier(IHubContext<NotificationHub> hub, ILogger<SignalRRealtimeNotifier> logger)
    {
        _hub = hub;
        _logger = logger;
    }

    public async Task NotifyUserAsync(string userId, string title, string message, string? url, NotificationType type,
        CancellationToken ct = default)
    {
        try
        {
            await _hub.Clients.User(userId).SendAsync("notification", new
            {
                title,
                message,
                url,
                type = type.ToString(),
                createdAtUtc = DateTime.UtcNow
            }, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Realtime notification delivery failed for user {UserId}.", userId);
        }
    }
}
