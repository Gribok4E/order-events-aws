namespace Orders.Core;

/// <summary>Keys and attribute names of the single DynamoDB table that the API and the worker share.</summary>
/// <remarks>The Terraform code in <c>infra/</c> uses the same key and TTL attribute names.</remarks>
public static class OrdersTable
{
    public const string PartitionKey = "pk";

    public const string SortKey = "sk";

    public const string OutboxPartition = "OUTBOX";

    public const string OrderSortKey = "ORDER";

    public const string ProcessedSortKey = "PROCESSED";

    public const string OrderId = "orderId";

    public const string CustomerId = "customerId";

    public const string Status = "status";

    public const string Total = "total";

    public const string Items = "items";

    public const string Sku = "sku";

    public const string Quantity = "quantity";

    public const string UnitPrice = "unitPrice";

    public const string CreatedAt = "createdAt";

    public const string ConfirmedAt = "confirmedAt";

    public const string CorrelationId = "correlationId";

    public const string EventId = "eventId";

    public const string EventType = "eventType";

    public const string Payload = "payload";

    public const string ProcessedAt = "processedAt";

    public const string ExpiresAt = "expiresAt";

    public static string OrderPartition(Guid orderId)
    {
        return $"ORDER#{orderId}";
    }

    public static string ProcessedPartition(Guid eventId)
    {
        return $"PROCESSED#{eventId}";
    }
}
