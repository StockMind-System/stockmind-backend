namespace StockMind.Application.Common;

public sealed record PageData<T>(IReadOnlyCollection<T> Items, long TotalItems);

public sealed record PagedResponse<T>(
    IReadOnlyCollection<T> Items,
    int Page,
    int PageSize,
    long TotalItems,
    int TotalPages,
    HistoryFilter? AppliedFilters = null);

public static class Pagination
{
    public static (int Page, int PageSize, int Skip, string? Search) Normalize(
        int page,
        int pageSize,
        string? search = null)
    {
        var normalizedPageSize = Math.Clamp(pageSize, 1, 100);
        var normalizedPage = Math.Clamp(page, 1, int.MaxValue / normalizedPageSize);
        var trimmedSearch = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        if (trimmedSearch?.Length > 100) trimmedSearch = trimmedSearch[..100];
        return (normalizedPage, normalizedPageSize, (normalizedPage - 1) * normalizedPageSize, trimmedSearch);
    }

    public static PagedResponse<T> Create<T>(
        IReadOnlyCollection<T> items,
        int page,
        int pageSize,
        long totalItems) => new(
            items,
            page,
            pageSize,
            totalItems,
            totalItems == 0 ? 0 : (int)Math.Ceiling(totalItems / (double)pageSize));
}
