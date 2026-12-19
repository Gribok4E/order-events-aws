using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Orders.Api.Outbox;

namespace Orders.UnitTests;

public sealed class OutboxPublisherTests
{
    private readonly FakeOutboxStore _outbox = new();
    private readonly FakeEventPublisher _events = new();
    private readonly RecordingLogger<OutboxPublisher> _logger = new();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Publishes_pending_messages_in_order_and_removes_them()
    {
        var first = Message("corr-1");
        var second = Message("corr-2");
        _outbox.Pending.AddRange([first, second]);

        var published = await CreatePublisher().PublishPendingAsync(Cancellation);

        Assert.Equal(2, published);
        Assert.Equal([first, second], _events.Published);
        Assert.Empty(_outbox.Pending);
    }

    [Fact]
    public async Task Reads_at_most_one_batch()
    {
        _outbox.Pending.AddRange([Message("a"), Message("b"), Message("c")]);

        var published = await CreatePublisher(batchSize: 2).PublishPendingAsync(Cancellation);

        Assert.Equal(2, published);
        Assert.Equal([2], _outbox.RequestedLimits);
        Assert.Single(_outbox.Pending);
    }

    [Fact]
    public async Task Keeps_a_failed_message_and_every_later_message()
    {
        var first = Message("corr-1");
        var failing = Message("corr-2");
        var third = Message("corr-3");
        _outbox.Pending.AddRange([first, failing, third]);
        _events.FailingEventId = failing.EventId;

        var published = await CreatePublisher().PublishPendingAsync(Cancellation);

        Assert.Equal(1, published);
        Assert.Equal([first], _events.Published);
        Assert.Equal([failing, third], _outbox.Pending);
    }

    [Fact]
    public async Task A_delete_failure_reports_that_the_event_was_published_and_keeps_it_for_retry()
    {
        var message = Message("corr-1");
        _outbox.Pending.Add(message);
        _outbox.DeleteFailure = new TimeoutException("Delete timed out.");

        var published = await CreatePublisher().PublishPendingAsync(Cancellation);

        Assert.Equal(0, published);
        Assert.Equal([message], _events.Published);
        Assert.Equal([message], _outbox.Pending);
        var warning = Assert.Single(_logger.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains(message.EventId.ToString(), warning.Message, StringComparison.Ordinal);
        Assert.Contains("published but not removed from the outbox", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failed_message_is_one_warning_with_its_event_id_and_correlation_id()
    {
        var failing = Message("corr-2");
        _outbox.Pending.Add(failing);
        _events.FailingEventId = failing.EventId;

        await CreatePublisher().PublishPendingAsync(Cancellation);

        var warning = Assert.Single(_logger.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Null(warning.Exception);
        Assert.Contains(failing.EventId.ToString(), warning.Message, StringComparison.Ordinal);
        Assert.Equal("corr-2", warning.Scope["CorrelationId"]);
    }

    [Fact]
    public async Task A_timeout_of_the_topic_is_a_warning_and_keeps_the_message()
    {
        var failing = Message("corr-1");
        _outbox.Pending.Add(failing);
        _events.FailingEventId = failing.EventId;
        _events.Failure = new TimeoutException("The operation timed out.");

        var published = await CreatePublisher().PublishPendingAsync(Cancellation);

        Assert.Equal(0, published);
        Assert.Equal([failing], _outbox.Pending);
        Assert.Equal(LogLevel.Warning, Assert.Single(_logger.Entries).Level);
    }

    [Fact]
    public async Task The_background_loop_publishes_more_than_one_batch_in_one_run()
    {
        _outbox.Pending.AddRange([Message("a"), Message("b"), Message("c"), Message("d"), Message("e")]);
        using var publisher = CreatePublisher(batchSize: 2, time: new FakeTimeProvider());

        await publisher.StartAsync(Cancellation);
        await WaitUntilAsync(() => _events.Published.Count == 5);
        await publisher.StopAsync(Cancellation);

        Assert.Empty(_outbox.Pending);
        Assert.Equal([2, 2, 2], _outbox.RequestedLimits);
    }

    [Fact]
    public async Task The_background_loop_survives_a_bug_and_logs_it_as_an_error()
    {
        var time = new FakeTimeProvider();
        var message = Message("corr-1");
        _outbox.Pending.Add(message);
        _events.FailingEventId = message.EventId;
        _events.Failure = new InvalidOperationException("A bug.");
        using var publisher = CreatePublisher(time: time);

        await publisher.StartAsync(Cancellation);
        await WaitUntilAsync(() => _logger.Entries.Count > 0);

        var error = Assert.Single(_logger.Entries);
        Assert.Equal(LogLevel.Error, error.Level);
        Assert.IsType<InvalidOperationException>(error.Exception);

        _events.FailingEventId = null;
        time.Advance(TimeSpan.FromSeconds(1));
        await WaitUntilAsync(() => _events.Published.Count > 0);
        await publisher.StopAsync(Cancellation);

        Assert.Empty(_outbox.Pending);
    }

    [Fact]
    public async Task Logs_each_published_message_with_its_correlation_id()
    {
        _outbox.Pending.Add(Message("corr-9"));

        await CreatePublisher().PublishPendingAsync(Cancellation);

        var entry = Assert.Single(_logger.Entries);
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Equal("corr-9", entry.Scope["CorrelationId"]);
    }

    [Fact]
    public async Task The_background_loop_survives_a_failure_and_publishes_on_a_later_run()
    {
        var time = new FakeTimeProvider();
        var message = Message("corr-1");
        _outbox.Pending.Add(message);
        _events.FailingEventId = message.EventId;
        using var publisher = CreatePublisher(time: time);

        await publisher.StartAsync(Cancellation);
        await WaitUntilAsync(() => _logger.Entries.Count > 0);

        var warning = Assert.Single(_logger.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Null(warning.Exception);

        _events.FailingEventId = null;
        time.Advance(TimeSpan.FromSeconds(1));
        await WaitUntilAsync(() => _events.Published.Count > 0);
        await publisher.StopAsync(Cancellation);

        Assert.Equal([message], _events.Published);
        Assert.Empty(_outbox.Pending);
    }

    private static OutboxMessage Message(string correlationId)
    {
        return new OutboxMessage(Guid.CreateVersion7(), "OrderPlaced", "{}", correlationId, DateTimeOffset.UnixEpoch);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));

        while (!condition())
        {
            await Task.Delay(10, timeout.Token);
        }
    }

    private OutboxPublisher CreatePublisher(int batchSize = 25, TimeProvider? time = null)
    {
        var options = Options.Create(new OutboxOptions { BatchSize = batchSize, PollInterval = TimeSpan.FromSeconds(1) });

        return new OutboxPublisher(_outbox, _events, options, time ?? TimeProvider.System, _logger);
    }
}
