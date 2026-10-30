using DispatchAi.Api;
using DispatchAi.Infrastructure.Workflows;

namespace DispatchAi.IntegrationTests.Health;

/// <summary>trade-intake spec: "An invalid definition SHALL prevent startup."</summary>
public sealed class StartupDefinitionTests
{
    [Fact]
    public void Invalid_definition_prevents_startup()
    {
        var folder = Directory.CreateTempSubdirectory("dispatch-bad-defs-").FullName;
        try
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, "workflows", "trades", "plumbing.v1.json"), Path.Combine(folder, "plumbing.v1.json"));
            File.WriteAllText(Path.Combine(folder, "hvac.v1.json"), """
                { "trade": "hvac", "version": 1, "categories": [ { "id": "not_heating", "label": "Not heating",
                  "classifierHints": ["no heat"], "bookingPolicy": "offer_booking", "urgency": [ { "default": "soon" } ],
                  "questions": [ { "id": "pilot", "text": "Is there a flame?", "type": "boolean", "required": true,
                                   "when": { "q": "system_type_x", "eq": "gas" } } ] } ] }
                """);

            var ex = Assert.Throws<DefinitionLoadException>(() => DispatchAiApp.Build([$"--Workflows:TradesDirectory={folder}"]));

            Assert.Contains("trade 'hvac', category 'not_heating', question 'pilot'", ex.Message);
            Assert.Contains("system_type_x", ex.Message);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
