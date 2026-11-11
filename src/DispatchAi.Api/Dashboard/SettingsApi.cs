using DispatchAi.Application.Profiles;

namespace DispatchAi.Api.Dashboard;

public sealed record SettingsSaveRequest(long Version, BusinessSettings Settings);

/// <summary>
/// The business's own settings (business-settings spec, design S2). The tenant comes from the membership, never from
/// the request; a save names the version it was based on and never overwrites a newer one.
/// </summary>
public static class SettingsApi
{
    public const string Path = DashboardApi.Prefix + "/settings";

    public static IEndpointRouteBuilder MapSettingsApi(this IEndpointRouteBuilder endpoints)
    {
        var settings = endpoints.MapGroup(Path)
            .RequireAuthorization()
            .AddEndpointFilter<TenantMembershipFilter>()
            .WithTags("Settings")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        settings.MapGet("", async (HttpContext http, BusinessSettingsService service, CancellationToken cancellationToken) =>
            await service.GetAsync(UserId(http), cancellationToken) is { } view ? Results.Ok(view) : NoProfile())
            .WithName("GetSettings")
            .WithSummary("The business's settings, their version and last change, and the greeting as callers hear it.")
            .Produces<SettingsView>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        settings.MapPut("", async (HttpContext http, SettingsSaveRequest request, BusinessSettingsService service, CancellationToken cancellationToken) =>
        {
            if (request.Settings is null)
            {
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "settings is required.");
            }

            return ToResult(await service.SaveAsync(request.Version, request.Settings, UserId(http), cancellationToken));
        })
            .WithName("SaveSettings")
            .RequireOwner()
            .WithSummary("Saves all settings at once, if they are valid and still at the version they were based on.")
            .WithDescription("400: errors by field, nothing saved. 409: saved by someone else since that version; the current settings are under `current`.")
            .Produces<SettingsView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return endpoints;
    }

    /// <summary>A save's answer, shared with the admin area's save of a business's settings.</summary>
    public static IResult ToResult(SettingsSaveResult result) => result switch
    {
        SettingsSaveResult.Saved saved => Results.Ok(saved.View),
        SettingsSaveResult.Invalid invalid => Results.ValidationProblem(
            invalid.Errors.GroupBy(e => e.Field).ToDictionary(g => g.Key, g => g.Select(e => e.Message).ToArray()),
            title: "Some settings are not valid. Nothing was saved."),
        SettingsSaveResult.Conflict conflict => Results.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: "Someone else saved these settings. Your changes were not saved.",
            extensions: new Dictionary<string, object?> { ["current"] = conflict.Current }),
        _ => NoProfile(),
    };

    private static string UserId(HttpContext http) => http.User.FindFirst(TenantMembershipFilter.SubjectClaim)!.Value;

    private static IResult NoProfile() =>
        Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "This business has no settings yet. Contact support to set it up.");
}
