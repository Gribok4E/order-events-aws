using System.Text.Json;
using Orders.Api.Outbox;
using Orders.Core;

namespace Orders.Api.Orders;

/// <summary>Creates orders and reads them.</summary>
public sealed class OrderService(IOrderStore store, TimeProvider timeProvider, ILogger<OrderService> logger)
{
    /// <summary>Saves a new order with the <see cref="OrderPlaced"/> event in the outbox.</summary>
    public async Task<Order> PlaceAsync(
        PlaceOrderRequest request,
        string correlationId,
        CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        OrderItem[] items = [.. request.Items.Select(item => new OrderItem(item.Sku, item.Quantity, item.UnitPrice))];
        var order = new Order(
            Guid.CreateVersion7(now),
            request.CustomerId,
            items,
            items.Sum(item => item.Quantity * item.UnitPrice),
            OrderStatus.Pending,
            now,
            ConfirmedAt: null,
            correlationId);

        var orderPlaced = new OrderPlaced(Guid.CreateVersion7(now), order.Id, order.CustomerId, order.Total, now);
        var message = new OutboxMessage(
            orderPlaced.EventId,
            OrderPlaced.EventType,
            JsonSerializer.Serialize(orderPlaced, OrderEventsJson.Options),
            correlationId,
            now);

        await store.AddAsync(order, message, cancellationToken);
        logger.LogInformation("Placed order {OrderId} with event {EventId}.", order.Id, orderPlaced.EventId);

        return order;
    }

    public Task<Order?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        return store.GetAsync(id, cancellationToken);
    }
}
