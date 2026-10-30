using System.Diagnostics;
using System.Text.Json.Nodes;
using Amazon.Lambda.APIGatewayEvents;
using Amazon.Lambda.AspNetCoreServer.Hosting.Internal;
using Amazon.Lambda.AspNetCoreServer.Internal;
using Amazon.Lambda.TestUtilities;
using DispatchAi.Api;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.Extensions.DependencyInjection;

namespace DispatchAi.LambdaTests;

/// <summary>
/// Runs the real application the way AWS Lambda would: API Gateway HTTP API (v2) events go through the
/// Lambda adapter's handler into the ASP.NET Core pipeline. Fully offline: no AWS account, no Lambda runtime API.
/// </summary>
public sealed class LambdaHostingTests
{
    static LambdaHostingTests()
    {
        // AddAWSLambdaHosting only activates when this variable is set, exactly as inside AWS Lambda.
        // Set once per test process; this project contains only Lambda-mode tests.
        Environment.SetEnvironmentVariable("AWS_LAMBDA_FUNCTION_NAME", "dispatch-ai-lambda-tests");

        // These tests run in the Production environment, like Lambda, where unreviewed safety rules block startup.
        // The shipped rules stay unreviewed until the owner records the review (task 3.6), so the tests use a copy of
        // them with test-only review metadata. Rule content is unchanged.
        Environment.SetEnvironmentVariable("Safety__RulesFile", WriteReviewedCopyOfSafetyRules());
    }

    private static string WriteReviewedCopyOfSafetyRules()
    {
        var rules = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "workflows", "safety-rules.v1.json")))!;
        foreach (var rule in rules["rules"]!.AsArray())
        {
            rule!["review"] = new JsonObject { ["reviewedBy"] = "lambda-tests (not a real review)", ["reviewedOn"] = "2026-01-01" };
        }

        var path = Path.Combine(Directory.CreateTempSubdirectory("dispatch-lambda-tests-").FullName, "safety-rules.v1.json");
        File.WriteAllText(path, rules.ToJsonString());
        return path;
    }

    [Fact]
    public async Task Lambda_hosting_registers_the_api_gateway_http_api_server()
    {
        Type? registeredServer = null;

        await using var app = DispatchAiApp.Build([], builder =>
            registeredServer = builder.Services.LastOrDefault(d => d.ServiceType == typeof(IServer))?.ImplementationType);

        Assert.Equal(typeof(APIGatewayHttpApiV2LambdaRuntimeSupportServer), registeredServer);
    }

    [Fact]
    public async Task Health_check_through_an_api_gateway_v2_event_returns_200()
    {
        await using var lambda = await StartLambdaAsync();

        var response = await lambda.InvokeAsync(HttpApiV2Request("GET", "/health"));

        Assert.Equal(200, response.StatusCode);
        Assert.Equal("Healthy", response.Body);

        // Offline approximation only: real Lambda init time (runtime start, package load) is measured in Stage 2.
        // The first app built in this test process pays JIT and startup costs, so it is the closest to a cold start;
        // test order is not guaranteed, so both figures are reported.
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"Time to first handled request, first app in this process (cold-ish, offline): {LambdaHarness.FirstAppMilliseconds} ms");
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"Time to first handled request, this test's app (may be warm): {lambda.FirstRequestMilliseconds} ms");
    }

    [Fact]
    public async Task Unauthenticated_webhook_through_an_api_gateway_v2_event_returns_401()
    {
        // platform-operations spec: "Webhook authentication through a Lambda event".
        await using var lambda = await StartLambdaAsync();

        var request = HttpApiV2Request("POST", "/webhooks/vapi");
        request.Headers["content-type"] = "application/json";
        request.Body = """{ "message": { "type": "assistant-request" } }""";

        var response = await lambda.InvokeAsync(request);

        Assert.Equal(401, response.StatusCode);
    }

    [Fact]
    public async Task OpenApi_document_is_not_served_outside_development()
    {
        // Lambda runs in Production: the API description is a Development-only aid (task 8.5).
        await using var lambda = await StartLambdaAsync();

        var response = await lambda.InvokeAsync(HttpApiV2Request("GET", "/openapi/v1.json"));

        Assert.Equal(404, response.StatusCode);
    }

    [Fact]
    public async Task Unknown_route_through_an_api_gateway_v2_event_returns_404()
    {
        await using var lambda = await StartLambdaAsync();

        var response = await lambda.InvokeAsync(HttpApiV2Request("GET", "/does-not-exist"));

        Assert.Equal(404, response.StatusCode);
    }

    private static async Task<LambdaHarness> StartLambdaAsync()
    {
        var stopwatch = Stopwatch.StartNew();
        var app = DispatchAiApp.Build([], builder =>
            // The registered runtime server would start polling the Lambda Runtime API, which does not exist offline.
            // Its base class, LambdaServer, hosts the same pipeline without polling, so the adapter's handler can be
            // invoked directly.
            builder.Services.AddSingleton<IServer, LambdaServer>());

        await app.StartAsync(TestContext.Current.CancellationToken);

        return new LambdaHarness(
            app,
            new APIGatewayHttpApiV2LambdaRuntimeSupportServer.APIGatewayHttpApiV2MinimalApi(app.Services),
            stopwatch);
    }

    private static APIGatewayHttpApiV2ProxyRequest HttpApiV2Request(string method, string path) => new()
    {
        Version = "2.0",
        RouteKey = "$default",
        RawPath = path,
        RawQueryString = string.Empty,
        Headers = new Dictionary<string, string> { ["host"] = "example.execute-api.us-east-1.amazonaws.com" },
        RequestContext = new APIGatewayHttpApiV2ProxyRequest.ProxyRequestContext
        {
            Http = new APIGatewayHttpApiV2ProxyRequest.HttpDescription
            {
                Method = method,
                Path = path,
                Protocol = "HTTP/1.1",
                SourceIp = "203.0.113.10",
            },
            Stage = "$default",
            RequestId = Guid.NewGuid().ToString(),
            TimeEpoch = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        },
    };

    private sealed class LambdaHarness(
        WebApplication app,
        APIGatewayHttpApiV2LambdaRuntimeSupportServer.APIGatewayHttpApiV2MinimalApi handler,
        Stopwatch sinceBuildStarted) : IAsyncDisposable
    {
        private static long s_firstAppMilliseconds = -1;

        /// <summary>Build + start + first request for the first app created in this test process; -1 until known.</summary>
        public static long FirstAppMilliseconds => Interlocked.Read(ref s_firstAppMilliseconds);

        /// <summary>Build + start + first request for this harness's app; -1 until its first request completes.</summary>
        public long FirstRequestMilliseconds { get; private set; } = -1;

        public async Task<APIGatewayHttpApiV2ProxyResponse> InvokeAsync(APIGatewayHttpApiV2ProxyRequest request)
        {
            var response = await handler.FunctionHandlerAsync(request, new TestLambdaContext());

            if (FirstRequestMilliseconds < 0)
            {
                FirstRequestMilliseconds = sinceBuildStarted.ElapsedMilliseconds;
                Interlocked.CompareExchange(ref s_firstAppMilliseconds, FirstRequestMilliseconds, -1);
            }

            return response;
        }

        public async ValueTask DisposeAsync()
        {
            await app.StopAsync(TestContext.Current.CancellationToken);
            await app.DisposeAsync();
        }
    }
}
