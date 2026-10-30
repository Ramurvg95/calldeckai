using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Text;
using Amazon.DynamoDBv2;
using DispatchAi.Api.Webhooks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DispatchAi.IntegrationTests.Webhooks;

/// <summary>voice-agent-integration spec: webhook authentication and request limits (ADR 0005).</summary>
public sealed class VapiWebhookTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private const string Secret = "test-secret-current-6f1c";
    private const string PreviousSecret = "test-secret-previous-91ab";
    private const string ValidBody = """{ "message": { "type": "speech-update" } }""";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private (HttpClient Client, StorageTrap Storage, LogCapture Logs) Start(
        string? secret = Secret, string? previous = PreviousSecret, int rateLimit = 1000)
    {
        var storage = StorageTrap.Create();
        var logs = new LogCapture();
        var client = factory.WithWebHostBuilder(host =>
        {
            host.UseSetting("Vapi:WebhookSecret", secret ?? "");
            host.UseSetting("Vapi:PreviousWebhookSecret", previous ?? "");
            host.UseSetting("Vapi:RateLimitPerMinute", rateLimit.ToString(System.Globalization.CultureInfo.InvariantCulture));
            host.ConfigureServices(services => services.AddSingleton(storage.Client));
            host.ConfigureLogging(logging => logging
                .AddProvider(logs)
                .AddFilter("Microsoft.AspNetCore.HttpLogging", LogLevel.Information)
                .SetMinimumLevel(LogLevel.Trace));
        }).CreateClient();
        return (client, storage, logs);
    }

    private static HttpRequestMessage Post(string body, string? credential, string contentType = "application/json")
    {
        var request = new HttpRequestMessage(HttpMethod.Post, VapiWebhookEndpoint.Path) { Content = new StringContent(body, Encoding.UTF8, contentType) };
        if (credential is not null)
        {
            request.Headers.Add(VapiWebhookOptions.SecretHeaderName, credential);
        }

        return request;
    }

    // --- authentication ---

    [Fact]
    public async Task Missing_credential_is_401_and_touches_no_storage()
    {
        var (client, storage, _) = Start();

        using var response = await client.SendAsync(Post(ValidBody, credential: null), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, storage.Calls);
    }

    [Fact]
    public async Task Wrong_credential_is_401()
    {
        var (client, storage, _) = Start();

        using var response = await client.SendAsync(Post(ValidBody, "not-the-secret"), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, storage.Calls);
    }

    [Theory]
    [InlineData(Secret)]
    [InlineData(PreviousSecret)] // spec: "Previous credential during rotation"
    public async Task Current_and_previous_credentials_are_accepted(string credential)
    {
        var (client, _, _) = Start();

        using var response = await client.SendAsync(Post(ValidBody, credential), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("{}", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Previous_credential_is_rejected_once_it_is_removed()
    {
        var (client, _, _) = Start(previous: null);

        using var response = await client.SendAsync(Post(ValidBody, PreviousSecret), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Without_a_configured_secret_every_request_is_rejected()
    {
        var (client, _, logs) = Start(secret: null, previous: null);

        using var empty = await client.SendAsync(Post(ValidBody, ""), Ct);
        using var any = await client.SendAsync(Post(ValidBody, "anything"), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, empty.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, any.StatusCode);
        Assert.Contains(logs.Messages, m => m.Contains("no webhook secret is configured", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("test-secret-current-6f1")]   // a prefix
    [InlineData("test-secret-current-6f1cX")] // longer
    [InlineData("TEST-SECRET-CURRENT-6F1C")]  // case differs
    public void Near_misses_do_not_authenticate(string presented) =>
        Assert.False(VapiWebhookEndpoint.IsAuthenticated(presented, new VapiWebhookOptions { WebhookSecret = Secret }, out _));

    // --- request limits ---

    [Fact]
    public async Task Body_over_one_megabyte_is_413()
    {
        var (client, _, _) = Start();
        var twoMegabytes = "{ \"padding\": \"" + new string('x', 2 * 1024 * 1024) + "\" }";

        using var response = await client.SendAsync(Post(twoMegabytes, Secret), Ct);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task Chunked_body_over_the_limit_is_413()
    {
        var (client, _, _) = Start();
        var request = new HttpRequestMessage(HttpMethod.Post, VapiWebhookEndpoint.Path)
        {
            // A non-seekable stream has no Content-Length, so the limit must be enforced while reading.
            Content = new StreamContent(new UnseekableStream(new byte[(1024 * 1024) + 1])),
        };
        request.Headers.Add(VapiWebhookOptions.SecretHeaderName, Secret);

        using var response = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task Oversized_body_without_a_credential_is_401_not_413()
    {
        var (client, _, _) = Start();

        using var response = await client.SendAsync(Post(new string('x', 2 * 1024 * 1024), credential: null), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode); // authentication comes before the body
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("")]
    [InlineData("[1, 2, 3]")] // valid JSON but not a message object
    public async Task Malformed_json_is_400(string body)
    {
        var (client, _, _) = Start();

        using var response = await client.SendAsync(Post(body, Secret), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Exceeding_the_rate_limit_is_429()
    {
        var (client, _, _) = Start(rateLimit: 2);

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 3; i++)
        {
            using var response = await client.SendAsync(Post(ValidBody, Secret), Ct);
            statuses.Add(response.StatusCode);
        }

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests], statuses);
    }

    // --- logging ---

    [Fact]
    public async Task The_secret_never_appears_in_logs()
    {
        var (client, _, logs) = Start();

        using (await client.SendAsync(Post(ValidBody, Secret), Ct)) { }
        using (await client.SendAsync(Post(ValidBody, PreviousSecret), Ct)) { }
        using (await client.SendAsync(Post(ValidBody, "wrong-guess-1234"), Ct)) { }

        // Request headers are logged, with the credential header redacted.
        Assert.Contains(logs.Messages, m => m.Contains(VapiWebhookOptions.SecretHeaderName, StringComparison.Ordinal) && m.Contains("[Redacted]", StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Messages, m => m.Contains(Secret, StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Messages, m => m.Contains(PreviousSecret, StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Messages, m => m.Contains("wrong-guess-1234", StringComparison.Ordinal));
    }

    // --- test helpers ---

    private sealed class UnseekableStream(byte[] data) : MemoryStream(data)
    {
        public override bool CanSeek => false;
    }

    private sealed class LogCapture : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _messages = new();

        public IReadOnlyCollection<string> Messages => _messages;

        public ILogger CreateLogger(string categoryName) => new Logger(_messages);

        public void Dispose()
        {
        }

        private sealed class Logger(ConcurrentQueue<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                messages.Enqueue(formatter(state, exception) + (exception is null ? "" : " " + exception));
        }
    }

    /// <summary>An <see cref="IAmazonDynamoDB"/> that counts every call; the webhook must not reach storage when rejecting.</summary>
    public class StorageTrap : DispatchProxy
    {
        private int _calls;

        public int Calls => _calls;

        public IAmazonDynamoDB Client { get; private set; } = null!;

        public static StorageTrap Create()
        {
            var client = Create<IAmazonDynamoDB, StorageTrap>();
            var trap = (StorageTrap)(object)client;
            trap.Client = client;
            return trap;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            Interlocked.Increment(ref _calls);
            throw new InvalidOperationException($"Storage was called: {targetMethod?.Name}");
        }
    }
}
