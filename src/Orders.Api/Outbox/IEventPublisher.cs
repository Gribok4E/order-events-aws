namespace Orders.Api.Outbox;

public interface IEventPublisher
{
    /// <summary>Sends the message to the event topic. It throws when the topic does not accept it.</summary>
    Task PublishAsync(OutboxMessage message, CancellationToken cancellationToken);
}
