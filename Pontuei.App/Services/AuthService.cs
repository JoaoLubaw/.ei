using Plugin.Firebase.CloudMessaging;
using Pontuei.Shared.Dtos.Requests;
using Pontuei.Shared.Dtos.Responses;

namespace Pontuei.App.Services;

/// <summary>
/// App-wide authentication state:
/// - Persists the access token, refresh token, user id and session id in SecureStorage.
/// - Exposes static properties so ApiClient can inject the Bearer token without DI.
/// - Registers the device's FCM token with the current session.
/// </summary>
public static class AuthService
{
    private const string KeyAccessToken = "auth_access_token";
    private const string KeyRefreshToken = "auth_refresh_token";
    private const string KeyUserId = "auth_user_id";
    private const string KeySessionId = "auth_session_id";

    private static Task? _initializeTask;

    // ── Memory state (loaded once at startup) ──────────────────
    public static string? AccessToken { get; private set; }
    public static string? RefreshToken { get; private set; }
    public static Guid? CurrentUserId { get; private set; }
    public static Guid? CurrentSessionId { get; private set; }

    public static bool IsAuthenticated => !string.IsNullOrEmpty(AccessToken);

    // ── Initialization ─────────────────

    /// <summary>
    /// Loads the tokens, user id and session id from SecureStorage into memory.
    /// Safe to call from several places: the load runs only once.
    /// </summary>
    public static Task InitializeAsync() => _initializeTask ??= LoadAsync();

    private static async Task LoadAsync()
    {
        try
        {
            AccessToken = await SecureStorage.Default.GetAsync(KeyAccessToken);
            RefreshToken = await SecureStorage.Default.GetAsync(KeyRefreshToken);

            string? rawUserId = await SecureStorage.Default.GetAsync(KeyUserId);
            CurrentUserId = Guid.TryParse(rawUserId, out Guid userId) ? userId : null;

            string? rawSessionId = await SecureStorage.Default.GetAsync(KeySessionId);
            CurrentSessionId = Guid.TryParse(rawSessionId, out Guid sessionId) ? sessionId : null;
        }
        catch (Exception ex)
        {
            // SecureStorage can fail if its key was lost (e.g. restored backup): start logged out.
            System.Diagnostics.Debug.WriteLine($"[AuthService] Failed to load session: {ex.Message}");
            SecureStorage.Default.RemoveAll();
            AccessToken = RefreshToken = null;
            CurrentUserId = CurrentSessionId = null;
        }
    }

    // ── Persistence (after login/refresh) ─────────────────────────────────

    /// <summary>
    /// Saves the returned tokens to SecureStorage and memory.
    /// </summary>
    public static async Task SaveSessionAsync(LoginResponseDto loginResponse)
    {
        AccessToken = loginResponse.AccessToken;
        RefreshToken = loginResponse.RefreshToken;
        CurrentUserId = loginResponse.User.UserId;
        CurrentSessionId = loginResponse.SessionId;

        await SecureStorage.Default.SetAsync(KeyAccessToken, loginResponse.AccessToken);
        await SecureStorage.Default.SetAsync(KeyRefreshToken, loginResponse.RefreshToken);
        await SecureStorage.Default.SetAsync(KeyUserId, loginResponse.User.UserId.ToString());
        await SecureStorage.Default.SetAsync(KeySessionId, loginResponse.SessionId.ToString());
    }

    // ── Logout ────────────────────────────────────────────────────────────

    /// <summary>
    /// Clears the tokens from memory and SecureStorage.
    /// </summary>
    public static Task LogoutAsync()
    {
        AccessToken = null;
        RefreshToken = null;
        CurrentUserId = null;
        CurrentSessionId = null;

        SecureStorage.Default.Remove(KeyAccessToken);
        SecureStorage.Default.Remove(KeyRefreshToken);
        SecureStorage.Default.Remove(KeyUserId);
        SecureStorage.Default.Remove(KeySessionId);

        return Task.CompletedTask;
    }

    // ── Push notifications ────────────────────────────────────────────────

    /// <summary>
    /// Sends this device's FCM token to the API, attached to the current session.
    /// Call after any login/registration (<paramref name="requestPermission"/> = true, so Android 13+
    /// shows the notification permission prompt), at app start when already logged in, and whenever
    /// Firebase rotates the token. Never throws: push is best effort.
    /// </summary>
    public static async Task RegisterPushTokenAsync(AuthApiService authApi, bool requestPermission, string? knownToken = null)
    {
        if (!IsAuthenticated || CurrentSessionId is null)
            return;

        try
        {
            PermissionStatus status = requestPermission
                ? await MainThread.InvokeOnMainThreadAsync(Permissions.RequestAsync<Permissions.PostNotifications>)
                : await Permissions.CheckStatusAsync<Permissions.PostNotifications>();

            if (status != PermissionStatus.Granted)
                return;

            string? fcmToken = knownToken ?? await CrossFirebaseCloudMessaging.Current.GetTokenAsync();
            if (string.IsNullOrEmpty(fcmToken))
                return;

            await authApi.UpdatePushTokenAsync(new UpdatePushNotificationTokenRequestDto
            {
                PushNotificationToken = fcmToken
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[AuthService] Push token registration failed: {ex.Message}");
        }
    }
}
