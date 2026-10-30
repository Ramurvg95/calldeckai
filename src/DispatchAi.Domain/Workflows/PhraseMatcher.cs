using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace DispatchAi.Domain.Workflows;

/// <summary>
/// Finds plain phrases in what a caller said: whole words, case-insensitive, any whitespace between words. Phrases
/// are data (classifier hints, safety triggers), never regular expressions; they are escaped before matching.
/// </summary>
public static class PhraseMatcher
{
    private static readonly ConcurrentDictionary<string, Regex> Patterns = new(StringComparer.Ordinal);

    public static bool Contains(string? text, string phrase) =>
        !string.IsNullOrWhiteSpace(text) && !string.IsNullOrWhiteSpace(phrase) && Pattern(phrase).IsMatch(text);

    private static Regex Pattern(string phrase) => Patterns.GetOrAdd(phrase, p => new Regex(
        @"\b" + string.Join(@"\s+", p.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape)) + @"\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
}
