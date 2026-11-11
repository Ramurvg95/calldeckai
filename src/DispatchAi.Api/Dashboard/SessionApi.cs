using DispatchAi.Application.Tenancy;
using DispatchAi.Domain.Profiles;

namespace DispatchAi.Api.Dashboard;

public sealed record SessionBusiness(string TenantId, string Name, MemberRole Role, BusinessType BusinessType);

/// <param name="PlatformAdmin">Whether the user may use the admin area (tenant-onboarding design O2).</param>
public sealed record SessionResponse(string UserId, bool PlatformAdmin, IReadOnlyList<SessionBusiness> Businesses);

/// <summary>
/// <c>GET /api/session</c> (tenant-onboarding design O2): who is signed in and which businesses they belong to. It needs a
/// valid token but no membership, so a person who has not joined a business yet gets an answer instead of 403.
/// </summary>
public static class SessionApi
{
    public const string Path = DashboardApi.Prefix + "/session";

    public static IEndpointRouteBuilder MapSessionApi(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(Path, async (HttpContext http, IMembershipStore memberships, ITenantRegistry registry, IPlatformAdminStore admins, CancellationToken cancellationToken) =>
        {
            var subject = http.User.FindFirst(TenantMembershipFilter.SubjectClaim)?.Value;
            if (string.IsNullOrWhiteSpace(subject))
            {
                return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "The token has no subject.");
            }

            IReadOnlyList<Membership> active;
            try
            {
                active = await memberships.ListActiveMembershipsAsync(subject, cancellationToken);
            }
            catch (ArgumentException)
            {
                return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "The token's subject is not a valid user id.");
            }

            var businesses = new List<SessionBusiness>();
            foreach (var membership in active)
            {
                var record = await registry.GetAsync(membership.TenantId, cancellationToken);
                businesses.Add(new SessionBusiness(membership.TenantId, record?.Name ?? membership.TenantId, membership.EffectiveRole, record?.BusinessType ?? BusinessType.HomeServices));
            }

            return Results.Ok(new SessionResponse(subject, await admins.IsAdminAsync(subject, cancellationToken), [.. businesses.OrderBy(b => b.Name, StringComparer.OrdinalIgnoreCase)]));
        })
            .RequireAuthorization()
            .WithTags("Dashboard")
            .WithName("GetSession")
            .WithSummary("The signed-in user and the businesses they are a member of, with their role in each.")
            .Produces<SessionResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        return endpoints;
    }
}
