namespace Pontuei.App.Services;

/// <summary>
/// Tells list screens (home, history) whether their data may be outdated, so they reload only when
/// something changed instead of on every appearance (which reset the scroll position, the selected
/// card and the loaded pages, and cost a request each time).
/// </summary>
public static class DataChangeTracker
{
    /// <summary>Data loaded longer ago than this is reloaded anyway (e.g. the daily overdue job ran).</summary>
    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(5);

    private static int _version;

    /// <summary>Bumped whenever the app changes transactions or the user's programs.</summary>
    public static int Version => Volatile.Read(ref _version);

    public static void MarkChanged() => Interlocked.Increment(ref _version);

    /// <summary>What a screen remembers about its last successful load.</summary>
    public readonly record struct Stamp(int Version, Guid? UserId, DateTime LoadedAtUtc);

    public static Stamp Current() => new(Version, AuthService.CurrentUserId, DateTime.UtcNow);

    /// <summary>True when the screen never loaded, the data changed, the user changed or it is too old.</summary>
    public static bool IsStale(Stamp? stamp) =>
        stamp is not { } s
        || s.Version != Version
        || s.UserId != AuthService.CurrentUserId
        || DateTime.UtcNow - s.LoadedAtUtc > MaxAge;
}

/// <summary>
/// A page holding edits that would be lost if it were closed. <see cref="AppShell"/> asks before any
/// navigation that removes it (back button, home button, ...).
/// </summary>
public interface IUnsavedChangesGuard
{
    bool HasUnsavedChanges { get; }
}

/// <summary>A screen that reloads its data, if outdated, when the app comes back to the foreground.</summary>
public interface IRefreshOnResume
{
    Task RefreshIfStaleAsync();
}
