using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Agents.Access;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Agents.Feedback;

// Rating null clears the rating.
public sealed record AgentMessageFeedbackRequest(AgentMessageFeedback? Rating);
public sealed record AgentMessageFeedbackResponse(Guid MessageId, AgentMessageFeedback? Rating, DateTime? RatedAt);
// HelpfulRate: helpful / rated, null when nothing is rated. Recent: the last RecentDays days.
public sealed record AgentFeedbackSummaryResponse(int Helpful, int NotHelpful, decimal? HelpfulRate, int RecentDays,
    int RecentHelpful, int RecentNotHelpful, decimal? RecentHelpfulRate);
public sealed record AgentRatedAnswerResponse(Guid MessageId, Guid SessionId, Guid? RunId, string Question, string Answer,
    AgentMessageFeedback Rating, DateTime RatedAt);

public interface IAgentFeedbackService
{
    // The person rates an answer in their own chat with the agent.
    Task<Result<AgentMessageFeedbackResponse>> RateAsync(Guid tenantId, Guid userId, Guid agentId, Guid sessionId, Guid messageId,
        AgentMessageFeedbackRequest request, CancellationToken cancellationToken);

    // Counts for the agent's managers (Update access); never which chat or what was said (P17-D1).
    Task<Result<AgentFeedbackSummaryResponse>> SummaryAsync(Guid tenantId, Guid userId, Guid agentId, CancellationToken cancellationToken);

    // The caller's own rated answers, so they can turn one into an evaluation case.
    Task<Result<IReadOnlyList<AgentRatedAnswerResponse>>> ListOwnAsync(Guid tenantId, Guid userId, Guid agentId,
        AgentMessageFeedback? rating, CancellationToken cancellationToken);
}

/// <summary>Per-answer feedback (Phase 17, after Chatbot Studio's Monitoring panel and the AIP Logic feedback loop).</summary>
public sealed class AgentFeedbackService(IAgentFeedbackRepository feedback, IAgentAccessService access, TimeProvider? clock = null)
    : IAgentFeedbackService
{
    public const int RecentDays = 30;
    public const int MaxListed = 50;
    public const int PreviewLength = 300;
    public static readonly AppError AnswerNotFound = new("AGENT_FEEDBACK_ANSWER_NOT_FOUND", "The answer was not found.", ErrorType.NotFound);
    public static readonly AppError InvalidRating = new("AGENT_FEEDBACK_INVALID_RATING", "Rate the answer Helpful or NotHelpful.", ErrorType.Validation);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task<Result<AgentMessageFeedbackResponse>> RateAsync(Guid tenantId, Guid userId, Guid agentId, Guid sessionId, Guid messageId,
        AgentMessageFeedbackRequest request, CancellationToken cancellationToken)
    {
        if (request.Rating is { } rating && !Enum.IsDefined(rating)) return Result<AgentMessageFeedbackResponse>.Failure(InvalidRating);
        if (await access.AuthorizeAsync(tenantId, userId, agentId, AgentAccessRequirement.Chat, cancellationToken) is { } denied)
            return Result<AgentMessageFeedbackResponse>.Failure(denied);
        var message = await feedback.GetOwnAnswerAsync(tenantId, userId, agentId, sessionId, messageId, cancellationToken);
        if (message is null) return Result<AgentMessageFeedbackResponse>.Failure(AnswerNotFound);
        if (message.Feedback != request.Rating)
        {
            message.Feedback = request.Rating;
            message.FeedbackAt = request.Rating is null ? null : _clock.GetUtcNow().UtcDateTime;
            await feedback.SaveChangesAsync(cancellationToken);
        }
        return Result<AgentMessageFeedbackResponse>.Success(new(message.Id, message.Feedback, message.FeedbackAt));
    }

    public async Task<Result<AgentFeedbackSummaryResponse>> SummaryAsync(Guid tenantId, Guid userId, Guid agentId, CancellationToken cancellationToken)
    {
        if (await access.AuthorizeAsync(tenantId, userId, agentId, AgentAccessRequirement.Update, cancellationToken) is { } denied)
            return Result<AgentFeedbackSummaryResponse>.Failure(denied);
        var counts = await feedback.CountAsync(tenantId, agentId, _clock.GetUtcNow().UtcDateTime.AddDays(-RecentDays), cancellationToken);
        return Result<AgentFeedbackSummaryResponse>.Success(new(counts.Helpful, counts.NotHelpful, Rate(counts.Helpful, counts.NotHelpful),
            RecentDays, counts.RecentHelpful, counts.RecentNotHelpful, Rate(counts.RecentHelpful, counts.RecentNotHelpful)));
    }

    public async Task<Result<IReadOnlyList<AgentRatedAnswerResponse>>> ListOwnAsync(Guid tenantId, Guid userId, Guid agentId,
        AgentMessageFeedback? rating, CancellationToken cancellationToken)
    {
        if (rating is { } given && !Enum.IsDefined(given)) return Result<IReadOnlyList<AgentRatedAnswerResponse>>.Failure(InvalidRating);
        if (await access.AuthorizeAsync(tenantId, userId, agentId, AgentAccessRequirement.Chat, cancellationToken) is { } denied)
            return Result<IReadOnlyList<AgentRatedAnswerResponse>>.Failure(denied);
        var rows = await feedback.ListOwnAsync(tenantId, userId, agentId, rating, MaxListed, PreviewLength, cancellationToken);
        return Result<IReadOnlyList<AgentRatedAnswerResponse>>.Success(rows.Select(row => new AgentRatedAnswerResponse(
            row.MessageId, row.SessionId, row.RunId, row.Question, row.Answer, row.Rating, row.RatedAt)).ToArray());
    }

    private static decimal? Rate(int helpful, int notHelpful) =>
        helpful + notHelpful == 0 ? null : Math.Round((decimal)helpful / (helpful + notHelpful), 4);
}
