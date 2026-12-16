using Amazon.DynamoDBv2;
using Amazon.Runtime;
using Amazon.SimpleNotificationService;
using Amazon.SQS;
using Orders.IntegrationTests;
using Testcontainers.LocalStack;

[assembly: AssemblyFixture(typeof(LocalStackFixture))]

namespace Orders.IntegrationTests;

/// <summary>Starts one LocalStack container for all tests and gives AWS clients that talk to it.</summary>
public sealed class LocalStackFixture : IAsyncLifetime
{
    public const string Region = "eu-central-1";

    private readonly LocalStackContainer _localStack = new LocalStackBuilder("localstack/localstack:4.14.0")
        .WithEnvironment("SERVICES", "dynamodb,sns,sqs")
        .Build();

    public IAmazonDynamoDB DynamoDb { get; private set; } = null!;

    public IAmazonSimpleNotificationService Sns { get; private set; } = null!;

    public IAmazonSQS Sqs { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        await _localStack.StartAsync();

        var credentials = new BasicAWSCredentials("test", "test");
        var serviceUrl = _localStack.GetConnectionString();

        DynamoDb = new AmazonDynamoDBClient(
            credentials,
            new AmazonDynamoDBConfig { ServiceURL = serviceUrl, AuthenticationRegion = Region });
        Sns = new AmazonSimpleNotificationServiceClient(
            credentials,
            new AmazonSimpleNotificationServiceConfig { ServiceURL = serviceUrl, AuthenticationRegion = Region });
        Sqs = new AmazonSQSClient(
            credentials,
            new AmazonSQSConfig { ServiceURL = serviceUrl, AuthenticationRegion = Region });
    }

    public async ValueTask DisposeAsync()
    {
        DynamoDb?.Dispose();
        Sns?.Dispose();
        Sqs?.Dispose();
        await _localStack.DisposeAsync();
    }
}
