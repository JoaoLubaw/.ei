using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Plugin.Firebase.CloudMessaging;

namespace Pontuei.App;

[Activity(
    Theme = "@style/Maui.SplashTheme",
    MainLauncher = true,
    LaunchMode = LaunchMode.SingleTop,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation |
                           ConfigChanges.UiMode | ConfigChanges.ScreenLayout |
                           ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    /// <summary>
    /// Notification channel used for every push. Must match the
    /// <c>com.google.firebase.messaging.default_notification_channel_id</c> meta-data in AndroidManifest.xml,
    /// which Firebase uses for notifications shown while the app is in background.
    /// </summary>
    public const string NotificationChannelId = "pontuei_default_channel";

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        CreateNotificationChannelIfNeeded();
        HandleIntent(Intent);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        HandleIntent(intent);
    }

    private static void HandleIntent(Intent? intent)
    {
        if (intent != null)
            FirebaseCloudMessagingImplementation.OnNewIntent(intent);
    }

    private void CreateNotificationChannelIfNeeded()
    {
        // Foreground notifications shown by Plugin.Firebase use this channel too.
        FirebaseCloudMessagingImplementation.ChannelId = NotificationChannelId;

        if (!OperatingSystem.IsAndroidVersionAtLeast(26))
            return;

        if (GetSystemService(NotificationService) is not NotificationManager manager)
            return;

        NotificationChannel channel = new NotificationChannel(NotificationChannelId, "Avisos do .ei", NotificationImportance.High)
        {
            Description = "Prazos de pontos expirados e atualizações das suas transações"
        };

        manager.CreateNotificationChannel(channel);
    }
}
