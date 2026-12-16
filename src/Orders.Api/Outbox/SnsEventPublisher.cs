using Amazon.SimpleNotificationService;
using Amazon.SimpleNotificationService.Model;
using Microsoft.Extensions.Options;
using Orders.Api.Infrastructure;
using Orders.Core;

namespace Orders.Api.Outbox;

internal sealed class SnsEventPublisher(
    IAmazonSimpleNotificationService sns,
    IOptions<OrdersOptions> options) : IEventPublisher
{
    private const string StringType = "String";

    private readonly string _topicArn = options.Value.TopicArn;

    /// <inheritdoc />
    /// <remarks>The event id, the event type and the correlation id travel as message attributes.</remarks>
    public async Task PublishAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        await sns.PublishAsync(
            new PublishRequest
            {
                TopicArn = _topicArn,
                Message = message.Payload,
                MessageAttributes = new Dictionary<string, MessageAttributeValue>
                {
                    [MessageAttributeNames.EventId] = Text(message.EventId.ToString()),
                    [MessageAttributeNames.EventType] = Text(message.EventType),
                    [MessageAttributeNames.CorrelationId] = Text(message.CorrelationId),
                },
            },
            cancellationToken);
    }

    private static MessageAttributeValue Text(string value)
    {
        return new MessageAttributeValue { DataType = StringType, StringValue = value };
    }
}
