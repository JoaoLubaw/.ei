namespace Pontuei.App.Services;

public static class AppConstants
{
    public const int MaxProgramSelection = 3;

    /// <summary>
    /// Turns a URL/path returned by the API into an absolute URL the app can load:
    /// absolute URLs (pre-signed media) are kept, <c>/static/...</c> resolves against the API,
    /// other relative paths against the storage base URL.
    /// </summary>
    public static string ResolveStorageUrl(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return string.Empty;

        string finalUrl = path;

        if (!path.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            && !path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            // Static assets (e.g. loyalty program logos at /static/logos/...) are served by the API;
            // any other relative path is a storage object.
            string baseUrl = path.StartsWith("/static/", StringComparison.OrdinalIgnoreCase)
                ? AppConfig.ApiBaseUrl
                : AppConfig.StorageBaseUrl;

            finalUrl = $"{baseUrl.TrimEnd('/')}/{path.TrimStart('/')}";
        }

        return finalUrl;
    }
}