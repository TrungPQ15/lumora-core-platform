using System.Diagnostics.CodeAnalysis;

namespace Lumora.Core.Application.DTOs;

/// <summary>
/// Specifies the direction used to order a paginated result.
/// </summary>
public enum SortDirection
{
    Asc,
    Desc
}

/// <summary>
/// Requests a page-number-based result set.
/// </summary>
public record PageQuery
{
    public int? Page { get; init; }
    public int? PageSize { get; init; }
    public string? SearchTerm { get; init; }
    public string? SortBy { get; init; }
    public SortDirection? SortDirection { get; init; }
}

public sealed record PagedResult<T>
{
    public required IReadOnlyList<T> Data { get; init; }
    public int Page { get; init; }
    public int TotalPages { get; init; }
    public int PageSize { get; init; }
    public int TotalItems { get; init; }

    [SetsRequiredMembers]
    public PagedResult(
        IReadOnlyList<T> data,
        int page,
        int totalPages,
        int pageSize,
        int totalItems)
    {
        Data = data;
        Page = page;
        TotalPages = totalPages;
        PageSize = pageSize;
        TotalItems = totalItems;
    }
}

/// <summary>
/// Requests the next cursor-based result set.
/// </summary>
public sealed record CursorQuery
{
    public string? Cursor { get; init; }
    public int? PageSize { get; init; }
    public string? SearchTerm { get; init; }
    public string? SortBy { get; init; }
    public SortDirection? SortDirection { get; init; }
}

/// <summary>
/// Represents a cursor-based result set.
/// </summary>
public sealed record CursorPagedResult<T>
{
    public required IReadOnlyList<T> Data { get; init; }
    public string? NextCursor { get; init; }
    public bool HasNextPage { get; init; }
    public int PageSize { get; init; }
}