using System.Net;
using System.Text.Json;
using DispatchAi.Application.Conversations;
using DispatchAi.Application.Notifications;
using DispatchAi.Application.Scheduling;
using DispatchAi.Domain.Conversations;
using DispatchAi.Domain.Intake;
using DispatchAi.Domain.Profiles;
using DispatchAi.Domain.Scheduling;
using DispatchAi.Domain.Workflows;
using DispatchAi.Infrastructure.Conversations;
using DispatchAi.Infrastructure.Notifications;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.Infrastructure.Profiles;
using DispatchAi.Infrastructure.Scheduling;
using DispatchAi.IntegrationTests.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;

namespace DispatchAi.IntegrationTests.Dashboard;

/// <summary>conversation-history spec: the tenant-scoped, paged list and the detail view, through the real API.</summary>
public sealed class ConversationApiTests(WebApplicationFactory<Program> factory, DynamoDbTableFixture table)
    : IClassFixture<WebApplicationFactory<Program>>, IClassFixture<DynamoDbTableFixture>
{
    private readonly DashboardTestHost _host = new(factory, table);

    private static readonly DateTimeOffset Base = new(2026, 11, 2, 14, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A tenant with a member, so its API can be called.</summary>
    private async Task<(string TenantId, string Token, DynamoConversationStore Conversations)> TenantAsync()
    {
        var (tenantId, user) = (DashboardTestHost.NewId("tenant"), DashboardTestHost.NewId("user"));
        await _host.Memberships(tenantId).AddMemberAsync(user, Ct);
        var context = _host.Context(tenantId);
        var store = new DynamoConversationStore(
            new TenantScopedTable(table.Client, context, _host.Options), new PlatformTable(table.Client, _host.Options), new TenantKeys(context), context);
        return (tenantId, DashboardTestHost.Token(user), store);
    }

    private static async Task<Conversation> StoreCallAsync(DynamoConversationStore store, DateTimeOffset started, string? appointmentId = null)
    {
        var conversation = await store.GetOrCreateAsync($"call_{Guid.NewGuid():N}", started, "+15555550123", Ct);
        var summary = new ServiceSummary("plumbing", "active_leak", "Active water leak", UrgencyLevel.Urgent, [], null,
            [new ReportedAnswer("leak_location", "leak location", "ceiling", false)], [], "Customer reports active water leak (plumbing); leak location: ceiling.");
        return await store.SaveAsync(conversation with
        {
            EndedAtUtc = started.AddMinutes(3),
            Outcome = appointmentId is null ? ConversationOutcome.InfoOnly : ConversationOutcome.Booked,
            Summary = summary,
            AppointmentId = appointmentId,
        }, [new TranscriptTurn(Speaker.Assistant, "Hi, I'm an AI assistant.", 0.4), new TranscriptTurn(Speaker.Caller, "Water from the ceiling!", 3.1)], Ct);
    }

    private async Task<JsonElement> GetJsonAsync(string path, string token)
    {
        using var response = await _host.Client.SendAsync(_host.Get(path, token), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();
    }

    // --- spec: "Paged list" ---

    [Fact]
    public async Task First_page_has_25_newest_first_and_a_cursor_for_the_rest()
    {
        var (_, token, store) = await TenantAsync();
        for (var i = 0; i < 30; i++)
        {
            await StoreCallAsync(store, Base.AddMinutes(i));
        }

        var first = await GetJsonAsync("/api/conversations", token);

        var starts = first.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("startedAtUtc").GetDateTimeOffset()).ToList();
        Assert.Equal(25, starts.Count);
        Assert.Equal(starts.OrderByDescending(s => s), starts);
        Assert.Equal(Base.AddMinutes(29), starts[0]);

        var cursor = first.GetProperty("nextCursor").GetString();
        Assert.False(string.IsNullOrEmpty(cursor));

        var second = await GetJsonAsync($"/api/conversations?cursor={Uri.EscapeDataString(cursor!)}", token);
        Assert.Equal(5, second.GetProperty("items").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, second.GetProperty("nextCursor").ValueKind);
    }

    [Fact]
    public async Task List_entries_show_the_required_fields_with_a_masked_number()
    {
        var (_, token, store) = await TenantAsync();
        var stored = await StoreCallAsync(store, Base);

        var item = (await GetJsonAsync("/api/conversations", token)).GetProperty("items")[0];

        Assert.Equal(stored.Id, item.GetProperty("id").GetString());
        Assert.Equal("***0123", item.GetProperty("callerNumber").GetString());
        Assert.Equal(180, item.GetProperty("durationSeconds").GetDouble());
        Assert.Equal("plumbing", item.GetProperty("trade").GetString());
        Assert.Equal("urgent", item.GetProperty("urgency").GetString());
        Assert.Equal("info_only", item.GetProperty("outcome").GetString());
        Assert.Equal(0, item.GetProperty("safetyFlags").GetArrayLength());
        Assert.False(item.TryGetProperty("transcript", out _));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public async Task Page_size_outside_1_to_100_is_400(int limit)
    {
        var (_, token, _) = await TenantAsync();

        using var response = await _host.Client.SendAsync(_host.Get($"/api/conversations?limit={limit}", token), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Cursor_from_another_tenant_or_tampered_is_400()
    {
        var (_, tokenA, storeA) = await TenantAsync();
        var (_, tokenB, _) = await TenantAsync();
        for (var i = 0; i < 3; i++)
        {
            await StoreCallAsync(storeA, Base.AddMinutes(i));
        }

        var cursorA = (await GetJsonAsync("/api/conversations?limit=1", tokenA)).GetProperty("nextCursor").GetString()!;

        using var foreign = await _host.Client.SendAsync(_host.Get($"/api/conversations?cursor={Uri.EscapeDataString(cursorA)}", tokenB), Ct);
        using var garbage = await _host.Client.SendAsync(_host.Get("/api/conversations?cursor=not-a-cursor", tokenA), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, garbage.StatusCode);
    }

    // --- tenancy spec: "Tenant id in query string is ignored" / "User with membership is scoped to that tenant" ---

    [Fact]
    public async Task List_contains_only_the_members_own_tenant_even_with_another_tenant_id_in_the_query()
    {
        var (_, tokenA, storeA) = await TenantAsync();
        var (tenantB, _, storeB) = await TenantAsync();
        var mine = await StoreCallAsync(storeA, Base);
        await StoreCallAsync(storeB, Base.AddMinutes(1));

        var items = (await GetJsonAsync($"/api/conversations?tenantId={tenantB}", tokenA)).GetProperty("items");

        Assert.Equal([mine.Id], items.EnumerateArray().Select(i => i.GetProperty("id").GetString()));
    }

    [Fact]
    public async Task Unauthenticated_list_is_401()
    {
        using var response = await _host.Client.SendAsync(_host.Get("/api/conversations", token: null), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // --- spec: "Detail with booking" ---

    [Fact]
    public async Task Detail_includes_the_transcript_summary_and_the_booked_appointment_in_local_time()
    {
        var (tenantId, token, store) = await TenantAsync();
        var context = _host.Context(tenantId);
        var tenantTable = new TenantScopedTable(table.Client, context, _host.Options);
        await new DynamoBusinessProfileStore(tenantTable, new TenantKeys(context), TimeProvider.System).SaveAsync(new BusinessProfile(
            "Main Street Plumbing", "America/Chicago", [], "", [], "Hi", "", "", ["plumbing"]), Ct);

        var start = new DateTimeOffset(2026, 11, 30, 20, 0, 0, TimeSpan.Zero); // 14:00 CST
        var appointment = new Appointment("appt-p", "default", start, start.AddHours(2), "Pat Caller", "+15555550123", "1 Main St 62701",
            null, AppointmentStatus.Confirmed, Base);
        Assert.IsType<Booked>(await new DynamoScheduleStore(tenantTable, new TenantKeys(context))
            .TryBookAsync(new BookingRequest(appointment, [.. SlotCalculator.Units(start, SchedulingSettings.Default)]), Ct));
        var conversation = await StoreCallAsync(store, Base, appointmentId: "appt-p");

        var detail = await GetJsonAsync($"/api/conversations/{conversation.Id}", token);

        var transcript = detail.GetProperty("transcript");
        Assert.Equal(["assistant", "caller"], transcript.EnumerateArray().Select(t => t.GetProperty("speaker").GetString()));
        Assert.Equal("Water from the ceiling!", transcript[1].GetProperty("text").GetString());
        Assert.Equal(3.1, transcript[1].GetProperty("offsetSeconds").GetDouble());
        Assert.StartsWith("Customer reports", detail.GetProperty("summary").GetProperty("technicianSummary").GetString());
        Assert.Equal("booked", detail.GetProperty("outcome").GetString());

        var booked = detail.GetProperty("appointment");
        Assert.Equal("Monday, November 30 at 2 PM", booked.GetProperty("spoken").GetString());
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 14, 0, 0, TimeSpan.FromHours(-6)), booked.GetProperty("startLocal").GetDateTimeOffset());
        Assert.Equal(TimeSpan.FromHours(-6), booked.GetProperty("startLocal").GetDateTimeOffset().Offset);
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("lead").ValueKind);
        Assert.Empty(detail.GetProperty("notifications").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("transfer").ValueKind);
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("latency").ValueKind);
    }

    // --- caller-confirmations task 3.2: the caller's texts on the call ---

    [Fact]
    public async Task Detail_lists_the_callers_texts_with_their_status()
    {
        var (tenantId, token, store) = await TenantAsync();
        var conversation = await StoreCallAsync(store, Base);
        var context = _host.Context(tenantId);
        var notifications = new DynamoNotificationStore(new TenantScopedTable(table.Client, context, _host.Options), new TenantKeys(context));
        var booking = (await notifications.ClaimAsync(conversation.Id, NotificationKind.BookingConfirmation, Base, TimeSpan.FromSeconds(30), Ct))!;
        await notifications.MarkSentAsync(booking, Base.AddSeconds(3), 1, Ct);
        var callback = (await notifications.ClaimAsync(conversation.Id, NotificationKind.CallbackConfirmation, Base, TimeSpan.FromSeconds(30), Ct))!;
        await notifications.MarkSkippedAsync(callback, NotificationService.OptedOut, Ct);

        var list = (await GetJsonAsync($"/api/conversations/{conversation.Id}", token)).GetProperty("notifications").EnumerateArray()
            .Select(n => (n.GetProperty("kind").GetString(), n.GetProperty("status").GetString(), n.GetProperty("reason").GetString()))
            .ToList();

        Assert.Equal([("booking_confirmation", "sent", null), ("callback_confirmation", "skipped", "opted_out")], list);
    }

    // --- smoother-call-turns task 3.3: call timing ---

    [Fact]
    public async Task Detail_shows_the_call_timing_with_unknown_components_as_null()
    {
        var (_, token, store) = await TenantAsync();
        var conversation = await StoreCallAsync(store, Base);
        await store.SaveAsync(conversation with { Latency = new CallLatency(2, 1418, 1892, 334, 101, null, null) }, null, Ct);

        var latency = (await GetJsonAsync($"/api/conversations/{conversation.Id}", token)).GetProperty("latency");

        Assert.Equal((2, 1418, 1892, 334, 101), (latency.GetProperty("turns").GetInt32(), latency.GetProperty("turnAverageMs").GetInt32(),
            latency.GetProperty("turnMaxMs").GetInt32(), latency.GetProperty("transcriberAverageMs").GetInt32(), latency.GetProperty("endpointingAverageMs").GetInt32()));
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (latency.GetProperty("modelAverageMs").ValueKind, latency.GetProperty("voiceAverageMs").ValueKind));
    }

    // --- live-transfer spec: "Dashboard shows the transfer" ---

    [Fact]
    public async Task Detail_shows_the_transfer_with_its_time_and_status()
    {
        var (_, token, store) = await TenantAsync();
        var conversation = await StoreCallAsync(store, Base);
        await store.SaveAsync(conversation with { Transfer = new CallTransfer(TransferStatus.NotAnswered, Base.AddMinutes(1), "no_answer") }, null, Ct);

        var transfer = (await GetJsonAsync($"/api/conversations/{conversation.Id}", token)).GetProperty("transfer");

        Assert.Equal(("not_answered", "no_answer"), (transfer.GetProperty("status").GetString(), transfer.GetProperty("reason").GetString()));
        Assert.Equal(Base.AddMinutes(1), transfer.GetProperty("atUtc").GetDateTimeOffset());
    }

    // --- business-notifications spec: "Failed notification visible" ---

    [Fact]
    public async Task Detail_lists_the_calls_notifications_with_time_or_reason()
    {
        var (tenantId, token, store) = await TenantAsync();
        var conversation = await StoreCallAsync(store, Base);
        var context = _host.Context(tenantId);
        var notifications = new DynamoNotificationStore(new TenantScopedTable(table.Client, context, _host.Options), new TenantKeys(context));
        var safety = (await notifications.ClaimAsync(conversation.Id, NotificationKind.Safety, Base, TimeSpan.FromSeconds(30), Ct))!;
        await notifications.MarkSentAsync(safety, Base.AddSeconds(2), 2, Ct);
        var callback = (await notifications.ClaimAsync(conversation.Id, NotificationKind.UrgentCallback, Base, TimeSpan.FromSeconds(30), Ct))!;
        await notifications.MarkFailedAsync(callback, "unavailable", Ct);

        var detail = await GetJsonAsync($"/api/conversations/{conversation.Id}", token);

        var list = detail.GetProperty("notifications").EnumerateArray().ToList();
        Assert.Equal(2, list.Count);
        Assert.Equal(("safety", "sent", 2), (list[0].GetProperty("kind").GetString(), list[0].GetProperty("status").GetString(), list[0].GetProperty("recipients").GetInt32()));
        Assert.Equal(Base.AddSeconds(2), list[0].GetProperty("sentAtUtc").GetDateTimeOffset());
        Assert.Equal(("urgent_callback", "failed", "unavailable"),
            (list[1].GetProperty("kind").GetString(), list[1].GetProperty("status").GetString(), list[1].GetProperty("reason").GetString()));
        Assert.Equal(JsonValueKind.Null, list[1].GetProperty("sentAtUtc").ValueKind);
    }

    [Fact]
    public async Task Me_includes_the_business_name_and_time_zone()
    {
        var (tenantId, token, _) = await TenantAsync();
        var context = _host.Context(tenantId);
        await new DynamoBusinessProfileStore(new TenantScopedTable(table.Client, context, _host.Options), new TenantKeys(context), TimeProvider.System)
            .SaveAsync(new BusinessProfile("Main Street Plumbing", "America/Chicago", [], "", [], "Hi", "", "", ["plumbing"]), Ct);

        var me = await GetJsonAsync("/api/me", token);

        Assert.Equal(("Main Street Plumbing", "America/Chicago"), (me.GetProperty("businessName").GetString(), me.GetProperty("timeZone").GetString()));
        Assert.False(me.GetProperty("notificationsConfigured").GetBoolean());
    }

    [Fact]
    public async Task Me_says_whether_notification_addresses_are_set()
    {
        var (tenantId, token, _) = await TenantAsync();
        var context = _host.Context(tenantId);
        await new DynamoBusinessProfileStore(new TenantScopedTable(table.Client, context, _host.Options), new TenantKeys(context), TimeProvider.System)
            .SaveAsync(new BusinessProfile("Main Street Plumbing", "America/Chicago", [], "", [], "Hi", "", "", ["plumbing"]) { NotificationEmails = ["owner@example.com"] }, Ct);

        var me = await GetJsonAsync("/api/me", token);

        Assert.True(me.GetProperty("notificationsConfigured").GetBoolean());
    }

    // --- spec: "Detail of another tenant's conversation" ---

    [Fact]
    public async Task Another_tenants_conversation_is_404()
    {
        var (_, tokenA, _) = await TenantAsync();
        var (_, _, storeB) = await TenantAsync();
        var theirs = await StoreCallAsync(storeB, Base);

        using var response = await _host.Client.SendAsync(_host.Get($"/api/conversations/{theirs.Id}", tokenA), Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("does-not-exist")]
    [InlineData("a%23b")] // an id containing '#'
    public async Task Unknown_or_malformed_id_is_404(string id)
    {
        var (_, token, _) = await TenantAsync();

        using var response = await _host.Client.SendAsync(_host.Get($"/api/conversations/{id}", token), Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
