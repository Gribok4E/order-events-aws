using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace Orders.Api.Infrastructure;

/// <summary>Turns a failed AWS call into a 503 problem response.</summary>
internal sealed class AwsExceptionHandler(
    IProblemDetailsService problemDetails,
    ILogger<AwsExceptionHandler> logger) : IExceptionHandler
{
    /// <inheritdoc />
    /// <remarks>
    /// The exception message goes to the log only. It can hold internal addresses.
    /// The log line is a warning for a temporary failure and an error for one that needs a fix.
    /// </remarks>
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        if (!AwsFailure.IsExpected(exception))
        {
            return false;
        }

        logger.Log(
            AwsFailure.LogLevelFor(exception),
            "An AWS call failed. {ErrorType}: {ErrorMessage}",
            exception.GetType().Name,
            exception.Message);
        httpContext.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;

        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails = new ProblemDetails
            {
                Status = StatusCodes.Status503ServiceUnavailable,
                Title = "The order store is not available.",
                Detail = "Try again in a moment.",
            },
        });
    }
}
