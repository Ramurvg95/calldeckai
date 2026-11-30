using System.Globalization;
using DispatchAi.Domain.Profiles;
using DispatchAi.Domain.Validation;

namespace DispatchAi.Domain.Menus;

/// <summary>
/// Checks a menu before it can be published (restaurant-menu spec "An invalid menu is refused with every problem
/// named"). Each error's field is a path such as <c>categories[2].items[4].choiceGroups[0].max</c>, and its message names
/// the item and group, so the page can show it at the right place.
/// </summary>
public static class MenuValidator
{
    public static IReadOnlyList<ValidationError> Validate(Menu menu, MenuLimits limits)
    {
        ArgumentNullException.ThrowIfNull(menu);
        ArgumentNullException.ThrowIfNull(limits);
        var errors = new List<ValidationError>();
        var categories = menu.Categories ?? [];

        if (categories.Count > limits.Categories)
        {
            errors.Add(new("categories", $"At most {limits.Categories} categories are allowed (there are {categories.Count})."));
        }

        var itemCount = categories.Sum(c => (c.Items ?? []).Count);
        if (itemCount > limits.Items)
        {
            errors.Add(new("categories", $"At most {limits.Items} items are allowed (there are {itemCount})."));
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        Duplicates(errors, "categories", categories.Select(c => c.Name), "category");
        for (var c = 0; c < categories.Count; c++)
        {
            var category = categories[c];
            var path = $"categories[{c}]";
            Id(errors, ids, $"{path}.id", category.Id, MenuIds.Category);
            Name(errors, $"{path}.name", category.Name, limits, "A category needs a name.");
            var items = category.Items ?? [];
            Duplicates(errors, path, items.Select(i => i.Name), $"item in {Label(category.Name)}");

            // category-choices: checked like a dish's groups; with them, no dish may go over the group limit.
            var shared = category.ChoiceGroups ?? [];
            var label = $"the {Label(category.Name)} category";
            Duplicates(errors, $"{path}.choiceGroups", shared.Select(g => g.Name), $"choice group on {label}");
            for (var g = 0; g < shared.Count; g++)
            {
                Group(errors, ids, $"{path}.choiceGroups[{g}]", shared[g], label, limits);
            }

            for (var i = 0; i < items.Count; i++)
            {
                Item(errors, ids, $"{path}.items[{i}]", items[i], limits);
                var own = items[i].ChoiceGroups ?? [];
                var merged = items[i].SkipCategoryChoices ? own.Count : own.Count + shared.Count(s => !own.Any(o => string.Equals(o.Name?.Trim(), s.Name?.Trim(), StringComparison.OrdinalIgnoreCase)));
                if (merged > limits.GroupsPerItem && own.Count <= limits.GroupsPerItem)
                {
                    errors.Add(new($"{path}.items[{i}].choiceGroups", $"With the choices of {label}, {Label(items[i].Name)} would have {merged} choice groups; at most {limits.GroupsPerItem} are allowed."));
                }
            }
        }

        return errors;
    }

    private static void Item(List<ValidationError> errors, HashSet<string> ids, string path, MenuItem item, MenuLimits limits)
    {
        var name = Label(item.Name);
        Id(errors, ids, $"{path}.id", item.Id, MenuIds.Item);
        Name(errors, $"{path}.name", item.Name, limits, "An item needs a name.");
        if (item.Description is { } description && description.Length > limits.DescriptionMaxLength)
        {
            errors.Add(new($"{path}.description", $"The description of {name} must be at most {limits.DescriptionMaxLength} characters."));
        }

        if (item.PriceCents < 0 || item.PriceCents > limits.MaxPriceCents)
        {
            errors.Add(new($"{path}.priceCents", $"The price of {name} must be from $0.00 to {Money(limits.MaxPriceCents)}."));
        }

        var tags = item.Tags ?? [];
        foreach (var tag in tags.Where(t => !MenuTags.All.Contains(t)))
        {
            errors.Add(new($"{path}.tags", $"'{tag}' is not a menu tag. Use: {string.Join(", ", MenuTags.All)}."));
        }

        if (tags.Distinct(StringComparer.Ordinal).Count() != tags.Count)
        {
            errors.Add(new($"{path}.tags", $"A tag of {name} is listed more than once."));
        }

        if (item.AvailableHours is { } hours)
        {
            BusinessProfileValidator.ValidateHours(errors, $"{path}.availableHours", hours);
        }

        var groups = item.ChoiceGroups ?? [];
        if (groups.Count > limits.GroupsPerItem)
        {
            errors.Add(new($"{path}.choiceGroups", $"{name} can have at most {limits.GroupsPerItem} choice groups."));
        }

        Duplicates(errors, $"{path}.choiceGroups", groups.Select(g => g.Name), $"choice group on {name}");
        long lowestExtras = 0;
        for (var g = 0; g < groups.Count; g++)
        {
            lowestExtras += Group(errors, ids, $"{path}.choiceGroups[{g}]", groups[g], name, limits);
        }

        // The cheapest choices a caller could pick must not make the item cost less than nothing.
        if (item.PriceCents >= 0 && item.PriceCents + lowestExtras < 0)
        {
            errors.Add(new($"{path}.priceCents", $"With its cheapest choices, {name} would cost less than $0.00."));
        }
    }

    /// <returns>The most the options can take off the price: the most negative deltas, up to <see cref="ChoiceGroup.Max"/>.</returns>
    private static long Group(List<ValidationError> errors, HashSet<string> ids, string path, ChoiceGroup group, string itemName, MenuLimits limits)
    {
        var label = $"{Label(group.Name)} on {itemName}";
        Id(errors, ids, $"{path}.id", group.Id, MenuIds.Group);
        Name(errors, $"{path}.name", group.Name, limits, $"A choice group on {itemName} needs a name.");
        var options = group.Options ?? [];

        if (options.Count == 0)
        {
            errors.Add(new($"{path}.options", $"{label} has no options."));
        }
        else if (options.Count > limits.OptionsPerGroup)
        {
            errors.Add(new($"{path}.options", $"{label} can have at most {limits.OptionsPerGroup} options."));
        }

        if (group.Min < 0)
        {
            errors.Add(new($"{path}.min", $"{label}: the minimum cannot be below 0."));
        }

        if (group.Max < 1)
        {
            errors.Add(new($"{path}.max", $"{label}: the maximum must be at least 1."));
        }
        else if (group.Max < group.Min)
        {
            errors.Add(new($"{path}.max", $"{label}: the maximum ({group.Max}) is below the minimum ({group.Min})."));
        }
        else if (options.Count > 0 && group.Min > options.Count)
        {
            errors.Add(new($"{path}.min", $"{label}: the minimum ({group.Min}) is more than its {options.Count} options."));
        }

        Duplicates(errors, $"{path}.options", options.Select(o => o.Name), $"option in {label}");
        for (var o = 0; o < options.Count; o++)
        {
            var option = options[o];
            Id(errors, ids, $"{path}.options[{o}].id", option.Id, MenuIds.Option);
            Name(errors, $"{path}.options[{o}].name", option.Name, limits, $"An option in {label} needs a name.");
            if (Math.Abs(option.PriceDeltaCents) > limits.MaxPriceDeltaCents)
            {
                errors.Add(new($"{path}.options[{o}].priceDeltaCents", $"{Label(option.Name)} in {label} can change the price by at most {Money(limits.MaxPriceDeltaCents)}."));
            }
        }

        return options.Select(o => o.PriceDeltaCents).Where(d => d < 0).Order().Take(Math.Max(group.Max, 0)).Sum();
    }

    private static void Id(List<ValidationError> errors, HashSet<string> ids, string field, string? id, string kind)
    {
        if (!MenuIds.IsValid(id, kind))
        {
            errors.Add(new(field, $"'{id}' is not a valid id."));
        }
        else if (!ids.Add(id!))
        {
            errors.Add(new(field, $"The id '{id}' is used more than once."));
        }
    }

    private static void Name(List<ValidationError> errors, string field, string? name, MenuLimits limits, string missing)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            errors.Add(new(field, missing));
        }
        else if (name.Length > limits.NameMaxLength)
        {
            errors.Add(new(field, $"'{name[..20]}…' must be at most {limits.NameMaxLength} characters."));
        }
    }

    private static void Duplicates(List<ValidationError> errors, string field, IEnumerable<string?> names, string what)
    {
        foreach (var name in names.Where(n => !string.IsNullOrWhiteSpace(n)).GroupBy(n => n!.Trim(), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            errors.Add(new(field, $"There is more than one {what} named '{name.Key}'."));
        }
    }

    private static string Label(string? name) => string.IsNullOrWhiteSpace(name) ? "an unnamed entry" : $"'{name.Trim()}'";

    private static string Money(long cents) => (cents / 100m).ToString("$#,0.00", CultureInfo.InvariantCulture);
}
