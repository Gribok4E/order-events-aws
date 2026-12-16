using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Amazon.SQS.Model;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Orders.Api.Infrastructure;
using Orders.Api.Orders;
using Orders.Api.Outbox;
using Orders.Core;

namespace Orders.IntegrationTests;

/// <summary>The whole flow on LocalStack: HTTP request, DynamoDB transaction, outbox, SNS, SQS, worker.</summary>
public sealed class OrderFlowTests(LocalStackFixture aws)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly object ValidOrder = new
    {
        customerId = "customer-1",
        items = new[] { new { sku = "SKU-1", quantity = 2, unitPrice = 9.99m } },
    };

    private readonly FakeTimeProvider _workerClock = new(new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.Zero));

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_placed_order_is_confirmed_by_the_worker()
    {
        var stack = await OrderEventsStack.CreateAsync(aws, Cancellation);
        await using var app = new OrdersApp(aws, stack);
        using var client = app.CreateClient();
        var pump = new WorkerPump(aws, stack, _workerClock);

        var created = await client.PostAsJsonAsync("/orders", ValidOrder, Cancellation);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var placed = await ReadOrderAsync(created);
        Assert.Equal(OrderStatus.Pending, placed.Status);
        Assert.Equal(19.98m, placed.Total);
        Assert.Null(placed.ConfirmedAt);

        await pump.RunUntilAsync(() => Task.FromResult(pump.Received.Count > 0), Cancellation);

        var fromLocation = await client.GetAsync(created.Headers.Location, Cancellation);
        Assert.Equal(HttpStatusCode.OK, fromLocation.StatusCode);
        var confirmed = await ReadOrderAsync(fromLocation);
        Assert.Equal(placed.Id, confirmed.Id);
        Assert.Equal(OrderStatus.Confirmed, confirmed.Status);
        Assert.Equal(_workerClock.GetUtcNow(), confirmed.ConfirmedAt);
        Assert.Equal(placed.Items, confirmed.Items);
        Assert.Empty(pump.FailedMessageIds);
        await WaitUntilAsync(async () => (await stack.ScanAsync(OrdersTable.OutboxPartition, Cancellation)).Count == 0);
    }

    [Fact]
    public async Task The_correlation_id_travels_from_the_request_to_the_worker_message()
    {
        var stack = await OrderEventsStack.CreateAsync(aws, Cancellation);
        await using var app = new OrdersApp(aws, stack);
        using var client = app.CreateClient();
        var pump = new WorkerPump(aws, stack, _workerClock);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/orders") { Content = JsonContent.Create(ValidOrder) };
        request.Headers.Add(CorrelationId.HeaderName, "trace-42");

        var created = await client.SendAsync(request, Cancellation);
        await pump.RunUntilAsync(() => Task.FromResult(pump.Received.Count > 0), Cancellation);

        Assert.Equal("trace-42", Assert.Single(created.Headers.GetValues(CorrelationId.HeaderName)));
        var message = Assert.Single(pump.Received);
        Assert.Equal("trace-42", message.MessageAttributes[MessageAttributeNames.CorrelationId].StringValue);
        Assert.Equal(OrderPlaced.EventType, message.MessageAttributes[MessageAttributeNames.EventType].StringValue);

        var orderPlaced = JsonSerializer.Deserialize<OrderPlaced>(message.Body, OrderEventsJson.Options)!;
        Assert.Equal((await ReadOrderAsync(created)).Id, orderPlaced.OrderId);
        Assert.Equal(orderPlaced.EventId.ToString(), message.MessageAttributes[MessageAttributeNames.EventId].StringValue);

        var orderItem = await stack.GetOrderItemAsync(orderPlaced.OrderId, Cancellation);
        Assert.Equal("trace-42", orderItem![OrdersTable.CorrelationId].S);
    }

    [Fact]
    public async Task An_event_that_is_delivered_twice_is_processed_once()
    {
        var stack = await OrderEventsStack.CreateAsync(aws, Cancellation);
        await using var app = new OrdersApp(aws, stack);
        using var client = app.CreateClient();
        var pump = new WorkerPump(aws, stack, _workerClock);

        var created = await client.PostAsJsonAsync("/orders", ValidOrder, Cancellation);
        var orderId = (await ReadOrderAsync(created)).Id;
        await pump.RunUntilAsync(() => Task.FromResult(pump.Received.Count == 1), Cancellation);
        var firstConfirmation = _workerClock.GetUtcNow();

        _workerClock.Advance(TimeSpan.FromMinutes(5));
        await stack.PublishAsync(pump.Received[0].Body, OrderPlaced.EventType, Cancellation);
        await pump.RunUntilAsync(() => Task.FromResult(pump.Received.Count == 2), Cancellation);

        Assert.Empty(pump.FailedMessageIds);
        var order = await ReadOrderAsync(await client.GetAsync($"/orders/{orderId}", Cancellation));
        Assert.Equal(OrderStatus.Confirmed, order.Status);
        Assert.Equal(firstConfirmation, order.ConfirmedAt);
        Assert.Single(await stack.ScanAsync(OrdersTable.ProcessedSortKey, Cancellation));
        Assert.Equal(0, await pump.RunOnceAsync(Cancellation));
        Assert.Empty(await stack.ReceiveDeadLettersAsync(Cancellation));
    }

    [Fact]
    public async Task A_poison_message_lands_in_the_dead_letter_queue_and_does_not_block_a_good_one()
    {
        var stack = await OrderEventsStack.CreateAsync(aws, Cancellation);
        await using var app = new OrdersApp(aws, stack);
        using var client = app.CreateClient();
        var pump = new WorkerPump(aws, stack, _workerClock);

        await aws.Sqs.SendMessageAsync(stack.QueueUrl, "this is not an event", Cancellation);
        var created = await client.PostAsJsonAsync("/orders", ValidOrder, Cancellation);
        var orderId = (await ReadOrderAsync(created)).Id;

        var deadLetters = new List<Message>();
        await pump.RunUntilAsync(
            async () =>
            {
                deadLetters.AddRange(await stack.ReceiveDeadLettersAsync(Cancellation));
                return deadLetters.Count > 0;
            },
            Cancellation);

        Assert.Equal("this is not an event", Assert.Single(deadLetters).Body);
        Assert.Equal(OrderEventsStack.MaxReceiveCount, pump.Received.Count(message => message.Body == "this is not an event"));
        Assert.Equal(OrderEventsStack.MaxReceiveCount, pump.FailedMessageIds.Count);

        await pump.RunUntilAsync(
            async () => (await ReadOrderAsync(await client.GetAsync($"/orders/{orderId}", Cancellation))).Status
                == OrderStatus.Confirmed,
            Cancellation);
        Assert.Equal(0, await pump.RunOnceAsync(Cancellation));
    }

    [Fact]
    public async Task An_event_for_an_order_that_does_not_exist_lands_in_the_dead_letter_queue()
    {
        var stack = await OrderEventsStack.CreateAsync(aws, Cancellation);
        var pump = new WorkerPump(aws, stack, _workerClock);
        var orphan = new OrderPlaced(Guid.NewGuid(), Guid.NewGuid(), "customer-1", 5m, DateTimeOffset.UtcNow);
        var body = JsonSerializer.Serialize(orphan, OrderEventsJson.Options);

        await stack.PublishAsync(body, OrderPlaced.EventType, Cancellation);

        var deadLetters = new List<Message>();
        await pump.RunUntilAsync(
            async () =>
            {
                deadLetters.AddRange(await stack.ReceiveDeadLettersAsync(Cancellation));
                return deadLetters.Count > 0;
            },
            Cancellation);

        Assert.Equal(body, Assert.Single(deadLetters).Body);
        Assert.Empty(await stack.ScanAsync(OrdersTable.ProcessedSortKey, Cancellation));
        Assert.Null(await stack.GetOrderItemAsync(orphan.OrderId, Cancellation));
    }

    [Fact]
    public async Task An_event_stays_in_the_outbox_while_the_topic_is_missing_and_is_published_later()
    {
        var stack = await OrderEventsStack.CreateAsync(aws, Cancellation);
        var pump = new WorkerPump(aws, stack, _workerClock);
        Guid orderId;

        await using (var appWithoutTopic = new OrdersApp(aws, stack.TableName, stack.TopicArn + "-missing"))
        {
            using var client = appWithoutTopic.CreateClient();

            var created = await client.PostAsJsonAsync("/orders", ValidOrder, Cancellation);

            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            orderId = (await ReadOrderAsync(created)).Id;
            Assert.Equal(0, await pump.RunOnceAsync(Cancellation));
            Assert.Single(await stack.ScanAsync(OrdersTable.OutboxPartition, Cancellation));
        }

        await using var app = new OrdersApp(aws, stack);
        using var workingClient = app.CreateClient();

        await pump.RunUntilAsync(
            async () => (await ReadOrderAsync(await workingClient.GetAsync($"/orders/{orderId}", Cancellation))).Status
                == OrderStatus.Confirmed,
            Cancellation);
        await WaitUntilAsync(async () => (await stack.ScanAsync(OrdersTable.OutboxPartition, Cancellation)).Count == 0);
    }

    [Fact]
    public async Task A_second_event_for_a_confirmed_order_changes_nothing()
    {
        var stack = await OrderEventsStack.CreateAsync(aws, Cancellation);
        await using var app = new OrdersApp(aws, stack);
        using var client = app.CreateClient();
        var pump = new WorkerPump(aws, stack, _workerClock);

        var created = await client.PostAsJsonAsync("/orders", ValidOrder, Cancellation);
        var orderId = (await ReadOrderAsync(created)).Id;
        await pump.RunUntilAsync(() => Task.FromResult(pump.Received.Count == 1), Cancellation);
        var firstConfirmation = _workerClock.GetUtcNow();

        _workerClock.Advance(TimeSpan.FromDays(8));
        var sameOrderNewEvent = new OrderPlaced(Guid.NewGuid(), orderId, "customer-1", 19.98m, DateTimeOffset.UtcNow);
        await stack.PublishAsync(
            JsonSerializer.Serialize(sameOrderNewEvent, OrderEventsJson.Options),
            OrderPlaced.EventType,
            Cancellation);
        await pump.RunUntilAsync(() => Task.FromResult(pump.Received.Count == 2), Cancellation);

        Assert.Empty(pump.FailedMessageIds);
        var order = await ReadOrderAsync(await client.GetAsync($"/orders/{orderId}", Cancellation));
        Assert.Equal(firstConfirmation, order.ConfirmedAt);
        Assert.Single(await stack.ScanAsync(OrdersTable.ProcessedSortKey, Cancellation));
    }

    [Fact]
    public async Task An_event_of_another_type_does_not_reach_the_worker_queue()
    {
        var stack = await OrderEventsStack.CreateAsync(aws, Cancellation);
        var pump = new WorkerPump(aws, stack, _workerClock);

        await stack.PublishAsync("""{"orderId":"7b0e7a0c-3f55-4c57-9d0c-0a4f7c1f5b11"}""", "OrderCancelled", Cancellation);
        await stack.PublishAsync("marker", OrderPlaced.EventType, Cancellation);

        await pump.RunUntilAsync(() => Task.FromResult(pump.Received.Count > 0), Cancellation);
        Assert.Equal("marker", Assert.Single(pump.Received).Body);
    }

    [Fact]
    public async Task The_outbox_returns_older_events_first()
    {
        var stack = await OrderEventsStack.CreateAsync(aws, Cancellation);
        await using var appWithoutTopic = new OrdersApp(aws, stack.TableName, stack.TopicArn + "-missing");
        using var client = appWithoutTopic.CreateClient();
        var orderIds = new List<Guid>();

        for (var index = 0; index < 5; index++)
        {
            var created = await client.PostAsJsonAsync("/orders", ValidOrder, Cancellation);
            orderIds.Add((await ReadOrderAsync(created)).Id);
            await Task.Delay(TimeSpan.FromMilliseconds(5), Cancellation);
        }

        var outbox = new DynamoOutboxStore(
            aws.DynamoDb,
            Options.Create(new OrdersOptions { TableName = stack.TableName, TopicArn = stack.TopicArn }));
        var pending = await outbox.GetPendingAsync(3, Cancellation);

        Assert.Equal(
            orderIds.Take(3),
            pending.Select(message => JsonSerializer.Deserialize<OrderPlaced>(message.Payload, OrderEventsJson.Options)!.OrderId));

        await outbox.DeleteAsync(pending[0], Cancellation);
        await outbox.DeleteAsync(pending[0], Cancellation);
        Assert.Equal(4, (await outbox.GetPendingAsync(10, Cancellation)).Count);
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));

        while (!await condition())
        {
            await Task.Delay(50, timeout.Token);
        }
    }

    private static async Task<OrderResponse> ReadOrderAsync(HttpResponseMessage response)
    {
        return (await response.Content.ReadFromJsonAsync<OrderResponse>(Json, Cancellation))!;
    }
}
