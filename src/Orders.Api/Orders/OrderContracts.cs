using System.ComponentModel.DataAnnotations;
using Orders.Core;

namespace Orders.Api.Orders;

public sealed class PlaceOrderRequest : IValidatableObject
{
    public const int MaxItems = 50;

    [Required]
    [StringLength(64)]
    [RegularExpression(OrderItemRequest.IdentifierPattern)]
    public string CustomerId { get; init; } = "";

    [Required]
    [MinLength(1)]
    [MaxLength(MaxItems)]
    public IReadOnlyList<OrderItemRequest> Items { get; init; } = [];

    /// <inheritdoc />
    /// <remarks>JSON allows <c>null</c> inside the list. The attributes above do not look inside it.</remarks>
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        for (var index = 0; index < Items.Count; index++)
        {
            if (Items[index] is null)
            {
                yield return new ValidationResult("An item must not be null.", [$"{nameof(Items)}[{index}]"]);
            }
        }
    }
}

public sealed class OrderItemRequest : IValidatableObject
{
    public const string IdentifierPattern = "^[A-Za-z0-9_-]+$";

    [Required]
    [StringLength(64)]
    [RegularExpression(IdentifierPattern)]
    public string Sku { get; init; } = "";

    [Range(1, 1000)]
    public int Quantity { get; init; }

    [Range(typeof(decimal), "0.01", "1000000", ParseLimitsInInvariantCulture = true)]
    public decimal UnitPrice { get; init; }

    /// <inheritdoc />
    /// <remarks>A price is money, so it has at most two decimal places.</remarks>
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (decimal.Round(UnitPrice, 2) != UnitPrice)
        {
            yield return new ValidationResult(
                "The field UnitPrice must have at most 2 decimal places.",
                [nameof(UnitPrice)]);
        }
    }
}

public sealed record OrderItemResponse(string Sku, int Quantity, decimal UnitPrice);

public sealed record OrderResponse(
    Guid Id,
    string CustomerId,
    IReadOnlyList<OrderItemResponse> Items,
    decimal Total,
    OrderStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ConfirmedAt)
{
    public static OrderResponse From(Order order)
    {
        return new OrderResponse(
            order.Id,
            order.CustomerId,
            [.. order.Items.Select(item => new OrderItemResponse(item.Sku, item.Quantity, item.UnitPrice))],
            order.Total,
            order.Status,
            order.CreatedAt,
            order.ConfirmedAt);
    }
}
