using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace DispatchAi.Api.Webhooks;

/// <summary>
/// TEMPORARY capture mode (tasks 6.3–6.4; removed in task 6.6). In Development only, saves the raw body of every
/// authenticated webhook request so the real Vapi payload shapes can be confirmed before any handler relies on them
/// (design D2), and answers <c>assistant-request</c> with a fixed test assistant so a real call can be placed.
/// </summary>
/// <remarks>
/// Captures contain the caller's number and words, and can echo the webhook secret (it is sent in the test tool's
/// <c>server.headers</c>), so they go to the git-ignored <c>captures/</c> folder and must be sanitised (task 6.4)
/// before anything from them is kept.
/// </remarks>
public sealed partial class VapiCapture(IHostEnvironment environment, IOptions<VapiWebhookOptions> options)
{
    public const string TestToolName = "capture_test_tool";

    /// <summary>The only server messages the test assistant subscribes to, to confirm Vapi honours the list.</summary>
    public static readonly string[] TestServerMessages = ["tool-calls", "status-update", "end-of-call-report"];

    /// <summary>Leaves null fields out of the test assistant (Vapi may reject an explicit null).</summary>
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
    };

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
    /// (verified 2026-10-30). Recording is explicitly off: Vapi records by default. With a public URL configured it
    /// also has a test tool (whose server URL carries the secret in <c>server.headers</c>, because Vapi attaches the
    /// org credential only to URLs from saved configuration) and the built-in endCall tool.
    /// </summary>
    public object TestAssistant()
    {
        var settings = options.Value;
        var publicUrl = settings.CapturePublicUrl?.TrimEnd('/');
        object[] tools = string.IsNullOrWhiteSpace(publicUrl)
            ? []
            :
            [
                new
                {
                    type = "function",
                    function = new
                    {
                        name = TestToolName,
                        description = "Test tool. Call it whenever the caller mentions a test in any way.",
                        parameters = new
                        {
                            type = "object",
                            properties = new { note = new { type = "string", description = "One short word describing the test, for example 'hello'." } },
                            required = new[] { "note" },
                        },
                    },
                    server = new
                    {
                        url = publicUrl + VapiWebhookEndpoint.Path,
                        headers = new Dictionary<string, string> { [VapiWebhookOptions.SecretHeaderName] = settings.WebhookSecret ?? "" },
                    },
                },
                new { type = "endCall" },
            ];

        return new
        {
            assistant = new
            {
                firstMessage = "Hi, thanks for calling Main Street Home Services. I'm an AI assistant, and this is a test line. How can I help?",
                model = new
                {
                    provider = settings.CaptureModelProvider,
                    model = settings.CaptureModel,
                    messages = new[]
                    {
                        new
                        {
                            role = "system",
                            content = "You are a test receptionist for Dispatch AI, answering a test line for Main Street Home Services. "
                                + "Keep every reply to one or two short sentences. Say you are an AI if asked. Do not ask for or repeat "
                                + "names, addresses or phone numbers. Do not give repair, safety or pricing advice; if the caller describes "
                                + "danger such as gas, smoke, fire or sparks, tell them to leave and call 911. Offer no bookings: say this "
                                + "line is for testing and a real assistant is coming soon."
                                + (tools.Length > 0
                                    ? $" Speech recognition is imperfect: whenever the caller mentions a test in any way (for example 'run the test', "
                                        + $"'done the test' or 'the test'), immediately call the {TestToolName} tool with note 'hello', then read its "
                                        + "result aloud. When the caller says goodbye or bye, immediately use the endCall tool to hang up; do not "
                                        + "wait for the caller to hang up."
                                    : ""),
                        },
                    },
                    tools,
                },
                serverMessages = TestServerMessages,

                // Vapi ends a call after about 30 s of silence; a slow-tool test must outlast the tool delay.
                silenceTimeoutSeconds = settings.CaptureToolDelaySeconds > 0 ? settings.CaptureToolDelaySeconds + 60 : (int?)null,
                artifactPlan = new { recordingEnabled = false },
            },
        };
    }

    /// <summary>
    /// Answers a <c>tool-calls</c> message: one result per tool call, in Vapi's documented shape. Reads both the
    /// documented <c>toolCallList</c> and <c>toolWithToolCallList</c>, so the capture shows which one Vapi sends.
    /// </summary>
    public static object TestToolResults(JsonElement message)
    {
        var ids = new List<string>();
        if (message.TryGetProperty("toolCallList", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            ids.AddRange(list.EnumerateArray().Select(c => c.TryGetProperty("id", out var id) ? id.GetString() : null).OfType<string>());
        }
        else if (message.TryGetProperty("toolWithToolCallList", out var withList) && withList.ValueKind == JsonValueKind.Array)
        {
            ids.AddRange(withList.EnumerateArray()
                .Select(c => c.TryGetProperty("toolCall", out var call) && call.TryGetProperty("id", out var id) ? id.GetString() : null)
                .OfType<string>());
        }

        return new { results = ids.Select(id => new { toolCallId = id, result = "The test tool worked. The backend received your request." }) };
    }

    [GeneratedRegex("^[a-z][a-z0-9.-]{0,60}$")]
    private static partial Regex SafeType();
}
