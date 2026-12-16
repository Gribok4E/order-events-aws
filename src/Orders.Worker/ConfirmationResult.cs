namespace Orders.Worker;

public enum ConfirmationResult
{
    Confirmed,
    Duplicate,
    OrderNotFound,
}
