using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Orders.Api.Infrastructure;

namespace Orders.Api.Orders;

public static class OrderEndpoints
{
    private const long MaxBodyBytes = 64 * 1024;

    public static IEndpointRouteBuilder MapOrderEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/orders").WithTags("Orders");

        group.MapPost("/", PlaceAsync)
            .WithSummary("Place an order.")
            .WithMetadata(new RequestSizeLimitAttribute(MaxBodyBytes));
        group.MapGet("/{id:guid}", GetAsync).WithSummary("Get one order.");

        return routes;
    }

    private static async Task<Created<OrderResponse>> PlaceAsync(
        PlaceOrderRequest request,
        HttpContext httpContext,
        OrderService orders,
        CancellationToken cancellationToken)
    {
        var order = await orders.PlaceAsync(request, CorrelationId.Get(httpContext), cancellationToken);

        return TypedResults.Created($"/orders/{order.Id}", OrderResponse.From(order));
    }

    private static async Task<Results<Ok<OrderResponse>, NotFound>> GetAsync(
        Guid id,
        OrderService orders,
        CancellationToken cancellationToken)
    {
        return await orders.GetAsync(id, cancellationToken) is { } order
            ? TypedResults.Ok(OrderResponse.From(order))
            : TypedResults.NotFound();
    }
}
