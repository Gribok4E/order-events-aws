using Amazon.Lambda.SQSEvents;
using Amazon.Lambda.TestUtilities;
using Amazon.SQS.Model;
using Microsoft.Extensions.Logging.Abstractions;
using Orders.Worker;

namespace Orders.IntegrationTests;

/// <summary>Does what the Lambda SQS trigger does: reads a batch, calls the function, deletes what did not fail.</summary>
/// <remarks>The function writes to the real DynamoDB table of the stack. Only the trigger is replaced.</remarks>
public sealed class WorkerPump(LocalStackFixture aws, OrderEventsStack stack, TimeProvider timeProvider)
{
    private readonly Function _function = new(new OrderPlacedHandler(
        new DynamoOrderConfirmationStore(aws.DynamoDb, stack.TableName),
        timeProvider,
        NullLogger<OrderPlacedHandler>.Instance));

    /// <summary>Every message the pump received, also the redelivered ones.</summary>
    public List<Message> Received { get; } = [];

    public List<string> FailedMessageIds { get; } = [];

    /// <summary>Reads one batch and runs the function on it.</summary>
    /// <returns>The number of messages in the batch.</returns>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        var response = await aws.Sqs.ReceiveMessageAsync(
            new ReceiveMessageRequest
            {
                QueueUrl = stack.QueueUrl,
                MaxNumberOfMessages = 10,
                WaitTimeSeconds = 1,
                MessageAttributeNames = ["All"],
            },
            cancellationToken);

        var messages = response.Messages ?? [];
        if (messages.Count == 0)
        {
            return 0;
        }

        Received.AddRange(messages);

        var batchResponse = await _function.HandleAsync(
            new SQSEvent { Records = [.. messages.Select(ToLambdaMessage)] },
            new TestLambdaContext { RemainingTime = TimeSpan.FromSeconds(10) });

        var failed = batchResponse.BatchItemFailures.Select(failure => failure.ItemIdentifier).ToHashSet();
        FailedMessageIds.AddRange(failed);

        foreach (var message in messages.Where(message => !failed.Contains(message.MessageId)))
        {
            await aws.Sqs.DeleteMessageAsync(stack.QueueUrl, message.ReceiptHandle, cancellationToken);
        }

        return messages.Count;
    }

    /// <summary>Runs batches until the condition is true.</summary>
    public async Task RunUntilAsync(Func<Task<bool>> condition, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));

        while (!await condition())
        {
            await RunOnceAsync(timeout.Token);
        }
    }

    private static SQSEvent.SQSMessage ToLambdaMessage(Message message)
    {
        return new SQSEvent.SQSMessage
        {
            MessageId = message.MessageId,
            ReceiptHandle = message.ReceiptHandle,
            Body = message.Body,
            MessageAttributes = (message.MessageAttributes ?? []).ToDictionary(
                attribute => attribute.Key,
                attribute => new SQSEvent.MessageAttribute
                {
                    DataType = attribute.Value.DataType,
                    StringValue = attribute.Value.StringValue,
                }),
        };
    }
}
