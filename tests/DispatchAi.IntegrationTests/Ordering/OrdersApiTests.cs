using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DispatchAi.Domain.Orders;
using DispatchAi.Domain.Profiles;
using DispatchAi.Application.Tenancy;
using DispatchAi.Infrastructure.Ordering;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.Infrastructure.Profiles;
using DispatchAi.IntegrationTests.Dashboard;
using DispatchAi.IntegrationTests.Persistence;
using DispatchAi.IntegrationTests.Webhooks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace DispatchAi.IntegrationTests.Ordering;

/// <summary>kitchen-orders task 2.1 (design K3): the kitchen's orders through the real API.</summary>
public sealed class OrdersApiTests(OrdersApiTests.Host host) : IClassFixture<OrdersApiTests.Host>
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
            Dashboard = new DashboardTestHost(_factory, Table, Logs, web => web.UseSetting("Messaging:Sender", Infrastructure.Messaging.FakeTextSender.SenderName));
        }

        public async ValueTask DisposeAsync()
        {
            await _factory.DisposeAsync();
            await Table.DisposeAsync();
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // "Today" is the real day in Chicago, so orders are placed seconds to two minutes ago: a run in the first two
    // minutes after midnight there could see one on the day before.

    private sealed record Restaurant(string TenantId, string OwnerToken, string StaffToken, DynamoOrderStore Orders);

    /// <summary>A restaurant (or, with <paramref name="type"/>, a home-services business) with an owner and a staff member.</summary>
    private async Task<Restaurant> RestaurantAsync(BusinessType type = BusinessType.Restaurant)
    {
        var (tenantId, owner, staff) = (DashboardTestHost.NewId("tenant"), DashboardTestHost.NewId("owner"), DashboardTestHost.NewId("staff"));
        await _host.Memberships(tenantId).AddMemberAsync(owner, MemberRole.Owner, null, Ct);
        await _host.Memberships(tenantId).AddMemberAsync(staff, MemberRole.Staff, null, Ct);
        var context = _host.Context(tenantId);
        var tenantTable = new TenantScopedTable(host.Table.Client, context, _host.Options);
        await new DynamoBusinessProfileStore(tenantTable, new TenantKeys(context), TimeProvider.System).SaveAsync(
            new BusinessProfile("Hyderabadi House", "America/Chicago", [], "", [], "Hi", "", "", type == BusinessType.Restaurant ? [] : ["plumbing"]) { BusinessType = type }, Ct);
        return new Restaurant(tenantId, DashboardTestHost.Token(owner), DashboardTestHost.Token(staff), new DynamoOrderStore(tenantTable, new TenantKeys(context)));
    }

    private static PlacedOrder Order(string number, long totalCents, DateTimeOffset placedAtUtc, string note = "peanut allergy") =>
        new($"ord-{Guid.NewGuid():N}", number, [new OrderLine("L1", "it_x", "Mango lassi", 1, [], totalCents, note)], new OrderTotals(totalCents, 0, totalCents, 0),
            "Zebediah Quartermaine", "+13125550177", placedAtUtc.AddMinutes(20), placedAtUtc, $"conv-{Guid.NewGuid():N}", 1, true);

    private async Task<PlacedOrder> SavedAsync(Restaurant r, string number, long totalCents = 1516, DateTimeOffset? placedAtUtc = null)
    {
        var order = Order(number, totalCents, placedAtUtc ?? DateTimeOffset.UtcNow.AddSeconds(-30));
        await r.Orders.SaveAsync(order, Ct);
        return order;
    }

    private async Task<(HttpStatusCode Status, JsonNode? Body)> GetAsync(string token, string query = "")
    {
        using var response = await _host.Client.SendAsync(_host.Get(OrdersApiPath + query, token), Ct);
        return (response.StatusCode, response.Content.Headers.ContentLength == 0 ? null : JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct)));
    }

    private async Task<(HttpStatusCode Status, JsonNode? Body)> ChangeAsync(string token, string orderId, string status, long version, string? reason = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{OrdersApiPath}/{orderId}/status")
        {
            Content = JsonContent.Create(new { status, version, reason }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await _host.Client.SendAsync(request, Ct);
        return (response.StatusCode, JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct)));
    }

    private const string OrdersApiPath = "/api/orders";

    private static string[] Numbers(JsonNode board) => [.. board["orders"]!.AsArray().Select(o => o!["number"]!.GetValue<string>())];

    // spec "Another restaurant"
    [Fact]
    public async Task A_restaurant_sees_only_its_own_orders_today_newest_first()
    {
        var (mine, theirs) = (await RestaurantAsync(), await RestaurantAsync());
        await SavedAsync(mine, "C-101", placedAtUtc: DateTimeOffset.UtcNow.AddMinutes(-2));
        await SavedAsync(mine, "C-102", placedAtUtc: DateTimeOffset.UtcNow.AddMinutes(-1));
        await SavedAsync(theirs, "C-101");

        var (status, board) = await GetAsync(mine.StaffToken);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(["C-102", "C-101"], Numbers(board!));
        Assert.Equal("America/Chicago", board!["timeZone"]!.GetValue<string>());
        var first = board["orders"]![0]!;
        Assert.Equal(("placed", 1L, true), (first["status"]!.GetValue<string>(), first["version"]!.GetValue<long>(), first["lines"]![0]!["allergy"]!.GetValue<bool>()));
    }

    // spec "Two tablets at once"
    [Fact]
    public async Task A_change_from_another_screens_old_version_is_refused_with_the_current_order()
    {
        var r = await RestaurantAsync();
        var order = await SavedAsync(r, "C-101");

        var first = await ChangeAsync(r.StaffToken, order.OrderId, OrderStatuses.Accepted, 1);
        var second = await ChangeAsync(r.OwnerToken, order.OrderId, OrderStatuses.Accepted, 1);

        Assert.Equal((HttpStatusCode.OK, "accepted", 2L), (first.Status, first.Body!["status"]!.GetValue<string>(), first.Body["version"]!.GetValue<long>()));
        Assert.Equal(HttpStatusCode.Conflict, second.Status);
        Assert.Equal(("accepted", 2L), (second.Body!["current"]!["status"]!.GetValue<string>(), second.Body["current"]!["version"]!.GetValue<long>()));
    }

    // spec "Cancelled" and "A day with a cancellation"
    [Fact]
    public async Task A_cancelled_order_stays_listed_but_is_left_out_of_the_summary()
    {
        var r = await RestaurantAsync();
        await SavedAsync(r, "C-101", 2382);
        await SavedAsync(r, "C-102", 6603);
        var cancelled = await SavedAsync(r, "C-103", 1516);

        var change = await ChangeAsync(r.OwnerToken, cancelled.OrderId, OrderStatuses.Cancelled, 1, "caller_cancelled");
        var (_, board) = await GetAsync(r.OwnerToken);

        Assert.Equal(("cancelled", "caller_cancelled"), (change.Body!["status"]!.GetValue<string>(), change.Body["cancelReason"]!.GetValue<string>()));
        Assert.Equal((2, 8985L), (board!["summary"]!["orders"]!.GetValue<int>(), board["summary"]!["revenueCents"]!.GetValue<long>()));
        Assert.Equal(3, board["orders"]!.AsArray().Count);
    }

    // spec "A step skipped"
    [Theory]
    [InlineData("picked_up", null, "not_allowed")]
    [InlineData("cancelled", null, "reason_required")]
    [InlineData("cancelled", "changed my mind", "reason_required")]
    [InlineData("eaten", null, "unknown_status")]
    public async Task A_move_that_is_not_the_next_step_is_refused_and_nothing_changes(string to, string? reason, string expected)
    {
        var r = await RestaurantAsync();
        var order = await SavedAsync(r, "C-101");

        var (status, body) = await ChangeAsync(r.StaffToken, order.OrderId, to, 1, reason);

        Assert.Equal((HttpStatusCode.BadRequest, expected), (status, body!["reason"]!.GetValue<string>()));
        Assert.Equal((OrderStatuses.Placed, 1L), ((await r.Orders.GetAsync(order.OrderId, Ct))!.Status, (await r.Orders.GetAsync(order.OrderId, Ct))!.Version));
    }

    [Fact]
    public async Task Owner_and_staff_both_move_an_order_through_the_day()
    {
        var r = await RestaurantAsync();
        var order = await SavedAsync(r, "C-101");

        Assert.Equal(HttpStatusCode.OK, (await ChangeAsync(r.StaffToken, order.OrderId, OrderStatuses.Accepted, 1)).Status);
        Assert.Equal(HttpStatusCode.OK, (await ChangeAsync(r.OwnerToken, order.OrderId, OrderStatuses.Ready, 2)).Status);
        var done = await ChangeAsync(r.StaffToken, order.OrderId, OrderStatuses.PickedUp, 3);

        Assert.Equal(("picked_up", 4L), (done.Body!["status"]!.GetValue<string>(), done.Body["version"]!.GetValue<long>()));
        Assert.NotNull(done.Body["acceptedAtUtc"]);
        Assert.NotNull(done.Body["readyAtUtc"]);
        Assert.NotNull(done.Body["pickedUpAtUtc"]);
    }

    [Fact]
    public async Task Another_day_is_listed_on_request()
    {
        var r = await RestaurantAsync();
        await SavedAsync(r, "C-101", placedAtUtc: new DateTimeOffset(2026, 11, 2, 18, 0, 0, TimeSpan.Zero)); // noon in Chicago

        var (_, day) = await GetAsync(r.OwnerToken, "?date=2026-11-02");
        var (_, nextDay) = await GetAsync(r.OwnerToken, "?date=2026-11-03");

        Assert.Equal(["C-101"], Numbers(day!));
        Assert.Equal("2026-11-02", day!["date"]!.GetValue<string>());
        Assert.Empty(Numbers(nextDay!));
    }

    [Fact]
    public async Task Another_restaurants_order_cannot_be_changed_and_home_services_have_no_orders()
    {
        var (mine, theirs, plumber) = (await RestaurantAsync(), await RestaurantAsync(), await RestaurantAsync(BusinessType.HomeServices));
        var order = await SavedAsync(mine, "C-101");

        Assert.Equal(HttpStatusCode.NotFound, (await ChangeAsync(theirs.OwnerToken, order.OrderId, OrderStatuses.Accepted, 1)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(plumber.OwnerToken)).Status);
        Assert.Equal(OrderStatuses.Placed, (await mine.Orders.GetAsync(order.OrderId, Ct))!.Status);
    }

    [Fact]
    public async Task A_change_is_logged_without_the_callers_name_or_number()
    {
        var r = await RestaurantAsync();
        var order = await SavedAsync(r, "C-171");

        await ChangeAsync(r.StaffToken, order.OrderId, OrderStatuses.Accepted, 1);

        Assert.Contains(host.Logs.Messages, m => m.StartsWith($"Order C-171 ({order.OrderId}): placed -> accepted by ", StringComparison.Ordinal));
        Assert.DoesNotContain(host.Logs.Messages, m => m.Contains("Zebediah", StringComparison.Ordinal) || m.Contains("5550177", StringComparison.Ordinal));
    }

    // ---------- task 2.2: the ready text (design K4) ----------

    private Infrastructure.Messaging.FakeTextSender Texts => _host.Services.GetRequiredService<Infrastructure.Messaging.FakeTextSender>();

    private static string UniquePhone() => "+1312" + Random.Shared.Next(2_000_000, 9_999_999).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>An order placed on a real call: the call is linked to it, as place_order does.</summary>
    private async Task<PlacedOrder> CalledInAsync(Restaurant r, string number, bool consent, string phone)
    {
        var context = _host.Context(r.TenantId);
        var conversations = new Infrastructure.Conversations.DynamoConversationStore(
            new TenantScopedTable(host.Table.Client, context, _host.Options), new PlatformTable(host.Table.Client, _host.Options), new TenantKeys(context), context);
        var call = await conversations.GetOrCreateAsync($"call-{Guid.NewGuid():N}", DateTimeOffset.UtcNow.AddMinutes(-3), phone, Ct);
        var order = Order(number, 1516, DateTimeOffset.UtcNow.AddSeconds(-30)) with { CustomerPhone = phone, ConversationId = call.Id, TextConsent = consent };
        await r.Orders.SaveAsync(order, Ct);
        await conversations.SaveAsync(call with { OrderId = order.OrderId }, [], Ct);
        return order;
    }

    private async Task<Application.Notifications.NotificationRecord?> ReadyRecordAsync(Restaurant r, string conversationId)
    {
        var context = _host.Context(r.TenantId);
        var store = new Infrastructure.Notifications.DynamoNotificationStore(new TenantScopedTable(host.Table.Client, context, _host.Options), new TenantKeys(context));
        return (await store.ListAsync(conversationId, Ct)).SingleOrDefault(n => n.Kind == Application.Notifications.NotificationKind.OrderReady);
    }

    // spec "Agreed to texts": once, even when two screens mark it ready.
    [Fact]
    public async Task A_caller_who_agreed_is_texted_once_when_the_order_is_ready()
    {
        var r = await RestaurantAsync();
        var phone = UniquePhone();
        var order = await CalledInAsync(r, "C-101", consent: true, phone);
        await ChangeAsync(r.StaffToken, order.OrderId, OrderStatuses.Accepted, 1);

        var ready = await ChangeAsync(r.StaffToken, order.OrderId, OrderStatuses.Ready, 2);
        var again = await ChangeAsync(r.OwnerToken, order.OrderId, OrderStatuses.Ready, 2); // the other tablet
        await ChangeAsync(r.StaffToken, order.OrderId, OrderStatuses.PickedUp, 3);

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.Conflict), (ready.Status, again.Status));
        // Only the ready text: the confirmation this test order never sent is not sent late by marking it ready.
        var text = Assert.Single(Texts.Sent, t => t.To == phone);
        Assert.Equal("Hyderabadi House: your order C-101 is ready for pickup. Reply STOP to opt out.", text.Body);
        Assert.Equal(Application.Notifications.NotificationStatus.Sent, (await ReadyRecordAsync(r, order.ConversationId))!.Status);
    }

    // spec "Did not agree"
    [Fact]
    public async Task A_caller_who_said_no_is_not_texted_and_the_call_says_why()
    {
        var r = await RestaurantAsync();
        var phone = UniquePhone();
        var order = await CalledInAsync(r, "C-102", consent: false, phone);
        await ChangeAsync(r.StaffToken, order.OrderId, OrderStatuses.Accepted, 1);

        await ChangeAsync(r.StaffToken, order.OrderId, OrderStatuses.Ready, 2);

        Assert.DoesNotContain(Texts.Sent, t => t.To == phone);
        var record = (await ReadyRecordAsync(r, order.ConversationId))!;
        Assert.Equal((Application.Notifications.NotificationStatus.Skipped, Application.Notifications.NotificationService.NoConsent), (record.Status, record.Reason));
    }

    [Fact]
    public async Task A_text_that_cannot_be_sent_does_not_stop_the_order_moving()
    {
        var r = await RestaurantAsync();
        var phone = UniquePhone();
        var order = await CalledInAsync(r, "C-103", consent: true, phone);
        await ChangeAsync(r.StaffToken, order.OrderId, OrderStatuses.Accepted, 1);
        Texts.Failing = Application.Messaging.TextFailure.Unavailable;
        try
        {
            var ready = await ChangeAsync(r.StaffToken, order.OrderId, OrderStatuses.Ready, 2);

            Assert.Equal((HttpStatusCode.OK, "ready"), (ready.Status, ready.Body!["status"]!.GetValue<string>()));
            Assert.Equal(Application.Notifications.NotificationStatus.Failed, (await ReadyRecordAsync(r, order.ConversationId))!.Status);
        }
        finally
        {
            Texts.Failing = null;
        }
    }

    [Fact]
    public async Task Orders_need_a_signed_in_member() =>
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(token: null!)).Status);
}
