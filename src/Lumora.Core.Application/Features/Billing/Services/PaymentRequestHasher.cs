using System.Security.Cryptography;
using System.Text;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Services;

internal static class PaymentRequestHasher
{
    public static string Compute(
      SubscriptionPlan plan,
      decimal amount,
      string currency)
    {
        var canonicalRequest = $"{plan}|{amount:0.00}|{currency.ToUpperInvariant()}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonicalRequest));
        return Convert.ToHexString(hash);
    }
}
