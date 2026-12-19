using System.Net;
using Amazon.Runtime;
using LogLevel = Microsoft.Extensions.Logging.LogLevel;

namespace Orders.Api.Infrastructure;

/// <summary>Tells failed AWS calls apart from bugs, and temporary failures from permanent ones.</summary>
internal static class AwsFailure
{
    private static readonly HashSet<string> RetryableCodes = new(StringComparer.Ordinal)
    {
        "ProvisionedThroughputExceededException",
        "RequestLimitExceeded",
        "ThrottlingException",
        "Throttling",
        "TransactionConflictException",
        "TransactionInProgressException",
    };

    /// <summary>True for an error of an AWS call: a service error, a network error or a timeout.</summary>
    public static bool IsExpected(Exception exception)
    {
        return exception is AmazonServiceException or AmazonClientException or HttpRequestException or TimeoutException;
    }

    /// <summary>True when the same call can succeed later without a change of code, settings or permissions.</summary>
    public static bool IsTransient(Exception exception)
    {
        return exception is not AmazonServiceException serviceException
            || (int)serviceException.StatusCode >= 500
            || serviceException.StatusCode == HttpStatusCode.TooManyRequests
            || RetryableCodes.Contains(serviceException.ErrorCode ?? "");
    }

    /// <summary>A temporary failure is a warning. A failure that needs a fix is an error.</summary>
    public static LogLevel LogLevelFor(Exception exception)
    {
        return IsTransient(exception) ? LogLevel.Warning : LogLevel.Error;
    }
}
