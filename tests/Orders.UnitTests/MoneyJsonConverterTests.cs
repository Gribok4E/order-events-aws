using System.Globalization;
using System.Text.Json;
using Orders.Api.Infrastructure;

namespace Orders.UnitTests;

public sealed class MoneyJsonConverterTests
{
    private static readonly JsonSerializerOptions Options = new() { Converters = { new MoneyJsonConverter() } };

    [Theory]
    [InlineData("10.5", "10.50")]
    [InlineData("10.50", "10.50")]
    [InlineData("10", "10.00")]
    [InlineData("0.01", "0.01")]
    [InlineData("50000000000", "50000000000.00")]
    public void A_decimal_is_written_with_two_decimal_places(string value, string expected)
    {
        var amount = decimal.Parse(value, CultureInfo.InvariantCulture);

        Assert.Equal(expected, JsonSerializer.Serialize(amount, Options));
    }

    [Fact]
    public void A_decimal_is_read_as_it_is()
    {
        Assert.Equal(1.005m, JsonSerializer.Deserialize<decimal>("1.005", Options));
    }
}
