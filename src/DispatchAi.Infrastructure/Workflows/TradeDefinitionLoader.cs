using System.Text.Json;
using DispatchAi.Domain.Workflows;

namespace DispatchAi.Infrastructure.Workflows;

/// <summary>Thrown when any definition is invalid. The message lists every problem found, not just the first.</summary>
public sealed class DefinitionLoadException(IReadOnlyList<DefinitionError> errors)
    : Exception("Invalid workflow definitions:" + Environment.NewLine + string.Join(Environment.NewLine, errors.Select(e => "  - " + e)))
{
    public IReadOnlyList<DefinitionError> Errors { get; } = errors;
}

/// <summary>
/// Reads and validates <c>workflows/trades/*.json</c>: structure (strict deserialization against the same shapes
/// the JSON Schema is generated from), the condition language, then <see cref="TradeDefinitionValidator"/>.
/// </summary>
public static class TradeDefinitionLoader
{
    /// <exception cref="DefinitionLoadException">Any file is invalid, misnamed, or duplicates another's trade and version.</exception>
    public static IReadOnlyList<TradeDefinition> LoadDirectory(string directory)
    {
        if (!Directory.Exists(directory))
        {
            throw new DefinitionLoadException([new(directory, null, null, null, "The definitions folder does not exist.")]);
        }

        var definitions = new List<TradeDefinition>();
        var errors = new List<DefinitionError>();

        foreach (var file in Directory.GetFiles(directory, "*.json").Order(StringComparer.Ordinal))
        {
            var source = Path.GetFileName(file);
            var (definition, fileErrors) = Parse(File.ReadAllText(file), source);
            errors.AddRange(fileErrors);

            if (definition is null)
            {
                continue;
            }

            var expectedName = $"{definition.Trade}.v{definition.Version}.json";
            if (source != expectedName)
            {
                errors.Add(new(source, definition.Trade, null, null, $"The file must be named '{expectedName}'."));
            }

            definitions.Add(definition);
        }

        foreach (var duplicate in definitions.GroupBy(d => (d.Trade, d.Version)).Where(g => g.Count() > 1))
        {
            errors.Add(new(directory, duplicate.Key.Trade, null, null, $"Version {duplicate.Key.Version} is defined more than once."));
        }

        if (definitions.Count == 0 && errors.Count == 0)
        {
            errors.Add(new(directory, null, null, null, "No definition files were found."));
        }

        return errors.Count > 0 ? throw new DefinitionLoadException(errors) : definitions;
    }

    /// <summary>Parses and validates one definition. Returns the definition only when there are no errors.</summary>
    public static (TradeDefinition? Definition, IReadOnlyList<DefinitionError> Errors) Parse(string json, string source)
    {
        TradeDefinitionDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<TradeDefinitionDto>(json, TradeDefinitionJson.Options);
        }
        catch (JsonException ex)
        {
            return (null, [new(source, null, null, null, $"Does not match the definition schema: {ex.Message}")]);
        }

        if (dto is null)
        {
            return (null, [new(source, null, null, null, "The file is empty.")]);
        }

        var errors = new List<DefinitionError>();
        var categories = dto.Categories.Select((c, i) => MapCategory(dto.Trade, c, $"$.categories[{i}]", source, errors)).ToList();
        var definition = new TradeDefinition(dto.Trade, dto.Version, categories);

        errors.AddRange(TradeDefinitionValidator.Validate(definition).Select(e => e with { Source = source }));
        return errors.Count > 0 ? (null, errors) : (definition, errors);
    }

    private static CategoryDefinition MapCategory(string trade, CategoryDto dto, string path, string source, List<DefinitionError> errors)
    {
        void Add(string? question, string message) => errors.Add(new(source, trade, dto.Id, question, message));

        var questions = dto.Questions.Select((q, i) =>
        {
            Condition? when = null;
            if (q.When is { } element)
            {
                var problems = new List<string>();
                when = ConditionParser.Parse(element, $"{path}.questions[{i}].when", problems);
                problems.ForEach(p => Add(q.Id, p));
            }

            return new QuestionDefinition(q.Id, q.Text, q.Type, q.Options ?? [], q.Required, q.SafetyRelevant, when);
        }).ToList();

        var rules = new List<UrgencyRule>();
        UrgencyLevel? defaultLevel = null;
        for (var i = 0; i < dto.Urgency.Count; i++)
        {
            var rule = dto.Urgency[i];
            var rulePath = $"{path}.urgency[{i}]";

            if (rule.Default is { } level)
            {
                if (rule.When is not null || rule.Level is not null)
                {
                    Add(null, $"{rulePath}: a default entry has only 'default'.");
                }
                else if (i != dto.Urgency.Count - 1)
                {
                    Add(null, $"{rulePath}: the default must be the last urgency entry.");
                }

                defaultLevel = level;
                continue;
            }

            if (rule.When is not { } whenElement || rule.Level is not { } ruleLevel)
            {
                Add(null, $"{rulePath}: a rule needs both 'when' and 'level'.");
                continue;
            }

            var problems = new List<string>();
            if (ConditionParser.Parse(whenElement, $"{rulePath}.when", problems) is { } condition)
            {
                rules.Add(new UrgencyRule(condition, ruleLevel));
            }

            problems.ForEach(p => Add(null, p));
        }

        if (defaultLevel is null)
        {
            Add(null, $"{path}.urgency: the list must end with a {{ \"default\": … }} entry.");
        }

        return new CategoryDefinition(
            dto.Id,
            dto.Label,
            dto.ClassifierHints,
            questions,
            rules,
            defaultLevel ?? UrgencyLevel.Soon,
            dto.BookingPolicy,
            dto.LeadRequires ?? [],
            dto.SummaryFields ?? []);
    }
}
