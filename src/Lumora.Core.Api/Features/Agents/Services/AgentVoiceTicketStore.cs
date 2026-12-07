using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace Lumora.Core.Api.Features.Agents.Services;

/// <summary>Ticket binding; <paramref name="SpeakingAttemptId"/> marks a speaking-exam ticket that free voice chat must refuse.</summary>
public sealed record AgentVoiceTicketScope(Guid UserId, Guid TenantId, Guid AgentId, Guid? SpeakingAttemptId = null);

public interface IAgentVoiceTicketStore
{
    bool TryIssue(AgentVoiceTicketScope scope, out string ticket);
    bool TryConsume(string ticket, out AgentVoiceTicketScope? scope);
}

public sealed class AgentVoiceTicketStore : IAgentVoiceTicketStore
{
    private const int MaximumTickets = 10_000;
    private static readonly TimeSpan TicketLifetime = TimeSpan.FromSeconds(60);
    private readonly ConcurrentDictionary<string, TicketEntry> tickets = new(StringComparer.Ordinal);

    public bool TryIssue(AgentVoiceTicketScope scope, out string ticket)
    {
        RemoveExpiredTickets();
        ticket = string.Empty;
        if (tickets.Count >= MaximumTickets)
            return false;

        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        if (!tickets.TryAdd(key, new(scope, DateTimeOffset.UtcNow.Add(TicketLifetime))))
            return false;
        ticket = token;
        return true;
    }

    public bool TryConsume(string ticket, out AgentVoiceTicketScope? scope)
    {
        scope = null;
        if (string.IsNullOrWhiteSpace(ticket) || ticket.Length > 100)
            return false;

        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ticket)));
        if (!tickets.TryRemove(key, out var entry) || entry.ExpiresAt <= DateTimeOffset.UtcNow)
            return false;
        scope = entry.Scope;
        return true;
    }

    private void RemoveExpiredTickets()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var item in tickets)
        {
            if (item.Value.ExpiresAt <= now)
                tickets.TryRemove(item.Key, out _);
        }
    }

    private sealed record TicketEntry(AgentVoiceTicketScope Scope, DateTimeOffset ExpiresAt);
}