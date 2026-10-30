using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DispatchAi.Infrastructure.Telephony.Vapi;
using Microsoft.Extensions.Options;

namespace DispatchAi.Api.Webhooks;

/// <summary>
/// <c>POST /webhooks/vapi</c>, the single Vapi webhook (ADR 0002, ADR 0005). In order: authenticate (before the body
/// is read), enforce the body limit, parse JSON, then route by <c>message.type</c> (<see cref="VapiMessageRouter"/>).
/// </summary>
public static class VapiWebhookEndpoint
{
    public const string Path = "/webhooks/vapi";
    public const string RateLimitPolicy = "vapi-webhook";

    public static IEndpointRouteBuilder MapVapiWebhook(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost(Path, HandleAsync).RequireRateLimiting(RateLimitPolicy);
        return endpoints;
    }

    private static async Task<IResult> HandleAsync(
        HttpContext http, IOptions<VapiWebhookOptions> options, VapiMessageRouter router, IHostEnvironment environment, ILoggerFactory loggers)
    {
        var settings = options.Value;
        var logger = loggers.CreateLogger(typeof(VapiWebhookEndpoint));

        var presented = http.Request.Headers[VapiWebhookOptions.SecretHeaderName].ToString();
        if (!IsAuthenticated(presented, settings, out var reason))
        {
            // Never log the presented value, only why it was refused. In Development, also say what shape it had, so a
            // misconfigured credential (a "Bearer " prefix, stray whitespace) can be fixed without revealing the secret.
            if (environment.IsDevelopment() && presented.Length > 0)
            {
                var at = string.IsNullOrEmpty(settings.WebhookSecret) ? -1 : presented.IndexOf(settings.WebhookSecret, StringComparison.Ordinal);
                logger.LogWarning(
                    "Rejected Vapi webhook request: {Reason}. Presented value: {Length} characters (configured: {Expected}); "
                        + "starts with 'Bearer ': {Bearer}; surrounding whitespace: {Whitespace}; would match without those: {Fixable}; "
                        + "contains the configured secret: {Contains} (at {Position}); looks like a JWT: {Jwt}; contains ':' {Colon}, '=' {EqualsSign}, quotes {Quotes}.",
                    reason, presented.Length, settings.WebhookSecret?.Length ?? 0,
                    presented.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase), presented != presented.Trim(),
                    IsAuthenticated(StripBearer(presented.Trim()), settings, out _),
                    at >= 0, at, presented.Split('.').Length == 3, presented.Contains(':'), presented.Contains('='),
                    presented.Contains('"') || presented.Contains('\''));
            }
            else
            {
                logger.LogWarning("Rejected Vapi webhook request: {Reason}.", reason);
            }

            return Results.Unauthorized();
        }

        if (http.Request.ContentLength > settings.MaxBodyBytes)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        var body = await ReadAtMostAsync(http.Request.Body, settings.MaxBodyBytes, http.RequestAborted);
        if (body is null)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            return Results.BadRequest();
        }

        using var parsed = document;
        if (parsed.RootElement.ValueKind != JsonValueKind.Object)
        {
            return Results.BadRequest();
        }

        VapiMessage message;
        try
        {
            message = VapiMessageParser.Parse(parsed.RootElement);
        }
        catch (VapiMessageFormatException exception)
        {
            logger.LogWarning("Rejected Vapi webhook request: {Reason}", exception.Message);
            return Results.BadRequest();
        }

        return await router.RouteAsync(message, http.RequestAborted);
    }

    private static string StripBearer(string value) =>
        value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? value["Bearer ".Length..].Trim() : value;

    /// <summary>
    /// True if the header matches the current or the previous secret. Both sides are hashed first, so the comparison
    /// takes the same time whatever the presented value's content or length.
    /// </summary>
    public static bool IsAuthenticated(string? presented, VapiWebhookOptions settings, out string reason)
    {
        var secrets = new[] { settings.WebhookSecret, settings.PreviousWebhookSecret }.Where(s => !string.IsNullOrEmpty(s)).ToList();
        if (secrets.Count == 0)
        {
            reason = "no webhook secret is configured";
            return false;
        }

        if (string.IsNullOrEmpty(presented))
        {
            reason = "the credential header is missing";
            return false;
        }

        var presentedHash = SHA256.HashData(Encoding.UTF8.GetBytes(presented));
        var matched = false;
        foreach (var secret in secrets)
        {
            // No early exit: every configured secret is compared.
            matched |= CryptographicOperations.FixedTimeEquals(presentedHash, SHA256.HashData(Encoding.UTF8.GetBytes(secret!)));
        }

        reason = matched ? "" : "the credential does not match";
        return matched;
    }

    /// <summary>The body, or null if it is longer than <paramref name="limit"/> (including chunked bodies with no length).</summary>
    private static async Task<byte[]?> ReadAtMostAsync(Stream body, int limit, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > limit)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }
}
