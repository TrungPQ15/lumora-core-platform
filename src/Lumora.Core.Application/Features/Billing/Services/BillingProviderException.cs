namespace Lumora.Core.Application.Features.Billing.Services;

/// <summary>
/// A sanitized payment-provider failure; never contains provider payloads or secrets. <see cref="PaymentDeclined"/>
/// tells a declined card apart from the provider being unavailable.
/// </summary>
public sealed class BillingProviderException(string message, Exception? innerException = null,
    bool paymentDeclined = false) : Exception(message, innerException)
{
    public bool PaymentDeclined { get; } = paymentDeclined;
}
