namespace Lumora.Core.Application.Common.Constants;

public static class AiModelDeploymentMetadataKeys
{
    public const string Key = "key";
    public const string ApiKey = "apikey";
    public const string Secret = "secret";
    public const string Password = "password";
    public const string Token = "token";
    public const string AccessToken = "accesstoken";
    public const string RefreshToken = "refreshtoken";
    public const string Jwt = "jwt";
    public const string ConnectionString = "connectionstring";
    public const string PrivateUrl = "privateurl";
    public const string SasToken = "sastoken";

    public static IReadOnlySet<string> Forbidden { get; } = new HashSet<string>(
        StringComparer.OrdinalIgnoreCase)
    {
        Key,
        ApiKey,
        Secret,
        Password,
        Token,
        AccessToken,
        RefreshToken,
        Jwt,
        ConnectionString,
        PrivateUrl,
        SasToken
    };
}
