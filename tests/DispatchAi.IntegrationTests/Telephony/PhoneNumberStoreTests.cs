using DispatchAi.Application.Telephony;
using DispatchAi.Application.Tenancy;
using DispatchAi.Domain.Telephony;
using DispatchAi.Domain.Validation;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.Infrastructure.Telephony;
using DispatchAi.IntegrationTests.Persistence;
using Microsoft.Extensions.Options;

namespace DispatchAi.IntegrationTests.Telephony;

/// <summary>business-profile spec: phone numbers map uniquely to one tenant (AP1, AP2).</summary>
public sealed class PhoneNumberStoreTests(DynamoDbTableFixture fixture) : IClassFixture<DynamoDbTableFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private PlatformTable Platform => new(fixture.Client, Options.Create(new DynamoDbOptions { TableName = fixture.TableName }));

    private DynamoPhoneNumberStore StoreFor(string? tenantId)
    {
        var context = new TenantContext();
        if (tenantId is not null)
        {
            context.Set(tenantId);
        }

        return new DynamoPhoneNumberStore(Platform, context);
    }

    // Each test uses its own numbers, because tests in a class share one table.
    private static PhoneNumberAssignment NewNumber()
    {
        var digits = Random.Shared.NextInt64(1_000_000_000, 9_999_999_999).ToString();
        return new($"+1{digits}", "vapi", $"pn_{Guid.NewGuid():N}");
    }

    [Fact]
    public async Task Assigned_number_routes_to_its_tenant()
    {
        var number = NewNumber();
        await StoreFor("tenant-a").AssignAsync(number, Ct);

        var mapping = await StoreFor(null).FindActiveAsync(number.Provider, number.ProviderNumberId, Ct);

        Assert.Equal(new PhoneMapping("tenant-a", number.E164, "vapi", number.ProviderNumberId, Active: true), mapping);
    }

    [Fact]
    public async Task Unknown_number_does_not_route() =>
        Assert.Null(await StoreFor(null).FindActiveAsync("vapi", "pn_never_assigned", Ct));

    [Fact]
    public async Task Duplicate_phone_number_assignment_is_rejected_and_tenant_a_is_unchanged()
    {
        var number = NewNumber();
        await StoreFor("tenant-a").AssignAsync(number, Ct);

        await Assert.ThrowsAsync<PhoneNumberConflictException>(() => StoreFor("tenant-b").AssignAsync(number, Ct));

        var mapping = await StoreFor(null).FindActiveAsync(number.Provider, number.ProviderNumberId, Ct);
        Assert.Equal("tenant-a", mapping!.TenantId);
    }

    [Fact]
    public async Task Same_e164_under_another_provider_id_is_rejected()
    {
        var number = NewNumber();
        await StoreFor("tenant-a").AssignAsync(number, Ct);
        var sameE164 = number with { ProviderNumberId = $"pn_{Guid.NewGuid():N}" };

        await Assert.ThrowsAsync<PhoneNumberConflictException>(() => StoreFor("tenant-b").AssignAsync(sameE164, Ct));

        Assert.Null(await StoreFor(null).FindActiveAsync(sameE164.Provider, sameE164.ProviderNumberId, Ct));
    }

    [Fact]
    public async Task Same_provider_id_with_another_e164_is_rejected()
    {
        var number = NewNumber();
        await StoreFor("tenant-a").AssignAsync(number, Ct);
        var otherE164 = NewNumber() with { ProviderNumberId = number.ProviderNumberId };

        await Assert.ThrowsAsync<PhoneNumberConflictException>(() => StoreFor("tenant-b").AssignAsync(otherE164, Ct));

        var mapping = await StoreFor(null).FindActiveAsync(number.Provider, number.ProviderNumberId, Ct);
        Assert.Equal(("tenant-a", number.E164), (mapping!.TenantId, mapping.E164));
    }

    [Fact]
    public async Task Reassigning_the_same_pairing_to_the_same_tenant_is_a_no_op()
    {
        var number = NewNumber();
        var store = StoreFor("tenant-a");

        await store.AssignAsync(number, Ct);
        await store.AssignAsync(number, Ct);

        Assert.Equal("tenant-a", (await store.FindActiveAsync(number.Provider, number.ProviderNumberId, Ct))!.TenantId);
    }

    [Fact]
    public async Task Concurrent_assignment_to_two_tenants_gives_exactly_one_winner()
    {
        var number = NewNumber();

        var results = await Task.WhenAll(
            Attempt(StoreFor("tenant-a"), number),
            Attempt(StoreFor("tenant-b"), number));

        Assert.Single(results, succeeded => succeeded);
    }

    [Fact]
    public async Task Deactivated_number_no_longer_routes()
    {
        var number = NewNumber();
        var store = StoreFor("tenant-a");
        await store.AssignAsync(number, Ct);

        Assert.True(await store.DeactivateAsync(number.Provider, number.ProviderNumberId, Ct));

        Assert.Null(await StoreFor(null).FindActiveAsync(number.Provider, number.ProviderNumberId, Ct));
    }

    [Fact]
    public async Task Deactivated_number_can_be_assigned_to_another_tenant()
    {
        var number = NewNumber();
        var storeA = StoreFor("tenant-a");
        await storeA.AssignAsync(number, Ct);
        await storeA.DeactivateAsync(number.Provider, number.ProviderNumberId, Ct);

        await StoreFor("tenant-b").AssignAsync(number, Ct);

        Assert.Equal("tenant-b", (await StoreFor(null).FindActiveAsync(number.Provider, number.ProviderNumberId, Ct))!.TenantId);
    }

    [Fact]
    public async Task Another_tenant_cannot_deactivate_the_number()
    {
        var number = NewNumber();
        await StoreFor("tenant-a").AssignAsync(number, Ct);

        Assert.False(await StoreFor("tenant-b").DeactivateAsync(number.Provider, number.ProviderNumberId, Ct));

        Assert.NotNull(await StoreFor(null).FindActiveAsync(number.Provider, number.ProviderNumberId, Ct));
    }

    [Fact]
    public async Task Assignment_without_tenant_context_is_refused() =>
        await Assert.ThrowsAsync<InvalidOperationException>(() => StoreFor(null).AssignAsync(NewNumber(), Ct));

    [Fact]
    public async Task Invalid_assignment_is_rejected_by_the_service_before_storage()
    {
        var number = NewNumber() with { E164 = "555-0100" };
        var service = new PhoneNumberService(StoreFor("tenant-a"));

        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => service.AssignAsync(number, Ct));

        Assert.Equal("e164", Assert.Single(ex.Errors).Field);
        Assert.Null(await StoreFor(null).FindActiveAsync(number.Provider, number.ProviderNumberId, Ct));
    }

    private static async Task<bool> Attempt(DynamoPhoneNumberStore store, PhoneNumberAssignment number)
    {
        try
        {
            await store.AssignAsync(number, Ct);
            return true;
        }
        catch (PhoneNumberConflictException)
        {
            return false;
        }
    }
}
