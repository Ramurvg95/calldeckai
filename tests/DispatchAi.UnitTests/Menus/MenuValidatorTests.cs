using DispatchAi.Domain.Menus;
using DispatchAi.Domain.Profiles;
using DispatchAi.Domain.Validation;

namespace DispatchAi.UnitTests.Menus;

/// <summary>restaurant-menu task 1.1: the menu model and its validation (design M1).</summary>
public sealed class MenuValidatorTests
{
    private static readonly MenuLimits Limits = new();

    private static ChoiceOption Option(string name, long delta = 0) => new(MenuIds.New(MenuIds.Option), name, delta);

    private static ChoiceGroup Size() => new(MenuIds.New(MenuIds.Group), "Size", 1, 1, [Option("Small"), Option("Medium", 300), Option("Large", 600)]);

    private static MenuItem Item(string name = "Margherita pizza", long price = 1200, params ChoiceGroup[] groups) =>
        new(MenuIds.New(MenuIds.Item), name, "Tomato, mozzarella, basil.", price, ["vegetarian"], true, null, groups);

    private static Menu MenuWith(params MenuItem[] items) => new([new MenuCategory(MenuIds.New(MenuIds.Category), "Pizzas", items)]);

    private static IReadOnlyList<ValidationError> Validate(Menu menu) => MenuValidator.Validate(menu, Limits);

    // --- spec: "Item with a required size" ---

    [Fact]
    public void An_item_with_a_required_size_is_valid()
    {
        var item = Item(groups: Size());

        Assert.Empty(Validate(MenuWith(item)));
        Assert.True(item.ChoiceGroups[0].Required);
        Assert.Equal([0L, 300L, 600L], item.ChoiceGroups[0].Options.Select(o => o.PriceDeltaCents));
    }

    [Fact]
    public void The_empty_menu_is_valid() => Assert.Empty(Validate(Menu.Empty));

    // --- spec: "Invalid choice group" ---

    [Fact]
    public void A_maximum_below_the_minimum_names_the_item_and_the_group()
    {
        var toppings = new ChoiceGroup(MenuIds.New(MenuIds.Group), "Toppings", 3, 2, [Option("Olives"), Option("Ham"), Option("Basil")]);

        var error = Assert.Single(Validate(MenuWith(Item(groups: toppings))));

        Assert.Equal("categories[0].items[0].choiceGroups[0].max", error.Field);
        Assert.Equal("'Toppings' on 'Margherita pizza': the maximum (2) is below the minimum (3).", error.Message);
    }

    [Fact]
    public void A_group_needs_options_and_enough_of_them()
    {
        var empty = new ChoiceGroup(MenuIds.New(MenuIds.Group), "Crust", 1, 1, []);
        var tooFew = new ChoiceGroup(MenuIds.New(MenuIds.Group), "Sauces", 3, 3, [Option("Garlic"), Option("Chili")]);

        var errors = Validate(MenuWith(Item(groups: [empty, tooFew])));

        Assert.Contains(errors, e => e.Field == "categories[0].items[0].choiceGroups[0].options" && e.Message == "'Crust' on 'Margherita pizza' has no options.");
        Assert.Contains(errors, e => e.Field == "categories[0].items[0].choiceGroups[1].min");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1_000_001)]
    public void A_price_out_of_range_is_refused(long price) =>
        Assert.Contains(Validate(MenuWith(Item(price: price))), e => e.Field == "categories[0].items[0].priceCents");

    [Fact]
    public void Choices_cannot_make_an_item_cost_less_than_nothing()
    {
        var discounts = new ChoiceGroup(MenuIds.New(MenuIds.Group), "Deals", 0, 2, [Option("Half off", -600), Option("Coupon", -500), Option("None")]);

        var error = Assert.Single(Validate(MenuWith(Item(price: 1000, groups: discounts))));

        Assert.Equal("With its cheapest choices, 'Margherita pizza' would cost less than $0.00.", error.Message);
        Assert.Empty(Validate(MenuWith(Item(price: 1100, groups: discounts))));
    }

    [Fact]
    public void Names_repeat_neither_in_a_category_nor_in_a_group()
    {
        var group = new ChoiceGroup(MenuIds.New(MenuIds.Group), "Size", 1, 1, [Option("Large"), Option("large ")]);

        var errors = Validate(MenuWith(Item("Calzone"), Item("calzone"), Item("Margherita pizza", groups: group)));

        Assert.Contains(errors, e => e.Field == "categories[0]" && e.Message == "There is more than one item in 'Pizzas' named 'Calzone'.");
        Assert.Contains(errors, e => e.Field == "categories[0].items[2].choiceGroups[0].options");
    }

    [Fact]
    public void Ids_are_valid_and_never_used_twice()
    {
        var item = Item();
        var twice = new Menu([new MenuCategory(MenuIds.New(MenuIds.Category), "Pizzas", [item, item with { Name = "Other" }])]);
        var bad = MenuWith(Item() with { Id = "item-1" });

        Assert.Contains(Validate(twice), e => e.Field == "categories[0].items[1].id" && e.Message.Contains("more than once", StringComparison.Ordinal));
        Assert.Contains(Validate(bad), e => e.Field == "categories[0].items[0].id");
    }

    [Fact]
    public void Tags_come_from_the_fixed_list_once_each()
    {
        var errors = Validate(MenuWith(Item() with { Tags = ["vegan", "vegan", "healthy"] }));

        Assert.Contains(errors, e => e.Message.StartsWith("'healthy' is not a menu tag.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("listed more than once", StringComparison.Ordinal));
    }

    [Fact]
    public void Text_has_limits_and_names_are_required()
    {
        var errors = Validate(MenuWith(Item(new string('x', 81)) with { Description = new string('y', 301) }, Item(" ")));

        Assert.Contains(errors, e => e.Field == "categories[0].items[0].name");
        Assert.Contains(errors, e => e.Field == "categories[0].items[0].description");
        Assert.Contains(errors, e => e.Field == "categories[0].items[1].name" && e.Message == "An item needs a name.");
    }

    [Fact]
    public void Available_hours_follow_the_opening_hours_rules()
    {
        var lunch = Item() with { AvailableHours = [new BusinessHours(DayOfWeek.Monday, new(14, 0), new(11, 0))] };

        Assert.Contains(Validate(MenuWith(lunch)), e => e.Field == "categories[0].items[0].availableHours[0]");
    }

    [Fact]
    public void Each_limit_is_enforced()
    {
        var small = new MenuLimits { Categories = 1, Items = 2, GroupsPerItem = 1, OptionsPerGroup = 2 };
        var group = new ChoiceGroup(MenuIds.New(MenuIds.Group), "Extras", 0, 3, [Option("A"), Option("B"), Option("C")]);
        var menu = new Menu(
        [
            new MenuCategory(MenuIds.New(MenuIds.Category), "One", [Item("A", groups: [group, Size()]), Item("B")]),
            new MenuCategory(MenuIds.New(MenuIds.Category), "Two", [Item("C")]),
        ]);

        var messages = MenuValidator.Validate(menu, small).Select(e => e.Message).ToList();

        Assert.Contains("At most 1 categories are allowed (there are 2).", messages);
        Assert.Contains("At most 2 items are allowed (there are 3).", messages);
        Assert.Contains("'A' can have at most 1 choice groups.", messages);
        Assert.Contains("'Extras' on 'A' can have at most 2 options.", messages);
    }

    [Fact]
    public void New_ids_have_their_kind_and_do_not_repeat()
    {
        var ids = Enumerable.Range(0, 1000).Select(_ => MenuIds.New(MenuIds.Item)).ToList();

        Assert.All(ids, id => Assert.True(MenuIds.IsValid(id, MenuIds.Item), id));
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.Ordinal).Count());
        Assert.False(MenuIds.IsValid(ids[0], MenuIds.Option));
    }
}
