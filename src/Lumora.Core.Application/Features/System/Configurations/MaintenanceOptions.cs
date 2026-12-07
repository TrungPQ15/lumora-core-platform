namespace Lumora.Core.Application.Features.System.Configurations;

public sealed class MaintenanceOptions
{
    public bool Enabled { get; set; }
    public string? Message { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? EstimatedEndAt { get; set; }
}
