using Amazon.DynamoDBv2;
using DispatchAi.Infrastructure.Persistence;
using Microsoft.Extensions.Options;

namespace DispatchAi.UnitTests.Architecture;

public sealed class ArchitectureTests
{
    // --- the real code is clean ---

    [Fact]
    public void No_store_method_has_a_tenant_id_parameter() =>
        Assert.Empty(ArchitectureRules.StoreMethodsWithTenantParameter(ArchitectureRules.ProductionTypes()));

    [Fact]
    public void Only_the_guarded_tables_inject_the_dynamodb_client() =>
        Assert.Empty(ArchitectureRules.TypesInjectingDynamoDbClient(ArchitectureRules.ProductionTypes()));

    [Fact]
    public void Only_the_two_known_tables_derive_from_guarded_table() =>
        Assert.Empty(ArchitectureRules.UnexpectedGuardedTables(ArchitectureRules.ProductionTypes()));

    [Fact]
    public void The_application_layer_uses_no_http_or_google_types() =>
        Assert.Empty(ArchitectureRules.ApplicationMembersUsingProviderTypes(ArchitectureRules.ProductionTypes()));

    [Fact]
    public void The_rules_see_the_production_types()
    {
        // Guards against the scan silently covering nothing (for example, a wrong assembly).
        var types = ArchitectureRules.ProductionTypes().ToList();

        Assert.Contains(typeof(TenantScopedTable), types);
        Assert.Contains(typeof(DispatchAi.Api.DispatchAiApp), types);
    }

    // --- each rule catches a deliberate violation ---

    [Fact]
    public void Store_with_tenant_id_parameter_is_reported() =>
        Assert.Equal(
            [$"{typeof(Violations.ILeakyLeadStore).FullName}.GetAsync(tenantId)"],
            ArchitectureRules.StoreMethodsWithTenantParameter([typeof(Violations.ILeakyLeadStore), typeof(Violations.CleanLeadStore)]));

    [Fact]
    public void Class_injecting_the_dynamodb_client_is_reported() =>
        Assert.Equal(
            [typeof(Violations.DirectDynamoDbStore).FullName!],
            ArchitectureRules.TypesInjectingDynamoDbClient([typeof(Violations.DirectDynamoDbStore), typeof(TenantScopedTable)]));

    [Fact]
    public void Application_type_using_an_http_type_is_reported() =>
        Assert.Equal(
            [$"{typeof(DispatchAi.Application.ArchitectureViolations.LeakyCalendarProvider).FullName} uses System.Net.Http.HttpClient"],
            ArchitectureRules.ApplicationMembersUsingProviderTypes([typeof(DispatchAi.Application.ArchitectureViolations.LeakyCalendarProvider)]));

    [Fact]
    public void Unknown_guarded_table_is_reported() =>
        Assert.Equal(
            [typeof(Violations.AnythingGoesTable).FullName!],
            ArchitectureRules.UnexpectedGuardedTables([typeof(Violations.AnythingGoesTable), typeof(PlatformTable)]));
}

/// <summary>Deliberate violations, used only to prove the rules detect them.</summary>
internal static class Violations
{
    public interface ILeakyLeadStore
    {
        Task GetAsync(string tenantId, string leadId);
    }

    public interface ICleanLeadStore
    {
        Task GetAsync(string leadId);
    }

    public sealed class CleanLeadStore : ICleanLeadStore
    {
        public Task GetAsync(string leadId) => Task.CompletedTask;
    }

    public sealed class DirectDynamoDbStore(IAmazonDynamoDB client)
    {
        public IAmazonDynamoDB Client => client;
    }

    public sealed class AnythingGoesTable(IAmazonDynamoDB client, IOptions<DynamoDbOptions> options)
        : GuardedTable(client, options.Value.TableName)
    {
        protected override string Scope => "everything";

        protected override bool AllowsGsi1 => true;

        protected override bool IsAllowedPartition(string partitionKey) => true;
    }
}
