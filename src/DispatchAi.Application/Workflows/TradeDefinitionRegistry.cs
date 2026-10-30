using DispatchAi.Application.Profiles;
using DispatchAi.Domain.Workflows;

namespace DispatchAi.Application.Workflows;

/// <summary>
/// The platform trade definitions loaded and validated at startup, once per process. A session keeps the version it
/// started with, so every loaded version stays available by (trade, version).
/// </summary>
public sealed class TradeDefinitionRegistry : ITradeCatalog
{
    private readonly Dictionary<(string Trade, int Version), TradeDefinition> _byVersion;
    private readonly Dictionary<string, TradeDefinition> _latest;

    public TradeDefinitionRegistry(IEnumerable<TradeDefinition> definitions)
    {
        _byVersion = definitions.ToDictionary(d => (d.Trade, d.Version));
        _latest = _byVersion.Values
            .GroupBy(d => d.Trade, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.MaxBy(d => d.Version)!, StringComparer.Ordinal);
        KnownTrades = new HashSet<string>(_latest.Keys, StringComparer.Ordinal);
    }

    public IReadOnlySet<string> KnownTrades { get; }

    /// <summary>Every loaded version of every trade.</summary>
    public IReadOnlyCollection<TradeDefinition> All => _byVersion.Values;

    /// <summary>The newest version of each trade, which new sessions start with.</summary>
    public IReadOnlyCollection<TradeDefinition> Latest => _latest.Values;

    public TradeDefinition? GetLatest(string trade) => _latest.GetValueOrDefault(trade);

    public TradeDefinition? Get(string trade, int version) => _byVersion.GetValueOrDefault((trade, version));
}
