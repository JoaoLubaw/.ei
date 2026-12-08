using Android.App;
using Android.Runtime;

namespace Pontuei.App;

/// <summary>
/// Firebase is configured from google-services.json (GoogleServicesJson build item, generated
/// in CI from the GOOGLE_SERVICES_BASE64 secret) and initialized by Plugin.Firebase in
/// MauiProgram — no project ids or API keys in source code.
/// </summary>
[Application]
public class MainApplication : MauiApplication
{
    public MainApplication(IntPtr handle, JniHandleOwnership ownership)
        : base(handle, ownership)
    {
    }

    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}
