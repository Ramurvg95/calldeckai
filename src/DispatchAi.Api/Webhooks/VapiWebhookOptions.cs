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

    /// <summary>
    /// TEMPORARY (task 6.3, removed in 6.6), Development only: save every authenticated webhook body to
    /// <see cref="CaptureDirectory"/> and answer <c>assistant-request</c> with a fixed test assistant. Ignored, with a
    /// warning, in any other environment.
    /// </summary>
    public bool CaptureMode { get; set; }

    /// <summary>Where captures go; relative paths are under the API's content root. The folder is git-ignored.</summary>
    public string CaptureDirectory { get; set; } = "captures";

    /// <summary>
    /// The public base URL Vapi reaches this API at (the tunnel), for the test assistant's tool. Without it the test
    /// assistant has no tools (capture mode only).
    /// </summary>
    public string? CapturePublicUrl { get; set; }

    /// <summary>
    /// Holds each tool reply this long, to measure when Vapi gives up on a slow tool (capture mode only; 0 = answer at
    /// once).
    /// </summary>
    public int CaptureToolDelaySeconds { get; set; }

    /// <summary>The test assistant's model provider and model (capture mode only).</summary>
    public string CaptureModelProvider { get; set; } = "openai";

    public string CaptureModel { get; set; } = "gpt-4o-mini";
}
