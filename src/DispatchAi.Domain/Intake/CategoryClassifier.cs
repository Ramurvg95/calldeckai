using DispatchAi.Domain.Workflows;

namespace DispatchAi.Domain.Intake;

public abstract record Classification;

/// <summary>An offered category; <see cref="Definition"/> is the tenant's effective definition.</summary>
public sealed record ClassifiedCategory(TradeDefinition Definition, CategoryDefinition Category) : Classification;

public sealed record NotOfferedCategory(string Trade, string CategoryId, string Label) : Classification;

/// <param name="Candidates">Offered categories the problem might be, when several matched equally well.</param>
public sealed record UnidentifiedCategory(IReadOnlyList<CategoryCandidate> Candidates) : Classification;

/// <summary>
/// Matches the caller's problem to a trade and category, deterministically (trade-intake spec, design D15 step 3).
/// It searches every platform category, so a request the business does not offer is recognised as such instead of
/// being forced into an offered category, and then checks the match against the tenant's offer.
/// </summary>
public static class CategoryClassifier
{
    public static Classification Classify(IntakeOfferings offerings, string? statement, string? tradeHint, string? categoryHint)
    {
        ArgumentNullException.ThrowIfNull(offerings);

        // Hints come from the model and are untrusted: they can only point at real platform trades and categories.
        var scope = offerings.Platform.Where(d => d.Trade == tradeHint).ToList() is { Count: > 0 } hinted
            ? hinted
            : offerings.Platform;

        var all = scope.SelectMany(d => d.Categories.Select(c => (d.Trade, Category: c))).ToList();

        if (!string.IsNullOrWhiteSpace(categoryHint) && all.Where(x => x.Category.Id == categoryHint).ToList() is [var named])
        {
            return Decide(offerings, named.Trade, named.Category);
        }

        var scored = all
            .Select(x => (x.Trade, x.Category, Score: Score(statement, x.Category.ClassifierHints)))
            .Where(x => x.Score > 0)
            .ToList();

        if (scored.Count == 0)
        {
            return new UnidentifiedCategory([]);
        }

        var best = scored.Max(x => x.Score);
        var top = scored.Where(x => x.Score == best).ToList();
        if (top is [var only])
        {
            return Decide(offerings, only.Trade, only.Category);
        }

        // A tie: ask rather than guess. If none of the tied categories is offered, the request is not offered.
        var candidates = top
            .Where(x => Offered(offerings, x.Trade, x.Category.Id) is not null)
            .Select(x => new CategoryCandidate(x.Trade, x.Category.Id, x.Category.Label))
            .ToList();

        return candidates.Count > 0
            ? new UnidentifiedCategory(candidates)
            : new NotOfferedCategory(top[0].Trade, top[0].Category.Id, top[0].Category.Label);
    }

    /// <summary>
    /// Sum of the word counts of the hints found in the statement, so a specific phrase ("water heater") outweighs a
    /// generic word ("leaking"). Whole words, case-insensitive.
    /// </summary>
    private static int Score(string? statement, IReadOnlyList<string> hints) =>
        string.IsNullOrWhiteSpace(statement)
            ? 0
            : hints.Where(h => PhraseMatcher.Contains(statement, h)).Sum(h => h.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length);

    private static Classification Decide(IntakeOfferings offerings, string trade, CategoryDefinition platformCategory) =>
        Offered(offerings, trade, platformCategory.Id) is { } offered
            ? offered
            : new NotOfferedCategory(trade, platformCategory.Id, platformCategory.Label);

    private static ClassifiedCategory? Offered(IntakeOfferings offerings, string trade, string categoryId) =>
        offerings.Offered.FirstOrDefault(d => d.Trade == trade) is { } definition
        && definition.Categories.FirstOrDefault(c => c.Id == categoryId) is { } category
            ? new ClassifiedCategory(definition, category)
            : null;
}
