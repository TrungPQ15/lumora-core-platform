using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Infrastructure.Features.Agents.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class QueuePublisherConfigurationTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("invalid-synthetic-connection-string")]
    public async Task Invalid_queue_configuration_is_a_server_error_not_a_request_format_error(string? connectionString)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                [ConfigurationKeys.ServiceBusConnectionString] = connectionString
            }).Build();
        await using var publisher = new ServiceBusMessagePublisher(
            configuration, NullLogger<ServiceBusMessagePublisher>.Instance);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => publisher.PublishAsync("test-queue", new { Message = "synthetic" }, default));
        Assert.Contains(ConfigurationKeys.ServiceBusConnectionString, error.Message);
        if (!string.IsNullOrEmpty(connectionString))
            Assert.DoesNotContain(connectionString, error.Message);
    }
}
