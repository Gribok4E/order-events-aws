using System.Net;
using System.Text.Json;
using Amazon.DynamoDBv2;
using Amazon.Lambda.SQSEvents;
using Amazon.Lambda.TestUtilities;
using Amazon.Runtime;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Orders.Core;
using Orders.Worker;

namespace Orders.UnitTests;

public sealed class OrderPlacedHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeConfirmationStore _store = new();
    private readonly RecordingLogger<OrderPlacedHandler> _logger = new();
    private readonly OrderPlacedHandler _handler;

    public OrderPlacedHandlerTests()
    {
        _handler = new OrderPlacedHandler(_store, new FakeTimeProvider(Now), _logger);
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_valid_event_confirms_the_order()
    {
        var orderPlaced = KnownOrderEvent();

        var response = await _handler.HandleAsync(Batch(Message("m-1", orderPlaced)), Cancellation);

        Assert.Empty(response.BatchItemFailures);
        Assert.Equal([(orderPlaced.OrderId, Now)], _store.Confirmations);
    }

    [Fact]
    public async Task The_same_event_twice_in_one_batch_confirms_the_order_once()
    {
        var orderPlaced = KnownOrderEvent();

        var response = await _handler.HandleAsync(
            Batch(Message("m-1", orderPlaced), Message("m-2", orderPlaced)),
            Cancellation);

        Assert.Empty(response.BatchItemFailures);
        Assert.Single(_store.Confirmations);
        Assert.Contains(_logger.Entries, entry => entry.Message.Contains("handled before", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"eventId":"00000000-0000-0000-0000-000000000000","orderId":"7b0e7a0c-3f55-4c57-9d0c-0a4f7c1f5b11"}""")]
    [InlineData("""{"eventId":"not-a-guid","orderId":"7b0e7a0c-3f55-4c57-9d0c-0a4f7c1f5b11"}""")]
    public async Task A_message_that_is_not_an_event_is_reported_as_failed(string body)
    {
        var response = await _handler.HandleAsync(Batch(Message("m-1", body)), Cancellation);

        Assert.Equal(["m-1"], response.BatchItemFailures.Select(failure => failure.ItemIdentifier));
        Assert.Empty(_store.Confirmations);
        var warning = Assert.Single(_logger.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Null(warning.Exception);
    }

    [Fact]
    public async Task An_event_for_an_unknown_order_is_reported_as_failed()
    {
        var orderPlaced = new OrderPlaced(Guid.NewGuid(), Guid.NewGuid(), "customer-1", 10m, Now);

        var response = await _handler.HandleAsync(Batch(Message("m-1", orderPlaced)), Cancellation);

        Assert.Equal(["m-1"], response.BatchItemFailures.Select(failure => failure.ItemIdentifier));
    }

    [Fact]
    public async Task Only_the_failed_messages_of_a_batch_are_reported()
    {
        var good = KnownOrderEvent();
        var failing = KnownOrderEvent();
        var alsoGood = KnownOrderEvent();
        _store.FailingOrderId = failing.OrderId;

        var response = await _handler.HandleAsync(
            Batch(
                Message("m-1", good),
                Message("m-2", failing),
                Message("m-3", "not json"),
                Message("m-4", alsoGood)),
            Cancellation);

        Assert.Equal(["m-2", "m-3"], response.BatchItemFailures.Select(failure => failure.ItemIdentifier));
        Assert.Equal([good.OrderId, alsoGood.OrderId], _store.Confirmations.Select(entry => entry.OrderId));
    }

    [Fact]
    public async Task A_failed_store_call_is_logged_as_one_warning_without_a_stack_trace()
    {
        var failing = KnownOrderEvent();
        _store.FailingOrderId = failing.OrderId;

        await _handler.HandleAsync(Batch(Message("m-1", failing)), Cancellation);

        var warning = Assert.Single(_logger.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Null(warning.Exception);
        Assert.Contains("The table is down.", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_denied_store_call_is_an_error_and_the_message_is_retried()
    {
        var order = KnownOrderEvent();
        _store.FailingOrderId = order.OrderId;
        _store.Failure = new AmazonDynamoDBException("Denied.", ErrorType.Unknown, "AccessDeniedException", "request-1", HttpStatusCode.Forbidden);

        var response = await _handler.HandleAsync(Batch(Message("m-1", order)), Cancellation);

        Assert.Equal(["m-1"], response.BatchItemFailures.Select(failure => failure.ItemIdentifier));
        var error = Assert.Single(_logger.Entries);
        Assert.Equal(LogLevel.Error, error.Level);
        Assert.Null(error.Exception);
    }

    [Fact]
    public async Task A_bug_is_logged_as_an_error_with_the_exception_and_the_message_is_reported_as_failed()
    {
        var failing = KnownOrderEvent();
        _store.FailingOrderId = failing.OrderId;
        _store.Failure = new InvalidOperationException("A bug.");

        var response = await _handler.HandleAsync(Batch(Message("m-1", failing)), Cancellation);

        Assert.Equal(["m-1"], response.BatchItemFailures.Select(failure => failure.ItemIdentifier));
        var error = Assert.Single(_logger.Entries);
        Assert.Equal(LogLevel.Error, error.Level);
        Assert.IsType<InvalidOperationException>(error.Exception);
    }

    [Fact]
    public async Task A_timeout_of_the_store_is_a_warning()
    {
        var failing = KnownOrderEvent();
        _store.FailingOrderId = failing.OrderId;
        _store.Failure = new TimeoutException("The operation timed out.");

        var response = await _handler.HandleAsync(Batch(Message("m-1", failing)), Cancellation);

        Assert.Single(response.BatchItemFailures);
        Assert.Equal(LogLevel.Warning, Assert.Single(_logger.Entries).Level);
    }

    [Theory]
    [InlineData(500)]
    [InlineData(1000)]
    public async Task An_exhausted_lambda_budget_leaves_the_whole_batch_for_retry(int milliseconds)
    {
        var function = new Function(_handler);
        var batch = Batch(Message("m-1", KnownOrderEvent()), Message("m-2", KnownOrderEvent()));

        var response = await function.HandleAsync(
            batch,
            new TestLambdaContext { RemainingTime = TimeSpan.FromMilliseconds(milliseconds) });

        Assert.Equal(["m-1", "m-2"], response.BatchItemFailures.Select(failure => failure.ItemIdentifier));
        Assert.Empty(_store.Confirmations);
    }

    [Fact]
    public async Task When_the_lambda_runs_out_of_time_only_the_unfinished_messages_are_reported()
    {
        var finished = KnownOrderEvent();
        var blocking = KnownOrderEvent();
        var notStarted = KnownOrderEvent();
        _store.BlockingOrderId = blocking.OrderId;
        var function = new Function(_handler);

        var response = await function.HandleAsync(
            Batch(Message("m-1", finished), Message("m-2", blocking), Message("m-3", notStarted)),
            new TestLambdaContext { RemainingTime = TimeSpan.FromMilliseconds(1300) });

        Assert.Equal(["m-2", "m-3"], response.BatchItemFailures.Select(failure => failure.ItemIdentifier));
        Assert.Equal([finished.OrderId], _store.Confirmations.Select(entry => entry.OrderId));
        Assert.All(_logger.Entries.Skip(1), entry => Assert.Equal(LogLevel.Warning, entry.Level));
    }

    [Fact]
    public async Task A_message_with_another_event_type_is_reported_as_failed()
    {
        var message = Message("m-1", KnownOrderEvent());
        message.MessageAttributes[MessageAttributeNames.EventType] = new() { DataType = "String", StringValue = "OrderCancelled" };

        var response = await _handler.HandleAsync(Batch(message), Cancellation);

        Assert.Single(response.BatchItemFailures);
        Assert.Empty(_store.Confirmations);
    }

    [Fact]
    public async Task Each_log_line_carries_the_correlation_id_of_its_message()
    {
        var first = Message("m-1", KnownOrderEvent(), correlationId: "corr-1");
        var second = Message("m-2", KnownOrderEvent(), correlationId: "corr-2");

        await _handler.HandleAsync(Batch(first, second), Cancellation);

        Assert.Equal(["corr-1", "corr-2"], _logger.Entries.Select(entry => entry.Scope["CorrelationId"]));
        Assert.Equal(["m-1", "m-2"], _logger.Entries.Select(entry => entry.Scope["MessageId"]));
    }

    [Fact]
    public async Task The_message_id_is_the_correlation_id_when_the_attribute_is_missing()
    {
        var message = Message("m-7", KnownOrderEvent(), correlationId: null);

        await _handler.HandleAsync(Batch(message), Cancellation);

        Assert.Equal("m-7", Assert.Single(_logger.Entries).Scope["CorrelationId"]);
    }

    [Fact]
    public async Task An_empty_batch_gives_an_empty_response()
    {
        var response = await _handler.HandleAsync(new SQSEvent(), Cancellation);

        Assert.Empty(response.BatchItemFailures);
    }

    [Fact]
    public async Task The_lambda_entry_point_runs_the_handler()
    {
        var orderPlaced = KnownOrderEvent();
        var function = new Function(_handler);

        var response = await function.HandleAsync(
            Batch(Message("m-1", orderPlaced), Message("m-2", "not json")),
            new TestLambdaContext { RemainingTime = TimeSpan.FromSeconds(10) });

        Assert.Equal(["m-2"], response.BatchItemFailures.Select(failure => failure.ItemIdentifier));
        Assert.Single(_store.Confirmations);
    }

    private static SQSEvent Batch(params SQSEvent.SQSMessage[] messages)
    {
        return new SQSEvent { Records = [.. messages] };
    }

    private static SQSEvent.SQSMessage Message(string messageId, OrderPlaced orderPlaced, string? correlationId = "corr")
    {
        return Message(messageId, JsonSerializer.Serialize(orderPlaced, OrderEventsJson.Options), correlationId);
    }

    private static SQSEvent.SQSMessage Message(string messageId, string body, string? correlationId = "corr")
    {
        var message = new SQSEvent.SQSMessage { MessageId = messageId, Body = body };
        if (correlationId is not null)
        {
            message.MessageAttributes = new Dictionary<string, SQSEvent.MessageAttribute>
            {
                [MessageAttributeNames.CorrelationId] = new() { DataType = "String", StringValue = correlationId },
            };
        }

        return message;
    }

    private OrderPlaced KnownOrderEvent()
    {
        var orderPlaced = new OrderPlaced(Guid.NewGuid(), Guid.NewGuid(), "customer-1", 10m, Now);
        _store.KnownOrders.Add(orderPlaced.OrderId);

        return orderPlaced;
    }
}
