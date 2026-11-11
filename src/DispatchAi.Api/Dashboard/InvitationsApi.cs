using System.Threading.RateLimiting;
using DispatchAi.Application.Tenancy;

namespace DispatchAi.Api.Dashboard;

public sealed record AcceptInvitationRequest(string? Code);

public sealed record AcceptedInvitation(string TenantId);

/// <summary>
/// Joining a business by invitation (tenant-onboarding design O4) under <c>/api/invitations</c>. Needs a valid token but
/// no membership: the person is not a member until they accept. Every unusable code gets the same answer, and the
/// endpoints are rate limited per user, so codes cannot be probed.
/// </summary>
public static class InvitationsApi
{
    public const string Path = DashboardApi.Prefix + "/invitations";
    public const string RateLimitPolicy = "invitations";
    public const int RequestsPerMinute = 10;

    public const string NotUsableMessage = "This invitation link is not valid. It may have been used, revoked or expired. Ask for a new one.";

    /// <summary>The policy: <see cref="RequestsPerMinute"/> a minute for each signed-in user.</summary>
    public static RateLimitPartition<string> Partition(HttpContext http) => RateLimitPartition.GetFixedWindowLimiter(
        "user:" + (http.User.FindFirst(TenantMembershipFilter.SubjectClaim)?.Value ?? "anonymous"),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = RequestsPerMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });

    public static IEndpointRouteBuilder MapInvitationsApi(this IEndpointRouteBuilder endpoints)
    {
        var invitations = endpoints.MapGroup(Path)
            .RequireAuthorization()
            .RequireRateLimiting(RateLimitPolicy)
            .WithTags("Invitations")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        invitations.MapGet("/preview", async (string? code, InvitationService service, CancellationToken cancellationToken) =>
            await service.PreviewAsync(code, cancellationToken) is { } preview
                ? Results.Ok(preview)
                : Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: NotUsableMessage))
            .WithName("PreviewInvitation")
            .WithSummary("What an invitation is for: the business, the role and when it expires.")
            .Produces<InvitationPreview>()
            .ProducesProblem(StatusCodes.Status400BadRequest);

        invitations.MapPost("/accept", async (AcceptInvitationRequest request, HttpContext http, InvitationService service, CancellationToken cancellationToken) =>
        {
            var user = http.User;
            var subject = user.FindFirst(TenantMembershipFilter.SubjectClaim)?.Value;
            if (string.IsNullOrWhiteSpace(subject) || subject.Contains('#') || subject.Length > 256)
            {
                return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "The token has no valid subject.");
            }

            var verified = string.Equals(user.FindFirst("email_verified")?.Value, "true", StringComparison.OrdinalIgnoreCase);
            return await service.AcceptAsync(request.Code, subject, user.FindFirst("email")?.Value, verified, cancellationToken) switch
            {
                AcceptResult.Accepted accepted => Results.Ok(new AcceptedInvitation(accepted.TenantId)),
                AcceptResult.WrongAccount wrong => Results.Problem(statusCode: StatusCodes.Status400BadRequest,
                    title: $"This invitation is for another address. Sign in with {wrong.MaskedEmail} to accept it."),
                _ => Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: NotUsableMessage),
            };
        })
            .WithName("AcceptInvitation")
            .WithSummary("Makes the signed-in user a member of the invitation's business, with its role.")
            .Produces<AcceptedInvitation>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        return endpoints;
    }
}
