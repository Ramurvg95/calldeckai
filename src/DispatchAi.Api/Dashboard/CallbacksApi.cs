using DispatchAi.Application.Callbacks;

namespace DispatchAi.Api.Dashboard;

/// <param name="Version">The version the screen showed: a task already done elsewhere is refused (409).</param>
public sealed record CallbackDoneRequest(long Version);

/// <summary>A callback task as the screen shows it (kitchen-callbacks), with its reason in words.</summary>
public sealed record CallbackView(
    string Id, string ConversationId, string Reason, string Label, string? Note, string? OrderNumber, string? CustomerName, string Phone,
    DateTimeOffset CreatedAtUtc, string Status, long Version, DateTimeOffset? DoneAtUtc)
{
    public static CallbackView From(CallbackTask t) =>
        new(t.Id, t.ConversationId, t.Reason, CallbackReasons.Label(t.Reason), t.Note, t.OrderNumber, t.CustomerName, t.Phone, t.CreatedAtUtc, t.Status, t.Version, t.DoneAtUtc);
}

/// <summary>
/// A restaurant's callback tasks under <c>/api/callbacks</c> (kitchen-callbacks). Any member reads them and marks them
/// done; a business that is not a restaurant gets 404. Who marked it is kept but not shown.
/// </summary>
public static class CallbacksApi
{
    public const string Path = DashboardApi.Prefix + "/callbacks";

    public static IEndpointRouteBuilder MapCallbacksApi(this IEndpointRouteBuilder endpoints)
    {
        var callbacks = endpoints.MapGroup(Path)
            .RequireAuthorization()
            .AddEndpointFilter<TenantMembershipFilter>()
            .WithTags("Callbacks")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        callbacks.MapGet("", async (DateOnly? date, CallbackService service, CancellationToken ct) =>
            await service.DayAsync(date, ct) is { } tasks ? Results.Ok(tasks.Select(CallbackView.From)) : NotRestaurant())
            .WithName("ListCallbacks")
            .WithSummary("A local day's callback tasks (today by default): open first, newest first.")
            .Produces<IEnumerable<CallbackView>>();

        callbacks.MapPost("/{id}/done", async (string id, CallbackDoneRequest request, HttpContext http, CallbackService service, CancellationToken ct) =>
            await service.DoneAsync(id, request.Version, http.User.FindFirst(TenantMembershipFilter.SubjectClaim)!.Value, ct) switch
            {
                CallbackChange.Changed changed => Results.Ok(CallbackView.From(changed.Task)),
                CallbackChange.AlreadyDone done => Results.Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    title: "This call back was already done on another screen.",
                    extensions: new Dictionary<string, object?> { ["current"] = CallbackView.From(done.Task) }),
                _ => Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "No such call back."),
            })
            .WithName("CallbackDone")
            .WithSummary("Marks a callback task done, if it is still at the version the screen showed.")
            .Produces<CallbackView>()
            .ProducesProblem(StatusCodes.Status409Conflict);

        return endpoints;
    }

    private static IResult NotRestaurant() =>
        Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "Call backs are for restaurants.");
}
