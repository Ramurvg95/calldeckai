using Amazon.SimpleSystemsManagement.Model;
using DispatchAi.Infrastructure.Configuration;
using Microsoft.Extensions.Configuration;

namespace DispatchAi.UnitTests.Configuration;

/// <summary>deploy-aws-pilot task 2.1 (design H3): the pilot's secrets from SSM, read once at start.</summary>
public sealed class ParameterStoreConfigurationTests
{
    private const string Path = "/dispatch-ai/pilot/";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Parameter P(string name, string value) => new() { Name = name, Value = value };

    [Fact]
    public void Nothing_is_read_unless_a_path_is_configured()
    {
        Assert.Null(ParameterStoreConfiguration.PathFrom(new ConfigurationBuilder().Build()));
        Assert.Null(ParameterStoreConfiguration.PathFrom(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Ssm:Path"] = "" }).Build()));
        Assert.Equal(Path, ParameterStoreConfiguration.PathFrom(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Ssm:Path"] = "dispatch-ai/pilot" }).Build()));
    }

    [Theory]
    [InlineData("/dispatch-ai/pilot/Vapi/WebhookSecret", "Vapi:WebhookSecret")]
    [InlineData("/dispatch-ai/pilot/Messaging/Twilio/AccountSid", "Messaging:Twilio:AccountSid")]
    [InlineData("/dispatch-ai/pilotx/Vapi/WebhookSecret", null)] // another path that merely starts the same
    [InlineData("/dispatch-ai/other/Vapi/WebhookSecret", null)]
    [InlineData("/dispatch-ai/pilot/", null)]
    public void Parameter_names_become_configuration_keys(string name, string? key) => Assert.Equal(key, ParameterStoreConfiguration.KeyFor(Path, name));

    [Fact]
    public async Task Every_page_is_read_with_decryption_and_recursively()
    {
        var requests = new List<GetParametersByPathRequest>();
        Task<GetParametersByPathResponse> Page(GetParametersByPathRequest request, CancellationToken _)
        {
            requests.Add(request);
            return Task.FromResult(request.NextToken is null
                ? new GetParametersByPathResponse { Parameters = [P(Path + "Vapi/WebhookSecret", "first-value")], NextToken = "page-2" }
                : new GetParametersByPathResponse { Parameters = [P(Path + "Vapi/PreviousWebhookSecret", "second-value")] });
        }

        var values = await ParameterStoreConfiguration.LoadAsync(Page, Path, Ct);

        Assert.Equal(new Dictionary<string, string?> { ["Vapi:WebhookSecret"] = "first-value", ["Vapi:PreviousWebhookSecret"] = "second-value" }, values);
        Assert.Equal([null, "page-2"], requests.Select(r => r.NextToken));
        Assert.All(requests, r => Assert.Equal((Path, true, true), (r.Path, r.Recursive == true, r.WithDecryption == true)));
    }

    // The app must not start without its secrets: a failure to read SSM stops the start.
    [Fact]
    public async Task A_failure_to_read_stops_the_start()
    {
        static Task<GetParametersByPathResponse> Failing(GetParametersByPathRequest _, CancellationToken __) =>
            throw new Amazon.SimpleSystemsManagement.AmazonSimpleSystemsManagementException("AccessDenied");

        await Assert.ThrowsAsync<Amazon.SimpleSystemsManagement.AmazonSimpleSystemsManagementException>(() => ParameterStoreConfiguration.LoadAsync(Failing, Path, Ct));
    }
}
