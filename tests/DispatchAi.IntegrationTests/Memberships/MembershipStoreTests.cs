using DispatchAi.Application.Tenancy;
using DispatchAi.Domain.Memberships;
using DispatchAi.Domain.Tenancy;
using DispatchAi.Infrastructure.Memberships;
using DispatchAi.IntegrationTests.Persistence;

namespace DispatchAi.IntegrationTests.Memberships;

public sealed class MembershipStoreTests(DynamoDbTableFixture fixture) : IClassFixture<DynamoDbTableFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly TenantId _tenantA = new(Guid.NewGuid());
    private readonly TenantId _tenantB = new(Guid.NewGuid());

    // Unique per test, because all tests in this class share one table.
    private static string NewUser() => $"user-{Guid.NewGuid():N}";

    private DynamoMembershipStore StoreFor(TenantId tenantId)
    {
        var scope = fixture.ForTenant(tenantId);
        return new DynamoMembershipStore(scope.Platform, scope.Context, TimeProvider.System);
    }

    // As when a dashboard request arrives: the user is known from the token, the tenant is not yet.
    private DynamoMembershipStore UnboundStore() => new(fixture.Platform(), new TenantContext(), TimeProvider.System);

    // Tenancy spec, "User without membership is refused": the store reports no memberships (the API returns 403).
    [Fact]
    public async Task A_user_without_memberships_gets_an_empty_list()
    {
        Assert.Empty(await UnboundStore().GetActiveMembershipsAsync(NewUser(), Ct));
    }

    // Tenancy spec, "User with membership is scoped to that tenant".
    [Fact]
    public async Task A_member_of_one_tenant_sees_only_that_tenant()
    {
        var user = NewUser();
        await StoreFor(_tenantA).AddToCurrentTenantAsync(user, MembershipRole.Owner, Ct);

        var membership = Assert.Single(await UnboundStore().GetActiveMembershipsAsync(user, Ct));
        Assert.Equal(new Membership(user, _tenantA, MembershipRole.Owner), membership);
    }

    [Fact]
    public async Task A_user_can_belong_to_several_tenants()
    {
        var user = NewUser();
        await StoreFor(_tenantA).AddToCurrentTenantAsync(user, MembershipRole.Owner, Ct);
        await StoreFor(_tenantB).AddToCurrentTenantAsync(user, MembershipRole.Staff, Ct);

        var memberships = await UnboundStore().GetActiveMembershipsAsync(user, Ct);

        Assert.Equal(2, memberships.Count);
        Assert.Contains(new Membership(user, _tenantA, MembershipRole.Owner), memberships);
        Assert.Contains(new Membership(user, _tenantB, MembershipRole.Staff), memberships);
    }

    [Fact]
    public async Task Adding_again_is_idempotent_and_updates_the_role()
    {
        var user = NewUser();
        await StoreFor(_tenantA).AddToCurrentTenantAsync(user, MembershipRole.Staff, Ct);
        await StoreFor(_tenantA).AddToCurrentTenantAsync(user, MembershipRole.Owner, Ct);

        var membership = Assert.Single(await UnboundStore().GetActiveMembershipsAsync(user, Ct));
        Assert.Equal(MembershipRole.Owner, membership.Role);
    }

    [Fact]
    public async Task A_removed_membership_no_longer_grants_access()
    {
        var user = NewUser();
        await StoreFor(_tenantA).AddToCurrentTenantAsync(user, MembershipRole.Staff, Ct);
        await StoreFor(_tenantB).AddToCurrentTenantAsync(user, MembershipRole.Staff, Ct);

        Assert.True(await StoreFor(_tenantA).RemoveFromCurrentTenantAsync(user, Ct));
        Assert.False(await StoreFor(_tenantA).RemoveFromCurrentTenantAsync(user, Ct));

        var remaining = Assert.Single(await UnboundStore().GetActiveMembershipsAsync(user, Ct));
        Assert.Equal(_tenantB, remaining.TenantId);
    }

    [Fact]
    public async Task One_tenant_cannot_remove_a_membership_of_another()
    {
        var user = NewUser();
        await StoreFor(_tenantA).AddToCurrentTenantAsync(user, MembershipRole.Owner, Ct);

        Assert.False(await StoreFor(_tenantB).RemoveFromCurrentTenantAsync(user, Ct));
        Assert.Single(await UnboundStore().GetActiveMembershipsAsync(user, Ct));
    }

    [Fact]
    public async Task Adding_requires_a_tenant_and_a_valid_subject()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            UnboundStore().AddToCurrentTenantAsync(NewUser(), MembershipRole.Owner, Ct));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            StoreFor(_tenantA).AddToCurrentTenantAsync("bad#subject", MembershipRole.Owner, Ct));
    }

    [Fact]
    public async Task A_subject_that_could_not_be_stored_has_no_memberships()
    {
        Assert.Empty(await UnboundStore().GetActiveMembershipsAsync("bad#subject", Ct));
        Assert.Empty(await UnboundStore().GetActiveMembershipsAsync("", Ct));
    }
}
