using System.Threading.Channels;
using Lumora.Core.Application.Features.Billing.Notifications;
using Lumora.Core.Application.Features.EmailSettings;

namespace Lumora.Core.Api.Features.Billing.Services;

/// <summary>
/// Sends billing emails in the API process, one at a time, through the same dispatcher as every other email
/// (template, sender, rate limit, delivery log). In memory: emails still waiting when the process stops are lost; the
/// plan change itself is saved and shows on the Billing page.
/// </summary>
public sealed class BillingEmailWorker(IServiceScopeFactory scopes, ILogger<BillingEmailWorker> logger)
    : BackgroundService, IBillingEmailOutbox
{
    public const int Capacity = 500;

    private readonly Channel<BillingEmail> channel = Channel.CreateBounded<BillingEmail>(
        new BoundedChannelOptions(Capacity) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    public bool TryEnqueue(BillingEmail email)
    {
        if (channel.Writer.TryWrite(email)) return true;
        logger.LogWarning("Billing email {Template} not queued: the queue is full. UserId={UserId}", email.Template, email.UserId);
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
                    logger.LogWarning("Billing email {Template} not sent. UserId={UserId}, ErrorType={ErrorType}",
                        email.Template, email.UserId, exception.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
