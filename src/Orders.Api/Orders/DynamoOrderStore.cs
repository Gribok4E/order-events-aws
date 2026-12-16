using System.Globalization;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Microsoft.Extensions.Options;
using Orders.Api.Infrastructure;
using Orders.Api.Outbox;
using Orders.Core;

namespace Orders.Api.Orders;

internal sealed class DynamoOrderStore(IAmazonDynamoDB dynamoDb, IOptions<OrdersOptions> options) : IOrderStore
{
    private const string NotExists = $"attribute_not_exists({OrdersTable.PartitionKey})";

    private readonly string _tableName = options.Value.TableName;

    /// <inheritdoc />
    /// <remarks>One DynamoDB transaction writes both items.</remarks>
    public async Task AddAsync(Order order, OutboxMessage message, CancellationToken cancellationToken)
    {
        await dynamoDb.TransactWriteItemsAsync(
            new TransactWriteItemsRequest
            {
                TransactItems =
                [
                    new TransactWriteItem
                    {
                        Put = new Put
                        {
                            TableName = _tableName,
                            Item = ToItem(order),
                            ConditionExpression = NotExists,
                        },
                    },
                    new TransactWriteItem
                    {
                        Put = new Put
                        {
                            TableName = _tableName,
                            Item = DynamoOutboxStore.ToItem(message),
                            ConditionExpression = NotExists,
                        },
                    },
                ],
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task<Order?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var response = await dynamoDb.GetItemAsync(
            new GetItemRequest
            {
                TableName = _tableName,
                Key = new Dictionary<string, AttributeValue>
                {
                    [OrdersTable.PartitionKey] = new() { S = OrdersTable.OrderPartition(id) },
                    [OrdersTable.SortKey] = new() { S = OrdersTable.OrderSortKey },
                },
                ConsistentRead = true,
            },
            cancellationToken);

        return response.Item is { Count: > 0 } item ? FromItem(item) : null;
    }

    private static Dictionary<string, AttributeValue> ToItem(Order order)
    {
        return new Dictionary<string, AttributeValue>
        {
            [OrdersTable.PartitionKey] = new() { S = OrdersTable.OrderPartition(order.Id) },
            [OrdersTable.SortKey] = new() { S = OrdersTable.OrderSortKey },
            [OrdersTable.OrderId] = new() { S = order.Id.ToString() },
            [OrdersTable.CustomerId] = new() { S = order.CustomerId },
            [OrdersTable.Status] = new() { S = order.Status.ToString() },
            [OrdersTable.Total] = new() { N = ToNumber(order.Total) },
            [OrdersTable.CreatedAt] = new() { S = ToText(order.CreatedAt) },
            [OrdersTable.CorrelationId] = new() { S = order.CorrelationId },
            [OrdersTable.Items] = new()
            {
                L =
                [
                    .. order.Items.Select(item => new AttributeValue
                    {
                        M = new Dictionary<string, AttributeValue>
                        {
                            [OrdersTable.Sku] = new() { S = item.Sku },
                            [OrdersTable.Quantity] = new() { N = item.Quantity.ToString(CultureInfo.InvariantCulture) },
                            [OrdersTable.UnitPrice] = new() { N = ToNumber(item.UnitPrice) },
                        },
                    }),
                ],
            },
        };
    }

    private static Order FromItem(Dictionary<string, AttributeValue> item)
    {
        return new Order(
            Guid.Parse(item[OrdersTable.OrderId].S),
            item[OrdersTable.CustomerId].S,
            [
                .. item[OrdersTable.Items].L.Select(entry => new OrderItem(
                    entry.M[OrdersTable.Sku].S,
                    int.Parse(entry.M[OrdersTable.Quantity].N, CultureInfo.InvariantCulture),
                    decimal.Parse(entry.M[OrdersTable.UnitPrice].N, CultureInfo.InvariantCulture))),
            ],
            decimal.Parse(item[OrdersTable.Total].N, CultureInfo.InvariantCulture),
            Enum.Parse<OrderStatus>(item[OrdersTable.Status].S),
            ToTime(item[OrdersTable.CreatedAt].S),
            item.TryGetValue(OrdersTable.ConfirmedAt, out var confirmedAt) ? ToTime(confirmedAt.S) : null,
            item[OrdersTable.CorrelationId].S);
    }

    private static string ToNumber(decimal value)
    {
        return value.ToString(CultureInfo.InvariantCulture);
    }

    private static string ToText(DateTimeOffset value)
    {
        return value.ToString("O", CultureInfo.InvariantCulture);
    }

    private static DateTimeOffset ToTime(string value)
    {
        return DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
    }
}
