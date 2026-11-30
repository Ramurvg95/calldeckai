using System.Text.Json;
using DispatchAi.Domain.Menus;
using DispatchAi.Domain.Validation;

namespace DispatchAi.UnitTests.Menus;

/// <summary>category-choices task 1.1: choices set once on a category and used for each of its dishes.</summary>
public sealed class CategoryChoicesTests
{
    private static ChoiceOption Option(string name) => new(MenuIds.New(MenuIds.Option), name, 0);

    private static ChoiceGroup Spice(string name = "Spice level") =>
        new(MenuIds.New(MenuIds.Group), name, 1, 1, [Option("Mild"), Option("Medium"), Option("Hot"), Option("Extra hot")]);

    private static ChoiceGroup Portion() => new(MenuIds.New(MenuIds.Group), "Portion", 1, 1, [Option("Single"), Option("Family")]);

    private static MenuItem Dish(string name, params ChoiceGroup[] groups) => new(MenuIds.New(MenuIds.Item), name, null, 1400, [], true, null, groups);

    private static IReadOnlyList<string> GroupsOf(Menu menu, string dish) =>
        [.. menu.Items.Single(i => i.Name == dish).ChoiceGroups.Select(g => g.Name)];

    // spec "Biryani asks, dessert does not"
    [Fact]
    public void Every_dish_in_the_category_gets_its_choices_after_its_own_and_other_categories_get_none()
    {
        var menu = new Menu(
        [
            new MenuCategory(MenuIds.New(MenuIds.Category), "Biryani", [Dish("Chicken biryani", Portion()), Dish("Egg biryani")]) { ChoiceGroups = [Spice()] },
            new MenuCategory(MenuIds.New(MenuIds.Category), "Desserts", [Dish("Gulab jamun")]),
        ]).WithCategoryChoices();

        Assert.Equal(["Portion", "Spice level"], GroupsOf(menu, "Chicken biryani"));
        Assert.Equal(["Spice level"], GroupsOf(menu, "Egg biryani"));
        Assert.Empty(GroupsOf(menu, "Gulab jamun"));
        Assert.All(menu.Categories, c => Assert.Empty(c.ChoiceGroups)); // calls read dishes only
    }

    // spec "A dish opts out"
    [Fact]
    public void A_dish_that_opts_out_keeps_only_its_own_choices()
    {
        var korma = Dish("Paneer korma") with { SkipCategoryChoices = true };
        var menu = new Menu([new MenuCategory(MenuIds.New(MenuIds.Category), "Vegetarian", [korma]) { ChoiceGroups = [Spice()] }]).WithCategoryChoices();

        Assert.Empty(GroupsOf(menu, "Paneer korma"));
    }

    [Fact]
    public void A_dishs_own_group_of_the_same_name_wins()
    {
        var own = new ChoiceGroup(MenuIds.New(MenuIds.Group), " spice LEVEL ", 1, 1, [Option("Mild"), Option("Medium")]);
        var menu = new Menu([new MenuCategory(MenuIds.New(MenuIds.Category), "Biryani", [Dish("Kids biryani", own)]) { ChoiceGroups = [Spice()] }]).WithCategoryChoices();

        var group = Assert.Single(menu.Items.Single().ChoiceGroups);
        Assert.Equal(["Mild", "Medium"], group.Options.Select(o => o.Name));
    }

    [Fact]
    public void A_menu_saved_before_category_choices_reads_as_before()
    {
        const string old = """{"categories":[{"id":"ct_aaaaaaaaaa","name":"Biryani","items":[{"id":"it_aaaaaaaaaa","name":"Chicken biryani","description":null,"priceCents":1400,"tags":[],"available":true,"availableHours":null,"choiceGroups":[]}]}]}""";

        var menu = JsonSerializer.Deserialize<Menu>(old, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

        Assert.Empty(menu.Categories[0].ChoiceGroups);
        Assert.False(menu.Items.Single().SkipCategoryChoices);
        Assert.Empty(menu.WithCategoryChoices().Items.Single().ChoiceGroups);
    }

    [Fact]
    public void Category_choices_and_the_opt_out_round_trip_as_json()
    {
        var menu = new Menu([new MenuCategory(MenuIds.New(MenuIds.Category), "Biryani", [Dish("Korma") with { SkipCategoryChoices = true }]) { ChoiceGroups = [Spice()] }]);
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        var back = JsonSerializer.Deserialize<Menu>(JsonSerializer.Serialize(menu, options), options)!;

        Assert.Equal("Spice level", Assert.Single(back.Categories[0].ChoiceGroups).Name);
        Assert.True(back.Items.Single().SkipCategoryChoices);
    }

    // ---------- validation ----------

    private static IReadOnlyList<ValidationError> Validate(Menu menu) => MenuValidator.Validate(menu, new MenuLimits());

    [Fact]
    public void A_category_group_is_checked_like_a_dishs()
    {
        var empty = new ChoiceGroup(MenuIds.New(MenuIds.Group), "Spice level", 1, 1, []);
        var errors = Validate(new Menu([new MenuCategory(MenuIds.New(MenuIds.Category), "Biryani", [Dish("Chicken biryani")]) { ChoiceGroups = [empty, Spice("spice level")] }]));

        Assert.Contains(errors, e => e.Field == "categories[0].choiceGroups[0].options" && e.Message.Contains("'Spice level' on the 'Biryani' category has no options", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Field == "categories[0].choiceGroups");
    }

    [Fact]
    public void With_the_categorys_choices_a_dish_may_not_pass_the_group_limit()
    {
        var limits = new MenuLimits();
        var own = Enumerable.Range(0, limits.GroupsPerItem).Select(n => Spice($"Own {n}")).ToArray();
        var errors = Validate(new Menu([new MenuCategory(MenuIds.New(MenuIds.Category), "Biryani", [Dish("Big biryani", own)]) { ChoiceGroups = [Spice()] }]));

        Assert.Contains(errors, e => e.Field == "categories[0].items[0].choiceGroups" && e.Message.Contains("would have 11 choice groups", StringComparison.Ordinal));
    }

    [Fact]
    public void A_valid_menu_with_category_choices_has_no_errors() =>
        Assert.Empty(Validate(new Menu([new MenuCategory(MenuIds.New(MenuIds.Category), "Biryani", [Dish("Chicken biryani", Portion())]) { ChoiceGroups = [Spice()] }])));
}
