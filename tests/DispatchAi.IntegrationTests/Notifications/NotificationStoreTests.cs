using DispatchAi.Application.Notifications;
using DispatchAi.Application.Tenancy;
using DispatchAi.Infrastructure.Notifications;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.IntegrationTests.Persistence;
using Microsoft.Extensions.Options;

namespace DispatchAi.IntegrationTests.Notifications;

/// <summary>Notifications task 1.3: claim, lease, mark and take-over on DynamoDB Local (design N2).</summary>
public sealed class NotificationStoreTests(DynamoDbTableFixture fixture) : IClassFixture<DynamoDbTableFixture>
{
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 15, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Lease = TimeSpan.FromSeconds(30);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private DynamoNotificationStore StoreFor(string tenantId)
    {
        var context = new TenantContext();
        context.Set(tenantId);
        var options = Options.Create(new DynamoDbOptions { TableName = fixture.TableName });
        return new DynamoNotificationStore(new TenantScopedTable(fixture.Client, context, options), new TenantKeys(context));
    }

    private static string NewTenant() => $"tenant-{Guid.NewGuid():N}";

    private static string NewCall() => $"call-{Guid.NewGuid():N}";

    [Fact]
    public async Task First_claim_wins_and_a_second_is_refused_while_the_lease_is_live()
    {
        var store = StoreFor(NewTenant());
        var call = NewCall();

        var first = await store.ClaimAsync(call, NotificationKind.Safety, Now, Lease, Ct);
        var second = await store.ClaimAsync(call, NotificationKind.Safety, Now.AddSeconds(29), Lease, Ct);

        Assert.NotNull(first);
        Assert.Null(second);
        var record = Assert.Single(await store.ListAsync(call, Ct));
        Assert.Equal((NotificationKind.Safety, NotificationStatus.Sending, 1), (record.Kind, record.Status, record.Attempts));
    }

    [Fact]
    public async Task Sent_record_is_never_claimed_again()
    {
        var store = StoreFor(NewTenant());
        var call = NewCall();
        var claim = (await store.ClaimAsync(call, NotificationKind.UrgentBooking, Now, Lease, Ct))!;

        Assert.True(await store.MarkSentAsync(claim, Now.AddSeconds(1), 2, Ct));

        Assert.Null(await store.ClaimAsync(call, NotificationKind.UrgentBooking, Now.AddHours(1), Lease, Ct));
        var record = Assert.Single(await store.ListAsync(call, Ct));
        Assert.Equal((NotificationStatus.Sent, 2, Now.AddSeconds(1), (string?)null), (record.Status, record.Recipients, record.SentAtUtc, record.Reason));
    }

    [Fact]
    public async Task Skipped_record_is_final()
    {
        var store = StoreFor(NewTenant());
        var call = NewCall();
        var claim = (await store.ClaimAsync(call, NotificationKind.UrgentCallback, Now, Lease, Ct))!;

        Assert.True(await store.MarkSkippedAsync(claim, "no_address", Ct));

        Assert.Null(await store.ClaimAsync(call, NotificationKind.UrgentCallback, Now.AddHours(1), Lease, Ct));
        Assert.Equal((NotificationStatus.Skipped, "no_address"), (await store.ListAsync(call, Ct)).Select(r => (r.Status, r.Reason)).Single());
    }

    [Fact]
    public async Task A_record_skipped_for_no_consent_can_be_taken_over_but_other_skips_cannot()
    {
        var store = StoreFor(NewTenant());
        var call = NewCall();
        Assert.True(await store.MarkSkippedAsync((await store.ClaimAsync(call, NotificationKind.CallbackConfirmation, Now, Lease, Ct))!, NotificationService.NoConsent, Ct));
        Assert.True(await store.MarkSkippedAsync((await store.ClaimAsync(call, NotificationKind.BookingConfirmation, Now, Lease, Ct))!, NotificationService.OptedOut, Ct));

        Assert.NotNull(await store.ClaimAsync(call, NotificationKind.CallbackConfirmation, Now.AddSeconds(1), Lease, Ct)); // the caller agreed later
        Assert.Null(await store.ClaimAsync(call, NotificationKind.BookingConfirmation, Now.AddSeconds(1), Lease, Ct)); // opted out stays final
    }

    [Fact]
    public async Task Failed_record_is_taken_over_and_then_sent()
    {
        var store = StoreFor(NewTenant());
        var call = NewCall();
        var first = (await store.ClaimAsync(call, NotificationKind.Safety, Now, Lease, Ct))!;
        Assert.True(await store.MarkFailedAsync(first, "unavailable", Ct));
        Assert.Equal((NotificationStatus.Failed, "unavailable"), (await store.ListAsync(call, Ct)).Select(r => (r.Status, r.Reason)).Single());

        var retry = await store.ClaimAsync(call, NotificationKind.Safety, Now.AddSeconds(5), Lease, Ct);

        Assert.NotNull(retry);
        Assert.NotEqual(first.LeaseId, retry.LeaseId);
        Assert.False(await store.MarkSentAsync(first, Now.AddSeconds(6), 1, Ct)); // the old claim no longer holds the record
        Assert.True(await store.MarkSentAsync(retry, Now.AddSeconds(6), 1, Ct));
        var record = Assert.Single(await store.ListAsync(call, Ct));
        Assert.Equal((NotificationStatus.Sent, 2, (string?)null), (record.Status, record.Attempts, record.Reason));
    }

    [Fact]
    public async Task Expired_lease_is_taken_over_and_the_late_attempt_cannot_finish()
    {
        var store = StoreFor(NewTenant());
        var call = NewCall();
        var stuck = (await store.ClaimAsync(call, NotificationKind.Safety, Now, Lease, Ct))!;

        var takeover = await store.ClaimAsync(call, NotificationKind.Safety, Now.AddSeconds(31), Lease, Ct);

        Assert.NotNull(takeover);
        Assert.False(await store.MarkFailedAsync(stuck, "unavailable", Ct));
        Assert.True(await store.MarkSentAsync(takeover, Now.AddSeconds(32), 1, Ct));
    }

    [Fact]
    public async Task Concurrent_claims_have_exactly_one_winner()
    {
        var call = NewCall();
        var tenant = NewTenant();

        var claims = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ =>
            Task.Run(() => StoreFor(tenant).ClaimAsync(call, NotificationKind.Safety, Now, Lease, Ct), Ct)));

        Assert.Single(claims, c => c is not null);
    }

    [Fact]
    public async Task Kinds_are_separate_records()
    {
        var store = StoreFor(NewTenant());
        var call = NewCall();

        Assert.NotNull(await store.ClaimAsync(call, NotificationKind.Safety, Now, Lease, Ct));
        Assert.NotNull(await store.ClaimAsync(call, NotificationKind.UrgentCallback, Now, Lease, Ct));

        Assert.Equal([NotificationKind.Safety, NotificationKind.UrgentCallback], (await store.ListAsync(call, Ct)).Select(r => r.Kind));
        Assert.Empty(await store.ListAsync(NewCall(), Ct));
    }

    [Fact]
    public async Task Another_tenants_record_is_not_found_or_blocking()
    {
        var call = NewCall();
        await StoreFor(NewTenant()).ClaimAsync(call, NotificationKind.Safety, Now, Lease, Ct);
        var other = StoreFor(NewTenant());

        Assert.Empty(await other.ListAsync(call, Ct));
        Assert.NotNull(await other.ClaimAsync(call, NotificationKind.Safety, Now, Lease, Ct));
    }

    [Fact]
    public async Task Conversation_id_with_a_separator_is_refused()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => StoreFor(NewTenant()).ClaimAsync("call#x", NotificationKind.Safety, Now, Lease, Ct));
    }
}
