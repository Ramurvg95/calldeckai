using Amazon.DynamoDBv2.Model;
using DispatchAi.Api.Commands;
using DispatchAi.Application.BusinessProfiles;
using DispatchAi.Application.Seeding;
using DispatchAi.Application.Tenancy;
using DispatchAi.Domain.Memberships;
using DispatchAi.Domain.PhoneNumbers;
using DispatchAi.Domain.Tenancy;
using DispatchAi.Infrastructure.BusinessProfiles;
using DispatchAi.Infrastructure.Memberships;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.Infrastructure.PhoneNumbers;
using DispatchAi.Infrastructure.Tenancy;
using DispatchAi.IntegrationTests.Persistence;

namespace DispatchAi.IntegrationTests.Seeding;

public sealed class TenantSeederTests(DynamoDbTableFixture fixture) : IClassFixture<DynamoDbTableFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "DispatchAi.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root (DispatchAi.slnx) not found.");
    }

    private static TenantSeed DemoSeed() => MaintenanceCommands.LoadSeed(Path.Combine(RepositoryRoot(), "seed", "demo-tenant.json"));

    /// <summary>What a fresh dependency-injection scope provides: a seeder whose tenant context is not yet bound.</summary>
    private (TenantSeeder Seeder, TenantContext Context) NewSeederScope()
    {
        var context = new TenantContext();
        var options = Microsoft.Extensions.Options.Options.Create(fixture.Options);
        var tenantTable = new TenantScopedTable(fixture.Client, options, context);
        var keys = new TenantKeys(context);
        var platform = new PlatformTable(fixture.Client, options);
        var trades = new BuiltInTradeCatalog();

        var seeder = new TenantSeeder(
            context,
            new DynamoTenantStore(tenantTable, keys, TimeProvider.System),
            new BusinessProfileService(new DynamoBusinessProfileStore(tenantTable, keys, TimeProvider.System), trades),
            trades,
            new DynamoPhoneNumberStore(platform, context),
            new DynamoMembershipStore(platform, context, TimeProvider.System));
        return (seeder, context);
    }

    /// <summary>Counts raw items by sort key prefix across the whole test table (test-only scan).</summary>
    private async Task<int> CountItemsAsync(string partitionPrefix, string sortKeyPrefix)
    {
        var response = await fixture.Client.ScanAsync(new ScanRequest
        {
            TableName = fixture.TableName,
            FilterExpression = "begins_with(PK, :pk) AND begins_with(SK, :sk)",
            ExpressionAttributeValues = new()
            {
                [":pk"] = new AttributeValue(partitionPrefix),
                [":sk"] = new AttributeValue(sortKeyPrefix),
            },
            ConsistentRead = true,
        }, Ct);
        return response.Count ?? 0;
    }

    [Fact]
    public void The_committed_demo_seed_is_valid()
    {
        var seed = DemoSeed();

        Assert.NotEqual(Guid.Empty, seed.TenantId);
        Assert.Equal(new[] { "plumbing", "hvac", "electrical" }, seed.Profile.EnabledTrades);
        Assert.Empty(seed.Profile.Validate(new BuiltInTradeCatalog().SupportedTrades));
        Assert.Empty(seed.PhoneNumber.Validate());
    }

    // Business-profile spec scenario: "Seed is idempotent".
    [Fact]
    public async Task Running_the_demo_seed_twice_leaves_exactly_one_tenant_profile_and_phone_mapping()
    {
        var seed = DemoSeed();
        var tenantPartition = $"T#{new TenantId(seed.TenantId)}";

        Assert.Empty(await NewSeederScope().Seeder.ApplyAsync(seed, Ct));
        Assert.Empty(await NewSeederScope().Seeder.ApplyAsync(seed, Ct));

        // Counts are scoped to the demo seed's own keys: other tests in this class share the table.
        Assert.Equal(1, await CountItemsAsync(tenantPartition, "TENANT"));
        Assert.Equal(1, await CountItemsAsync(tenantPartition, "PROFILE"));
        Assert.Equal(1, await CountItemsAsync($"PHONE#{seed.PhoneNumber.Provider}#{seed.PhoneNumber.ProviderNumberId}", "PHONE"));
        Assert.Equal(1, await CountItemsAsync($"E164#{seed.PhoneNumber.E164}", "E164"));
        Assert.Equal(1, await CountItemsAsync("USER#dev-owner", "MEMBER#"));

        // And the records mean what they should.
        var scope = fixture.ForTenant(new TenantId(seed.TenantId));
        Assert.Equal(seed.Name, (await new DynamoTenantStore(scope.Table, scope.Keys, TimeProvider.System).GetCurrentAsync(Ct))!.Name);
        Assert.Equal(seed.Profile.BusinessName,
            (await new DynamoBusinessProfileStore(scope.Table, scope.Keys, TimeProvider.System).GetAsync(Ct))!.BusinessName);

        var unbound = new DynamoPhoneNumberStore(fixture.Platform(), new TenantContext());
        var phone = await unbound.FindActiveAsync(seed.PhoneNumber.Provider, seed.PhoneNumber.ProviderNumberId, Ct);
        Assert.Equal(new TenantId(seed.TenantId), phone!.TenantId);

        var members = await new DynamoMembershipStore(fixture.Platform(), new TenantContext(), TimeProvider.System)
            .GetActiveMembershipsAsync("dev-owner", Ct);
        Assert.Equal(new Membership("dev-owner", new TenantId(seed.TenantId), MembershipRole.Owner), Assert.Single(members));
    }

    [Fact]
    public async Task An_invalid_seed_writes_nothing()
    {
        var tenantId = Guid.NewGuid();
        var seed = DemoSeed() with
        {
            TenantId = tenantId,
            PhoneNumber = new PhoneNumberAssignment("vapi", $"pn_{Guid.NewGuid():N}", "+15555550199"),
        };
        seed = seed with { Profile = seed.Profile with { TimeZoneId = "Mars/Olympus" } };

        var errors = await NewSeederScope().Seeder.ApplyAsync(seed, Ct);

        Assert.Contains(errors, e => e.Field == "Profile.TimeZoneId");
        Assert.Equal(0, await CountItemsAsync($"T#{new TenantId(tenantId)}", ""));
        Assert.Equal(0, await CountItemsAsync($"PHONE#vapi#{seed.PhoneNumber.ProviderNumberId}", ""));
    }

    [Fact]
    public async Task A_seed_whose_phone_number_belongs_to_another_business_is_reported()
    {
        var phone = new PhoneNumberAssignment("vapi", $"pn_{Guid.NewGuid():N}", "+15555550142");
        var first = DemoSeed() with { TenantId = Guid.NewGuid(), PhoneNumber = phone, Members = [] };
        var second = DemoSeed() with { TenantId = Guid.NewGuid(), PhoneNumber = phone, Members = [] };

        Assert.Empty(await NewSeederScope().Seeder.ApplyAsync(first, Ct));
        var errors = await NewSeederScope().Seeder.ApplyAsync(second, Ct);

        Assert.Contains(errors, e => e.Field == "PhoneNumber" && e.Message.Contains("belongs to another business"));
    }
}
