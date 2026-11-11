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

/// <summary>dashboard-redesign task 2.2: search and filters on the call list (call-search spec), through the real API.</summary>
public sealed class ConversationSearchTests(WebApplicationFactory<Program> factory, DynamoDbTableFixture table)
    : IClassFixture<WebApplicationFactory<Program>>, IClassFixture<DynamoDbTableFixture>
{
    private readonly DashboardTestHost _host = new(factory, table);

    // Tuesday 2026-11-10 in Chicago (UTC-6).
    private static readonly DateTimeOffset Today = new(2026, 11, 10, 16, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Tenant(string Id, string Token, DynamoConversationStore Store);

    private async Task<Tenant> TenantAsync()
    {
        var (tenantId, user) = (DashboardTestHost.NewId("tenant"), DashboardTestHost.NewId("user"));
        await _host.Memberships(tenantId).AddMemberAsync(user, Ct);
        var context = _host.Context(tenantId);
        var tenantTable = new TenantScopedTable(table.Client, context, _host.Options);
        await new DynamoBusinessProfileStore(tenantTable, new TenantKeys(context), TimeProvider.System).SaveAsync(
            new BusinessProfile("Main Street Plumbing", "America/Chicago", [], "", [], "Hi", "", "", ["plumbing"]), Ct);
        var store = new DynamoConversationStore(tenantTable, new PlatformTable(table.Client, _host.Options), new TenantKeys(context), context);
        return new Tenant(tenantId, DashboardTestHost.Token(user), store);
    }

    private static async Task<Conversation> CallAsync(
        Tenant tenant, DateTimeOffset started, ConversationOutcome outcome, UrgencyLevel? urgency = null, string? name = null,
        string caller = "+15555550123", string category = "Active water leak", IReadOnlyList<string>? flags = null)
    {
        var conversation = await tenant.Store.GetOrCreateAsync($"call_{Guid.NewGuid():N}", started, caller, Ct);
        var summary = new ServiceSummary("plumbing", "active_leak", category, urgency, flags ?? [], null, [], [], "Customer reports a problem.");
        return await tenant.Store.SaveAsync(conversation with
        {
            EndedAtUtc = started.AddMinutes(2), Outcome = outcome, Summary = summary, CallerName = name, SafetyFlags = flags ?? [],
        }, [], Ct);
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> ListAsync(Tenant tenant, string query)
    {
        using var response = await _host.Client.SendAsync(_host.Get("/api/conversations?" + query, tenant.Token), Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, text.Length > 0 ? JsonDocument.Parse(text).RootElement.Clone() : default);
    }

    private static List<string> Ids(JsonElement body) => [.. body.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString()!)];

    [Fact]
    public async Task Search_by_name_is_case_insensitive_and_partial()
    {
        var tenant = await TenantAsync();
        var ram = await CallAsync(tenant, Today, ConversationOutcome.LeadCaptured, name: "Ram Patel");
        await CallAsync(tenant, Today.AddMinutes(-5), ConversationOutcome.Booked, name: "Pat Tester");

        var (status, body) = await ListAsync(tenant, "q=ram");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal([ram.Id], Ids(body));
        Assert.Equal("Ram Patel", body.GetProperty("items")[0].GetProperty("callerName").GetString());
    }

    [Fact]
    public async Task Search_by_number_digits_finds_the_caller_and_keeps_the_number_masked()
    {
        var tenant = await TenantAsync();
        var match = await CallAsync(tenant, Today, ConversationOutcome.Booked, caller: "+14023586295");
        await CallAsync(tenant, Today.AddMinutes(-5), ConversationOutcome.Booked, caller: "+15555550123");

        var (_, body) = await ListAsync(tenant, "q=6295");

        Assert.Equal([match.Id], Ids(body));
        Assert.Equal("***6295", body.GetProperty("items")[0].GetProperty("callerNumber").GetString());
        Assert.DoesNotContain("4023586295", body.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Search_by_problem()
    {
        var tenant = await TenantAsync();
        var drain = await CallAsync(tenant, Today, ConversationOutcome.Booked, category: "Clogged drain");
        await CallAsync(tenant, Today.AddMinutes(-5), ConversationOutcome.Booked);

        Assert.Equal([drain.Id], Ids((await ListAsync(tenant, "q=drain")).Body));
    }

    [Fact]
    public async Task Urgent_callbacks_this_week_combine_outcome_urgency_and_dates()
    {
        var tenant = await TenantAsync();
        var wanted = await CallAsync(tenant, Today, ConversationOutcome.LeadCaptured, UrgencyLevel.Urgent);
        var wantedEarlier = await CallAsync(tenant, Today.AddDays(-6), ConversationOutcome.LeadCaptured, UrgencyLevel.Urgent);
        await CallAsync(tenant, Today.AddDays(-8), ConversationOutcome.LeadCaptured, UrgencyLevel.Urgent); // before the range
        await CallAsync(tenant, Today, ConversationOutcome.LeadCaptured, UrgencyLevel.Soon);
        await CallAsync(tenant, Today, ConversationOutcome.Booked, UrgencyLevel.Urgent);

        var (_, body) = await ListAsync(tenant, "outcome=lead_captured&urgency=urgent&from=2026-11-04&to=2026-11-10");

        Assert.Equal([wanted.Id, wantedEarlier.Id], Ids(body)); // newest first
    }

    [Fact]
    public async Task Date_range_uses_the_business_local_day()
    {
        var tenant = await TenantAsync();
        var lateMonday = await CallAsync(tenant, new DateTimeOffset(2026, 11, 10, 5, 30, 0, TimeSpan.Zero), ConversationOutcome.Booked); // 23:30 Monday in Chicago
        var tuesday = await CallAsync(tenant, new DateTimeOffset(2026, 11, 10, 6, 30, 0, TimeSpan.Zero), ConversationOutcome.Booked); // 00:30 Tuesday

        Assert.Equal([tuesday.Id], Ids((await ListAsync(tenant, "from=2026-11-10&to=2026-11-10")).Body));
        Assert.Equal([lateMonday.Id], Ids((await ListAsync(tenant, "from=2026-11-09&to=2026-11-09")).Body));
    }

    [Fact]
    public async Task Safety_filter_lists_only_flagged_calls()
    {
        var tenant = await TenantAsync();
        var escalated = await CallAsync(tenant, Today, ConversationOutcome.SafetyEscalated, flags: ["life_safety"]);
        var review = await CallAsync(tenant, Today.AddMinutes(-1), ConversationOutcome.Booked, flags: ["safety_review"]);
        await CallAsync(tenant, Today.AddMinutes(-2), ConversationOutcome.Booked);

        Assert.Equal([escalated.Id, review.Id], Ids((await ListAsync(tenant, "safety=true")).Body));
    }

    [Theory]
    [InlineData("outcome=unknown", "outcome must be one of")]
    [InlineData("urgency=asap", "urgency must be one of")]
    [InlineData("from=11/10/2026", "yyyy-MM-dd")]
    [InlineData("from=2026-11-10&to=2026-11-01", "from must not be after to")]
    public async Task Invalid_filters_are_400_and_name_the_parameter(string query, string message)
    {
        var tenant = await TenantAsync();

        var (status, body) = await ListAsync(tenant, query);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains(message, body.GetProperty("title").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Another_tenants_calls_are_never_found()
    {
        var mine = await TenantAsync();
        var theirs = await TenantAsync();
        await CallAsync(theirs, Today, ConversationOutcome.LeadCaptured, name: "Ram Patel");

        Assert.Empty(Ids((await ListAsync(mine, "q=ram")).Body));
    }

    [Fact]
    public async Task A_full_page_continues_after_its_last_match_without_skipping_any()
    {
        var tenant = await TenantAsync();
        var urgent = new List<string>();
        for (var i = 0; i < 5; i++)
        {
            urgent.Add((await CallAsync(tenant, Today.AddMinutes(-2 * i), ConversationOutcome.Booked, UrgencyLevel.Urgent)).Id);
            await CallAsync(tenant, Today.AddMinutes(-2 * i - 1), ConversationOutcome.Booked, UrgencyLevel.Routine);
        }

        var first = (await ListAsync(tenant, "urgency=urgent&limit=2")).Body;
        var second = (await ListAsync(tenant, $"urgency=urgent&limit=2&cursor={first.GetProperty("nextCursor").GetString()}")).Body;
        var third = (await ListAsync(tenant, $"urgency=urgent&limit=2&cursor={second.GetProperty("nextCursor").GetString()}")).Body;

        Assert.Equal(urgent, [.. Ids(first), .. Ids(second), .. Ids(third)]);
        Assert.Equal(JsonValueKind.Null, third.GetProperty("nextCursor").ValueKind);
    }

    // Spec "Older calls not searched": the query service with a tiny scan limit.
    [Fact]
    public async Task A_search_says_when_it_stopped_at_the_scan_limit()
    {
        var tenant = await TenantAsync();
        for (var i = 0; i < 5; i++)
        {
            await CallAsync(tenant, Today.AddMinutes(-i), ConversationOutcome.Booked, name: i == 4 ? "Ram" : "Pat");
        }

        var context = _host.Context(tenant.Id);
        var tenantTable = new TenantScopedTable(table.Client, context, _host.Options);
        var queries = new ConversationQueries(tenant.Store, new DynamoScheduleStore(tenantTable, new TenantKeys(context)),
            new DynamoLeadStore(tenantTable, new TenantKeys(context)), new DynamoBusinessProfileStore(tenantTable, new TenantKeys(context), TimeProvider.System),
            new DynamoNotificationStore(tenantTable, new TenantKeys(context)), new DashboardSettings { SearchScanLimit = 3 });

        var page = await queries.SearchAsync(new ConversationFilter(Query: "ram"), 25, null, Ct);

        Assert.Empty(page.Items); // "Ram" is the 5th newest: beyond the 3 searched
        Assert.True(page.ScanLimitReached);
        Assert.NotNull(page.NextCursor);
        var more = await queries.SearchAsync(new ConversationFilter(Query: "ram"), 25, page.NextCursor, Ct);
        Assert.Equal("Ram", Assert.Single(more.Items).CallerName);
    }
}
