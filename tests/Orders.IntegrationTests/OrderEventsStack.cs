using System.Text.Json;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Amazon.SimpleNotificationService.Model;
using Amazon.SQS;
using Amazon.SQS.Model;
using Orders.Core;

namespace Orders.IntegrationTests;

/// <summary>One table, topic, queue and dead-letter queue with unique names, wired like the Terraform code.</summary>
/// <remarks>Each test creates its own stack, so tests do not see the messages of other tests.</remarks>
public sealed class OrderEventsStack
{
    public const int MaxReceiveCount = 2;

    private readonly LocalStackFixture _aws;

    private OrderEventsStack(LocalStackFixture aws, string tableName)
    {
        _aws = aws;
        TableName = tableName;
    }

    public string TableName { get; }

    public string TopicArn { get; private set; } = "";

    public string QueueUrl { get; private set; } = "";

    public string DeadLetterQueueUrl { get; private set; } = "";

    public static async Task<OrderEventsStack> CreateAsync(LocalStackFixture aws, CancellationToken cancellationToken)
    {
        var name = $"orders-{Guid.NewGuid():N}";
        var stack = new OrderEventsStack(aws, name);

        await aws.DynamoDb.CreateTableAsync(
            new CreateTableRequest
            {
                TableName = name,
                BillingMode = BillingMode.PAY_PER_REQUEST,
                AttributeDefinitions =
                [
                    new AttributeDefinition(OrdersTable.PartitionKey, ScalarAttributeType.S),
                    new AttributeDefinition(OrdersTable.SortKey, ScalarAttributeType.S),
                ],
                KeySchema =
                [
                    new KeySchemaElement(OrdersTable.PartitionKey, KeyType.HASH),
                    new KeySchemaElement(OrdersTable.SortKey, KeyType.RANGE),
                ],
            },
            cancellationToken);

        stack.DeadLetterQueueUrl = (await aws.Sqs.CreateQueueAsync($"{name}-dlq", cancellationToken)).QueueUrl;
        var deadLetterQueueArn = await stack.GetQueueArnAsync(stack.DeadLetterQueueUrl, cancellationToken);

        stack.QueueUrl = (await aws.Sqs.CreateQueueAsync(
            new CreateQueueRequest
            {
                QueueName = name,
                Attributes = new Dictionary<string, string>
                {
                    [QueueAttributeName.VisibilityTimeout] = "1",
                    [QueueAttributeName.RedrivePolicy] = JsonSerializer.Serialize(new
                    {
                        deadLetterTargetArn = deadLetterQueueArn,
                        maxReceiveCount = MaxReceiveCount,
                    }),
                },
            },
            cancellationToken)).QueueUrl;

        stack.TopicArn = (await aws.Sns.CreateTopicAsync(name, cancellationToken)).TopicArn;
        await aws.Sns.SubscribeAsync(
            new SubscribeRequest
            {
                TopicArn = stack.TopicArn,
                Protocol = "sqs",
                Endpoint = await stack.GetQueueArnAsync(stack.QueueUrl, cancellationToken),
                Attributes = new Dictionary<string, string>
                {
                    ["RawMessageDelivery"] = "true",
                    ["FilterPolicy"] = $$"""{"{{MessageAttributeNames.EventType}}":["{{OrderPlaced.EventType}}"]}""",
                },
            },
            cancellationToken);

        return stack;
    }

    public async Task<Dictionary<string, AttributeValue>?> GetOrderItemAsync(
        Guid orderId,
        CancellationToken cancellationToken)
    {
        var response = await _aws.DynamoDb.GetItemAsync(
            new GetItemRequest
            {
                TableName = TableName,
                Key = new Dictionary<string, AttributeValue>
                {
                    [OrdersTable.PartitionKey] = new() { S = OrdersTable.OrderPartition(orderId) },
                    [OrdersTable.SortKey] = new() { S = OrdersTable.OrderSortKey },
                },
                ConsistentRead = true,
            },
            cancellationToken);

        return response.Item is { Count: > 0 } item ? item : null;
    }

    public async Task<List<Dictionary<string, AttributeValue>>> ScanAsync(
        string sortKey,
        CancellationToken cancellationToken)
    {
        var response = await _aws.DynamoDb.ScanAsync(
            new ScanRequest
            {
                TableName = TableName,
                ConsistentRead = true,
                FilterExpression = "sk = :sk OR pk = :sk",
                ExpressionAttributeValues = new Dictionary<string, AttributeValue> { [":sk"] = new() { S = sortKey } },
            },
            cancellationToken);

        return response.Items ?? [];
    }

    /// <summary>Publishes a body to the topic the way the outbox publisher does, with a chosen event type.</summary>
    public async Task PublishAsync(string body, string eventType, CancellationToken cancellationToken)
    {
        await _aws.Sns.PublishAsync(
            new PublishRequest
            {
                TopicArn = TopicArn,
                Message = body,
                MessageAttributes = new Dictionary<string, Amazon.SimpleNotificationService.Model.MessageAttributeValue>
                {
                    [MessageAttributeNames.EventType] = new() { DataType = "String", StringValue = eventType },
                },
            },
            cancellationToken);
    }

    public async Task<List<Message>> ReceiveDeadLettersAsync(CancellationToken cancellationToken)
    {
        var response = await _aws.Sqs.ReceiveMessageAsync(
            new ReceiveMessageRequest
            {
                QueueUrl = DeadLetterQueueUrl,
                MaxNumberOfMessages = 10,
                WaitTimeSeconds = 1,
                MessageAttributeNames = ["All"],
            },
            cancellationToken);

        return response.Messages ?? [];
    }

    private async Task<string> GetQueueArnAsync(string queueUrl, CancellationToken cancellationToken)
    {
        var response = await _aws.Sqs.GetQueueAttributesAsync(
            new GetQueueAttributesRequest { QueueUrl = queueUrl, AttributeNames = [QueueAttributeName.QueueArn] },
            cancellationToken);

        return response.QueueARN;
    }
}
