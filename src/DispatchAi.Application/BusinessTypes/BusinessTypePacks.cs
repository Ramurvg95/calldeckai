using DispatchAi.Application.Assistant;
using DispatchAi.Application.Profiles;
using DispatchAi.Application.Workflows;
using DispatchAi.Domain.Profiles;

namespace DispatchAi.Application.BusinessTypes;

/// <summary>The assistant's tool names, shared by the packs and the Vapi adapter, so a name is spelled once.</summary>
public static class AssistantTools
{
    public const string IntakeUpdate = "intake_update";
    public const string CheckAvailability = "check_availability";
    public const string BookAppointment = "book_appointment";
    public const string CaptureLead = "capture_lead";
    public const string TransferToPerson = "transfer_to_person";

    // Restaurants (phone-ordering design P3).
    public const string SearchMenu = "search_menu";
    public const string AddItem = "add_item";
    public const string ChangeItem = "change_item";
    public const string RemoveItem = "remove_item";
    public const string ReviewOrder = "review_order";
    public const string PlaceOrder = "place_order";

    // kitchen-callbacks.
    public const string RequestCallback = "request_callback";
    public const string OrderStatus = "order_status";

    // pickup-change.
    public const string ChangePickup = "change_pickup";
}

/// <summary>
/// What one business type decides (business-types design B3): which tools its assistant may use, and how the
/// assistant is built for a call. Everything else (tenants, calls, transfers, texts, alerts, settings) is shared.
/// </summary>
public interface IBusinessTypePack
{
    BusinessType Type { get; }

    /// <summary>Every tool this type's assistant may get; a tool call outside it is refused.</summary>
    IReadOnlySet<string> Tools { get; }

    /// <summary>
    /// The assistant for a call to this business: its prompt, the tools it gets on this call (some of <see cref="Tools"/>),
    /// and for a restaurant the menu version it was built from. Null while the type cannot take calls.
    /// </summary>
    /// <param name="callerNumber">The number calling, when known: a restaurant offers a returning caller's name.</param>
    Task<PlannedAssistant?> BuildAsync(BusinessProfile profile, string? callerNumber, CancellationToken cancellationToken = default);
}

/// <summary>The packs by type. Every type must have exactly one: checked when created, so a missing pack fails at startup.</summary>
public sealed class BusinessTypePacks
{
    private readonly Dictionary<BusinessType, IBusinessTypePack> _packs;

    public BusinessTypePacks(IEnumerable<IBusinessTypePack> packs)
    {
        ArgumentNullException.ThrowIfNull(packs);
        _packs = [];
        foreach (var pack in packs)
        {
            if (!_packs.TryAdd(pack.Type, pack))
            {
                throw new InvalidOperationException($"Business type {pack.Type} has more than one pack.");
            }
        }

        var missing = Enum.GetValues<BusinessType>().Where(t => !_packs.ContainsKey(t)).ToList();
        if (missing.Count > 0)
        {
            throw new InvalidOperationException($"No pack for business type(s): {string.Join(", ", missing)}.");
        }
    }

    /// <summary>Whether any type offers this tool: such a tool runs only for the types that offer it.</summary>
    public bool OfferedByAny(string tool) => _packs.Values.Any(p => p.Tools.Contains(tool));

    public IBusinessTypePack For(BusinessType type) =>
        _packs.TryGetValue(type, out var pack) ? pack : throw new ArgumentOutOfRangeException(nameof(type), type, "Not a business type.");
}

/// <summary>
/// The business types that have a registered pack, recorded at registration so startup can check them without building
/// any pack (packs need storage, which is only reached on the first request).
/// </summary>
public sealed class RegisteredBusinessTypes
{
    private readonly HashSet<BusinessType> _types = [];

    public void Add(BusinessType type)
    {
        if (!_types.Add(type))
        {
            throw new InvalidOperationException($"Business type {type} has more than one pack.");
        }
    }

    /// <exception cref="InvalidOperationException">A business type has no pack.</exception>
    public void CheckComplete()
    {
        var missing = Enum.GetValues<BusinessType>().Where(t => !_types.Contains(t)).ToList();
        if (missing.Count > 0)
        {
            throw new InvalidOperationException($"No pack for business type(s): {string.Join(", ", missing)}.");
        }
    }
}

/// <summary>An assistant for one call: the prompt and the tools it may use.</summary>
/// <param name="MenuVersion">A restaurant's live menu version the prompt was built from: the call orders from it.</param>
/// <param name="KeyTerms">Words for the speech recogniser on this call (call-quality); null keeps the platform's.</param>
public sealed record PlannedAssistant(AssistantPrompt Prompt, IReadOnlySet<string> Tools, long? MenuVersion = null, IReadOnlyList<string>? KeyTerms = null);

/// <param name="Type">Null when the business has no profile.</param>
/// <param name="Assistant">Null when there is no profile, or the type cannot take calls yet.</param>
/// <param name="MenuVersion">A restaurant's live menu version when the call started: the call orders from it (phone-ordering design P2).</param>
public sealed record AssistantPlan(BusinessType? Type, PlannedAssistant? Assistant, long? MenuVersion = null);

/// <summary>Builds the current tenant's assistant through its type's pack (business-types design B3).</summary>
public sealed class AssistantService(BusinessProfileService profiles, BusinessTypePacks packs)
{
    public async Task<AssistantPlan> BuildAsync(string? callerNumber = null, CancellationToken cancellationToken = default)
    {
        if (await profiles.GetAsync(cancellationToken) is not { } profile)
        {
            return new AssistantPlan(null, null);
        }

        // The menu version comes from the pack, read once with the prompt, so the prompt and the call's prices
        // always come from the same version (phone-ordering design P2).
        var planned = await packs.For(profile.BusinessType).BuildAsync(profile, callerNumber, cancellationToken);
        return new AssistantPlan(profile.BusinessType, planned, planned?.MenuVersion);
    }
}

/// <summary>Plumbing, HVAC and electrical: today's assistant, built from the enabled trades, with the five tools.</summary>
public sealed class HomeServicesPack(TradeConfigurationService tradeConfigurations, PromptTemplate template, ProfileLimits limits, TimeProvider clock) : IBusinessTypePack
{
    private static readonly IReadOnlySet<string> HomeServicesTools = new HashSet<string>(StringComparer.Ordinal)
    {
        AssistantTools.IntakeUpdate,
        AssistantTools.CheckAvailability,
        AssistantTools.BookAppointment,
        AssistantTools.CaptureLead,
        AssistantTools.TransferToPerson,
    };

    public BusinessType Type => BusinessType.HomeServices;

    public IReadOnlySet<string> Tools => HomeServicesTools;

    public async Task<PlannedAssistant?> BuildAsync(BusinessProfile profile, string? callerNumber, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var offered = new List<Domain.Workflows.TradeDefinition>();
        foreach (var trade in profile.EnabledTrades)
        {
            if (await tradeConfigurations.GetEffectiveDefinitionAsync(trade, cancellationToken: cancellationToken) is { } definition)
            {
                offered.Add(definition);
            }
        }

        return new PlannedAssistant(AssistantPromptBuilder.Build(template, profile, offered, limits, clock.GetUtcNow()), Tools);
    }
}

/// <summary>
/// Restaurants (phone-ordering design P2): the ordering assistant, built from the live menu and today's sold-out items.
/// With no published menu, or phone orders switched off, the assistant takes no orders and can only transfer.
/// </summary>
public sealed class RestaurantPack(
    Menus.IMenuStore menus, RestaurantPromptTemplates templates, ProfileLimits limits, TimeProvider clock, Ordering.IRestaurantCustomerStore? customers = null) : IBusinessTypePack
{
    private static readonly IReadOnlySet<string> NoOrderTools = new HashSet<string>(StringComparer.Ordinal)
    {
        AssistantTools.TransferToPerson, AssistantTools.RequestCallback, AssistantTools.OrderStatus,
    };

    public BusinessType Type => BusinessType.Restaurant;

    public IReadOnlySet<string> Tools { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        AssistantTools.SearchMenu,
        AssistantTools.AddItem,
        AssistantTools.ChangeItem,
        AssistantTools.RemoveItem,
        AssistantTools.ReviewOrder,
        AssistantTools.PlaceOrder,
        AssistantTools.ChangePickup,
        AssistantTools.TransferToPerson,
        AssistantTools.RequestCallback,
        AssistantTools.OrderStatus,
    };

    public async Task<PlannedAssistant?> BuildAsync(BusinessProfile profile, string? callerNumber, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var now = clock.GetUtcNow();
        var live = await menus.GetLiveAsync(cancellationToken);
        if (live is null || !(profile.Ordering ?? OrderingSettings.Defaults).AcceptingOrders)
        {
            return new PlannedAssistant(RestaurantPromptBuilder.BuildNoOrders(templates.NoOrders, profile, limits, now), NoOrderTools, live?.Version);
        }

        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById(profile.TimeZone)).DateTime);
        var soldOut = await menus.GetSoldOutAsync(today, cancellationToken);

        // call-quality: a returning caller is offered the name of their last order.
        var returning = customers is not null && Common.PhoneNumberNormalizer.ToE164(callerNumber) is { } caller
            ? (await customers.GetAsync(caller, cancellationToken))?.Name
            : null;
        var menu = live.Menu.WithCategoryChoices(); // category-choices: the prompt lists each dish's full choices
        return new PlannedAssistant(
            RestaurantPromptBuilder.BuildOrdering(templates.Ordering, profile, menu, soldOut, limits, now, returning), Tools, live.Version,
            MenuKeyTerms.From(profile.BusinessName, menu));
    }
}
