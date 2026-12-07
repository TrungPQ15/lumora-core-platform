using System.Threading.Channels;
using Lumora.Core.Application.Features.EmailSettings;
using Lumora.Core.Application.Features.HelpCenter.Interfaces;

namespace Lumora.Core.Api.Features.HelpCenter.Services;

/// <summary>
/// Sends support emails (SR-D6) in the API process, one at a time, through the same dispatcher as every other email
/// (template, sender, rate limit, delivery log). In memory: emails still waiting when the process stops are lost, and
/// the in-app notification remains.
/// </summary>
public sealed class SupportEmailWorker(IServiceScopeFactory scopes, ILogger<SupportEmailWorker> logger)
    : BackgroundService, ISupportEmailOutbox
{
    public const int Capacity = 500;

    private readonly Channel<SupportEmail> channel = Channel.CreateBounded<SupportEmail>(
        new BoundedChannelOptions(Capacity) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    public bool TryEnqueue(SupportEmail email)
    {
        if (channel.Writer.TryWrite(email)) return true;
        logger.LogWarning("Support email {Template} not queued: the queue is full. TicketId={TicketId}", email.Template, email.TicketId);
        return false;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var email in channel.Reader.ReadAllAsync(stoppingToken))
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<IEmailDispatcher>()
                        .SendAsync(email.Template, email.TenantId, email.Recipient, email.Values, stoppingToken);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    logger.LogWarning("Support email {Template} not sent. TicketId={TicketId}, ErrorType={ErrorType}",
                        email.Template, email.TicketId, exception.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
