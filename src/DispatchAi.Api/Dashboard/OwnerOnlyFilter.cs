using DispatchAi.Application.Tenancy;

namespace DispatchAi.Api.Dashboard;

/// <summary>
/// Refuses staff (business-team spec: only owners change settings, the calendar and the team). Runs after
/// <see cref="TenantMembershipFilter"/>, which sets the member's role.
/// </summary>
public sealed class OwnerOnlyFilter(IMemberContext member) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next) =>
        member.Role == MemberRole.Owner
            ? await next(context)
            : Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Only an owner of this business can do this.");
}

public static class OwnerOnlyExtensions
{
    public static RouteHandlerBuilder RequireOwner(this RouteHandlerBuilder builder) =>
        builder.AddEndpointFilter<OwnerOnlyFilter>().ProducesProblem(StatusCodes.Status403Forbidden);
}
