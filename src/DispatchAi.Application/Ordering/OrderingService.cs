using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DispatchAi.Application.Common;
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
    /// <summary>Set when the order is placed: claimed before the order is created, so a call places one order.</summary>
    public string? PlacedOrderId { get; init; }

    public static OrderSession Empty { get; } = new([], null, 1);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string Hash() => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(Lines, Json)));

    public bool Reviewed => Lines.Count > 0 && ReviewedHash == Hash();
}

public sealed record StoredOrderSession(OrderSession Session, long Version);

/// <summary>Placed orders and their daily numbers, for the current tenant (design P5).</summary>
public interface IOrderStore
{
    /// <summary>The next number of the restaurant's local day: 1, 2, 3…; never the same twice.</summary>
    Task<long> NextSequenceAsync(DateOnly localDate, CancellationToken cancellationToken = default);

    /// <summary>Saves a new order; false if an order with its id is already saved (it is never replaced).</summary>
    Task<bool> SaveAsync(PlacedOrder order, CancellationToken cancellationToken = default);

    Task<PlacedOrder?> GetAsync(string orderId, CancellationToken cancellationToken = default);

    /// <summary>Orders placed from <paramref name="fromUtc"/> (included) to <paramref name="toUtc"/> (excluded), oldest first (kitchen-orders K2).</summary>
    Task<IReadOnlyList<PlacedOrder>> ListAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves a status change as the next version, if the stored order is still at <paramref name="expectedVersion"/>.
    /// Returns the saved order, or null when another change got there first.
    /// </summary>
    Task<PlacedOrder?> UpdateAsync(PlacedOrder order, long expectedVersion, CancellationToken cancellationToken = default);
}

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

/// <summary>
/// What the assistant sends to place an order (order-call-steps S1). The caller's answers are kept apart from what is
/// known anyway, so a skipped question is never taken for an answer.
/// </summary>
/// <param name="GivenPhone">A number the caller gave, or null.</param>
/// <param name="CallerNumber">The call's caller ID, used when the caller confirmed it.</param>
/// <param name="CallbackConfirmed">The caller said the number they are calling from is the best one.</param>
/// <param name="Pickup">"asap", or a time today such as "18:40" or "6:40 PM"; null when not asked.</param>
/// <param name="TextConsent">The caller's yes or no to a text; null when not asked.</param>
public sealed record PlaceRequest(
    string? Name, string? GivenPhone, string? CallerNumber, bool CallbackConfirmed, string? Pickup, bool CallerAgreed, bool? TextConsent)
{
    public const string Callback = "callback";
    public const string PickupAnswer = "pickup";
    public const string Text = "text";
}

public abstract record PlaceResult
{
    public sealed record Placed(PlacedOrder Order, bool AlreadyPlaced) : PlaceResult;

    /// <summary>Not placed; <see cref="Reason"/> is a short code, <see cref="Say"/> what to tell the caller.</summary>
    /// <param name="Missing">For <c>missing_answers</c>: <c>callback</c>, <c>pickup</c>, <c>text</c>, in the order to ask.</param>
    public sealed record Refused(string Reason, string Say, IReadOnlyList<string>? Missing = null) : PlaceResult;
}

/// <summary>The outcome of a pickup change on the call (pickup-change).</summary>
public abstract record PickupChangeResult
{
    /// <param name="Unchanged">The caller asked for the time the order already had: nothing was saved or sent.</param>
    public sealed record Changed(PlacedOrder Order, bool Unchanged) : PickupChangeResult;

    /// <summary>Not changed; <see cref="Reason"/> is a short code, <see cref="Say"/> what to tell the caller.</summary>
    public sealed record Refused(string Reason, string Say) : PickupChangeResult;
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

    /// <summary>Phone ordering is closed now (ordering-hours); <paramref name="Say"/> names when it opens.</summary>
    public sealed record OrderingClosed(string Say) : OrderStep;
}

/// <summary>
/// Takes the order during a call (phone-ordering design P3): matches what the caller asks for against the call's menu
/// version, enforces availability, sold-out items and required choices, and prices it (design P4). The assistant
/// only relays what this returns.
/// </summary>
public sealed class OrderingService(
    IOrderSessionStore sessions, IMenuStore menus, IBusinessProfileStore profiles, IOrderStore orders, IConversationStore conversations, TimeProvider time,
    IRestaurantCustomerStore? customers = null)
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
        // category-choices: during a call a dish has its category's choices too.
        return new CallMenu(published.Menu.WithCategoryChoices(), published.Version, soldOut, profile, localNow);
    }

    public async Task<OrderSession> CurrentAsync(string conversationId, CancellationToken cancellationToken = default) =>
        (await sessions.GetAsync(conversationId, cancellationToken))?.Session ?? OrderSession.Empty;

    public async Task<OrderStep> AddAsync(Conversation conversation, string? itemName, int quantity, IReadOnlyList<string> choices, string? note, CancellationToken cancellationToken = default)
    {
        if (await MenuForCallAsync(conversation, cancellationToken) is not { Ordering.AcceptingOrders: true } menu)
        {
            return new OrderStep.NotTakingOrders();
        }

        // ordering-hours: no items while ordering is closed, so a caller is never taken through an order that cannot be placed.
        var window = OrderingWindow.At(menu.Profile.Hours, menu.Ordering, menu.LocalNow.DateTime);
        if (!OrderingWindow.CanTakeItems(window, menu.Ordering))
        {
            return new OrderStep.OrderingClosed(OrderingWindow.Closed(window));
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

                // call-quality: an option said with the dish counts as chosen ("spiced tea", "shrimp vindaloo"), unless
                // the caller also named a choice in that group.
                var named = choices.Select(c => MenuMatcher.FindOption(found.Item, c)).OfType<OptionMatch.Found>().Select(f => f.Group.Id).ToHashSet();
                var implied = MenuMatcher.ImpliedOptions(found.Item, itemName)
                    .Where(o => MenuMatcher.FindOption(found.Item, o) is OptionMatch.Found f && !named.Contains(f.Group.Id));
                var picked = PickChoices(found.Item, [.. choices, .. implied]);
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

    /// <summary>
    /// Places the order (design P5) after every check, each with its own words for the caller. A call places one order:
    /// the session is claimed before the order is created, so a second attempt gets the same order back.
    /// </summary>
    public async Task<PlaceResult> PlaceAsync(Conversation conversation, PlaceRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        ArgumentNullException.ThrowIfNull(request);
        var name = request.Name;
        if (await MenuForCallAsync(conversation, cancellationToken) is not { } menu || !menu.Ordering.AcceptingOrders)
        {
            return Refuse("not_taking_orders", "Say orders cannot be taken by phone right now, give the opening hours, and offer transfer_to_person.");
        }

        var stored = await sessions.GetAsync(conversation.Id, cancellationToken);
        var session = stored?.Session ?? OrderSession.Empty;
        if (session.PlacedOrderId is { } placedId && await orders.GetAsync(placedId, cancellationToken) is { } already)
        {
            return new PlaceResult.Placed(already, AlreadyPlaced: true);
        }

        if (session.Lines.Count == 0)
        {
            return Refuse("empty", "The order is empty. Ask what they would like.");
        }

        if (!session.Reviewed)
        {
            return Refuse("not_reviewed", "The order changed since it was read back, or was never read back. Call review_order, read it to the caller, and ask if it is correct.");
        }

        if (!request.CallerAgreed)
        {
            return Refuse("not_agreed", "Ask the caller to confirm the order as read back before placing it.");
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            return Refuse("name", "Ask for the name for the order.");
        }

        // The caller's answers, never assumed (order-call-steps S1, S2): all missing ones are named at once.
        if (MissingAnswers(request) is { Count: > 0 } missing)
        {
            return new PlaceResult.Refused("missing_answers", "Before placing the order, ask the caller: " + string.Join("; ", missing.Select(Question)) + ". Then call place_order again with their answers.", missing);
        }

        var phone = request.GivenPhone ?? request.CallerNumber;
        var pickup = request.Pickup;
        if (string.IsNullOrWhiteSpace(phone))
        {
            return Refuse("phone", "Ask for a callback number for the order.");
        }

        // Stored as E.164, as bookings are: the kitchen calls it back and the caller's text goes to it.
        if (PhoneNumberNormalizer.ToE164(phone) is not { } callback)
        {
            return Refuse("phone", "That is not a valid phone number. Ask for the callback number again.");
        }

        var totals = OrderPricing.Totals(session.Lines, menu.Ordering.TaxRateBasisPoints);
        if (totals.TotalCents > menu.Ordering.MaxTotalCents)
        {
            return Refuse("too_large", $"The order is over the phone-order limit of {OrderPricing.Money(menu.Ordering.MaxTotalCents)}. Offer to transfer the caller for a large order.");
        }

        var unavailable = session.Lines.Where(l => menu.SoldOut.Contains(l.ItemId) || menu.Menu.Items.FirstOrDefault(i => i.Id == l.ItemId) is not { Available: true }).ToList();
        if (unavailable.Count > 0)
        {
            return Refuse("sold_out", $"{string.Join(", ", unavailable.Select(l => l.ItemName))} sold out during the call. Apologise, remove it with remove_item, and read the order back again.");
        }

        var window = OrderingWindow.At(menu.Profile.Hours, menu.Ordering, menu.LocalNow.DateTime);
        if (!OrderingWindow.CanTakeItems(window, menu.Ordering))
        {
            return Refuse("ordering_closed", $"{OrderingWindow.Closed(window)} Say this, and that the order was not placed. Offer transfer_to_person only if they want a person.");
        }

        if (PickupTime(menu, pickup) is not { } pickupLocal)
        {
            // call-quality: a real time to offer, never just "as soon as possible" (a real call ended without an order).
            return PickupRefusal(menu, "place_order");
        }

        // One order per call. The session is claimed with an order id once; a claimed session is never claimed again,
        // so every later or concurrent attempt finishes that same order id, and the store saves an id only once. An
        // attempt cut off between the claim and the save (its budget ended) is finished by the next one. Only the
        // number can be skipped (C-102 used by a losing attempt), never an order doubled.
        var orderId = session.PlacedOrderId;
        if (orderId is null)
        {
            orderId = Guid.NewGuid().ToString("N");
            if (!await sessions.SaveAsync(conversation.Id, session with { PlacedOrderId = orderId }, stored!.Version, cancellationToken))
            {
                var current = (await sessions.GetAsync(conversation.Id, cancellationToken))?.Session;
                if (current?.PlacedOrderId is not { } winner || current.Hash() != session.Hash())
                {
                    return Refuse("busy", "The order changed at the same moment. Read it back again with review_order.");
                }

                orderId = winner;
            }
        }

        if (await orders.GetAsync(orderId, cancellationToken) is { } finished)
        {
            return new PlaceResult.Placed(finished, AlreadyPlaced: true);
        }

        var localDate = DateOnly.FromDateTime(menu.LocalNow.DateTime);
        var number = OrderNumbers.For(localDate, await orders.NextSequenceAsync(localDate, cancellationToken));
        var order = new PlacedOrder(orderId, number, session.Lines, totals, name.Trim(), callback, pickupLocal, time.GetUtcNow(), conversation.Id, menu.Version, request.TextConsent == true);
        if (!await orders.SaveAsync(order, cancellationToken))
        {
            return await orders.GetAsync(orderId, cancellationToken) is { } other
                ? new PlaceResult.Placed(other, AlreadyPlaced: true)
                : Refuse("busy", "The order is being placed. Call place_order again in a moment.");
        }

        if (await conversations.GetAsync(conversation.Id, cancellationToken) is { } latest)
        {
            await conversations.SaveAsync(latest with { OrderId = orderId }, null, cancellationToken);
        }

        // call-quality: the next call from this number is offered the name ("Is this order for Manju again?").
        if (customers is not null && PhoneNumberNormalizer.ToE164(request.CallerNumber) is { } caller && RestaurantCustomerName.Clean(order.CustomerName) is { } remembered)
        {
            await customers.RememberAsync(caller, remembered, order.PlacedAtUtc, cancellationToken);
        }

        return new PlaceResult.Placed(order, AlreadyPlaced: false);
    }

    /// <summary>
    /// When the order can be picked up today: asap is the earliest, and a requested time is as given; both are rounded
    /// up to 5 minutes. The earliest is now plus the preparation time, or, for an order ahead before a later opening
    /// (ordering-hours), the opening time plus the preparation time. It must be in an opening interval of today, and now
    /// must be no later than closing minus the last-order margin. Null when not possible, or while ordering is closed.
    /// </summary>
    public static DateTimeOffset? PickupTime(CallMenu menu, string? requested)
    {
        ArgumentNullException.ThrowIfNull(menu);
        var now = menu.LocalNow;
        var window = OrderingWindow.At(menu.Profile.Hours, menu.Ordering, now.DateTime);
        if (!OrderingWindow.CanTakeItems(window, menu.Ordering))
        {
            return null;
        }

        var start = window is OrderingNow.OpensLaterToday later ? new DateTimeOffset(now.Date.Add(later.At.ToTimeSpan()), now.Offset) : now;
        var earliest = start.AddMinutes(menu.Ordering.PrepMinutes);
        DateTimeOffset pickup;
        if (MinutesFromNow(requested) is { } fromNow && fromNow > 0)
        {
            // call-quality: "in 30 minutes" from now, rounded up to 5 minutes like asap.
            var at = now.AddMinutes(fromNow) < earliest ? earliest : now.AddMinutes(fromNow);
            var rounded = (int)Math.Ceiling(at.TimeOfDay.TotalMinutes / 5) * 5;
            pickup = new DateTimeOffset(at.Date, at.Offset).AddMinutes(rounded);
            if (now.AddMinutes(fromNow) < earliest.AddMinutes(-5))
            {
                return null; // sooner than the kitchen can make it: the refusal offers the earliest time
            }
        }
        else if (string.IsNullOrWhiteSpace(requested) || requested.Trim().Equals("asap", StringComparison.OrdinalIgnoreCase))
        {
            var minutes = (int)Math.Ceiling(earliest.TimeOfDay.TotalMinutes / 5) * 5;
            pickup = new DateTimeOffset(earliest.Date, earliest.Offset).AddMinutes(minutes);
        }
        else if (ClockTime(requested, TimeOnly.FromTimeSpan(earliest.TimeOfDay)) is { } at)
        {
            // Rounded up to 5 minutes, as kitchens quote times and as "asap" is (order-call-steps S7): 9:33 is 9:35.
            var minutes = (int)Math.Ceiling(at.ToTimeSpan().TotalMinutes / 5) * 5;
            pickup = new DateTimeOffset(now.Date, now.Offset).AddMinutes(minutes);
            if (pickup < earliest)
            {
                return null;
            }
        }
        else
        {
            return null;
        }

        if (pickup.Date != now.Date)
        {
            return null;
        }

        var time = TimeOnly.FromTimeSpan(pickup.TimeOfDay);
        var lastOrder = TimeSpan.FromMinutes(menu.Ordering.LastOrderMinutesBeforeClose);
        var ok = menu.Profile.Hours.Any(h =>
            h.Day == now.DayOfWeek
            && time >= h.Opens
            && time <= h.Closes
            && TimeOnly.FromTimeSpan(now.TimeOfDay) <= h.Closes.Add(-lastOrder));
        return ok ? pickup : null;
    }

/// <summary>
    /// Today's orders placed from or for <paramref name="callerNumber"/> (kitchen-callbacks), newest first; empty for an
    /// unknown number. Never another number's orders.
    /// </summary>
    public async Task<IReadOnlyList<PlacedOrder>> TodayForCallerAsync(string? callerNumber, CancellationToken cancellationToken = default)
    {
        if (PhoneNumberNormalizer.ToE164(callerNumber) is not { } caller
            || await profiles.GetAsync(cancellationToken) is not { BusinessType: BusinessType.Restaurant } profile)
        {
            return [];
        }

        var zone = TimeZoneInfo.FindSystemTimeZoneById(profile.TimeZone);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), zone).DateTime);
        DateTimeOffset Start(DateOnly day) => new(TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), zone), TimeSpan.Zero);
        var mine = new List<PlacedOrder>();
        foreach (var order in await orders.ListAsync(Start(today), Start(today.AddDays(1)), cancellationToken))
        {
            if (order.CustomerPhone == caller
                || (await conversations.GetAsync(order.ConversationId, cancellationToken))?.CallerNumber == caller)
            {
                mine.Add(order);
            }
        }

        return [.. mine.OrderByDescending(o => o.PlacedAtUtc)];
    }

    /// <summary>An order's status as the assistant says it.</summary>
    public static string StatusWords(string status) => status switch
    {
        OrderStatuses.Placed => "received, not started yet",
        OrderStatuses.Accepted => "being prepared",
        OrderStatuses.Ready => "ready for pickup",
        OrderStatuses.PickedUp => "already picked up",
        OrderStatuses.Cancelled => "cancelled",
        _ => status,
    };

    private static PlaceResult.Refused Refuse(string reason, string say) => new(reason, say);

    /// <summary>
    /// Minutes from now in what the caller said (call-quality): "in 30 minutes", "30 min", "half an hour", "an hour",
    /// "in 1 hour", "an hour and a half", "+45". Null when it is not a duration.
    /// </summary>
    public static int? MinutesFromNow(string? requested)
    {
        if (string.IsNullOrWhiteSpace(requested))
        {
            return null;
        }

        var text = requested.Trim().ToLowerInvariant().Replace("about ", "", StringComparison.Ordinal).Replace("around ", "", StringComparison.Ordinal);
        text = text.StartsWith("in ", StringComparison.Ordinal) ? text[3..].Trim() : text;
        switch (text)
        {
            case "half an hour" or "a half hour" or "half hour":
                return 30;
            case "an hour" or "one hour" or "1 hour" or "a hour":
                return 60;
            case "an hour and a half" or "one and a half hours" or "1.5 hours" or "90 minutes":
                return 90;
        }

        var match = System.Text.RegularExpressions.Regex.Match(text, @"^\+?(\d{1,3})\s*(m|min|mins|minute|minutes)?$|^(\d)\s*(h|hr|hrs|hour|hours)$");
        if (!match.Success)
        {
            return null;
        }

        return match.Groups[1].Success
            ? (match.Groups[2].Success || text.StartsWith('+') ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : null)
            : int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture) * 60;
    }

    /// <summary>
    /// A clock time as callers say it and transcribers write it (pickup-times): "6:30", "6 30", "6.30", "630",
    /// "6:30 PM", "6:30 p.m.", "6 pm", "18:30". Without AM or PM, an hour from 1 to 11 whose morning time is before
    /// <paramref name="earliest"/> means the evening: "6:30" said in the afternoon is 6:30 PM, never a morning that has
    /// passed. Null when it is not a clock time.
    /// </summary>
    public static TimeOnly? ClockTime(string? requested, TimeOnly earliest)
    {
        if (string.IsNullOrWhiteSpace(requested))
        {
            return null;
        }

        var text = requested.Trim().ToLowerInvariant()
            .Replace("a.m.", "am", StringComparison.Ordinal).Replace("p.m.", "pm", StringComparison.Ordinal)
            .Replace("a.m", "am", StringComparison.Ordinal).Replace("p.m", "pm", StringComparison.Ordinal);
        var match = System.Text.RegularExpressions.Regex.Match(text, @"^(\d{1,2})(?:[:. ]?(\d{2}))?\s*(am|pm)?$");
        if (!match.Success)
        {
            return null;
        }

        var hour = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        var minute = match.Groups[2].Success ? int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) : 0;
        var half = match.Groups[3].Success ? match.Groups[3].Value : null;
        if (minute > 59 || hour > 23 || (half is not null && hour is < 1 or > 12) || (!match.Groups[2].Success && half is null))
        {
            return null; // "45" alone is not a time; "6" alone is too vague
        }

        if (half is not null)
        {
            hour = hour % 12 + (half == "pm" ? 12 : 0);
        }
        else if (hour is >= 1 and <= 11 && new TimeOnly(hour, minute) < earliest)
        {
            hour += 12;
        }

        return new TimeOnly(hour, minute);
    }

    /// <summary>The last pickup time today: the closing of today's last interval that still takes orders now.</summary>
    public static DateTimeOffset? LatestPickup(CallMenu menu)
    {
        ArgumentNullException.ThrowIfNull(menu);
        var now = menu.LocalNow;
        var lastOrder = TimeSpan.FromMinutes(menu.Ordering.LastOrderMinutesBeforeClose);
        var closes = menu.Profile.Hours
            .Where(h => h.Day == now.DayOfWeek && TimeOnly.FromTimeSpan(now.TimeOfDay) <= h.Closes.Add(-lastOrder) && h.Closes > h.Opens)
            .Select(h => h.Closes)
            .DefaultIfEmpty()
            .Max();
        if (closes == default)
        {
            return null;
        }

        var minutes = (int)Math.Floor(closes.ToTimeSpan().TotalMinutes / 5) * 5; // a 5-minute step, as pickups are
        return new DateTimeOffset(now.Date, now.Offset).AddMinutes(minutes);
    }

    private static string Clock(DateTimeOffset at) => at.ToString("h:mm tt", CultureInfo.InvariantCulture);

    /// <summary>
    /// A pickup time that does not work (pickup-times): the earliest and the latest, so the assistant never has to guess
    /// a limit (a real call heard "latest 6 PM", "8:45 PM" and "5:50 or earlier", none from the app), and any new time
    /// goes back to <paramref name="tool"/>.
    /// </summary>
    private static PlaceResult.Refused PickupRefusal(CallMenu menu, string tool)
    {
        var earliest = PickupTime(menu, "asap");
        var lastPickup = LatestPickup(menu);
        return Refuse("too_late", earliest is { } at
            ? $"That pickup time is not possible. Say pickup today is possible from {Clock(at)}{(lastPickup is { } last ? $" until {Clock(last)}" : "")}, and ask what time they would like. When they name a time, call {tool} again with it: only {tool} decides. Never name any other limit."
            : "That pickup time is not possible today. Say so, and offer transfer_to_person.");
    }

    /// <summary>
    /// Changes the pickup time of the order placed on this call (pickup-change): only while the kitchen has not started
    /// it (New), only once per call, and only to a time that passes the same checks as a new order. The old time is
    /// kept for the kitchen's notice. Every refusal offers the kitchen callback, which can do what this cannot.
    /// </summary>
    public async Task<PickupChangeResult> ChangePickupAsync(Conversation conversation, string? pickup, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        if (await MenuForCallAsync(conversation, cancellationToken) is not { } menu)
        {
            return new PickupChangeResult.Refused("not_taking_orders", "The pickup time cannot be changed by phone right now. Offer request_callback so the kitchen can call about it.");
        }

        if ((await sessions.GetAsync(conversation.Id, cancellationToken))?.Session.PlacedOrderId is not { } orderId
            || await orders.GetAsync(orderId, cancellationToken) is not { } order
            || order.ConversationId != conversation.Id)
        {
            return new PickupChangeResult.Refused("no_order", "No order was placed on this call. For an order from an earlier call, offer request_callback so the kitchen can call about it.");
        }

        if (order.Status != OrderStatuses.Placed)
        {
            return new PickupChangeResult.Refused("started", "The kitchen has already started this order, so the time cannot be changed here. Offer request_callback so the kitchen can call about it.");
        }

        if (order.PickupChangedAtUtc is not null)
        {
            return new PickupChangeResult.Refused("changed_once", "The pickup time was already changed on this call. Offer request_callback so the kitchen can call about another change.");
        }

        if (string.IsNullOrWhiteSpace(pickup))
        {
            return new PickupChangeResult.Refused("missing_answers", "Ask the caller what time they would like instead, then call change_pickup with it.");
        }

        if (PickupTime(menu, pickup) is not { } newPickup)
        {
            var refusal = PickupRefusal(menu, "change_pickup");
            return new PickupChangeResult.Refused(refusal.Reason, refusal.Say);
        }

        if (newPickup == order.PickupLocal)
        {
            return new PickupChangeResult.Changed(order, Unchanged: true);
        }

        var changed = order with { PickupLocal = newPickup, PickupChangedFrom = order.PickupLocal, PickupChangedAtUtc = time.GetUtcNow() };
        if (await orders.UpdateAsync(changed, order.Version, cancellationToken) is not { } saved)
        {
            return new PickupChangeResult.Refused("busy", "The kitchen updated the order at the same moment. Offer request_callback so the kitchen can call about the time.");
        }

        return new PickupChangeResult.Changed(saved, Unchanged: false);
    }

    /// <summary>The questions the caller has not answered, in the order to ask them (order-call-steps S2).</summary>
    public static IReadOnlyList<string> MissingAnswers(PlaceRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var missing = new List<string>();
        if (request.GivenPhone is null && !request.CallbackConfirmed)
        {
            missing.Add(PlaceRequest.Callback);
        }

        if (string.IsNullOrWhiteSpace(request.Pickup))
        {
            missing.Add(PlaceRequest.PickupAnswer);
        }

        if (request.TextConsent is null)
        {
            missing.Add(PlaceRequest.Text);
        }

        return missing;
    }

    private static string Question(string missing) => missing switch
    {
        PlaceRequest.Callback => "whether the number they are calling from is the best callback number (callbackConfirmed true, or the number they give as phone)",
        PlaceRequest.PickupAnswer => "when they would like to pick it up, as soon as possible or a time today (pickup)",
        _ => "whether they would like a text confirmation (textConfirmation true or false)",
    };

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
                    : "only served " + string.Join(" and ", today.Select(h => $"{h.Opens.ToString("h:mm tt", CultureInfo.InvariantCulture)} to {h.Closes.ToString("h:mm tt", CultureInfo.InvariantCulture)}"));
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
