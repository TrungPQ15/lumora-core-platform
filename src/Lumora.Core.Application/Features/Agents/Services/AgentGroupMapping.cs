using System.Globalization;
using System.Text;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Agents.Services;

internal static class AgentGroupMapping
{
    public const int PartialContentLimit = 4000;

    public static bool IsUsable(AgentEntity agent) =>
        agent.Status != AgentStatus.Archived && agent.DeletionStartedAt is null && AgentChatModels.Select(agent, null) is not null;

    /// <summary>The role and expertise the agent's owner wrote when creating it; the coordinator routes by it.</summary>
    public static string Profile(AgentEntity agent) =>
        string.Join(' ', (agent.Description ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    public static AgentGroupResponse Group(AgentGroupEntity group, DateTime? lastActivityAt) => new(
        group.Id, group.Name, group.Description, group.CoordinatorAgentId,
        group.Members.OrderBy(member => member.SortOrder).Select(member => new AgentGroupMemberResponse(
            member.AgentId, member.Agent.Name, member.Agent.Description,
            member.AgentId == group.CoordinatorAgentId, IsUsable(member.Agent), member.SortOrder)).ToArray(),
        group.CreatedAt, group.UpdatedAt, lastActivityAt);

    public static AgentGroupConversationResponse Conversation(AgentGroupConversationEntity conversation) => new(
        conversation.Id, conversation.GroupId, conversation.Title, conversation.Status, conversation.LastMessagePreview,
        conversation.MessageCount, conversation.LastSequence, conversation.CreatedAt, conversation.UpdatedAt);

    public static AgentGroupMessageResponse Message(AgentGroupMessageEntity message) => Message(message, null);

    public static AgentGroupMessageResponse Message(AgentGroupMessageEntity message, AgentRunEntity? trace) => new(
        message.Id, message.Sequence, message.Sender, message.AgentId, message.AgentName, message.Kind,
        message.TargetAgentId, message.RunId, message.Content, message.AiModelDeploymentId, message.CreatedAt,
        message.Attachments.Where(attachment => attachment.DeletedAt == null)
            .OrderBy(attachment => attachment.CreatedAt).ThenBy(attachment => attachment.Id)
            .Select(Attachment).ToArray(),
        trace is null ? null : Runtime.AgentRunMapper.Summary(trace),
        trace is null ? null : Runtime.AgentRunMapper.Citations(trace.Citations));

    public static ChatAttachmentResponse Attachment(AgentGroupAttachmentEntity attachment) =>
        new(attachment.Id, attachment.FileName, attachment.ContentType, attachment.SizeBytes);

    public static AgentGroupRunResponse Run(AgentGroupRunEntity run) => new(
        run.Id, run.Status, run.Step, run.Status == AgentGroupRunStatus.Running ? run.ActiveAgentId : null,
        run.Status == AgentGroupRunStatus.Running ? run.PartialContent : null, run.StepCount, run.ErrorCode,
        run.StopRequested, run.CreatedAt, run.UpdatedAt, run.CompletedAt);

    public static string Title(string message) => ConversationTitles.Fallback(message);

    public static string Preview(string content) => content[..Math.Min(200, content.Length)];

    public static void Touch(AgentGroupConversationEntity conversation, string content, DateTime now)
    {
        conversation.LastMessagePreview = Preview(content);
        conversation.UpdatedAt = now;
    }

    public static string EncodeCursor(DateTime date, Guid id) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes($"{date.ToUniversalTime():O}|{id:D}"));

    public static bool TryDecodeCursor(string? cursor, out DateTime? date, out Guid? id)
    {
        date = null;
        id = null;
        if (cursor is null) return true;
        if (cursor.Length > 200) return false;
        byte[] bytes;
        try { bytes = Convert.FromBase64String(cursor); }
        catch (FormatException) { return false; }
        var parts = Encoding.UTF8.GetString(bytes).Split('|');
        if (parts.Length != 2 ||
            !DateTime.TryParseExact(parts[0], "O", CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out var parsedDate) ||
            parsedDate.Kind != DateTimeKind.Utc || !Guid.TryParse(parts[1], out var parsedId))
            return false;
        date = parsedDate;
        id = parsedId;
        return true;
    }

    public static string EncodeSequenceCursor(long sequence) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes($"seq|{sequence.ToString(CultureInfo.InvariantCulture)}"));

    public static bool TryDecodeSequenceCursor(string? cursor, out long? sequence)
    {
        sequence = null;
        if (cursor is null) return true;
        if (cursor.Length > 100) return false;
        try
        {
            var text = Encoding.UTF8.GetString(Convert.FromBase64String(cursor));
            if (!text.StartsWith("seq|", StringComparison.Ordinal) ||
                !long.TryParse(text.AsSpan(4), NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value < 1)
                return false;
            sequence = value;
            return true;
        }
        catch (FormatException) { return false; }
    }
}
