using Amazon.DynamoDBv2;
using DispatchAi.Application.Tenancy;
using DispatchAi.Domain.Tenancy;

namespace DispatchAi.IntegrationTests.Architecture;

/// <summary>
/// Deliberately broken examples that the architecture rules must flag. They live in the test assembly, so the scans
/// of the real application code never see them.
/// </summary>
public static class ViolationExamples
{
    /// <summary>Breaks rule 1: a store that lets callers choose the tenant.</summary>
    public sealed class LeakyCustomerStore
    {
        public Task GetAsync(TenantId tenantId) => Task.CompletedTask;

        public Task FindAsync(Guid tenantGuid) => Task.CompletedTask;

        public Task ListAsync(string phoneNumber) => Task.CompletedTask;
    }

    /// <summary>Follows rule 1: gets the tenant from an injected ITenantContext. Must NOT be flagged.</summary>
    public sealed class CompliantCustomerStore(ITenantContext tenant)
    {
        public Task<TenantId> CurrentTenantAsync() => Task.FromResult(tenant.TenantId);
    }

    /// <summary>Breaks rule 2: talks to DynamoDB directly, bypassing the tenant guard.</summary>
    public sealed class BypassingRepository(IAmazonDynamoDB client)
    {
        private readonly IAmazonDynamoDB _client = client;

        public IAmazonDynamoDB Client => _client;
    }
}
