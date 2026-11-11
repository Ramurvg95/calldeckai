using System.Net;
using System.Net.Http.Headers;
using System.Text;
using DispatchAi.IntegrationTests.Dashboard;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace DispatchAi.IntegrationTests.Errors;

/// <summary>
/// safe-error-responses spec: an unhandled error never echoes request headers, even in Development (where ASP.NET adds
/// its developer exception page). Found 2026-11-11, when that page showed the webhook secret.
/// </summary>
public sealed class SafeErrorResponseTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private const string Secret = "safe-error-test-secret-6f1d0c9a";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Development, with the table name empty: anything that reaches storage throws.</summary>
    private HttpClient BrokenHost() => factory.WithWebHostBuilder(web =>
    {
        web.UseEnvironment("Development");
        web.UseSetting("DynamoDb:TableName", "");
        web.UseSetting("Vapi:WebhookSecret", Secret);
        web.UseSetting("Authentication:Schemes:Bearer:ValidIssuer", DashboardTestHost.Issuer);
        web.UseSetting("Authentication:Schemes:Bearer:ValidAudiences:0", DashboardTestHost.Audience);
        web.UseSetting("Authentication:Schemes:Bearer:SigningKeys:0:Issuer", DashboardTestHost.Issuer);
        web.UseSetting("Authentication:Schemes:Bearer:SigningKeys:0:Value", Convert.ToBase64String(DashboardTestHost.SigningKey));
    }).CreateClient();

    [Fact]
    public async Task Webhook_secret_not_echoed()
    {
        using var client = BrokenHost();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/webhooks/vapi")
        {
            Content = new StringContent("""{"message":{"type":"end-of-call-report","call":{"id":"c1"},"phoneNumber":{"id":"p1"}}}""", Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("X-Vapi-Secret", Secret);

        using var response = await client.SendAsync(request, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains("An unexpected error occurred.", body, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, body, StringComparison.Ordinal);
        Assert.DoesNotContain("X-Vapi-Secret", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("HEADERS", body, StringComparison.Ordinal);
        Assert.DoesNotContain("   at ", body, StringComparison.Ordinal); // no stack trace
    }

    [Fact]
    public async Task Bearer_token_not_echoed()
    {
        using var client = BrokenHost();
        var token = DashboardTestHost.Token("someone");
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/me");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var response = await client.SendAsync(request, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.DoesNotContain(token, body, StringComparison.Ordinal);
        Assert.DoesNotContain("Authorization", body, StringComparison.OrdinalIgnoreCase);
    }
}
