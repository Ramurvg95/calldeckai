using DispatchAi.Application.Ordering;

namespace DispatchAi.Api.Dashboard;

/// <param name="Version">The version the screen showed: a change based on an older one is refused (409).</param>
/// <param name="Reason">For <c>cancelled</c>: <c>caller_cancelled</c>, <c>item_unavailable</c> or <c>other</c>.</param>
public sealed record OrderStatusRequest(string? Status, long Version, string? Reason);

/// <summary>
/// The kitchen's orders under <c>/api/orders</c> (kitchen-orders design K3). Any member of a restaurant, owner or staff,
/// reads them and moves them on; a business that is not a restaurant gets 404.
/// </summary>
public static class OrdersApi
{
    public const string Path = DashboardApi.Prefix + "/orders";

    public static IEndpointRouteBuilder MapOrdersApi(this IEndpointRouteBuilder endpoints)
    {
        var orders = endpoints.MapGroup(Path)
            .RequireAuthorization()
            .AddEndpointFilter<TenantMembershipFilter>()
            .WithTags("Orders")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        orders.MapGet("", async (DateOnly? date, OrderBoardService service, CancellationToken ct) =>
            await service.DayAsync(date, ct) is { } board ? Results.Ok(board) : NotRestaurant())
            .WithName("ListOrders")
            .WithSummary("A local day's orders (today by default), newest first, with the day's count and revenue (cancelled left out).")
            .Produces<OrderBoard>();

        orders.MapPost("/{id}/status", async (string id, OrderStatusRequest request, HttpContext http, OrderBoardService service, CancellationToken ct) =>
            await service.ChangeAsync(id, request.Status, request.Version, request.Reason, UserId(http), ct) switch
            {
                OrderChange.Changed changed => Results.Ok(changed.Order),
                OrderChange.Outdated outdated => Results.Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    title: "This order was updated on another screen.",
                    extensions: new Dictionary<string, object?> { ["current"] = outdated.Current }),
                OrderChange.Invalid invalid => Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: Message(invalid.Reason),
                    extensions: new Dictionary<string, object?> { ["reason"] = invalid.Reason }),
                _ => Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "No such order."),
            })
            .WithName("ChangeOrderStatus")
            .WithSummary("Moves an order to its next status, or cancels it with a reason, if it is still at the version the screen showed.")
            .Produces<KitchenOrder>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);

        return endpoints;
    }

    private static string Message(string reason) => reason switch
    {
        "reason_required" => "Choose why the order is cancelled.",
        "unknown_status" => "That is not an order status.",
        _ => "An order moves one step at a time, and cannot be cancelled once picked up.",
    };

    private static IResult NotRestaurant() =>
        Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "Orders are for restaurants.");

    private static string UserId(HttpContext http) => http.User.FindFirst(TenantMembershipFilter.SubjectClaim)!.Value;
}
