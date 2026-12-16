using System.Text.Json.Serialization;
using Amazon.DynamoDBv2;
using Amazon.SimpleNotificationService;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Orders.Api.Infrastructure;
using Orders.Api.Orders;
using Orders.Api.Outbox;

CrashExit.Register();

var builder = WebApplication.CreateBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(console =>
{
    console.IncludeScopes = true;
    console.UseUtcTimestamp = true;
    console.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";
});

builder.Services.AddOptions<OrdersOptions>()
    .BindConfiguration(OrdersOptions.SectionName)
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services.AddOptions<OutboxOptions>()
    .BindConfiguration(OutboxOptions.SectionName)
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services.AddSingleton<IAmazonDynamoDB>(_ => new AmazonDynamoDBClient(new AmazonDynamoDBConfig
{
    Timeout = TimeSpan.FromSeconds(10),
    MaxErrorRetry = 2,
}));
builder.Services.AddSingleton<IAmazonSimpleNotificationService>(_ =>
    new AmazonSimpleNotificationServiceClient(new AmazonSimpleNotificationServiceConfig
    {
        Timeout = TimeSpan.FromSeconds(10),
        MaxErrorRetry = 2,
    }));

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IOrderStore, DynamoOrderStore>();
builder.Services.AddSingleton<IOutboxStore, DynamoOutboxStore>();
builder.Services.AddSingleton<IEventPublisher, SnsEventPublisher>();
builder.Services.AddSingleton<OrderService>();
builder.Services.AddHostedService<OutboxPublisher>();

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.NumberHandling = JsonNumberHandling.Strict;
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
    options.SerializerOptions.Converters.Add(new MoneyJsonConverter());
});

builder.Services.AddValidation();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<AwsExceptionHandler>();
builder.Services.AddOpenApi();

builder.Services.AddHealthChecks()
    .AddCheck<DynamoDbHealthCheck>("dynamodb", tags: ["ready"]);

var app = builder.Build();

app.UseMiddleware<CorrelationId>();
app.UseExceptionHandler();
app.UseStatusCodePages();

app.MapOpenApi();
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });
app.MapOrderEndpoints();

await app.StartAsync();
await app.WaitForShutdownAsync();
await app.DisposeAsync();
