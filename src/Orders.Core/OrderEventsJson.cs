using System.Text.Json;

namespace Orders.Core;

/// <summary>The JSON settings for event bodies. The publisher and the worker must use the same ones.</summary>
public static class OrderEventsJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web);
}
