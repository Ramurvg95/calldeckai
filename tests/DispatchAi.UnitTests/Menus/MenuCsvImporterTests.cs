using DispatchAi.Application.Menus;
using DispatchAi.Domain.Menus;

namespace DispatchAi.UnitTests.Menus;

/// <summary>restaurant-menu task 2.2: the CSV importer (design M4).</summary>
public sealed class MenuCsvImporterTests
{
    private static readonly MenuLimits Limits = new();

    private static MenuImportPreview Import(string csv, Menu? draft = null, MenuImportMode mode = MenuImportMode.Replace) =>
        MenuCsvImporter.Import(csv, draft ?? Menu.Empty, mode, Limits);

    private const string Header = "Category,Item,Description,Price,Tags,Choices\n";

    [Fact]
    public void Items_become_categories_in_order_with_prices_in_cents()
    {
        var preview = Import(Header +
            "Pizzas,Margherita pizza,\"Tomato, mozzarella\",12.50,vegetarian,\n" +
            "Drinks,Lemonade,,$3,,\n" +
            "Pizzas,Pepperoni pizza,,14,,\n");

        Assert.Empty(preview.Errors);
        Assert.Equal((2, 3), (preview.Categories, preview.Items));
        Assert.Equal(["Pizzas", "Drinks"], preview.Menu.Categories.Select(c => c.Name));
        var margherita = preview.Menu.Categories[0].Items[0];
        Assert.Equal(("Margherita pizza", "Tomato, mozzarella", 1250L), (margherita.Name, margherita.Description, margherita.PriceCents));
        Assert.Equal(["vegetarian"], margherita.Tags);
        Assert.Equal(300, preview.Menu.Categories[1].Items[0].PriceCents);
        Assert.Empty(MenuValidator.Validate(preview.Menu, Limits));
    }

    [Fact]
    public void The_choices_format_makes_required_ranged_and_optional_groups()
    {
        var preview = Import(Header + "Pizzas,Margherita pizza,,12,,\"Size*: Small, Medium +3.00, Large +6 | Toppings (0-5): Olives +1.50, Ham +$2.00 | Sauce: Garlic, Chili -0.50\"\n");

        Assert.Empty(preview.Errors);
        var groups = preview.Menu.Items.Single().ChoiceGroups;
        Assert.Equal(
            [("Size", 1, 1), ("Toppings", 0, 5), ("Sauce", 0, 2)],
            groups.Select(g => (g.Name, g.Min, g.Max)));
        Assert.Equal([("Small", 0L), ("Medium", 300L), ("Large", 600L)], groups[0].Options.Select(o => (o.Name, o.PriceDeltaCents)));
        Assert.Equal([("Olives", 150L), ("Ham", 200L)], groups[1].Options.Select(o => (o.Name, o.PriceDeltaCents)));
        Assert.Equal(-50, groups[2].Options[1].PriceDeltaCents);
    }

    // --- spec: "Import with an error" ---

    [Fact]
    public void Each_problem_names_its_row()
    {
        var preview = Import(Header +
            "Pizzas,Margherita pizza,,12,,\n" +
            "Pizzas,Calzone,,twelve,,\n" +
            "Pizzas,Lasagne,,11,healthy,\n" +
            ",Mystery,,4,,\n" +
            "Pizzas,Bianca,,10,,Size: \n" +
            "Pizzas,Diavola,,13,,Size*: Small, Large +lots\n" +
            "Pizzas,Funghi,,13,,\"Size*: Small, Large +lots\"\n");

        Assert.Equal(
        [
            (3, "Price 'twelve' is not an amount such as 12.50."),
            (4, "'healthy' is not a tag. Use: vegetarian, vegan, gluten_free, contains_nuts, spicy, halal, kosher, house_favourite."),
            (5, "The category is empty."),
            (7, "This row has more cells than the header (7 for 6). Put text with commas, such as the choices, in double quotes."),
            (8, "Option 'Large +lots' is not a name with an optional price change, such as 'Large +3.00'."),
        ],
            preview.Errors.Where(e => e.Row != 6).Select(e => (e.Row!.Value, e.Message)));
    }

    [Fact]
    public void Menu_rules_are_reported_on_the_row_they_come_from()
    {
        var preview = Import(Header + "Pizzas,Calzone,,10,,\nPizzas,Margherita pizza,,12,,\"Size (3-2): Small, Large\"\n");

        var error = Assert.Single(preview.Errors);
        Assert.Equal((3, "'Size' on 'Margherita pizza': the maximum (2) is below the minimum (3)."), (error.Row, error.Message));
    }

    [Fact]
    public void Quoted_fields_hold_commas_quotes_and_line_breaks()
    {
        var preview = Import(Header + "Pizzas,\"The \"\"Big\"\" one\",\"Line one,\nline two\",15,,\nDrinks,Cola,,2,,\n");

        Assert.Empty(preview.Errors);
        var big = preview.Menu.Categories[0].Items[0];
        Assert.Equal(("The \"Big\" one", "Line one,\nline two"), (big.Name, big.Description));
        Assert.Equal("Cola", preview.Menu.Categories[1].Items[0].Name);
    }

    [Fact]
    public void Rows_are_counted_as_lines_after_a_quoted_line_break()
    {
        var preview = Import(Header + "Pizzas,A,\"two\nlines\",10,,\nPizzas,B,,oops,,\n");

        Assert.Equal(4, Assert.Single(preview.Errors).Row);
    }

    [Fact]
    public void Missing_or_unknown_columns_are_named()
    {
        var preview = Import("Category,Item,Cost\nPizzas,A,10\n");

        Assert.Equal(["The column 'Price' is missing.", "'cost' is not a column. Use: Category, Item, Description, Price, Tags, Choices."], preview.Errors.Select(e => e.Message));
    }

    [Fact]
    public void Columns_can_be_in_any_order_and_any_case()
    {
        var preview = Import("price,ITEM,category\n9.99,Garlic bread,Starters\n");

        Assert.Empty(preview.Errors);
        Assert.Equal(("Starters", "Garlic bread", 999L), (preview.Menu.Categories[0].Name, preview.Menu.Items.Single().Name, preview.Menu.Items.Single().PriceCents));
    }

    [Fact]
    public void Add_joins_categories_by_name_and_keeps_the_draft()
    {
        var existing = Import(Header + "Pizzas,Margherita pizza,,12,,\n").Menu;

        var added = Import(Header + "pizzas,Calzone,,10,,\nDrinks,Cola,,2,,\n", existing, MenuImportMode.Add);
        var replaced = Import(Header + "Drinks,Cola,,2,,\n", existing, MenuImportMode.Replace);

        Assert.Empty(added.Errors);
        Assert.Equal(["Margherita pizza", "Calzone"], added.Menu.Categories[0].Items.Select(i => i.Name));
        Assert.Equal(existing.Items.Single().Id, added.Menu.Items.First().Id);
        Assert.Equal(["Drinks"], replaced.Menu.Categories.Select(c => c.Name));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void An_empty_file_is_refused(string csv) =>
        Assert.Equal("The file is empty.", Assert.Single(Import(csv).Errors).Message);

    [Theory]
    [InlineData("12.50", 1250L)]
    [InlineData("$12.50", 1250L)]
    [InlineData("12", 1200L)]
    [InlineData("+$3", 300L)]
    [InlineData("-0.5", -50L)]
    [InlineData("12.505", null)]
    [InlineData("1,000", null)]
    [InlineData("twelve", null)]
    public void Amounts_are_read_as_cents(string text, long? cents) => Assert.Equal(cents, MenuCsvImporter.Cents(text));
}
