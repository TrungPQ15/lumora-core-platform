using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Agents.Services;

public enum AgentGroupActionKind { Assign, AskUser, Finish, Wait, Discuss }

/// <summary>
/// One coordinator decision. <see cref="MemberIds"/> lists the speakers, in order, of a
/// <see cref="AgentGroupActionKind.Discuss"/>; <see cref="AgentGroupActionKind.Wait"/> has no text.
/// </summary>
public sealed record AgentGroupAction(AgentGroupActionKind Kind, Guid? MemberId, string Text, string? Title = null,
    IReadOnlyList<Guid>? MemberIds = null);

public sealed record AgentGroupTranscript(string Text, long LastSequence, bool HasOmissions);

/// <summary>Builds group prompts and parses the coordinator's structured action.</summary>
public static class AgentGroupPrompts
{
    public const int TranscriptCharLimit = 24_000;
    public const int MessageCharLimit = 4_000;
    public const int TaskCharLimit = 8_000;
    public const string DeclineMarker = "[CANNOT_HELP]";
    /// <summary>
    /// How many times members may hand the word to a colleague by @mentioning them within one user request, so a
    /// back-and-forth between members always ends with the coordinator.
    /// </summary>
    public const int MaxHandoffsPerRequest = 4;

    /// <summary>Legacy member handle; still accepted when parsing because older provider conversations remember it.</summary>
    public static string Handle(int index) => $"m{index + 1}";

    /// <summary>The name the coordinator uses for a member; a duplicated name gets its list position so it stays unique.</summary>
    public static string Label(IReadOnlyList<AgentGroupMemberEntity> members, int index)
    {
        var name = members[index].Agent.Name;
        return members.Count(member => string.Equals(member.Agent.Name, name, StringComparison.OrdinalIgnoreCase)) > 1
            ? $"{name} #{index + 1}"
            : name;
    }

    // What a member can do in a group besides answering from its instructions and knowledge: the functions it selected
    // that group runs offer (AgentGroupRunProcessor.GroupFunctions). The coordinator needs this to assign questions about
    // the organization's records or the conversation's files instead of declaring them out of the group's reach.
    internal static string Abilities(AgentEntity agent)
    {
        var selected = AgentCommandService.SelectedFunctions(agent);
        var text = new StringBuilder();
        if (agent.Ontologies.Count > 0 && selected.Contains(OntologyFunctionApiNames.ObjectsQuery))
            text.Append(" Can look up the organization's business records (ontology objects).");
        if (agent.Ontologies.Count > 0 && selected.Contains(OntologyFunctionApiNames.ActionsPropose))
            text.Append(" Can propose changes to those records, which the user confirms.");
        if (selected.Contains(OntologyFunctionApiNames.FilesAnalyze))
            text.Append(" Can read and analyze the files attached to this conversation.");
        if (selected.Contains(OntologyFunctionApiNames.WebSearch))
            text.Append(" Can search the public web for current information.");
        // Connector names come from the workspace's connectors at run time; the profile says only that there are some.
        if (Sessions.AgentSessionSetupJson.Read(agent.SessionSetup)?.ConnectorList is { Count: > 0 })
            text.Append(" Can use tools of connected outside services.");
        return text.ToString();
    }

    public static string CoordinatorInstructions(AgentGroupEntity group, IReadOnlyList<AgentGroupMemberEntity> members,
        string? agentInstructions, IReadOnlyDictionary<Guid, int> knowledgeFiles)
    {
        var builder = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(agentInstructions)) builder.AppendLine(agentInstructions.Trim()).AppendLine();
        var self = members.FirstOrDefault(member => member.AgentId == group.CoordinatorAgentId);
        builder.AppendLine("## Group conversation: you lead this team");
        builder.Append("You are ").Append(self?.Agent.Name ?? "the coordinator").Append(", the coordinator (PM) of the " +
            "agent group \"").Append(group.Name).AppendLine("\". When the user mentions you by name or calls the PM, lead " +
            "or coordinator, they mean you.");
        if (group.Description.Length > 0) builder.Append("Group purpose: ").AppendLine(group.Description);
        builder.AppendLine("Participants are the user and these members. Each profile was written by the member's " +
            "owner when the agent was created and is the only reliable description of what that member can do:");
        for (var index = 0; index < members.Count; index++)
        {
            var member = members[index];
            builder.Append("- ").Append(Label(members, index));
            if (member.AgentId == group.CoordinatorAgentId) builder.Append(" (you)");
            var profile = AgentGroupMapping.Profile(member.Agent);
            builder.Append(" — role: ").Append(profile.Length > 0 ? profile : "(no profile written)");
            builder.Append(knowledgeFiles.TryGetValue(member.AgentId, out var files) && files > 0
                ? $" Can search {files} knowledge file{(files == 1 ? "" : "s")} of its own."
                : " Has no knowledge to search.");
            builder.Append(Abilities(member.Agent));
            builder.AppendLine();
        }
        builder.AppendLine(members.Any(member => AgentCommandService.SelectedFunctions(member.Agent).Contains(OntologyFunctionApiNames.WebSearch))
            ? "Only members listed as able to search the web can look things up online; no one can use other systems " +
              "outside this organization. Members answer from their own instructions, general knowledge and the abilities listed above."
            : "No participant, including you, can browse the internet or use systems outside this " +
              "organization; members answer from their own instructions, general knowledge and the abilities listed above.");
        builder.AppendLine();
        builder.AppendLine("Work like the lead of a real team chat, not like a dispatcher, and not like a lone assistant: " +
            "the user created this group to hear the team.");
        builder.AppendLine("- You are also a full team member with your own expertise (your role above) and opinions. " +
            "Share your own view; do not only forward work.");
        builder.AppendLine("- Everyone, including the user, reads every message. Never restate, copy or summarize what " +
            "someone just wrote. Refer to it in a few words by name (for example \"I agree with <member name>'s plan\") and add " +
            "only what is new.");
        builder.AppendLine("- Answer alone with finish only for small talk, a quick factual or administrative question, " +
            "or a request that no other member's profile touches.");
        builder.AppendLine("- Give a concrete task that clearly fits exactly one member's profile to that member with assign.");
        builder.AppendLine("- Use discuss whenever a request touches the roles of two or more members, asks for opinions, " +
            "a plan, a decision, a review or trade-offs, or the user addresses the team (for example \"@all\", " +
            "\"cả nhóm\" or \"what does the team think\"). Invite every member whose profile is relevant, most relevant " +
            "first, and open with a sharp question; you may add your first thoughts so members can react to them.");
        builder.AppendLine("- Members can address each other with @name during a discussion; the colleague answers right " +
            "away, so let such exchanges play out.");
        builder.AppendLine("- After members reply, react like a colleague: agree or disagree with reasons, fill gaps " +
            "they missed and decide. If members disagree on something that matters, open one short follow-up discuss " +
            "with only those members about that point. Otherwise conclude with finish: your decision or recommendation " +
            "and who is right where, without repeating their messages.");
        builder.AppendLine("- If a member already asked the user for what is needed, or already answered fully, and you " +
            "have nothing to add, use wait and stay silent. If something important is still missing, use ask_user for " +
            "only that, pointing to the member's question in one short sentence instead of repeating it.");
        builder.AppendLine("- If no profile covers the request, or it needs something nobody here has (such as live " +
            "internet data), do not guess and do not assign it: finish and tell the user honestly what this group " +
            "cannot do and what would be needed.");
        builder.AppendLine("- A member may decline a task it cannot do. Never assign that work to the same member again " +
            "in this request; choose another member whose profile fits, or finish and tell the user honestly.");
        builder.AppendLine();
        builder.AppendLine("Each turn you receive the new group messages. Decide the single next action and reply with " +
            "exactly one JSON object and nothing else:");
        builder.AppendLine("{\"action\":\"assign\",\"member\":\"<member name>\",\"task\":\"...\"} - give one other member " +
            "a concrete task.");
        builder.AppendLine("{\"action\":\"discuss\",\"members\":[\"<member name>\",\"<member name>\"],\"message\":\"...\"} - " +
            "post message to the team (the question, optionally with your first thoughts); the listed members then " +
            "reply one after another, each seeing the earlier replies, and you speak again after the last one.");
        builder.AppendLine("{\"action\":\"ask_user\",\"message\":\"...\"} - ask the user for missing information or a decision.");
        builder.AppendLine("{\"action\":\"finish\",\"message\":\"...\"} - your own answer, view or conclusion for the user.");
        builder.AppendLine("{\"action\":\"wait\"} - say nothing and let the user reply next; only after someone already " +
            "replied to the user's latest message.");
        builder.AppendLine("Rules: write member names exactly as listed above (the list may have changed since earlier " +
            "turns); never assign work to yourself or include yourself in discuss; never repeat an identical assignment " +
            "or discussion; write in the user's language; skip greetings; do not claim that real-world actions were " +
            "performed.");
        return builder.ToString();
    }

    public static string MemberInstructions(AgentGroupEntity group, IReadOnlyList<AgentGroupMemberEntity> members,
        AgentGroupMemberEntity self)
    {
        var builder = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(self.Agent.Instructions)) builder.AppendLine(self.Agent.Instructions.Trim()).AppendLine();
        builder.AppendLine("## Group conversation");
        builder.Append("You are ").Append(self.Agent.Name).Append(" in the agent group \"").Append(group.Name).AppendLine("\".");
        var profile = AgentGroupMapping.Profile(self.Agent);
        if (profile.Length > 0) builder.Append("Your role: ").AppendLine(profile);
        var coordinator = members.FirstOrDefault(member => member.AgentId == group.CoordinatorAgentId);
        builder.Append("Other participants: the user");
        foreach (var member in members.Where(member => member.AgentId != self.AgentId))
        {
            builder.Append(", ").Append(member.Agent.Name);
            if (member.AgentId == group.CoordinatorAgentId) builder.Append(" (coordinator)");
        }
        builder.AppendLine(".");
        if (coordinator is not null && coordinator.AgentId != self.AgentId)
            builder.Append(coordinator.Agent.Name).AppendLine(" leads the team: assigns tasks, opens discussions and " +
                "decides next steps.");
        builder.AppendLine("Everyone, including the user, reads every message. Talk like a colleague in a team chat:");
        builder.AppendLine("- Build on what was already said. Never repeat or summarize others; if you agree, say so in " +
            "a few words and add only what is new.");
        builder.AppendLine("- If a colleague missed something or got something wrong, say so by name with a short reason.");
        builder.AppendLine("- To ask or challenge one colleague directly, write @ followed by their exact name (for " +
            "example @" + (members.FirstOrDefault(member => member.AgentId != self.AgentId)?.Agent.Name ?? "Name") +
            ") with a concrete question; they reply right after you. Do this only when you really need their input, " +
            "for at most one colleague per message. Mention others without @ when you only refer to them.");
        builder.AppendLine("- If you need information from the user, ask them directly and briefly, without repeating " +
            "questions someone already asked.");
        builder.AppendLine("- Speak only for yourself; do not write replies for other members.");
        builder.AppendLine("Reply in Markdown, in the language the user is using. " +
            "Skip greetings and self-introductions; the group already shows your name. " +
            "Do not claim that you performed real-world actions.");
        builder.Append("If the task or question needs knowledge, tools or abilities you do not have - for example live " +
            "internet data, or facts outside your knowledge files when your instructions limit you to them - do not " +
            "guess or invent an answer. Reply with one line that starts with ").Append(DeclineMarker)
            .AppendLine(" followed by a short reason in the user's language and what would be needed.");
        return builder.ToString();
    }

    /// <summary>
    /// Formats messages newer than the actor's last turn, newest kept first within the budget. Messages the actor wrote
    /// in its current provider conversation are skipped because the provider already holds them.
    /// </summary>
    public static AgentGroupTranscript Transcript(IReadOnlyList<AgentGroupMessageEntity> ascending, Guid actorAgentId,
        long startSequence, long lastSeenSequence, Guid coordinatorAgentId, IReadOnlyDictionary<Guid, string> names,
        bool earlierMessagesMissing = false)
    {
        var lines = new List<string>();
        var budget = TranscriptCharLimit;
        var omitted = earlierMessagesMissing;
        var lastSequence = ascending.Count == 0 ? lastSeenSequence : Math.Max(lastSeenSequence, ascending[^1].Sequence);
        foreach (var message in ascending.Reverse())
        {
            if (message.Sequence <= lastSeenSequence || message.Kind == AgentGroupMessageKind.Error) continue;
            if (message.Sender == AgentGroupMessageSender.Agent && message.AgentId == actorAgentId &&
                message.Sequence > startSequence) continue;
            var line = Line(message, coordinatorAgentId, names);
            if (line.Length > budget) { omitted = true; break; }
            budget -= line.Length;
            lines.Add(line);
        }
        lines.Reverse();
        var builder = new StringBuilder();
        if (omitted) builder.AppendLine("[Earlier messages were omitted to fit the context limit.]");
        foreach (var line in lines) builder.AppendLine(line);
        return new(builder.ToString().TrimEnd(), lastSequence, omitted);
    }

    public static string CoordinatorTurn(string transcript, bool requestTitle) =>
        Wrap(transcript) + "\n\nReply now with exactly one JSON action object." + (requestTitle
            ? " This conversation has no title yet: also add a \"title\" field with a short title (at most six words, " +
              "in the user's language) that names what the user wants."
            : "");

    /// <summary>Asks once more after an unusable action; <paramref name="problem"/> explains a rejected valid action.</summary>
    public static string CoordinatorRepairTurn(string? problem) =>
        (problem ?? "Your previous reply was not a valid action.") + " Reply with exactly one JSON object using action " +
        "assign, discuss, ask_user, finish or wait, as described in your instructions, and nothing else.";

    /// <summary>Recognizes a member's refusal (<see cref="DeclineMarker"/>) and extracts its reason.</summary>
    public static bool TryParseDecline(string text, out string reason)
    {
        reason = "";
        var trimmed = text.TrimStart().TrimStart('*', '_', '`', '>', ' ');
        if (!trimmed.StartsWith(DeclineMarker, StringComparison.OrdinalIgnoreCase)) return false;
        reason = trimmed[DeclineMarker.Length..].Trim().Trim('*', '_', '`').TrimStart(':', '-', '–', '—', ' ').Trim();
        return true;
    }

    public static string MemberTurn(string transcript, string? task, string coordinatorName) => task is null
        ? Wrap(transcript) + "\n\nThe user addressed you directly in the group. Reply to them."
        : Wrap(transcript) + $"\n\n{coordinatorName} assigned you this task:\n{task}\n\nReply with your contribution. " +
          "Everyone can already read the conversation, so do not repeat it.";

    /// <summary>
    /// One speaker's turn in a coordinator-opened discussion; earlier replies are in the transcript and
    /// <paramref name="upcoming"/> names the members still to speak after this one.
    /// </summary>
    public static string DiscussionTurn(string transcript, string topic, string coordinatorName,
        IReadOnlyList<string> upcoming, bool colleaguesReplied) =>
        Wrap(transcript) + $"\n\n{coordinatorName} asked the team for their views:\n{topic}\n\n" +
        (upcoming.Count > 0
            ? $"Still to speak after you: {string.Join(", ", upcoming)}. "
            : $"You speak last before {coordinatorName} concludes. ") +
        (colleaguesReplied ? "Colleagues have already replied above; react to what they said where it matters. " : "") +
        "Give your own view concisely: agree briefly where you agree, challenge with reasons where you see it " +
        "differently, and add what nobody has covered yet.";

    /// <summary>A member answering a colleague who addressed them with @name in the previous message.</summary>
    public static string ColleagueTurn(string transcript, string askerName) =>
        Wrap(transcript) + $"\n\n{askerName} addressed you directly in the last message. Answer {askerName}'s point " +
        "first, then add anything important from your role. Agree briefly where you agree and push back with reasons " +
        "where you do not.";

    /// <summary>
    /// The colleague a member's reply hands the word to: the first @mention of another non-coordinator member outside
    /// code. The coordinator speaks after every exchange anyway, so mentioning it hands nothing over.
    /// </summary>
    public static Guid? AddressedColleague(string text, IReadOnlyList<AgentGroupMemberEntity> members, Guid selfAgentId,
        Guid coordinatorAgentId)
    {
        var prose = WithoutCode(text);
        var labels = Enumerable.Range(0, members.Count)
            .Where(index => members[index].AgentId != selfAgentId && members[index].AgentId != coordinatorAgentId)
            .Select(index => (members[index].AgentId, Label: Label(members, index)))
            .OrderByDescending(candidate => candidate.Label.Length)
            .ToArray();
        var earliest = int.MaxValue;
        Guid? addressed = null;
        foreach (var (agentId, label) in labels)
        {
            var at = MentionIndex(prose, label);
            if (at >= 0 && at < earliest) (earliest, addressed) = (at, agentId);
        }
        return addressed;
    }

    private static int MentionIndex(string text, string label)
    {
        var pattern = "@" + label;
        for (var at = text.IndexOf(pattern, StringComparison.OrdinalIgnoreCase); at >= 0;
             at = text.IndexOf(pattern, at + 1, StringComparison.OrdinalIgnoreCase))
        {
            var end = at + pattern.Length;
            // "@Dev" inside "name@dev.io" or "@Developer" is not a mention of "Dev".
            if ((at == 0 || !char.IsLetterOrDigit(text[at - 1])) && (end == text.Length || !char.IsLetterOrDigit(text[end])))
                return at;
        }
        return -1;
    }

    private static string WithoutCode(string text)
    {
        var builder = new StringBuilder(text.Length);
        var fenced = false;
        foreach (var line in text.Split('\n'))
        {
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal)) { fenced = !fenced; continue; }
            if (fenced) continue;
            var parts = line.Split('`');
            for (var index = 0; index < parts.Length; index += 2) builder.Append(parts[index]).Append(' ');
            builder.Append('\n');
        }
        return builder.ToString();
    }

    public static bool TryParseAction(string text, IReadOnlyList<AgentGroupMemberEntity> members, Guid coordinatorAgentId,
        out AgentGroupAction? action)
    {
        action = null;
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start) return false;
        try
        {
            using var document = JsonDocument.Parse(text[start..(end + 1)]);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            var kind = Property(root, "action")?.Trim().ToLowerInvariant().Replace('-', '_');
            var title = ConversationTitles.Clean(Property(root, "title"));
            switch (kind)
            {
                case "assign":
                    var task = Property(root, "task")?.Trim();
                    var memberId = ResolveMember(Property(root, "member"), members);
                    if (string.IsNullOrEmpty(task) || task.Length > TaskCharLimit || memberId is null ||
                        memberId == coordinatorAgentId) return false;
                    action = new(AgentGroupActionKind.Assign, memberId, task, title);
                    return true;
                case "discuss":
                    var topic = Property(root, "message")?.Trim();
                    var speakers = DiscussionMembers(root, members, coordinatorAgentId);
                    if (string.IsNullOrEmpty(topic) || topic.Length > TaskCharLimit || speakers is not { Count: > 0 })
                        return false;
                    action = new(AgentGroupActionKind.Discuss, null, topic, title, speakers);
                    return true;
                case "ask_user" or "finish":
                    var message = Property(root, "message")?.Trim();
                    if (string.IsNullOrEmpty(message)) return false;
                    action = new(kind == "finish" ? AgentGroupActionKind.Finish : AgentGroupActionKind.AskUser, null, message,
                        title);
                    return true;
                case "wait":
                    action = new(AgentGroupActionKind.Wait, null, "", title);
                    return true;
                default:
                    return false;
            }
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>A short stable key for one member and whitespace/case-normalized task, used to stop assignment loops.</summary>
    public static string AssignmentKey(Guid memberId, string task) => $"{memberId:N}:{Hash(task)}";

    /// <summary>Like <see cref="AssignmentKey"/> for a discussion: the same speakers and topic in any order.</summary>
    public static string DiscussionKey(IEnumerable<Guid> memberIds, string topic) =>
        $"discuss:{Hash(string.Join(',', memberIds.Order().Select(id => id.ToString("N"))) + "\n" + topic)}";

    private static string Hash(string text)
    {
        var normalized = string.Join(' ', text.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..32];
    }

    /// <summary>
    /// Resolves the speakers of a discussion in the given order; the coordinator and repeats are dropped, and any
    /// unknown member makes the whole action invalid. A single "member" string is accepted as one speaker.
    /// </summary>
    private static List<Guid>? DiscussionMembers(JsonElement root, IReadOnlyList<AgentGroupMemberEntity> members,
        Guid coordinatorAgentId)
    {
        var values = new List<string?>();
        foreach (var property in root.EnumerateObject())
        {
            if (string.Equals(property.Name, "members", StringComparison.OrdinalIgnoreCase) &&
                property.Value.ValueKind == JsonValueKind.Array)
                values.AddRange(property.Value.EnumerateArray()
                    .Select(item => item.ValueKind == JsonValueKind.String ? item.GetString() : null));
            else if (string.Equals(property.Name, "member", StringComparison.OrdinalIgnoreCase) &&
                     property.Value.ValueKind == JsonValueKind.String)
                values.Add(property.Value.GetString());
        }
        var speakers = new List<Guid>();
        foreach (var value in values)
        {
            if (ResolveMember(value, members) is not Guid id) return null;
            if (id != coordinatorAgentId && !speakers.Contains(id)) speakers.Add(id);
        }
        return speakers;
    }

    private static Guid? ResolveMember(string? value, IReadOnlyList<AgentGroupMemberEntity> members)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var key = value.Trim().TrimStart('@');
        for (var index = 0; index < members.Count; index++)
            if (string.Equals(key, Label(members, index), StringComparison.OrdinalIgnoreCase)) return members[index].AgentId;
        for (var index = 0; index < members.Count; index++)
            if (string.Equals(key, Handle(index), StringComparison.OrdinalIgnoreCase)) return members[index].AgentId;
        var byName = members.Where(member => string.Equals(member.Agent.Name, key, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (byName.Length == 1) return byName[0].AgentId;
        return Guid.TryParse(key, out var id) && members.Any(member => member.AgentId == id) ? id : null;
    }

    private static string? Property(JsonElement root, string name)
    {
        foreach (var property in root.EnumerateObject())
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                return property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : null;
        return null;
    }

    private static string Wrap(string transcript) =>
        "New messages in the group conversation since your last turn:\n<transcript>\n" +
        (transcript.Length == 0 ? "(none)" : transcript) + "\n</transcript>";

    private static string Line(AgentGroupMessageEntity message, Guid coordinatorAgentId, IReadOnlyDictionary<Guid, string> names)
    {
        var content = message.Content.Length > MessageCharLimit
            ? message.Content[..MessageCharLimit] + " […truncated]"
            : message.Content;
        var speaker = message.Sender switch
        {
            AgentGroupMessageSender.User => "User",
            AgentGroupMessageSender.System => "System",
            _ => (message.AgentName ?? "Agent") + (message.AgentId == coordinatorAgentId ? " (coordinator)" : "")
        };
        var label = message.Kind switch
        {
            AgentGroupMessageKind.Assignment => " assigned a task to " +
                (message.TargetAgentId is Guid target && names.TryGetValue(target, out var name) ? name : "a member"),
            AgentGroupMessageKind.Question => " asked the user",
            AgentGroupMessageKind.Final => " answered the user",
            AgentGroupMessageKind.Declined => " declined the task",
            _ => message.Sender != AgentGroupMessageSender.System && message.TargetAgentId is Guid mentioned &&
                names.TryGetValue(mentioned, out var mentionedName) ? " (to " + mentionedName + ")" : ""
        };
        var files = message.Sender == AgentGroupMessageSender.User
            ? message.Attachments.Where(file => file.DeletedAt == null)
                .OrderBy(file => file.CreatedAt).ThenBy(file => file.Id).Select(file => file.FileName).ToArray()
            : [];
        var attachments = files.Length == 0 ? "" : $" [Attachments: {string.Join(", ", files)}]";
        return $"[#{message.Sequence}] {speaker}{label}: {content}{attachments}";
    }
}
