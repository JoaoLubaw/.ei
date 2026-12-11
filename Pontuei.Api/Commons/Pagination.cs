namespace Pontuei.Api.Commons;

/// <summary>
/// Normalizes paging parameters coming from query strings so services never
/// divide by zero or compute a negative skip.
/// </summary>
public static class Pagination
{
    public const int MaxPageSize = 100;

    /// <summary>Clamps <paramref name="page"/> to ≥ 1 and <paramref name="size"/> to [1, <see cref="MaxPageSize"/>].</summary>
    public static (int Page, int Size) Normalize(int page, int size) =>
        (Math.Max(1, page), Math.Clamp(size, 1, MaxPageSize));

    public static int Skip(int page, int size) => (page - 1) * size;

    public static int TotalPages(int totalElements, int size) =>
        (int)Math.Ceiling((double)totalElements / size);
}
