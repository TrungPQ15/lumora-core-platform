using System.Runtime.CompilerServices;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Agents.Runtime;
using Lumora.Core.Application.Features.Ontology.Functions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Lumora.Core.Tests;

/// <summary>Phase 10: provider failures that are safe to retry.</summary>
public sealed class Phase10Tests
{
    [Fact]
    public async Task A_model_call_that_fails_before_it_started_is_retried_once()
    {
        var provider = new Script([Step.FailBeforeStart, Step.Reply]);
        var events = await RunAsync(provider);
        Assert.Equal(2, provider.Calls);
        var done = Assert.IsType<AgentRunCompleted>(events[^1]);
        Assert.Equal(1, done.ModelCalls);
        Assert.Contains(events, item => item is AgentRunTextDelta { Text: "Hello" });
    }

    [Fact]
    public async Task A_second_failure_before_start_or_a_failure_after_start_ends_the_reply()
    {
        var twice = new Script([Step.FailBeforeStart, Step.FailBeforeStart]);
        Assert.IsType<AgentRunFailed>((await RunAsync(twice))[^1]);
        Assert.Equal(2, twice.Calls);
        // The provider has the turn once it started, so the message is never sent twice.
        var started = new Script([Step.FailAfterStart, Step.Reply]);
        Assert.IsType<AgentRunFailed>((await RunAsync(started))[^1]);
        Assert.Equal(1, started.Calls);
    }

    [Fact]
    public async Task A_failed_code_run_ends_the_reply_with_its_own_code_and_is_not_retried()
    {
        var provider = new Script([Step.CodeRunFailed, Step.Reply]);
        var failed = Assert.IsType<AgentRunFailed>((await RunAsync(provider))[^1]);
        Assert.Equal(AgentRunErrorCodes.CodeRunFailed, failed.ErrorCode);
        Assert.Equal(1, provider.Calls);
        // Other provider errors keep the general code.
        var other = Assert.IsType<AgentRunFailed>((await RunAsync(new Script([Step.FailAfterStart])))[^1]);
        Assert.Equal(AgentRunErrorCodes.ProviderUnavailable, other.ErrorCode);
    }

    [Fact]
    public async Task A_reached_rate_limit_ends_the_reply_as_a_busy_model()
    {
        var provider = new Script([Step.ModelBusy]);
        var failed = Assert.IsType<AgentRunFailed>((await RunAsync(provider))[^1]);
        Assert.Equal(AgentRunErrorCodes.ModelBusy, failed.ErrorCode);
    }

    private static async Task<List<AgentRunLoopEvent>> RunAsync(IAgentChatProviderService provider)
    {
        var options = Options.Create(new AgentRuntimeOptions { ModelRetryDelay = TimeSpan.Zero });
        var registry = new OntologyFunctionRegistry([], options, NullLogger<OntologyFunctionRegistry>.Instance);
        var loop = new AgentRunLoop(provider, registry, options);
        var context = new OntologyFunctionContext(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), new OntologyCitationScope());
        var events = new List<AgentRunLoopEvent>();
        await foreach (var item in loop.RunAsync(new AgentRunLoopRequest(new AgentChatProviderRequest("model", "Hi"), [], context), default))
            events.Add(item);
        return events;
    }

    private enum Step { FailBeforeStart, FailAfterStart, CodeRunFailed, ModelBusy, Reply }

    private sealed class Script(Step[] steps) : IAgentChatProviderService
    {
        public int Calls { get; private set; }

        public Task<Result<AgentChatProviderResult>> SendMessageAsync(AgentChatProviderRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public async IAsyncEnumerable<AgentChatProviderStreamEvent> StreamMessageAsync(AgentChatProviderRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            switch (steps[Calls++])
            {
                case Step.FailBeforeStart:
                    yield return new(Error: "ProviderUnavailable");
                    break;
                case Step.CodeRunFailed:
                    yield return new(ProviderConversationId: "conv-1", IsStarted: true);
                    yield return new(Error: AgentRunErrorCodes.CodeRunFailed);
                    break;
                case Step.ModelBusy:
                    yield return new(ProviderConversationId: "conv-1", IsStarted: true);
                    yield return new(Error: AgentRunErrorCodes.ModelBusy);
                    break;
                case Step.FailAfterStart:
                    yield return new(ProviderConversationId: "conv-1", IsStarted: true);
                    yield return new(Error: "Foundry did not complete the response.");
                    break;
                default:
                    yield return new(ProviderConversationId: "conv-1", IsStarted: true);
                    yield return new(Text: "Hello");
                    yield return new(IsCompleted: true, InputTokenCount: 3, OutputTokenCount: 1);
                    break;
            }
        }
    }
}
