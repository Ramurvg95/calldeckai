using DispatchAi.Domain.Validation;
using DispatchAi.Domain.Workflows;

namespace DispatchAi.Application.Workflows;

/// <summary>The current tenant's trade configurations (AP4, <c>T#{tenant}</c> / <c>TRADECFG#{trade}</c>).</summary>
public interface ITradeConfigurationStore
{
    /// <summary>Creates or replaces the configuration for its trade.</summary>
    Task SaveAsync(TenantTradeConfiguration configuration, CancellationToken cancellationToken = default);

    Task<TenantTradeConfiguration?> GetAsync(string trade, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TenantTradeConfiguration>> ListAsync(CancellationToken cancellationToken = default);
}

public sealed class TradeConfigurationService(ITradeConfigurationStore store, TradeDefinitionRegistry definitions)
{
    /// <summary>Validates against the latest platform definition, then stores.</summary>
    /// <exception cref="ValidationFailedException">The configuration breaks a platform limit; nothing was stored.</exception>
    public async Task SaveAsync(TenantTradeConfiguration configuration, CancellationToken cancellationToken = default)
    {
        if (definitions.GetLatest(configuration.Trade) is not { } platform)
        {
            throw new ValidationFailedException([new("trade", $"'{configuration.Trade}' has no platform workflow definition.")]);
        }

        var (_, errors) = EffectiveDefinitionBuilder.Build(platform, configuration);
        if (errors.Count > 0)
        {
            throw new ValidationFailedException(errors);
        }

        await store.SaveAsync(configuration, cancellationToken);
    }

    /// <summary>
    /// The definition the current tenant's sessions use: the platform definition (latest, or the version a session
    /// started with) with the tenant's configuration applied. Null if the platform has no such trade or version.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The stored configuration no longer fits that platform version, for example after a category was renamed.
    /// </exception>
    public async Task<TradeDefinition?> GetEffectiveDefinitionAsync(
        string trade, int? version = null, CancellationToken cancellationToken = default)
    {
        var platform = version is { } v ? definitions.Get(trade, v) : definitions.GetLatest(trade);
        if (platform is null)
        {
            return null;
        }

        var (effective, errors) = EffectiveDefinitionBuilder.Build(platform, await store.GetAsync(trade, cancellationToken));
        return effective ?? throw new InvalidOperationException(
            $"The tenant's {trade} configuration is not valid for {trade} v{platform.Version}: " +
            string.Join("; ", errors.Select(e => $"{e.Field}: {e.Message}")));
    }
}
