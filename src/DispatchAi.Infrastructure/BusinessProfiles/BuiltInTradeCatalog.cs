using DispatchAi.Application.BusinessProfiles;

namespace DispatchAi.Infrastructure.BusinessProfiles;

/// <summary>
/// TEMPORARY until task 3.3: lists the trades the platform will ship workflow definitions for. Task 3.3 replaces it
/// with a catalog built from the loaded definitions, so a trade is supported exactly when its definition exists.
/// </summary>
public sealed class BuiltInTradeCatalog : ITradeCatalog
{
    public IReadOnlySet<string> SupportedTrades { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "plumbing",
        "hvac",
        "electrical",
    };
}
