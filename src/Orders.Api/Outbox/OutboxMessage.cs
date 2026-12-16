namespace Orders.Api.Outbox;

/// <summary>An event that is saved with the order and waits to be published.</summary>
public sealed record OutboxMessage(
    Guid EventId,
    string EventType,
    string Payload,
    string CorrelationId,
    DateTimeOffset CreatedAt);
