using DispatchAi.Domain.Workflows;
using DispatchAi.Infrastructure.Workflows;

namespace DispatchAi.UnitTests.Workflows;

public sealed class DefinitionSchemaTests
{
    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "DispatchAi.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Repository root (DispatchAi.slnx) not found.");
    }

    /// <summary>
    /// The committed schema must match the shapes the loader reads. To regenerate after changing them, run the tests
    /// once with <c>DISPATCH_UPDATE_SCHEMA=1</c>.
    /// </summary>
    [Fact]
    public void Committed_schema_matches_the_loader()
    {
        var path = Path.Combine(RepositoryRoot(), "workflows", "schema", "trade-definition.schema.json");
        var expected = TradeDefinitionJson.GenerateSchema();

        if (Environment.GetEnvironmentVariable("DISPATCH_UPDATE_SCHEMA") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, expected);
        }

        Assert.True(File.Exists(path), $"{path} is missing. Run the tests once with DISPATCH_UPDATE_SCHEMA=1.");
        Assert.Equal(expected, File.ReadAllText(path).ReplaceLineEndings("\n"));
    }

    [Theory]
    [InlineData("Please open your panel and reset the breaker.", new[] { "open", "reset" })]
    [InlineData("Have you TOUCHED the wires?", new[] { "touched" })]
    [InlineData("Did someone try to fix it?", new[] { "fix" })]
    [InlineData("Is the breaker tripping repeatedly?", new string[0])]
    [InlineData("Does the flickering affect one room or the whole home?", new string[0])]
    [InlineData("Is it a test-free question about the reopening?", new[] { "test" })] // strict by design: word boundaries only
    public void Content_rule_finds_instruction_words(string text, string[] expected) =>
        Assert.Equal(expected, ContentRules.FindUnsafeInstructions(text));
}
