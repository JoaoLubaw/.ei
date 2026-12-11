namespace Pontuei.Api.Commons;

/// <summary>
/// .ei brand assets versioned in the repository (assets/Brand), served by the API at
/// <see cref="RequestPath"/> — e.g. the logo the e-mails load (<c>/static/brand/email-logo.png</c>).
/// </summary>
public static class BrandAssets
{
    /// <summary>URL path prefix the API serves the brand files under.</summary>
    public const string RequestPath = "/static/brand";

    /// <summary>
    /// Finds the brand folder: <c>{ContentRoot}/assets/Brand</c> in the container (the repo's
    /// <c>assets</c> folder is mounted at <c>/App/assets</c>), or the repo root's <c>assets</c>
    /// folder when running with <c>dotnet run</c> from <c>Pontuei.Api/</c>. <c>null</c> when not found.
    /// </summary>
    public static string? FindDirectory(string contentRootPath)
    {
        string[] candidates =
        {
            Path.Combine(contentRootPath, "assets", "Brand"),
            Path.GetFullPath(Path.Combine(contentRootPath, "..", "assets", "Brand"))
        };

        return candidates.FirstOrDefault(Directory.Exists);
    }
}
