namespace Pontuei.App.Services;

public static class AppConstants
{
    public const int MaxProgramSelection = 3;

    public static string ResolveStorageUrl(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return string.Empty;

        string finalUrl = path;

        if (!path.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            && !path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            finalUrl = $"{AppConfig.StorageBaseUrl.TrimEnd('/')}/{path.TrimStart('/')}";
        }

        if (finalUrl.Contains("192.168.") && finalUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            finalUrl = "http://" + finalUrl.Substring(8);
        }

        return finalUrl;
    }
}