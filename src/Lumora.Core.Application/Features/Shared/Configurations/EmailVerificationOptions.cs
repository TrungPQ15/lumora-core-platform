using System.ComponentModel.DataAnnotations;

namespace Lumora.Core.Application.Configurations;

public sealed class EmailVerificationOptions
{
    [Range(1, 60)]
    public int CodeLifetimeMinutes { get; set; } = 10;

    [Range(1, 86_400)]
    public int ResendCooldownSeconds { get; set; } = 60;

    [Range(1, 10)]
    public int MaxFailedAttempts { get; set; } = 5;
}
