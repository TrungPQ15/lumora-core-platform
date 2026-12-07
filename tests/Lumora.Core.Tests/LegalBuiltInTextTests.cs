using System.Text.RegularExpressions;
using Lumora.Core.Application.Features.EmailTemplates;
using Lumora.Core.Application.Features.Legal;
using Lumora.Core.Domain.Entities;
using Xunit;

namespace Lumora.Core.Tests;

/// <summary>
/// Core's built-in Terms of Use and Privacy Policy serve every product, so they name no product's features
/// (2026-12-06: the learning wording written for Lumora Language was removed) and use today's plan names.
/// </summary>
public sealed class LegalBuiltInTextTests
{
    // Learning words in each language; "training AI models" (huấn luyện, 学習 of a model) is not learning content.
    private static readonly Regex ProductWords = new(
        @"\b(learn(er|ing)?|lessons?|exercises?|course|student|speaking|streaks?|XP|Premium)\b|học|bài học|bài tập|luyện nói|chấm điểm|レッスン|学習コンテンツ|演習|레슨|학습 콘텐츠|课程|学习内容|练习",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static TheoryData<LegalDocumentKind, string> Texts()
    {
        var data = new TheoryData<LegalDocumentKind, string>();
        foreach (var kind in new[] { LegalDocumentKind.Terms, LegalDocumentKind.Privacy })
            foreach (var language in EmailTemplateCatalog.Languages)
                data.Add(kind, language);
        return data;
    }

    [Theory]
    [MemberData(nameof(Texts))]
    public void Built_in_legal_text_is_product_neutral(LegalDocumentKind kind, string language)
    {
        using var stream = typeof(LegalCatalog).Assembly.GetManifestResourceStream(
            $"Legal.{LegalCatalog.Slug(kind)}.{language}.md");
        Assert.NotNull(stream);
        var text = new StreamReader(stream!).ReadToEnd();
        // the AI-training sentence is about models, not learning content
        var withoutTraining = Regex.Replace(text, "huấn luyện|AI モデルの学習|AI 모델 학습", "");
        var match = ProductWords.Match(withoutTraining);
        Assert.False(match.Success, $"{kind}.{language}: '{match.Value}'");
    }
}
