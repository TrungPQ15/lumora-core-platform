using Lumora.Core.Application.Common.Constants;

namespace Lumora.Core.Application.Features.Agents.Services;

/// <summary>An ingestion failure with a known <see cref="KnowledgeIngestionFailures"/> code.</summary>
public sealed class KnowledgeIngestionException(string code, string message) : InvalidOperationException(message)
{
    public string Code { get; } = code;
}
