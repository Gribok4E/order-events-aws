using Microsoft.AspNetCore.Http;
using Orders.Api.Infrastructure;

namespace Orders.UnitTests;

public sealed class CorrelationIdTests
{
    private readonly RecordingLogger<CorrelationId> _logger = new();

    [Theory]
    [InlineData("abc-123")]
    [InlineData("A.b_c-9")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public async Task A_well_formed_header_is_used(string header)
    {
        var (seen, scope) = await RunAsync(header);

        Assert.Equal(header, seen);
        Assert.Equal(header, scope);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("has space")]
    [InlineData("line\nbreak")]
    [InlineData("abc\n")]
    [InlineData("<script>")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public async Task A_missing_or_unsafe_header_is_replaced_with_a_new_id(string? header)
    {
        var (seen, scope) = await RunAsync(header);

        Assert.NotEqual(header, seen);
        Assert.True(Guid.TryParseExact(seen, "N", out _));
        Assert.Equal(seen, scope);
    }

    [Fact]
    public void Get_fails_when_the_middleware_did_not_run()
    {
        Assert.Throws<InvalidOperationException>(() => CorrelationId.Get(new DefaultHttpContext()));
    }

    private async Task<(string Seen, string? Scope)> RunAsync(string? header)
    {
        var httpContext = new DefaultHttpContext();
        if (header is not null)
        {
            httpContext.Request.Headers[CorrelationId.HeaderName] = header;
        }

        var seen = "";
        var middleware = new CorrelationId(
            context =>
            {
                seen = CorrelationId.Get(context);
                _logger.Log(Microsoft.Extensions.Logging.LogLevel.Information, default, "inside", null, (state, _) => state);
                return Task.CompletedTask;
            },
            _logger);

        await middleware.InvokeAsync(httpContext);

        return (seen, Assert.Single(_logger.Entries).Scope["CorrelationId"]);
    }
}
