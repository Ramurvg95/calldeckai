using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DispatchAi.Api.Webhooks;
using DispatchAi.Application.Tenancy;
using DispatchAi.Domain.Menus;
using DispatchAi.Domain.Profiles;
using DispatchAi.Domain.Telephony;
using DispatchAi.Infrastructure.Menus;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.Infrastructure.Profiles;
using DispatchAi.Infrastructure.Telephony;
using DispatchAi.IntegrationTests.Persistence;
using DispatchAi.IntegrationTests.Webhooks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DispatchAi.IntegrationTests.Ordering;

/// <summary>phone-ordering task 2.2: the order during a call, through the real webhook (design P3).</summary>
public sealed class OrderingToolTests(OrderingToolTests.Host host) : IClassFixture<OrderingToolTests.Host>
{
    private const string Secret = "ordering-test-secret-5a1c";
    private const string FixtureNumberId = "bafddeb0-34b2-4521-b1cc-e4f35b91a8ac";
    private static readonly string FixtureRoot = Path.Combine(AppContext.BaseDirectory, "Fixtures", "vapi");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IOptions<DynamoDbOptions> Options => Microsoft.Extensions.Options.Options.Create(new DynamoDbOptions { TableName = host.Table.TableName });

    private static TenantContext Context(string tenantId)
    {
        var context = new TenantContext();
        context.Set(tenantId);
        return context;
    }

    private DynamoMenuStore Menus(string tenantId)
    {
        var context = Context(tenantId);
        return new DynamoMenuStore(new TenantScopedTable(host.Table.Client, context, Options), new TenantKeys(context), TimeProvider.System);
    }

    // Every day, all day: the tests must not depend on the time they run.
    private static readonly IReadOnlyList<BusinessHours> Always = [.. Enum.GetValues<DayOfWeek>().Select(d => new BusinessHours(d, new(0, 0), new(23, 59)))];

    private static ChoiceOption O(string id, string name, long delta = 0) => new(id, name, delta);

    public static Menu HyderabadiMenu() => new(
    [
        new MenuCategory("ct_biryaniaaa", "Biryanis",
        [
            new MenuItem("it_chickenbir", "Chicken biryani", null, 1400, ["halal", "spicy"], true, null,
            [
                new ChoiceGroup("cg_portionaaa", "Portion", 1, 1, [O("op_singleaaaa", "Single"), O("op_familyaaaa", "Family", 1200)]),
                new ChoiceGroup("cg_spiceaaaaa", "Spice level", 1, 1, [O("op_mildaaaaaa", "Mild"), O("op_mediumaaaa", "Medium"), O("op_hotaaaaaaa", "Hot")]),
            ]),
            new MenuItem("it_vegbiryani", "Veg biryani", null, 1200, ["vegetarian"], true, null,
                [new ChoiceGroup("cg_portionbbb", "Portion", 1, 1, [O("op_singlebbbb", "Single"), O("op_familybbbb", "Family", 1000)])]),
        ]),
        new MenuCategory("ct_dessertaaa", "Desserts",
        [
            new MenuItem("it_meethaaaaa", "Double ka meetha", null, 600, [], true, null, []),
            new MenuItem("it_jamunaaaaa", "Gulab jamun", null, 500, [], true, null, []),
        ]),
        new MenuCategory("ct_drinksaaaa", "Drinks",
        [
            new MenuItem("it_lassiaaaaa", "Mango lassi", null, 450, ["vegetarian"], true, null,
                [new ChoiceGroup("cg_extrasaaaa", "Extras", 0, 2, [O("op_creamaaaaa", "Extra cream", 100), O("op_iceaaaaaaa", "No ice")])]),
        ]),
    ]);

    /// <summary>A restaurant with a number, a published menu and an 8.25% tax rate, and a started call.</summary>
    private async Task<(string TenantId, string NumberId, string CallId)> RestaurantCallAsync(Menu? menu = null, OrderingSettings? ordering = null, BusinessType type = BusinessType.Restaurant)
    {
        var tenantId = $"tenant-{Guid.NewGuid():N}";
        var numberId = Guid.NewGuid().ToString();
        var context = Context(tenantId);
        await new DynamoPhoneNumberStore(new PlatformTable(host.Table.Client, Options), context)
            .AssignAsync(new PhoneNumberAssignment("+1217" + Random.Shared.Next(2_000_000, 9_999_999), VapiTenantResolver.Provider, numberId), Ct);
        await new DynamoBusinessProfileStore(new TenantScopedTable(host.Table.Client, context, Options), new TenantKeys(context), TimeProvider.System).SaveAsync(
            new BusinessProfile("Hyderabadi House", "America/Chicago", Always, "", [], "Thanks for calling Hyderabadi House.", "", "",
                type == BusinessType.Restaurant ? [] : ["plumbing"])
            { BusinessType = type, Ordering = type == BusinessType.Restaurant ? ordering ?? new OrderingSettings { TaxRateBasisPoints = 825 } : null }, Ct);
        var menus = Menus(tenantId);
        await menus.SaveDraftAsync(menu ?? HyderabadiMenu(), 0, "owner", Ct);
        await menus.PublishAsync(1, "owner", 20, Ct);
        var callId = $"call-{Guid.NewGuid():N}";
        await PostAsync(Fixture("tool-call-and-end-call/0001-assistant-request.json", numberId, callId)); // records the type, as a real call does
        return (tenantId, numberId, callId);
    }

    private static string Fixture(string name, string numberId, string callId)
    {
        var body = JsonNode.Parse(File.ReadAllText(Path.Combine(FixtureRoot, name)))!;
        var fixtureCallId = body["message"]!["call"]!["id"]!.GetValue<string>();
        return body.ToJsonString().Replace(FixtureNumberId, numberId, StringComparison.Ordinal).Replace(fixtureCallId, callId, StringComparison.Ordinal);
    }

    private async Task<JsonElement> PostAsync(string body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, VapiWebhookEndpoint.Path) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Add(VapiWebhookOptions.SecretHeaderName, Secret);
        using var response = await host.Client.SendAsync(request, Ct);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();
    }

    /// <summary>Calls one tool on the call and returns its answer (result JSON, or the error text as "error").</summary>
    private async Task<JsonNode> ToolAsync(string numberId, string callId, string tool, object? arguments = null)
    {
        var node = JsonNode.Parse(Fixture("tool-call-and-end-call/0003-tool-calls.json", numberId, callId))!;
        node["message"]!["toolCallList"] = new JsonArray(new JsonObject
        {
            ["id"] = $"tc-{Guid.NewGuid():N}",
            ["type"] = "function",
            ["function"] = new JsonObject { ["name"] = tool, ["arguments"] = JsonSerializer.SerializeToNode(arguments ?? new { }) },
        });
        var entry = (await PostAsync(node.ToJsonString())).GetProperty("results")[0];
        return entry.TryGetProperty("result", out var result) ? JsonNode.Parse(result.GetString()!)! : new JsonObject { ["error"] = entry.GetProperty("error").GetString() };
    }

    private static string Say(JsonNode answer) => answer["say"]?.GetValue<string>() ?? answer["error"]!.GetValue<string>();

    // --- spec: "Missing size" ---

    [Fact]
    public async Task A_required_choice_is_asked_and_nothing_added()
    {
        var (_, number, call) = await RestaurantCallAsync();

        var answer = await ToolAsync(number, call, "add_item", new { item = "chicken biryani", quantity = 2 });
        var review = await ToolAsync(number, call, "review_order");

        Assert.Equal("ask", answer["action"]!.GetValue<string>());
        Assert.Equal("Portion is required for Chicken biryani: Single, Family (+$12.00). Ask which, then call add_item again with it.", Say(answer));
        Assert.Equal("empty", review["action"]!.GetValue<string>());
    }

    [Fact]
    public async Task An_item_with_its_choices_is_added_and_priced_by_the_server()
    {
        var (_, number, call) = await RestaurantCallAsync();

        var answer = await ToolAsync(number, call, "add_item", new { item = "chicken biryanis", quantity = 2, choices = new[] { "family", "hot" }, note = "no onions" });

        Assert.Equal("updated", answer["action"]!.GetValue<string>());
        Assert.Equal("L1: 2 × Chicken biryani (Family, Hot), note: no onions, $52.00", answer["line"]!.GetValue<string>());
        Assert.Equal("$52.00", answer["subtotal"]!.GetValue<string>());
    }

    // --- spec: "Sold out", "Not on the menu" ---

    [Fact]
    public async Task A_sold_out_item_is_refused_with_alternatives()
    {
        var (tenant, number, call) = await RestaurantCallAsync();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("America/Chicago")).DateTime);
        await Menus(tenant).SetSoldOutAsync("it_meethaaaaa", true, today, Ct);

        var answer = await ToolAsync(number, call, "add_item", new { item = "double ka meetha" });

        Assert.Equal("not_available", answer["action"]!.GetValue<string>());
        Assert.Equal("Say Double ka meetha is sold out today. Offer: Gulab jamun.", Say(answer));
    }

    [Fact]
    public async Task A_dish_not_on_the_menu_is_refused_and_similar_ones_offered()
    {
        var (_, number, call) = await RestaurantCallAsync();

        var curry = await ToolAsync(number, call, "add_item", new { item = "chicken curry" });
        var sushi = await ToolAsync(number, call, "add_item", new { item = "sushi" });

        Assert.Equal("Say 'chicken curry' is not on the menu. Offer: Chicken biryani.", Say(curry));
        Assert.Equal("not_on_menu", sushi["action"]!.GetValue<string>());
    }

    [Fact]
    public async Task An_ambiguous_name_is_asked()
    {
        var (_, number, call) = await RestaurantCallAsync();

        var answer = await ToolAsync(number, call, "add_item", new { item = "biryani" });

        Assert.Equal("Ask which one: Chicken biryani ($14.00), or Veg biryani ($12.00).", Say(answer));
    }

    [Fact]
    public async Task Too_many_picks_or_an_unknown_choice_is_refused()
    {
        var (_, number, call) = await RestaurantCallAsync();

        var twoSizes = await ToolAsync(number, call, "add_item", new { item = "veg biryani", choices = new[] { "single", "family" } });
        var unknown = await ToolAsync(number, call, "add_item", new { item = "mango lassi", choices = "extra sugar" });

        Assert.Equal("Portion for Veg biryani allows at most 1; the caller chose 2. Ask which to keep.", Say(twoSizes));
        Assert.StartsWith("'extra sugar' is not a choice for Mango lassi. The choices are: Extras: Extra cream, No ice.", Say(unknown), StringComparison.Ordinal);
    }

    // --- change, remove, review ---

    [Fact]
    public async Task Lines_are_changed_and_removed_by_id_and_the_review_reads_server_totals()
    {
        var (_, number, call) = await RestaurantCallAsync();
        await ToolAsync(number, call, "add_item", new { item = "chicken biryani", quantity = 1, choices = new[] { "single", "mild" } });
        await ToolAsync(number, call, "add_item", new { item = "veg biryani", choices = new[] { "single" } });
        await ToolAsync(number, call, "add_item", new { item = "mango lassi", quantity = 2, choices = new[] { "extra cream" } });

        var changed = await ToolAsync(number, call, "change_item", new { line = "L1", quantity = 2, choices = new[] { "family", "medium" } });
        var removed = await ToolAsync(number, call, "remove_item", new { line = "l2" });
        var missing = await ToolAsync(number, call, "remove_item", new { line = "L9" });
        var review = await ToolAsync(number, call, "review_order");

        Assert.Equal("L1: 2 × Chicken biryani (Family, Medium), $52.00", changed["line"]!.GetValue<string>());
        Assert.Equal(["L1: 2 × Chicken biryani (Family, Medium), $52.00", "L3: 2 × Mango lassi (Extra cream), $11.00"], removed["lines"]!.AsArray().Select(l => l!.GetValue<string>()));
        Assert.Equal("error", missing["action"]!.GetValue<string>());
        // $63.00 at 8.25% = $5.1975 → $5.20
        Assert.Equal("L1: 2 × Chicken biryani (Family, Medium), $52.00. L3: 2 × Mango lassi (Extra cream), $11.00. Subtotal $63.00, tax $5.20, total $68.20.",
            review["readBack"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_repeated_delivery_of_one_add_adds_once()
    {
        var (_, number, call) = await RestaurantCallAsync();
        var node = JsonNode.Parse(Fixture("tool-call-and-end-call/0003-tool-calls.json", number, call))!;
        node["message"]!["toolCallList"] = new JsonArray(new JsonObject
        {
            ["id"] = "tc-same",
            ["type"] = "function",
            ["function"] = new JsonObject { ["name"] = "add_item", ["arguments"] = new JsonObject { ["item"] = "gulab jamun" } },
        });

        await PostAsync(node.ToJsonString());
        await PostAsync(node.ToJsonString());
        var review = await ToolAsync(number, call, "review_order");

        Assert.Equal("L1: 1 × Gulab jamun, $5.00. Subtotal $5.00, tax $0.41, total $5.41.", review["readBack"]!.GetValue<string>());
    }

    [Fact]
    public async Task Too_many_items_for_a_phone_order_are_refused()
    {
        var (_, number, call) = await RestaurantCallAsync(ordering: new OrderingSettings { MaxItems = 3 });

        var answer = await ToolAsync(number, call, "add_item", new { item = "gulab jamun", quantity = 4 });

        Assert.Equal("too_large", answer["action"]!.GetValue<string>());
    }

    // --- spec: "Menu changes during a call" ---

    [Fact]
    public async Task A_call_keeps_the_menu_version_it_started_with()
    {
        var (tenant, number, call) = await RestaurantCallAsync();
        var menus = Menus(tenant);
        var repriced = HyderabadiMenu() with
        {
            Categories = [.. HyderabadiMenu().Categories.Select(c => c with { Items = [.. c.Items.Select(i => i with { PriceCents = i.PriceCents + 1000 })] })],
        };
        await menus.SaveDraftAsync(repriced, 1, "owner", Ct);
        await menus.PublishAsync(2, "owner", 20, Ct);

        var answer = await ToolAsync(number, call, "add_item", new { item = "gulab jamun" });

        Assert.Equal("L1: 1 × Gulab jamun, $5.00", answer["line"]!.GetValue<string>()); // version 1's price, not version 2's $15.00
    }

    // --- not taking orders; other business types ---

    [Fact]
    public async Task A_restaurant_not_accepting_orders_says_so()
    {
        var (_, number, call) = await RestaurantCallAsync(ordering: new OrderingSettings { AcceptingOrders = false });

        var answer = await ToolAsync(number, call, "add_item", new { item = "gulab jamun" });

        Assert.Equal("not_taking_orders", answer["action"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_home_services_call_cannot_use_the_ordering_tools()
    {
        var (_, number, call) = await RestaurantCallAsync(type: BusinessType.HomeServices);

        var answer = await ToolAsync(number, call, "add_item", new { item = "gulab jamun" });

        Assert.Equal("That action is not available for this business.", answer["error"]!.GetValue<string>());
    }

    [Fact]
    public async Task Search_lists_matches_with_prices_choices_and_sold_out()
    {
        var (_, number, call) = await RestaurantCallAsync();

        var answer = await ToolAsync(number, call, "search_menu", new { query = "biryani" });

        var first = answer["items"]![0]!;
        Assert.Equal(("Chicken biryani", "$14.00"), (first["name"]!.GetValue<string>(), first["price"]!.GetValue<string>()));
        Assert.Equal("Portion (required): Single, Family (+$12.00); Spice level (required): Mild, Medium, Hot", first["choices"]!.GetValue<string>());
        Assert.Equal(2, answer["items"]!.AsArray().Count);
    }

    public sealed class Host : IAsyncLifetime
    {
        private readonly WebApplicationFactory<Program> _root = new();
        private WebApplicationFactory<Program>? _app;

        public DynamoDbTableFixture Table { get; } = new();

        public VapiWebhookTests.LogCapture Logs { get; } = new();

        public HttpClient Client { get; private set; } = null!;

        public async ValueTask InitializeAsync()
        {
            await Table.InitializeAsync();
            _app = _root.WithWebHostBuilder(web =>
            {
                web.UseSetting("Vapi:WebhookSecret", Secret);
                web.UseSetting("Vapi:PublicBaseUrl", "https://example-tunnel.trycloudflare.com/");
                web.UseSetting("DynamoDb:ServiceUrl", Table.ServiceUrl);
                web.UseSetting("DynamoDb:TableName", Table.TableName);
                web.ConfigureLogging(logging => logging.AddProvider(Logs));
            });
            Client = _app.CreateClient();
        }

        public async ValueTask DisposeAsync()
        {
            Client?.Dispose();
            if (_app is not null)
            {
                await _app.DisposeAsync();
            }

            await _root.DisposeAsync();
            await Table.DisposeAsync();
        }
    }
}
