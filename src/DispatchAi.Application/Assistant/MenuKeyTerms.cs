using System.Globalization;
using System.Text;
using DispatchAi.Domain.Menus;

namespace DispatchAi.Application.Assistant;

/// <summary>
/// The words the speech recogniser listens for on a restaurant's calls (call-quality): the restaurant's name and its
/// menu's distinctive words (biryani, pakoda, Madurai), most used first and then the longest (the hardest to hear), at
/// most <see cref="Max"/> (Deepgram suggests "the most important 20-50 terms"). Everyday food words
/// (chicken, rice) are left out: they are recognised anyway and would take the places of the words that are not.
/// </summary>
public static class MenuKeyTerms
{
    /// <summary>The platform's limit (Deepgram key terms), as for the safety key terms.</summary>
    public const int Max = 50;

    private static readonly HashSet<string> Everyday = new(StringComparer.Ordinal)
    {
        "chicken", "lamb", "goat", "fish", "shrimp", "prawn", "beef", "pork", "meat", "egg", "eggs", "rice", "soup", "salad",
        "special", "specials", "house", "curry", "sauce", "sauces", "fried", "with", "plain", "butter", "garlic", "cheese",
        "onion", "mixed", "vegetable", "vegetables", "sweet", "spicy", "mild", "medium", "regular", "large", "small",
        "family", "single", "extra", "side", "sides", "pot", "coffee", "water", "soft", "drink", "drinks", "mango",
        "strawberry", "lunch", "dinner", "box", "combo", "grill", "grilled", "cream", "dessert", "desserts", "appetizer",
        "appetizers", "entree", "entrees", "bread", "breads", "beverage", "beverages", "choice", "style", "flavor",
        "seafood", "crab", "cakes", "salmon", "tuna", "stuffed", "cashew", "raisin", "juice", "lemon", "black", "green",
        "white", "brown", "corn", "sirloin", "spinach", "soda", "noodles", "fries", "kids", "menu", "item", "items",
        "pieces", "piece", "counts", "count", "thali", "non", "vegetarian", "blackened", "crusted", "seared", "dip", "mineral", "lollipops", "cutlet", "cutlets",
    };

    public static IReadOnlyList<string> From(string businessName, Menu menu)
    {
        ArgumentNullException.ThrowIfNull(menu);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var name in menu.Categories.SelectMany(c => c.Items.SelectMany(i => new[] { i.Name }.Concat(i.ChoiceGroups.SelectMany(g => g.Options.Select(o => o.Name))))))
        {
            foreach (var word in Words(name).Distinct())
            {
                counts[word] = counts.GetValueOrDefault(word) + 1;
            }
        }

        var business = Words(businessName).ToList();
        return [.. business
            .Concat(counts.OrderByDescending(c => c.Value).ThenByDescending(c => c.Key.Length).ThenBy(c => c.Key, StringComparer.Ordinal).Select(c => c.Key))
            .Distinct(StringComparer.Ordinal)
            .Take(Max)];
    }

    /// <summary>Lower-case ASCII words of at least 4 letters, accents removed, everyday words left out.</summary>
    private static IEnumerable<string> Words(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            yield break;
        }

        var plain = new StringBuilder();
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                plain.Append(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' ? char.ToLowerInvariant(c) : ' ');
            }
        }

        foreach (var word in plain.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (word.Length >= 4 && word.Length <= 40 && !Everyday.Contains(word))
            {
                yield return word;
            }
        }
    }
}
