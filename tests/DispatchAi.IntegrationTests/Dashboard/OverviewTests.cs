using System.Net;
using System.Text.Json;
using DispatchAi.Application.Conversations;
using DispatchAi.Application.Notifications;
using DispatchAi.Domain.Conversations;
using DispatchAi.Domain.Intake;
using DispatchAi.Domain.Profiles;
using DispatchAi.Domain.Workflows;
using DispatchAi.Infrastructure.Conversations;
using DispatchAi.Infrastructure.Leads;
using DispatchAi.Infrastructure.Notifications;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.Infrastructure.Profiles;
using DispatchAi.Infrastructure.Scheduling;
using DispatchAi.IntegrationTests.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;

namespace DispatchAi.IntegrationTests.Dashboard;

/// <summary>dashboard-redesign task 4.1: the overview (business-overview spec) on DynamoDB Local, with a fixed clock.</summary>
public sealed class OverviewTests(WebApplicationFactory<Program> factory, DynamoDbTableFixture table)
    : IClassFixture<WebApplicationFactory<Program>>, IClassFixture<DynamoDbTableFixture>
{
    private readonly DashboardTestHost _host = new(factory, table);

    // Tuesday 2026-11-10, 12:00 in Chicago (UTC-6). The week is Wednesday 4 to Tuesday 10 November.
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 18, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed record Tenant(string Id, string Token, DynamoConversationStore Store, DynamoNotificationStore Notifications, ConversationQueries Queries);

    /// <summary>A business open Monday to Saturday, 8:00 to 17:00, closed on Sunday.</summary>
    private async Task<Tenant> TenantAsync()
    {
        var (tenantId, user) = (DashboardTestHost.NewId("tenant"), DashboardTestHost.NewId("user"));
        await _host.Memberships(tenantId).AddMemberAsync(user, Ct);
        var context = _host.Context(tenantId);
        var tenantTable = new TenantScopedTable(table.Client, context, _host.Options);
        var keys = new TenantKeys(context);
        var profiles = new DynamoBusinessProfileStore(tenantTable, keys, TimeProvider.System);
        await profiles.SaveAsync(new BusinessProfile("Main Street Plumbing", "America/Chicago",
            [.. new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday }
                .Select(d => new BusinessHours(d, new TimeOnly(8, 0), new TimeOnly(17, 0)))],
            "", [], "Hi", "", "", ["plumbing"]), Ct);
        var store = new DynamoConversationStore(tenantTable, new PlatformTable(table.Client, _host.Options), keys, context);
        var notifications = new DynamoNotificationStore(tenantTable, keys);
        var queries = new ConversationQueries(store, new DynamoScheduleStore(tenantTable, keys), new DynamoLeadStore(tenantTable, keys), profiles,
            notifications, new DashboardSettings(), new FixedTime(Now));
        return new Tenant(tenantId, DashboardTestHost.Token(user), store, notifications, queries);
    }

    /// <summary>A call at a local Chicago time in November 2026 (UTC-6).</summary>
    private static DateTimeOffset Local(int day, int hour, int minute = 0) => new DateTimeOffset(2026, 11, day, hour, minute, 0, TimeSpan.FromHours(-6)).ToUniversalTime();

    private static async Task<Conversation> CallAsync(
        Tenant tenant, DateTimeOffset started, ConversationOutcome? outcome, UrgencyLevel? urgency = null, string? name = null, int? replyMs = null,
        IReadOnlyList<string>? flags = null, CallTransfer? transfer = null, string? orderId = null)
    {
        var conversation = await tenant.Store.GetOrCreateAsync($"call_{Guid.NewGuid():N}", started, "+14023586295", Ct);
        return await tenant.Store.SaveAsync(conversation with
        {
            EndedAtUtc = started.AddMinutes(2),
            Outcome = outcome,
            Summary = new ServiceSummary("plumbing", "active_leak", "Active water leak", urgency, flags ?? [], null, [], [], "Customer reports a leak."),
            CallerName = name,
            SafetyFlags = flags ?? [],
            Transfer = transfer,
            OrderId = orderId,
            Latency = replyMs is { } ms ? new CallLatency(4, ms, ms + 1000, 300, 200, 900, 300) : null,
        }, [], Ct);
    }

    private static async Task AlertAsync(Tenant tenant, Conversation call, NotificationKind kind, bool sent)
    {
        var claim = (await tenant.Notifications.ClaimAsync(call.Id, kind, Now, TimeSpan.FromSeconds(30), Ct))!;
        _ = sent ? await tenant.Notifications.MarkSentAsync(claim, Now, 1, Ct) : await tenant.Notifications.MarkFailedAsync(claim, "unavailable", Ct);
    }

    [Fact]
    public async Task A_mixed_week_gives_its_figures_per_day_and_follow_up()
    {
        var tenant = await TenantAsync();
        var todayBooked = await CallAsync(tenant, Local(10, 10), ConversationOutcome.Booked, UrgencyLevel.Urgent, replyMs: 2000);
        await AlertAsync(tenant, todayBooked, NotificationKind.UrgentBooking, sent: true); // booked and alerted: no follow-up
        var mondayBooked = await CallAsync(tenant, Local(9, 10), ConversationOutcome.Booked, UrgencyLevel.Urgent, replyMs: 3000);
        await AlertAsync(tenant, mondayBooked, NotificationKind.UrgentBooking, sent: false); // its alert failed
        await CallAsync(tenant, Local(8, 11), ConversationOutcome.Booked); // Sunday: after hours
        var sundayCallback = await CallAsync(tenant, Local(8, 12), ConversationOutcome.LeadCaptured, UrgencyLevel.Soon); // after hours
        var ram = await CallAsync(tenant, Local(7, 10), ConversationOutcome.LeadCaptured, UrgencyLevel.Soon, name: "Ram");
        var safety = await CallAsync(tenant, Local(5, 10), ConversationOutcome.SafetyEscalated, UrgencyLevel.Urgent, flags: [SummaryBuilder.LifeSafetyFlag]);
        await CallAsync(tenant, Local(4, 10), ConversationOutcome.Abandoned);
        await CallAsync(tenant, Local(3, 10), ConversationOutcome.Booked); // before the week

        var overview = await tenant.Queries.OverviewAsync(Ct);

        // spec "Figures for a mixed week" and "Average reply time" (one call without timing is left out).
        Assert.Equal(new OverviewFigures(7, 3, 2, 1, 1, 2, 2500), overview.Week);
        Assert.Equal(new OverviewFigures(1, 1, 0, 0, 0, 0, 2000), overview.Today);

        // spec "A quiet day": Friday 6 November shows 0.
        Assert.Equal([1, 1, 0, 1, 2, 1, 1], overview.PerDay.Select(d => d.Calls));
        Assert.Equal((new DateOnly(2026, 11, 4), new DateOnly(2026, 11, 10)), (overview.PerDay[0].Date, overview.PerDay[^1].Date));

        // spec "Callback request listed" and "Booked call not listed": newest first, one reason each.
        Assert.Equal(
            [(mondayBooked.Id, "alert_not_sent"), (sundayCallback.Id, "callback_requested"), (ram.Id, "callback_requested"), (safety.Id, "safety_escalated")],
            overview.FollowUp.Select(f => (f.Id, f.Reason)));
        var ramEntry = overview.FollowUp.Single(f => f.Id == ram.Id);
        Assert.Equal(("Ram", "***6295", "Active water leak"), (ramEntry.CallerName, ramEntry.CallerNumber, ramEntry.Problem));
        Assert.Equal("America/Chicago", overview.TimeZone);
        Assert.Equal(todayBooked.Id, overview.Recent[0].Id);
    }

    [Fact]
    public async Task A_transfer_not_answered_needs_follow_up()
    {
        var tenant = await TenantAsync();
        var call = await CallAsync(tenant, Local(10, 9), ConversationOutcome.LeadCaptured, transfer: new CallTransfer(TransferStatus.NotAnswered, Local(10, 9), "no_answer"));

        Assert.Equal("transfer_not_answered", Assert.Single((await tenant.Queries.OverviewAsync(Ct)).FollowUp).Reason);
        Assert.Equal(call.Id, (await tenant.Queries.OverviewAsync(Ct)).FollowUp[0].Id);
    }

    // phone-ordering task 5.1 (design P7): an order counts as handled; its failed kitchen email needs follow-up.
    [Fact]
    public async Task A_placed_order_is_handled_and_a_failed_kitchen_email_needs_follow_up()
    {
        var tenant = await TenantAsync();
        var emailed = await CallAsync(tenant, Local(10, 9), ConversationOutcome.OrderPlaced, orderId: "ord_a");
        await AlertAsync(tenant, emailed, NotificationKind.OrderPlaced, sent: true);
        var failed = await CallAsync(tenant, Local(10, 10), ConversationOutcome.OrderPlaced, orderId: "ord_b");
        await AlertAsync(tenant, failed, NotificationKind.OrderPlaced, sent: false);

        var overview = await tenant.Queries.OverviewAsync(Ct);

        Assert.Equal(2, overview.Today.Booked);
        Assert.Equal([(failed.Id, "alert_not_sent")], overview.FollowUp.Select(f => (f.Id, f.Reason)));
    }

    [Fact]
    public async Task Days_follow_the_business_time_zone_at_midnight()
    {
        var tenant = await TenantAsync();
        await CallAsync(tenant, Local(9, 23, 30), ConversationOutcome.Booked); // Monday 23:30 local, already Tuesday in UTC
        await CallAsync(tenant, Local(10, 0, 30), ConversationOutcome.Booked); // Tuesday 00:30 local

        var overview = await tenant.Queries.OverviewAsync(Ct);

        Assert.Equal(1, overview.Today.Calls);
        Assert.Equal([1, 1], overview.PerDay.TakeLast(2).Select(d => d.Calls));
    }

    [Fact]
    public async Task A_new_business_has_an_empty_overview()
    {
        var overview = await (await TenantAsync()).Queries.OverviewAsync(Ct);

        Assert.Equal(new OverviewFigures(0, 0, 0, 0, 0, 0, null), overview.Week);
        Assert.Equal(7, overview.PerDay.Count);
        Assert.Empty(overview.FollowUp);
        Assert.Empty(overview.Recent);
    }

    // spec "Another tenant's calls are never counted", through the real endpoint (with the real clock).
    [Fact]
    public async Task The_endpoint_counts_only_the_signed_in_business()
    {
        var mine = await TenantAsync();
        var theirs = await TenantAsync();
        await CallAsync(mine, DateTimeOffset.UtcNow.AddMinutes(-5), ConversationOutcome.Booked);
        for (var i = 0; i < 3; i++)
        {
            await CallAsync(theirs, DateTimeOffset.UtcNow.AddMinutes(-5 - i), ConversationOutcome.LeadCaptured, name: "Ram");
        }

        using var response = await _host.Client.SendAsync(_host.Get("/api/overview", mine.Token), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
        Assert.Equal(1, body.GetProperty("week").GetProperty("calls").GetInt32());
        Assert.Empty(body.GetProperty("followUp").EnumerateArray());
        Assert.Equal(7, body.GetProperty("perDay").GetArrayLength());
        Assert.DoesNotContain("Ram", body.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_endpoint_needs_a_signed_in_member()
    {
        using var response = await _host.Client.SendAsync(_host.Get("/api/overview", token: null), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
