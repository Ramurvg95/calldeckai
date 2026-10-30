using DispatchAi.Application.Tenancy;
using DispatchAi.Application.Workflows;
using DispatchAi.Domain.Validation;
using DispatchAi.Domain.Workflows;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.Infrastructure.Workflows;
using DispatchAi.IntegrationTests.Persistence;
using Microsoft.Extensions.Options;

namespace DispatchAi.IntegrationTests.Workflows;

/// <summary>trade-intake spec, tenant customisation, against DynamoDB: configuration is stored and applied per tenant.</summary>
public sealed class TradeConfigurationStoreTests(DynamoDbTableFixture fixture) : IClassFixture<DynamoDbTableFixture>
{
    private static readonly Lazy<TradeDefinitionRegistry> Registry = new(() =>
        new TradeDefinitionRegistry(TradeDefinitionLoader.LoadDirectory(Path.Combine(AppContext.BaseDirectory, "workflows", "trades"))));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private (TradeConfigurationService Service, DynamoTradeConfigurationStore Store) For(string tenantId)
    {
        var context = new TenantContext();
        context.Set(tenantId);
        var table = new TenantScopedTable(fixture.Client, context, Options.Create(new DynamoDbOptions { TableName = fixture.TableName }));
        var store = new DynamoTradeConfigurationStore(table, new TenantKeys(context));
        return (new TradeConfigurationService(store, Registry.Value), store);
    }

    private static TenantTradeConfiguration GateCode() => new("plumbing", ExtraBookingQuestions:
    [
        new ExtraBookingQuestion("extra_gate_code", "Is there a gate code?", AnswerType.Text, Required: true),
    ]);

    [Fact]
    public async Task Tenant_specific_booking_requirement_applies_to_that_tenant_only()
    {
        await For("tenant-a-cfg").Service.SaveAsync(GateCode(), Ct);

        var forA = await For("tenant-a-cfg").Service.GetEffectiveDefinitionAsync("plumbing", cancellationToken: Ct);
        var forB = await For("tenant-b-cfg").Service.GetEffectiveDefinitionAsync("plumbing", cancellationToken: Ct);

        Assert.Contains(forA!.Categories[0].Questions, q => q.Id == "extra_gate_code");
        Assert.DoesNotContain(forB!.Categories.SelectMany(c => c.Questions), q => q.Id == "extra_gate_code");
    }

    [Fact]
    public async Task Configuration_round_trips_including_policy_overrides()
    {
        var (service, store) = For("tenant-roundtrip-cfg");
        var configuration = new TenantTradeConfiguration(
            "hvac",
            EnabledCategories: ["not_cooling", "unusual_noise_odor"],
            BookingPolicyOverrides: new Dictionary<string, BookingPolicy> { ["unusual_noise_odor"] = BookingPolicy.CaptureLead });

        await service.SaveAsync(configuration, Ct);
        var loaded = await store.GetAsync("hvac", Ct);
        var effective = await service.GetEffectiveDefinitionAsync("hvac", cancellationToken: Ct);

        Assert.Equal(configuration.EnabledCategories, loaded!.EnabledCategories);
        Assert.Equal(BookingPolicy.CaptureLead, loaded.BookingPolicyOverrides!["unusual_noise_odor"]);
        Assert.Equal(["not_cooling", "unusual_noise_odor"], effective!.Categories.Select(c => c.Id));
        Assert.Equal(BookingPolicy.CaptureLead, effective.Categories[1].BookingPolicy);
    }

    [Fact]
    public async Task Invalid_configuration_is_rejected_and_not_stored()
    {
        var (service, store) = For("tenant-invalid-cfg");

        var ex = await Assert.ThrowsAsync<ValidationFailedException>(
            () => service.SaveAsync(new TenantTradeConfiguration("hvac", DisabledQuestions: ["gas_odor"]), Ct));

        Assert.Equal("disabledQuestions", Assert.Single(ex.Errors).Field);
        Assert.Null(await store.GetAsync("hvac", Ct));
    }

    [Fact]
    public async Task Configuration_for_a_trade_without_definition_is_rejected() =>
        await Assert.ThrowsAsync<ValidationFailedException>(
            () => For("tenant-roofing-cfg").Service.SaveAsync(new TenantTradeConfiguration("roofing"), Ct));

    [Fact]
    public async Task List_returns_one_configuration_per_trade_for_the_current_tenant()
    {
        var (service, store) = For("tenant-list-cfg");
        await service.SaveAsync(GateCode(), Ct);
        await service.SaveAsync(GateCode(), Ct); // replaced, not duplicated
        await service.SaveAsync(new TenantTradeConfiguration("electrical", EnabledCategories: ["power_loss"]), Ct);
        await For("tenant-other-list-cfg").Service.SaveAsync(new TenantTradeConfiguration("hvac"), Ct);

        var configurations = await store.ListAsync(Ct);

        Assert.Equal(["electrical", "plumbing"], configurations.Select(c => c.Trade).Order());
    }

    [Fact]
    public async Task Without_configuration_the_effective_definition_is_the_platform_one() =>
        Assert.Same(Registry.Value.GetLatest("electrical"),
            await For("tenant-none-cfg").Service.GetEffectiveDefinitionAsync("electrical", cancellationToken: Ct));

    [Fact]
    public async Task Unknown_trade_or_version_has_no_effective_definition()
    {
        var service = For("tenant-unknown-cfg").Service;

        Assert.Null(await service.GetEffectiveDefinitionAsync("roofing", cancellationToken: Ct));
        Assert.Null(await service.GetEffectiveDefinitionAsync("plumbing", version: 99, cancellationToken: Ct));
    }
}
