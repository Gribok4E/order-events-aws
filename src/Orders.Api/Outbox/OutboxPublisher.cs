using Microsoft.Extensions.Options;
using Orders.Api.Infrastructure;

namespace Orders.Api.Outbox;

/// <summary>Publishes outbox messages to the event topic and removes them after that.</summary>
/// <remarks>
/// A message is removed only after the topic accepted it. A crash between the two steps publishes
/// the message again on the next run, so every consumer must be idempotent.
/// </remarks>
public sealed class OutboxPublisher(
    IOutboxStore outbox,
    IEventPublisher publisher,
    IOptions<OutboxOptions> options,
    TimeProvider timeProvider,
    ILogger<OutboxPublisher> logger) : BackgroundService
{
    private readonly OutboxOptions _options = options.Value;

    /// <summary>Publishes one batch of waiting messages, the oldest first.</summary>
    /// <returns>The number of published messages.</returns>
    /// <remarks>
    /// It stops at the first message that fails, so a later message of the same run never overtakes it.
    /// The failure is logged with the event id and is not thrown.
    /// </remarks>
    public async Task<int> PublishPendingAsync(CancellationToken cancellationToken)
    {
        var messages = await outbox.GetPendingAsync(_options.BatchSize, cancellationToken);

        var published = 0;

        foreach (var message in messages)
        {
            using var scope = logger.BeginScope("CorrelationId:{CorrelationId}", message.CorrelationId);

            try
            {
                await publisher.PublishAsync(message, cancellationToken);
            }
            catch (Exception exception) when (AwsFailure.IsExpected(exception))
            {
                logger.Log(
                    AwsFailure.LogLevelFor(exception),
                    "Publishing {EventType} {EventId} failed. The next run tries again. {ErrorType}: {ErrorMessage}",
                    message.EventType,
                    message.EventId,
                    exception.GetType().Name,
                    exception.Message);

                return published;
            }

            try
            {
                await outbox.DeleteAsync(message, cancellationToken);
            }
            catch (Exception exception) when (AwsFailure.IsExpected(exception))
            {
                logger.Log(
                    AwsFailure.LogLevelFor(exception),
                    "{EventType} {EventId} was published but not removed from the outbox. The next run may publish it again. {ErrorType}: {ErrorMessage}",
                    message.EventType,
                    message.EventId,
                    exception.GetType().Name,
                    exception.Message);

                return published;
            }

            published++;
            logger.LogInformation("Published {EventType} {EventId}.", message.EventType, message.EventId);
        }

        return published;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_options.PollInterval, timeProvider);

        try
        {
            do
            {
                await PublishAllPendingAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task PublishAllPendingAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (await PublishPendingAsync(stoppingToken) == _options.BatchSize)
            {
            }
        }
        catch (Exception exception) when (AwsFailure.IsExpected(exception))
        {
            logger.Log(
                AwsFailure.LogLevelFor(exception),
                "Reading the outbox failed. The next run tries again. {ErrorType}: {ErrorMessage}",
                exception.GetType().Name,
                exception.Message);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Publishing outbox messages failed. The next run tries again.");
        }
    }
}
