namespace Lumora.Core.Application.Common.Constants;

public static class ConfigurationKeys
{
    public const string ServiceBusConnection = "ServiceBusConnection";
    public const string PostgresConnectionName = "Postgres";
    public const string ServiceBusConnectionString = "ServiceBus:ConnectionString";
    public const string MessagingTransport = "Messaging:Transport";
    /// <summary>Messages each API instance handles at once per background-work queue (default 4).</summary>
    public const string MessagingConcurrentCallsPerQueue = "Messaging:ConcurrentCallsPerQueue";
    public const string PostgresConnectionString = "ConnectionStrings:Postgres";
    public const string PrivateBlobConnectionString = "Storage:PrivateBlobConnectionString";
    public const string KeyVaultUri = "KeyVault:Uri";
    public const string MicrosoftFoundrySection = "MicrosoftFoundry";
    public const string AiUsagePricingSection = "AiUsagePricing";
    public const string AgentRuntimeSection = "AgentRuntime";
    public const string MicrosoftFoundryFileSearchSection = "MicrosoftFoundry:FileSearch";
    public const string MaintenanceSection = "Maintenance";
    public const string EmailVerificationSection = "EmailVerification";
    public const string JwtSection = "Jwt";
    public const string StripeBillingSection = "StripeBilling";
    public const string ApplicationInsightsConnectionString = "APPLICATIONINSIGHTS_CONNECTION_STRING";
}