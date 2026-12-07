using System.Text.Json;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Ontology.Functions;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Enums;
using Microsoft.Extensions.Options;

namespace Lumora.Core.Application.Features.Agents.Runtime;

public abstract record AgentRunLoopEvent;
public sealed record AgentRunStarted(string ProviderConversationId) : AgentRunLoopEvent;
public sealed record AgentRunReasoningDelta(string Text) : AgentRunLoopEvent;
public sealed record AgentRunTextDelta(string Text) : AgentRunLoopEvent;
public sealed record AgentRunToolStarted(
    Guid StepId, AgentChatToolCall Call, OntologyFunctionCallDescription Description) : AgentRunLoopEvent;
public sealed record AgentRunToolCompleted(
    Guid StepId, OntologyFunctionInvocation Invocation, TimeSpan Duration) : AgentRunLoopEvent;
// GeneratedFiles: files the code interpreter wrote that any model call of the reply cited, without duplicates.
// CodeContainers: the containers the reply's code ran in, to find files it wrote but the answer did not cite.
// Output: the typed output session.output returned (Phase 16); the session then ends.
public sealed record AgentRunCompleted(
    long? InputTokens, long? OutputTokens, int ModelCalls, IReadOnlyList<AgentChatGeneratedFile>? GeneratedFiles = null,
    long? CachedInputTokens = null, IReadOnlyList<string>? CodeContainers = null, JsonElement? Output = null,
    long? CacheWriteInputTokens = null)
    : AgentRunLoopEvent;
// The model asked the person a question (clarification.request, Phase 16). The run stops; the answer is later returned
// as CallId's result together with OtherResults, the results of the turn's other calls, which the provider also awaits.
// Phase 19: the run may instead (or also) wait for decisions on connector calls (Approvals, with no question when only those);
// AutoApprovals are the decisions the run made itself (the person's "Always allow"), sent together with the person's.
public sealed record AgentRunPaused(
    string CallId, string Question, IReadOnlyList<Ontology.Functions.ClarificationQuestion> Questions, IReadOnlyList<AgentChatToolResult> OtherResults,
    long? InputTokens, long? OutputTokens, int ModelCalls, long? CachedInputTokens, long? CacheWriteInputTokens = null,
    IReadOnlyList<AgentToolApprovalRequest>? Approvals = null, IReadOnlyList<AgentToolApprovalDecision>? AutoApprovals = null)
    : AgentRunLoopEvent
{
    public bool AsksQuestion => CallId.Length > 0;
}
public sealed record AgentRunFailed(
    AgentRunStatus Status, string ErrorCode, long? InputTokens, long? OutputTokens, int ModelCalls) : AgentRunLoopEvent;

// CanContinue, for work that runs without the person in the request (P8-D3): checked before every model call after
// the first and before every function call; false ends the run with AccessRevoked.
public sealed record AgentRunLoopRequest(
    AgentChatProviderRequest FirstTurn,
    IReadOnlyList<OntologyFunctionTool> Tools,
    OntologyFunctionContext FunctionContext,
    Func<CancellationToken, Task<bool>>? CanContinue = null);

public static class AgentRunErrorCodes
{
    public const string ProviderUnavailable = "ProviderUnavailable";
    // The provider's code interpreter run failed or was cut off (KF-5); the reply ends with this code.
    public const string CodeRunFailed = "CodeRunFailed";
    // The model deployment's rate limit was reached (for example tokens per minute); trying again shortly may work.
    public const string ModelBusy = "ModelBusy";
    public const string ModelCallLimit = "ModelCallLimit";
    // An agent that ends with an output answered twice without returning it.
    public const string OutputMissing = "OutputMissing";
    public const string AccessRevoked = "AccessRevoked";
}

// Drives model calls and tool calls for one reply. It never touches persistence: callers record the
// events. Tool calls run sequentially in provider order; every call, valid or not, gets a result so
// the model can recover. Cancellation propagates to the caller.
public sealed class AgentRunLoop(
    IAgentChatProviderService provider,
    IOntologyFunctionRegistry functions,
    IOptions<AgentRuntimeOptions> options)
{
    public const string FinalStepInstruction =
        "This is your last step for this reply: answer the person now with what you have. Do not call any function.";

    public async IAsyncEnumerable<AgentRunLoopEvent> RunAsync(
        AgentRunLoopRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var limits = options.Value;
        var appTools = request.Tools.Where(tool => tool.Kind == OntologyFunctionKind.AppExecuted).ToArray();
        var codeTool = request.Tools.FirstOrDefault(tool => tool.ApiName == OntologyFunctionApiNames.FilesAnalyze);
        var webTool = request.Tools.FirstOrDefault(tool => tool.ApiName == OntologyFunctionApiNames.WebSearch);
        var connectorsTool = request.Tools.FirstOrDefault(tool => tool.ApiName == OntologyFunctionApiNames.ConnectorsCall);
        var offered = appTools.Select(tool => tool.ToolName).ToHashSet(StringComparer.Ordinal);
        var providerTools = appTools.Length == 0
            ? null
            : appTools.Select(tool => new AgentChatProviderTool(tool.ToolName, tool.Description, tool.ParameterSchema)).ToArray();
        var hostedSteps = new Dictionary<string, (Guid StepId, long StartedAt)>(StringComparer.Ordinal);
        var turn = request.FirstTurn with
        {
            Tools = providerTools,
            WebSearch = webTool is not null,
            McpServers = connectorsTool is null ? null : request.FunctionContext.Connectors
        };
        string? conversationId = null;
        var usage = new UsageTotals();
        var modelCalls = 0;
        var generatedFiles = new List<AgentChatGeneratedFile>();
        var codeContainers = new List<string>();
        var signals = request.FunctionContext.Signals;
        // An agent that must end with an output gets one reminder when it answers without returning it.
        var outputRemindersLeft = signals?.OutputSchema is null ? 0 : 1;

        while (true)
        {
            if (modelCalls == limits.MaxModelCalls)
            {
                yield return new AgentRunFailed(AgentRunStatus.LimitReached, AgentRunErrorCodes.ModelCallLimit,
                    usage.Input, usage.Output, modelCalls);
                yield break;
            }

            if (modelCalls > 0 && request.CanContinue is { } canContinue && !await canContinue(cancellationToken))
            {
                yield return new AgentRunFailed(AgentRunStatus.Failed, AgentRunErrorCodes.AccessRevoked, usage.Input, usage.Output, modelCalls);
                yield break;
            }

            // The last model call the limit allows answers with what the tools returned so far: it gets no functions,
            // so the reply ends with an answer instead of stopping between a tool call and its result (which also
            // leaves the provider conversation waiting for that result) (2026-11-27).
            if (modelCalls == limits.MaxModelCalls - 1 && turn.ToolResults is { Count: > 0 })
                turn = turn with
                {
                    Tools = null,
                    WebSearch = false,
                    McpServers = null,
                    Instructions = (turn.Instructions is { Length: > 0 } instructions ? instructions + "\n\n" : "") + FinalStepInstruction
                };

            modelCalls++;
            IReadOnlyList<AgentChatToolCall>? toolCalls = null;
            IReadOnlyList<AgentToolApprovalRequest>? approvalRequests = null;
            var completed = false;
            var failed = false;
            string? failure = null;
            // P10-D1: a call that fails before the provider confirms it started (so it has recorded nothing of this turn) is
            // retried once; any failure after that ends the reply as before.
            var started = false;
            for (var attempt = 0; ; attempt++)
            {
                await foreach (var item in provider.StreamMessageAsync(turn, cancellationToken))
                {
                    if (!string.IsNullOrWhiteSpace(item.Error))
                    {
                        failed = true;
                        failure = item.Error is AgentRunErrorCodes.CodeRunFailed or AgentRunErrorCodes.ModelBusy ? item.Error : null;
                        break;
                    }
                    started |= item.IsStarted;

                    if (item.IsStarted && conversationId is null)
                    {
                        if (string.IsNullOrWhiteSpace(item.ProviderConversationId))
                        {
                            failed = true;
                            break;
                        }
                        conversationId = item.ProviderConversationId;
                        yield return new AgentRunStarted(conversationId);
                    }

                    if (conversationId is null && (item.Text is not null || item.ReasoningText is not null || item.IsCompleted))
                    {
                        failed = true;
                        break;
                    }

                    if (!string.IsNullOrEmpty(item.ReasoningText))
                        yield return new AgentRunReasoningDelta(item.ReasoningText);
                    // Provider-hosted calls (the code interpreter, web search) run inside this model call; trace each one.
                    if (item.HostedToolCall is { } hosted &&
                        (hosted.Kind switch
                        {
                            AgentHostedToolKind.WebSearch => webTool,
                            AgentHostedToolKind.Mcp => connectorsTool,
                            _ => codeTool
                        }) is { } hostedTool)
                    {
                        if (!hostedSteps.TryGetValue(hosted.Id, out var hostedStep))
                        {
                            hostedStep = (Guid.CreateVersion7(), Stopwatch.GetTimestamp());
                            hostedSteps[hosted.Id] = hostedStep;
                            yield return new AgentRunToolStarted(hostedStep.StepId,
                                new AgentChatToolCall(hosted.Id, hostedTool.ToolName, ""),
                                new OntologyFunctionCallDescription(hostedTool.ApiName, hostedTool.DisplayName, ""));
                        }
                        if (hosted.IsCompleted && hosted.ContainerId is { } container && !codeContainers.Contains(container))
                            codeContainers.Add(container);
                        if (hosted.IsCompleted)
                            yield return new AgentRunToolCompleted(hostedStep.StepId, HostedInvocation(hostedTool.ApiName, hosted),
                                Stopwatch.GetElapsedTime(hostedStep.StartedAt));
                    }
                    if (!string.IsNullOrEmpty(item.Text))
                        yield return new AgentRunTextDelta(item.Text);
                    if (item.IsCompleted)
                    {
                        usage.Add(item.InputTokenCount, item.OutputTokenCount, item.CachedInputTokenCount, item.CacheWriteInputTokenCount);
                        toolCalls = item.ToolCalls;
                        approvalRequests = item.McpApprovalRequests;
                        foreach (var page in item.WebSources ?? [])
                            if (webTool is not null) request.FunctionContext.Citations.MarkerForWeb(page.Url, page.Title);
                        foreach (var file in item.GeneratedFiles ?? [])
                            if (!generatedFiles.Any(known => known.ContainerId == file.ContainerId && known.FileId == file.FileId))
                                generatedFiles.Add(file);
                        completed = true;
                        break;
                    }
                }
                if (failed && !started && attempt == 0)
                {
                    failed = false;
                    failure = null;
                    await Task.Delay(limits.ModelRetryDelay, cancellationToken);
                    continue;
                }
                break;
            }

            if (failed || !completed)
            {
                yield return new AgentRunFailed(AgentRunStatus.Failed, failure ?? AgentRunErrorCodes.ProviderUnavailable,
                    usage.Input, usage.Output, modelCalls);
                yield break;
            }

            // Phase 19: connector calls waiting for approval. Remembered "Always allow" tools are approved here; the rest wait for
            // the person in direct chat, and are denied where nobody can decide.
            var (decided, toAsk) = SplitApprovals(approvalRequests, request.FunctionContext);
            if (toolCalls is not { Count: > 0 } && (decided.Count > 0 || toAsk.Count > 0))
            {
                if (toAsk.Count > 0)
                {
                    yield return new AgentRunPaused("", "", [], [], usage.Input, usage.Output, modelCalls, usage.Cached, usage.Written,
                        toAsk, decided);
                    yield break;
                }
                turn = request.FirstTurn with
                {
                    Message = "",
                    ProviderConversationId = conversationId,
                    Attachments = null,
                    Tools = providerTools,
                    ToolResults = null,
                    McpApprovals = decided
                };
                continue;
            }

            if (toolCalls is not { Count: > 0 })
            {
                if (outputRemindersLeft > 0)
                {
                    outputRemindersLeft--;
                    turn = request.FirstTurn with
                    {
                        Message = "Return the result now by calling session_output with every required field.",
                        ProviderConversationId = conversationId,
                        Attachments = null,
                        Tools = providerTools,
                        ToolResults = null,
                        McpApprovals = null
                    };
                    continue;
                }
                yield return new AgentRunCompleted(usage.Input, usage.Output, modelCalls,
                    generatedFiles.Count == 0 ? null : generatedFiles.ToArray(), usage.Cached,
                    codeContainers.Count == 0 ? null : codeContainers.ToArray(), CacheWriteInputTokens: usage.Written);
                yield break;
            }

            var results = new List<AgentChatToolResult>(toolCalls.Count);
            string? pausedCallId = null;
            foreach (var call in toolCalls)
            {
                if (request.CanContinue is { } stillAllowed && !await stillAllowed(cancellationToken))
                {
                    yield return new AgentRunFailed(AgentRunStatus.Failed, AgentRunErrorCodes.AccessRevoked, usage.Input, usage.Output, modelCalls);
                    yield break;
                }
                var stepId = Guid.CreateVersion7();
                yield return new AgentRunToolStarted(stepId, call, functions.Describe(call.Name, call.Arguments));
                var startedAt = Stopwatch.GetTimestamp();
                var invocation = offered.Contains(call.Name)
                    ? await functions.InvokeAsync(request.FunctionContext, call.Name, call.Arguments, cancellationToken)
                    : new OntologyFunctionInvocation(call.Name, "", OntologyFunctionResult.Failure(
                        OntologyFunctionErrorCodes.UnknownFunction, $"The function '{call.Name}' is not available."));
                yield return new AgentRunToolCompleted(stepId, invocation, Stopwatch.GetElapsedTime(startedAt));
                // The first clarification pauses the run; its result is the person's answer, given when the run resumes.
                if (pausedCallId is null && signals is { IsPaused: true } && invocation.Result.Succeeded &&
                    invocation.ApiName == Lumora.Core.Domain.Constants.OntologyFunctionApiNames.ClarificationRequest)
                {
                    pausedCallId = call.Id;
                    continue;
                }
                results.Add(new(call.Id, Bound(invocation.Result.ModelContent, limits.MaxFunctionOutputChars)));
                // A valid output ends the session: no further model call.
                if (signals?.Output is { } output)
                {
                    yield return new AgentRunCompleted(usage.Input, usage.Output, modelCalls,
                        generatedFiles.Count == 0 ? null : generatedFiles.ToArray(), usage.Cached,
                        codeContainers.Count == 0 ? null : codeContainers.ToArray(), output, usage.Written);
                    yield break;
                }
            }
            if (pausedCallId is not null || toAsk.Count > 0)
            {
                yield return pausedCallId is not null
                    ? new AgentRunPaused(pausedCallId, signals!.Question!, signals.Questions!, results,
                        usage.Input, usage.Output, modelCalls, usage.Cached, usage.Written, toAsk.Count > 0 ? toAsk : null, decided)
                    : new AgentRunPaused("", "", [], results, usage.Input, usage.Output, modelCalls, usage.Cached, usage.Written,
                        toAsk, decided);
                yield break;
            }

            // Continue in the same provider conversation with only the function results.
            turn = request.FirstTurn with
            {
                Message = "",
                ProviderConversationId = conversationId,
                Attachments = null,
                Tools = providerTools,
                ToolResults = results,
                McpApprovals = decided.Count > 0 ? decided : null
            };
        }
    }

    // Approves the person's remembered tools and calls of "Allow all" connectors; in runs without a person (no session
    // signals: groups, evaluations) every other call is denied, otherwise it waits for the person.
    public static (List<AgentToolApprovalDecision> Decided, List<AgentToolApprovalRequest> Ask) SplitApprovals(
        IReadOnlyList<AgentToolApprovalRequest>? requests, OntologyFunctionContext context)
    {
        var decided = new List<AgentToolApprovalDecision>();
        var ask = new List<AgentToolApprovalRequest>();
        foreach (var pending in requests ?? [])
        {
            var server = context.Connectors?.FirstOrDefault(item => item.Label == pending.ServerLabel);
            if (server is not null && (server.Approval == Lumora.Core.Domain.Entities.AgentConnectorApprovalMode.AllowAll ||
                    server.AlwaysAllowedTools?.Contains(pending.ToolName, StringComparer.Ordinal) == true))
                decided.Add(new(pending.Id, true));
            else if (server is null || context.Signals is null)
                decided.Add(new(pending.Id, false));
            else
                ask.Add(pending);
        }
        return (decided, ask);
    }

    private const string TruncationMarker = "\n[Result truncated]";

    public const string CodeExecutionFailed = "CodeExecutionFailed";
    public const string WebSearchFailed = "WebSearchFailed";
    public const string ConnectorCallFailed = "ConnectorCallFailed";

    private static OntologyFunctionInvocation HostedInvocation(string apiName, AgentChatHostedToolCall call)
    {
        if (call.Kind == AgentHostedToolKind.Mcp)
        {
            var toolOutput = call.Logs ?? "";
            var toolResult = call.Succeeded
                ? OntologyFunctionResult.Success(toolOutput, toolOutput.Length == 0 ? "(no output)" : toolOutput)
                : OntologyFunctionResult.Failure(ConnectorCallFailed, toolOutput.Length == 0 ? "The connector call failed." : toolOutput);
            return new(apiName, call.Name ?? "", toolResult, call.Code);
        }
        if (call.Kind == AgentHostedToolKind.WebSearch)
        {
            var pages = call.Logs ?? "";
            var search = call.Succeeded
                ? OntologyFunctionResult.Success(pages, pages.Length == 0 ? "(no pages listed)" : pages)
                : OntologyFunctionResult.Failure(WebSearchFailed, "The web search did not complete.");
            var query = (call.Code ?? "").Trim();
            return new(apiName, query.Length <= 200 ? query : string.Concat(query.AsSpan(0, 199), "…"), search, call.Code);
        }
        var output = call.Logs ?? "";
        if (call.ImageOutputCount > 0)
            output = $"{output}\n[{call.ImageOutputCount} image output(s) omitted]".TrimStart('\n');
        var result = call.Succeeded
            ? OntologyFunctionResult.Success(output, output.Length == 0 ? "(no output)" : output)
            : OntologyFunctionResult.Failure(CodeExecutionFailed, "The code run did not complete.");
        return new(apiName, SummarizeCode(call.Code), result, call.Code);
    }

    // Models usually describe a step in a comment near the top ("# Sum the volume per office"), often
    // after the imports; use the first such comment, otherwise the first line of code.
    public static string SummarizeCode(string? code)
    {
        var lines = (code ?? "").Split('\n').Select(item => item.Trim()).Where(item => item.Length > 0).Take(5).ToArray();
        var comment = lines.Select(line => line.TrimStart('#', ' ')).Where((text, index) => lines[index].StartsWith('#') && text.Length > 0)
            .FirstOrDefault();
        return comment ?? lines.FirstOrDefault(line => !line.StartsWith('#')) ?? "";
    }

    private static string Bound(string content, int maxLength) =>
        content.Length <= maxLength
            ? content
            : string.Concat(content.AsSpan(0, maxLength - TruncationMarker.Length), TruncationMarker);

    // Totals are unknown (null) until a model call completes, and stay unknown once any completed call
    // reports no usage; unknown is never reported as zero.
    private sealed class UsageTotals
    {
        private bool _known;
        private bool _unknown;
        private long _input;
        private long _output;
        private long _cached;
        private long _written;

        public long? Input => _known && !_unknown ? _input : null;
        public long? Output => _known && !_unknown ? _output : null;
        // Calls that did not report a cache count are counted as uncached, which never under-estimates cost.
        public long? Cached => _known && !_unknown ? _cached : null;
        // Input tokens the provider wrote to its prompt cache (never more than the uncached input).
        public long? Written => _known && !_unknown ? _written : null;

        public void Add(long? input, long? output, long? cached = null, long? written = null)
        {
            _known = true;
            if (input is null || output is null) _unknown = true;
            else
            {
                _input += input.Value;
                _output += output.Value;
                var fromCache = Math.Clamp(cached ?? 0, 0, input.Value);
                _cached += fromCache;
                _written += Math.Clamp(written ?? 0, 0, input.Value - fromCache);
            }
        }
    }
}
