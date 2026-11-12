using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DispatchAi.Application.Conversations;
using DispatchAi.Application.Menus;
using DispatchAi.Application.Profiles;
using DispatchAi.Domain.Menus;
using DispatchAi.Domain.Orders;
using DispatchAi.Domain.Profiles;

namespace DispatchAi.Application.Ordering;

/// <summary>The order being taken on one call (phone-ordering design P3).</summary>
/// <param name="ReviewedHash">The hash of <see cref="Lines"/> when the order was last read back; null if never, or changed since.</param>
public sealed record OrderSession(IReadOnlyList<OrderLine> Lines, string? ReviewedHash, int NextLine)
{
    public static OrderSession Empty { get; } = new([], null, 1);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string Hash() => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(Lines, Json)));

    public bool Reviewed => Lines.Count > 0 && ReviewedHash == Hash();
}

public sealed record StoredOrderSession(OrderSession Session, long Version);

/// <summary>One order session per call, for the current tenant; versioned like the intake session.</summary>
public interface IOrderSessionStore
{
    Task<StoredOrderSession?> GetAsync(string conversationId, CancellationToken cancellationToken = default);

    /// <summary>Saves if the stored version is still <paramref name="expectedVersion"/> (0: none yet). False if another change got there first.</summary>
    Task<bool> SaveAsync(string conversationId, OrderSession session, long expectedVersion, CancellationToken cancellationToken = default);
}

/// <summary>The menu a call orders from: the version recorded on the call, today's sold-out items, and the restaurant.</summary>
public sealed record CallMenu(Menu Menu, long Version, IReadOnlySet<string> SoldOut, BusinessProfile Profile, DateTimeOffset LocalNow)
{
    public OrderingSettings Ordering => Profile.Ordering ?? OrderingSettings.Defaults;
}

public abstract record OrderStep
{
    /// <summary>The order changed (or was read back); its lines and totals now.</summary>
    public sealed record Updated(OrderLine? Line, OrderSession Session, OrderTotals Totals) : OrderStep;

    /// <summary>A required choice is missing: ask it.</summary>
    public sealed record NeedsChoice(MenuItem Item, ChoiceGroup Group) : OrderStep;

    public sealed record Ambiguous(IReadOnlyList<MenuItem> Items) : OrderStep;

    public sealed record NotOnMenu(string Asked, IReadOnlyList<MenuItem> Similar) : OrderStep;

    /// <summary>Sold out today, not offered, or outside its hours; alternatives from its category.</summary>
    public sealed record NotAvailable(MenuItem Item, string Reason, IReadOnlyList<MenuItem> Alternatives) : OrderStep;

    /// <summary>A choice that does not fit: unknown, ambiguous between groups, or too many picks.</summary>
    public sealed record BadChoice(string Message) : OrderStep;

    public sealed record NoSuchLine(string LineId) : OrderStep;

    public sealed record TooLarge(string Message) : OrderStep;

    /// <summary>No published menu, or the restaurant is not taking phone orders.</summary>
    public sealed record NotTakingOrders : OrderStep;
}

/// <summary>
/// Takes the order during a call (phone-ordering design P3): matches what the caller asks for against the call's menu
/// version, enforces availability, sold-out items and required choices, and prices it (design P4). The assistant
/// only relays what this returns.
/// </summary>
public sealed class OrderingService(IOrderSessionStore sessions, IMenuStore menus, IBusinessProfileStore profiles, TimeProvider time)
{
    public const int MaxQuantity = 20;

    /// <summary>The call's menu: the version recorded on the call when it started, else the live one.</summary>
    public async Task<CallMenu?> MenuForCallAsync(Conversation conversation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        if (await profiles.GetAsync(cancellationToken) is not { BusinessType: BusinessType.Restaurant } profile)
        {
            return null;
        }

        var published = conversation.MenuVersion is { } version
            ? await menus.GetVersionAsync(version, cancellationToken)
            : await menus.GetLiveAsync(cancellationToken);
        if (published is null)
        {
            return null;
        }

        var localNow = TimeZoneInfo.ConvertTime(time.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById(profile.TimeZone));
        var soldOut = await menus.GetSoldOutAsync(DateOnly.FromDateTime(localNow.DateTime), cancellationToken);
        return new CallMenu(published.Menu, published.Version, soldOut, profile, localNow);
    }

    public async Task<OrderSession> CurrentAsync(string conversationId, CancellationToken cancellationToken = default) =>
        (await sessions.GetAsync(conversationId, cancellationToken))?.Session ?? OrderSession.Empty;

    public async Task<OrderStep> AddAsync(Conversation conversation, string? itemName, int quantity, IReadOnlyList<string> choices, string? note, CancellationToken cancellationToken = default)
    {
        if (await MenuForCallAsync(conversation, cancellationToken) is not { Ordering.AcceptingOrders: true } menu)
        {
            return new OrderStep.NotTakingOrders();
        }

        switch (MenuMatcher.FindItem(menu.Menu, itemName))
        {
            case ItemMatch.Ambiguous ambiguous:
                return new OrderStep.Ambiguous(ambiguous.Items);
            case ItemMatch.Missing missing:
                return new OrderStep.NotOnMenu(itemName ?? "", missing.Similar);
            case ItemMatch.Found found:
                if (Unavailable(menu, found.Item, found.Category) is { } refusal)
                {
                    return refusal;
                }

                var picked = PickChoices(found.Item, choices);
                if (picked.Step is not null)
                {
                    return picked.Step;
                }

                return await UpdateAsync(conversation.Id, menu, session =>
                {
                    var line = new OrderLine($"L{session.NextLine}", found.Item.Id, found.Item.Name, Math.Clamp(quantity, 1, MaxQuantity), picked.Choices, found.Item.PriceCents, Note(note));
                    return (session with { Lines = [.. session.Lines, line], NextLine = session.NextLine + 1 }, line);
                }, cancellationToken);
            default:
                throw new InvalidOperationException("Unknown match.");
        }
    }

    public async Task<OrderStep> ChangeAsync(Conversation conversation, string lineId, int? quantity, IReadOnlyList<string>? choices, string? note, CancellationToken cancellationToken = default)
    {
        if (await MenuForCallAsync(conversation, cancellationToken) is not { Ordering.AcceptingOrders: true } menu)
        {
            return new OrderStep.NotTakingOrders();
        }

        var current = await CurrentAsync(conversation.Id, cancellationToken);
        if (current.Lines.FirstOrDefault(l => string.Equals(l.LineId, lineId?.Trim(), StringComparison.OrdinalIgnoreCase)) is not { } existing)
        {
            return new OrderStep.NoSuchLine(lineId ?? "");
        }

        var newChoices = existing.Choices;
        if (choices is { Count: > 0 })
        {
            if (menu.Menu.Items.FirstOrDefault(i => i.Id == existing.ItemId) is not { } item)
            {
                return new OrderStep.BadChoice($"{existing.ItemName} is no longer on the menu; remove the line and add another item.");
            }

            var picked = PickChoices(item, choices);
            if (picked.Step is not null)
            {
                return picked.Step;
            }

            newChoices = picked.Choices;
        }

        return await UpdateAsync(conversation.Id, menu, session =>
        {
            var changed = existing with
            {
                Quantity = quantity is { } q ? Math.Clamp(q, 1, MaxQuantity) : existing.Quantity,
                Choices = newChoices,
                Note = note is null ? existing.Note : Note(note),
            };
            return (session with { Lines = [.. session.Lines.Select(l => l.LineId == existing.LineId ? changed : l)] }, changed);
        }, cancellationToken);
    }

    public async Task<OrderStep> RemoveAsync(Conversation conversation, string lineId, CancellationToken cancellationToken = default)
    {
        if (await MenuForCallAsync(conversation, cancellationToken) is not { } menu)
        {
            return new OrderStep.NotTakingOrders();
        }

        var current = await CurrentAsync(conversation.Id, cancellationToken);
        if (current.Lines.FirstOrDefault(l => string.Equals(l.LineId, lineId?.Trim(), StringComparison.OrdinalIgnoreCase)) is not { } existing)
        {
            return new OrderStep.NoSuchLine(lineId ?? "");
        }

        return await UpdateAsync(conversation.Id, menu, session =>
            (session with { Lines = [.. session.Lines.Where(l => l.LineId != existing.LineId)] }, existing), cancellationToken);
    }

    /// <summary>Records that the order, exactly as it is now, was read back to the caller.</summary>
    public async Task<OrderStep> ReviewAsync(Conversation conversation, CancellationToken cancellationToken = default)
    {
        if (await MenuForCallAsync(conversation, cancellationToken) is not { } menu)
        {
            return new OrderStep.NotTakingOrders();
        }

        return await UpdateAsync(conversation.Id, menu, session => (session with { ReviewedHash = session.Lines.Count > 0 ? session.Hash() : null }, null), cancellationToken, keepReview: true);
    }

    /// <summary>Applies a change with the session's version check, retrying once on a concurrent change. A change clears the review.</summary>
    private async Task<OrderStep> UpdateAsync(string conversationId, CallMenu menu, Func<OrderSession, (OrderSession Session, OrderLine? Line)> change, CancellationToken cancellationToken, bool keepReview = false)
    {
        for (var attempt = 1; ; attempt++)
        {
            var stored = await sessions.GetAsync(conversationId, cancellationToken);
            var (next, line) = change(stored?.Session ?? OrderSession.Empty);
            if (!keepReview)
            {
                next = next with { ReviewedHash = null };
            }

            var items = next.Lines.Sum(l => l.Quantity);
            if (items > menu.Ordering.MaxItems)
            {
                return new OrderStep.TooLarge($"That would be {items} items; phone orders are limited to {menu.Ordering.MaxItems}. Offer to transfer the caller for a large order.");
            }

            if (await sessions.SaveAsync(conversationId, next, stored?.Version ?? 0, cancellationToken))
            {
                return new OrderStep.Updated(line, next, OrderPricing.Totals(next.Lines, menu.Ordering.TaxRateBasisPoints));
            }

            if (attempt == 2)
            {
                throw new InvalidOperationException("The order changed twice at the same moment.");
            }
        }
    }

    private static OrderStep.NotAvailable? Unavailable(CallMenu menu, MenuItem item, MenuCategory category)
    {
        string? reason = null;
        if (menu.SoldOut.Contains(item.Id))
        {
            reason = "sold out today";
        }
        else if (!item.Available)
        {
            reason = "not available at the moment";
        }
        else if (item.AvailableHours is { Count: > 0 } hours)
        {
            var now = TimeOnly.FromTimeSpan(menu.LocalNow.TimeOfDay);
            var today = hours.Where(h => h.Day == menu.LocalNow.DayOfWeek).ToList();
            if (!today.Any(h => now >= h.Opens && now < h.Closes))
            {
                reason = today.Count == 0
                    ? "not served today"
                    : "only served " + string.Join(" and ", today.Select(h => $"{h.Opens.ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture)} to {h.Closes.ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture)}"));
            }
        }

        if (reason is null)
        {
            return null;
        }

        var alternatives = category.Items.Where(i => i.Id != item.Id && i.Available && !menu.SoldOut.Contains(i.Id)).Take(3).ToList();
        return new OrderStep.NotAvailable(item, reason, alternatives);
    }

    /// <summary>The caller's choices as options of the item's groups; every required group must be answered.</summary>
    private static (IReadOnlyList<OrderChoice> Choices, OrderStep? Step) PickChoices(MenuItem item, IReadOnlyList<string> requested)
    {
        var picks = new List<(ChoiceGroup Group, ChoiceOption Option)>();
        foreach (var asked in requested.Where(r => !string.IsNullOrWhiteSpace(r)))
        {
            switch (MenuMatcher.FindOption(item, asked))
            {
                case OptionMatch.Found found when !picks.Any(p => p.Option.Id == found.Option.Id):
                    picks.Add((found.Group, found.Option));
                    break;
                case OptionMatch.Found:
                    break; // the same option twice counts once
                case OptionMatch.Ambiguous ambiguous:
                    return ([], new OrderStep.BadChoice($"'{asked}' could be {string.Join(" or ", ambiguous.Options.Select(o => $"{o.Option.Name} ({o.Group.Name})"))}. Ask which."));
                default:
                    var offered = item.ChoiceGroups.Count == 0
                        ? $"{item.Name} has no choices."
                        : "The choices are: " + string.Join("; ", item.ChoiceGroups.Select(g => $"{g.Name}: {string.Join(", ", g.Options.Select(o => o.Name))}")) + ".";
                    return ([], new OrderStep.BadChoice($"'{asked}' is not a choice for {item.Name}. {offered}"));
            }
        }

        foreach (var group in item.ChoiceGroups)
        {
            var count = picks.Count(p => p.Group.Id == group.Id);
            if (count > group.Max)
            {
                return ([], new OrderStep.BadChoice($"{group.Name} for {item.Name} allows at most {group.Max}; the caller chose {count}. Ask which to keep."));
            }

            if (count < group.Min)
            {
                return ([], new OrderStep.NeedsChoice(item, group));
            }
        }

        // In the menu's group order, so the read-back sounds natural.
        return ([.. item.ChoiceGroups.SelectMany(g => picks.Where(p => p.Group.Id == g.Id)).Select(p => new OrderChoice(p.Group.Id, p.Group.Name, p.Option.Id, p.Option.Name, p.Option.PriceDeltaCents))], null);
    }

    private static string? Note(string? note) => string.IsNullOrWhiteSpace(note) ? null : note.Trim()[..Math.Min(note.Trim().Length, 200)];

    /// <summary>The words to read back, in order: each line, then subtotal, tax and total. Only server figures.</summary>
    public static string ReadBack(OrderSession session, OrderTotals totals)
    {
        var text = new StringBuilder();
        foreach (var line in session.Lines)
        {
            text.Append(line.LineId).Append(": ").Append(line.Quantity).Append(" × ").Append(line.ItemName);
            if (line.Choices.Count > 0)
            {
                text.Append(" (").Append(string.Join(", ", line.Choices.Select(c => c.OptionName))).Append(')');
            }

            if (line.Note is { } n)
            {
                text.Append(", note: ").Append(n);
            }

            text.Append(", ").Append(OrderPricing.Money(line.LineTotalCents)).Append(". ");
        }

        text.Append("Subtotal ").Append(OrderPricing.Money(totals.SubtotalCents));
        if (totals.TaxRateBasisPoints > 0)
        {
            text.Append(", tax ").Append(OrderPricing.Money(totals.TaxCents));
        }

        return text.Append(", total ").Append(OrderPricing.Money(totals.TotalCents)).Append('.').ToString();
    }
}
