using System.Text.Json;
using System.Text.Json.Serialization;
using DispatchAi.Domain.Safety;
using DispatchAi.Domain.Workflows;
using DispatchAi.Infrastructure.Workflows;

namespace DispatchAi.Infrastructure.Safety;

// File format of workflows/safety-rules.v{n}.json; mapped to the Domain records in DispatchAi.Domain.Safety.

internal sealed record SafetyRuleSetDto(
    int Version,
    Dictionary<string, string> Scripts,
    List<SafetyRuleDto> Rules,
    List<string>? KeyTerms = null,
    [property: JsonPropertyName("$schema")] string? Schema = null);

internal sealed record SafetyRuleDto(string Id, SafetyLevel Level, SafetyTriggersDto Triggers, string ScriptId, SafetyReviewDto Review);

internal sealed record SafetyTriggersDto(
    List<string>? Phrases = null,
    List<List<List<string>>>? CooccurringPhrases = null,
    JsonElement? Answers = null);

/// <summary>Both fields are present in the file; null until the owner records the review (task 3.6).</summary>
internal sealed record SafetyReviewDto(string? ReviewedBy, DateOnly? ReviewedOn);

public sealed class SafetyRulesLoadException(string message) : Exception(message);

public static class SafetyRulesLoader
{
    /// <param name="questions">Question id → whether it is safety-relevant in every trade that defines it.</param>
    /// <param name="requireReview">True outside Development: unreviewed rules then block startup.</param>
    /// <exception cref="SafetyRulesLoadException">The file is invalid, or unreviewed while review is required.</exception>
    public static SafetyRuleSet Load(string path, IReadOnlyDictionary<string, bool> questions, bool requireReview)
    {
        var source = Path.GetFileName(path);
        if (!File.Exists(path))
        {
            throw new SafetyRulesLoadException($"Safety rules file '{path}' does not exist.");
        }

        var (rules, errors) = Parse(File.ReadAllText(path), questions);
        if (errors.Count > 0)
        {
            throw new SafetyRulesLoadException(
                $"Invalid safety rules in {source}:" + Environment.NewLine + string.Join(Environment.NewLine, errors.Select(e => "  - " + e)));
        }

        if (requireReview && SafetyRuleSetValidator.UnreviewedRules(rules!) is { Count: > 0 } unreviewed)
        {
            throw new SafetyRulesLoadException(
                $"Safety rules in {source} have not been reviewed: {string.Join(", ", unreviewed)}. " +
                "Outside Development every rule needs review.reviewedBy and review.reviewedOn (see docs/safety-policy.md).");
        }

        return rules!;
    }

    /// <summary>Parses and validates the rules. Returns them only when there are no errors.</summary>
    public static (SafetyRuleSet? Rules, IReadOnlyList<string> Errors) Parse(string json, IReadOnlyDictionary<string, bool> questions)
    {
        SafetyRuleSetDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<SafetyRuleSetDto>(json, TradeDefinitionJson.Options);
        }
        catch (JsonException ex)
        {
            return (null, [$"Does not match the safety rules schema: {ex.Message}"]);
        }

        if (dto is null)
        {
            return (null, ["The file is empty."]);
        }

        var errors = new List<string>();
        var rules = dto.Rules.Select((rule, i) =>
        {
            Condition? answers = null;
            if (rule.Triggers.Answers is { } element)
            {
                var problems = new List<string>();
                answers = ConditionParser.Parse(element, $"$.rules[{i}].triggers.answers", problems);
                errors.AddRange(problems.Select(p => $"Rule '{rule.Id}': {p}"));
            }

            var triggers = new SafetyTriggers(
                rule.Triggers.Phrases ?? [],
                [.. (rule.Triggers.CooccurringPhrases ?? []).Select(groups => new PhraseCombination([.. groups]))],
                answers);

            return new SafetyRule(rule.Id, rule.Level, triggers, rule.ScriptId, new SafetyReview(rule.Review.ReviewedBy, rule.Review.ReviewedOn));
        }).ToList();

        var set = new SafetyRuleSet(dto.Version, rules, dto.Scripts) { KeyTerms = dto.KeyTerms ?? [] };
        errors.AddRange(SafetyRuleSetValidator.Validate(set, questions));
        return errors.Count > 0 ? (null, errors) : (set, errors);
    }

    /// <summary>Question ids across the given trades, and whether each is safety-relevant everywhere it is defined.</summary>
    public static IReadOnlyDictionary<string, bool> SafetyQuestions(IEnumerable<TradeDefinition> definitions) =>
        definitions
            .SelectMany(d => d.Categories)
            .SelectMany(c => c.Questions)
            .GroupBy(q => q.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.All(q => q.SafetyRelevant), StringComparer.Ordinal);
}
