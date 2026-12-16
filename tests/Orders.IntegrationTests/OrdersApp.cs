using Amazon.DynamoDBv2;
using Amazon.SimpleNotificationService;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Orders.IntegrationTests;

/// <summary>Runs the API, with its outbox publisher, against the resources of one <see cref="OrderEventsStack"/>.</summary>
public sealed class OrdersApp(LocalStackFixture aws, string tableName, string topicArn) : WebApplicationFactory<Program>
{
    public OrdersApp(LocalStackFixture aws, OrderEventsStack stack)
        : this(aws, stack.TableName, stack.TopicArn)
    {
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Orders:TableName", tableName);
        builder.UseSetting("Orders:TopicArn", topicArn);
        builder.UseSetting("Outbox:PollInterval", "00:00:00.100");

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IAmazonDynamoDB>();
            services.RemoveAll<IAmazonSimpleNotificationService>();
            services.AddSingleton(aws.DynamoDb);
            services.AddSingleton(aws.Sns);
        });
    }
}
