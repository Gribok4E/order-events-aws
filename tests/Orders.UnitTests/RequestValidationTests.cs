using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Orders.Api.Infrastructure;
using Orders.Api.Orders;
using Orders.Api.Outbox;

namespace Orders.UnitTests;

public sealed class RequestValidationTests
{
    [Fact]
    public void A_valid_request_has_no_errors()
    {
        var request = new PlaceOrderRequest { CustomerId = "customer_1", Items = [ValidItem()] };

        Assert.Empty(Validate(request));
        Assert.Empty(Validate(ValidItem()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("has space")]
    [InlineData("semi;colon")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public void A_bad_customer_id_is_an_error(string customerId)
    {
        var request = new PlaceOrderRequest { CustomerId = customerId, Items = [ValidItem()] };

        Assert.Contains(Validate(request), error => error.MemberNames.Contains(nameof(PlaceOrderRequest.CustomerId)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(PlaceOrderRequest.MaxItems + 1)]
    public void A_wrong_number_of_items_is_an_error(int count)
    {
        var request = new PlaceOrderRequest
        {
            CustomerId = "customer-1",
            Items = [.. Enumerable.Repeat(ValidItem(), count)],
        };

        Assert.Contains(Validate(request), error => error.MemberNames.Contains(nameof(PlaceOrderRequest.Items)));
    }

    [Theory]
    [InlineData("", 1, "1.00", nameof(OrderItemRequest.Sku))]
    [InlineData("bad sku", 1, "1.00", nameof(OrderItemRequest.Sku))]
    [InlineData("A", 0, "1.00", nameof(OrderItemRequest.Quantity))]
    [InlineData("A", 1001, "1.00", nameof(OrderItemRequest.Quantity))]
    [InlineData("A", 1, "0", nameof(OrderItemRequest.UnitPrice))]
    [InlineData("A", 1, "-5", nameof(OrderItemRequest.UnitPrice))]
    [InlineData("A", 1, "1000000.01", nameof(OrderItemRequest.UnitPrice))]
    [InlineData("A", 1, "1.999", nameof(OrderItemRequest.UnitPrice))]
    public void A_bad_item_is_an_error(string sku, int quantity, string unitPrice, string member)
    {
        var item = new OrderItemRequest
        {
            Sku = sku,
            Quantity = quantity,
            UnitPrice = decimal.Parse(unitPrice, CultureInfo.InvariantCulture),
        };

        Assert.Contains(Validate(item), error => error.MemberNames.Contains(member));
    }

    [Theory]
    [InlineData(1, "0.01")]
    [InlineData(1000, "1000000")]
    public void Item_limits_are_inclusive(int quantity, string unitPrice)
    {
        var item = new OrderItemRequest
        {
            Sku = "A",
            Quantity = quantity,
            UnitPrice = decimal.Parse(unitPrice, CultureInfo.InvariantCulture),
        };

        Assert.Empty(Validate(item));
    }

    [Theory]
    [InlineData("00:00:00.050", 25)]
    [InlineData("00:02:00", 25)]
    [InlineData("00:00:01", 0)]
    [InlineData("00:00:01", 101)]
    public void Bad_outbox_options_are_an_error(string pollInterval, int batchSize)
    {
        var options = new OutboxOptions
        {
            PollInterval = TimeSpan.Parse(pollInterval, CultureInfo.InvariantCulture),
            BatchSize = batchSize,
        };

        Assert.NotEmpty(Validate(options));
    }

    [Theory]
    [InlineData("", "arn:aws:sns:eu-central-1:000000000000:order-events")]
    [InlineData("no", "arn:aws:sns:eu-central-1:000000000000:order-events")]
    [InlineData("order-events", "")]
    [InlineData("order-events", "order-events")]
    [InlineData("order-events", "arn:aws:sqs:eu-central-1:000000000000:order-events")]
    public void Bad_resource_names_are_an_error(string tableName, string topicArn)
    {
        var options = new OrdersOptions { TableName = tableName, TopicArn = topicArn };

        Assert.NotEmpty(Validate(options));
    }

    [Fact]
    public void Default_outbox_options_and_real_resource_names_are_valid()
    {
        Assert.Empty(Validate(new OutboxOptions()));
        Assert.Empty(Validate(new OrdersOptions
        {
            TableName = "order-events",
            TopicArn = "arn:aws:sns:eu-central-1:123456789012:order-events",
        }));
    }

    private static OrderItemRequest ValidItem()
    {
        return new OrderItemRequest { Sku = "SKU-1", Quantity = 1, UnitPrice = 10.50m };
    }

    private static List<ValidationResult> Validate(object instance)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(instance, new ValidationContext(instance), results, validateAllProperties: true);

        return results;
    }
}
