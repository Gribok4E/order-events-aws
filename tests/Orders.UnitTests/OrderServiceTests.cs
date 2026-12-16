using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Orders.Api.Orders;
using Orders.Core;

namespace Orders.UnitTests;

public sealed class OrderServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeOrderStore _store = new();
    private readonly OrderService _service;

    public OrderServiceTests()
    {
        _service = new OrderService(_store, new FakeTimeProvider(Now), new RecordingLogger<OrderService>());
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Place_saves_a_pending_order_with_the_sum_of_its_items()
    {
        var request = new PlaceOrderRequest
        {
            CustomerId = "customer-1",
            Items =
            [
                new OrderItemRequest { Sku = "A", Quantity = 2, UnitPrice = 9.99m },
                new OrderItemRequest { Sku = "B", Quantity = 1, UnitPrice = 0.02m },
            ],
        };

        var order = await _service.PlaceAsync(request, "corr-1", Cancellation);

        Assert.Equal(20.00m, order.Total);
        Assert.Equal(OrderStatus.Pending, order.Status);
        Assert.Equal(Now, order.CreatedAt);
        Assert.Null(order.ConfirmedAt);
        Assert.Equal("corr-1", order.CorrelationId);
        Assert.Equal(7, order.Id.Version);
        Assert.Same(order, Assert.Single(_store.Added).Order);
    }

    [Fact]
    public async Task Place_saves_an_outbox_message_that_describes_the_order()
    {
        var request = new PlaceOrderRequest
        {
            CustomerId = "customer-1",
            Items = [new OrderItemRequest { Sku = "A", Quantity = 3, UnitPrice = 1.50m }],
        };

        var order = await _service.PlaceAsync(request, "corr-2", Cancellation);

        var message = Assert.Single(_store.Added).Message;
        Assert.Equal(OrderPlaced.EventType, message.EventType);
        Assert.Equal("corr-2", message.CorrelationId);
        Assert.Equal(Now, message.CreatedAt);

        var orderPlaced = JsonSerializer.Deserialize<OrderPlaced>(message.Payload, OrderEventsJson.Options);
        Assert.Equal(new OrderPlaced(message.EventId, order.Id, "customer-1", 4.50m, Now), orderPlaced);
        Assert.NotEqual(order.Id, message.EventId);
    }

    [Fact]
    public async Task Get_returns_null_for_an_unknown_order()
    {
        Assert.Null(await _service.GetAsync(Guid.NewGuid(), Cancellation));
    }
}
