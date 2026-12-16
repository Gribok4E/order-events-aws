using Orders.Api.Outbox;

namespace Orders.Api.Orders;

public interface IOrderStore
{
    /// <summary>Saves the order and its outbox message together. Both are saved, or none of them.</summary>
    Task AddAsync(Order order, OutboxMessage message, CancellationToken cancellationToken);

    /// <summary>Returns the order, or <c>null</c> when it does not exist.</summary>
    Task<Order?> GetAsync(Guid id, CancellationToken cancellationToken);
}
