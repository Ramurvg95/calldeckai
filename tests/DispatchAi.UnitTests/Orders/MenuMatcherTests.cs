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

    // --- call-quality: a variety that is a choice, and options said with the dish ---

    private static readonly ChoiceGroup Flavor = new(MenuIds.New(MenuIds.Group), "Flavor", 1, 1, [O("Mango"), O("Strawberry")]);
    private static readonly ChoiceGroup TeaStyle = new(MenuIds.New(MenuIds.Group), "Style", 1, 1, [O("Hot Tea"), O("Spiced Tea")]);
    private static readonly ChoiceGroup Seafood = new(MenuIds.New(MenuIds.Group), "Seafood", 1, 1, [O("Tuna"), O("Shrimp")]);
    private static readonly ChoiceGroup KadaiStyle = new(MenuIds.New(MenuIds.Group), "Style", 1, 1, [O("Chicken Kadai"), O("Chicken Tikka Kadai")]);
    private static readonly ChoiceGroup Size = new(MenuIds.New(MenuIds.Group), "Size", 1, 1, [O("Small"), O("Medium")]);

    private static readonly Menu House = new(
    [
        new MenuCategory(MenuIds.New(MenuIds.Category), "Beverages", [I("Lassi", Flavor), I("Tea (Pot)", TeaStyle)]),
        new MenuCategory(MenuIds.New(MenuIds.Category), "Sides", [I("Mango Chutney"), I("Mint Chutney")]),
        new MenuCategory(MenuIds.New(MenuIds.Category), "Seafood", [I("Vindaloo (Tuna or Shrimp)", Seafood)]),
        new MenuCategory(MenuIds.New(MenuIds.Category), "Chicken", [I("Chicken Kadai", KadaiStyle), I("Chicken Madras", Spice, Size)]),
    ]);

    [Theory] // found on a real call: "mango lassi" became Mango Chutney
    [InlineData("mango lassi", "Lassi")]
    [InlineData("strawberry lassi", "Lassi")]
    [InlineData("spiced tea", "Tea (Pot)")]
    [InlineData("mango chutney", "Mango Chutney")] // a real name still wins
    [InlineData("shrimp vindaloo", "Vindaloo (Tuna or Shrimp)")]
    public void A_variety_that_is_a_choice_finds_its_dish(string asked, string expected) => Assert.Equal(expected, Name(MenuMatcher.FindItem(House, asked)));

    [Fact]
    public void A_word_shared_by_two_dishes_and_their_choices_is_still_not_guessed() =>
        Assert.IsType<ItemMatch.Missing>(MenuMatcher.FindItem(House, "mango tea")); // no dish has both, as name or choice

    [Theory]
    [InlineData("Lassi", "mango lassi", "Mango")]
    [InlineData("Tea (Pot)", "spiced tea", "Spiced Tea")]
    [InlineData("Vindaloo (Tuna or Shrimp)", "shrimp vindaloo", "Shrimp")]
    [InlineData("Chicken Kadai", "chicken tikka kadai", "Chicken Tikka Kadai")] // the longest option that fits
    [InlineData("Chicken Kadai", "chicken kadai", "Chicken Kadai")]
    [InlineData("Lassi", "lassi", "")] // nothing said: the assistant asks
    [InlineData("Chicken Madras", "medium chicken madras", "")] // medium spice or medium size: never guessed
    [InlineData("Chicken Madras", "hot chicken madras", "Hot")]
    public void Options_said_with_the_dish_are_chosen(string item, string asked, string expected)
    {
        var dish = House.Categories.SelectMany(c => c.Items).Single(i => i.Name == item);

        Assert.Equal(expected, string.Join(", ", MenuMatcher.ImpliedOptions(dish, asked)));
    }
}
