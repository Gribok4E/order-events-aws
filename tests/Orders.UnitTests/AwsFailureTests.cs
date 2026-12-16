using System.Net;
using Amazon.DynamoDBv2;
using Amazon.Runtime;
using Microsoft.Extensions.Logging;
using Orders.Api.Infrastructure;

namespace Orders.UnitTests;

public sealed class AwsFailureTests
{
    [Fact]
    public void Service_network_and_timeout_errors_are_expected()
    {
        Assert.True(AwsFailure.IsExpected(new AmazonDynamoDBException("Service error.")));
        Assert.True(AwsFailure.IsExpected(new AmazonClientException("No credentials.")));
        Assert.True(AwsFailure.IsExpected(new HttpRequestException("Connection refused.")));
        Assert.True(AwsFailure.IsExpected(new TimeoutException("Timed out.")));
    }

    [Fact]
    public void Other_exceptions_are_not_expected()
    {
        Assert.False(AwsFailure.IsExpected(new InvalidOperationException()));
        Assert.False(AwsFailure.IsExpected(new OperationCanceledException()));
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "InternalServerError", LogLevel.Warning)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "ServiceUnavailable", LogLevel.Warning)]
    [InlineData(HttpStatusCode.TooManyRequests, "TooManyRequests", LogLevel.Warning)]
    [InlineData(HttpStatusCode.BadRequest, "ProvisionedThroughputExceededException", LogLevel.Warning)]
    [InlineData(HttpStatusCode.BadRequest, "ThrottlingException", LogLevel.Warning)]
    [InlineData(HttpStatusCode.BadRequest, "ResourceNotFoundException", LogLevel.Error)]
    [InlineData(HttpStatusCode.BadRequest, "AccessDeniedException", LogLevel.Error)]
    [InlineData(HttpStatusCode.BadRequest, "ValidationException", LogLevel.Error)]
    public void A_service_error_is_a_warning_only_when_a_retry_can_help(
        HttpStatusCode statusCode,
        string errorCode,
        LogLevel expected)
    {
        var exception = new AmazonDynamoDBException("Service error.", ErrorType.Unknown, errorCode, "request-1", statusCode);

        Assert.Equal(expected, AwsFailure.LogLevelFor(exception));
    }

    [Fact]
    public void A_network_error_or_a_timeout_is_a_warning()
    {
        Assert.Equal(LogLevel.Warning, AwsFailure.LogLevelFor(new HttpRequestException("Connection refused.")));
        Assert.Equal(LogLevel.Warning, AwsFailure.LogLevelFor(new TimeoutException("Timed out.")));
    }
}
