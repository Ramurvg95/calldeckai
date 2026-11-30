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
using Microsoft.Extensions.DependencyInjection;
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
    private async Task<(string TenantId, string NumberId, string CallId)> RestaurantCallAsync(
        Menu? menu = null, OrderingSettings? ordering = null, BusinessType type = BusinessType.Restaurant, IReadOnlyList<BusinessHours>? hours = null)
    {
        var tenantId = $"tenant-{Guid.NewGuid():N}";
        var numberId = Guid.NewGuid().ToString();
        var context = Context(tenantId);
        await new DynamoPhoneNumberStore(new PlatformTable(host.Table.Client, Options), context)
            .AssignAsync(new PhoneNumberAssignment("+1217" + Random.Shared.Next(2_000_000, 9_999_999), VapiTenantResolver.Provider, numberId), Ct);
        await new DynamoBusinessProfileStore(new TenantScopedTable(host.Table.Client, context, Options), new TenantKeys(context), TimeProvider.System).SaveAsync(
            new BusinessProfile("Hyderabadi House", "America/Chicago", hours ?? Always, "", [], "Thanks for calling Hyderabadi House.", "", "",
                type == BusinessType.Restaurant ? [] : ["plumbing"])
            {
                BusinessType = type,
                Ordering = type == BusinessType.Restaurant ? ordering ?? new OrderingSettings { TaxRateBasisPoints = 825 } : null,
                NotificationEmails = [Kitchen(tenantId)],
            }, Ct);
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
    private async Task<JsonNode> ToolAsync(string numberId, string callId, string tool, object? arguments = null, string? callerNumber = null)
    {
        var body = Fixture("tool-call-and-end-call/0003-tool-calls.json", numberId, callId);
        if (callerNumber is not null)
        {
            body = body.Replace("\\u002B15555550123", callerNumber, StringComparison.Ordinal).Replace("+15555550123", callerNumber, StringComparison.Ordinal);
        }

        var node = JsonNode.Parse(body)!;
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
        Assert.Equal(
            "Portion is required for Chicken biryani: Single, Family (+$12.00). Ask which, then call add_item again with it. "
            + "Pass only an option the caller names; if their answer does not name one (\"just one\" is a quantity), ask again with the options.",
            Say(answer));
        Assert.Equal("empty", review["action"]!.GetValue<string>());
    }

    // call-polish task 1.2, spec "A quantity is not a portion" (call E-104: "only 1 mutton biryani" became Single).
    [Fact]
    public async Task A_quantity_is_not_taken_for_a_portion()
    {
        var (_, number, call) = await RestaurantCallAsync();

        // The caller says "I need only 1": the assistant passes the quantity and no portion.
        var answer = await ToolAsync(number, call, "add_item", new { item = "veg biryani", quantity = 1 });
        var review = await ToolAsync(number, call, "review_order");

        Assert.Equal("ask", answer["action"]!.GetValue<string>());
        Assert.Contains("Single, Family (+$10.00)", Say(answer), StringComparison.Ordinal);
        Assert.Contains("Pass only an option the caller names", Say(answer), StringComparison.Ordinal);
        Assert.Contains("\"just one\" is a quantity", Say(answer), StringComparison.Ordinal);
        Assert.Equal("empty", review["action"]!.GetValue<string>()); // nothing recorded until a portion is named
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
        await Menus(tenant).SetSoldOutAsync("it_meethaaaaa", true, Today, Ct);

        var answer = await ToolAsync(number, call, "add_item", new { item = "double ka meetha" });

        Assert.Equal("not_available", answer["action"]!.GetValue<string>());
        Assert.Equal("Say Double ka meetha is sold out today. Offer: Gulab jamun.", Say(answer));
    }

    // call-quality: a real call asked for "mango lassi" and got Mango Chutney; options said with the dish are chosen.
    [Fact]
    public async Task A_variety_said_with_the_dish_is_found_and_chosen()
    {
        var menu = new Menu(
        [
            new MenuCategory("ct_drinksbbbb", "Beverages",
                [new MenuItem("it_lassibbbbb", "Lassi", null, 350, ["vegetarian"], true, null,
                    [new ChoiceGroup("cg_flavorbbbb", "Flavor", 1, 1, [O("op_mangobbbbb", "Mango"), O("op_strawbbbbb", "Strawberry")])])]),
            new MenuCategory("ct_sidesbbbbb", "Sides", [new MenuItem("it_chutneybbb", "Mango Chutney", null, 180, ["vegetarian"], true, null, [])]),
        ]);
        var (_, number, call) = await RestaurantCallAsync(menu: menu);

        var lassi = await ToolAsync(number, call, "add_item", new { item = "mango lassi" });
        var biryaniCall = await RestaurantCallAsync();
        var biryani = await ToolAsync(biryaniCall.NumberId, biryaniCall.CallId, "add_item", new { item = "family hot chicken biryani" });

        Assert.Equal(("updated", "L1: 1 × Lassi (Mango), $3.50"), (lassi["action"]!.GetValue<string>(), lassi["line"]!.GetValue<string>()));
        Assert.Equal("L1: 1 × Chicken biryani (Family, Hot), $26.00", biryani["line"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_dish_not_on_the_menu_is_refused_and_similar_ones_offered()
    {
        var (_, number, call) = await RestaurantCallAsync();

        var curry = await ToolAsync(number, call, "add_item", new { item = "chicken curry" });
        var sushi = await ToolAsync(number, call, "add_item", new { item = "sushi" });

        Assert.Equal("Say 'chicken curry' is not on the menu, and ask which of these they would like: Chicken biryani. Add nothing until the caller names one.", Say(curry));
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
        Assert.Equal(0, answer["more"]!.GetValue<int>());
        Assert.Equal("Name these dishes with their prices only, no descriptions or choices. Describe a dish or its choices only when the caller asks. Never invent others.", Say(answer));
    }

    // call-polish task 1.1, spec "What are the options": a search that matches no dish gives the categories.
    [Fact]
    public async Task A_broad_question_gets_the_categories_never_no_menu()
    {
        var (_, number, call) = await RestaurantCallAsync();

        var answer = await ToolAsync(number, call, "search_menu", new { query = "what are the options you have" });

        Assert.Equal(("results", 0), (answer["action"]!.GetValue<string>(), answer["items"]!.AsArray().Count));
        Assert.Equal(["Biryanis", "Desserts", "Drinks"], answer["categories"]!.AsArray().Select(c => c!.GetValue<string>()));
        Assert.Equal("No dish is called that. The full menu is in your instructions: name these categories and ask which they would like to hear about. Never say the menu is unavailable.", Say(answer));
    }

    // order-call-steps task 2.1, spec "What biryanis do you have": at most four, and how many more.
    [Fact]
    public async Task A_menu_question_gets_four_dishes_and_how_many_more()
    {
        string[] names = ["Chicken biryani", "Mutton biryani", "Veg biryani", "Egg biryani", "Prawn biryani", "Paneer biryani"];
        var menu = new Menu([new MenuCategory("ct_biryaniaaa", "Biryanis",
            [.. names.Select((n, i) => new MenuItem($"it_biryani{i:D4}", n, "Slow-cooked with saffron rice.", 1200 + i * 100, [], true, null, []))])]);
        var (_, number, call) = await RestaurantCallAsync(menu);

        var answer = await ToolAsync(number, call, "search_menu", new { query = "what biryanis do you have" });

        Assert.Equal(names[..4], answer["items"]!.AsArray().Select(i => i!["name"]!.GetValue<string>()));
        Assert.Equal(2, answer["more"]!.GetValue<int>());
        Assert.Equal("Name these dishes with their prices only, no descriptions or choices, say there are 2 more and offer them. Describe a dish or its choices only when the caller asks. Never invent others.", Say(answer));
    }

    // ========== task 3.1: placing (design P5) ==========

    private async Task<JsonNode> ReadyAsync(string number, string call)
    {
        await ToolAsync(number, call, "add_item", new { item = "chicken biryani", quantity = 2, choices = new[] { "family", "hot" } });
        await ToolAsync(number, call, "add_item", new { item = "mango lassi" });
        return await ToolAsync(number, call, "review_order");
    }

    /// <summary>A place_order call as the assistant makes it once every question is answered (order-call-steps S1).</summary>
    private static object Place(string name = "Priya", bool agreed = true, string pickup = "asap", string? phone = null, bool consent = true)
    {
        var arguments = new Dictionary<string, object> { ["name"] = name, ["callerAgreed"] = agreed, ["pickup"] = pickup, ["textConfirmation"] = consent };
        if (phone is null)
        {
            arguments["callbackConfirmed"] = true; // the caller confirmed the number they are calling from
        }
        else
        {
            arguments["phone"] = phone;
        }

        return arguments;
    }

    private async Task<Application.Conversations.Conversation?> ConversationOfAsync(string tenantId, string callId)
    {
        var claim = (await host.Table.Client.GetItemAsync(new Amazon.DynamoDBv2.Model.GetItemRequest
        {
            TableName = host.Table.TableName,
            Key = new() { ["PK"] = new() { S = PlatformTable.CallPrefix + callId }, ["SK"] = new() { S = "CALL" } },
            ConsistentRead = true,
        }, Ct)).Item;
        var context = Context(tenantId);
        return await new Infrastructure.Conversations.DynamoConversationStore(
            new TenantScopedTable(host.Table.Client, context, Options), new PlatformTable(host.Table.Client, Options), new TenantKeys(context), context)
            .GetAsync(claim["ConversationId"].S, Ct);
    }

    private async Task<Domain.Orders.PlacedOrder?> OrderOfAsync(string tenantId, string callId)
    {
        var claim = (await host.Table.Client.GetItemAsync(new Amazon.DynamoDBv2.Model.GetItemRequest
        {
            TableName = host.Table.TableName,
            Key = new() { ["PK"] = new() { S = PlatformTable.CallPrefix + callId }, ["SK"] = new() { S = "CALL" } },
            ConsistentRead = true,
        }, Ct)).Item;
        var context = Context(tenantId);
        var conversations = new Infrastructure.Conversations.DynamoConversationStore(
            new TenantScopedTable(host.Table.Client, context, Options), new PlatformTable(host.Table.Client, Options), new TenantKeys(context), context);
        var conversation = await conversations.GetAsync(claim["ConversationId"].S, Ct);
        return conversation?.OrderId is { } id
            ? await new Infrastructure.Ordering.DynamoOrderStore(new TenantScopedTable(host.Table.Client, context, Options), new TenantKeys(context)).GetAsync(id, Ct)
            : null;
    }

    // spec: "Order placed"
    [Fact]
    public async Task An_agreed_order_is_placed_with_a_number_and_a_pickup_time()
    {
        var (tenant, number, call) = await RestaurantCallAsync();
        await ReadyAsync(number, call);

        var answer = await ToolAsync(number, call, "place_order", Place());

        // 2 × ($14 + $12) + $4.50 = $56.50; tax 8.25% = $4.66; total $61.16. Nov 10 is day 314 (314 mod 26 = 2: C).
        // Ready 20 minutes after 6:00 PM.
        Assert.Equal(("placed", "C-101", "$61.16", "6:20 PM"), (answer["action"]!.GetValue<string>(), answer["number"]!.GetValue<string>(), answer["total"]!.GetValue<string>(), answer["pickup"]!.GetValue<string>()));
        Assert.Contains("\"C, one zero one\"", Say(answer), StringComparison.Ordinal);
        var order = await OrderOfAsync(tenant, call);
        Assert.NotNull(order);
        Assert.Equal(("C-101", "Priya", 2, 6116L, 1L, true), (order.Number, order.CustomerName, order.Lines.Count, order.Totals.TotalCents, order.MenuVersion, order.TextConsent));
    }

    [Fact]
    public async Task The_caller_id_is_the_number_unless_another_is_given()
    {
        var (tenant, number, call) = await RestaurantCallAsync();
        await ReadyAsync(number, call);

        await ToolAsync(number, call, "place_order", Place());

        Assert.Matches(@"^\+\d{10,15}$", (await OrderOfAsync(tenant, call))!.CustomerPhone);
    }

    // spec: "Changed after the read-back"
    [Fact]
    public async Task A_change_after_the_read_back_needs_a_new_read_back()
    {
        var (_, number, call) = await RestaurantCallAsync();
        await ReadyAsync(number, call);
        await ToolAsync(number, call, "add_item", new { item = "gulab jamun" });

        var refused = await ToolAsync(number, call, "place_order", Place());
        await ToolAsync(number, call, "review_order");
        var placed = await ToolAsync(number, call, "place_order", Place());

        Assert.Equal(("not_placed", "not_reviewed"), (refused["action"]!.GetValue<string>(), refused["reason"]!.GetValue<string>()));
        Assert.Equal("placed", placed["action"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(false, "Priya", "not_agreed")]
    [InlineData(true, "the caller", "name")]
    [InlineData(true, "", "name")]
    public async Task Agreement_and_a_real_name_are_required(bool agreed, string name, string reason)
    {
        var (_, number, call) = await RestaurantCallAsync();
        await ReadyAsync(number, call);

        var answer = await ToolAsync(number, call, "place_order", Place(name, agreed));

        Assert.Equal(reason, answer["reason"]!.GetValue<string>());
    }

    // spec: "Too late"; ordering-hours spec "Within the last-order margin": no items once the last order time has passed.
    [Fact]
    public async Task Too_late_for_the_kitchen()
    {
        // Open until 6:10 PM; the last order is 15 minutes before closing, so at 6:00 PM ordering is closed.
        var (_, number, call) = await RestaurantCallAsync(hours: [new(DayOfWeek.Tuesday, new(11, 0), new(18, 10))]);

        var add = await ToolAsync(number, call, "add_item", new { item = "mango lassi" });
        var place = await ToolAsync(number, call, "place_order", Place());

        Assert.Equal("ordering_closed", add["action"]!.GetValue<string>());
        Assert.StartsWith("Phone orders are closed for today. They open again on Tuesday at 11:00 AM.", Say(add), StringComparison.Ordinal);
        Assert.Equal("not_placed", place["action"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_last_order_time_applies_even_when_pickup_would_fit()
    {
        // Closes 6:25 PM; last orders 30 minutes before (5:55 PM). The items were taken at 5:50 PM; at 6:00 PM a 6:20 PM
        // pickup still fits before closing, but ordering has closed during the call.
        var (_, number, call) = await RestaurantCallAsync(
            ordering: new OrderingSettings { TaxRateBasisPoints = 825, LastOrderMinutesBeforeClose = 30 },
            hours: [new(DayOfWeek.Tuesday, new(11, 0), new(18, 25))]);
        var at6pm = host.Clock.Now;
        try
        {
            host.Clock.Now = at6pm.AddMinutes(-10);
            await ReadyAsync(number, call);
        }
        finally
        {
            host.Clock.Now = at6pm;
        }

        var answer = await ToolAsync(number, call, "place_order", Place());

        Assert.Equal("ordering_closed", answer["reason"]!.GetValue<string>());
        Assert.StartsWith("Phone orders are closed for today.", Say(answer), StringComparison.Ordinal);
    }

    // ordering-hours spec "Before opening": the manager's 2:05 PM call, here 6:00 PM with dinner from 6:30 PM.
    [Fact]
    public async Task Before_opening_no_items_are_taken_and_the_opening_time_is_given()
    {
        var (_, number, call) = await RestaurantCallAsync(hours: [new(DayOfWeek.Tuesday, new(18, 30), new(21, 0))]);

        var add = await ToolAsync(number, call, "add_item", new { item = "mango lassi" });
        var place = await ToolAsync(number, call, "place_order", Place(pickup: "7:30 PM"));

        Assert.Equal("ordering_closed", add["action"]!.GetValue<string>());
        Assert.StartsWith("Phone orders open today at 6:30 PM. Tell the caller this, take no items", Say(add), StringComparison.Ordinal);
        Assert.Equal("not_placed", place["action"]!.GetValue<string>());
    }

    // ordering-hours spec "Ahead allowed" and "Ahead not allowed, a later time asked".
    [Theory]
    [InlineData(true, "asap", "placed 6:50 PM")]
    [InlineData(true, "7:30 PM", "placed 7:30 PM")]
    [InlineData(true, "6:40 PM", "too_late")] // before opening plus preparation
    public async Task Orders_ahead_are_taken_for_after_opening_when_allowed(bool ahead, string pickup, string expected)
    {
        var (_, number, call) = await RestaurantCallAsync(
            ordering: new OrderingSettings { TaxRateBasisPoints = 825, AcceptOrdersAhead = ahead },
            hours: [new(DayOfWeek.Tuesday, new(18, 30), new(21, 0))]);
        await ReadyAsync(number, call);

        var answer = await ToolAsync(number, call, "place_order", Place(pickup: pickup));

        Assert.Equal(expected, answer["action"]!.GetValue<string>() == "placed" ? $"placed {answer["pickup"]!.GetValue<string>()}" : answer["reason"]!.GetValue<string>());
    }

    // pickup-times: a real call before opening said "6 30" for the evening; it was read as 6:30 AM and refused, and the
    // assistant then invented limits. It is 6:00 PM, phone orders open at 6:30 PM, preparation 20 minutes.
    [Theory]
    [InlineData("7:30", "placed 7:30 PM")]
    [InlineData("7 30", "placed 7:30 PM")]
    [InlineData("730", "placed 7:30 PM")]
    [InlineData("7.30", "placed 7:30 PM")]
    [InlineData("7:30 p.m.", "placed 7:30 PM")]
    [InlineData("8 PM", "placed 8:00 PM")]
    [InlineData("19:30", "placed 7:30 PM")]
    [InlineData("6:40", "too_late possible from 6:50 PM until 9:00 PM")] // the evening, but before opening plus preparation
    [InlineData("9:30", "too_late possible from 6:50 PM until 9:00 PM")] // after closing
    public async Task Clock_times_are_understood_as_callers_say_them_and_a_refusal_gives_both_limits(string pickup, string expected)
    {
        var (_, number, call) = await RestaurantCallAsync(
            ordering: new OrderingSettings { TaxRateBasisPoints = 825, AcceptOrdersAhead = true },
            hours: [new(DayOfWeek.Tuesday, new(18, 30), new(21, 0))]);
        await ReadyAsync(number, call);

        var answer = await ToolAsync(number, call, "place_order", Place(pickup: pickup));

        var got = answer["action"]!.GetValue<string>() == "placed"
            ? $"placed {answer["pickup"]!.GetValue<string>()}"
            : $"{answer["reason"]!.GetValue<string>()} {System.Text.RegularExpressions.Regex.Match(Say(answer), "possible from [0-9:]+ [AP]M until [0-9:]+ [AP]M").Value}";
        Assert.Equal(expected, got);
        if (answer["action"]!.GetValue<string>() != "placed")
        {
            Assert.Contains("When they name a time, call place_order again with it", Say(answer), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Without_orders_ahead_a_later_time_is_refused_while_closed()
    {
        var (_, number, call) = await RestaurantCallAsync(hours: [new(DayOfWeek.Tuesday, new(18, 30), new(21, 0))]);
        var at6pm = host.Clock.Now;
        try
        {
            host.Clock.Now = at6pm.AddHours(1); // 7:00 PM: open, the order is taken
            await ReadyAsync(number, call);
        }
        finally
        {
            host.Clock.Now = at6pm; // 6:00 PM: closed, before the opening
        }

        var answer = await ToolAsync(number, call, "place_order", Place(pickup: "7:30 PM"));

        Assert.Equal("ordering_closed", answer["reason"]!.GetValue<string>());
        Assert.StartsWith("Phone orders open today at 6:30 PM.", Say(answer), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("17:00", "too_late")] // before now + preparation
    [InlineData("18:10", "too_late")] // only 10 minutes away
    [InlineData("23:55", "placed")] // the last 5-minute step of a day open until 23:59
    [InlineData("23:59", "too_late")] // rounds up to midnight: tomorrow (order-call-steps S7)
    [InlineData("7:30 PM", "placed")]
    [InlineData("tomorrow", "too_late")]
    public async Task A_chosen_pickup_time_must_be_possible_today(string pickup, string expected)
    {
        var (_, number, call) = await RestaurantCallAsync();
        await ReadyAsync(number, call);

        var answer = await ToolAsync(number, call, "place_order", Place(pickup: pickup));

        Assert.Equal(expected, answer["action"]!.GetValue<string>() == "placed" ? "placed" : answer["reason"]!.GetValue<string>());
    }

    // call-quality: a real call said "1 30" for "in 30 minutes" and ended with no order. It is 6:00 PM; preparation 20 minutes.
    [Theory]
    [InlineData("in 30 minutes", "placed 6:30 PM")]
    [InlineData("half an hour", "placed 6:30 PM")]
    [InlineData("in an hour", "placed 7:00 PM")]
    [InlineData("in 18 minutes", "placed 6:20 PM")] // just under the preparation time: the earliest
    [InlineData("in 10 minutes", "too_late possible from 6:20 PM until 11:55 PM")]
    [InlineData("1 30", "too_late possible from 6:20 PM until 11:55 PM")] // 1:30 PM has passed: refused with real times to offer
    public async Task Minutes_from_now_are_understood_and_a_refusal_offers_a_real_time(string pickup, string expected)
    {
        var (_, number, call) = await RestaurantCallAsync();
        await ReadyAsync(number, call);

        var answer = await ToolAsync(number, call, "place_order", Place(pickup: pickup));

        var got = answer["action"]!.GetValue<string>() == "placed"
            ? $"placed {answer["pickup"]!.GetValue<string>()}"
            : $"{answer["reason"]!.GetValue<string>()} {System.Text.RegularExpressions.Regex.Match(Say(answer), "possible from [0-9:]+ [AP]M until [0-9:]+ [AP]M").Value}";
        Assert.Equal(expected, got);
    }

    [Fact]
    public async Task Limits_and_sold_out_since_the_read_back_are_checked()
    {
        var (tenant, number, call) = await RestaurantCallAsync(ordering: new OrderingSettings { TaxRateBasisPoints = 825, MaxTotalCents = 5_000 });
        await ReadyAsync(number, call);
        var tooLarge = await ToolAsync(number, call, "place_order", Place());

        var (tenant2, number2, call2) = await RestaurantCallAsync();
        await ReadyAsync(number2, call2);
        await Menus(tenant2).SetSoldOutAsync("it_lassiaaaaa", true, Today, Ct);
        var soldOut = await ToolAsync(number2, call2, "place_order", Place());

        Assert.Equal("too_large", tooLarge["reason"]!.GetValue<string>());
        Assert.Equal("sold_out", soldOut["reason"]!.GetValue<string>());
        Assert.StartsWith("Mango lassi sold out during the call.", Say(soldOut), StringComparison.Ordinal);
        Assert.Null(await OrderOfAsync(tenant, call));
    }

    [Fact]
    public async Task One_order_per_call_even_when_placed_twice()
    {
        var (_, number, call) = await RestaurantCallAsync();
        await ReadyAsync(number, call);

        var first = await ToolAsync(number, call, "place_order", Place());
        var second = await ToolAsync(number, call, "place_order", Place());

        Assert.Equal(first["number"]!.GetValue<string>(), second["number"]!.GetValue<string>());
    }

    [Fact]
    public async Task Placing_at_the_same_moment_makes_one_order()
    {
        var (_, number, call) = await RestaurantCallAsync();
        await ReadyAsync(number, call);

        var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => ToolAsync(number, call, "place_order", Place())));

        Assert.Single(answers.Where(a => a["action"]!.GetValue<string>() == "placed").Select(a => a["number"]!.GetValue<string>()).Distinct());
    }

    // Found in task 5.1: an attempt that read the session after another's claim, but before its order was saved,
    // claimed again and made a second order. Many rounds, as it depends on timing.
    [Fact]
    public async Task Placing_at_the_same_moment_never_makes_two_orders()
    {
        for (var round = 0; round < 10; round++)
        {
            var (tenant, number, call) = await RestaurantCallAsync();
            await ReadyAsync(number, call);

            var answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => ToolAsync(number, call, "place_order", Place())));

            var placed = answers.Where(a => a["action"]!.GetValue<string>() == "placed").Select(a => a["number"]!.GetValue<string>()).Distinct().ToList();
            Assert.True(placed.Count == 1, $"round {round}: {string.Join(", ", placed)}");
            Assert.Single(EmailsOf(tenant));
        }
    }

    // An attempt cut off between its claim and its save (its tool budget ended) is finished by the next one.
    [Fact]
    public async Task A_claimed_order_that_was_never_saved_is_finished_by_the_next_attempt()
    {
        var (tenant, number, call) = await RestaurantCallAsync();
        await ReadyAsync(number, call);
        var conversationId = (await ConversationOfAsync(tenant, call))!.Id;
        var context = Context(tenant);
        var sessions = new Infrastructure.Ordering.DynamoOrderSessionStore(new TenantScopedTable(host.Table.Client, context, Options), new TenantKeys(context), TimeProvider.System);
        var stored = (await sessions.GetAsync(conversationId, Ct))!;
        Assert.True(await sessions.SaveAsync(conversationId, stored.Session with { PlacedOrderId = "claimed0000000000000000000000001" }, stored.Version, Ct));

        var answer = await ToolAsync(number, call, "place_order", Place());

        Assert.Equal(("placed", "C-101"), (answer["action"]!.GetValue<string>(), answer["number"]!.GetValue<string>()));
        Assert.Equal("claimed0000000000000000000000001", (await OrderOfAsync(tenant, call))!.OrderId);
    }

    [Fact]
    public async Task Concurrent_numbers_are_never_the_same()
    {
        var tenant = $"tenant-{Guid.NewGuid():N}";
        var context = Context(tenant);
        var store = new Infrastructure.Ordering.DynamoOrderStore(new TenantScopedTable(host.Table.Client, context, Options), new TenantKeys(context));

        var numbers = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => store.NextSequenceAsync(Today, Ct)));
        var tomorrow = await store.NextSequenceAsync(Today.AddDays(1), Ct);

        Assert.Equal(Enumerable.Range(1, 20).Select(n => (long)n), numbers.Order());
        Assert.Equal(1, tomorrow); // each day starts again
        Assert.NotEqual(Domain.Orders.OrderNumbers.For(Today, 1), Domain.Orders.OrderNumbers.For(Today.AddDays(1), 1));
    }

    // spec: "Two restaurants at once"
    [Fact]
    public async Task Each_restaurant_numbers_its_own_orders()
    {
        var (_, numberA, callA) = await RestaurantCallAsync();
        var (_, numberB, callB) = await RestaurantCallAsync();
        await ReadyAsync(numberA, callA);
        await ReadyAsync(numberB, callB);

        var a = await ToolAsync(numberA, callA, "place_order", Place());
        var b = await ToolAsync(numberB, callB, "place_order", Place());

        Assert.Equal(("C-101", "C-101"), (a["number"]!.GetValue<string>(), b["number"]!.GetValue<string>()));
    }

    // ========== order-call-steps task 1.1: the caller's answers before placing (S1, S2) ==========

    private static string[] Missing(JsonNode answer) => [.. answer["missing"]!.AsArray().Select(m => m!.GetValue<string>())];

    // spec: "Placed without asking" (found on the owner's real call B, 2026-11-12)
    [Fact]
    public async Task An_order_placed_without_asking_is_refused_naming_every_question()
    {
        var (tenant, number, call) = await RestaurantCallAsync();
        await ReadyAsync(number, call);

        var answer = await ToolAsync(number, call, "place_order", new { name = "Ram", callerAgreed = true });

        Assert.Equal(("not_placed", "missing_answers"), (answer["action"]!.GetValue<string>(), answer["reason"]!.GetValue<string>()));
        Assert.Equal(["callback", "pickup", "text"], Missing(answer));
        Assert.Equal(
            "Before placing the order, ask the caller: whether the number they are calling from is the best callback number (callbackConfirmed true, or the number they give as phone); "
            + "when they would like to pick it up, as soon as possible or a time today (pickup); whether they would like a text confirmation (textConfirmation true or false). "
            + "Then call place_order again with their answers.",
            Say(answer));
        Assert.Null(await OrderOfAsync(tenant, call));
        Assert.Empty(EmailsOf(tenant));
    }

    [Theory]
    [InlineData("callback")]
    [InlineData("pickup")]
    [InlineData("text")]
    public async Task Each_missing_answer_alone_is_refused(string left)
    {
        var (tenant, number, call) = await RestaurantCallAsync();
        await ReadyAsync(number, call);
        var arguments = new Dictionary<string, object> { ["name"] = "Ram", ["callerAgreed"] = true, ["callbackConfirmed"] = true, ["pickup"] = "asap", ["textConfirmation"] = false };
        arguments.Remove(left switch { "callback" => "callbackConfirmed", "pickup" => "pickup", _ => "textConfirmation" });

        var answer = await ToolAsync(number, call, "place_order", arguments);

        Assert.Equal([left], Missing(answer));
        Assert.Null(await OrderOfAsync(tenant, call));
    }

    [Theory]
    [InlineData("\"yes\"")]
    [InlineData("1")]
    [InlineData("null")]
    public async Task A_text_answer_that_is_not_true_or_false_is_asked_again(string value)
    {
        var (_, number, call) = await RestaurantCallAsync();
        await ReadyAsync(number, call);
        var arguments = JsonNode.Parse($$"""{ "name": "Ram", "callerAgreed": true, "callbackConfirmed": true, "pickup": "asap", "textConfirmation": {{value}} }""");

        var answer = await ToolAsync(number, call, "place_order", arguments);

        Assert.Equal(["text"], Missing(answer));
    }

    // spec: "Questions named after the read-back" (order-call-steps task 1.2)
    [Fact]
    public async Task The_read_back_names_the_questions_that_come_next()
    {
        var (_, number, call) = await RestaurantCallAsync();

        var review = await ReadyAsync(number, call);

        Assert.Equal("review", review["action"]!.GetValue<string>());
        Assert.Equal(
            "Read readBack to the caller word for word, then ask if it is all correct. If they change anything, update it and call review_order again. "
            + "When they agree, ask these one at a time, waiting for each answer before the next, and each only once: "
            + "1. the name for the order; 2. whether the number they are calling from is the best callback number; "
            + "3. when they would like to pick it up, as soon as possible or a time today; 4. whether they would like a text confirmation. "
            + "Only after all four answers, call place_order with callerAgreed true and their answers.",
            Say(review));
    }

    // order-call-steps task 4.2 (S7): a requested time is rounded up to 5 minutes, as "asap" is.
    [Theory]
    [InlineData("7:03 PM", "7:05 PM")]
    [InlineData("19:03", "7:05 PM")]
    [InlineData("7:30 PM", "7:30 PM")]
    [InlineData("7:56 PM", "8:00 PM")]
    public async Task A_requested_pickup_time_is_rounded_up_to_five_minutes(string requested, string expected)
    {
        var (tenant, number, call) = await RestaurantCallAsync();
        await ReadyAsync(number, call);

        var answer = await ToolAsync(number, call, "place_order", Place(pickup: requested));

        Assert.Equal(("placed", expected), (answer["action"]!.GetValue<string>(), answer["pickup"]!.GetValue<string>()));
        Assert.Contains($"ready at {expected} (say this time exactly)", Say(answer), StringComparison.Ordinal);
        Assert.Equal(expected, (await OrderOfAsync(tenant, call))!.PickupLocal.ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task A_time_that_rounds_past_closing_is_refused()
    {
        // Tuesday, open until 6:58 PM; 6:56 PM fits as asked, but rounds up to 7:00 PM, after closing.
        var (_, number, call) = await RestaurantCallAsync(hours: [new BusinessHours(DayOfWeek.Tuesday, new(11, 0), new(18, 58))]);
        await ReadyAsync(number, call);

        var answer = await ToolAsync(number, call, "place_order", Place(pickup: "6:56 PM"));

        Assert.Equal("not_placed", answer["action"]!.GetValue<string>());
    }

    // spec: "All answered"
    [Fact]
    public async Task All_answered_with_no_text_places_for_asap_at_the_calling_number()
    {
        var (tenant, number, call) = await RestaurantCallAsync();
        await ReadyAsync(number, call);

        var answer = await ToolAsync(number, call, "place_order", new { name = "Ram", callerAgreed = true, callbackConfirmed = true, pickup = "asap", textConfirmation = false });

        Assert.Equal(("placed", "6:20 PM"), (answer["action"]!.GetValue<string>(), answer["pickup"]!.GetValue<string>()));
        var order = (await OrderOfAsync(tenant, call))!;
        Assert.Equal((false, (await ConversationOfAsync(tenant, call))!.CallerNumber), (order.TextConsent, order.CustomerPhone));
        var text = await RecordAsync(tenant, call, Application.Notifications.NotificationKind.OrderConfirmation);
        Assert.Equal(Application.Notifications.NotificationService.NoConsent, text.Reason);
    }

    // spec: "Another number given"
    [Fact]
    public async Task Another_number_given_is_the_callback_and_gets_the_text()
    {
        var (tenant, number, call) = await RestaurantCallAsync();
        var phone = UniquePhone();
        await ReadyAsync(number, call);

        var answer = await ToolAsync(number, call, "place_order", new { name = "Ram", callerAgreed = true, phone, pickup = "7:00 PM", textConfirmation = true });

        Assert.Equal(("placed", "7:00 PM"), (answer["action"]!.GetValue<string>(), answer["pickup"]!.GetValue<string>()));
        Assert.Equal(phone, (await OrderOfAsync(tenant, call))!.CustomerPhone);
        Assert.Single(host.Texts.Sent, t => t.To == phone);
    }

    // ========== task 4.1: the assistant request (design P2) ==========

    private async Task<(IReadOnlyList<string> Tools, string Prompt)> AssistantAsync(string numberId)
    {
        var model = (await PostAsync(Fixture("tool-call-and-end-call/0001-assistant-request.json", numberId, $"call-{Guid.NewGuid():N}")))
            .GetProperty("assistant").GetProperty("model");
        var tools = model.GetProperty("tools").EnumerateArray()
            .Select(t => t.GetProperty("type").GetString() == "function" ? t.GetProperty("function").GetProperty("name").GetString()! : t.GetProperty("type").GetString()!).ToList();
        return (tools, model.GetProperty("messages")[0].GetProperty("content").GetString()!);
    }

    private async Task<JsonElement> AssistantFromAsync(string numberId, string callerNumber) =>
        (await PostAsync(Fixture("tool-call-and-end-call/0001-assistant-request.json", numberId, $"call-{Guid.NewGuid():N}")
            .Replace("\\u002B15555550123", callerNumber, StringComparison.Ordinal) // JSON writes "+" as \u002B
            .Replace("+15555550123", callerNumber, StringComparison.Ordinal))).GetProperty("assistant");

    private static string PromptOf(JsonElement assistant) => assistant.GetProperty("model").GetProperty("messages")[0].GetProperty("content").GetString()!;

    // call-quality: a returning caller is offered the name of their last order, at that restaurant only.
    [Fact]
    public async Task A_returning_caller_is_offered_their_name_and_nobody_else_is()
    {
        var (_, number, call) = await RestaurantCallAsync();
        await ReadyAsync(number, call);
        Assert.Equal("placed", (await ToolAsync(number, call, "place_order", Place(name: "Priya")))["action"]!.GetValue<string>());
        var other = await RestaurantCallAsync();

        var again = PromptOf(await AssistantFromAsync(number, "+15555550123"));
        var stranger = PromptOf(await AssistantFromAsync(number, "+15555550199"));
        var elsewhere = PromptOf(await AssistantFromAsync(other.NumberId, "+15555550123"));

        Assert.Contains("ordered here before, under the name \"Priya\". When you ask for the name, ask \"Is this order for Priya again?\"", again, StringComparison.Ordinal);
        Assert.DoesNotContain("ordered here before", stranger, StringComparison.Ordinal);
        Assert.DoesNotContain("ordered here before", elsewhere, StringComparison.Ordinal); // another restaurant never sees it
    }

    [Fact]
    public async Task A_new_name_on_the_next_order_replaces_the_old_one()
    {
        var (_, number, first) = await RestaurantCallAsync();
        await ReadyAsync(number, first);
        await ToolAsync(number, first, "place_order", Place(name: "Priya"));
        var second = $"call-{Guid.NewGuid():N}";
        await PostAsync(Fixture("tool-call-and-end-call/0001-assistant-request.json", number, second));
        await ReadyAsync(number, second);
        await ToolAsync(number, second, "place_order", Place(name: "Ravi"));

        Assert.Contains("\"Is this order for Ravi again?\"", PromptOf(await AssistantFromAsync(number, "+15555550123")), StringComparison.Ordinal);
    }

    // call-quality: a restaurant's calls listen for its own dish words, not the trades' danger words.
    [Fact]
    public async Task A_restaurant_call_listens_for_its_menu_words()
    {
        var (_, number, _) = await RestaurantCallAsync();

        var terms = (await AssistantFromAsync(number, "+15555550123")).GetProperty("transcriber").GetProperty("keyterm").EnumerateArray().Select(t => t.GetString()!).ToList();

        Assert.Equal("hyderabadi", terms[0]);
        Assert.Contains("biryani", terms);
        Assert.Contains("meetha", terms);
        Assert.DoesNotContain("chicken", terms); // heard anyway
        Assert.DoesNotContain("sparks", terms); // a home-services danger word
    }

    [Fact]
    public async Task A_restaurant_call_gets_the_menu_with_sold_out_marked_and_the_ordering_tools()
    {
        var (tenant, number, _) = await RestaurantCallAsync();
        await Menus(tenant).SetSoldOutAsync("it_meethaaaaa", true, Today, Ct);

        var (tools, prompt) = await AssistantAsync(number);

        Assert.Equal(["transfer_to_person", "search_menu", "add_item", "change_item", "remove_item", "review_order", "place_order", "request_callback", "order_status", "change_pickup", "endCall"], tools);
        Assert.Contains("You are the phone assistant for Hyderabadi House, a restaurant.", prompt, StringComparison.Ordinal);
        Assert.Contains("- Chicken biryani $14.00 [halal, spicy] (Portion: Single | Family +$12.00, required; Spice level: Mild | Medium | Hot, required)", prompt, StringComparison.Ordinal);
        Assert.Contains("- Double ka meetha $6.00 (sold out today)", prompt, StringComparison.Ordinal);
        Assert.Contains("- Today is Tuesday, November 10, 2026; the local time is 6:00 PM.", prompt, StringComparison.Ordinal);
    }

    // spec: "Not accepting orders"
    [Fact]
    public async Task A_restaurant_not_taking_orders_gets_only_a_transfer()
    {
        var (_, number, call) = await RestaurantCallAsync(ordering: new OrderingSettings { AcceptingOrders = false });

        var (tools, prompt) = await AssistantAsync(number);
        var add = await ToolAsync(number, call, "add_item", new { item = "mango lassi" }); // even if the model tried

        Assert.Equal(["transfer_to_person", "request_callback", "order_status", "endCall"], tools);
        Assert.Contains("The restaurant is not taking orders by phone right now.", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("Chicken biryani", prompt, StringComparison.Ordinal);
        Assert.Equal("not_taking_orders", add["action"]!.GetValue<string>());
    }

    // ========== task 4.2: a whole order call, as the assistant plays it ==========

    [Fact]
    public async Task A_whole_order_call_from_greeting_to_report()
    {
        var (tenant, number, call) = await RestaurantCallAsync();
        var phone = UniquePhone();

        // The call starts: the restaurant's assistant, with its menu and ordering tools.
        var assistant = (await PostAsync(Fixture("tool-call-and-end-call/0001-assistant-request.json", number, call))).GetProperty("assistant");
        Assert.Contains("- Chicken biryani $14.00", assistant.GetProperty("model").GetProperty("messages")[0].GetProperty("content").GetString(), StringComparison.Ordinal);

        // "Two chicken biryanis, please." The size is required, so it is asked.
        var missing = await ToolAsync(number, call, "add_item", new { item = "chicken biryanis", quantity = 2 });
        Assert.Equal("ask", missing["action"]!.GetValue<string>());
        Assert.StartsWith("Portion is required for Chicken biryani", Say(missing), StringComparison.Ordinal);

        // "Family size, hot." Then "a mango lassi; I have a nut allergy."
        Assert.Equal("updated", (await ToolAsync(number, call, "add_item", new { item = "chicken biryani", quantity = 2, choices = new[] { "family", "hot" } }))["action"]!.GetValue<string>());
        Assert.Equal("updated", (await ToolAsync(number, call, "add_item", new { item = "mango lassi", note = "nut allergy" }))["action"]!.GetValue<string>());

        // The read-back rule: nothing is placed before the read-back, or after a change made since.
        Assert.Equal("not_reviewed", (await ToolAsync(number, call, "place_order", Place(phone: phone)))["reason"]!.GetValue<string>());
        await ToolAsync(number, call, "review_order");
        await ToolAsync(number, call, "change_item", new { line = "L2", quantity = 2 });
        Assert.Equal("not_reviewed", (await ToolAsync(number, call, "place_order", Place(phone: phone)))["reason"]!.GetValue<string>());

        // Read back again, word for word, and the caller agrees.
        var review = await ToolAsync(number, call, "review_order");
        Assert.Equal(
            "L1: 2 × Chicken biryani (Family, Hot), $52.00. L2: 2 × Mango lassi, note: nut allergy, $9.00. Subtotal $61.00, tax $5.03, total $66.03.",
            review["readBack"]!.GetValue<string>());

        // As on the owner's real call B: the assistant skips the questions. It is told what to ask (order-call-steps).
        var skipped = await ToolAsync(number, call, "place_order", new { name = "Priya", callerAgreed = true });
        Assert.Equal(["callback", "pickup", "text"], Missing(skipped));
        Assert.Empty(EmailsOf(tenant));

        // "Text me at this other number, as soon as possible, please."
        var placed = await ToolAsync(number, call, "place_order", Place(phone: phone));
        Assert.Equal(("placed", "C-101", "$66.03"), (placed["action"]!.GetValue<string>(), placed["number"]!.GetValue<string>(), placed["total"]!.GetValue<string>()));

        // The kitchen's email, with the allergy first, and the caller's text.
        var email = Assert.Single(EmailsOf(tenant));
        Assert.Equal("New phone order C-101 — pickup 6:20 PM — $66.03", email.Subject);
        Assert.StartsWith("ALLERGY: Mango lassi: \"nut allergy\"", email.Body, StringComparison.Ordinal);
        Assert.StartsWith("Hyderabadi House via Calldeck AI: order C-101 confirmed, $66.03, ready about 6:20 PM.", Assert.Single(host.Texts.Sent, t => t.To == phone).Body, StringComparison.Ordinal);

        // The call ends: it is stored as "Order placed", linked to the order.
        await PostAsync(Fixture("tool-call-and-end-call/0005-end-of-call-report.json", number, call));
        var conversation = await ConversationOfAsync(tenant, call);
        Assert.Equal(Domain.Conversations.ConversationOutcome.OrderPlaced, conversation!.Outcome);
        Assert.Equal((await OrderOfAsync(tenant, call))!.OrderId, conversation.OrderId);
        Assert.Single(EmailsOf(tenant)); // the report's alert pass sends nothing twice
    }

    // ========== task 5.1: the order on the call page (design P7) ==========

    [Fact]
    public async Task The_call_page_shows_the_order_with_its_allergy_note()
    {
        var (tenant, number, call) = await RestaurantCallAsync();
        await ToolAsync(number, call, "add_item", new { item = "chicken biryani", quantity = 2, choices = new[] { "family", "hot" } });
        await ToolAsync(number, call, "add_item", new { item = "mango lassi", note = "peanut allergy" });
        await ToolAsync(number, call, "review_order");
        await ToolAsync(number, call, "place_order", Place(phone: "(217) 555-0142"));
        var user = $"owner-{Guid.NewGuid():N}";
        await new Infrastructure.Tenancy.DynamoMembershipStore(new PlatformTable(host.Table.Client, Options), Context(tenant), TimeProvider.System).AddMemberAsync(user, Ct);
        var conversationId = (await ConversationOfAsync(tenant, call))!.Id;

        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/conversations/{conversationId}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Dashboard.DashboardTestHost.Token(user));
        using var response = await host.Client.SendAsync(request, Ct);
        var order = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!["order"]!;

        Assert.Equal(("C-101", "placed", 6116L, 466L, 825), (order["number"]!.GetValue<string>(), order["status"]!.GetValue<string>(), order["totalCents"]!.GetValue<long>(), order["taxCents"]!.GetValue<long>(), order["taxRateBasisPoints"]!.GetValue<int>()));
        Assert.Equal(("Priya", "+12175550142"), (order["customerName"]!.GetValue<string>(), order["customerPhone"]!.GetValue<string>()));
        Assert.StartsWith("2026-11-10T18:20:00-06:00", order["pickupLocal"]!.GetValue<string>(), StringComparison.Ordinal);
        var lines = order["lines"]!.AsArray();
        Assert.Equal(("Chicken biryani", 2, "Family,Hot", false), (lines[0]!["itemName"]!.GetValue<string>(), lines[0]!["quantity"]!.GetValue<int>(), string.Join(",", lines[0]!["choices"]!.AsArray().Select(c => c!.GetValue<string>())), lines[0]!["allergy"]!.GetValue<bool>()));
        Assert.Equal(("peanut allergy", true, 450L), (lines[1]!["note"]!.GetValue<string>(), lines[1]!["allergy"]!.GetValue<bool>(), lines[1]!["lineTotalCents"]!.GetValue<long>()));
    }

    // ========== task 3.2: the order email and the caller's text (design P6) ==========

    /// <summary>Each test restaurant has its own alert address, so tests never see each other's email.</summary>
// --- kitchen-callbacks ---

    private Infrastructure.Ordering.DynamoCallbackStore Callbacks(string tenantId)
    {
        var context = Context(tenantId);
        return new Infrastructure.Ordering.DynamoCallbackStore(new TenantScopedTable(host.Table.Client, context, Options), new TenantKeys(context));
    }

    private Task<IReadOnlyList<Application.Callbacks.CallbackTask>> TasksOf(string tenantId) =>
        Callbacks(tenantId).ListAsync(DateTimeOffset.UnixEpoch, DateTimeOffset.MaxValue.AddDays(-1), Ct);

    private Task EndAsync(string number, string call) => PostAsync(Fixture("tool-call-and-end-call/0005-end-of-call-report.json", number, call));

    // kitchen-callbacks spec "An order not finished": once, even when the report arrives twice; emailed once.
    [Fact]
    public async Task A_call_that_took_items_but_placed_no_order_becomes_one_callback_task()
    {
        var (tenant, number, call) = await RestaurantCallAsync();
        await ReadyAsync(number, call);

        await EndAsync(number, call);
        await EndAsync(number, call);

        var task = Assert.Single(await TasksOf(tenant));
        Assert.Equal(("order_not_finished", "open", "+15555550123"), (task.Reason, task.Status, task.Phone));
        Assert.Equal("Not placed: 2 × Chicken biryani (Family, Hot), 1 × Mango lassi", task.Note);
        var email = Assert.Single(EmailsOf(tenant), e => e.Subject.StartsWith("Call back:", StringComparison.Ordinal));
        Assert.Equal("Call back: Order not finished (Hyderabadi House)", email.Subject);
        Assert.Contains("Phone: +15555550123", email.Body, StringComparison.Ordinal);
    }

    // spec "A placed order": no task.
    [Fact]
    public async Task A_call_with_a_placed_order_makes_no_callback_task()
    {
        var (tenant, number, call) = await RestaurantCallAsync();
        await ReadyAsync(number, call);
        await ToolAsync(number, call, "place_order", Place());

        await EndAsync(number, call);

        Assert.Empty(await TasksOf(tenant));
    }

    [Fact]
    public async Task A_person_asked_for_and_not_reached_becomes_a_callback_task()
    {
        var (tenant, number, call) = await RestaurantCallAsync(); // no transfer number: refused
        await ToolAsync(number, call, "transfer_to_person", new { });

        await EndAsync(number, call);

        Assert.Equal("person_not_reached", Assert.Single(await TasksOf(tenant)).Reason);
    }

    // spec "Add to an order": the assistant asks the kitchen to call back; a repeated tool call makes one task.
    [Fact]
    public async Task The_assistant_requests_a_callback_for_a_change()
    {
        var (tenant, number, call) = await RestaurantCallAsync();

        var answer = await ToolAsync(number, call, "request_callback", new { reason = "change_order", note = "add one garlic naan", orderNumber = "C-104" });
        await ToolAsync(number, call, "request_callback", new { reason = "change_order", note = "add one garlic naan, please", orderNumber = "C-104" });
        var other = await ToolAsync(number, call, "request_callback", new { reason = "make me a manager", note = "x" });

        Assert.Equal("requested", answer["action"]!.GetValue<string>());
        Assert.StartsWith("Tell the caller the kitchen will call them back", Say(answer), StringComparison.Ordinal);
        var tasks = await TasksOf(tenant);
        Assert.Equal(2, tasks.Count); // one change (the repeat made none), one "other" for an unknown reason
        var change = Assert.Single(tasks, t => t.Reason == "change_order");
        Assert.Equal(("add one garlic naan", "C-104"), (change.Note, change.OrderNumber));
        Assert.Equal("requested", other["action"]!.GetValue<string>());
        Assert.Equal("x", Assert.Single(tasks, t => t.Reason == "other").Note); // an unknown reason is stored as "other"
    }

    // spec "Is it ready?" and "Another number".
    [Fact]
    public async Task A_caller_hears_their_own_order_status_and_nobody_elses()
    {
        var (tenant, number, call) = await RestaurantCallAsync();
        await ReadyAsync(number, call);
        var placed = await ToolAsync(number, call, "place_order", Place());
        var orderNumber = placed["number"]!.GetValue<string>();
        var context = Context(tenant);
        var orderStore = new Infrastructure.Ordering.DynamoOrderStore(new TenantScopedTable(host.Table.Client, context, Options), new TenantKeys(context));
        var order = (await orderStore.ListAsync(DateTimeOffset.UnixEpoch, DateTimeOffset.MaxValue.AddDays(-1), Ct)).Single();
        await orderStore.UpdateAsync(order with { Status = DispatchAi.Domain.Orders.OrderStatuses.Ready }, order.Version, Ct);

        var again = $"call-{Guid.NewGuid():N}";
        await PostAsync(Fixture("tool-call-and-end-call/0001-assistant-request.json", number, again));
        var mine = await ToolAsync(number, again, "order_status", new { });
        var stranger = $"call-{Guid.NewGuid():N}";
        await PostAsync(Fixture("tool-call-and-end-call/0001-assistant-request.json", number, stranger)
            .Replace("\\u002B15555550123", "+15555550199", StringComparison.Ordinal).Replace("+15555550123", "+15555550199", StringComparison.Ordinal));
        var theirs = await ToolAsync(number, stranger, "order_status", new { }, callerNumber: "+15555550199");

        Assert.Equal($"{orderNumber}: ready for pickup, pickup 6:20 PM", Assert.Single(mine["orders"]!.AsArray())!.GetValue<string>());
        Assert.Equal("none", theirs["action"]!.GetValue<string>());
    }

    [Fact]
    public async Task Another_restaurant_never_sees_the_callback_tasks()
    {
        var (tenant, number, call) = await RestaurantCallAsync();
        await ToolAsync(number, call, "request_callback", new { reason = "cancel_order", note = "cancel C-101" });
        var (other, _, _) = await RestaurantCallAsync();

        Assert.Single(await TasksOf(tenant));
        Assert.Empty(await TasksOf(other));
    }

    // ---------- category-choices: spice level set once on a category ----------

    private static Menu SpiceMenu() => new(
    [
        new MenuCategory("ct_biryanisss", "Biryani",
        [
            new MenuItem("it_chickensss", "Chicken biryani", null, 1400, [], true, null,
                [new ChoiceGroup("cg_portionsss", "Portion", 1, 1, [O("op_singlessss", "Single"), O("op_familyssss", "Family", 1200)])]),
            new MenuItem("it_kormassss2", "Paneer korma", null, 1300, [], true, null, []) { SkipCategoryChoices = true },
        ])
        {
            ChoiceGroups = [new ChoiceGroup("cg_spicessss2", "Spice level", 1, 1, [O("op_mildsssss2", "Mild"), O("op_mediumsss2", "Medium"), O("op_hotssssss2", "Hot"), O("op_xhotsssss2", "Extra hot")])],
        },
        new MenuCategory("ct_dessertsss", "Desserts", [new MenuItem("it_jamunsssss", "Gulab jamun", null, 500, [], true, null, [])]),
    ]);

    // spec "Biryani asks, dessert does not" and "A dish opts out"
    [Fact]
    public async Task A_category_choice_is_asked_for_its_dishes_and_not_for_desserts_or_an_opted_out_dish()
    {
        var (_, number, call) = await RestaurantCallAsync(menu: SpiceMenu());

        var biryani = await ToolAsync(number, call, "add_item", new { item = "chicken biryani", choices = new[] { "single" } });
        var dessert = await ToolAsync(number, call, "add_item", new { item = "gulab jamun" });
        var korma = await ToolAsync(number, call, "add_item", new { item = "paneer korma" });

        Assert.Equal("ask", Action(biryani));
        Assert.StartsWith("Spice level is required for Chicken biryani: Mild, Medium, Hot, Extra hot.", Say(biryani), StringComparison.Ordinal);
        Assert.Equal(("updated", "updated"), (Action(dessert), Action(korma)));
    }

    // spec "Kitchen sees it"
    [Fact]
    public async Task The_chosen_category_option_is_on_the_order_and_the_kitchen_email()
    {
        var (tenant, number, call) = await RestaurantCallAsync(menu: SpiceMenu());

        Assert.Equal("updated", Action(await ToolAsync(number, call, "add_item", new { item = "chicken biryani", choices = new[] { "single", "medium" } })));
        await ToolAsync(number, call, "review_order");
        Assert.Equal("placed", Action(await ToolAsync(number, call, "place_order", Place())));

        Assert.Equal(["Single", "Medium"], (await OrderOfAsync(tenant, call))!.Lines.Single().Choices.Select(c => c.OptionName));
        Assert.Contains("1 x Chicken biryani (Single, Medium)", Assert.Single(EmailsOf(tenant)).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_prompt_lists_the_category_choice_with_each_dish_it_applies_to()
    {
        var (_, number, _) = await RestaurantCallAsync(menu: SpiceMenu());

        var (_, prompt) = await AssistantAsync(number);

        Assert.Contains("- Chicken biryani $14.00 (Portion: Single | Family +$12.00, required; Spice level: Mild | Medium | Hot | Extra hot, required)", prompt, StringComparison.Ordinal);
        Assert.Contains("- Paneer korma $13.00\n", prompt.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("- Gulab jamun $5.00\n", prompt.ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    // ---------- pickup-change: a real call asked "Can I change my pickup time?" right after placing the order ----------

    private async Task AcceptAsync(string tenantId, string callId)
    {
        using var scope = host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(tenantId);
        var order = (await OrderOfAsync(tenantId, callId))!;
        var store = scope.ServiceProvider.GetRequiredService<Application.Ordering.IOrderStore>();
        Assert.NotNull(await store.UpdateAsync(order with { Status = Domain.Orders.OrderStatuses.Accepted }, order.Version, Ct));
    }

    private static string Action(JsonNode answer) => answer["action"]!.GetValue<string>();

    // spec "Changed" and "Notices": it is 6:00 PM; placed for asap (6:20 PM), changed to 7 PM.
    [Fact]
    public async Task The_caller_changes_the_pickup_time_and_the_kitchen_and_caller_are_told_once()
    {
        var (tenant, number, call) = await RestaurantCallAsync();
        var phone = UniquePhone();
        await ReadyAsync(number, call);
        await ToolAsync(number, call, "place_order", Place(phone: phone));

        var answer = await ToolAsync(number, call, "change_pickup", new { pickup = "7 PM" });

        Assert.Equal(("changed", "C-101", "7:00 PM"), (Action(answer), answer["number"]!.GetValue<string>(), answer["pickup"]!.GetValue<string>()));
        Assert.Contains("will now be ready at 7:00 PM (say this time exactly), and that the kitchen has been told. Then ask if there is anything else.", Say(answer), StringComparison.Ordinal);
        var order = (await OrderOfAsync(tenant, call))!;
        Assert.Equal((new TimeSpan(19, 0, 0), new TimeSpan(18, 20, 0)), (order.PickupLocal.TimeOfDay, order.PickupChangedFrom!.Value.TimeOfDay));
        Assert.Equal(Domain.Orders.OrderStatuses.Placed, order.Status);

        var emails = EmailsOf(tenant);
        Assert.Equal(2, emails.Count); // the order, then the change
        var change = Assert.Single(emails, e => e.Subject.StartsWith("Pickup time changed", StringComparison.Ordinal));
        Assert.Equal("Pickup time changed: order C-101 now 7:00 PM (was 6:20 PM)", change.Subject);
        Assert.Contains("New pickup: 7:00 PM (Tue Nov 10)\nWas: 6:20 PM\n", change.Body.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("2 x Chicken biryani (Family, Hot)\n", change.Body.ReplaceLineEndings("\n"), StringComparison.Ordinal);

        var texts = host.Texts.Sent.Where(t => t.To == phone).Select(t => t.Body).ToList();
        Assert.Equal(2, texts.Count);
        Assert.StartsWith("Hyderabadi House via Calldeck AI: order C-101 pickup is now 7:00 PM. Questions? Call +1 217 ", texts[1], StringComparison.Ordinal);
        Assert.EndsWith(" Reply STOP to opt out.", texts[1], StringComparison.Ordinal);
        Assert.Equal(Application.Notifications.NotificationStatus.Sent, (await RecordAsync(tenant, call, Application.Notifications.NotificationKind.OrderPickupChanged)).Status);
    }

    // spec "Second change"
    [Fact]
    public async Task A_second_change_on_the_call_is_refused_and_offers_the_callback()
    {
        var (tenant, number, call) = await RestaurantCallAsync();
        await ReadyAsync(number, call);
        await ToolAsync(number, call, "place_order", Place());
        await ToolAsync(number, call, "change_pickup", new { pickup = "7 PM" });

        var again = await ToolAsync(number, call, "change_pickup", new { pickup = "7:30 PM" });

        Assert.Equal(("not_changed", "changed_once"), (Action(again), again["reason"]!.GetValue<string>()));
        Assert.Contains("request_callback", Say(again), StringComparison.Ordinal);
        Assert.Equal(new TimeSpan(19, 0, 0), (await OrderOfAsync(tenant, call))!.PickupLocal.TimeOfDay);
        Assert.Equal(2, EmailsOf(tenant).Count);
    }

    // spec "Kitchen already started"
    [Fact]
    public async Task Once_the_kitchen_started_the_order_the_time_is_not_changed()
    {
        var (tenant, number, call) = await RestaurantCallAsync();
        await ReadyAsync(number, call);
        await ToolAsync(number, call, "place_order", Place());
        await AcceptAsync(tenant, call);

        var answer = await ToolAsync(number, call, "change_pickup", new { pickup = "7 PM" });

        Assert.Equal(("not_changed", "started"), (Action(answer), answer["reason"]!.GetValue<string>()));
        Assert.Contains("request_callback", Say(answer), StringComparison.Ordinal);
        Assert.Equal(new TimeSpan(18, 20, 0), (await OrderOfAsync(tenant, call))!.PickupLocal.TimeOfDay);
        Assert.Single(EmailsOf(tenant));
    }

    // spec "Impossible time": both limits from the app, and the next time goes back to change_pickup.
    [Theory]
    [InlineData("6:05 PM")] // before the earliest (6:20 PM)
    [InlineData("tomorrow")]
    public async Task An_impossible_time_is_refused_with_both_limits(string pickup)
    {
        var (tenant, number, call) = await RestaurantCallAsync();
        await ReadyAsync(number, call);
        await ToolAsync(number, call, "place_order", Place());

        var answer = await ToolAsync(number, call, "change_pickup", new { pickup });

        Assert.Equal(("not_changed", "too_late"), (Action(answer), answer["reason"]!.GetValue<string>()));
        Assert.Contains("possible from 6:20 PM until 11:55 PM", Say(answer), StringComparison.Ordinal);
        Assert.Contains("call change_pickup again with it", Say(answer), StringComparison.Ordinal);
        Assert.Null((await OrderOfAsync(tenant, call))!.PickupChangedAtUtc);
        Assert.Single(EmailsOf(tenant));
    }

    [Fact]
    public async Task Without_an_order_on_this_call_nothing_changes_and_the_callback_is_offered()
    {
        var (tenant, number, call) = await RestaurantCallAsync();
        await ReadyAsync(number, call);

        var answer = await ToolAsync(number, call, "change_pickup", new { pickup = "7 PM" });

        Assert.Equal(("not_changed", "no_order"), (Action(answer), answer["reason"]!.GetValue<string>()));
        Assert.Contains("request_callback", Say(answer), StringComparison.Ordinal);
        Assert.Empty(EmailsOf(tenant));
    }

    [Fact]
    public async Task The_same_time_again_changes_and_sends_nothing()
    {
        var (tenant, number, call) = await RestaurantCallAsync();
        await ReadyAsync(number, call);
        await ToolAsync(number, call, "place_order", Place(pickup: "7 PM"));

        var answer = await ToolAsync(number, call, "change_pickup", new { pickup = "7:00 PM" });

        Assert.Equal("changed", Action(answer));
        Assert.Contains("as it already was", Say(answer), StringComparison.Ordinal);
        Assert.Null((await OrderOfAsync(tenant, call))!.PickupChangedAtUtc);
        Assert.Single(EmailsOf(tenant));
    }

    [Fact]
    public async Task A_caller_who_declined_texts_gets_no_change_text_and_the_kitchen_is_still_emailed()
    {
        var (tenant, number, call) = await RestaurantCallAsync();
        var phone = UniquePhone();
        await ReadyAsync(number, call);
        await ToolAsync(number, call, "place_order", Place(phone: phone, consent: false));

        await ToolAsync(number, call, "change_pickup", new { pickup = "7 PM" });

        Assert.DoesNotContain(host.Texts.Sent, t => t.To == phone);
        var record = await RecordAsync(tenant, call, Application.Notifications.NotificationKind.OrderPickupChangedText);
        Assert.Equal((Application.Notifications.NotificationStatus.Skipped, Application.Notifications.NotificationService.NoConsent), (record.Status, record.Reason));
        Assert.Equal(2, EmailsOf(tenant).Count);
    }

    private static string Kitchen(string tenantId) => $"kitchen-{tenantId}@example.com";

    private IReadOnlyList<Application.Notifications.EmailMessage> EmailsOf(string tenantId) =>
        [.. host.Email.Sent.Where(m => m.To.Contains(Kitchen(tenantId)))];

    private static string UniquePhone() => "+1312" + Random.Shared.Next(2_000_000, 9_999_999).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private async Task<Application.Notifications.NotificationRecord> RecordAsync(string tenantId, string callId, Application.Notifications.NotificationKind kind)
    {
        using var scope = host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(tenantId);
        var order = await OrderOfAsync(tenantId, callId);
        return (await scope.ServiceProvider.GetRequiredService<Application.Notifications.INotificationStore>().ListAsync(order!.ConversationId, Ct)).Single(r => r.Kind == kind);
    }

    // spec: "Order placed"
    [Fact]
    public async Task The_restaurant_is_emailed_the_order_with_its_lines_totals_and_a_link()
    {
        var (tenant, number, call) = await RestaurantCallAsync();
        await ReadyAsync(number, call);

        await ToolAsync(number, call, "place_order", Place(phone: "217-555-0142"));

        var email = Assert.Single(EmailsOf(tenant));
        var order = (await OrderOfAsync(tenant, call))!;
        Assert.Equal("New phone order C-101 — pickup 6:20 PM — $61.16", email.Subject);
        Assert.Equal(
            "Order C-101, pickup at 6:20 PM (Tue Nov 10). Payment at pickup.\n\n"
            + "2 x Chicken biryani (Family, Hot)  $52.00\n"
            + "1 x Mango lassi  $4.50\n\n"
            + "Subtotal: $56.50\nTax (8.25%): $4.66\nTotal: $61.16\n\n"
            + "Name: Priya\nCallback number: +12175550142\n\n"
            + $"Open the call: https://dash.example.com/conversations/{order.ConversationId}\n",
            email.Body.ReplaceLineEndings("\n"));
        Assert.DoesNotContain("ALLERGY", email.Body, StringComparison.Ordinal);
        Assert.Equal((Application.Notifications.NotificationStatus.Sent, 1), ((await RecordAsync(tenant, call, Application.Notifications.NotificationKind.OrderPlaced)) is var r ? (r.Status, r.Recipients) : default));
    }

    // spec: "Allergy noted"
    [Fact]
    public async Task An_allergy_note_comes_first_in_the_email_and_other_notes_stay_on_their_line()
    {
        var (tenant, number, call) = await RestaurantCallAsync();
        await ToolAsync(number, call, "add_item", new { item = "veg biryani", choices = new[] { "single" }, note = "severe peanut allergy" });
        await ToolAsync(number, call, "add_item", new { item = "gulab jamun", note = "extra syrup" });
        await ToolAsync(number, call, "review_order");

        await ToolAsync(number, call, "place_order", Place());

        var lines = Assert.Single(EmailsOf(tenant)).Body.ReplaceLineEndings("\n").Split('\n');
        Assert.Equal("ALLERGY: Veg biryani: \"severe peanut allergy\"", lines[0]);
        Assert.Equal("The assistant did not say any dish is safe. Check with the customer before cooking.", lines[1]);
        Assert.Single(lines, l => l.StartsWith("ALLERGY", StringComparison.Ordinal));
        Assert.Contains("    Note: extra syrup", lines);
        Assert.Contains("    Note: severe peanut allergy", lines);
    }

    [Fact]
    public async Task A_caller_who_agrees_gets_one_order_text()
    {
        var (tenant, number, call) = await RestaurantCallAsync();
        var phone = UniquePhone();
        await ReadyAsync(number, call);

        await ToolAsync(number, call, "place_order", Place(phone: phone));
        await ToolAsync(number, call, "place_order", Place(phone: phone)); // already placed: nothing new is sent

        var text = Assert.Single(host.Texts.Sent, t => t.To == phone);
        Assert.StartsWith("Hyderabadi House via Calldeck AI: order C-101 confirmed, $61.16, ready about 6:20 PM. Pay at pickup. Questions? Call +1 217 ", text.Body, StringComparison.Ordinal);
        Assert.EndsWith(" Reply STOP to opt out.", text.Body, StringComparison.Ordinal);
        Assert.True(Application.Messaging.ConfirmationTexts.IsGsm7(text.Body));
        Assert.Single(EmailsOf(tenant));
        Assert.Equal(Application.Notifications.NotificationStatus.Sent, (await RecordAsync(tenant, call, Application.Notifications.NotificationKind.OrderConfirmation)).Status);
    }

    [Fact]
    public async Task A_caller_who_declines_gets_no_text_and_the_restaurant_is_still_emailed()
    {
        var (tenant, number, call) = await RestaurantCallAsync();
        var phone = UniquePhone();
        await ReadyAsync(number, call);

        Assert.Equal("placed", (await ToolAsync(number, call, "place_order", Place(phone: phone, consent: false)))["action"]!.GetValue<string>());

        Assert.DoesNotContain(host.Texts.Sent, t => t.To == phone);
        var record = await RecordAsync(tenant, call, Application.Notifications.NotificationKind.OrderConfirmation);
        Assert.Equal((Application.Notifications.NotificationStatus.Skipped, Application.Notifications.NotificationService.NoConsent), (record.Status, record.Reason));
        Assert.Single(EmailsOf(tenant));
    }

    [Fact]
    public async Task A_given_number_is_stored_in_full_form_and_a_bad_one_is_asked_again()
    {
        var (tenant, number, call) = await RestaurantCallAsync();
        await ReadyAsync(number, call);

        var bad = await ToolAsync(number, call, "place_order", Place(phone: "12345"));
        var good = await ToolAsync(number, call, "place_order", Place(phone: "(217) 555-0142"));

        Assert.Equal(("not_placed", "phone"), (bad["action"]!.GetValue<string>(), bad["reason"]!.GetValue<string>()));
        Assert.Equal("placed", good["action"]!.GetValue<string>());
        Assert.Equal("+12175550142", (await OrderOfAsync(tenant, call))!.CustomerPhone);
    }

    [Fact]
    public async Task A_refused_order_sends_nothing()
    {
        var (tenant, number, call) = await RestaurantCallAsync();
        await ReadyAsync(number, call);

        Assert.Equal("not_placed", (await ToolAsync(number, call, "place_order", Place(agreed: false)))["action"]!.GetValue<string>());

        Assert.Empty(EmailsOf(tenant));
    }

    [Fact]
    public async Task Order_alert_logs_name_neither_the_caller_nor_their_number()
    {
        var (tenant, number, call) = await RestaurantCallAsync();
        await ReadyAsync(number, call);

        await ToolAsync(number, call, "place_order", Place(name: "Zebediah Quartermaine", phone: "+13125550177"));

        var order = (await OrderOfAsync(tenant, call))!;
        var lines = host.Logs.Messages.Where(m => m.Contains(order.ConversationId, StringComparison.Ordinal)).ToList();
        Assert.Contains(lines, l => l.Contains("Notification OrderPlaced", StringComparison.Ordinal) && l.Contains("Sent", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("Notification OrderConfirmation", StringComparison.Ordinal));
        Assert.DoesNotContain(host.Logs.Messages, m => m.Contains("Zebediah", StringComparison.Ordinal) || m.Contains("5550177", StringComparison.Ordinal));
    }

    /// <summary>Fixed, and movable for a test that needs time to pass during a call (ordering-hours).</summary>
    public sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static readonly DateOnly Today = new(2026, 11, 10);

    public sealed class Host : IAsyncLifetime
    {
        private readonly WebApplicationFactory<Program> _root = new();
        private WebApplicationFactory<Program>? _app;

        public DynamoDbTableFixture Table { get; } = new();

        public VapiWebhookTests.LogCapture Logs { get; } = new();

        /// <summary>Tuesday, November 10, 2026, 6:00 PM in Chicago: the tests never depend on when they run.</summary>
        public FixedClock Clock { get; } = new(new DateTimeOffset(2026, 11, 11, 0, 0, 0, TimeSpan.Zero));

        public HttpClient Client { get; private set; } = null!;

        public IServiceProvider Services => _app!.Services;

        public Infrastructure.Notifications.FakeEmailSender Email => Services.GetRequiredService<Infrastructure.Notifications.FakeEmailSender>();

        public Infrastructure.Messaging.FakeTextSender Texts => Services.GetRequiredService<Infrastructure.Messaging.FakeTextSender>();

        public async ValueTask InitializeAsync()
        {
            await Table.InitializeAsync();
            _app = _root.WithWebHostBuilder(web =>
            {
                web.UseSetting("Vapi:WebhookSecret", Secret);
                web.UseSetting("Vapi:PublicBaseUrl", "https://example-tunnel.trycloudflare.com/");
                web.UseSetting("Vapi:RateLimitPerMinute", "100000"); // the concurrency rounds alone send hundreds of webhooks
                web.UseSetting("Notifications:Sender", Infrastructure.Notifications.FakeEmailSender.SenderName);
                web.UseSetting("Authentication:Schemes:Bearer:ValidIssuer", Dashboard.DashboardTestHost.Issuer);
                web.UseSetting("Authentication:Schemes:Bearer:ValidAudiences:0", Dashboard.DashboardTestHost.Audience);
                web.UseSetting("Authentication:Schemes:Bearer:SigningKeys:0:Issuer", Dashboard.DashboardTestHost.Issuer);
                web.UseSetting("Authentication:Schemes:Bearer:SigningKeys:0:Value", Convert.ToBase64String(Dashboard.DashboardTestHost.SigningKey));
                web.UseSetting("Notifications:DashboardBaseUrl", "https://dash.example.com/");
                web.UseSetting("Messaging:Sender", Infrastructure.Messaging.FakeTextSender.SenderName);
                web.UseSetting("DynamoDb:ServiceUrl", Table.ServiceUrl);
                web.UseSetting("DynamoDb:TableName", Table.TableName);
                web.ConfigureLogging(logging => logging.AddProvider(Logs));
                web.ConfigureServices(services => services.AddSingleton<TimeProvider>(Clock));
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
