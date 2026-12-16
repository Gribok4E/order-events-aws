using Amazon.DynamoDBv2;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Orders.Api.Infrastructure;

/// <summary>Checks that the orders table exists and is active.</summary>
/// <remarks>
/// The event topic is not checked on purpose. When SNS is down the API still accepts orders,
/// and the outbox publishes the events later.
/// </remarks>
internal sealed class DynamoDbHealthCheck(IAmazonDynamoDB dynamoDb, IOptions<OrdersOptions> options) : IHealthCheck
{
    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await dynamoDb.DescribeTableAsync(options.Value.TableName, cancellationToken);

            return response.Table.TableStatus == TableStatus.ACTIVE
                ? HealthCheckResult.Healthy()
                : new HealthCheckResult(context.Registration.FailureStatus, "The orders table is not active.");
        }
        catch (Exception exception) when (AwsFailure.IsExpected(exception))
        {
            return new HealthCheckResult(context.Registration.FailureStatus, "The orders table is not reachable.");
        }
    }
}
