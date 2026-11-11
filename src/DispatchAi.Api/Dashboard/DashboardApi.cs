using DispatchAi.Application.Conversations;
using DispatchAi.Domain.Conversations;
using DispatchAi.Domain.Profiles;
using DispatchAi.Domain.Workflows;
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
        api.MapGet("/me", async (HttpContext http, ITenantContext tenant, IMemberContext member, IBusinessProfileStore profiles, CancellationToken cancellationToken) =>
        {
            var profile = await profiles.GetAsync(cancellationToken);
            return Results.Ok(new MeResponse(
                http.User.FindFirst(TenantMembershipFilter.SubjectClaim)!.Value,
                tenant.TenantId,
                profile?.BusinessName,
                profile?.TimeZone,
                profile?.NotificationEmails.Count > 0,
                member.Role,
                profile?.BusinessType ?? BusinessType.HomeServices));
        })
            .WithName("GetMe")
            .WithSummary("The signed-in user and the business the request acts for.")
            .Produces<MeResponse>();

        // Conversations of the current tenant, newest first (conversation-history spec).
        api.MapGet("/conversations", async (
            ConversationQueries queries, int? limit, string? cursor, string? q, string? outcome, string? urgency, bool? safety, string? from, string? to,
            CancellationToken cancellationToken) =>
        {
            var pageSize = limit ?? ConversationQueries.DefaultPageSize;
            if (pageSize is < 1 or > ConversationQueries.MaxPageSize)
            {
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest,
                    title: $"limit must be between 1 and {ConversationQueries.MaxPageSize}.");
            }

            var (filter, error) = ParseFilter(q, outcome, urgency, safety, from, to);
            if (filter is null)
            {
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: error);
            }

            try
            {
                return Results.Ok(await queries.SearchAsync(filter, pageSize, cursor, cancellationToken));
            }
            catch (ArgumentException)
            {
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "The cursor is not valid.");
            }
        })
            .WithName("ListConversations")
            .WithSummary("The business's conversations, newest first, one page at a time.")
            .WithDescription("limit: 1–100 (default 25). cursor: the nextCursor of the previous page; omit it for the first page. "
                + "Optional search and filters (call-search spec): q (caller name, problem, or number digits), outcome, urgency, "
                + "safety=true, from and to (local dates, yyyy-MM-dd, both included).")
            .Produces<ConversationListPage>()
            .ProducesProblem(StatusCodes.Status400BadRequest);

        // Today and the last 7 days at a glance (business-overview spec, dashboard-redesign design V3).
        api.MapGet("/overview", async (ConversationQueries queries, CancellationToken cancellationToken) =>
            Results.Ok(await queries.OverviewAsync(cancellationToken)))
            .WithName("GetOverview")
            .WithSummary("Today's and the last 7 days' figures, calls per day, calls needing follow-up and the latest calls.")
            .Produces<Overview>();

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

    /// <summary>The list's search and filters (call-search spec); an invalid value gives the error naming the parameter.</summary>
    private static (ConversationFilter? Filter, string? Error) ParseFilter(string? q, string? outcome, string? urgency, bool? safety, string? from, string? to)
    {
        if (!TryEnum<ConversationOutcome>(outcome, out var parsedOutcome))
        {
            return (null, "outcome must be one of: " + Names<ConversationOutcome>() + ".");
        }

        if (!TryEnum<UrgencyLevel>(urgency, out var parsedUrgency))
        {
            return (null, "urgency must be one of: " + Names<UrgencyLevel>() + ".");
        }

        if (!TryDate(from, out var fromDate) || !TryDate(to, out var toDate))
        {
            return (null, "from and to must be dates in the form yyyy-MM-dd.");
        }

        if (fromDate > toDate)
        {
            return (null, "from must not be after to.");
        }

        var query = q?.Trim();
        return (new ConversationFilter(
            query is { Length: > 0 } ? query[..Math.Min(query.Length, 100)] : null, parsedOutcome, parsedUrgency, safety == true, fromDate, toDate), null);
    }

    /// <summary>Snake case, as the API writes enums ("lead_captured"); absent is valid and means no filter.</summary>
    private static bool TryEnum<T>(string? text, out T? value)
        where T : struct, Enum
    {
        value = null;
        if (string.IsNullOrEmpty(text))
        {
            return true;
        }

        foreach (var candidate in Enum.GetValues<T>())
        {
            if (System.Text.Json.JsonNamingPolicy.SnakeCaseLower.ConvertName(candidate.ToString()) == text)
            {
                value = candidate;
                return true;
            }
        }

        return false;
    }

    private static string Names<T>()
        where T : struct, Enum => string.Join(", ", Enum.GetValues<T>().Select(v => System.Text.Json.JsonNamingPolicy.SnakeCaseLower.ConvertName(v.ToString())));

    private static bool TryDate(string? text, out DateOnly? date)
    {
        date = null;
        if (string.IsNullOrEmpty(text))
        {
            return true;
        }

        var ok = DateOnly.TryParseExact(text, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var value);
        date = ok ? value : null;
        return ok;
    }

    /// <param name="BusinessName">Null if the business has no profile yet.</param>
    /// <param name="TimeZone">IANA time zone of the business, for example America/Chicago; null without a profile.</param>
    /// <param name="NotificationsConfigured">False while the business has no address for urgent and safety alerts.</param>
    /// <param name="Role">The member's role in this business (business-team spec).</param>
    public sealed record MeResponse(string UserId, string TenantId, string? BusinessName, string? TimeZone, bool NotificationsConfigured, MemberRole Role, BusinessType BusinessType);
}
