namespace Orders.Core;

/// <summary>The event that says a new order was saved. It is the body of the SNS and SQS message.</summary>
/// <remarks>A redelivered or republished event keeps the same <c>EventId</c>.</remarks>
public sealed record OrderPlaced(
    Guid EventId,
    Guid OrderId,
    string CustomerId,
    decimal Total,
    DateTimeOffset PlacedAt)
{
    public const string EventType = "OrderPlaced";
}
