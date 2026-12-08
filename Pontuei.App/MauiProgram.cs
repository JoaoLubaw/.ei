using CommunityToolkit.Maui;
using FFImageLoading.Maui;
using Plugin.Firebase.Auth;

#if ANDROID
using Plugin.Firebase.Core.Platforms.Android;
#endif


using Microsoft.Extensions.Logging;
using PanCardView;
using Pontuei.App.Services;
using Pontuei.App.Services.Api;
using Pontuei.App.Views;
using Microsoft.Maui.LifecycleEvents;

namespace Pontuei.App;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        AppConfig.Initialize();

        MauiAppBuilder builder = MauiApp.CreateBuilder();

        builder
            .UseMauiApp<App>()
            .UseFFImageLoading()
            .UseCardsView()
            .UseMauiCommunityToolkit()
            .ConfigureFonts(fonts =>
            {
                fonts.AddFont("Poppins/poppinsRegular.ttf", "PoppinsRegular");
                fonts.AddFont("Poppins/poppinsSemibold.ttf", "PoppinsSemibold");
                fonts.AddFont("Poppins/poppinsBold.ttf", "PoppinsBold");

                fonts.AddFont("BricolageGrotesque/BricolageGrotesqueRegular.otf", "BricolageGrotesqueRegular");
                fonts.AddFont("BricolageGrotesque/BricolageGrotesqueBold.otf", "BricolageGrotesqueBold");
                fonts.AddFont("BricolageGrotesque/BricolageGrotesqueLight.otf", "BricolageGrotesqueLight");
            })
            .ConfigureLifecycleEvents(events =>
                        {
#if ANDROID
                            events.AddAndroid(android => android.OnCreate((activity, state) =>
                            {
                                Plugin.Firebase.Core.Platforms.Android.CrossFirebase.Initialize(activity, () => activity);
                            }));
#endif
                        });

        // ── HTTP Client ──────────────────────────────────────────────────
        builder.Services.AddHttpClient<ApiClient>(client =>
        {
            // A missing/invalid Api:BaseUrl must not crash the app at startup: requests will fail with
            // a "can't reach the server" message instead.
            if (Uri.TryCreate(EnsureTrailingSlash(AppConfig.ApiBaseUrl), UriKind.Absolute, out Uri? baseAddress))
                client.BaseAddress = baseAddress;
            else
                System.Diagnostics.Debug.WriteLine("[MauiProgram] Api:BaseUrl is missing or invalid in appsettings.Local.json.");

            client.Timeout = TimeSpan.FromSeconds(60);
        });

        // ── Api Services ─────────────────────────────────────────────────
        builder.Services.AddTransient<AuthApiService>();
        builder.Services.AddTransient<UserApiService>();
        builder.Services.AddTransient<LoyaltyProgramsApiService>();
        builder.Services.AddTransient<TransactionApiService>();
        builder.Services.AddTransient<NotificationApiService>();

        // ── Pages registry ───────────────────────────────────────────────
        builder.Services.AddTransient<SplashPage>();
        builder.Services.AddTransient<AuthPage>();
        builder.Services.AddTransient<ProgramSelectionPage>();
        builder.Services.AddTransient<HomePage>();
        builder.Services.AddTransient<HistoryPage>();
        builder.Services.AddTransient<NotificationsPage>();
        builder.Services.AddTransient<ReorderProgramsPage>();
        builder.Services.AddTransient<TransactionDetailPage>();
        builder.Services.AddTransient<TransactionMediaPage>();
        builder.Services.AddTransient<SettingsPage>();

#if DEBUG
        builder.Logging.AddDebug();
#endif
        // ── Handler Mappers ──────────────────────────────────────────────
        Microsoft.Maui.Handlers.EntryHandler.Mapper.AppendToMapping("NoUnderline", (handler, _) =>
        {
#if ANDROID
            handler.PlatformView.Background = null;
#elif IOS || MACCATALYST
            handler.PlatformView.BorderStyle = UIKit.UITextBorderStyle.None;
#endif
        });

        builder.Services.AddSingleton(_ => CrossFirebaseAuth.Current);

        return builder.Build();
    }

    // Relative request paths ("auth/login") are appended to the base address only if it ends with '/'.
    private static string EnsureTrailingSlash(string url) =>
        string.IsNullOrWhiteSpace(url) || url.EndsWith('/') ? url : url + "/";
}