using Azure.Messaging.ServiceBus;
using System.Diagnostics;
using System.Net.Mime;
using System.Text.Json;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Infrastructure.Features.Agents.Services;

public sealed class ServiceBusMessagePublisher : IQueueMessagePublisher, IAsyncDisposable
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);
    private readonly IConfiguration _configuration;
    private readonly ILogger<ServiceBusMessagePublisher> _logger;
    private readonly Lazy<ServiceBusClient> _client;

    public ServiceBusMessagePublisher(
        IConfiguration configuration,
        ILogger<ServiceBusMessagePublisher> logger)
    {
        _configuration = configuration;
        _logger = logger;
        _client = new Lazy<ServiceBusClient>(
            CreateClient,
            LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public async Task PublishAsync<TMessage>(
        string queueName,
        TMessage message,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queueName);
        ArgumentNullException.ThrowIfNull(message);

        await using var sender = _client.Value.CreateSender(queueName);
        var serviceBusMessage = new ServiceBusMessage(BinaryData.FromObjectAsJson(message, SerializerOptions))
        {
            ContentType = MediaTypeNames.Application.Json
        };

        var traceId = Activity.Current?.TraceId.ToString();
        try
        {
            await sender.SendMessageAsync(serviceBusMessage, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogError(
                exception,
                "Operation {Operation} failed in {Component}. QueueName={QueueName}, TraceId={TraceId}, ErrorType={ErrorType}, ErrorMessage={ErrorMessage}",
                "PublishMessage",
                nameof(ServiceBusMessagePublisher),
                queueName,
                traceId,
                exception.GetType().Name,
                "Service Bus message publication failed.");
            throw;
        }

        _logger.LogInformation(
            "Operation {Operation} completed in {Component}. QueueName={QueueName}, TraceId={TraceId}",
            "PublishMessage",
            nameof(ServiceBusMessagePublisher),
            queueName,
            traceId);
    }

    public async Task ScheduleAsync<TMessage>(
        string queueName,
        TMessage message,
        DateTimeOffset enqueueAt,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queueName);
        ArgumentNullException.ThrowIfNull(message);
        await using var sender = _client.Value.CreateSender(queueName);
        var serviceBusMessage = new ServiceBusMessage(BinaryData.FromObjectAsJson(message, SerializerOptions))
        {
            ContentType = MediaTypeNames.Application.Json
        };
        await sender.ScheduleMessageAsync(serviceBusMessage, enqueueAt, cancellationToken);
        _logger.LogInformation(
            "Operation {Operation} completed in {Component}. QueueName={QueueName}, EnqueueAt={EnqueueAt}",
            "ScheduleMessage", nameof(ServiceBusMessagePublisher), queueName, enqueueAt);
    }

    // Phase BW: the API consumes some queues itself (ServiceBusQueueConsumer), with the same client.
    public ServiceBusClient Client => _client.Value;

    public async ValueTask DisposeAsync()
    {
        if (_client.IsValueCreated)
        {
            await _client.Value.DisposeAsync();
        }
    }

    private string GetRequiredConnectionString()
    {
        return _configuration[ConfigurationKeys.ServiceBusConnectionString]
            ?? throw new InvalidOperationException(
                $"Configuration value '{ConfigurationKeys.ServiceBusConnectionString}' is required to publish queue messages.");
    }

    private ServiceBusClient CreateClient()
    {
        try
        {
            return new ServiceBusClient(GetRequiredConnectionString());
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException)
        {
            // SDK parsing errors must not expose credentials or be reported as invalid request input.
            throw new InvalidOperationException(
                $"Configuration value '{ConfigurationKeys.ServiceBusConnectionString}' is not a valid Service Bus connection string.");
        }
    }
}