using DispatchAi.Application.Intake;
using DispatchAi.Application.Leads;
using DispatchAi.Application.Scheduling;
using DispatchAi.Application.Tenancy;
using DispatchAi.Infrastructure.Intake;
using DispatchAi.Infrastructure.Leads;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.Infrastructure.Scheduling;
using DispatchAi.IntegrationTests.Persistence;
using Microsoft.Extensions.Options;

namespace DispatchAi.IntegrationTests.Contracts;

// The contract suites run against the DynamoDB implementations on DynamoDB Local. A future implementation of a port
// (for example PostgreSQL) adds its own subclass and must pass the same tests.

public sealed class DynamoScheduleStoreContract(DynamoDbTableFixture fixture) : ScheduleStoreContract, IClassFixture<DynamoDbTableFixture>
{
    protected override IScheduleStore CreateStore(string tenantId)
    {
        var (table, keys) = DynamoContractSupport.TenantTable(fixture, tenantId);
        return new DynamoScheduleStore(table, keys);
    }
}

public sealed class DynamoLeadStoreContract(DynamoDbTableFixture fixture) : LeadStoreContract, IClassFixture<DynamoDbTableFixture>
{
    protected override ILeadStore CreateStore(string tenantId)
    {
        var (table, keys) = DynamoContractSupport.TenantTable(fixture, tenantId);
        return new DynamoLeadStore(table, keys);
    }
}

public sealed class DynamoIntakeSessionStoreContract(DynamoDbTableFixture fixture) : IntakeSessionStoreContract, IClassFixture<DynamoDbTableFixture>
{
    protected override IIntakeSessionStore CreateStore(string tenantId)
    {
        var (table, keys) = DynamoContractSupport.TenantTable(fixture, tenantId);
        return new DynamoIntakeSessionStore(table, keys, TimeProvider.System);
    }
}

internal static class DynamoContractSupport
{
    public static (TenantScopedTable Table, TenantKeys Keys) TenantTable(DynamoDbTableFixture fixture, string tenantId)
    {
        var context = new TenantContext();
        context.Set(tenantId);
        return (new TenantScopedTable(fixture.Client, context, Options.Create(new DynamoDbOptions { TableName = fixture.TableName })),
            new TenantKeys(context));
    }
}
