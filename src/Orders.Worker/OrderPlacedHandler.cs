using System.Text.Json;
using Amazon.Lambda.SQSEvents;
using Amazon.Runtime;
using Microsoft.Extensions.Logging;
using Orders.Core;

namespace Orders.Worker;

/// <summary>Handles a batch of SQS messages that carry <see cref="OrderPlaced"/> events.</summary>
public sealed class OrderPlacedHandler(
    IOrderConfirmationStore store,
    TimeProvider timeProvider,
    ILogger<OrderPlacedHandler> logger)
{
    /// <summary>Handles every message of the batch and reports the ones that failed.</summary>
    /// <remarks>
    /// One bad message does not fail the batch. SQS delivers only the reported messages again and moves
    /// a message to the dead-letter queue after too many deliveries. It never throws: when the token is
    /// cancelled, the messages that are not finished are reported as failed.
    /// </remarks>
    public async Task<SQSBatchResponse> HandleAsync(SQSEvent sqsEvent, CancellationToken cancellationToken)
    {
        var failures = new List<SQSBatchResponse.BatchItemFailure>();

        foreach (var message in sqsEvent.Records ?? [])
        {
            using var scope = logger.BeginScope(
                "CorrelationId:{CorrelationId} MessageId:{MessageId}",
                ReadCorrelationId(message),
                message.MessageId);

            if (!await TryHandleAsync(message, cancellationToken))
            {
                failures.Add(new SQSBatchResponse.BatchItemFailure { ItemIdentifier = message.MessageId });
            }
        }

        return new SQSBatchResponse(failures);
    }

    private static string ReadCorrelationId(SQSEvent.SQSMessage message)
    {
        return ReadAttribute(message, MessageAttributeNames.CorrelationId) ?? message.MessageId;
    }

    private static string? ReadAttribute(SQSEvent.SQSMessage message, string name)
    {
        return message.MessageAttributes is { } attributes
            && attributes.TryGetValue(name, out var attribute)
            && !string.IsNullOrWhiteSpace(attribute.StringValue)
                ? attribute.StringValue
                : null;
    }

    private static OrderPlaced? Parse(SQSEvent.SQSMessage message)
    {
        if (ReadAttribute(message, MessageAttributeNames.EventType) is { } eventType
            && eventType != OrderPlaced.EventType)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(message.Body))
        {
            return null;
        }

        try
        {
            var orderPlaced = JsonSerializer.Deserialize<OrderPlaced>(message.Body, OrderEventsJson.Options);

            return orderPlaced is { } parsed && parsed.EventId != Guid.Empty && parsed.OrderId != Guid.Empty
                ? parsed
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsAwsFailure(Exception exception)
    {
        return exception is AmazonServiceException or AmazonClientException or HttpRequestException or TimeoutException;
    }

    private async Task<bool> TryHandleAsync(SQSEvent.SQSMessage message, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("No time is left for this message. SQS delivers it again.");
            return false;
        }

        if (Parse(message) is not { } orderPlaced)
        {
            logger.LogWarning("The message is not a valid OrderPlaced event.");
            return false;
        }

        try
        {
            var result = await store.ConfirmAsync(orderPlaced, timeProvider.GetUtcNow(), cancellationToken);

            switch (result)
            {
                case ConfirmationResult.Confirmed:
                    logger.LogInformation(
                        "Confirmed order {OrderId} for event {EventId}.",
                        orderPlaced.OrderId,
                        orderPlaced.EventId);
                    return true;
                case ConfirmationResult.Duplicate:
                    logger.LogInformation(
                        "Skipped event {EventId} of order {OrderId}. It was handled before.",
                        orderPlaced.EventId,
                        orderPlaced.OrderId);
                    return true;
                default:
                    logger.LogWarning(
                        "Order {OrderId} of event {EventId} does not exist.",
                        orderPlaced.OrderId,
                        orderPlaced.EventId);
                    return false;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(
                "No time was left to finish event {EventId}. SQS delivers it again.",
                orderPlaced.EventId);
            return false;
        }
        catch (Exception exception) when (IsAwsFailure(exception))
        {
            logger.LogWarning(
                "Handling event {EventId} failed. SQS delivers it again. {ErrorType}: {ErrorMessage}",
                orderPlaced.EventId,
                exception.GetType().Name,
                exception.Message);
            return false;
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Handling event {EventId} failed. SQS delivers it again.", orderPlaced.EventId);
            return false;
        }
    }
}
