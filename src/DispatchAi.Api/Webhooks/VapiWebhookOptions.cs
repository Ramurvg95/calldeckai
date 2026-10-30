namespace DispatchAi.Api.Webhooks;

/// <summary>
/// Configuration section <c>Vapi</c> (ADR 0005). The secrets come from User Secrets locally and from SSM Parameter Store
/// in AWS; they are never committed.
/// </summary>
public sealed class VapiWebhookOptions
{
    public const string SectionName = "Vapi";

    /// <summary>The header Vapi sends the shared secret in (set on every tool through <c>server.headers</c>).</summary>
    public const string SecretHeaderName = "X-Vapi-Secret";

    /// <summary>The current shared secret. If no secret is configured, every webhook request is rejected.</summary>
    public string? WebhookSecret { get; set; }

    /// <summary>The previous secret, still accepted while a rotation is in progress.</summary>
    public string? PreviousWebhookSecret { get; set; }

    /// <summary>Largest accepted request body (spec default 1 MB).</summary>
    public int MaxBodyBytes { get; set; } = 1024 * 1024;

    /// <summary>Webhook requests allowed per minute before 429.</summary>
    public int RateLimitPerMinute { get; set; } = 300;
}
