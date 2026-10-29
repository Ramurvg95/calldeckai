using DispatchAi.Application.Tenancy;
using DispatchAi.Domain.PhoneNumbers;
using DispatchAi.Domain.Tenancy;
using DispatchAi.Infrastructure.PhoneNumbers;
using DispatchAi.IntegrationTests.Persistence;

namespace DispatchAi.IntegrationTests.PhoneNumbers;

public sealed class PhoneNumberStoreTests(DynamoDbTableFixture fixture) : IClassFixture<DynamoDbTableFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly TenantId _tenantA = new(Guid.NewGuid());
    private readonly TenantId _tenantB = new(Guid.NewGuid());

    // Unique per test, because all tests in this class share one table.
    private static PhoneNumberAssignment NewNumber() => new(
        "vapi", $"pn_{Guid.NewGuid():N}", $"+1555{Random.Shared.Next(1_000_000, 9_999_999)}");

    private DynamoPhoneNumberStore StoreFor(TenantId tenantId)
    {
        var scope = fixture.ForTenant(tenantId);
        return new DynamoPhoneNumberStore(scope.Platform, scope.Context);
    }

    // As at the start of an incoming call: no tenant is known yet.
    private DynamoPhoneNumberStore UnboundStore() => new(fixture.Platform(), new TenantContext());

    [Fact]
    public async Task An_assigned_number_resolves_to_its_tenant_without_a_tenant_context()
    {
        var number = NewNumber();

        Assert.Equal(PhoneAssignmentOutcome.Assigned, await StoreFor(_tenantA).AssignAsync(number, Ct));

        var found = await UnboundStore().FindActiveAsync(number.Provider, number.ProviderNumberId, Ct);
        Assert.Equal(new ActivePhoneNumber(_tenantA, number.Provider, number.ProviderNumberId, number.E164), found);
    }

    [Fact]
    public async Task An_unknown_number_resolves_to_nothing()
    {
        Assert.Null(await UnboundStore().FindActiveAsync("vapi", "pn_never_assigned", Ct));
    }

    // Spec scenario: "Duplicate phone number assignment is rejected" (tenant A's mapping is unchanged).
    [Fact]
    public async Task The_same_E164_number_cannot_be_assigned_to_a_second_tenant()
    {
        var number = NewNumber();
        await StoreFor(_tenantA).AssignAsync(number, Ct);

        var sameE164DifferentProviderId = number with { ProviderNumberId = $"pn_{Guid.NewGuid():N}" };
        var outcome = await StoreFor(_tenantB).AssignAsync(sameE164DifferentProviderId, Ct);

        Assert.Equal(PhoneAssignmentOutcome.AlreadyAssignedElsewhere, outcome);
        Assert.Equal(_tenantA, (await UnboundStore().FindActiveAsync(number.Provider, number.ProviderNumberId, Ct))!.TenantId);
        Assert.Null(await UnboundStore().FindActiveAsync(number.Provider, sameE164DifferentProviderId.ProviderNumberId, Ct));
    }

    [Fact]
    public async Task The_same_provider_number_id_cannot_be_assigned_to_a_second_tenant()
    {
        var number = NewNumber();
        await StoreFor(_tenantA).AssignAsync(number, Ct);

        var sameProviderIdDifferentE164 = number with { E164 = NewNumber().E164 };
        var outcome = await StoreFor(_tenantB).AssignAsync(sameProviderIdDifferentE164, Ct);

        Assert.Equal(PhoneAssignmentOutcome.AlreadyAssignedElsewhere, outcome);
        Assert.Equal(number.E164, (await UnboundStore().FindActiveAsync(number.Provider, number.ProviderNumberId, Ct))!.E164);
    }

    [Fact]
    public async Task Repeating_an_identical_assignment_is_a_no_op()
    {
        var number = NewNumber();

        Assert.Equal(PhoneAssignmentOutcome.Assigned, await StoreFor(_tenantA).AssignAsync(number, Ct));
        Assert.Equal(PhoneAssignmentOutcome.Assigned, await StoreFor(_tenantA).AssignAsync(number, Ct));
    }

    // Spec scenario: "Deactivated number no longer routes".
    [Fact]
    public async Task A_deactivated_number_no_longer_routes_and_can_be_reassigned()
    {
        var number = NewNumber();
        await StoreFor(_tenantA).AssignAsync(number, Ct);

        Assert.True(await StoreFor(_tenantA).DeactivateAsync(number.Provider, number.ProviderNumberId, Ct));
        Assert.Null(await UnboundStore().FindActiveAsync(number.Provider, number.ProviderNumberId, Ct));

        Assert.Equal(PhoneAssignmentOutcome.Assigned, await StoreFor(_tenantB).AssignAsync(number, Ct));
        Assert.Equal(_tenantB, (await UnboundStore().FindActiveAsync(number.Provider, number.ProviderNumberId, Ct))!.TenantId);
    }

    [Fact]
    public async Task A_tenant_cannot_deactivate_another_tenants_number()
    {
        var number = NewNumber();
        await StoreFor(_tenantA).AssignAsync(number, Ct);

        Assert.False(await StoreFor(_tenantB).DeactivateAsync(number.Provider, number.ProviderNumberId, Ct));
        Assert.Equal(_tenantA, (await UnboundStore().FindActiveAsync(number.Provider, number.ProviderNumberId, Ct))!.TenantId);
    }

    [Fact]
    public async Task Two_tenants_racing_for_one_number_end_with_exactly_one_owner()
    {
        var number = NewNumber();

        var outcomes = await Task.WhenAll(
            StoreFor(_tenantA).AssignAsync(number, Ct),
            StoreFor(_tenantB).AssignAsync(number, Ct));

        Assert.Single(outcomes, o => o == PhoneAssignmentOutcome.Assigned);
        Assert.Single(outcomes, o => o == PhoneAssignmentOutcome.AlreadyAssignedElsewhere);
    }

    [Fact]
    public async Task Assigning_requires_a_tenant_and_valid_details()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => UnboundStore().AssignAsync(NewNumber(), Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => StoreFor(_tenantA).AssignAsync(NewNumber() with { E164 = "555" }, Ct));
    }
}
