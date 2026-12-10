namespace Lumora.Core.Api.Constants;

/// <summary>Named rate-limiter policies registered at startup.</summary>
public static class RateLimitPolicies
{
    public const string PublicPricing = "publicPricing";
    public const string CouponQuote = "couponQuote";
    /// <summary>
    /// Password sign-in, sign-up and email codes, per client IP (2026-12-07). Looser than <c>twoFactor</c> because a
    /// whole office signs in from one address; each account also has its own lock (<c>SignInThrottle</c>).
    /// </summary>
    public const string Authentication = "authentication";
    /// <summary>The public pages of a channel connect link, per client IP (2026-12-10).</summary>
    public const string ChannelConnect = "channelConnect";
}
