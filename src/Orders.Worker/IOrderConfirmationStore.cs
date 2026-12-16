using Orders.Core;

namespace Orders.Worker;

public interface IOrderConfirmationStore
{
    /// <summary>Confirms the order of the event, once for each event id.</summary>
    /// <returns>
    /// <see cref="ConfirmationResult.Duplicate"/> when this event id was handled before. Nothing changes then.
    /// </returns>
    Task<ConfirmationResult> ConfirmAsync(
        OrderPlaced orderPlaced,
        DateTimeOffset now,
        CancellationToken cancellationToken);
}
