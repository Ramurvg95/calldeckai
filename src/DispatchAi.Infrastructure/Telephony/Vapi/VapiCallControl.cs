using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace DispatchAi.Infrastructure.Telephony.Vapi;

public sealed class VapiCallControlOptions
{
    public const string SectionName = "Vapi";

    /// <summary>
    /// Control URLs are taken from the webhook body, so only HTTPS URLs on this host (or its subdomains) are ever called:
    /// a forged body cannot make the API post to another server.
    /// </summary>
    public string ControlUrlHostSuffix { get; set; } = "vapi.ai";

    /// <summary>How long the transfer instruction may take (live-transfer design X5).</summary>
    public int TransferTimeoutMilliseconds { get; set; } = 1500;
}

public enum CallControlResult
{
    Accepted,

    /// <summary>The platform answered with an error, did not answer in time, or could not be reached.</summary>
    Failed,

    /// <summary>The message had no control URL, or one we do not call (not HTTPS on the Vapi host).</summary>
    NotAllowed,
}

/// <summary>
/// Vapi's live call control (live-transfer design X1, verified 2026-11-09 in docs.vapi.ai/calls/call-dynamic-transfers):
/// a POST of <c>{ "type": "transfer", "destination": { "type": "number", "number": "+1…" }, "content": "…" }</c> to the
/// call's <c>monitor.controlUrl</c>. The URL controls a live call: it is never logged or stored.
/// </summary>
public sealed class VapiCallControl(HttpClient http, IOptions<VapiCallControlOptions> options)
{
    public async Task<CallControlResult> TransferAsync(string? controlUrl, string number, string content, CancellationToken cancellationToken = default)
    {
        if (!IsAllowed(controlUrl, options.Value.ControlUrlHostSuffix, out var url))
        {
            return CallControlResult.NotAllowed;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(options.Value.TransferTimeoutMilliseconds);
        var body = new JsonObject
        {
            ["type"] = "transfer",
            ["destination"] = new JsonObject { ["type"] = "number", ["number"] = number },
            ["content"] = content,
        };
        try
        {
            using var response = await http.PostAsJsonAsync(url, body, timeout.Token);
            return response.IsSuccessStatusCode ? CallControlResult.Accepted : CallControlResult.Failed;
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return CallControlResult.Failed;
        }
    }

    public static bool IsAllowed(string? controlUrl, string hostSuffix, out Uri url)
    {
        url = null!;
        if (!Uri.TryCreate(controlUrl, UriKind.Absolute, out var parsed) || parsed.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(parsed.UserInfo))
        {
            return false;
        }

        var host = parsed.IdnHost;
        if (!host.Equals(hostSuffix, StringComparison.OrdinalIgnoreCase) && !host.EndsWith("." + hostSuffix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        url = parsed;
        return true;
    }
}
