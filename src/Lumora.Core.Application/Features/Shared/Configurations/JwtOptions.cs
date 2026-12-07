namespace Lumora.Core.Application.Configurations;

public class JwtOptions
{
    public string Key { get; set; } = string.Empty;
    public string Issuer { get; set; } = string.Empty;
    public string Audience { get; set; } = string.Empty;
    public int ExpireMinutes { get; set; }
    public int RefreshTokenExpireDays { get; set; }
}