using System.Text.RegularExpressions;

namespace Orders.Api.Infrastructure;

/// <summary>Gives every request a correlation id and adds it to the response and to each log line.</summary>
/// <remarks>
/// The id of the <c>X-Correlation-Id</c> request header is used when it is 1 to 64 letters, digits,
/// dots, hyphens or underscores. Any other value is replaced with a new id, so a client cannot write
/// free text into the logs.
/// </remarks>
public sealed partial class CorrelationId(RequestDelegate next, ILogger<CorrelationId> logger)
{
    public const string HeaderName = "X-Correlation-Id";

    private static readonly object ItemKey = new();

    /// <summary>Returns the correlation id of the current request.</summary>
    public static string Get(HttpContext httpContext)
    {
        return httpContext.Items[ItemKey] as string
            ?? throw new InvalidOperationException("The correlation id middleware did not run.");
    }

    public async Task InvokeAsync(HttpContext httpContext)
    {
        var received = httpContext.Request.Headers[HeaderName].ToString();
        var correlationId = AllowedId().IsMatch(received) ? received : Guid.NewGuid().ToString("N");

        httpContext.Items[ItemKey] = correlationId;
        httpContext.Response.OnStarting(() =>
        {
            httpContext.Response.Headers[HeaderName] = correlationId;
            return Task.CompletedTask;
        });

        using (logger.BeginScope("CorrelationId:{CorrelationId}", correlationId))
        {
            await next(httpContext);
        }
    }

    [GeneratedRegex(@"\A[A-Za-z0-9._-]{1,64}\z")]
    private static partial Regex AllowedId();
}
