using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Tenancy;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.Infrastructure.Tenancy;
using DispatchAi.IntegrationTests.Persistence;
using Microsoft.Extensions.Options;

namespace DispatchAi.IntegrationTests.Tenancy;

/// <summary>tenant-onboarding task 1.1: roles, the business side of memberships, owner counting and the registry.</summary>
public sealed class RolesAndRegistryTests(DynamoDbTableFixture fixture) : IClassFixture<DynamoDbTableFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private PlatformTable Platform => new(fixture.Client, Options.Create(new DynamoDbOptions { TableName = fixture.TableName }));

    private DynamoMembershipStore StoreFor(string? tenantId)
    {
        var context = new TenantContext();
        if (tenantId is not null)
        {
            context.Set(tenantId);
        }

        return new DynamoMembershipStore(Platform, context, TimeProvider.System);
    }

    private DynamoTenantRegistry Registry => new(Platform, TimeProvider.System);

    private static string NewId(string prefix) => $"{prefix}-{Guid.NewGuid():N}";

    private async Task<int> OwnerCountAsync(string tenantId) => (await Registry.GetAsync(tenantId, Ct))!.OwnerCount;

    // --- roles and the business side ---

    [Fact]
    public async Task A_member_has_a_role_and_the_business_lists_its_members()
    {
        var tenant = NewId("tenant");
        var (owner, staff) = (NewId("user"), NewId("user"));
        var store = StoreFor(tenant);
        var before = DateTimeOffset.UtcNow;

        await store.AddMemberAsync(owner, MemberRole.Owner, "owner@rapid.example", Ct);
        await store.AddMemberAsync(staff, MemberRole.Staff, null, Ct);

        Assert.Equal([new Membership(tenant, MemberRole.Owner)], await StoreFor(null).ListActiveMembershipsAsync(owner, Ct));
        Assert.Equal([new Membership(tenant, MemberRole.Staff)], await StoreFor(null).ListActiveMembershipsAsync(staff, Ct));
        var members = (await store.ListMembersAsync(Ct)).OrderBy(m => m.Role).ToList();
        Assert.Equal([(owner, MemberRole.Owner, "owner@rapid.example"), (staff, MemberRole.Staff, (string?)null)], members.Select(m => (m.UserSub, m.Role, m.Email)));
        Assert.All(members, m => Assert.InRange(m.JoinedAtUtc!.Value, before.AddSeconds(-1), DateTimeOffset.UtcNow.AddSeconds(1)));
    }

    [Fact]
    public async Task Another_business_never_lists_these_members()
    {
        var (tenantA, tenantB) = (NewId("tenant"), NewId("tenant"));
        await StoreFor(tenantA).AddMemberAsync(NewId("user"), MemberRole.Owner, "a@example.com", Ct);
        var memberOfB = NewId("user");
        await StoreFor(tenantB).AddMemberAsync(memberOfB, MemberRole.Owner, null, Ct);

        Assert.Equal([memberOfB], (await StoreFor(tenantB).ListMembersAsync(Ct)).Select(m => m.UserSub));
    }

    [Fact]
    public async Task Owners_are_counted_once_and_staff_not_at_all()
    {
        var tenant = NewId("tenant");
        var store = StoreFor(tenant);
        var owner = NewId("user");

        await store.AddMemberAsync(owner, MemberRole.Owner, null, Ct);
        await store.AddMemberAsync(owner, MemberRole.Owner, null, Ct); // again, as a re-seed does
        await store.AddMemberAsync(NewId("user"), MemberRole.Staff, null, Ct);
        Assert.Equal(1, await OwnerCountAsync(tenant));

        await store.AddMemberAsync(NewId("user"), MemberRole.Owner, null, Ct);
        Assert.Equal(2, await OwnerCountAsync(tenant));
    }

    [Fact]
    public async Task Re_adding_keeps_the_joined_date_and_the_email()
    {
        var tenant = NewId("tenant");
        var store = StoreFor(tenant);
        var user = NewId("user");
        await store.AddMemberAsync(user, MemberRole.Staff, "tech@rapid.example", Ct);
        var joined = (await store.ListMembersAsync(Ct)).Single().JoinedAtUtc;

        await store.AddMemberAsync(user, MemberRole.Owner, null, Ct);

        var member = (await store.ListMembersAsync(Ct)).Single();
        Assert.Equal((MemberRole.Owner, "tech@rapid.example", joined), (member.Role, member.Email, member.JoinedAtUtc));
    }

    // --- the last owner ---

    [Fact]
    public async Task The_last_owner_cannot_be_removed()
    {
        var tenant = NewId("tenant");
        var store = StoreFor(tenant);
        var owner = NewId("user");
        await store.AddMemberAsync(owner, MemberRole.Owner, null, Ct);

        Assert.Equal(MemberRemoval.LastOwner, await store.RemoveMemberAsync(owner, Ct));

        Assert.Equal([tenant], await StoreFor(null).ListActiveTenantIdsAsync(owner, Ct));
        Assert.Equal(1, await OwnerCountAsync(tenant));
    }

    [Fact]
    public async Task One_of_two_owners_and_any_staff_can_be_removed()
    {
        var tenant = NewId("tenant");
        var store = StoreFor(tenant);
        var (first, second, staff) = (NewId("user"), NewId("user"), NewId("user"));
        await store.AddMemberAsync(first, MemberRole.Owner, null, Ct);
        await store.AddMemberAsync(second, MemberRole.Owner, null, Ct);
        await store.AddMemberAsync(staff, MemberRole.Staff, null, Ct);

        Assert.Equal(MemberRemoval.Removed, await store.RemoveMemberAsync(second, Ct));
        Assert.Equal(MemberRemoval.Removed, await store.RemoveMemberAsync(staff, Ct));

        Assert.Empty(await StoreFor(null).ListActiveTenantIdsAsync(second, Ct));
        Assert.Equal([first], (await store.ListMembersAsync(Ct)).Select(m => m.UserSub));
        Assert.Equal(1, await OwnerCountAsync(tenant));
        Assert.Equal(MemberRemoval.NotFound, await store.RemoveMemberAsync(NewId("user"), Ct));
    }

    [Fact]
    public async Task Two_owners_removing_each_other_at_once_leave_one_owner()
    {
        var tenant = NewId("tenant");
        var (first, second) = (NewId("user"), NewId("user"));
        await StoreFor(tenant).AddMemberAsync(first, MemberRole.Owner, null, Ct);
        await StoreFor(tenant).AddMemberAsync(second, MemberRole.Owner, null, Ct);

        var results = await Task.WhenAll(StoreFor(tenant).RemoveMemberAsync(first, Ct), StoreFor(tenant).RemoveMemberAsync(second, Ct));

        Assert.Equal([MemberRemoval.Removed, MemberRemoval.LastOwner], results.Order());
        Assert.Single(await StoreFor(tenant).ListMembersAsync(Ct));
        Assert.Equal(1, await OwnerCountAsync(tenant));
    }

    // --- memberships made before roles (design O1) ---

    [Fact]
    public async Task An_old_membership_is_an_owner_and_is_completed_once_even_when_run_twice_at_once()
    {
        var tenant = NewId("tenant");
        var user = NewId("user");
        await fixture.Client.PutItemAsync(new PutItemRequest
        {
            TableName = fixture.TableName,
            Item = new() // the item shape written before tenant-onboarding
            {
                ["PK"] = new() { S = $"USER#{user}" },
                ["SK"] = new() { S = $"MEMBER#{tenant}" },
                ["TenantId"] = new() { S = tenant },
                ["Active"] = new() { BOOL = true },
            },
        }, Ct);

        var legacy = Assert.Single(await StoreFor(null).ListActiveMembershipsAsync(user, Ct));
        Assert.Equal((null, MemberRole.Owner), (legacy.Role, legacy.EffectiveRole));
        Assert.Empty(await StoreFor(tenant).ListMembersAsync(Ct));

        await Task.WhenAll(StoreFor(tenant).CompleteLegacyMembershipAsync(user, Ct), StoreFor(tenant).CompleteLegacyMembershipAsync(user, Ct));
        await StoreFor(tenant).CompleteLegacyMembershipAsync(user, Ct);

        Assert.Equal([new Membership(tenant, MemberRole.Owner)], await StoreFor(null).ListActiveMembershipsAsync(user, Ct));
        Assert.Equal([(user, MemberRole.Owner)], (await StoreFor(tenant).ListMembersAsync(Ct)).Select(m => (m.UserSub, m.Role)));
        Assert.Equal(1, await OwnerCountAsync(tenant));
    }

    // --- the registry ---

    [Fact]
    public async Task A_created_business_is_listed_and_its_id_cannot_be_taken_again()
    {
        var id = NewId("rapid");
        await Registry.CreateAsync(id, "Rapid Plumbing", "admin-1", Ct);

        await Assert.ThrowsAsync<TenantExistsException>(() => Registry.CreateAsync(id, "Someone Else", "admin-2", Ct));

        var record = await Registry.GetAsync(id, Ct);
        Assert.Equal((id, "Rapid Plumbing", "admin-1", 0), (record!.TenantId, record.Name, record.CreatedBy, record.OwnerCount));
        Assert.Contains(await Registry.ListAsync(Ct), r => r.TenantId == id);
    }

    [Fact]
    public async Task An_id_already_used_by_members_cannot_be_created()
    {
        var id = NewId("tenant");
        await StoreFor(id).AddMemberAsync(NewId("user"), MemberRole.Owner, null, Ct);

        await Assert.ThrowsAsync<TenantExistsException>(() => Registry.CreateAsync(id, "Taken", "admin-1", Ct));
    }

    [Fact]
    public async Task Upsert_renames_and_keeps_the_owner_count()
    {
        var id = NewId("tenant");
        await Registry.UpsertAsync(id, "First Name", Ct);
        await StoreFor(id).AddMemberAsync(NewId("user"), MemberRole.Owner, null, Ct);

        await Registry.UpsertAsync(id, "Second Name", Ct);

        var record = await Registry.GetAsync(id, Ct);
        Assert.Equal(("Second Name", 1), (record!.Name, record.OwnerCount));
    }

    [Fact]
    public async Task Businesses_are_listed_by_name()
    {
        var suffix = Guid.NewGuid().ToString("N");
        await Registry.UpsertAsync($"b-{suffix}", $"zeta {suffix}", Ct);
        await Registry.UpsertAsync($"a-{suffix}", $"Alpha {suffix}", Ct);

        var names = (await Registry.ListAsync(Ct)).Where(r => r.Name?.EndsWith(suffix, StringComparison.Ordinal) == true).Select(r => r.Name);

        Assert.Equal([$"Alpha {suffix}", $"zeta {suffix}"], names);
    }

    [Fact]
    public async Task Adding_a_member_without_tenant_context_is_refused() =>
        await Assert.ThrowsAsync<InvalidOperationException>(() => StoreFor(null).AddMemberAsync(NewId("user"), MemberRole.Staff, null, Ct));
}
