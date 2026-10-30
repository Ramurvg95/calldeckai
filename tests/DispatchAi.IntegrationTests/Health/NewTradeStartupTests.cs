using DispatchAi.Api;
using DispatchAi.Application.Profiles;
using DispatchAi.Application.Workflows;
using Microsoft.Extensions.DependencyInjection;

namespace DispatchAi.IntegrationTests.Health;

/// <summary>
/// trade-intake spec, "New trade added without orchestration code changes", at the application level: the real app,
/// started on a definitions folder that also contains test-trade, knows the new trade with no code changes.
/// </summary>
public sealed class NewTradeStartupTests
{
    [Fact]
    public async Task App_started_with_an_extra_definition_offers_the_new_trade()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "DispatchAi.slnx")))
        {
            root = root.Parent!;
        }

        var folder = Directory.CreateTempSubdirectory("dispatch-new-trade-app-").FullName;
        try
        {
            foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "workflows", "trades"), "*.json"))
            {
                File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
            }

            File.Copy(
                Path.Combine(root.FullName, "tests", "DispatchAi.UnitTests", "Fixtures", "workflows", "test-trade.v1.json"),
                Path.Combine(folder, "test-trade.v1.json"));

            await using var app = DispatchAiApp.Build(["--environment=Development", $"--Workflows:TradesDirectory={folder}"]);

            Assert.Contains("test-trade", app.Services.GetRequiredService<ITradeCatalog>().KnownTrades);
            Assert.NotNull(app.Services.GetRequiredService<TradeDefinitionRegistry>().GetLatest("test-trade"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
