namespace Pontuei.Api.Commons;

/// <summary>
/// Loyalty program logos are static brand assets versioned in the repository (assets/LoyaltyPrograms),
/// served by the API itself at <see cref="RequestPath"/> — no public storage bucket involved.
/// </summary>
public static class LoyaltyProgramLogos
{
    /// <summary>URL path prefix the API serves the logo files under.</summary>
    public const string RequestPath = "/static/logos";

    /// <summary>
    /// Finds the logos folder: <c>{ContentRoot}/assets/LoyaltyPrograms</c> in the container
    /// (the repo's <c>assets</c> folder is mounted at <c>/App/assets</c>), or the repo root's
    /// <c>assets</c> folder when running with <c>dotnet run</c> from <c>Pontuei.Api/</c>.
    /// Returns <c>null</c> when not found.
    /// </summary>
    public static string? FindDirectory(string contentRootPath)
    {
        string[] candidates =
        {
            Path.Combine(contentRootPath, "assets", "LoyaltyPrograms"),
            Path.GetFullPath(Path.Combine(contentRootPath, "..", "assets", "LoyaltyPrograms"))
        };

        return candidates.FirstOrDefault(Directory.Exists);
    }

    /// <summary>Public URL path of a logo file, e.g. <c>/static/logos/Livelo.webp</c>.</summary>
    public static string UrlFor(string fileName) => $"{RequestPath}/{Uri.EscapeDataString(fileName)}";
}
