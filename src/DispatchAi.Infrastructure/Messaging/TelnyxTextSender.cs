using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using DispatchAi.Application.Messaging;
using Microsoft.Extensions.Options;

namespace DispatchAi.Infrastructure.Messaging;

/// <summary><c>Messaging:Telnyx</c>. The API key comes from User Secrets locally and Parameter Store in AWS; never committed.</summary>
public sealed class TelnyxOptions
{
    public const string SectionName = "Messaging:Telnyx";

    /// <summary>A Telnyx API v2 key.</summary>
    public string? ApiKey { get; set; }

    /// <summary>The sending number (E.164), assigned to a messaging profile in the Telnyx portal.</summary>
    public string? From { get; set; }

    /// <summary>Optional: the messaging profile the number belongs to, sent with each message.</summary>
    public string? MessagingProfileId { get; set; }

    public int TimeoutMilliseconds { get; set; } = 1500;
}

/// <summary>
/// The Telnyx sender (telnyx-texts), through the Messages API v2 (docs read 2026-11-23): a JSON POST of <c>from</c>,
/// <c>to</c> and <c>text</c> to <c>https://api.telnyx.com/v2/messages</c> with a Bearer API key; success is 200. Errors
/// become <see cref="TextFailure"/> classes; Telnyx's error text, which can quote the numbers, is never kept.
/// </summary>
public sealed class TelnyxTextSender(HttpClient http, IOptions<TelnyxOptions> options) : ITextSender
{
    public const string SenderName = "telnyx";

    /// <summary>
    /// "Blocked due to STOP message", returned at once by the send (developers.telnyx.com, messaging error codes). The
    /// docs also list 40300 in a legacy table as "Number not assigned to messaging profile", so it counts as an
    /// opt-out only when Telnyx's title or detail says STOP or a block rule: a wrong opt-out would silence a customer.
    /// </summary>
    public const string BlockedByStop = "40300";

    public string Name => SenderName;

    public async Task SendAsync(TextMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        var settings = options.Value;
        if (settings.ApiKey is not { Length: > 0 } key || settings.From is not { Length: > 0 } from)
        {
            throw new TextSendException(TextFailure.Rejected); // not configured: nothing to retry
        }

        var body = new JsonObject { ["from"] = from, ["to"] = message.To, ["text"] = message.Body };
        if (settings.MessagingProfileId is { Length: > 0 } profile)
        {
            body["messaging_profile_id"] = profile;
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.telnyx.com/v2/messages") { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(settings.TimeoutMilliseconds);
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, timeout.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw; // the caller's own budget
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
        {
            throw new TextSendException(TextFailure.Unavailable, exception);
        }

        using (response)
        {
            if (response.IsSuccessStatusCode)
            {
                return;
            }

            throw new TextSendException(await ClassifyAsync(response, cancellationToken));
        }
    }

    /// <summary>By HTTP status; within a 4xx, the error 40300 with a STOP or block-rule message means the number opted out.</summary>
    private static async Task<TextFailure> ClassifyAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return TextFailure.Throttled;
        }

        if ((int)response.StatusCode >= 500)
        {
            return TextFailure.Unavailable;
        }

        try
        {
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            if (body.RootElement.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array
                && errors.EnumerateArray().Any(IsStop))
            {
                return TextFailure.OptedOut;
            }
        }
        catch (JsonException)
        {
            // Not Telnyx's error shape: a plain refusal.
        }

        return TextFailure.Rejected; // invalid number (40310), toll-free not verified (40329), bad key (401), ...
    }

    private static bool IsStop(JsonElement error)
    {
        static string Text(JsonElement e, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? (v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.ToString()) : "";

        return Text(error, "code") == BlockedByStop
            && (Text(error, "title").Contains("STOP", StringComparison.OrdinalIgnoreCase)
                || Text(error, "detail").Contains("block rule", StringComparison.OrdinalIgnoreCase));
    }
}
