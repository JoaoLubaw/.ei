using Plugin.Firebase.CloudMessaging;
using Pontuei.App.Services;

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
        return new Window(new AppShell());
    }

    protected override async void OnStart()
    {
        base.OnStart();

        // Firebase rotates FCM tokens from time to time: keep the API in sync.
        CrossFirebaseCloudMessaging.Current.TokenChanged += async (_, e) =>
            await AuthService.RegisterPushTokenAsync(_authApi, requestPermission: false, knownToken: e.Token);

        await AuthService.InitializeAsync();

        // Already logged in (session restored): refresh this device's push token on the server.
        if (AuthService.IsAuthenticated)
            await AuthService.RegisterPushTokenAsync(_authApi, requestPermission: false);
    }
}
