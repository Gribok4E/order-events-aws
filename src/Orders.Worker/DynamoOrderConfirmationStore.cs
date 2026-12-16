using System.Globalization;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Orders.Core;

namespace Orders.Worker;

internal sealed class DynamoOrderConfirmationStore(IAmazonDynamoDB dynamoDb, string tableName)
    : IOrderConfirmationStore
{
    /// <summary>How long a processed-event marker is kept. It must be longer than the queue keeps a message.</summary>
    public static readonly TimeSpan MarkerLifetime = TimeSpan.FromDays(7);

    private const string ConditionFailed = "ConditionalCheckFailed";

    /// <inheritdoc />
    /// <remarks>
    /// One transaction writes the processed-event marker and the new order status. The marker is written
    /// only when it does not exist, so a second delivery of the same event cancels the whole transaction.
    /// The status changes only from <c>Pending</c>, so an order that is already confirmed is a duplicate
    /// too, also after its marker expired.
    /// </remarks>
    public async Task<ConfirmationResult> ConfirmAsync(
        OrderPlaced orderPlaced,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var request = new TransactWriteItemsRequest
        {
            TransactItems =
            [
                new TransactWriteItem
                {
                    Put = new Put
                    {
                        TableName = tableName,
                        Item = new Dictionary<string, AttributeValue>
                        {
                            [OrdersTable.PartitionKey] = new() { S = OrdersTable.ProcessedPartition(orderPlaced.EventId) },
                            [OrdersTable.SortKey] = new() { S = OrdersTable.ProcessedSortKey },
                            [OrdersTable.OrderId] = new() { S = orderPlaced.OrderId.ToString() },
                            [OrdersTable.ProcessedAt] = new() { S = ToText(now) },
                            [OrdersTable.ExpiresAt] = new()
                            {
                                N = now.Add(MarkerLifetime).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
                            },
                        },
                        ConditionExpression = $"attribute_not_exists({OrdersTable.PartitionKey})",
                    },
                },
                new TransactWriteItem
                {
                    Update = new Update
                    {
                        TableName = tableName,
                        Key = new Dictionary<string, AttributeValue>
                        {
                            [OrdersTable.PartitionKey] = new() { S = OrdersTable.OrderPartition(orderPlaced.OrderId) },
                            [OrdersTable.SortKey] = new() { S = OrdersTable.OrderSortKey },
                        },
                        UpdateExpression = "SET #status = :status, #confirmedAt = :confirmedAt",
                        ConditionExpression = $"attribute_exists({OrdersTable.PartitionKey}) AND #status = :pending",
                        ReturnValuesOnConditionCheckFailure = ReturnValuesOnConditionCheckFailure.ALL_OLD,
                        ExpressionAttributeNames = new Dictionary<string, string>
                        {
                            ["#status"] = OrdersTable.Status,
                            ["#confirmedAt"] = OrdersTable.ConfirmedAt,
                        },
                        ExpressionAttributeValues = new Dictionary<string, AttributeValue>
                        {
                            [":status"] = new() { S = nameof(OrderStatus.Confirmed) },
                            [":pending"] = new() { S = nameof(OrderStatus.Pending) },
                            [":confirmedAt"] = new() { S = ToText(now) },
                        },
                    },
                },
            ],
        };

        try
        {
            await dynamoDb.TransactWriteItemsAsync(request, cancellationToken);

            return ConfirmationResult.Confirmed;
        }
        catch (TransactionCanceledException exception) when (HasFailedCondition(exception, 0))
        {
            return ConfirmationResult.Duplicate;
        }
        catch (TransactionCanceledException exception) when (HasFailedCondition(exception, 1))
        {
            return exception.CancellationReasons[1].Item is { Count: > 0 }
                ? ConfirmationResult.Duplicate
                : ConfirmationResult.OrderNotFound;
        }
    }

    private static bool HasFailedCondition(TransactionCanceledException exception, int index)
    {
        return exception.CancellationReasons is { } reasons
            && reasons.Count > index
            && reasons[index].Code == ConditionFailed;
    }

    private static string ToText(DateTimeOffset value)
    {
        return value.ToString("O", CultureInfo.InvariantCulture);
    }
}
