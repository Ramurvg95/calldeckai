using System.Net.Http.Headers;
using DispatchAi.Application.Tenancy;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.Infrastructure.Tenancy;
using DispatchAi.IntegrationTests.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace DispatchAi.IntegrationTests.Dashboard;

/// <summary>
/// The real API on a test table, with JWT settings in the same shape <c>dotnet user-jwts</c> writes, and helpers to
/// mint tokens and memberships.
/// </summary>
/// <param name="logs">Receives the API's log messages, for tests that check what is logged.</param>
/// <param name="configure">More settings or services for this host, for example a fake email sender.</param>
public sealed class DashboardTestHost(
    WebApplicationFactory<Program> factory, DynamoDbTableFixture table, ILoggerProvider? logs = null, Action<IWebHostBuilder>? configure = null)
{
    public const string Issuer = "dispatch-tests";
    public const string Audience = "dispatch-api";

    public static readonly byte[] SigningKey = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];

    public DynamoDbTableFixture Table => table;

    private readonly WebApplicationFactory<Program> _app = factory.WithWebHostBuilder(host =>
    {
        host.UseSetting("Authentication:Schemes:Bearer:ValidIssuer", Issuer);
        host.UseSetting("Authentication:Schemes:Bearer:ValidAudiences:0", Audience);
        host.UseSetting("Authentication:Schemes:Bearer:SigningKeys:0:Issuer", Issuer);
        host.UseSetting("Authentication:Schemes:Bearer:SigningKeys:0:Value", Convert.ToBase64String(SigningKey));
        host.UseSetting("DynamoDb:ServiceUrl", table.ServiceUrl);
        host.UseSetting("DynamoDb:TableName", table.TableName);
        if (logs is not null)
        {
            host.ConfigureLogging(logging => logging.AddProvider(logs));
        }

        configure?.Invoke(host);
    });

    private HttpClient? _client;

    public HttpClient Client => _client ??= _app.CreateClient();

    /// <summary>The app's services, for example the fake email sender.</summary>
    public IServiceProvider Services => _app.Services;

    public static string Token(string? subject, byte[]? key = null, string audience = Audience, DateTime? expires = null, string? email = null, bool emailVerified = false)
    {
        var claims = new Dictionary<string, object>();
        if (subject is not null)
        {
            claims["sub"] = subject;
        }

        if (email is not null)
        {
            claims["email"] = email;
            claims["email_verified"] = emailVerified;
        }

        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = audience,
            Claims = claims,
            IssuedAt = DateTime.UtcNow.AddMinutes(-5),
            NotBefore = DateTime.UtcNow.AddMinutes(-5),
            Expires = expires ?? DateTime.UtcNow.AddHours(1),
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(key ?? SigningKey), SecurityAlgorithms.HmacSha256),
        });
    }

    public HttpRequestMessage Get(string path, string? token, string? tenantHeader = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (tenantHeader is not null)
        {
            request.Headers.Add(Api.Dashboard.TenantMembershipFilter.TenantHeader, tenantHeader);
        }

        return request;
    }

    public IOptions<DynamoDbOptions> Options => Microsoft.Extensions.Options.Options.Create(new DynamoDbOptions { TableName = table.TableName });

    public TenantContext Context(string tenantId)
    {
        var context = new TenantContext();
        context.Set(tenantId);
        return context;
    }

    public DynamoMembershipStore Memberships(string tenantId) => new(new PlatformTable(table.Client, Options), Context(tenantId), TimeProvider.System);

    public static string NewId(string prefix) => $"{prefix}-{Guid.NewGuid():N}";
}
