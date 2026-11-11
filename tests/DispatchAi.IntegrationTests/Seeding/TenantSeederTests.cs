using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Telephony;
using DispatchAi.Infrastructure;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.Infrastructure.Seeding;
using DispatchAi.IntegrationTests.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DispatchAi.IntegrationTests.Seeding;

/// <summary>business-profile spec, "Seed is idempotent", using the real <c>seed/demo-tenant.json</c>.</summary>
public sealed class TenantSeederTests(DynamoDbTableFixture fixture) : IClassFixture<DynamoDbTableFixture>, IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // The real registrations, pointed at this class's table.
    private readonly ServiceProvider _services = new ServiceCollection()
        .AddDispatchAiInfrastructure(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["DynamoDb:ServiceUrl"] = fixture.ServiceUrl,
                ["DynamoDb:TableName"] = fixture.TableName,
            })
            .Build(), requireReviewedSafetyRules: false)
        .BuildServiceProvider();

    public void Dispose() => _services.Dispose();

    private static string DemoSeedFile()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "DispatchAi.slnx")))
            {
                return Path.Combine(dir.FullName, "seed", "demo-tenant.json");
            }
        }

        throw new InvalidOperationException("Repository root (DispatchAi.slnx) not found.");
    }

    [Fact]
    public void Demo_seed_enables_all_three_trades()
    {
        var seed = TenantSeeder.Load(DemoSeedFile());

        Assert.Equal(["electrical", "hvac", "plumbing"], seed.Profile.EnabledTrades.Order());
        Assert.Equal(["owner@example.com"], seed.Profile.NotificationEmails);
        Assert.Equal(("+12175550199", null), (seed.Profile.TransferNumber, seed.Profile.TransferHours)); // fictional; the owner sets a real one locally
    }

    [Fact]
    public async Task Seed_is_idempotent()
    {
        var seed = TenantSeeder.Load(DemoSeedFile());
        var seeder = _services.GetRequiredService<TenantSeeder>();

        await seeder.SeedAsync(seed, Ct);
        await seeder.SeedAsync(seed, Ct);

        var items = await ScanAllAsync();
        string[] Partitions(string prefix, string sortKey) =>
        [
            .. items.Where(i => i["PK"].S.StartsWith(prefix, StringComparison.Ordinal) && i["SK"].S == sortKey).Select(i => i["PK"].S),
        ];

        Assert.Equal([$"T#{seed.TenantId}"], Partitions("T#", "PROFILE"));             // one tenant, one profile
        Assert.Single(Partitions("PHONE#", "PHONE"));                                  // one phone mapping
        Assert.Single(Partitions("E164#", "E164"));
        Assert.Single(items, i => i["PK"].S == "USER#demo-owner");                    // one membership
        Assert.Equal(["TRADECFG#hvac", "TRADECFG#plumbing"],                          // one configuration per trade
            items.Where(i => i["SK"].S.StartsWith("TRADECFG#", StringComparison.Ordinal)).Select(i => i["SK"].S).Order());
        Assert.Single(items, i => i["PK"].S == $"TENANT#{seed.TenantId}" && i["SK"].S == "MEMBER#demo-owner"); // its business side
        Assert.Single(items, i => i["PK"].S == "REGISTRY#TENANTS" && i["SK"].S == seed.TenantId);           // registered once (tenant-onboarding)
        Assert.Equal(8, items.Count);

        var mapping = await _services.GetRequiredService<IPhoneNumberStore>()
            .FindActiveAsync("vapi", seed.PhoneNumbers[0].ProviderNumberId, Ct);
        Assert.Equal(seed.TenantId, mapping!.TenantId);
    }

    private async Task<List<Dictionary<string, AttributeValue>>> ScanAllAsync()
    {
        var items = new List<Dictionary<string, AttributeValue>>();
        Dictionary<string, AttributeValue>? startKey = null;
        do
        {
            var page = await fixture.Client.ScanAsync(new ScanRequest { TableName = fixture.TableName, ExclusiveStartKey = startKey }, Ct);
            items.AddRange(page.Items ?? []);
            startKey = page.LastEvaluatedKey is { Count: > 0 } last ? last : null;
        }
        while (startKey is not null);

        return items;
    }
}
