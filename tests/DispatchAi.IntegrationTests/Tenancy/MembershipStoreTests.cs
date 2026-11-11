using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Tenancy;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.Infrastructure.Tenancy;
using DispatchAi.IntegrationTests.Persistence;
using Microsoft.Extensions.Options;

namespace DispatchAi.IntegrationTests.Tenancy;

/// <summary>
/// tenancy spec at the storage level: memberships (AP3) and cross-tenant references. The HTTP-level scenarios
/// (403 without membership, query-string tenant ignored) are tested with the dashboard API in task 8.3.
/// </summary>
public sealed class MembershipStoreTests(DynamoDbTableFixture fixture) : IClassFixture<DynamoDbTableFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IOptions<DynamoDbOptions> Options => Microsoft.Extensions.Options.Options.Create(new DynamoDbOptions { TableName = fixture.TableName });

    private static TenantContext ContextFor(string? tenantId)
    {
        var context = new TenantContext();
        if (tenantId is not null)
        {
            context.Set(tenantId);
        }

        return context;
    }

    private DynamoMembershipStore StoreFor(string? tenantId) =>
        new(new PlatformTable(fixture.Client, Options), ContextFor(tenantId), TimeProvider.System);

    private static string NewSub() => $"user-{Guid.NewGuid():N}";

    [Fact]
    public async Task User_without_membership_has_no_tenants() =>
        Assert.Empty(await StoreFor(null).ListActiveTenantIdsAsync(NewSub(), Ct));

    [Fact]
    public async Task User_with_membership_in_tenant_a_is_scoped_to_tenant_a_only()
    {
        var sub = NewSub();
        await StoreFor("tenant-a").AddMemberAsync(sub, Ct);
        await StoreFor("tenant-b").AddMemberAsync(NewSub(), Ct); // someone else's membership

        Assert.Equal(["tenant-a"], await StoreFor(null).ListActiveTenantIdsAsync(sub, Ct));
    }

    [Fact]
    public async Task User_in_two_tenants_lists_both()
    {
        var sub = NewSub();
        await StoreFor("tenant-a").AddMemberAsync(sub, Ct);
        await StoreFor("tenant-b").AddMemberAsync(sub, Ct);

        Assert.Equal(["tenant-a", "tenant-b"], (await StoreFor(null).ListActiveTenantIdsAsync(sub, Ct)).Order());
    }

    [Fact]
    public async Task Deactivated_membership_grants_nothing()
    {
        var sub = NewSub();
        var store = StoreFor("tenant-a");
        await store.AddMemberAsync(sub, Ct);

        Assert.True(await store.DeactivateMemberAsync(sub, Ct));

        Assert.Empty(await StoreFor(null).ListActiveTenantIdsAsync(sub, Ct));
    }

    [Fact]
    public async Task Adding_again_after_deactivation_reactivates_without_duplicates()
    {
        var sub = NewSub();
        var store = StoreFor("tenant-a");
        await store.AddMemberAsync(sub, Ct);
        await store.DeactivateMemberAsync(sub, Ct);

        await store.AddMemberAsync(sub, Ct);
        await store.AddMemberAsync(sub, Ct);

        Assert.Equal(["tenant-a"], await StoreFor(null).ListActiveTenantIdsAsync(sub, Ct));
    }

    [Fact]
    public async Task Tenant_b_cannot_deactivate_a_tenant_a_membership()
    {
        var sub = NewSub();
        await StoreFor("tenant-a").AddMemberAsync(sub, Ct);

        Assert.False(await StoreFor("tenant-b").DeactivateMemberAsync(sub, Ct));

        Assert.Equal(["tenant-a"], await StoreFor(null).ListActiveTenantIdsAsync(sub, Ct));
    }

    [Fact]
    public async Task Adding_a_member_without_tenant_context_is_refused() =>
        await Assert.ThrowsAsync<InvalidOperationException>(() => StoreFor(null).AddMemberAsync(NewSub(), Ct));

    [Theory]
    [InlineData("")]
    [InlineData("a#MEMBER")]
    public async Task Invalid_user_sub_is_rejected(string sub) =>
        await Assert.ThrowsAsync<ArgumentException>(() => StoreFor(null).ListActiveTenantIdsAsync(sub, Ct));

    // --- cross-tenant references (tenancy spec) ---

    [Fact]
    public async Task Tenant_b_customer_id_used_under_tenant_a_resolves_as_not_found()
    {
        // Customer C1 exists, owned by tenant B.
        var contextB = ContextFor("tenant-b-ref");
        await new TenantScopedTable(fixture.Client, contextB, Options).PutItemAsync(new PutItemRequest
        {
            Item = new Dictionary<string, AttributeValue>
            {
                [DispatchTable.PartitionKey] = new() { S = new TenantKeys(contextB).Tenant },
                [DispatchTable.SortKey] = new() { S = "CUST#c1" },
            },
        }, Ct);

        // Tenant A resolves the same id. Keys always come from A's context, so the lookup lands in A's partition.
        var contextA = ContextFor("tenant-a-ref");
        var lookup = await new TenantScopedTable(fixture.Client, contextA, Options).GetItemAsync(new GetItemRequest
        {
            Key = new Dictionary<string, AttributeValue>
            {
                [DispatchTable.PartitionKey] = new() { S = new TenantKeys(contextA).Tenant },
                [DispatchTable.SortKey] = new() { S = "CUST#c1" },
            },
        }, Ct);

        Assert.False(lookup.IsItemSet);
    }
}
