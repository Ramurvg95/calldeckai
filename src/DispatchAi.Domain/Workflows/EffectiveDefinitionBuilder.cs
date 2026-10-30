using DispatchAi.Domain.Validation;

namespace DispatchAi.Domain.Workflows;

/// <summary>
/// Applies a tenant's configuration to a platform definition, within platform limits (trade-intake spec, design D15).
/// A tenant may disable categories, change booking policies, disable optional non-safety questions and add up to
/// three booking questions. Anything touching a safety-relevant or required platform question is rejected.
/// </summary>
public static class EffectiveDefinitionBuilder
{
    public const int MaxExtraQuestions = 3;
    public const int MaxExtraQuestionLength = 200;
    public const string ExtraQuestionPrefix = "extra_";

    /// <returns>The effective definition, or null with the reasons the configuration is rejected.</returns>
    public static (TradeDefinition? Definition, IReadOnlyList<ValidationError> Errors) Build(
        TradeDefinition platform, TenantTradeConfiguration? configuration)
    {
        ArgumentNullException.ThrowIfNull(platform);
        if (configuration is null)
        {
            return (platform, []);
        }

        var errors = new List<ValidationError>();
        if (configuration.Trade != platform.Trade)
        {
            errors.Add(new("trade", $"The configuration is for '{configuration.Trade}', not '{platform.Trade}'."));
            return (null, errors);
        }

        var categoryIds = platform.Categories.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        var enabled = ValidateEnabledCategories(configuration.EnabledCategories, categoryIds, errors);
        var overrides = ValidateOverrides(configuration.BookingPolicyOverrides, categoryIds, enabled, errors);
        var disabled = ValidateDisabledQuestions(configuration.DisabledQuestions, platform, errors);
        var extras = ValidateExtraQuestions(configuration.ExtraBookingQuestions, platform, errors);

        if (errors.Count > 0)
        {
            return (null, errors);
        }

        var categories = platform.Categories
            .Where(c => enabled.Contains(c.Id))
            .Select(c =>
            {
                var policy = overrides.GetValueOrDefault(c.Id, c.BookingPolicy);
                var questions = c.Questions.Where(q => !disabled.Contains(q.Id)).ToList();
                if (policy == BookingPolicy.OfferBooking)
                {
                    // Booking requirements are asked last, after the platform's intake questions.
                    questions.AddRange(extras.Select(e => new QuestionDefinition(e.Id, e.Text, e.Type, [], e.Required)));
                }

                return c with
                {
                    BookingPolicy = policy,
                    Questions = questions,
                    SummaryFields = [.. c.SummaryFields.Where(f => !disabled.Contains(f))],
                };
            })
            .ToList();

        var effective = platform with { Categories = categories };

        // The merged result must still be a valid definition, for example disabling a question that another
        // question's condition depends on is caught here.
        errors.AddRange(TradeDefinitionValidator.Validate(effective).Select(e => new ValidationError(
            e.Question?.StartsWith(ExtraQuestionPrefix, StringComparison.Ordinal) == true ? "extraBookingQuestions" : "definition",
            e.ToString())));

        return errors.Count > 0 ? (null, errors) : (effective, errors);
    }

    private static HashSet<string> ValidateEnabledCategories(
        IReadOnlyList<string>? requested, HashSet<string> categoryIds, List<ValidationError> errors)
    {
        if (requested is null)
        {
            return categoryIds;
        }

        if (requested.Count == 0)
        {
            errors.Add(new("enabledCategories", "At least one category must be enabled; disable the trade on the profile instead."));
        }

        foreach (var unknown in requested.Where(id => !categoryIds.Contains(id)))
        {
            errors.Add(new("enabledCategories", $"'{unknown}' is not a category of this trade."));
        }

        return requested.ToHashSet(StringComparer.Ordinal);
    }

    private static IReadOnlyDictionary<string, BookingPolicy> ValidateOverrides(
        IReadOnlyDictionary<string, BookingPolicy>? overrides,
        HashSet<string> categoryIds,
        HashSet<string> enabled,
        List<ValidationError> errors)
    {
        overrides ??= new Dictionary<string, BookingPolicy>();
        foreach (var (category, policy) in overrides)
        {
            if (!categoryIds.Contains(category))
            {
                errors.Add(new($"bookingPolicyOverrides.{category}", $"'{category}' is not a category of this trade."));
            }
            else if (!enabled.Contains(category))
            {
                errors.Add(new($"bookingPolicyOverrides.{category}", $"'{category}' is not enabled."));
            }

            if (!Enum.IsDefined(policy))
            {
                errors.Add(new($"bookingPolicyOverrides.{category}", $"'{policy}' is not a booking policy."));
            }
        }

        return overrides;
    }

    private static HashSet<string> ValidateDisabledQuestions(
        IReadOnlyList<string>? requested, TradeDefinition platform, List<ValidationError> errors)
    {
        var disabled = (requested ?? []).ToHashSet(StringComparer.Ordinal);
        var questions = platform.Categories.SelectMany(c => c.Questions).ToList();

        foreach (var id in disabled)
        {
            var matches = questions.Where(q => q.Id == id).ToList();
            if (matches.Count == 0)
            {
                errors.Add(new("disabledQuestions", $"'{id}' is not a question of this trade."));
            }
            else if (matches.Any(q => q.SafetyRelevant))
            {
                errors.Add(new("disabledQuestions", $"'{id}' is a safety screening question and cannot be disabled."));
            }
            else if (matches.Any(q => q.Required))
            {
                errors.Add(new("disabledQuestions", $"'{id}' is required by the platform and cannot be disabled."));
            }
        }

        return disabled;
    }

    private static IReadOnlyList<ExtraBookingQuestion> ValidateExtraQuestions(
        IReadOnlyList<ExtraBookingQuestion>? extras, TradeDefinition platform, List<ValidationError> errors)
    {
        extras ??= [];
        if (extras.Count > MaxExtraQuestions)
        {
            errors.Add(new("extraBookingQuestions", $"At most {MaxExtraQuestions} extra booking questions are allowed."));
        }

        var platformIds = platform.Categories.SelectMany(c => c.Questions).Select(q => q.Id).ToHashSet(StringComparer.Ordinal);
        for (var i = 0; i < extras.Count; i++)
        {
            var extra = extras[i];
            var field = $"extraBookingQuestions[{i}]";

            if (extra.Id is null || !extra.Id.StartsWith(ExtraQuestionPrefix, StringComparison.Ordinal))
            {
                errors.Add(new(field, $"The id must start with '{ExtraQuestionPrefix}'."));
            }
            else if (platformIds.Contains(extra.Id))
            {
                errors.Add(new(field, $"'{extra.Id}' is already a platform question."));
            }

            if (string.IsNullOrWhiteSpace(extra.Text) || extra.Text.Length > MaxExtraQuestionLength)
            {
                errors.Add(new(field, $"The text is required and must be at most {MaxExtraQuestionLength} characters."));
            }

            if (extra.Type is not (AnswerType.Text or AnswerType.Boolean))
            {
                errors.Add(new(field, "Extra booking questions must be text or boolean."));
            }
        }

        foreach (var duplicate in extras.GroupBy(e => e.Id, StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            errors.Add(new("extraBookingQuestions", $"'{duplicate.Key}' is used more than once."));
        }

        return extras;
    }
}
