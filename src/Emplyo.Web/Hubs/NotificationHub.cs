using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace Emplyo.Web.Hubs;

/// <summary>
/// Authenticated push channel for in-app notifications. Clients only receive
/// messages addressed to their own user id (see <c>SignalRRealtimeNotifier</c>).
/// </summary>
[Authorize]
public class NotificationHub : Hub
{
}
