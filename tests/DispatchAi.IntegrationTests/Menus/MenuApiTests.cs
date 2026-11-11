using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DispatchAi.Application.Tenancy;
using DispatchAi.Domain.Menus;
using DispatchAi.Domain.Profiles;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.Infrastructure.Profiles;
using DispatchAi.Infrastructure.Tenancy;
using DispatchAi.IntegrationTests.Dashboard;
using DispatchAi.IntegrationTests.Persistence;
using DispatchAi.IntegrationTests.Webhooks;
using Microsoft.AspNetCore.Mvc.Testing;

namespace DispatchAi.IntegrationTests.Menus;

/// <summary>restaurant-menu task 2.1: the menu API (design M3) through the real app.</summary>
public sealed class MenuApiTests(MenuApiTests.Host host) : IClassFixture<MenuApiTests.Host>
{
    private readonly DashboardTestHost _host = host.Dashboard;

    public sealed class Host : IAsyncLifetime
    {
        private readonly WebApplicationFactory<Program> _factory = new();

        public DynamoDbTableFixture Table { get; } = new();

        public VapiWebhookTests.LogCapture Logs { get; } = new();

        public DashboardTestHost Dashboard { get; private set; } = null!;

        public async ValueTask InitializeAsync()
        {
            await Table.InitializeAsync();
            Dashboard = new DashboardTestHost(_factory, Table, Logs);
        }

        public async ValueTask DisposeAsync()
        {
            await _factory.DisposeAsync();
            await Table.DisposeAsync();
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record Business(string TenantId, string Owner, string Staff);

    private async Task<Business> RestaurantAsync(BusinessType type = BusinessType.Restaurant)
    {
        var tenantId = DashboardTestHost.NewId("tenant");
        var context = _host.Context(tenantId);
        await new DynamoBusinessProfileStore(new TenantScopedTable(_host.Table.Client, context, _host.Options), new TenantKeys(context), TimeProvider.System)
            .SaveAsync(new BusinessProfile("Luigi's Pizza", "America/Chicago", [new(DayOfWeek.Monday, new(11, 0), new(22, 0))], "", [], "Thanks for calling.", "", "",
                type == BusinessType.Restaurant ? [] : ["plumbing"]) { BusinessType = type }, Ct);
        await new DynamoTenantRegistry(new PlatformTable(_host.Table.Client, _host.Options), TimeProvider.System).UpsertAsync(tenantId, "Luigi's Pizza", type, Ct);
        var (owner, staff) = (DashboardTestHost.NewId("owner"), DashboardTestHost.NewId("staff"));
        await _host.Memberships(tenantId).AddMemberAsync(owner, MemberRole.Owner, null, Ct);
        await _host.Memberships(tenantId).AddMemberAsync(staff, MemberRole.Staff, null, Ct);
        return new Business(tenantId, owner, staff);
    }

    private async Task<(HttpStatusCode Status, JsonNode? Body)> SendAsync(HttpMethod method, string path, string user, object? body = null, string? tenantHeader = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", DashboardTestHost.Token(user));
        if (tenantHeader is not null)
        {
            request.Headers.Add("X-Tenant-Id", tenantHeader);
        }

        if (body is not null)
        {
            request.Content = new StringContent(body is JsonNode node ? node.ToJsonString() : JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/json");
        }

        using var response = await _host.Client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, text.Length > 0 ? JsonNode.Parse(text) : null);
    }

    private static Menu Pizza(long price = 1200, string itemId = "it_aaaaaaaaaa") => new(
    [
        new MenuCategory("ct_aaaaaaaaaa", "Pizzas",
        [
            new MenuItem(itemId, "Margherita pizza", "Tomato, mozzarella.", price, ["vegetarian"], true, null,
                [new ChoiceGroup("cg_aaaaaaaaaa", "Size", 1, 1, [new("op_aaaaaaaaaa", "Small", 0), new("op_bbbbbbbbbb", "Large", 600)])]),
            new MenuItem("it_tttttttttt", "Tiramisu", null, 700, [], true, null, []),
        ]),
    ]);

    private Task<(HttpStatusCode Status, JsonNode? Body)> SaveAsync(string user, long version, Menu menu, string path = "/api/menu/draft") =>
        SendAsync(HttpMethod.Put, path, user, new { version, menu });

    private Task<(HttpStatusCode Status, JsonNode? Body)> PublishAsync(string user, long draftVersion, string path = "/api/menu/publish") =>
        SendAsync(HttpMethod.Post, path, user, new { draftVersion });

    private static long LivePrice(JsonNode live) => live["menu"]!["categories"]![0]!["items"]![0]!["priceCents"]!.GetValue<long>();

    // --- spec: "Unpublished change" and "Publish" ---

    [Fact]
    public async Task An_unpublished_change_leaves_the_live_menu_until_it_is_published()
    {
        var b = await RestaurantAsync();
        await SaveAsync(b.Owner, 0, Pizza(1200));
        await PublishAsync(b.Owner, 1);

        var (saveStatus, draft) = await SaveAsync(b.Owner, 1, Pizza(1300));
        var (_, live) = await SendAsync(HttpMethod.Get, "/api/menu", b.Staff);

        Assert.Equal(HttpStatusCode.OK, saveStatus);
        Assert.Equal(1200, LivePrice(live!));
        Assert.Equal("""{"added":[],"changed":["it_aaaaaaaaaa"],"removed":[],"count":1}""", draft!["changes"]!.ToJsonString());
        Assert.False(draft["published"]!.GetValue<bool>());

        var (publishStatus, published) = await PublishAsync(b.Owner, 2);

        Assert.Equal(HttpStatusCode.OK, publishStatus);
        Assert.Equal((2L, "self", 1300L), (published!["version"]!.GetValue<long>(), published["publishedBy"]!.GetValue<string>(), LivePrice(published)));
        var (_, after) = await SendAsync(HttpMethod.Get, "/api/menu/draft", b.Owner);
        Assert.True(after!["published"]!.GetValue<bool>());
        Assert.Equal(0, after["changes"]!["count"]!.GetValue<int>());
        Assert.Contains(host.Logs.Messages, m => m == $"Menu published for business {b.TenantId} by {b.Owner}: version 2");
    }

    [Fact]
    public async Task Publishing_twice_or_from_a_stale_draft_is_a_conflict()
    {
        var b = await RestaurantAsync();
        await SaveAsync(b.Owner, 0, Pizza());
        await PublishAsync(b.Owner, 1);

        var (again, problem) = await PublishAsync(b.Owner, 1);
        var (stale, staleProblem) = await SaveAsync(b.Owner, 0, Pizza(999));

        Assert.Equal(HttpStatusCode.Conflict, again);
        Assert.Equal("This draft is already published.", problem!["title"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.Conflict, stale);
        Assert.Equal(1, staleProblem!["current"]!["version"]!.GetValue<long>());
    }

    [Fact]
    public async Task An_invalid_draft_is_refused_with_paths()
    {
        var b = await RestaurantAsync();
        var bad = Pizza() with { Categories = [Pizza().Categories[0] with { Items = [Pizza().Categories[0].Items[0] with { PriceCents = -5 }] }] };

        var (status, problem) = await SaveAsync(b.Owner, 0, bad);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(["categories[0].items[0].priceCents"], problem!["errors"]!.AsObject().Select(e => e.Key));
        Assert.Equal(0, (await SendAsync(HttpMethod.Get, "/api/menu/draft", b.Owner)).Body!["version"]!.GetValue<long>());
    }

    // --- spec: "Staff cannot edit the draft" ---

    [Fact]
    public async Task Staff_cannot_edit_publish_or_restore()
    {
        var b = await RestaurantAsync();
        await SaveAsync(b.Owner, 0, Pizza());

        Assert.Equal(HttpStatusCode.Forbidden, (await SaveAsync(b.Staff, 1, Pizza(1))).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await PublishAsync(b.Staff, 1)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, "/api/menu/versions/1/restore", b.Staff, new { draftVersion = 1 })).Status);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, "/api/menu/draft", b.Staff)).Status);
        Assert.Equal(1, (await SendAsync(HttpMethod.Get, "/api/menu/draft", b.Owner)).Body!["version"]!.GetValue<long>());
    }

    // --- spec: "Kitchen marks an item sold out" ---

    [Fact]
    public async Task Kitchen_marks_an_item_sold_out()
    {
        var b = await RestaurantAsync();
        await SaveAsync(b.Owner, 0, Pizza());
        await PublishAsync(b.Owner, 1);

        var (status, live) = await SendAsync(HttpMethod.Put, "/api/menu/sold-out/it_tttttttttt", b.Staff, new { soldOut = true });
        var (unknown, _) = await SendAsync(HttpMethod.Put, "/api/menu/sold-out/it_zzzzzzzzzz", b.Staff, new { soldOut = true });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("""["it_tttttttttt"]""", live!["soldOutToday"]!.ToJsonString());
        Assert.Equal(HttpStatusCode.NotFound, unknown);
        Assert.Contains(host.Logs.Messages, m => m == $"Menu item it_tttttttttt marked sold out for business {b.TenantId} by {b.Staff}");

        var (_, back) = await SendAsync(HttpMethod.Put, "/api/menu/sold-out/it_tttttttttt", b.Staff, new { soldOut = false });
        Assert.Equal("[]", back!["soldOutToday"]!.ToJsonString());
    }

    // --- versions ---

    [Fact]
    public async Task A_kept_version_can_be_restored_to_the_draft()
    {
        var b = await RestaurantAsync();
        await SaveAsync(b.Owner, 0, Pizza(1200));
        await PublishAsync(b.Owner, 1);
        await SaveAsync(b.Owner, 1, Pizza(1500));
        await PublishAsync(b.Owner, 2);

        var (_, versions) = await SendAsync(HttpMethod.Get, "/api/menu/versions", b.Staff);
        var (status, draft) = await SendAsync(HttpMethod.Post, "/api/menu/versions/1/restore", b.Owner, new { draftVersion = 2 });
        var (missing, _) = await SendAsync(HttpMethod.Post, "/api/menu/versions/9/restore", b.Owner, new { draftVersion = 3 });

        Assert.Equal([2L, 1L], versions!.AsArray().Select(v => v!["version"]!.GetValue<long>()));
        Assert.Equal("other", versions[0]!["publishedBy"]!.GetValue<string>()); // the owner published; staff see "other"
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(1200, draft!["menu"]!["categories"]![0]!["items"]![0]!["priceCents"]!.GetValue<long>());
        Assert.Equal(["it_aaaaaaaaaa"], draft["changes"]!["changed"]!.AsArray().Select(c => c!.GetValue<string>()));
        Assert.Equal(HttpStatusCode.NotFound, missing);
    }

    // --- spec: "Another restaurant's menu", and other business types ---

    [Fact]
    public async Task Another_restaurants_menu_is_never_reached()
    {
        var a = await RestaurantAsync();
        var b = await RestaurantAsync();
        await SaveAsync(b.Owner, 0, Pizza(4242));
        await PublishAsync(b.Owner, 1);

        var (_, own) = await SendAsync(HttpMethod.Get, $"/api/menu?tenantId={b.TenantId}", a.Owner);
        var (header, _) = await SendAsync(HttpMethod.Get, "/api/menu", a.Owner, tenantHeader: b.TenantId);

        Assert.Null(own!["version"]?.GetValue<long?>());
        Assert.Empty(own["menu"]!["categories"]!.AsArray());
        Assert.Equal(HttpStatusCode.Forbidden, header);
    }

    [Fact]
    public async Task Home_services_have_no_menu()
    {
        var b = await RestaurantAsync(BusinessType.HomeServices);

        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, "/api/menu", b.Owner)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await SaveAsync(b.Owner, 0, Pizza())).Status);
    }

    // --- the admin area ---

    [Fact]
    public async Task An_admin_publishes_a_restaurants_menu_as_the_platform_and_it_is_audited()
    {
        var b = await RestaurantAsync();
        var admin = DashboardTestHost.NewId("admin");
        await new DynamoPlatformAdminStore(new PlatformTable(_host.Table.Client, _host.Options), TimeProvider.System).GrantAsync(admin, Ct);
        var root = $"/api/admin/businesses/{b.TenantId}/menu";

        var (saved, _) = await SaveAsync(admin, 0, Pizza(), root + "/draft");
        var (published, _) = await PublishAsync(admin, 1, root + "/publish");
        var (_, seenByOwner) = await SendAsync(HttpMethod.Get, "/api/menu", b.Owner);

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (saved, published));
        Assert.Equal("platform", seenByOwner!["publishedBy"]!.GetValue<string>());
        Assert.Contains(host.Logs.Messages, m => m == $"Admin {admin} menu draft saved for business {b.TenantId}: version 1");
        Assert.Contains(host.Logs.Messages, m => m == $"Admin {admin} menu published for business {b.TenantId}: version 1");
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, root, b.Owner)).Status);
    }

    // --- task 2.2: import (spec "Import accepted", "Import with an error") ---

    private static string Csv(int categories, int perCategory) =>
        "Category,Item,Description,Price,Tags,Choices\n" + string.Concat(
            from c in Enumerable.Range(1, categories)
            from i in Enumerable.Range(1, perCategory)
            select $"Category {c},Item {c}-{i},\"Fresh, made daily\",{9 + i}.50,vegetarian,\"Size*: Small, Large +3.00\"\n");

    [Fact]
    public async Task Import_accepted_becomes_the_draft()
    {
        var b = await RestaurantAsync();
        var csv = Csv(5, 8);

        var (previewStatus, preview) = await SendAsync(HttpMethod.Post, "/api/menu/import", b.Owner, new { csv, mode = "replace", accept = false, draftVersion = 0 });
        var unchanged = (await SendAsync(HttpMethod.Get, "/api/menu/draft", b.Owner)).Body!["version"]!.GetValue<long>();
        var (status, draft) = await SendAsync(HttpMethod.Post, "/api/menu/import", b.Owner, new { csv, mode = "replace", accept = true, draftVersion = 0 });

        Assert.Equal(HttpStatusCode.OK, previewStatus);
        Assert.Equal((5, 40, 0), (preview!["categories"]!.GetValue<int>(), preview["items"]!.GetValue<int>(), preview["errors"]!.AsArray().Count));
        Assert.Equal(0, unchanged); // a preview saves nothing
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(1, draft!["version"]!.GetValue<long>());
        Assert.Equal(40, draft["changes"]!["added"]!.AsArray().Count);
        Assert.Contains(host.Logs.Messages, m => m == $"Menu imported for business {b.TenantId} by {b.Owner}: 40 items (replace)");
    }

    [Fact]
    public async Task An_import_with_errors_is_never_saved()
    {
        var b = await RestaurantAsync();
        var csv = "Category,Item,Price\nPizzas,Margherita,12\nPizzas,Calzone,twelve\n";

        var (status, preview) = await SendAsync(HttpMethod.Post, "/api/menu/import", b.Owner, new { csv, mode = "replace", accept = true, draftVersion = 0 });

        Assert.Equal(HttpStatusCode.OK, status);
        var error = Assert.Single(preview!["errors"]!.AsArray())!;
        Assert.Equal((3, "Price 'twelve' is not an amount such as 12.50."), (error["row"]!.GetValue<int>(), error["message"]!.GetValue<string>()));
        Assert.Equal(0, (await SendAsync(HttpMethod.Get, "/api/menu/draft", b.Owner)).Body!["version"]!.GetValue<long>());
    }

    [Fact]
    public async Task Staff_cannot_import()
    {
        var b = await RestaurantAsync();

        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, "/api/menu/import", b.Staff, new { csv = Csv(1, 1), mode = "replace", accept = true, draftVersion = 0 })).Status);
    }
}

