using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DispatchAi.Domain.Menus;

namespace DispatchAi.Application.Menus;

public enum MenuImportMode
{
    /// <summary>The import becomes the whole draft.</summary>
    Replace,

    /// <summary>Categories and items are added to the draft; categories with the same name are joined.</summary>
    Add,
}

/// <param name="Row">The CSV line the problem is on (1 is the header); null for a problem of the whole menu.</param>
public sealed record MenuImportError(int? Row, string Message);

public sealed record MenuImportPreview(Menu Menu, int Categories, int Items, IReadOnlyList<MenuImportError> Errors);

/// <summary>
/// Reads a menu from CSV (restaurant-menu design M4): one row per item, columns <c>Category</c>, <c>Item</c>,
/// <c>Description</c>, <c>Price</c>, <c>Tags</c> and <c>Choices</c> in any order. Choices are written as
/// <c>Size*: Small, Medium +3.00 | Toppings (0-5): Olives +1.50</c>: <c>*</c> means pick exactly one, <c>(min-max)</c>
/// sets the range, and a group without either is optional with any number of picks. Pure: nothing is stored here.
/// </summary>
public static partial class MenuCsvImporter
{
    public const int MaxCsvLength = 1_000_000;

    private static readonly string[] Required = ["category", "item", "price"];
    private static readonly string[] Known = ["category", "item", "description", "price", "tags", "choices"];

    public static MenuImportPreview Import(string? csv, Menu draft, MenuImportMode mode, MenuLimits limits)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(limits);
        var errors = new List<MenuImportError>();
        if (string.IsNullOrWhiteSpace(csv))
        {
            return Fail(draft, "The file is empty.");
        }

        if (csv.Length > MaxCsvLength)
        {
            return Fail(draft, $"The file is too large (at most {MaxCsvLength / 1000} KB).");
        }

        var rows = Parse(csv, errors);
        if (rows.Count == 0)
        {
            return Fail(draft, "The file has no header row.");
        }

        var header = rows[0].Fields.Select(f => f.Trim().ToLowerInvariant()).ToList();
        foreach (var missing in Required.Where(r => !header.Contains(r)))
        {
            errors.Add(new(1, $"The column '{Title(missing)}' is missing."));
        }

        foreach (var unknown in header.Where(h => h.Length > 0 && !Known.Contains(h)))
        {
            errors.Add(new(1, $"'{unknown}' is not a column. Use: {string.Join(", ", Known.Select(Title))}."));
        }

        if (errors.Count > 0)
        {
            return new(draft, 0, 0, errors);
        }

        string Cell(Row row, string column) => header.IndexOf(column) is var i and >= 0 && i < row.Fields.Count ? row.Fields[i].Trim() : "";

        // Categories in order of first appearance; in add mode, the draft's come first and keep their items.
        var categories = mode == MenuImportMode.Add
            ? draft.Categories.Select(c => (c.Id, c.Name, Items: c.Items.ToList())).ToList()
            : [];
        var rowOf = new Dictionary<string, int>(StringComparer.Ordinal); // item id → CSV row, for the validator's errors

        foreach (var row in rows.Skip(1).Where(r => r.Fields.Any(f => f.Trim().Length > 0)))
        {
            var before = errors.Count;

            // An unquoted comma (often inside Choices) splits a cell, and the rest would be lost without a word.
            if (row.Fields.Skip(header.Count).Any(f => f.Trim().Length > 0))
            {
                errors.Add(new(row.Line, $"This row has more cells than the header ({row.Fields.Count} for {header.Count}). Put text with commas, such as the choices, in double quotes."));
                continue;
            }

            var categoryName = Cell(row, "category");
            var itemName = Cell(row, "item");
            if (categoryName.Length == 0)
            {
                errors.Add(new(row.Line, "The category is empty."));
            }

            if (itemName.Length == 0)
            {
                errors.Add(new(row.Line, "The item is empty."));
            }

            var price = Cents(Cell(row, "price"));
            if (price is null)
            {
                errors.Add(new(row.Line, $"Price '{Cell(row, "price")}' is not an amount such as 12.50."));
            }

            var tags = Tags(Cell(row, "tags"), row.Line, errors);
            var groups = Choices(Cell(row, "choices"), row.Line, errors);
            if (errors.Count > before)
            {
                continue;
            }

            var index = categories.FindIndex(c => string.Equals(c.Name, categoryName, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                categories.Add((MenuIds.New(MenuIds.Category), categoryName, []));
                index = categories.Count - 1;
            }

            var description = Cell(row, "description");
            var item = new MenuItem(MenuIds.New(MenuIds.Item), itemName, description.Length == 0 ? null : description, price!.Value, tags, true, null, groups);
            categories[index].Items.Add(item);
            rowOf[item.Id] = row.Line;
        }

        var menu = new Menu([.. categories.Select(c => new MenuCategory(c.Id, c.Name, c.Items))]);
        if (errors.Count == 0)
        {
            // The rules every menu follows (limits, repeated names, price ranges), reported on the row they come from.
            foreach (var error in MenuValidator.Validate(menu, limits))
            {
                errors.Add(new(RowFor(error.Field, menu, rowOf), error.Message));
            }
        }

        return new(menu, menu.Categories.Count, menu.Items.Count(), errors);
    }

    private static int? RowFor(string path, Menu menu, Dictionary<string, int> rowOf)
    {
        var match = ItemPath().Match(path);
        if (!match.Success)
        {
            return null;
        }

        var (c, i) = (int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture));
        return c < menu.Categories.Count && i < menu.Categories[c].Items.Count && rowOf.TryGetValue(menu.Categories[c].Items[i].Id, out var row) ? row : null;
    }

    /// <summary>"12.50", "$12.50", "12" or "+$3" to cents; null if it is not an amount with at most two decimals.</summary>
    public static long? Cents(string text)
    {
        var value = text.Replace("$", "", StringComparison.Ordinal).Trim();
        return value.Length > 0 && Amount().IsMatch(value) && decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount)
            ? (long)Math.Round(amount * 100m)
            : null;
    }

    private static List<string> Tags(string text, int line, List<MenuImportError> errors)
    {
        var tags = new List<string>();
        foreach (var raw in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var tag = raw.ToLowerInvariant().Replace(' ', '_').Replace('-', '_');
            if (!MenuTags.All.Contains(tag))
            {
                errors.Add(new(line, $"'{raw}' is not a tag. Use: {string.Join(", ", MenuTags.All)}."));
            }
            else if (!tags.Contains(tag))
            {
                tags.Add(tag);
            }
        }

        return tags;
    }

    /// <summary>Groups separated by "|": <c>Name[*][(min-max)]: Option [+price], …</c>.</summary>
    private static List<ChoiceGroup> Choices(string text, int line, List<MenuImportError> errors)
    {
        var groups = new List<ChoiceGroup>();
        foreach (var part in text.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var colon = part.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
            {
                errors.Add(new(line, $"Choices '{part}' need a group name and a colon, such as 'Size*: Small, Large +2.00'."));
                continue;
            }

            var head = GroupHead().Match(part[..colon].Trim());
            if (!head.Success)
            {
                errors.Add(new(line, $"'{part[..colon].Trim()}' is not a group name such as 'Size*' or 'Toppings (0-5)'."));
                continue;
            }

            var options = new List<ChoiceOption>();
            foreach (var raw in part[(colon + 1)..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var option = OptionText().Match(raw);
                var delta = option.Success && option.Groups["price"].Success ? Cents(option.Groups["price"].Value) : 0;

                // "Large +lots": a price change that is not an amount is a mistake, not part of the name.
                var badPrice = option.Success && !option.Groups["price"].Success && TrailingSign().IsMatch(raw);
                if (!option.Success || delta is null || badPrice)
                {
                    errors.Add(new(line, $"Option '{raw}' is not a name with an optional price change, such as 'Large +3.00'."));
                    continue;
                }

                options.Add(new ChoiceOption(MenuIds.New(MenuIds.Option), option.Groups["name"].Value.Trim(), delta.Value));
            }

            var name = head.Groups["name"].Value.Trim();
            var (min, max) = head.Groups["star"].Success
                ? (1, 1)
                : head.Groups["min"].Success
                    ? (int.Parse(head.Groups["min"].Value, CultureInfo.InvariantCulture), int.Parse(head.Groups["max"].Value, CultureInfo.InvariantCulture))
                    : (0, Math.Max(options.Count, 1));
            groups.Add(new ChoiceGroup(MenuIds.New(MenuIds.Group), name, min, max, options));
        }

        return groups;
    }

    private sealed record Row(int Line, List<string> Fields);

    /// <summary>RFC 4180: commas, double quotes with "" inside, and line breaks inside quotes. Line numbers count physical lines.</summary>
    private static List<Row> Parse(string csv, List<MenuImportError> errors)
    {
        var rows = new List<Row>();
        var fields = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        var line = 1;
        var rowStart = 1;
        for (var i = 0; i < csv.Length; i++)
        {
            var ch = csv[i];
            if (quoted)
            {
                if (ch == '"' && i + 1 < csv.Length && csv[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else if (ch == '"')
                {
                    quoted = false;
                }
                else
                {
                    if (ch == '\n')
                    {
                        line++;
                    }

                    field.Append(ch);
                }

                continue;
            }

            switch (ch)
            {
                case '"' when field.Length == 0:
                    quoted = true;
                    break;
                case ',':
                    fields.Add(field.ToString());
                    field.Clear();
                    break;
                case '\r':
                    break;
                case '\n':
                    fields.Add(field.ToString());
                    field.Clear();
                    rows.Add(new Row(rowStart, fields));
                    fields = [];
                    line++;
                    rowStart = line;
                    break;
                default:
                    field.Append(ch);
                    break;
            }
        }

        if (quoted)
        {
            errors.Add(new(rowStart, "A quoted field is not closed."));
        }

        if (field.Length > 0 || fields.Count > 0)
        {
            fields.Add(field.ToString());
            rows.Add(new Row(rowStart, fields));
        }

        return rows;
    }

    private static MenuImportPreview Fail(Menu draft, string message) => new(draft, 0, 0, [new MenuImportError(null, message)]);

    private static string Title(string column) => char.ToUpperInvariant(column[0]) + column[1..];

    [GeneratedRegex(@"^categories\[(\d+)\]\.items\[(\d+)\]")]
    private static partial Regex ItemPath();

    [GeneratedRegex(@"^[+-]?\d{1,7}(\.\d{1,2})?$")]
    private static partial Regex Amount();

    [GeneratedRegex(@"^(?<name>[^*()]+?)\s*(?:(?<star>\*)|\(\s*(?<min>\d+)\s*-\s*(?<max>\d+)\s*\))?$")]
    private static partial Regex GroupHead();

    [GeneratedRegex(@"\s[+-]\S*$")]
    private static partial Regex TrailingSign();

    [GeneratedRegex(@"^(?<name>.+?)(?:\s+(?<price>[+-]\$?\d[\d.]*))?$")]
    private static partial Regex OptionText();
}
