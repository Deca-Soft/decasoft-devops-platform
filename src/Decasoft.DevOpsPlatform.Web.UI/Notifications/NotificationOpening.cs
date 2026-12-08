using Decasoft.DevOpsPlatform.Application.Notifications;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Domain.Notifications;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Web.UI.Notifications;

internal static class NotificationOpening
{
    // Navigation to the request goes on through the link; the mark is the reader's own state and needs no wait.
    public static async Task MarkReadAsync(IOperationRunner runner, NotificationItemDto item, ILogger logger)
    {
        if (item.State != NotificationState.Unread)
        {
            return;
        }

        try
        {
            await runner.RunAsync<NotificationInbox>((s, ct) => s.MarkReadAsync(item.NotificationId, ct), CancellationToken.None);
        }
#pragma warning disable CA1031 // An exception escaping a handler would end the user's circuit.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            NotificationsLog.MarkFailed(logger, exception.GetType().Name);
        }
    }
}
