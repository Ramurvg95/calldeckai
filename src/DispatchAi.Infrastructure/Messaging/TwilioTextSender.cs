using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using DispatchAi.Application.Messaging;
using Microsoft.Extensions.Options;

namespace DispatchAi.Infrastructure.Messaging;

/// <summary><c>Messaging:Twilio</c>. The secret comes from User Secrets locally and Parameter Store in AWS; never committed.</summary>
public sealed class TwilioOptions
{
    public const string SectionName = "Messaging:Twilio";

    public string? AccountSid { get; set; }

    /// <summary>An API key (recommended by Twilio) or, for local testing, the Account SID itself.</summary>
    public string? ApiKeySid { get; set; }

    /// <summary>The API key's secret, or the auth token.</summary>
    public string? ApiKeySecret { get; set; }

    /// <summary>The sending number (E.164); or set <see cref="MessagingServiceSid"/> instead.</summary>
    public string? From { get; set; }

    public string? MessagingServiceSid { get; set; }

    public int TimeoutMilliseconds { get; set; } = 1500;
}

/// <summary>
/// Stage 2 sender (design T2) through Twilio's Messages API (docs checked 2026-11-09): a form-encoded POST of <c>To</c>,
/// <c>From</c> or <c>MessagingServiceSid</c>, and <c>Body</c> to <c>/2010-04-01/Accounts/{AccountSid}/Messages.json</c>
/// with HTTP Basic authentication. Errors become <see cref="TextFailure"/> classes; Twilio's error text, which can quote
/// the number, is never kept.
/// </summary>
public sealed class TwilioTextSender(HttpClient http, IOptions<TwilioOptions> options) : ITextSender
{
    public const string SenderName = "twilio";

    /// <summary>"Attempt to send to unsubscribed recipient": the number replied STOP (twilio.com/docs/api/errors/21610).</summary>
    public const int UnsubscribedRecipient = 21610;

    public string Name => SenderName;

    public async Task SendAsync(TextMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        var settings = options.Value;
        if (settings.AccountSid is not { Length: > 0 } account || settings.ApiKeySid is not { Length: > 0 } key || settings.ApiKeySecret is not { Length: > 0 } secret
            || (settings.From is not { Length: > 0 } && settings.MessagingServiceSid is not { Length: > 0 }))
        {
            throw new TextSendException(TextFailure.Rejected); // not configured: nothing to retry
        }

        var form = new List<KeyValuePair<string, string>> { new("To", message.To), new("Body", message.Body) };
        form.Add(settings.MessagingServiceSid is { Length: > 0 } service ? new("MessagingServiceSid", service) : new("From", settings.From!));
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://api.twilio.com/2010-04-01/Accounts/{Uri.EscapeDataString(account)}/Messages.json")
        {
            Content = new FormUrlEncodedContent(form),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{key}:{secret}")));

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

    /// <summary>By HTTP status; within a 4xx, Twilio's error <c>code</c> 21610 means the number opted out.</summary>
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
            if (body.RootElement.TryGetProperty("code", out var code) && code.TryGetInt32(out var value) && value == UnsubscribedRecipient)
            {
                return TextFailure.OptedOut;
            }
        }
        catch (JsonException)
        {
            // Not Twilio's error shape: a plain refusal.
        }

        return TextFailure.Rejected; // invalid or landline number (for example 21211, 21614), bad credentials
    }
}
