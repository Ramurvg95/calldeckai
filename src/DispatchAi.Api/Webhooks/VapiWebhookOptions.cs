using DispatchAi.Infrastructure.Telephony.Vapi;

namespace DispatchAi.Api.Webhooks;

/// <summary>
/// Configuration section <c>Vapi</c> (ADR 0005). The secrets come from User Secrets locally and from SSM Parameter Store
/// in AWS; they are never committed.
/// </summary>
public sealed class VapiWebhookOptions
{
    public const string SectionName = "Vapi";

    /// <summary>The header Vapi sends the shared secret in (set on every tool through <c>server.headers</c>).</summary>
    public const string SecretHeaderName = VapiHeaders.Secret;

    /// <summary>The current shared secret. If no secret is configured, every webhook request is rejected.</summary>
    public string? WebhookSecret { get; set; }

    /// <summary>The previous secret, still accepted while a rotation is in progress.</summary>
    public string? PreviousWebhookSecret { get; set; }

    /// <summary>Largest accepted request body (spec default 1 MB).</summary>
    public int MaxBodyBytes { get; set; } = 1024 * 1024;

    /// <summary>Webhook requests allowed per minute before 429.</summary>
    public int RateLimitPerMinute { get; set; } = 300;

    /// <summary>
    /// The public base URL Vapi reaches this API at (the tunnel locally, the API Gateway URL in AWS). The assistant's
    /// tools call <c>{PublicBaseUrl}/webhooks/vapi</c>; without it no assistant can be built.
    /// </summary>
    public string? PublicBaseUrl { get; set; }

    /// <summary>
    /// Time each tool may take before its fallback is returned (design D11: 4 s). Vapi itself gives up after 20 s
    /// (design D2).
    /// </summary>
    public int ToolBudgetMilliseconds { get; set; } = 4000;

    /// <summary>Time to build the assistant before the call is declined politely; Vapi allows 7.5 s in all (design D2).</summary>
    public int AssistantBudgetMilliseconds { get; set; } = 5000;
}
