using DispatchAi.Api.Dashboard;
using DispatchAi.Application.Tenancy;

namespace DispatchAi.Api.Admin;

/// <summary>
/// Lets only platform admins through (tenant-onboarding spec "Only platform admins can use the admin area"). Checked on
/// every request with a consistent read, so a revoked admin is refused at once. Memberships play no part.
/// </summary>
public sealed class AdminOnlyFilter(IPlatformAdminStore admins, ILogger<AdminOnlyFilter> logger) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var subject = http.User.FindFirst(TenantMembershipFilter.SubjectClaim)?.Value;
        bool admin;
        try
        {
            admin = !string.IsNullOrWhiteSpace(subject) && await admins.IsAdminAsync(subject, http.RequestAborted);
        }
        catch (ArgumentException)
        {
            admin = false;
        }

        if (!admin)
        {
            logger.LogWarning("Admin request refused: {Method} {Path} by a user who is not a platform admin.", http.Request.Method, http.Request.Path);
            return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "This needs a platform admin.");
        }

        return await next(context);
    }
}
