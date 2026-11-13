using DispatchAi.Api;
using DispatchAi.Infrastructure.Safety;

namespace DispatchAi.IntegrationTests.Health;

/// <summary>call-safety spec, "Unreviewed rules block non-development startup", through the real app builder.</summary>
public sealed class StartupSafetyRulesTests
{
    /// <summary>The shipped rules with every review removed: the shipped file itself is reviewed (deploy-aws-pilot 0.1).</summary>
    private static string UnreviewedCopy()
    {
        var root = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "workflows", "safety-rules.v1.json")))!;
        foreach (var rule in root["rules"]!.AsArray())
        {
            rule!["review"] = new System.Text.Json.Nodes.JsonObject { ["reviewedBy"] = null, ["reviewedOn"] = null };
        }

        var path = Path.Combine(Directory.CreateTempSubdirectory("unreviewed-rules-").FullName, "safety-rules.v1.json");
        File.WriteAllText(path, root.ToJsonString());
        return path;
    }

    [Theory]
    [InlineData("Staging")]
    [InlineData("Production")]
    [InlineData("Pilot")]
    public void Unreviewed_rules_block_startup_outside_development(string environment)
    {
        var ex = Assert.Throws<SafetyRulesLoadException>(() => DispatchAiApp.Build([$"--environment={environment}", $"--Safety:RulesFile={UnreviewedCopy()}"]));

        Assert.Contains("have not been reviewed", ex.Message);
        Assert.Contains("gas_odor", ex.Message);
    }

    // deploy-aws-pilot task 0.1: the reviewed shipped rules let the app start where review is required.
    [Theory]
    [InlineData("Production")]
    [InlineData("Pilot")]
    public async Task The_reviewed_shipped_rules_start_outside_development(string environment)
    {
        await using var app = DispatchAiApp.Build([$"--environment={environment}"]);

        Assert.NotNull(app);
    }

    [Fact]
    public async Task Unreviewed_rules_are_allowed_in_development()
    {
        await using var app = DispatchAiApp.Build(["--environment=Development", $"--Safety:RulesFile={UnreviewedCopy()}"]);

        Assert.NotNull(app);
    }
}
