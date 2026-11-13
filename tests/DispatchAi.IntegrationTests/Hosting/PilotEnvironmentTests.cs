using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using DispatchAi.IntegrationTests.Dashboard;
using DispatchAi.IntegrationTests.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace DispatchAi.IntegrationTests.Hosting;

/// <summary>
/// deploy-aws-pilot task 2.1: the app in the <c>Pilot</c> environment, as Lambda runs it. The sign-in settings stand in
/// for Cognito's (an issuer, an audience and a key); development settings and tokens must not work.
/// </summary>
public sealed class PilotEnvironmentTests(PilotEnvironmentTests.Host host) : IClassFixture<PilotEnvironmentTests.Host>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<HttpStatusCode> SessionAsync(string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/session");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await host.Client.SendAsync(request, Ct);
        return response.StatusCode;
    }

    [Fact]
    public async Task The_app_starts_in_pilot_and_is_healthy()
    {
        using var response = await host.Client.GetAsync("/health", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Pilot", host.Services.GetRequiredService<IWebHostEnvironment>().EnvironmentName);
    }

    // spec "A token from elsewhere" (the app's own check): the configured issuer and audience are accepted.
    [Fact]
    public async Task A_token_from_the_configured_issuer_is_accepted() =>
        Assert.Equal(HttpStatusCode.OK, await SessionAsync(DashboardTestHost.Token($"user-{Guid.NewGuid():N}")));

    // spec "A development token in the pilot"
    [Fact]
    public async Task A_development_token_is_refused()
    {
        var developmentToken = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "dotnet-user-jwts",
            Audience = "http://localhost:5149",
            Claims = new Dictionary<string, object> { ["sub"] = "demo-owner" },
            Expires = DateTime.UtcNow.AddHours(1),
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(DashboardTestHost.SigningKey), SecurityAlgorithms.HmacSha256),
        });

        Assert.Equal(HttpStatusCode.Unauthorized, await SessionAsync(developmentToken));
        Assert.Equal(HttpStatusCode.Unauthorized, await SessionAsync(DashboardTestHost.Token("demo-owner", audience: "http://localhost:5149")));
    }

    [Fact]
    public async Task Development_settings_are_not_loaded_and_openapi_is_hidden()
    {
        var configuration = host.Services.GetRequiredService<IConfiguration>();
        using var openApi = await host.Client.GetAsync("/openapi/v1.json", Ct);

        // Values only appsettings.Development.json sets: none of them may be present in Pilot.
        Assert.Equal("false", configuration["Invitations:AllowUnverifiedEmail"], ignoreCase: true);
        Assert.Null(configuration["Authentication:Schemes:Bearer:ValidAudiences:1"]); // the second user-jwts audience
        Assert.Null(configuration["Notifications:DashboardBaseUrl"]); // http://localhost:5173 in Development
        Assert.Equal(HttpStatusCode.NotFound, openApi.StatusCode);
    }

    public sealed class Host : IAsyncLifetime
    {
        private readonly WebApplicationFactory<Program> _root = new();
        private WebApplicationFactory<Program>? _app;

        public DynamoDbTableFixture Table { get; } = new();

        public HttpClient Client { get; private set; } = null!;

        public IServiceProvider Services => _app!.Services;

        public async ValueTask InitializeAsync()
        {
            await Table.InitializeAsync();
            _app = _root.WithWebHostBuilder(web =>
            {
                web.UseEnvironment("Pilot");
                web.UseSetting("Safety:RulesFile", ReviewedCopyOfSafetyRules());
                web.UseSetting("DynamoDb:ServiceUrl", Table.ServiceUrl);
                web.UseSetting("DynamoDb:TableName", Table.TableName);

                // Stand-ins for Cognito's issuer and the dashboard client (in AWS: Authority and ValidAudiences from the stack).
                web.UseSetting("Authentication:Schemes:Bearer:ValidIssuer", DashboardTestHost.Issuer);
                web.UseSetting("Authentication:Schemes:Bearer:ValidAudiences:0", DashboardTestHost.Audience);
                web.UseSetting("Authentication:Schemes:Bearer:SigningKeys:0:Issuer", DashboardTestHost.Issuer);
                web.UseSetting("Authentication:Schemes:Bearer:SigningKeys:0:Value", Convert.ToBase64String(DashboardTestHost.SigningKey));
            });
            Client = _app.CreateClient();
        }

        /// <summary>Unreviewed rules block startup outside Development; the shipped rules await the owner's review.</summary>
        private static string ReviewedCopyOfSafetyRules()
        {
            var rules = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "workflows", "safety-rules.v1.json")))!;
            foreach (var rule in rules["rules"]!.AsArray())
            {
                rule!["review"] = new JsonObject { ["reviewedBy"] = "pilot-tests (not a real review)", ["reviewedOn"] = "2026-01-01" };
            }

            var path = Path.Combine(Directory.CreateTempSubdirectory("dispatch-pilot-tests-").FullName, "safety-rules.v1.json");
            File.WriteAllText(path, rules.ToJsonString());
            return path;
        }

        public async ValueTask DisposeAsync()
        {
            Client?.Dispose();
            if (_app is not null)
            {
                await _app.DisposeAsync();
            }

            await _root.DisposeAsync();
            await Table.DisposeAsync();
        }
    }
}
