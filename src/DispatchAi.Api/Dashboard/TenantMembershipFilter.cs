using DispatchAi.Application.Tenancy;

namespace DispatchAi.Api.Dashboard;

/// <summary>
/// Binds every dashboard request to exactly one tenant from the signed-in user's memberships (design D12, tenancy spec).
/// The tenant never comes from the request itself: a <c>tenantId</c> in the query string or body is ignored, and
/// <see cref="TenantHeader"/> only chooses among tenants the user is already a member of.
/// </summary>
public sealed class TenantMembershipFilter(IMembershipStore memberships, ITenantContext tenant, MemberContext member, ILogger<TenantMembershipFilter> logger)
    : IEndpointFilter
{
    /// <summary>Selects the tenant for a user who belongs to several. Checked against their memberships.</summary>
    public const string TenantHeader = "X-Tenant-Id";

    /// <summary>The JWT claim identifying the user; inbound claim mapping is off, so it stays <c>sub</c>.</summary>
    public const string SubjectClaim = "sub";

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var subject = http.User.FindFirst(SubjectClaim)?.Value;
        if (string.IsNullOrWhiteSpace(subject))
        {
            // Authenticated but anonymous token: there is no user to look up.
            return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "The token has no subject.");
        }

        IReadOnlyList<Membership> active;
        try
        {
            active = await memberships.ListActiveMembershipsAsync(subject, http.RequestAborted);
        }
        catch (ArgumentException)
        {
            return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "The token's subject is not a valid user id.");
        }

        var tenants = active.Select(m => m.TenantId).ToList();
        var requested = http.Request.Headers[TenantHeader].ToString();
        var chosen = tenants switch
        {
            [] => null,
            [var only] when requested.Length == 0 || requested == only => only,
            _ when requested.Length > 0 && tenants.Contains(requested) => requested,
            _ => null,
        };

        if (chosen is null)
        {
            logger.LogWarning(
                "Dashboard request refused: user has {MembershipCount} active membership(s); {Header} {Selector}.",
                tenants.Count, TenantHeader, requested.Length == 0 ? "not sent" : "does not match a membership");
            return Results.Problem(
                statusCode: StatusCodes.Status403Forbidden,
                title: tenants.Count == 0
                    ? "You are not a member of any business."
                    : $"Choose one of your businesses with the {TenantHeader} header.");
        }

        tenant.Set(chosen);
        var membership = active.First(m => m.TenantId == chosen);
        if (membership.Role is null)
        {
            // Made before roles (tenant-onboarding design O1): an owner; its missing items are written once.
            await memberships.CompleteLegacyMembershipAsync(subject, http.RequestAborted);
        }

        member.Set(membership.EffectiveRole);
        return await next(context);
    }
}
