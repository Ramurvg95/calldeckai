using DispatchAi.Application.Ordering;
using DispatchAi.Domain.Menus;

namespace DispatchAi.UnitTests.Orders;

/// <summary>phone-ordering task 2.1: finding what the caller asked for (design P3).</summary>
public sealed class MenuMatcherTests
{
    private static ChoiceOption O(string name, long delta = 0) => new(MenuIds.New(MenuIds.Option), name, delta);

    private static MenuItem I(string name, params ChoiceGroup[] groups) => new(MenuIds.New(MenuIds.Item), name, null, 1000, [], true, null, groups);

    private static readonly ChoiceGroup Portion = new(MenuIds.New(MenuIds.Group), "Portion", 1, 1, [O("Single"), O("Family", 1200)]);
    private static readonly ChoiceGroup Spice = new(MenuIds.New(MenuIds.Group), "Spice level", 1, 1, [O("Mild"), O("Medium"), O("Hot")]);
    private static readonly ChoiceGroup DrinkSize = new(MenuIds.New(MenuIds.Group), "Drink size", 1, 1, [O("Regular"), O("Medium", 100)]);

    private static readonly Menu Menu = new(
    [
        new MenuCategory(MenuIds.New(MenuIds.Category), "Biryanis",
            [I("Chicken biryani", Portion, Spice), I("Mutton biryani", Portion, Spice), I("Veg biryani", Portion)]),
        new MenuCategory(MenuIds.New(MenuIds.Category), "Desserts", [I("Double ka meetha"), I("Crème brûlée")]),
        new MenuCategory(MenuIds.New(MenuIds.Category), "Drinks", [I("Mango lassi", DrinkSize), I("Sweet lassi")]),
    ]);

    private static string Name(ItemMatch match) => Assert.IsType<ItemMatch.Found>(match).Item.Name;

    [Theory]
    [InlineData("Chicken biryani", "Chicken biryani")]
    [InlineData("chicken BIRYANIS", "Chicken biryani")] // case and plural
    [InlineData("a mutton biryani please", "Mutton biryani")] // filler words
    [InlineData("mango", "Mango lassi")] // every word asked is in the name
    [InlineData("creme brulee", "Crème brûlée")] // accents
    [InlineData("double-ka-meetha", "Double ka meetha")] // punctuation
    public void An_item_is_found(string asked, string expected) => Assert.Equal(expected, Name(MenuMatcher.FindItem(Menu, asked)));

    [Fact]
    public void Equally_good_matches_are_ambiguous()
    {
        var match = Assert.IsType<ItemMatch.Ambiguous>(MenuMatcher.FindItem(Menu, "biryani"));

        Assert.Equal(["Chicken biryani", "Mutton biryani", "Veg biryani"], match.Items.Select(i => i.Name));
        Assert.IsType<ItemMatch.Ambiguous>(MenuMatcher.FindItem(Menu, "lassi"));
    }

    [Fact]
    public void A_dish_not_on_the_menu_is_missing_with_similar_items_never_guessed()
    {
        var match = Assert.IsType<ItemMatch.Missing>(MenuMatcher.FindItem(Menu, "chicken curry"));

        Assert.Equal(["Chicken biryani"], match.Similar.Select(i => i.Name));
        Assert.Empty(Assert.IsType<ItemMatch.Missing>(MenuMatcher.FindItem(Menu, "sushi")).Similar);
        Assert.Empty(Assert.IsType<ItemMatch.Missing>(MenuMatcher.FindItem(Menu, "  ")).Similar);
    }

    [Fact]
    public void Options_are_found_within_the_items_groups()
    {
        var biryani = Menu.Categories[0].Items[0];

        var family = Assert.IsType<OptionMatch.Found>(MenuMatcher.FindOption(biryani, "family"));
        var hot = Assert.IsType<OptionMatch.Found>(MenuMatcher.FindOption(biryani, "HOT"));

        Assert.Equal(("Portion", "Family"), (family.Group.Name, family.Option.Name));
        Assert.Equal(("Spice level", "Hot"), (hot.Group.Name, hot.Option.Name));
        Assert.IsType<OptionMatch.Missing>(MenuMatcher.FindOption(biryani, "extra large"));
    }

    [Fact]
    public void An_option_name_in_two_groups_is_ambiguous()
    {
        var item = I("Combo", Spice, DrinkSize);

        var match = Assert.IsType<OptionMatch.Ambiguous>(MenuMatcher.FindOption(item, "medium"));

        Assert.Equal(["Spice level", "Drink size"], match.Options.Select(o => o.Group.Name));
    }

    [Fact]
    public void Search_ranks_names_and_finds_by_category()
    {
        Assert.Equal("Chicken biryani", MenuMatcher.Search(Menu, "chicken biryani")[0].Item.Name);
        Assert.Equal(["Double ka meetha", "Crème brûlée"], MenuMatcher.Search(Menu, "desserts").Select(r => r.Item.Name));
        Assert.Equal(2, MenuMatcher.Search(Menu, "biryani", limit: 2).Count);
    }
}
