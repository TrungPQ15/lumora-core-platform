using System.Text.RegularExpressions;

namespace Lumora.Core.Domain.Features.HelpCenter;

public static partial class HelpCenterRules
{
    public static readonly string[] Locales = ["en", "vi", "ja", "zh", "ko"];
    /// <summary>Publishing needs these locales complete; the others fall back to English.</summary>
    public static readonly string[] RequiredLocales = ["en", "vi"];
    public const int MaximumSlugLength = 100;
    public const int MaximumTitleLength = 200;
    public const int MaximumSummaryLength = 500;
    public const int MaximumBodyLength = 20_000;
    public const int MaximumSubjectLength = 160;
    public const int MaximumMessageLength = 5_000;
    public const int MaximumOpenTicketsPerUser = 20;

    public static bool IsValidSlug(string? slug) => slug is not null && SlugPattern().IsMatch(slug);

    [GeneratedRegex("^[a-z0-9]+(?:-[a-z0-9]+)*$")]
    private static partial Regex SlugPattern();
}
