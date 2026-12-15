using Plugin.Firebase.CloudMessaging;
using Pontuei.App.Services;
using Pontuei.App.Views;

namespace Pontuei.App;

public partial class App : Application
{
    private readonly AuthApiService _authApi;

    public App(AuthApiService authApi)
    {
        _authApi = authApi;

        AppDomain.CurrentDomain.UnhandledException += (sender, e) =>
        {
            var ex = e.ExceptionObject as Exception;
            System.Diagnostics.Debug.WriteLine($"[CRASH] UnhandledException: {ex}");
        };

        TaskScheduler.UnobservedTaskException += (sender, e) =>
        {
            System.Diagnostics.Debug.WriteLine($"[CRASH] UnobservedTaskException: {e.Exception}");
            e.SetObserved();
        };

        InitializeComponent();
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        Window window = new Window(new AppShell());

        // Back from the background (maybe hours later, after the daily overdue job): refresh the
        // screen on display if its data is old. OnAppearing doesn't run on resume.
        window.Resumed += async (_, _) =>
        {
            try
            {
                BasePage.InvalidateUnreadBadge();
                if (Shell.Current?.CurrentPage is IRefreshOnResume page)
                    await page.RefreshIfStaleAsync();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[App] Refresh on resume failed: {ex.Message}");
            }
        };

        return window;
    }

    protected override async void OnStart()
    {
        base.OnStart();

        // Firebase rotates FCM tokens from time to time: keep the API in sync.
        CrossFirebaseCloudMessaging.Current.TokenChanged += async (_, e) =>
            await AuthService.RegisterPushTokenAsync(_authApi, requestPermission: false, knownToken: e.Token);

        // A tapped push (sent when a transaction becomes late) opens the notifications list,
        // where each item leads to its transaction.
        CrossFirebaseCloudMessaging.Current.NotificationTapped += (_, _) =>
            MainThread.BeginInvokeOnMainThread(async () =>
            {
                try
                {
                    DataChangeTracker.MarkChanged(); // the job changed statuses on the server
                    BasePage.InvalidateUnreadBadge();
                    if (AuthService.IsAuthenticated && Shell.Current != null)
                        await Shell.Current.GoToAsync("//notifications");
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[App] Opening notifications from a push failed: {ex.Message}");
                }
            });

        await AuthService.InitializeAsync();

        // Already logged in (session restored): refresh this device's push token on the server.
        if (AuthService.IsAuthenticated)
            await AuthService.RegisterPushTokenAsync(_authApi, requestPermission: false);
    }
}
