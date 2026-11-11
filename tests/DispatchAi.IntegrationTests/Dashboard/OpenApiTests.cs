using System.Net;
using System.Text.Json;
using DispatchAi.IntegrationTests.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;

namespace DispatchAi.IntegrationTests.Dashboard;

/// <summary>Task 8.5: the API description is served in Development and lists the dashboard endpoints.</summary>
public sealed class OpenApiTests(WebApplicationFactory<Program> factory, DynamoDbTableFixture table)
    : IClassFixture<WebApplicationFactory<Program>>, IClassFixture<DynamoDbTableFixture>
{
    private readonly DashboardTestHost _host = new(factory, table);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<JsonElement> DocumentAsync()
    {
        using var response = await _host.Client.GetAsync("/openapi/v1.json", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();
    }

    [Fact]
    public async Task Document_lists_both_conversation_endpoints()
    {
        var paths = (await DocumentAsync()).GetProperty("paths");

        Assert.Equal("ListConversations", paths.GetProperty("/api/conversations").GetProperty("get").GetProperty("operationId").GetString());
        Assert.Equal("GetConversation", paths.GetProperty("/api/conversations/{id}").GetProperty("get").GetProperty("operationId").GetString());
        Assert.True(paths.TryGetProperty("/api/me", out _));
    }

    [Fact]
    public async Task List_operation_documents_its_parameters_and_responses()
    {
        var list = (await DocumentAsync()).GetProperty("paths").GetProperty("/api/conversations").GetProperty("get");

        Assert.Equal(["cursor", "from", "limit", "outcome", "q", "safety", "to", "urgency"], list.GetProperty("parameters").EnumerateArray().Select(p => p.GetProperty("name").GetString()).Order());
        var responses = list.GetProperty("responses");
        Assert.All(["200", "400", "401", "403"], status => Assert.True(responses.TryGetProperty(status, out _), status));
    }

    [Fact]
    public async Task Document_declares_the_bearer_scheme()
    {
        var bearer = (await DocumentAsync()).GetProperty("components").GetProperty("securitySchemes").GetProperty("Bearer");

        Assert.Equal(("http", "bearer", "JWT"),
            (bearer.GetProperty("type").GetString(), bearer.GetProperty("scheme").GetString(), bearer.GetProperty("bearerFormat").GetString()));
    }
}
