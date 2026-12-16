namespace Orders.Core;

/// <summary>Names of the message attributes that travel from SNS to SQS next to the event body.</summary>
public static class MessageAttributeNames
{
    public const string CorrelationId = "correlationId";

    public const string EventId = "eventId";

    public const string EventType = "eventType";
}
