using System.Globalization;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Microsoft.Extensions.Options;
using Orders.Api.Infrastructure;
using Orders.Core;

namespace Orders.Api.Outbox;

internal sealed class DynamoOutboxStore(IAmazonDynamoDB dynamoDb, IOptions<OrdersOptions> options) : IOutboxStore
{
    private readonly string _tableName = options.Value.TableName;

    /// <inheritdoc />
    /// <remarks>
    /// All messages are in one partition and the sort key is the event id.
    /// A version 7 id starts with its creation time in milliseconds, so the query returns older messages first.
    /// The order of two messages of the same millisecond is random.
    /// </remarks>
    public async Task<IReadOnlyList<OutboxMessage>> GetPendingAsync(int limit, CancellationToken cancellationToken)
    {
        var response = await dynamoDb.QueryAsync(
            new QueryRequest
            {
                TableName = _tableName,
                KeyConditionExpression = $"{OrdersTable.PartitionKey} = :pk",
                ExpressionAttributeValues = new Dictionary<string, AttributeValue>
                {
                    [":pk"] = new() { S = OrdersTable.OutboxPartition },
                },
                ConsistentRead = true,
                Limit = limit,
            },
            cancellationToken);

        return [.. (response.Items ?? []).Select(FromItem)];
    }

    /// <inheritdoc />
    public async Task DeleteAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        await dynamoDb.DeleteItemAsync(
            new DeleteItemRequest
            {
                TableName = _tableName,
                Key = new Dictionary<string, AttributeValue>
                {
                    [OrdersTable.PartitionKey] = new() { S = OrdersTable.OutboxPartition },
                    [OrdersTable.SortKey] = new() { S = message.EventId.ToString() },
                },
            },
            cancellationToken);
    }

    internal static Dictionary<string, AttributeValue> ToItem(OutboxMessage message)
    {
        return new Dictionary<string, AttributeValue>
        {
            [OrdersTable.PartitionKey] = new() { S = OrdersTable.OutboxPartition },
            [OrdersTable.SortKey] = new() { S = message.EventId.ToString() },
            [OrdersTable.EventId] = new() { S = message.EventId.ToString() },
            [OrdersTable.EventType] = new() { S = message.EventType },
            [OrdersTable.Payload] = new() { S = message.Payload },
            [OrdersTable.CorrelationId] = new() { S = message.CorrelationId },
            [OrdersTable.CreatedAt] = new() { S = message.CreatedAt.ToString("O", CultureInfo.InvariantCulture) },
        };
    }

    private static OutboxMessage FromItem(Dictionary<string, AttributeValue> item)
    {
        return new OutboxMessage(
            Guid.Parse(item[OrdersTable.EventId].S),
            item[OrdersTable.EventType].S,
            item[OrdersTable.Payload].S,
            item[OrdersTable.CorrelationId].S,
            DateTimeOffset.Parse(item[OrdersTable.CreatedAt].S, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));
    }
}
