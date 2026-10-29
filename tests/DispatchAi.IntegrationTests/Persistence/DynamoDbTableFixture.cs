using Amazon.DynamoDBv2;
using DispatchAi.Application.Tenancy;
using DispatchAi.Domain.Tenancy;
using DispatchAi.Infrastructure.Persistence;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DispatchAi.IntegrationTests.Persistence;

/// <summary>The per-request objects for one tenant.</summary>
public sealed record TenantScope(TenantContext Context, TenantScopedTable Table, TenantKeys Keys, PlatformTable Platform);

/// <summary>
/// Gives each test class its own freshly created table on DynamoDB Local, so classes can run in parallel without
/// seeing each other's data. The table is deleted when the class finishes.
/// </summary>
public sealed class DynamoDbTableFixture : IAsyncLifetime
{
    public DynamoDbTableFixture()
    {
        Options = new DynamoDbOptions
        {
            ServiceUrl = DynamoDbLocal.Endpoint,
            Region = "us-east-1",
            TableName = $"dispatch-test-{Guid.NewGuid():N}"[..26],
        };
        Client = DynamoDbClientFactory.Create(Options);
        Initializer = new TableInitializer(Client, Microsoft.Extensions.Options.Options.Create(Options), NullLogger<TableInitializer>.Instance);
    }

    public DynamoDbOptions Options { get; }
    public IAmazonDynamoDB Client { get; }
    public TableInitializer Initializer { get; }
    public string TableName => Options.TableName;

    /// <summary>What a request bound to <paramref name="tenantId"/> would get from dependency injection.</summary>
    public TenantScope ForTenant(TenantId tenantId)
    {
        var context = new TenantContext();
        context.Set(tenantId);
        var options = Microsoft.Extensions.Options.Options.Create(Options);
        return new TenantScope(context, new TenantScopedTable(Client, options, context), new TenantKeys(context), new PlatformTable(Client, options));
    }

    /// <summary>Platform access with no tenant bound, as at the start of an incoming call.</summary>
    public PlatformTable Platform() => new(Client, Microsoft.Extensions.Options.Options.Create(Options));

    public async ValueTask InitializeAsync()
    {
        await DynamoDbLocal.EnsureReachableAsync(DynamoDbLocal.Endpoint, TestContext.Current.CancellationToken);
        await Initializer.EnsureCreatedAsync(TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await Client.DeleteTableAsync(TableName);
        }
        catch (Exception)
        {
            // Best effort: with -inMemory the emulator discards everything when it stops anyway.
        }

        Client.Dispose();
    }
}
