using System.Text.RegularExpressions;
using DispatchAi.Api.Dashboard;
using DispatchAi.Application.Profiles;
using DispatchAi.Application.Telephony;
using DispatchAi.Application.Tenancy;
using DispatchAi.Domain.Profiles;
using DispatchAi.Domain.Telephony;
using DispatchAi.Domain.Validation;

namespace DispatchAi.Api.Admin;

public sealed record AdminBusiness(string TenantId, string Name, DateTimeOffset? CreatedAtUtc, int Owners, string? PhoneNumber, BusinessType Type);

/// <param name="Type">Home services when absent. Fixed once created (business-types).</param>
public sealed record CreateBusinessRequest(string? Id, string? Name, string? TimeZone, IReadOnlyList<string>? Trades, BusinessType? Type = null);

public sealed record AssignPhoneNumberRequest(string? E164, string? ProviderNumberId);

/// <summary>
/// The platform admin area's API under <c>/api/admin</c> (tenant-onboarding design O3): JWT, then <see cref="AdminOnlyFilter"/>.
/// It reaches a business only through the business id in its own routes, which sets the request's tenant context
/// here and nowhere else; the admin never becomes a member. Every change is audited by name, never by value.
/// </summary>
public static partial class AdminApi
{
    public const string Prefix = DashboardApi.Prefix + "/admin";

    /// <summary>Ids of new businesses: lowercase words joined by hyphens, as they appear in logs and keys.</summary>
    [GeneratedRegex("^[a-z0-9](?:[a-z0-9-]{1,38})[a-z0-9]$")]
    private static partial Regex NewIdPattern();

    public static RouteGroupBuilder MapAdminApi(this IEndpointRouteBuilder endpoints)
    {
        var admin = endpoints.MapGroup(Prefix)
            .RequireAuthorization()
            .AddEndpointFilter<AdminOnlyFilter>()
            .WithTags("Admin")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        admin.MapGet("/businesses", async (ITenantRegistry registry, CancellationToken cancellationToken) =>
            Results.Ok((await registry.ListAsync(cancellationToken)).Select(Business)))
            .WithName("AdminListBusinesses")
            .WithSummary("Every business on the platform, by name.")
            .Produces<IEnumerable<AdminBusiness>>();

        admin.MapPost("/businesses", CreateAsync)
            .WithName("AdminCreateBusiness")
            .WithSummary("Creates a business of a type (home services by default) with default settings: Mon–Fri 08:00–17:00 and a greeting with its name.")
            .Produces<AdminBusiness>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status409Conflict);

        admin.MapGet("/businesses/{id}/settings", async (string id, HttpContext http, ITenantRegistry registry, ITenantContext tenant,
            BusinessSettingsService settings, CancellationToken cancellationToken) =>
        {
            if (await ForBusinessAsync(id, registry, tenant, cancellationToken) is { } notFound)
            {
                return notFound;
            }

            return await settings.GetAsync(PlatformUser(http), cancellationToken) is { } view ? Results.Ok(view) : NoBusiness();
        })
            .WithName("AdminGetSettings")
            .WithSummary("A business's settings, as its Settings page shows them.")
            .Produces<SettingsView>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        admin.MapPut("/businesses/{id}/settings", async (string id, SettingsSaveRequest request, HttpContext http, ITenantRegistry registry,
            ITenantContext tenant, BusinessSettingsService settings, ILogger<AdminAudit> audit, CancellationToken cancellationToken) =>
        {
            if (request.Settings is null)
            {
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "settings is required.");
            }

            if (await ForBusinessAsync(id, registry, tenant, cancellationToken) is { } notFound)
            {
                return notFound;
            }

            var result = await settings.SaveAsync(request.Version, request.Settings, PlatformUser(http), cancellationToken);
            if (result is SettingsSaveResult.Saved saved)
            {
                AdminAudit.Log(audit, AdminId(http), "settings saved", id, "changed " + string.Join(", ", saved.ChangedFields));
            }

            return SettingsApi.ToResult(result);
        })
            .WithName("AdminSaveSettings")
            .WithSummary("Saves a business's settings as the platform: validated, and never over a newer version.")
            .Produces<SettingsView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status404NotFound);

        admin.MapPut("/businesses/{id}/phone-number", async (string id, AssignPhoneNumberRequest request, HttpContext http, ITenantRegistry registry,
            ITenantContext tenant, PhoneNumberService phoneNumbers, ILogger<AdminAudit> audit, CancellationToken cancellationToken) =>
        {
            if (await ForBusinessAsync(id, registry, tenant, cancellationToken) is { } notFound)
            {
                return notFound;
            }

            var assignment = new PhoneNumberAssignment(request.E164?.Trim() ?? "", "vapi", request.ProviderNumberId?.Trim() ?? "");
            try
            {
                await phoneNumbers.AssignAsync(assignment, cancellationToken);
            }
            catch (ValidationFailedException ex)
            {
                return Invalid(ex.Errors);
            }
            catch (PhoneNumberConflictException)
            {
                return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "That number is already assigned to another business.");
            }

            await registry.SetPhoneNumberAsync(id, assignment.E164, cancellationToken);
            AdminAudit.Log(audit, AdminId(http), "phone number assigned", id, "");
            return Results.Ok(Business((await registry.GetAsync(id, cancellationToken))!));
        })
            .WithName("AdminAssignPhoneNumber")
            .WithSummary("Routes a Vapi number's calls to the business: its E.164 number and the Vapi phone number id.")
            .Produces<AdminBusiness>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status404NotFound);

        admin.MapGet("/businesses/{id}/team", async (string id, ITenantRegistry registry, ITenantContext tenant, IMembershipStore memberships,
            InvitationService invitations, CancellationToken cancellationToken) =>
            await ForBusinessAsync(id, registry, tenant, cancellationToken) ?? Results.Ok(await TeamApi.TeamAsync(null, memberships, invitations, cancellationToken)))
            .WithName("AdminGetTeam")
            .WithSummary("A business's members and invitations.")
            .Produces<TeamResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        admin.MapPost("/businesses/{id}/invitations", async (string id, InviteRequest request, HttpContext http, ITenantRegistry registry, ITenantContext tenant,
            InvitationService invitations, ILogger<AdminAudit> audit, CancellationToken cancellationToken) =>
        {
            if (await ForBusinessAsync(id, registry, tenant, cancellationToken) is { } notFound)
            {
                return notFound;
            }

            var role = request.Role ?? MemberRole.Owner;
            var result = await invitations.CreateAsync(request.Email, role, PlatformUser(http), cancellationToken);
            if (result is InvitationResult.Sent)
            {
                AdminAudit.Log(audit, AdminId(http), "invite created", id, $"role {RoleName(role)}");
            }

            return TeamApi.ToResult(result, created: true);
        })
            .WithName("AdminInvite")
            .WithSummary("Invites an address to the business (owner by default) and emails the join link. The response holds the link, this once.")
            .Produces<SentInvitation>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status404NotFound);

        admin.MapPost("/businesses/{id}/invitations/{inviteId}/resend", async (string id, string inviteId, HttpContext http, ITenantRegistry registry,
            ITenantContext tenant, InvitationService invitations, ILogger<AdminAudit> audit, CancellationToken cancellationToken) =>
        {
            if (await ForBusinessAsync(id, registry, tenant, cancellationToken) is { } notFound)
            {
                return notFound;
            }

            var result = await invitations.ResendAsync(inviteId, PlatformUser(http), cancellationToken);
            if (result is InvitationResult.Sent)
            {
                AdminAudit.Log(audit, AdminId(http), "invite resent", id, $"invitation {inviteId}");
            }

            return TeamApi.ToResult(result, created: false);
        })
            .WithName("AdminResendInvitation")
            .WithSummary("Sends a new link for a pending invitation; the old link stops working.")
            .Produces<SentInvitation>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        admin.MapDelete("/businesses/{id}/invitations/{inviteId}", async (string id, string inviteId, HttpContext http, ITenantRegistry registry,
            ITenantContext tenant, InvitationService invitations, ILogger<AdminAudit> audit, CancellationToken cancellationToken) =>
        {
            if (await ForBusinessAsync(id, registry, tenant, cancellationToken) is { } notFound)
            {
                return notFound;
            }

            var result = await invitations.RevokeAsync(inviteId, PlatformUser(http), cancellationToken);
            if (result is InvitationResult.Sent)
            {
                AdminAudit.Log(audit, AdminId(http), "invite revoked", id, $"invitation {inviteId}");
            }

            return TeamApi.RevokeResult(result);
        })
            .WithName("AdminRevokeInvitation")
            .WithSummary("Revokes a pending invitation: its link stops working.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        return admin;
    }

    private static string RoleName(MemberRole role) => role == MemberRole.Owner ? "owner" : "staff";

    private static async Task<IResult> CreateAsync(CreateBusinessRequest request, HttpContext http, ITenantRegistry registry, ITenantContext tenant,
        IBusinessProfileStore profiles, ITradeCatalog trades, ProfileLimits limits, ILogger<AdminAudit> audit, CancellationToken cancellationToken)
    {
        var id = request.Id?.Trim() ?? "";
        var name = request.Name?.Trim() ?? "";
        var errors = new List<ValidationError>();
        if (!NewIdPattern().IsMatch(id))
        {
            errors.Add(new("id", "Use 3–40 lowercase letters, digits and hyphens, for example rapid-plumbing."));
        }

        var profile = new BusinessProfile(
            name,
            request.TimeZone?.Trim() ?? "",
            [.. new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday }.Select(d => new BusinessHours(d, new(8, 0), new(17, 0)))],
            "",
            [],
            $"Thanks for calling {name}. How can I help?",
            "",
            "",
            [.. (request.Trades ?? []).Select(t => t.Trim())])
        {
            BusinessType = request.Type ?? BusinessType.HomeServices,
        };

        // The request's names: "name" and "trades" are the profile's businessName and enabledTrades.
        errors.AddRange(BusinessProfileValidator.Validate(profile, trades.KnownTrades, limits)
            .Select(e => e.Field switch
            {
                "businessName" => e with { Field = "name" },
                "enabledTrades" => e with { Field = "trades" },
                "greeting" => e with { Field = "name" }, // the default greeting holds the name: too long a name
                _ => e,
            }));
        if (errors.Count > 0)
        {
            return Invalid(errors);
        }

        try
        {
            await registry.CreateAsync(id, name, profile.BusinessType, AdminId(http), cancellationToken);
        }
        catch (TenantExistsException)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: $"A business with the id '{id}' already exists.");
        }

        tenant.Set(id);
        await profiles.SaveAsync(profile, cancellationToken);
        AdminAudit.Log(audit, AdminId(http), "business created", id, $"type {(profile.BusinessType == BusinessType.Restaurant ? "restaurant" : "home_services")}");
        return Results.Created($"{Prefix}/businesses/{id}", Business((await registry.GetAsync(id, cancellationToken))!));
    }

    /// <summary>Binds the request to a registered business, or answers 404. The only place an admin request gets a tenant.</summary>
    private static async Task<IResult?> ForBusinessAsync(string id, ITenantRegistry registry, ITenantContext tenant, CancellationToken cancellationToken)
    {
        if (!TenantContext.IsValidTenantId(id) || await registry.GetAsync(id, cancellationToken) is not { Name: not null })
        {
            return NoBusiness();
        }

        tenant.Set(id);
        return null;
    }

    private static AdminBusiness Business(TenantRecord r) => new(r.TenantId, r.Name ?? r.TenantId, r.CreatedAtUtc, r.OwnerCount, r.PhoneNumber, r.BusinessType);

    private static string AdminId(HttpContext http) => http.User.FindFirst(TenantMembershipFilter.SubjectClaim)!.Value;

    private static string PlatformUser(HttpContext http) => BusinessSettingsService.PlatformUserPrefix + AdminId(http);

    private static IResult NoBusiness() => Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "There is no such business.");

    private static IResult Invalid(IEnumerable<ValidationError> errors) => Results.ValidationProblem(
        errors.GroupBy(e => e.Field).ToDictionary(g => g.Key, g => g.Select(e => e.Message).ToArray()),
        title: "Some values are not valid. Nothing was saved.");
}

/// <summary>The admin audit log (tenant-onboarding spec "Admin actions are audited"): who, what, which business; never values.</summary>
public sealed partial class AdminAudit
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Admin {AdminId} {Action} for business {TenantId}{Details}")]
    private static partial void Write(ILogger logger, string adminId, string action, string tenantId, string details);

    public static void Log(ILogger logger, string adminId, string action, string tenantId, string details) =>
        Write(logger, adminId, action, tenantId, details.Length > 0 ? ": " + details : "");
}
