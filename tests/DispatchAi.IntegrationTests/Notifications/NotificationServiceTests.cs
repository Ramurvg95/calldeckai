using DispatchAi.Application.Conversations;
using DispatchAi.Application.Intake;
using DispatchAi.Application.Leads;
using DispatchAi.Application.Notifications;
using DispatchAi.Application.Profiles;
using DispatchAi.Application.Tenancy;
using DispatchAi.Domain.Intake;
using DispatchAi.Domain.Profiles;
using DispatchAi.Domain.Workflows;
using DispatchAi.Infrastructure;
using DispatchAi.Infrastructure.Notifications;
using DispatchAi.IntegrationTests.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DispatchAi.IntegrationTests.Notifications;

/// <summary>
/// Notifications tasks 2.1 and 2.2: the service with the real container, DynamoDB Local and the fake sender. At most
/// once per kind, outcomes recorded, failed alerts retried, missing ones created from the call's facts.
/// </summary>
public sealed class NotificationServiceTests(DynamoDbTableFixture fixture) : IClassFixture<DynamoDbTableFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ServiceProvider Services(string? sender = FakeEmailSender.SenderName) =>
        new ServiceCollection()
            .AddLogging()
            .AddDispatchAiInfrastructure(
                new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["DynamoDb:ServiceUrl"] = fixture.ServiceUrl,
                    ["DynamoDb:TableName"] = fixture.TableName,
                    ["Notifications:Sender"] = sender,
                    ["Notifications:DashboardBaseUrl"] = "https://dash.example.com",
                    ["Notifications:SendTimeout"] = "00:00:00.300",
                }).Build(),
                requireReviewedSafetyRules: false)
            .BuildServiceProvider();

    private sealed class Call(IServiceScope scope, string conversationId) : IDisposable
    {
        public string Id => conversationId;

        public T Get<T>() where T : notnull => scope.ServiceProvider.GetRequiredService<T>();

        public Task<IReadOnlyDictionary<NotificationKind, NotificationOutcome>> NotifyAsync() => Get<CallNotifier>().NotifyAsync(Id, "+12175550999", Ct);

        public Task<IReadOnlyList<NotificationRecord>> RecordsAsync() => Get<INotificationStore>().ListAsync(Id, Ct);

        public void Dispose() => scope.Dispose();
    }

    /// <summary>A new tenant with its profile and a started call.</summary>
    private static async Task<Call> NewCallAsync(ServiceProvider services, params string[] addresses)
    {
        var scope = services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set($"t-{Guid.NewGuid():N}");
        await scope.ServiceProvider.GetRequiredService<BusinessProfileService>().SaveAsync(
            new BusinessProfile("Main Street Plumbing", "America/Chicago", [], "", [], "Hi", "", "", ["plumbing"]) { NotificationEmails = addresses }, Ct);
        var conversation = await scope.ServiceProvider.GetRequiredService<IConversationStore>()
            .GetOrCreateAsync($"vapi-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, "+12175550999", Ct);
        return new Call(scope, conversation.Id);
    }

    private static Task EscalateAsync(Call call, string ruleId = "gas_odor") =>
        call.Get<IntakeSessionService>().UpdateAsync(call.Id, s => (s with { EscalatedRuleId = ruleId }, 0), Ct);

    private static async Task LinkLeadAsync(Call call, UrgencyLevel urgency)
    {
        var summary = new ServiceSummary("plumbing", "active_leak", "Active water leak", urgency, [], null, [], [], "Customer reports a leak.");
        var lead = new Lead($"lead-{Guid.NewGuid():N}", "Ram Patel", "+12175550123", false, null, null, "plumbing", "active_leak", urgency, [], summary, call.Id, DateTimeOffset.UtcNow);
        await call.Get<ILeadStore>().SaveAsync(lead, Ct);
        var conversations = call.Get<IConversationStore>();
        await conversations.SaveAsync((await conversations.GetAsync(call.Id, Ct))! with { LeadId = lead.Id }, null, Ct);
    }

    [Fact]
    public async Task Escalated_call_sends_one_safety_email_to_the_tenants_addresses()
    {
        using var services = Services();
        using var call = await NewCallAsync(services, "owner@example.com");
        await EscalateAsync(call);

        var first = await call.NotifyAsync();
        var second = await call.NotifyAsync();

        Assert.Equal(NotificationOutcome.Sent, first[NotificationKind.Safety]);
        Assert.Equal(NotificationOutcome.AlreadyHandled, second[NotificationKind.Safety]);
        var email = Assert.Single(services.GetRequiredService<FakeEmailSender>().Sent);
        Assert.Equal(["owner@example.com"], email.To);
        Assert.StartsWith("[SAFETY] Gas odor: call back now", email.Subject, StringComparison.Ordinal);
        Assert.Contains("Callback number: +12175550999", email.Body, StringComparison.Ordinal);
        Assert.Contains($"https://dash.example.com/conversations/{call.Id}", email.Body, StringComparison.Ordinal);
        var record = Assert.Single(await call.RecordsAsync());
        Assert.Equal((NotificationStatus.Sent, 1), (record.Status, record.Recipients));
    }

    [Fact]
    public async Task No_address_configured_sends_nothing_and_records_why()
    {
        using var services = Services();
        using var call = await NewCallAsync(services);
        await EscalateAsync(call);

        Assert.Equal(NotificationOutcome.Skipped, (await call.NotifyAsync())[NotificationKind.Safety]);

        Assert.Equal(0, services.GetRequiredService<FakeEmailSender>().Attempts);
        Assert.Equal((NotificationStatus.Skipped, NotificationService.NoAddress), (await call.RecordsAsync()).Select(r => (r.Status, r.Reason)).Single());
    }

    [Fact]
    public async Task No_sender_configured_sends_nothing_and_records_why()
    {
        using var services = Services(sender: null);
        using var call = await NewCallAsync(services, "owner@example.com");
        await EscalateAsync(call);

        Assert.Equal(NotificationOutcome.Skipped, (await call.NotifyAsync())[NotificationKind.Safety]);

        Assert.Equal((NotificationStatus.Skipped, NotificationService.NoSender), (await call.RecordsAsync()).Select(r => (r.Status, r.Reason)).Single());
    }

    [Fact]
    public async Task Failed_alert_is_sent_once_on_retry_and_a_sent_one_is_never_resent()
    {
        using var services = Services();
        var fake = services.GetRequiredService<FakeEmailSender>();
        using var call = await NewCallAsync(services, "owner@example.com");
        await EscalateAsync(call);
        fake.Failing = EmailFailure.Unavailable;

        Assert.Equal(NotificationOutcome.Failed, (await call.NotifyAsync())[NotificationKind.Safety]);
        Assert.Equal((NotificationStatus.Failed, "unavailable"), (await call.RecordsAsync()).Select(r => (r.Status, r.Reason)).Single());

        fake.Failing = null;
        await call.Get<CallNotifier>().RetryFailedAsync(call.Id, null, Ct);
        Assert.Single(fake.Sent); // the later tool call's retry sent it

        await call.Get<CallNotifier>().RetryFailedAsync(call.Id, null, Ct);
        await call.NotifyAsync();

        Assert.Single(fake.Sent);
        Assert.Equal(2, fake.Attempts);
        var record = Assert.Single(await call.RecordsAsync());
        Assert.Equal((NotificationStatus.Sent, 2), (record.Status, record.Attempts));
    }

    [Fact]
    public async Task Slow_email_service_fails_within_the_send_timeout()
    {
        using var services = Services();
        services.GetRequiredService<FakeEmailSender>().Delay = TimeSpan.FromSeconds(30);
        using var call = await NewCallAsync(services, "owner@example.com");
        await EscalateAsync(call);
        var clock = System.Diagnostics.Stopwatch.StartNew();

        Assert.Equal(NotificationOutcome.Failed, (await call.NotifyAsync())[NotificationKind.Safety]);

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"took {clock.Elapsed}");
        Assert.Equal((NotificationStatus.Failed, NotificationService.Timeout), (await call.RecordsAsync()).Select(r => (r.Status, r.Reason)).Single());
    }

    [Fact]
    public async Task Missing_safety_alert_is_created_from_the_escalated_session()
    {
        using var services = Services();
        using var call = await NewCallAsync(services, "owner@example.com");
        await EscalateAsync(call, "carbon_monoxide"); // escalated with no alert recorded, as if storage was down mid-call

        await call.Get<CallNotifier>().RetryFailedAsync(call.Id, null, Ct); // the cheap check finds nothing to retry
        Assert.Empty(services.GetRequiredService<FakeEmailSender>().Sent);

        await call.NotifyAsync(); // the end-of-call path creates what is missing

        Assert.StartsWith("[SAFETY] Carbon monoxide", Assert.Single(services.GetRequiredService<FakeEmailSender>().Sent).Subject, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(UrgencyLevel.Urgent, 1)]
    [InlineData(UrgencyLevel.Routine, 0)]
    public async Task Callback_request_is_emailed_only_when_urgent(UrgencyLevel urgency, int emails)
    {
        using var services = Services();
        using var call = await NewCallAsync(services, "owner@example.com");
        await LinkLeadAsync(call, urgency);

        await call.NotifyAsync();

        var sent = services.GetRequiredService<FakeEmailSender>().Sent;
        Assert.Equal(emails, sent.Count);
        Assert.All(sent, e => Assert.Contains("Callback number: +12175550123", e.Body, StringComparison.Ordinal));
        Assert.Equal(emails, (await call.RecordsAsync()).Count(r => r.Kind == NotificationKind.UrgentCallback));
    }
}
