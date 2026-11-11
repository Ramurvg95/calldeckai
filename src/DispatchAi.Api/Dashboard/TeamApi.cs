using DispatchAi.Application.Tenancy;

namespace DispatchAi.Api.Dashboard;

public sealed record InviteRequest(string? Email, MemberRole? Role);

/// <param name="You">Whether this member is the signed-in user.</param>
public sealed record TeamMember(string UserId, string? Email, MemberRole Role, DateTimeOffset? JoinedAtUtc, bool You);

public sealed record TeamResponse(IReadOnlyList<TeamMember> Members, IReadOnlyList<InvitationView> Invitations);

/// <summary>
/// A business's team (business-team spec, tenant-onboarding design O5) under <c>/api/team</c>: every member can see
/// it; only owners change it. The business is always the signed-in member's own, from the membership filter.
/// </summary>
public static class TeamApi
{
    public const string Path = DashboardApi.Prefix + "/team";

    public static IEndpointRouteBuilder MapTeamApi(this IEndpointRouteBuilder endpoints)
    {
        var team = endpoints.MapGroup(Path)
            .RequireAuthorization()
            .AddEndpointFilter<TenantMembershipFilter>()
            .WithTags("Team")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        team.MapGet("", async (HttpContext http, IMembershipStore memberships, InvitationService invitations, CancellationToken cancellationToken) =>
            Results.Ok(await TeamAsync(UserId(http), memberships, invitations, cancellationToken)))
            .WithName("GetTeam")
            .WithSummary("The business's members and its invitations.")
            .Produces<TeamResponse>();

        team.MapPost("/invitations", async (InviteRequest request, HttpContext http, InvitationService invitations, CancellationToken cancellationToken) =>
            ToResult(await invitations.CreateAsync(request.Email, request.Role ?? MemberRole.Staff, UserId(http), cancellationToken), created: true))
            .WithName("InviteToTeam")
            .WithSummary("Invites an address to the business and emails the join link. The response holds the link, this once.")
            .RequireOwner()
            .Produces<SentInvitation>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status409Conflict);

        team.MapPost("/invitations/{inviteId}/resend", async (string inviteId, HttpContext http, InvitationService invitations, CancellationToken cancellationToken) =>
            ToResult(await invitations.ResendAsync(inviteId, UserId(http), cancellationToken), created: false))
            .WithName("ResendTeamInvitation")
            .WithSummary("Sends a new link for a pending invitation; the old link stops working.")
            .RequireOwner()
            .Produces<SentInvitation>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        team.MapDelete("/invitations/{inviteId}", async (string inviteId, HttpContext http, InvitationService invitations, CancellationToken cancellationToken) =>
            RevokeResult(await invitations.RevokeAsync(inviteId, UserId(http), cancellationToken)))
            .WithName("RevokeTeamInvitation")
            .WithSummary("Revokes a pending invitation: its link stops working.")
            .RequireOwner()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        team.MapDelete("/members/{userId}", async (string userId, HttpContext http, IMembershipStore memberships, ITenantContext tenant,
            ILogger<TeamAudit> audit, CancellationToken cancellationToken) =>
        {
            MemberRemoval removal;
            try
            {
                removal = await memberships.RemoveMemberAsync(userId, cancellationToken);
            }
            catch (ArgumentException)
            {
                removal = MemberRemoval.NotFound; // not a valid user id: cannot be a member
            }

            switch (removal)
            {
                case MemberRemoval.Removed:
                    TeamAudit.MemberRemoved(audit, tenant.TenantId, userId, UserId(http));
                    return Results.NoContent();
                case MemberRemoval.LastOwner:
                    return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "A business needs at least one owner. Make someone else an owner first.");
                default:
                    return Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "That person is not a member of this business.");
            }
        })
            .WithName("RemoveTeamMember")
            .WithSummary("Removes a member: they lose access on their next request. The last owner cannot be removed.")
            .RequireOwner()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        return endpoints;
    }

    /// <summary>The team of the request's business, shared with the admin area.</summary>
    public static async Task<TeamResponse> TeamAsync(string? viewer, IMembershipStore memberships, InvitationService invitations, CancellationToken cancellationToken)
    {
        var members = (await memberships.ListMembersAsync(cancellationToken))
            .OrderBy(m => m.Role)
            .ThenBy(m => m.JoinedAtUtc)
            .Select(m => new TeamMember(m.UserSub, m.Email, m.Role, m.JoinedAtUtc, m.UserSub == viewer))
            .ToList();
        return new TeamResponse(members, await invitations.ListAsync(cancellationToken));
    }

    /// <summary>The answer for a create or re-send, shared with the admin area.</summary>
    public static IResult ToResult(InvitationResult result, bool created) => result switch
    {
        InvitationResult.Sent sent when created => Results.Created((string?)null, sent.Invitation),
        InvitationResult.Sent sent => Results.Ok(sent.Invitation),
        InvitationResult.Invalid invalid => Results.ValidationProblem(
            invalid.Errors.GroupBy(e => e.Field).ToDictionary(g => g.Key, g => g.Select(e => e.Message).ToArray()),
            title: "Some values are not valid. Nothing was sent."),
        InvitationResult.AlreadyInvited => Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "That address already has a pending invitation. Re-send it instead."),
        InvitationResult.NotPending => Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "That invitation was already accepted or revoked."),
        _ => Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "There is no such invitation."),
    };

    public static IResult RevokeResult(InvitationResult result) => result is InvitationResult.Sent ? Results.NoContent() : ToResult(result, created: false);

    private static string UserId(HttpContext http) => http.User.FindFirst(TenantMembershipFilter.SubjectClaim)!.Value;
}

/// <summary>Team changes, logged by id only (business-team spec).</summary>
public sealed partial class TeamAudit
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Member {UserId} removed from business {TenantId} by {RemovedBy}")]
    private static partial void LogRemoved(ILogger logger, string userId, string tenantId, string removedBy);

    public static void MemberRemoved(ILogger logger, string tenantId, string userId, string removedBy) => LogRemoved(logger, userId, tenantId, removedBy);
}
