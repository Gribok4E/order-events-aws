using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Orders.Api.Infrastructure;

/// <summary>Writes every decimal of an HTTP response with two decimal places, for example <c>10.50</c>.</summary>
internal sealed class MoneyJsonConverter : JsonConverter<decimal>
{
    /// <inheritdoc />
    public override decimal Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        return reader.GetDecimal();
    }

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options)
    {
        writer.WriteRawValue(value.ToString("0.00", CultureInfo.InvariantCulture));
    }
}
