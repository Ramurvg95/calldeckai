using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace DispatchAi.Api.Webhooks;

/// <summary>
/// <c>POST /webhooks/vapi</c>, the single Vapi webhook (ADR 0002, ADR 0005). In order: authenticate (before the body
/// is read), enforce the body limit, parse JSON. Routing by message type is added in task 6.5; until then an accepted
/// message is acknowledged with <c>{}</c>.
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

    private static async Task<IResult> HandleAsync(HttpContext http, IOptions<VapiWebhookOptions> options, ILoggerFactory loggers)
    {
        var settings = options.Value;
        var logger = loggers.CreateLogger(typeof(VapiWebhookEndpoint));

        if (!IsAuthenticated(http.Request.Headers[VapiWebhookOptions.SecretHeaderName], settings, out var reason))
        {
            // Never log the presented value, only why it was refused.
            logger.LogWarning("Rejected Vapi webhook request: {Reason}.", reason);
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

        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return Results.BadRequest();
            }
        }
        catch (JsonException)
        {
            return Results.BadRequest();
        }

        return Results.Json(new { });
    }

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
