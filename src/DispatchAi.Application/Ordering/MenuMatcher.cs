using System.Globalization;
using System.Text;
using DispatchAi.Domain.Menus;

namespace DispatchAi.Application.Ordering;

public abstract record ItemMatch
{
    public sealed record Found(MenuItem Item, MenuCategory Category) : ItemMatch;

    /// <summary>Several items fit equally well: ask which one.</summary>
    public sealed record Ambiguous(IReadOnlyList<MenuItem> Items) : ItemMatch;

    /// <summary>Nothing fits; <see cref="Similar"/> share a word with the request.</summary>
    public sealed record Missing(IReadOnlyList<MenuItem> Similar) : ItemMatch;
}

public abstract record OptionMatch
{
    public sealed record Found(ChoiceGroup Group, ChoiceOption Option) : OptionMatch;

    public sealed record Ambiguous(IReadOnlyList<(ChoiceGroup Group, ChoiceOption Option)> Options) : OptionMatch;

    public sealed record Missing : OptionMatch;
}

/// <summary>
/// Finds what a caller asked for on the call's menu (phone-ordering design P3). Pure. Names are compared without case,
/// punctuation or a plural "s": first exactly, then as items containing every word asked, then by shared words. Equal
/// best matches are ambiguous; the assistant then asks which one.
/// </summary>
public static class MenuMatcher
{
    private static readonly HashSet<string> Filler = new(StringComparer.Ordinal)
    {
        "a", "an", "the", "of", "with", "and", "please", "some", "one", "two", "three", "order", "can", "i", "get", "have", "want", "like", "would",
    };

    public static ItemMatch FindItem(Menu menu, string? request)
    {
        ArgumentNullException.ThrowIfNull(menu);
        var asked = Words(request);
        if (asked.Count == 0)
        {
            return new ItemMatch.Missing([]);
        }

        var scored = menu.Categories
            .SelectMany(c => c.Items.Select(i => (Item: i, Category: c, Score: Score(asked, Words(i.Name)))))
            .Where(s => s.Score > 0)
            .ToList();
        if (scored.Count == 0)
        {
            return new ItemMatch.Missing([]);
        }

        var best = scored.Max(s => s.Score);
        var top = scored.Where(s => s.Score == best).ToList();
        if (best >= ContainsAll && top.Count == 1)
        {
            return new ItemMatch.Found(top[0].Item, top[0].Category);
        }

        if (best >= ContainsAll)
        {
            return new ItemMatch.Ambiguous([.. top.Take(4).Select(s => s.Item)]);
        }

        // call-quality: a variety that is a choice ("mango lassi" is Lassi with Flavor: Mango), or choices said with the
        // dish ("family hot chicken biryani"). Every asked word must be in the item's name or its options; a real call
        // heard "mango lassi" and got Mango chutney.
        var variants = menu.Categories
            .SelectMany(c => c.Items.Where(i => i.ChoiceGroups.Count > 0)
                .Select(i => (Item: i, Category: c, Score: Score(asked, [.. Words(i.Name), .. i.ChoiceGroups.SelectMany(g => g.Options).SelectMany(o => Words(o.Name))]))))
            .Where(s => s.Score >= ContainsAll && s.Score < Exact)
            .ToList();
        if (variants.Count > 0)
        {
            var bestVariant = variants.Max(s => s.Score);
            var items = variants.Where(s => s.Score == bestVariant).DistinctBy(s => s.Item.Id).ToList();
            return items.Count == 1 ? new ItemMatch.Found(items[0].Item, items[0].Category) : new ItemMatch.Ambiguous([.. items.Take(4).Select(s => s.Item)]);
        }

        // Only some words shared: never guessed, offered as similar items.
        return new ItemMatch.Missing([.. scored.OrderByDescending(s => s.Score).Take(4).Select(s => s.Item)]);
    }

    /// <summary>
    /// The options the caller already named with the dish (call-quality): per group, the option all of whose words are
    /// in the request, the longest when one contains another ("chicken tikka kadai" is Chicken Tikka Kadai, not Chicken
    /// Kadai). None for a group when two options fit equally, so the assistant asks.
    /// </summary>
    public static IReadOnlyList<string> ImpliedOptions(MenuItem item, string? request)
    {
        ArgumentNullException.ThrowIfNull(item);
        var asked = Words(request);
        var implied = new List<string>();
        foreach (var group in item.ChoiceGroups)
        {
            var fits = group.Options.Select(o => (Option: o, Words: Words(o.Name))).Where(o => o.Words.Count > 0 && o.Words.All(asked.Contains)).ToList();
            if (fits.Count == 0)
            {
                continue;
            }

            var longest = fits.Max(o => o.Words.Count);
            var best = fits.Where(o => o.Words.Count == longest).ToList();
            if (best.Count == 1)
            {
                implied.Add(best[0].Option.Name);
            }
        }

        // A word that is an option in two groups ("medium" spice and "medium" size) is never guessed.
        return [.. implied.Where(name => item.ChoiceGroups.Count(g => g.Options.Any(o => Words(o.Name).SequenceEqual(Words(name)))) == 1)];
    }

    /// <summary>The best matches for a free search, best first.</summary>
    public static IReadOnlyList<(MenuItem Item, MenuCategory Category)> Search(Menu menu, string? query, int limit = 5)
    {
        ArgumentNullException.ThrowIfNull(menu);
        var asked = Words(query);
        return asked.Count == 0
            ? []
            : [.. menu.Categories
                .SelectMany(c => c.Items.Select(i => (Item: i, Category: c, Score: Math.Max(Score(asked, Words(i.Name)), Score(asked, Words(c.Name)) > 0 ? 1 : 0))))
                .Where(s => s.Score > 0)
                .OrderByDescending(s => s.Score)
                .Take(limit)
                .Select(s => (s.Item, s.Category))];
    }

    /// <summary>An option of the item, found in any of its groups.</summary>
    public static OptionMatch FindOption(MenuItem item, string? request)
    {
        ArgumentNullException.ThrowIfNull(item);
        var asked = Words(request);
        if (asked.Count == 0)
        {
            return new OptionMatch.Missing();
        }

        var scored = item.ChoiceGroups
            .SelectMany(g => g.Options.Select(o => (Group: g, Option: o, Score: Score(asked, Words(o.Name)))))
            .Where(s => s.Score >= ContainsAll)
            .ToList();
        if (scored.Count == 0)
        {
            return new OptionMatch.Missing();
        }

        var best = scored.Max(s => s.Score);
        var top = scored.Where(s => s.Score == best).ToList();
        return top.Count == 1 ? new OptionMatch.Found(top[0].Group, top[0].Option) : new OptionMatch.Ambiguous([.. top.Select(s => (s.Group, s.Option))]);
    }

    private const int Exact = 1000;
    private const int ContainsAll = 100;

    /// <summary>Exact: 1000. Every asked word in the name: 100 + how closely the lengths match. Some shared: the count.</summary>
    private static int Score(IReadOnlyList<string> asked, IReadOnlyList<string> name)
    {
        if (name.Count == 0)
        {
            return 0;
        }

        if (asked.SequenceEqual(name))
        {
            return Exact;
        }

        var shared = asked.Count(name.Contains);
        if (shared == asked.Count)
        {
            return ContainsAll + Math.Max(0, 50 - (name.Count - asked.Count)); // fewer extra words is closer
        }

        return shared;
    }

    /// <summary>Lower case, no accents or punctuation, no filler words, and a plural "s" dropped.</summary>
    internal static List<string> Words(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var plain = new StringBuilder();
        foreach (var ch in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            plain.Append(char.IsLetterOrDigit(ch) ? char.ToLowerInvariant(ch) : ' ');
        }

        return [.. plain.ToString()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => !Filler.Contains(w))
            .Select(w => w.Length > 3 && w.EndsWith('s') && !w.EndsWith("ss", StringComparison.Ordinal) ? w[..^1] : w)];
    }
}
