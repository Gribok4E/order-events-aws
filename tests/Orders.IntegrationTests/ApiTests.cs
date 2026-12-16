using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Orders.Api.Infrastructure;

namespace Orders.IntegrationTests;

/// <summary>HTTP behaviour of the API: status codes, error bodies, health and settings.</summary>
public sealed class ApiTests(LocalStackFixture aws)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Get_returns_404_for_an_unknown_order()
    {
        await using var app = await CreateAppAsync();
        using var client = app.CreateClient();

        var response = await client.GetAsync($"/orders/{Guid.NewGuid()}", Cancellation);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Get_returns_404_for_an_id_that_is_not_a_guid()
    {
        await using var app = await CreateAppAsync();
        using var client = app.CreateClient();

        var response = await client.GetAsync("/orders/42", Cancellation);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("""{"customerId":"","items":[{"sku":"A","quantity":1,"unitPrice":1}]}""", "CustomerId")]
    [InlineData("""{"customerId":"c 1","items":[{"sku":"A","quantity":1,"unitPrice":1}]}""", "CustomerId")]
    [InlineData("""{"customerId":"c-1","items":[]}""", "Items")]
    [InlineData("""{"customerId":"c-1"}""", "Items")]
    [InlineData("""{"customerId":"c-1","items":[{"sku":"A","quantity":0,"unitPrice":1}]}""", "Items[0].Quantity")]
    [InlineData("""{"customerId":"c-1","items":[{"sku":"A","quantity":1,"unitPrice":0}]}""", "Items[0].UnitPrice")]
    [InlineData("""{"customerId":"c-1","items":[{"sku":"A","quantity":1,"unitPrice":1.005}]}""", "Items[0].UnitPrice")]
    [InlineData("""{"customerId":"c-1","items":[{"sku":"","quantity":1,"unitPrice":1}]}""", "Items[0].Sku")]
    [InlineData("""{"customerId":"c-1","items":[null]}""", "Items[0]")]
    [InlineData("""{"customerId":"c-1","items":[{"sku":"A","quantity":1,"unitPrice":1},null]}""", "Items[1]")]
    public async Task Post_returns_400_with_the_name_of_the_bad_field(string body, string field)
    {
        await using var app = await CreateAppAsync();
        using var client = app.CreateClient();

        var response = await client.PostAsync("/orders", JsonBody(body), Cancellation);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Cancellation);
        Assert.Contains(field, problem!.Errors.Keys);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("""{"customerId":"c-1","items":[{"sku":"A","quantity":"many","unitPrice":1}]}""")]
    [InlineData("""{"customerId":"c-1","items":[{"sku":"A","quantity":"5","unitPrice":1}]}""")]
    [InlineData("""{"customerId":"c-1","items":[{"sku":"A","quantity":1,"unitPrice":"9.99"}]}""")]
    [InlineData("""{"customerId":"c-1","items":null}""")]
    [InlineData("null")]
    [InlineData("")]
    public async Task Post_returns_400_for_a_body_that_cannot_be_read(string body)
    {
        await using var app = await CreateAppAsync();
        using var client = app.CreateClient();

        var response = await client.PostAsync("/orders", JsonBody(body), Cancellation);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("GET", "/orders")]
    [InlineData("PUT", "/orders")]
    [InlineData("DELETE", "/orders/7b0e7a0c-3f55-4c57-9d0c-0a4f7c1f5b11")]
    public async Task A_method_that_is_not_supported_returns_405(string method, string path)
    {
        await using var app = await CreateAppAsync();
        using var client = app.CreateClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), path);

        var response = await client.SendAsync(request, Cancellation);

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
    }

    [Fact]
    public async Task Post_returns_415_for_a_body_that_is_not_json()
    {
        await using var app = await CreateAppAsync();
        using var client = app.CreateClient();

        var response = await client.PostAsync(
            "/orders",
            new StringContent("customerId=c-1", Encoding.UTF8, "text/plain"),
            Cancellation);

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
    }

    [Fact]
    public async Task Post_accepts_the_largest_allowed_order()
    {
        await using var app = await CreateAppAsync();
        using var client = app.CreateClient();
        var order = new
        {
            customerId = new string('c', 64),
            items = Enumerable.Range(0, 50).Select(index => new
            {
                sku = new string('s', 61) + index.ToString("D3", CultureInfo.InvariantCulture),
                quantity = 1000,
                unitPrice = 1_000_000m,
            }),
        };

        var response = await client.PostAsJsonAsync("/orders", order, Cancellation);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var read = await client.GetAsync(response.Headers.Location, Cancellation);
        Assert.Contains("\"total\":50000000000.00", await read.Content.ReadAsStringAsync(Cancellation), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unsafe_correlation_id_is_replaced()
    {
        await using var app = await CreateAppAsync();
        using var client = app.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.TryAddWithoutValidation(CorrelationId.HeaderName, "bad id with spaces");

        var response = await client.SendAsync(request, Cancellation);

        var returned = Assert.Single(response.Headers.GetValues(CorrelationId.HeaderName));
        Assert.True(Guid.TryParseExact(returned, "N", out _));
    }

    [Fact]
    public async Task Health_and_openapi_endpoints_answer_200()
    {
        await using var app = await CreateAppAsync();
        using var client = app.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live", Cancellation)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready", Cancellation)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/openapi/v1.json", Cancellation)).StatusCode);
    }

    [Fact]
    public async Task Ready_returns_503_and_live_returns_200_when_the_table_is_missing()
    {
        var stack = await OrderEventsStack.CreateAsync(aws, Cancellation);
        await using var app = new OrdersApp(aws, "missing-table", stack.TopicArn);
        using var client = app.CreateClient();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/health/ready", Cancellation)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live", Cancellation)).StatusCode);
    }

    [Fact]
    public async Task Ready_returns_200_and_orders_are_accepted_when_the_topic_is_missing()
    {
        var stack = await OrderEventsStack.CreateAsync(aws, Cancellation);
        await using var app = new OrdersApp(aws, stack.TableName, stack.TopicArn + "-missing");
        using var client = app.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready", Cancellation)).StatusCode);
        var created = await client.PostAsync(
            "/orders",
            JsonBody("""{"customerId":"c-1","items":[{"sku":"A","quantity":1,"unitPrice":1}]}"""),
            Cancellation);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
    }

    [Fact]
    public async Task Money_has_two_decimal_places_in_post_and_get_responses()
    {
        await using var app = await CreateAppAsync();
        using var client = app.CreateClient();

        var created = await client.PostAsync(
            "/orders",
            JsonBody("""{"customerId":"c-1","items":[{"sku":"A","quantity":3,"unitPrice":10.5}]}"""),
            Cancellation);
        var read = await client.GetAsync(created.Headers.Location, Cancellation);

        foreach (var response in new[] { created, read })
        {
            var body = await response.Content.ReadAsStringAsync(Cancellation);
            Assert.Contains("\"unitPrice\":10.50", body, StringComparison.Ordinal);
            Assert.Contains("\"total\":31.50", body, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Post_and_get_return_503_without_internal_details_when_the_table_is_missing()
    {
        var stack = await OrderEventsStack.CreateAsync(aws, Cancellation);
        await using var app = new OrdersApp(aws, "missing-table", stack.TopicArn);
        using var client = app.CreateClient();

        var post = await client.PostAsync(
            "/orders",
            JsonBody("""{"customerId":"c-1","items":[{"sku":"A","quantity":1,"unitPrice":1}]}"""),
            Cancellation);
        var get = await client.GetAsync($"/orders/{Guid.NewGuid()}", Cancellation);

        foreach (var response in new[] { post, get })
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.True(response.Headers.Contains(CorrelationId.HeaderName));
            var body = await response.Content.ReadAsStringAsync(Cancellation);
            Assert.Contains("The order store is not available.", body, StringComparison.Ordinal);
            Assert.DoesNotContain("missing-table", body, StringComparison.Ordinal);
            Assert.DoesNotContain("ResourceNotFound", body, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("Orders:TableName", "", "TableName")]
    [InlineData("Orders:TopicArn", "not-an-arn", "TopicArn")]
    [InlineData("Outbox:BatchSize", "0", "BatchSize")]
    [InlineData("Outbox:PollInterval", "00:10:00", "PollInterval")]
    public async Task Start_fails_and_names_the_setting_when_it_is_invalid(string key, string value, string name)
    {
        await using var app = await CreateAppAsync();
        using var brokenApp = app.WithWebHostBuilder(builder => builder.UseSetting(key, value));

        var exception = Assert.Throws<OptionsValidationException>(() => brokenApp.CreateClient());

        Assert.Contains(name, exception.Message, StringComparison.Ordinal);
    }

    private static StringContent JsonBody(string body)
    {
        return new StringContent(body, Encoding.UTF8, "application/json");
    }

    private async Task<OrdersApp> CreateAppAsync()
    {
        return new OrdersApp(aws, await OrderEventsStack.CreateAsync(aws, Cancellation));
    }
}
