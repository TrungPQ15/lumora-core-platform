using FluentValidation;
using Lumora.Core.Application.DTOs;

namespace Lumora.Core.Application.Validators;

public static class PaginationDefaults
{
    public const int DefaultPage = 1;
    public const int DefaultPageSize = 10;
    public const int MaxPageSize = 100;

    public static int GetPage(int? page) => Math.Max(page ?? DefaultPage, DefaultPage);

    public static int GetPageSize(int? pageSize) =>
      Math.Clamp(pageSize ?? DefaultPageSize, 1, MaxPageSize);
}

public sealed class PageQueryValidator : AbstractValidator<PageQuery>
{
    public PageQueryValidator()
    {
        RuleFor(query => query.Page)
          .GreaterThanOrEqualTo(1)
          .When(query => query.Page.HasValue);

        RuleFor(query => query.PageSize)
          .InclusiveBetween(1, PaginationDefaults.MaxPageSize)
          .When(query => query.PageSize.HasValue);

        RuleFor(query => query.SearchTerm)
          .MaximumLength(100);
    }
}

public sealed class CursorQueryValidator : AbstractValidator<CursorQuery>
{
    public CursorQueryValidator()
    {
        RuleFor(query => query.Cursor)
          .MaximumLength(2048);

        RuleFor(query => query.PageSize)
          .InclusiveBetween(1, PaginationDefaults.MaxPageSize)
          .When(query => query.PageSize.HasValue);

        RuleFor(query => query.SearchTerm)
          .MaximumLength(100);

        RuleFor(query => query.SortBy)
          .MaximumLength(100);

        RuleFor(query => query.SortDirection)
          .IsInEnum()
          .When(query => query.SortDirection.HasValue);
    }
}