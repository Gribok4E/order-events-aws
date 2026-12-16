namespace Orders.Api.Outbox;

public interface IOutboxStore
{
    /// <summary>Returns the oldest messages that wait to be published.</summary>
    Task<IReadOnlyList<OutboxMessage>> GetPendingAsync(int limit, CancellationToken cancellationToken);

    /// <summary>Removes a published message. Removing a message that is already gone is not an error.</summary>
    Task DeleteAsync(OutboxMessage message, CancellationToken cancellationToken);
}
