using DispatchAi.Application.Menus;
using DispatchAi.Application.Tenancy;
using DispatchAi.Domain.Menus;
using DispatchAi.Infrastructure.Menus;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.IntegrationTests.Persistence;
using Microsoft.Extensions.Options;

namespace DispatchAi.IntegrationTests.Menus;

/// <summary>restaurant-menu task 1.2: the menu store (design M2) on DynamoDB Local.</summary>
public sealed class MenuStoreTests(DynamoDbTableFixture fixture) : IClassFixture<DynamoDbTableFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateOnly Today = new(2026, 11, 11);

    private DynamoMenuStore StoreFor(string tenantId)
    {
        var context = new TenantContext();
        context.Set(tenantId);
        var table = new TenantScopedTable(fixture.Client, context, Options.Create(new DynamoDbOptions { TableName = fixture.TableName }));
        return new DynamoMenuStore(table, new TenantKeys(context), TimeProvider.System);
    }

    private static string NewTenant() => $"tenant-menu-{Guid.NewGuid():N}";

    private static Menu Pizza(long price = 1200) => new(
    [
        new MenuCategory(MenuIds.New(MenuIds.Category), "Pizzas",
        [
            new MenuItem(MenuIds.New(MenuIds.Item), "Margherita pizza", "Tomato, mozzarella.", price, ["vegetarian"], true, null,
                [new ChoiceGroup(MenuIds.New(MenuIds.Group), "Size", 1, 1, [new(MenuIds.New(MenuIds.Option), "Small", 0), new(MenuIds.New(MenuIds.Option), "Large", 600)])]),
        ]),
    ]);

    private static long PriceOf(Menu menu) => menu.Items.Single().PriceCents;

    // --- the draft ---

    [Fact]
    public async Task A_new_restaurant_has_an_empty_draft_and_no_live_menu()
    {
        var store = StoreFor(NewTenant());

        var draft = await store.GetDraftAsync(Ct);

        Assert.Equal((0L, 0), (draft.Version, draft.Menu.Categories.Count));
        Assert.Null(await store.GetLiveAsync(Ct));
    }

    [Fact]
    public async Task The_draft_round_trips_and_a_stale_save_is_refused()
    {
        var store = StoreFor(NewTenant());
        var menu = Pizza();

        var saved = await store.SaveDraftAsync(menu, 0, "owner-1", Ct);
        await Assert.ThrowsAsync<MenuConflictException>(() => store.SaveDraftAsync(Pizza(1300), 0, "owner-2", Ct));

        var draft = await store.GetDraftAsync(Ct);
        Assert.Equal((1L, "owner-1"), (saved.Version, draft.UpdatedBy));
        Assert.Equal(1L, draft.Version);
        Assert.Equal(menu.Items.Single(), draft.Menu.Items.Single() with { Tags = menu.Items.Single().Tags, ChoiceGroups = menu.Items.Single().ChoiceGroups });
        Assert.Equal(menu.Items.Single().ChoiceGroups.Single().Options, draft.Menu.Items.Single().ChoiceGroups.Single().Options);
        Assert.Equal(1200, PriceOf(draft.Menu));
    }

    // --- publishing (spec "Unpublished change", "Publish") ---

    [Fact]
    public async Task Only_publishing_changes_the_live_menu()
    {
        var store = StoreFor(NewTenant());
        await store.SaveDraftAsync(Pizza(1200), 0, "owner-1", Ct);
        var first = await store.PublishAsync(1, "owner-1", keep: 20, Ct);

        await store.SaveDraftAsync(Pizza(1300), 1, "owner-1", Ct);
        Assert.Equal(1200, PriceOf((await store.GetLiveAsync(Ct))!.Menu));

        var second = await store.PublishAsync(2, "owner-2", keep: 20, Ct);

        var live = (await store.GetLiveAsync(Ct))!;
        Assert.Equal((1L, 2L), (first.Version, second.Version));
        Assert.Equal((2L, "owner-2", 1300L), (live.Version, live.PublishedBy, PriceOf(live.Menu)));
        Assert.Equal(1200, PriceOf((await store.GetVersionAsync(1, Ct))!.Menu));
        Assert.Equal([2L, 1L], (await store.ListVersionsAsync(Ct)).Select(v => v.Version));
    }

    [Fact]
    public async Task Publishing_an_older_draft_than_the_saved_one_is_refused()
    {
        var store = StoreFor(NewTenant());
        await store.SaveDraftAsync(Pizza(1200), 0, "owner-1", Ct);
        await store.SaveDraftAsync(Pizza(1300), 1, "owner-2", Ct);

        await Assert.ThrowsAsync<MenuConflictException>(() => store.PublishAsync(1, "owner-1", 20, Ct));

        Assert.Null(await store.GetLiveAsync(Ct));
    }

    [Fact]
    public async Task A_draft_is_published_once()
    {
        var store = StoreFor(NewTenant());
        await store.SaveDraftAsync(Pizza(), 0, "owner-1", Ct);
        await store.PublishAsync(1, "owner-1", 20, Ct);

        var ex = await Assert.ThrowsAsync<MenuConflictException>(() => store.PublishAsync(1, "owner-1", 20, Ct));

        Assert.Equal("This draft is already published.", ex.Message);
        Assert.Equal(1L, (await store.GetDraftAsync(Ct)).PublishedAs);
        await store.SaveDraftAsync(Pizza(1300), 1, "owner-1", Ct);
        Assert.Null((await store.GetDraftAsync(Ct)).PublishedAs); // a new edit is unpublished again
    }

    [Fact]
    public async Task Concurrent_publishes_have_one_winner_and_one_new_version()
    {
        var tenant = NewTenant();
        await StoreFor(tenant).SaveDraftAsync(Pizza(), 0, "owner-1", Ct);

        var attempts = await Task.WhenAll(Enumerable.Range(0, 6).Select(async i =>
        {
            try
            {
                await StoreFor(tenant).PublishAsync(1, $"owner-{i}", 20, Ct);
                return true;
            }
            catch (MenuConflictException)
            {
                return false;
            }
        }));

        Assert.Single(attempts, ok => ok);
        Assert.Equal([1L], (await StoreFor(tenant).ListVersionsAsync(Ct)).Select(v => v.Version));
    }

    [Fact]
    public async Task Only_the_newest_versions_are_kept()
    {
        var store = StoreFor(NewTenant());
        for (var v = 1; v <= 5; v++)
        {
            await store.SaveDraftAsync(Pizza(1000 + v), v - 1, "owner-1", Ct);
            await store.PublishAsync(v, "owner-1", keep: 3, Ct);
        }

        Assert.Equal([5L, 4L, 3L], (await store.ListVersionsAsync(Ct)).Select(v => v.Version));
        Assert.Null(await store.GetVersionAsync(2, Ct));
        Assert.Equal(1005, PriceOf((await store.GetLiveAsync(Ct))!.Menu));
    }

    // --- sold out (spec "Kitchen marks an item sold out", "Next day") ---

    [Fact]
    public async Task Sold_out_marks_last_for_the_local_day_only()
    {
        var store = StoreFor(NewTenant());

        await store.SetSoldOutAsync("it_aaaaaaaaaa", true, Today, Ct);
        await store.SetSoldOutAsync("it_bbbbbbbbbb", true, Today, Ct);
        await store.SetSoldOutAsync("it_aaaaaaaaaa", false, Today, Ct);

        Assert.Equal(["it_bbbbbbbbbb"], await store.GetSoldOutAsync(Today, Ct));
        Assert.Empty(await store.GetSoldOutAsync(Today.AddDays(1), Ct));

        await store.SetSoldOutAsync("it_cccccccccc", true, Today.AddDays(1), Ct);
        Assert.Equal(["it_cccccccccc"], await store.GetSoldOutAsync(Today.AddDays(1), Ct));
    }

    [Fact]
    public async Task Two_items_marked_at_once_are_both_kept()
    {
        var tenant = NewTenant();
        var ids = Enumerable.Range(0, 6).Select(_ => MenuIds.New(MenuIds.Item)).ToList();

        await Task.WhenAll(ids.Select(id => StoreFor(tenant).SetSoldOutAsync(id, true, Today, Ct)));

        Assert.Equal(ids.Order(), (await StoreFor(tenant).GetSoldOutAsync(Today, Ct)).Order());
    }

    [Fact]
    public async Task Marking_available_on_a_new_day_does_nothing()
    {
        var store = StoreFor(NewTenant());
        await store.SetSoldOutAsync("it_aaaaaaaaaa", true, Today, Ct);

        await store.SetSoldOutAsync("it_aaaaaaaaaa", false, Today.AddDays(1), Ct);

        Assert.Empty(await store.GetSoldOutAsync(Today.AddDays(1), Ct));
    }

    // --- tenancy and size ---

    [Fact]
    public async Task Menus_belong_to_one_restaurant()
    {
        var (a, b) = (NewTenant(), NewTenant());
        await StoreFor(a).SaveDraftAsync(Pizza(), 0, "owner-a", Ct);
        await StoreFor(a).PublishAsync(1, "owner-a", 20, Ct);

        Assert.Equal(0, (await StoreFor(b).GetDraftAsync(Ct)).Version);
        Assert.Null(await StoreFor(b).GetLiveAsync(Ct));
    }

    private static readonly string[] Food =
    [
        "chicken", "beef", "pork", "shrimp", "salmon", "tofu", "mushroom", "spinach", "tomato", "basil", "garlic", "onion", "pepper",
        "cheddar", "mozzarella", "parmesan", "feta", "olive", "lemon", "lime", "chili", "honey", "ginger", "rice", "noodles", "bread",
        "cream", "butter", "sauce", "grilled", "roasted", "fried", "crispy", "fresh", "spicy", "smoked", "house", "classic", "with",
        "and", "served", "on", "a", "bed", "of", "side", "salad", "fries", "dressing", "homemade", "sweet", "sour", "bacon", "avocado",
    ];

    /// <summary>
    /// A large menu: 500 items in 20 categories, each with a 25-word description and three choice groups of five options.
    /// <paramref name="realistic"/> words come from a food vocabulary and groups use the names real menus repeat (Size,
    /// Toppings, Extras); otherwise every word is random letters, which do not compress (a worst case).
    /// </summary>
    public static Menu Large(int items = 500, bool realistic = true)
    {
        var random = new Random(42);
        string Word() => realistic ? Food[random.Next(Food.Length)] : new string([.. Enumerable.Range(0, random.Next(3, 9)).Select(_ => (char)('a' + random.Next(26)))]);
        string Words(int n) => string.Join(' ', Enumerable.Range(0, n).Select(_ => Word()));
        string[] groups = ["Size", "Toppings", "Extras"];
        string[] options = ["Small", "Medium", "Large", "Extra large", "Family"];
        return new Menu(
        [
            .. Enumerable.Range(0, 20).Select(c => new MenuCategory(MenuIds.New(MenuIds.Category), $"Category {c} {Words(1)}",
            [
                .. Enumerable.Range(0, items / 20).Select(i => new MenuItem(MenuIds.New(MenuIds.Item), $"{Words(2)} {c}-{i}", Words(25), 500 + random.Next(3000), ["vegetarian"], true, null,
                [
                    .. Enumerable.Range(0, 3).Select(g => new ChoiceGroup(MenuIds.New(MenuIds.Group), realistic ? groups[g] : $"Group {g} {Words(1)}", g == 0 ? 1 : 0, g == 0 ? 1 : 3,
                        [.. Enumerable.Range(0, 5).Select(o => new ChoiceOption(MenuIds.New(MenuIds.Option), realistic ? (g == 0 ? options[o] : $"{Words(1)} {o}") : $"Option {o} {Words(1)}", o * 100))])),
                ])),
            ])),
        ]);
    }

    private static double CompressedKb(Menu menu)
    {
        try
        {
            return DynamoMenuStore.Encode(menu).B.Length / 1024.0;
        }
        catch (MenuTooLargeException ex)
        {
            return ex.CompressedBytes / 1024.0;
        }
    }

    [Fact]
    public void A_realistic_500_item_menu_fits_under_the_size_limit()
    {
        var realistic = CompressedKb(Large());
        var worst = CompressedKb(Large(realistic: false));

        TestContext.Current.TestOutputHelper?.WriteLine(
            $"500 items, 7,500 options, compressed: realistic wording {realistic:F1} KB; random letters {worst:F1} KB; limit {DynamoMenuStore.MaxCompressedBytes / 1024} KB.");
        Assert.True(realistic < DynamoMenuStore.MaxCompressedBytes / 1024.0, $"{realistic:F1} KB");
    }

    [Fact]
    public async Task A_menu_over_the_limit_is_refused_and_nothing_is_stored()
    {
        var store = StoreFor(NewTenant());

        await Assert.ThrowsAsync<MenuTooLargeException>(() => store.SaveDraftAsync(Large(20_000), 0, "owner-1", Ct));

        Assert.Equal(0, (await store.GetDraftAsync(Ct)).Version);
    }
}
