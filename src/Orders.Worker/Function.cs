using Amazon.DynamoDBv2;
using Amazon.Lambda.Core;
using Amazon.Lambda.Serialization.SystemTextJson;
using Amazon.Lambda.SQSEvents;
using Microsoft.Extensions.Logging;

[assembly: LambdaSerializer(typeof(DefaultLambdaJsonSerializer))]

namespace Orders.Worker;

/// <summary>The AWS Lambda entry point. The handler string is <c>Orders.Worker::Orders.Worker.Function::HandleAsync</c>.</summary>
public sealed class Function
{
    public const string TableNameVariable = "ORDERS_TABLE_NAME";

    private static readonly TimeSpan StopBeforeTimeout = TimeSpan.FromSeconds(1);

    private readonly OrderPlacedHandler _handler;

    /// <summary>Used by the Lambda runtime. It runs one time for each execution environment.</summary>
    public Function()
        : this(CreateHandler())
    {
    }

    public Function(OrderPlacedHandler handler)
    {
        _handler = handler;
    }

    /// <summary>Handles one SQS batch and returns the messages that must be delivered again.</summary>
    /// <remarks>
    /// The work is cancelled shortly before the Lambda timeout. The messages that were not finished
    /// are reported as failed, so the messages that were finished are not delivered again.
    /// </remarks>
    public async Task<SQSBatchResponse> HandleAsync(SQSEvent sqsEvent, ILambdaContext context)
    {
        var timeLeft = context.RemainingTime - StopBeforeTimeout;
        using var cancellation = timeLeft > TimeSpan.Zero
            ? new CancellationTokenSource(timeLeft)
            : new CancellationTokenSource();

        return await _handler.HandleAsync(sqsEvent, cancellation.Token);
    }

    private static OrderPlacedHandler CreateHandler()
    {
        var tableName = Environment.GetEnvironmentVariable(TableNameVariable);
        if (string.IsNullOrWhiteSpace(tableName))
        {
            throw new InvalidOperationException($"Set the environment variable {TableNameVariable}.");
        }

        var loggerFactory = LoggerFactory.Create(logging => logging
            .SetMinimumLevel(Microsoft.Extensions.Logging.LogLevel.Information)
            .AddLambdaLogger(new LambdaLoggerOptions
            {
                IncludeCategory = false,
                IncludeLogLevel = true,
                IncludeScopes = true,
            }));

        var dynamoDb = new AmazonDynamoDBClient(new AmazonDynamoDBConfig
        {
            Timeout = TimeSpan.FromSeconds(2),
            MaxErrorRetry = 1,
        });

        return new OrderPlacedHandler(
            new DynamoOrderConfirmationStore(dynamoDb, tableName),
            TimeProvider.System,
            loggerFactory.CreateLogger<OrderPlacedHandler>());
    }
}
