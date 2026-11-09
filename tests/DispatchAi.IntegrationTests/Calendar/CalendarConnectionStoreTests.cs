using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Calendar;
using DispatchAi.Application.Tenancy;
using DispatchAi.Infrastructure.Calendar;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.IntegrationTests.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;

namespace DispatchAi.IntegrationTests.Calendar;

/// <summary>Calendar task 1.3: the connection store on DynamoDB Local, with the refresh token encrypted (design C6).</summary>
public sealed class CalendarConnectionStoreTests(DynamoDbTableFixture fixture) : IClassFixture<DynamoDbTableFixture>
{
    private static readonly IDataProtectionProvider Protection = new EphemeralDataProtectionProvider();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IOptions<DynamoDbOptions> Options => Microsoft.Extensions.Options.Options.Create(new DynamoDbOptions { TableName = fixture.TableName });

    private DynamoCalendarConnectionStore StoreFor(string tenantId)
    {
        var context = new TenantContext();
        context.Set(tenantId);
        return new DynamoCalendarConnectionStore(new TenantScopedTable(fixture.Client, context, Options), new TenantKeys(context), context, Protection);
    }

    private static string NewTenant() => $"tenant-{Guid.NewGuid():N}";

    private static CalendarConnection Connection(string token) =>
        new("google", "primary", "Main Street calendar", CalendarStatus.Connected, token, new DateTimeOffset(2026, 11, 8, 12, 0, 0, TimeSpan.Zero));

    [Fact]
    public async Task A_saved_connection_reads_back_with_its_token()
    {
        var store = StoreFor(NewTenant());

        await store.SaveAsync(Connection("refresh-token-1"), Ct);

        Assert.Equal(Connection("refresh-token-1"), await store.GetAsync(Ct));
    }

    [Fact]
    public async Task Saving_again_replaces_the_connection()
    {
        var store = StoreFor(NewTenant());
        await store.SaveAsync(Connection("old-token"), Ct);

        await store.SaveAsync(Connection("new-token") with { CalendarId = "second", Status = CalendarStatus.ReconnectNeeded }, Ct);

        Assert.Equal(("second", CalendarStatus.ReconnectNeeded, "new-token"), ((await store.GetAsync(Ct))!.CalendarId, (await store.GetAsync(Ct))!.Status, (await store.GetAsync(Ct))!.RefreshToken));
    }

    [Fact]
    public async Task A_deleted_connection_is_gone()
    {
        var store = StoreFor(NewTenant());
        await store.SaveAsync(Connection("refresh-token-2"), Ct);

        await store.DeleteAsync(Ct);

        Assert.Null(await store.GetAsync(Ct));
    }

    [Fact]
    public async Task Another_tenants_connection_is_not_found()
    {
        await StoreFor(NewTenant()).SaveAsync(Connection("tenant-a-token"), Ct);

        Assert.Null(await StoreFor(NewTenant()).GetAsync(Ct));
    }

    [Fact]
    public async Task The_stored_item_never_contains_the_plain_token()
    {
        var tenant = NewTenant();
        const string token = "1//plain-refresh-token-that-must-not-be-stored";
        await StoreFor(tenant).SaveAsync(Connection(token), Ct);

        var item = (await fixture.Client.GetItemAsync(new GetItemRequest
        {
            TableName = fixture.TableName,
            Key = new() { [DispatchTable.PartitionKey] = new() { S = "T#" + tenant }, [DispatchTable.SortKey] = new() { S = DynamoCalendarConnectionStore.SortKey } },
            ConsistentRead = true,
        }, Ct)).Item;

        Assert.NotEmpty(item);
        Assert.DoesNotContain(item.Values, v => v.S?.Contains("plain-refresh-token", StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task One_tenants_ciphertext_cannot_be_read_as_another_tenants()
    {
        var a = NewTenant();
        var b = NewTenant();
        await StoreFor(a).SaveAsync(Connection("tenant-a-token"), Ct);

        // Copy tenant A's stored item into tenant B's partition, as a storage-level mix-up would.
        var item = (await fixture.Client.GetItemAsync(new GetItemRequest
        {
            TableName = fixture.TableName,
            Key = new() { [DispatchTable.PartitionKey] = new() { S = "T#" + a }, [DispatchTable.SortKey] = new() { S = DynamoCalendarConnectionStore.SortKey } },
            ConsistentRead = true,
        }, Ct)).Item;
        item[DispatchTable.PartitionKey] = new() { S = "T#" + b };
        await fixture.Client.PutItemAsync(new PutItemRequest { TableName = fixture.TableName, Item = item }, Ct);

        await Assert.ThrowsAnyAsync<System.Security.Cryptography.CryptographicException>(() => StoreFor(b).GetAsync(Ct));
    }
}
