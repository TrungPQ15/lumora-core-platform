public sealed record SystemInfoResponse(
    string App,
    string Status,
    string Version,
    string Environment,
    DateTime UtcNow
);