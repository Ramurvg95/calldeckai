using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace DispatchAi.Api.Webhooks;

/// <summary>
/// TEMPORARY capture mode (task 6.3; removed in task 6.6). In Development only, saves the raw body of every
/// authenticated webhook request so the real Vapi payload shapes can be confirmed before any handler relies on them
/// (design D2), and answers <c>assistant-request</c> with a fixed test assistant so a real call can be placed.
/// </summary>
/// <remarks>
/// Captures contain the caller's number and words, so they go to the git-ignored <c>captures/</c> folder and must be
/// sanitised (task 6.4) before anything from them is kept.
/// </remarks>
public sealed partial class VapiCapture(IHostEnvironment environment, IOptions<VapiWebhookOptions> options)
{
    private int _sequence;

    /// <summary>Only ever true in Development, whatever the configuration says.</summary>
    public bool IsActive => environment.IsDevelopment() && options.Value.CaptureMode;

    public string Directory => Path.GetFullPath(options.Value.CaptureDirectory, environment.ContentRootPath);

    /// <summary>Writes the body unchanged as <c>{utc time}-{counter}-{message type}.json</c>; returns the file path.</summary>
    public async Task<string> SaveAsync(string? messageType, byte[] body, CancellationToken cancellationToken)
    {
        System.IO.Directory.CreateDirectory(Directory);
        var type = messageType is not null && SafeType().IsMatch(messageType) ? messageType : "unknown";
        var name = $"{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{Interlocked.Increment(ref _sequence):D4}-{type}.json";
        var path = Path.Combine(Directory, name);
        await File.WriteAllBytesAsync(path, body, cancellationToken);
        return path;
    }

    /// <summary>
    /// The fixed test assistant, in the transient-assistant shape from Vapi's server-events documentation
    /// (verified 2026-10-30). Recording is explicitly off: Vapi records by default.
    /// </summary>
    public object TestAssistant() => new
    {
        assistant = new
        {
            firstMessage = "Hi, thanks for calling Main Street Home Services. I'm an AI assistant, and this is a test line. How can I help?",
            model = new
            {
                provider = options.Value.CaptureModelProvider,
                model = options.Value.CaptureModel,
                messages = new[]
                {
                    new
                    {
                        role = "system",
                        content = "You are a test receptionist for Dispatch AI, answering a test line for Main Street Home Services. "
                            + "Keep every reply to one or two short sentences. Say you are an AI if asked. Do not ask for or repeat "
                            + "names, addresses or phone numbers. Do not give repair, safety or pricing advice; if the caller describes "
                            + "danger such as gas, smoke, fire or sparks, tell them to leave and call 911. Offer no bookings: say this "
                            + "line is for testing and a real assistant is coming soon.",
                    },
                },
            },
            artifactPlan = new { recordingEnabled = false },
        },
    };

    [GeneratedRegex("^[a-z][a-z0-9.-]{0,60}$")]
    private static partial Regex SafeType();
}
