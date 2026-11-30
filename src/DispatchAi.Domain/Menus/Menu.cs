using System.Security.Cryptography;
using DispatchAi.Domain.Profiles;

namespace DispatchAi.Domain.Menus;

/// <summary>
/// A restaurant's menu (restaurant-menu design M1): categories in order, each with items in order. Prices are whole
/// cents. Ids are stable and never reused, so an order can always name the item it was for; names can change freely.
/// </summary>
public sealed record Menu(IReadOnlyList<MenuCategory> Categories)
{
    public static Menu Empty { get; } = new([]);

    public IEnumerable<MenuItem> Items => Categories.SelectMany(c => c.Items);

    /// <summary>
    /// The menu as a call uses it (category-choices): each dish with its own choice groups, then its category's, unless
    /// it opts out; a dish's own group wins over a category group of the same name (ignoring case). Categories carry
    /// no groups of their own here, so everything during a call reads a dish's groups only.
    /// </summary>
    public Menu WithCategoryChoices() => new(
    [
        .. Categories.Select(c => c with
        {
            Items = [.. (c.Items ?? []).Select(i => Merge(i, c.ChoiceGroups ?? []))],
            ChoiceGroups = [],
        }),
    ]);

    private static MenuItem Merge(MenuItem item, IReadOnlyList<ChoiceGroup> shared)
    {
        var own = item.ChoiceGroups ?? [];
        if (item.SkipCategoryChoices || shared.Count == 0)
        {
            return item;
        }

        return item with
        {
            ChoiceGroups = [.. own, .. shared.Where(g => !own.Any(o => string.Equals(o.Name?.Trim(), g.Name?.Trim(), StringComparison.OrdinalIgnoreCase)))],
        };
    }
}

/// <summary>A menu section; its <see cref="ChoiceGroups"/> apply to every dish in it (category-choices).</summary>
public sealed record MenuCategory(string Id, string Name, IReadOnlyList<MenuItem> Items)
{
    /// <summary>Choices for every dish in the category, such as a spice level; dishes added later get them too.</summary>
    public IReadOnlyList<ChoiceGroup> ChoiceGroups { get; init; } = [];
}

/// <param name="Tags">From <see cref="MenuTags.All"/>, as the restaurant states them; never a safety promise.</param>
/// <param name="Available">False: not offered at all for now (unlike sold out, which ends at the end of the day).</param>
/// <param name="AvailableHours">Only in these hours (restaurant's time zone); null means whenever the restaurant is open.</param>
public sealed record MenuItem(
    string Id,
    string Name,
    string? Description,
    long PriceCents,
    IReadOnlyList<string> Tags,
    bool Available,
    IReadOnlyList<BusinessHours>? AvailableHours,
    IReadOnlyList<ChoiceGroup> ChoiceGroups)
{
    /// <summary>True: this dish does not get its category's choices (category-choices), for example a naturally mild dish.</summary>
    public bool SkipCategoryChoices { get; init; }
}

/// <summary>Pick at least <see cref="Min"/> and at most <see cref="Max"/> options. A <see cref="Min"/> of 1 or more makes it required.</summary>
public sealed record ChoiceGroup(string Id, string Name, int Min, int Max, IReadOnlyList<ChoiceOption> Options)
{
    public bool Required => Min > 0;
}

public sealed record ChoiceOption(string Id, string Name, long PriceDeltaCents);

/// <summary>The dietary tags a restaurant can state.</summary>
public static class MenuTags
{
    public static readonly IReadOnlyList<string> All = ["vegetarian", "vegan", "gluten_free", "contains_nuts", "spicy", "halal", "kosher", "house_favourite"];
}

/// <summary>New menu ids: a kind prefix and 10 random base32 characters, for example <c>it_k3m9q2x7ab</c>.</summary>
public static class MenuIds
{
    public const string Category = "ct";
    public const string Item = "it";
    public const string Group = "cg";
    public const string Option = "op";

    private const string Alphabet = "abcdefghijklmnopqrstuvwxyz234567";

    public static string New(string kind) => $"{kind}_{RandomNumberGenerator.GetString(Alphabet, 10)}";

    public static bool IsValid(string? id, string kind) =>
        id is { Length: 13 } && id.StartsWith(kind + "_", StringComparison.Ordinal) && id[3..].All(c => Alphabet.Contains(c, StringComparison.Ordinal));
}

/// <summary>Size limits (design M1). Configurable like <see cref="ProfileLimits"/>.</summary>
public sealed record MenuLimits
{
    public int Categories { get; init; } = 50;

    public int Items { get; init; } = 500;

    public int GroupsPerItem { get; init; } = 10;

    public int OptionsPerGroup { get; init; } = 30;

    public int NameMaxLength { get; init; } = 80;

    public int DescriptionMaxLength { get; init; } = 300;

    public long MaxPriceCents { get; init; } = 1_000_000;

    public long MaxPriceDeltaCents { get; init; } = 100_000;
}
