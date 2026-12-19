using Microsoft.Extensions.Logging;
using Orders.Api.Orders;
using Orders.Api.Outbox;
using Orders.Core;
using Orders.Worker;

namespace Orders.UnitTests;

internal sealed class FakeOrderStore : IOrderStore
{
    public List<(Order Order, OutboxMessage Message)> Added { get; } = [];

    public Task AddAsync(Order order, OutboxMessage message, CancellationToken cancellationToken)
    {
        Added.Add((order, message));
        return Task.CompletedTask;
    }

    public Task<Order?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        return Task.FromResult(Added.Select(entry => entry.Order).FirstOrDefault(order => order.Id == id));
    }
}

internal sealed class FakeOutboxStore : IOutboxStore
{
    public List<OutboxMessage> Pending { get; } = [];

    public Exception? DeleteFailure { get; set; }

    public List<int> RequestedLimits { get; } = [];

    public Task<IReadOnlyList<OutboxMessage>> GetPendingAsync(int limit, CancellationToken cancellationToken)
    {
        RequestedLimits.Add(limit);
        return Task.FromResult<IReadOnlyList<OutboxMessage>>([.. Pending.Take(limit)]);
    }

    public Task DeleteAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        if (DeleteFailure is not null)
        {
            throw DeleteFailure;
        }

        Pending.Remove(message);
        return Task.CompletedTask;
    }
}

internal sealed class FakeEventPublisher : IEventPublisher
{
    public List<OutboxMessage> Published { get; } = [];

    public Guid? FailingEventId { get; set; }

    public Exception Failure { get; set; } = new HttpRequestException("The topic is down.");

    public Task PublishAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        if (message.EventId == FailingEventId)
        {
            throw Failure;
        }

        Published.Add(message);
        return Task.CompletedTask;
    }
}

internal sealed class FakeConfirmationStore : IOrderConfirmationStore
{
    private readonly HashSet<Guid> _handledEvents = [];

    public HashSet<Guid> KnownOrders { get; } = [];

    public Guid? FailingOrderId { get; set; }

    public Exception Failure { get; set; } = new HttpRequestException("The table is down.");

    public Guid? BlockingOrderId { get; set; }

    public List<(Guid OrderId, DateTimeOffset At)> Confirmations { get; } = [];

    public async Task<ConfirmationResult> ConfirmAsync(
        OrderPlaced orderPlaced,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (orderPlaced.OrderId == BlockingOrderId)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }

        return Confirm(orderPlaced, now);
    }

    private ConfirmationResult Confirm(OrderPlaced orderPlaced, DateTimeOffset now)
    {
        if (orderPlaced.OrderId == FailingOrderId)
        {
            throw Failure;
        }

        if (_handledEvents.Contains(orderPlaced.EventId))
        {
            return ConfirmationResult.Duplicate;
        }

        if (!KnownOrders.Contains(orderPlaced.OrderId))
        {
            return ConfirmationResult.OrderNotFound;
        }

        _handledEvents.Add(orderPlaced.EventId);
        Confirmations.Add((orderPlaced.OrderId, now));
        return ConfirmationResult.Confirmed;
    }
}

/// <summary>Keeps every log entry with the scope values that were active when it was written.</summary>
internal sealed class RecordingLogger<T> : ILogger<T>
{
    private readonly Lock _lock = new();
    private readonly List<IReadOnlyList<KeyValuePair<string, object?>>> _scopes = [];
    private readonly List<LogEntry> _entries = [];

    public IReadOnlyList<LogEntry> Entries
    {
        get
        {
            lock (_lock)
            {
                return [.. _entries];
            }
        }
    }

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull
    {
        IReadOnlyList<KeyValuePair<string, object?>> values = state is IEnumerable<KeyValuePair<string, object?>> pairs
            ? [.. pairs]
            : [];
        lock (_lock)
        {
            _scopes.Add(values);
        }

        return new Scope(() =>
        {
            lock (_lock)
            {
                _scopes.Remove(values);
            }
        });
    }

    public bool IsEnabled(LogLevel logLevel)
    {
        return true;
    }

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        lock (_lock)
        {
            var scope = _scopes
                .SelectMany(values => values)
                .GroupBy(pair => pair.Key)
                .ToDictionary(group => group.Key, group => group.Last().Value?.ToString());
            _entries.Add(new LogEntry(logLevel, formatter(state, exception), scope, exception));
        }
    }

    private sealed class Scope(Action onDispose) : IDisposable
    {
        public void Dispose()
        {
            onDispose();
        }
    }
}

internal sealed record LogEntry(
    LogLevel Level,
    string Message,
    IReadOnlyDictionary<string, string?> Scope,
    Exception? Exception);
