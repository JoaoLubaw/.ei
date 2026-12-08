namespace Pontuei.Api.Interfaces.Services;

public interface IPushNotificationService
{
    /// <summary>
    /// Sends a push notification to a device.
    /// Returns <c>false</c> when the device token is no longer valid (app uninstalled / token rotated),
    /// so the caller can stop using it. Throws on other failures.
    /// </summary>
    Task<bool> SendAsync(string deviceToken, string title, string body, CancellationToken cancellationToken = default);
}
