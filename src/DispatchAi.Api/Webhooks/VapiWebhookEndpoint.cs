using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace DispatchAi.Api.Webhooks;

/// <summary>
/// <c>POST /webhooks/vapi</c>, the single Vapi webhook (ADR 0002, ADR 0005). In order: authenticate (before the body
/// is read), enforce the body limit, parse JSON. Routing by message type is added in task 6.5; until then an accepted
/// message is acknowledged with <c>{}</c>, except in the temporary Development-only capture mode (task 6.3).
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
        HttpContext http, IOptions<VapiWebhookOptions> options, VapiCapture capture, IHostEnvironment environment, ILoggerFactory loggers)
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

        var messageType = MessageType(parsed.RootElement);

        // TEMPORARY (task 6.3, removed in 6.6): Development-only capture of real payloads and a fixed test assistant.
        if (capture.IsActive)
        {
            var path = await capture.SaveAsync(messageType, body, http.RequestAborted);
            logger.LogInformation("Captured Vapi {MessageType} to {File}.", messageType ?? "(no type)", System.IO.Path.GetFileName(path));

            if (messageType == "assistant-request")
            {
                return Results.Json(capture.TestAssistant(), VapiCapture.JsonOptions);
            }

            if (messageType == "tool-calls")
            {
                var results = VapiCapture.TestToolResults(parsed.RootElement.GetProperty("message"));
                var delay = options.Value.CaptureToolDelaySeconds;
                if (delay > 0)
                {
                    var waited = Stopwatch.StartNew();
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(delay), http.RequestAborted);
                    }
                    catch (OperationCanceledException)
                    {
                        logger.LogWarning("Vapi gave up on the tool call after {Seconds:F1} s.", waited.Elapsed.TotalSeconds);
                        return Results.Empty;
                    }

                    logger.LogInformation("Answered the tool call after the {Seconds} s capture delay.", delay);
                }

                return Results.Json(results);
            }
        }

        return Results.Json(new { });
    }

    private static string StripBearer(string value) =>
        value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? value["Bearer ".Length..].Trim() : value;

    /// <summary><c>message.type</c>, or null if the body has none.</summary>
    private static string? MessageType(JsonElement root) =>
        root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object
        && message.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String
            ? type.GetString()
            : null;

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
