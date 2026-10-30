using DispatchAi.Api;
using DispatchAi.Infrastructure.Safety;

namespace DispatchAi.IntegrationTests.Health;

/// <summary>call-safety spec, "Unreviewed rules block non-development startup", through the real app builder.</summary>
public sealed class StartupSafetyRulesTests
{
    [Theory]
    [InlineData("Staging")]
    [InlineData("Production")]
    public void Unreviewed_rules_block_startup_outside_development(string environment)
    {
        var ex = Assert.Throws<SafetyRulesLoadException>(() => DispatchAiApp.Build([$"--environment={environment}"]));

        Assert.Contains("have not been reviewed", ex.Message);
        Assert.Contains("gas_odor", ex.Message);
    }

    [Fact]
    public async Task Unreviewed_rules_are_allowed_in_development()
    {
        await using var app = DispatchAiApp.Build(["--environment=Development"]);

        Assert.NotNull(app);
    }
}
