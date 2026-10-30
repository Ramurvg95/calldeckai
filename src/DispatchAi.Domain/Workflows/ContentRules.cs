using System.Text.RegularExpressions;

namespace DispatchAi.Domain.Workflows;

/// <summary>
/// Load-time content checks on caller-facing text (trade-intake and call-safety specs, design D16). All matching is
/// on fixed word lists, case-insensitive, on word boundaries.
/// </summary>
public static partial class ContentRules
{
    /// <summary>
    /// Words that tell the caller to open, touch, test, reset, repair or fix something. Deliberately strict: any
    /// occurrence in a question is rejected, even in a harmless sentence, so authors rephrase rather than argue
    /// with the rule. Matched case-insensitively on word boundaries.
    /// </summary>
    public static IReadOnlyList<string> FindUnsafeInstructions(string? text) =>
        string.IsNullOrEmpty(text) ? [] : [.. UnsafeInstruction().Matches(text).Select(m => m.Value.ToLowerInvariant()).Distinct()];

    /// <summary>Phrases that reassure or imply the situation is safe (call-safety spec).</summary>
    public static IReadOnlyList<string> FindReassurance(string? text) => Find(Reassurance(), text);

    /// <summary>Phrases that diagnose or claim the assistant can assess the danger (call-safety spec).</summary>
    public static IReadOnlyList<string> FindDiagnosis(string? text) => Find(Diagnosis(), text);

    private static IReadOnlyList<string> Find(Regex pattern, string? text) =>
        string.IsNullOrEmpty(text) ? [] : [.. pattern.Matches(text).Select(m => m.Value.ToLowerInvariant()).Distinct()];

    [GeneratedRegex(
        @"\b(probably (fine|nothing|ok|okay)|nothing serious|nothing to worry about|(do not|don't|no need to) (worry|panic)|should be (fine|ok|okay)|(it's|it is|you're|you are|that's|that is) (safe|fine|okay|ok)|perfectly safe|not dangerous|no danger)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Reassurance();

    [GeneratedRegex(
        @"\b(it sounds like|sounds like (a|an|the)|most likely|is likely (a|an|the|caused)|is caused by|the (problem|cause|issue) is|diagnos\w*|i can (tell|assess|see that)|i think (it's|it is|you have))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Diagnosis();

    [GeneratedRegex(
        @"\b(open|opens|opened|opening|touch|touches|touched|touching|test|tests|tested|testing|reset|resets|resetting|repair|repairs|repaired|repairing|fix|fixes|fixed|fixing)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UnsafeInstruction();
}
