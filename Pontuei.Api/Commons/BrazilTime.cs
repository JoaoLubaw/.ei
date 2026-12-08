namespace Pontuei.Api.Commons;

/// <summary>
/// Single source of truth for "what day/time is it for the user".
/// All business rules about deadlines (overdue checks, status updates, job schedule)
/// are evaluated in Brasília time, never in UTC.
/// </summary>
public static class BrazilTime
{
    public static TimeZoneInfo TimeZone { get; } = TimeZoneInfo.FindSystemTimeZoneById(
        OperatingSystem.IsWindows() ? "E. South America Standard Time" : "America/Sao_Paulo");

    /// <summary>Current local date/time in Brasília.</summary>
    public static DateTime Now => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZone);

    /// <summary>Current local date in Brasília.</summary>
    public static DateOnly Today => DateOnly.FromDateTime(Now);
}
