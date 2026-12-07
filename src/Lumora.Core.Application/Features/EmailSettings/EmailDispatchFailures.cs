namespace Lumora.Core.Application.Features.EmailSettings;

/// <summary>
/// Which dispatch outcomes a queue consumer retries: a reached sending limit, a connection problem or a
/// render failure throw; refused, suppressed and skipped emails are final.
/// </summary>
public static class EmailDispatchFailures
{
    public static void ThrowIfRetryable(EmailDispatchResult result, string eventKey)
    {
        switch (result.Outcome)
        {
            case EmailDispatchOutcome.RateLimited:
                throw new EmailRateLimitedException(result.Detail ?? "The sending limit was reached.");
            case EmailDispatchOutcome.Failed when result.Reason == EmailDeliveryReasons.SmtpError:
                throw new InvalidOperationException($"The {eventKey} email could not be sent: {result.Detail}");
            case EmailDispatchOutcome.Failed when result.Reason == EmailDeliveryReasons.RenderFailed:
                throw new InvalidOperationException($"The {eventKey} email could not be rendered: {result.Detail}");
        }
    }
}
