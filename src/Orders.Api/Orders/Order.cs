using Orders.Core;

namespace Orders.Api.Orders;

public sealed record OrderItem(string Sku, int Quantity, decimal UnitPrice);

public sealed record Order(
    Guid Id,
    string CustomerId,
    IReadOnlyList<OrderItem> Items,
    decimal Total,
    OrderStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ConfirmedAt,
    string CorrelationId);
