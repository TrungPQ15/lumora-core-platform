using Lumora.Core.Api.Features.Agents.Services;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class AgentVoiceTicketStoreTests
{
    [Fact]
    public void Tickets_are_single_use_and_bound_to_the_issued_scope()
    {
        var store = new AgentVoiceTicketStore();
        var scope = new AgentVoiceTicketScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        Assert.True(store.TryIssue(scope, out var ticket));
        Assert.NotEmpty(ticket);
        Assert.True(store.TryConsume(ticket, out var consumed));
        Assert.Equal(scope, consumed);
        Assert.False(store.TryConsume(ticket, out _));
        Assert.False(store.TryConsume("invalid", out _));
    }
}
