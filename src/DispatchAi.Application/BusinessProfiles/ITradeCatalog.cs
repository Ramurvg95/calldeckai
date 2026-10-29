namespace DispatchAi.Application.BusinessProfiles;

/// <summary>The trades the platform has an intake workflow for, such as "plumbing", "hvac" and "electrical".</summary>
public interface ITradeCatalog
{
    IReadOnlySet<string> SupportedTrades { get; }
}
