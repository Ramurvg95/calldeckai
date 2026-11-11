using System.Security.Cryptography;
using System.Text;
using DispatchAi.Application.Calendar;
using DispatchAi.Application.Tenancy;

namespace DispatchAi.Api.Dashboard;

/// <summary>The calendar connection's status, as the dashboard shows it. Never carries a token (calendar spec).</summary>
public sealed record CalendarStatusResponse(bool Connected, string? Provider, string? CalendarId, string? CalendarName, CalendarStatus? Status, DateTimeOffset? ConnectedAtUtc);

public sealed record CalendarConnectResponse(Uri AuthorizationUrl);

public sealed record CalendarChoice(string CalendarId);

/// <summary>
/// Connecting the business's calendar (calendar design C5). Everything under <c>/api/calendar</c> needs a signed-in
/// member, except the provider's redirect back to <c>/api/calendar/callback</c>, which carries no sign-in: it finds its
/// tenant only through the one-time consent state issued to that member, never from any other request value.
/// </summary>
public static class CalendarApi
{
    public const string Path = DashboardApi.Prefix + "/calendar";
    public const string CallbackPath = Path + "/callback";

    /// <summary>Where the browser lands after the consent, in the dashboard.</summary>
    public const string DashboardPage = "/calendar";

    public static readonly TimeSpan ConsentLifetime = TimeSpan.FromMinutes(10);

    public static IEndpointRouteBuilder MapCalendarApi(this IEndpointRouteBuilder endpoints)
    {
        var calendar = endpoints.MapGroup(Path)
            .RequireAuthorization()
            .AddEndpointFilter<TenantMembershipFilter>()
            .WithTags("Calendar")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        calendar.MapGet("", async (ICalendarConnectionStore connections, CancellationToken cancellationToken) =>
            Results.Ok(await connections.GetAsync(cancellationToken) is { } c
                ? new CalendarStatusResponse(true, c.Provider, c.CalendarId, c.CalendarName, c.Status, c.ConnectedAtUtc)
                : new CalendarStatusResponse(false, null, null, null, null, null)))
            .WithName("GetCalendar")
            .WithSummary("Whether a calendar is connected, which one, and whether it needs reconnecting.")
            .Produces<CalendarStatusResponse>();

        calendar.MapPost("/connect", async (
            HttpContext http, ITenantContext tenant, ICalendarConsentStore consents, IEnumerable<ICalendarAuthorization> authorizations,
            TimeProvider clock, CancellationToken cancellationToken) =>
        {
            if (authorizations.LastOrDefault() is not { } authorization)
            {
                return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Calendar connection is not configured on this server.");
            }

            var state = RandomToken();
            var verifier = RandomToken();
            await consents.SaveAsync(new CalendarConsent(
                state, tenant.TenantId, http.User.FindFirst(TenantMembershipFilter.SubjectClaim)!.Value, authorization.Provider, verifier,
                clock.GetUtcNow() + ConsentLifetime), cancellationToken);
            return Results.Ok(new CalendarConnectResponse(authorization.AuthorizationUrl(state, Challenge(verifier))));
        })
            .WithName("ConnectCalendar")
            .RequireOwner()
            .WithSummary("Starts connecting a calendar: returns the provider's consent page to send the member to.")
            .Produces<CalendarConnectResponse>()
            .ProducesProblem(StatusCodes.Status409Conflict);

        calendar.MapGet("/calendars", async (ICalendarConnectionStore connections, IEnumerable<ICalendarProvider> providers, CancellationToken cancellationToken) =>
        {
            if (await connections.GetAsync(cancellationToken) is not { } connection || providers.FirstOrDefault(p => p.Name == connection.Provider) is not { } provider)
            {
                return Results.NotFound();
            }

            try
            {
                return Results.Ok(await provider.ListCalendarsAsync(connection, cancellationToken));
            }
            catch (Exception exception) when (exception is CalendarUnavailableException or CalendarAccessLostException)
            {
                return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "The calendar could not be reached.");
            }
        })
            .WithName("ListCalendars")
            .WithSummary("The connected account's calendars, to choose which one the business uses.")
            .Produces<IReadOnlyList<CalendarInfo>>()
            .Produces(StatusCodes.Status404NotFound);

        calendar.MapPut("", async (CalendarChoice choice, ICalendarConnectionStore connections, IEnumerable<ICalendarProvider> providers, CancellationToken cancellationToken) =>
        {
            if (await connections.GetAsync(cancellationToken) is not { } connection || providers.FirstOrDefault(p => p.Name == connection.Provider) is not { } provider)
            {
                return Results.NotFound();
            }

            IReadOnlyList<CalendarInfo> available;
            try
            {
                available = await provider.ListCalendarsAsync(connection, cancellationToken);
            }
            catch (Exception exception) when (exception is CalendarUnavailableException or CalendarAccessLostException)
            {
                return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "The calendar could not be reached.");
            }

            if (available.FirstOrDefault(c => c.Id == choice.CalendarId) is not { } chosen)
            {
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "That calendar is not one of the connected account's calendars.");
            }

            var updated = connection with { CalendarId = chosen.Id, CalendarName = chosen.Name };
            await connections.SaveAsync(updated, cancellationToken);
            return Results.Ok(new CalendarStatusResponse(true, updated.Provider, updated.CalendarId, updated.CalendarName, updated.Status, updated.ConnectedAtUtc));
        })
            .WithName("ChooseCalendar")
            .RequireOwner()
            .WithSummary("Chooses which of the connected account's calendars the business uses.")
            .Produces<CalendarStatusResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest);

        calendar.MapDelete("", async (ICalendarConnectionStore connections, IEnumerable<ICalendarAuthorization> authorizations, CancellationToken cancellationToken) =>
        {
            if (await connections.GetAsync(cancellationToken) is { } connection)
            {
                if (authorizations.FirstOrDefault(a => a.Provider == connection.Provider) is { } authorization)
                {
                    await authorization.RevokeAsync(connection.RefreshToken, cancellationToken);
                }

                await connections.DeleteAsync(cancellationToken);
            }

            return Results.NoContent();
        })
            .WithName("DisconnectCalendar")
            .RequireOwner()
            .WithSummary("Disconnects the calendar: revokes access at the provider where possible and deletes the stored credentials.")
            .Produces(StatusCodes.Status204NoContent);

        endpoints.MapGet(CallbackPath, CallbackAsync)
            .AllowAnonymous()
            .WithTags("Calendar")
            .WithName("CalendarCallback")
            .WithSummary("The provider's redirect after consent. Redirects to the dashboard's calendar page.");

        return endpoints;
    }

    /// <summary>
    /// Consumes the consent once, exchanges the code, and stores the connection for the consent's tenant. Every outcome
    /// is a redirect to the dashboard; nothing about the failure (or any token) is put in the URL beyond a short reason.
    /// </summary>
    private static async Task<IResult> CallbackAsync(
        string? code, string? state, string? error, ICalendarConsentStore consents, IEnumerable<ICalendarAuthorization> authorizations,
        IEnumerable<ICalendarProvider> providers, ITenantContext tenant, ICalendarConnectionStore connections, TimeProvider clock,
        ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        var logger = loggers.CreateLogger(typeof(CalendarApi));
        var consent = state is null ? null : await consents.TakeAsync(state, cancellationToken);
        if (consent is null || consent.ExpiresAtUtc <= clock.GetUtcNow())
        {
            logger.LogWarning("Calendar consent redirect with an unknown, used or expired state; nothing connected.");
            return Results.Redirect(DashboardPage + "?result=expired");
        }

        if (error is not null || string.IsNullOrEmpty(code))
        {
            logger.LogInformation("Calendar consent for tenant {TenantId} was not given.", consent.TenantId);
            return Results.Redirect(DashboardPage + "?result=declined");
        }

        if (authorizations.FirstOrDefault(a => a.Provider == consent.Provider) is not { } authorization)
        {
            return Results.Redirect(DashboardPage + "?result=failed");
        }

        string refreshToken;
        try
        {
            refreshToken = await authorization.ExchangeCodeAsync(code, consent.CodeVerifier, cancellationToken);
        }
        catch (Exception exception) when (exception is CalendarUnavailableException or CalendarAccessLostException)
        {
            logger.LogWarning("Calendar consent for tenant {TenantId} could not be completed ({ExceptionType}).", consent.TenantId, exception.GetType().Name);
            return Results.Redirect(DashboardPage + "?result=failed");
        }

        // The tenant comes only from the consent issued to the signed-in member.
        tenant.Set(consent.TenantId);
        var connection = new CalendarConnection(consent.Provider, "primary", null, CalendarStatus.Connected, refreshToken, clock.GetUtcNow());
        if (providers.FirstOrDefault(p => p.Name == consent.Provider) is { } provider)
        {
            try
            {
                // The primary calendar's real id, so later requests never depend on the "primary" alias.
                if ((await provider.ListCalendarsAsync(connection, cancellationToken)).FirstOrDefault(c => c.Primary) is { } primary)
                {
                    connection = connection with { CalendarId = primary.Id, CalendarName = primary.Name };
                }
            }
            catch (Exception exception) when (exception is CalendarUnavailableException or CalendarAccessLostException)
            {
                // Keep the alias; the member can choose a calendar in the dashboard later.
            }
        }

        await connections.SaveAsync(connection, cancellationToken);
        logger.LogInformation("Calendar connected for tenant {TenantId} ({Provider}).", consent.TenantId, consent.Provider);
        return Results.Redirect(DashboardPage + "?result=connected");
    }

    /// <summary>32 random bytes, base64url: the state and the PKCE verifier.</summary>
    private static string RandomToken() => Base64Url(RandomNumberGenerator.GetBytes(32));

    /// <summary>The PKCE S256 challenge for a verifier (RFC 7636).</summary>
    public static string Challenge(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
