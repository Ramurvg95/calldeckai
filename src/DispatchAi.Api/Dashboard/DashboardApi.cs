using DispatchAi.Application.Conversations;
using DispatchAi.Application.Profiles;
using DispatchAi.Application.Tenancy;

namespace DispatchAi.Api.Dashboard;

/// <summary>
/// The dashboard API under <c>/api</c>: JWT bearer authentication (401 without a valid token), then the membership
/// filter (403 without a membership), then the endpoint with the tenant context already set.
/// </summary>
public static class DashboardApi
{
    public const string Prefix = "/api";

    public static RouteGroupBuilder MapDashboardApi(this IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup(Prefix)
            .RequireAuthorization()
            .AddEndpointFilter<TenantMembershipFilter>()
            .WithTags("Dashboard")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        // Who the dashboard is signed in as, and for which business. The time zone lets the dashboard show times in the
        // business's local time (dashboard-web spec).
        api.MapGet("/me", async (HttpContext http, ITenantContext tenant, IBusinessProfileStore profiles, CancellationToken cancellationToken) =>
        {
            var profile = await profiles.GetAsync(cancellationToken);
            return Results.Ok(new MeResponse(
                http.User.FindFirst(TenantMembershipFilter.SubjectClaim)!.Value,
                tenant.TenantId,
                profile?.BusinessName,
                profile?.TimeZone,
                profile?.NotificationEmails.Count > 0));
        })
            .WithName("GetMe")
            .WithSummary("The signed-in user and the business the request acts for.")
            .Produces<MeResponse>();

        // Conversations of the current tenant, newest first (conversation-history spec).
        api.MapGet("/conversations", async (ConversationQueries queries, int? limit, string? cursor, CancellationToken cancellationToken) =>
        {
            var pageSize = limit ?? ConversationQueries.DefaultPageSize;
            if (pageSize is < 1 or > ConversationQueries.MaxPageSize)
            {
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest,
                    title: $"limit must be between 1 and {ConversationQueries.MaxPageSize}.");
            }

            try
            {
                return Results.Ok(await queries.ListAsync(pageSize, cursor, cancellationToken));
            }
            catch (ArgumentException)
            {
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "The cursor is not valid.");
            }
        })
            .WithName("ListConversations")
            .WithSummary("The business's conversations, newest first, one page at a time.")
            .WithDescription("limit: 1–100 (default 25). cursor: the nextCursor of the previous page; omit it for the first page.")
            .Produces<ConversationListPage>()
            .ProducesProblem(StatusCodes.Status400BadRequest);

        // One conversation of the current tenant. Another tenant's id is indistinguishable from an unknown one.
        api.MapGet("/conversations/{id}", async (ConversationQueries queries, string id, CancellationToken cancellationToken) =>
        {
            try
            {
                return await queries.GetAsync(id, cancellationToken) is { } detail ? Results.Ok(detail) : Results.NotFound();
            }
            catch (ArgumentException)
            {
                // A malformed id cannot name any conversation.
                return Results.NotFound();
            }
        })
            .WithName("GetConversation")
            .WithSummary("One conversation: transcript, intake summary, safety flags, the appointment or lead it produced, and its business alerts.")
            .Produces<ConversationDetail>()
            .Produces(StatusCodes.Status404NotFound);

        return api;
    }

    /// <param name="BusinessName">Null if the business has no profile yet.</param>
    /// <param name="TimeZone">IANA time zone of the business, for example America/Chicago; null without a profile.</param>
    /// <param name="NotificationsConfigured">False while the business has no address for urgent and safety alerts.</param>
    public sealed record MeResponse(string UserId, string TenantId, string? BusinessName, string? TimeZone, bool NotificationsConfigured);
}
