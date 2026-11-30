using System.Text.Json;
using System.Text.Json.Nodes;
using DispatchAi.Application.BusinessTypes;
using DispatchAi.Application.Ordering;
using DispatchAi.Domain.Menus;
using DispatchAi.Domain.Orders;

namespace DispatchAi.Api.Webhooks.Tools;

/// <summary>
/// What the restaurant tools answer (phone-ordering design P3): an <c>action</c> and the words the assistant should
/// say. Every price comes from the server; the assistant never works one out.
/// </summary>
public static class OrderReplies
{
    public static ToolOutcome For(OrderStep step) => ToolOutcome.Ok((step switch
    {
        OrderStep.Updated u => new JsonObject
        {
            ["action"] = "updated",
            ["line"] = u.Line is { } line ? Describe(line) : null,
            ["lines"] = new JsonArray([.. u.Session.Lines.Select(l => (JsonNode)Describe(l))]),
            ["subtotal"] = OrderPricing.Money(u.Totals.SubtotalCents),
            ["say"] = "Confirm briefly and ask if they would like anything else. When they are done, call review_order.",
        },
        // call-polish: only an option the caller names; "just one" is a quantity, not a choice (found on call E-104).
        OrderStep.NeedsChoice n => Ask($"{n.Group.Name} is required for {n.Item.Name}: {Options(n.Group)}. Ask which, then call add_item again with it. "
            + "Pass only an option the caller names; if their answer does not name one (\"just one\" is a quantity), ask again with the options."),
        OrderStep.Ambiguous a => Ask($"Ask which one: {string.Join(", or ", a.Items.Select(i => $"{i.Name} ({OrderPricing.Money(i.PriceCents)})"))}."),
        OrderStep.NotOnMenu m => new JsonObject
        {
            ["action"] = "not_on_menu",
            // ordering-hours: a real call added a similar dish without asking ("chicken biryani" became Hyderabadi Biryani).
            ["say"] = m.Similar.Count > 0
                ? $"Say '{m.Asked}' is not on the menu, and ask which of these they would like: {string.Join(", ", m.Similar.Select(i => i.Name))}. "
                    + "Add nothing until the caller names one."
                : $"Say '{m.Asked}' is not on the menu. Offer to help them choose; search_menu finds items. Add nothing until the caller names a dish.",
        },
        OrderStep.NotAvailable n => new JsonObject
        {
            ["action"] = "not_available",
            ["say"] = $"Say {n.Item.Name} is {n.Reason}." + (n.Alternatives.Count > 0 ? $" Offer: {string.Join(", ", n.Alternatives.Select(i => i.Name))}." : ""),
        },
        OrderStep.BadChoice b => Ask(b.Message),
        OrderStep.NoSuchLine l => new JsonObject { ["action"] = "error", ["say"] = $"There is no line '{l.LineId}'. Use the line ids from the last answer (L1, L2…)." },
        OrderStep.TooLarge t => new JsonObject { ["action"] = "too_large", ["say"] = t.Message },
        OrderStep.OrderingClosed c => new JsonObject
        {
            ["action"] = "ordering_closed",
            ["say"] = $"{c.Say} Tell the caller this, take no items, and say they are welcome to call back then. You can still answer menu questions.",
        },
        OrderStep.NotTakingOrders => new JsonObject
        {
            ["action"] = "not_taking_orders",
            ["say"] = "Say orders cannot be taken by phone right now, give the opening hours, and offer to transfer them with transfer_to_person.",
        },
        _ => throw new InvalidOperationException("Unknown order step."),
    }).ToJsonString());

    public static string Describe(OrderLine line) =>
        $"{line.LineId}: {line.Quantity} × {line.ItemName}"
        + (line.Choices.Count > 0 ? $" ({string.Join(", ", line.Choices.Select(c => c.OptionName))})" : "")
        + (line.Note is { } note ? $", note: {note}" : "")
        + $", {OrderPricing.Money(line.LineTotalCents)}";

    public static string Options(ChoiceGroup group) =>
        string.Join(", ", group.Options.Select(o => o.PriceDeltaCents switch
        {
            > 0 => $"{o.Name} (+{OrderPricing.Money(o.PriceDeltaCents)})",
            < 0 => $"{o.Name} (−{OrderPricing.Money(-o.PriceDeltaCents)})",
            _ => o.Name,
        }));

    private static JsonObject Ask(string say) => new() { ["action"] = "ask", ["say"] = say };
}

/// <summary>Restaurant tool arguments (model-generated, so untrusted).</summary>
public static class OrderArguments
{
    public static string? Text(JsonElement arguments, string name, int max = 200) =>
        arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()?.Trim() is { Length: > 0 } text ? text[..Math.Min(text.Length, max)] : null
            : null;

    public static int? Number(JsonElement arguments, string name) =>
        arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n)
            ? n
            : null;

    /// <summary>A list of names, or one text with commas; at most 10.</summary>
    public static IReadOnlyList<string> Names(JsonElement arguments, string name)
    {
        if (arguments.ValueKind != JsonValueKind.Object || !arguments.TryGetProperty(name, out var value))
        {
            return [];
        }

        IEnumerable<string?> raw = value.ValueKind switch
        {
            JsonValueKind.Array => value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()),
            JsonValueKind.String => (value.GetString() ?? "").Split(','),
            _ => [],
        };
        return [.. raw.Select(r => r?.Trim() ?? "").Where(r => r.Length > 0).Select(r => r[..Math.Min(r.Length, 80)]).Take(10)];
    }
}

public sealed class SearchMenuTool(OrderingService ordering) : IVapiTool
{
    /// <summary>The most dishes in one answer (order-call-steps S5): about 6–8 seconds of speech.</summary>
    public const int MenuSearchLimit = 4;

    public string Name => AssistantTools.SearchMenu;

    public string Fallback => "The menu cannot be searched right now. Apologise and offer to transfer the caller.";

    public async Task<ToolOutcome> ExecuteAsync(JsonElement arguments, ToolCallContext context, CancellationToken cancellationToken)
    {
        if (await ordering.MenuForCallAsync(context.Conversation, cancellationToken) is not { } menu)
        {
            return OrderReplies.For(new OrderStep.NotTakingOrders());
        }

        var all = MenuMatcher.Search(menu.Menu, OrderArguments.Text(arguments, "query"), int.MaxValue);
        var found = all.Take(MenuSearchLimit).ToList();
        if (found.Count == 0)
        {
            // A broad question ("what are the options?") matches no dish: the categories, never "no menu" (call-polish S1).
            var categories = menu.Menu.Categories.Where(c => c.Items.Count > 0).Select(c => c.Name).ToList();
            return ToolOutcome.Ok(new JsonObject
            {
                ["action"] = "results",
                ["items"] = new JsonArray(),
                ["categories"] = new JsonArray([.. categories.Select(c => (JsonNode)c)]),
                ["more"] = 0,
                ["say"] = "No dish is called that. The full menu is in your instructions: name these categories and ask which they would like to hear about. Never say the menu is unavailable.",
            }.ToJsonString());
        }

        return ToolOutcome.Ok(new JsonObject
        {
            ["action"] = "results",
            ["items"] = new JsonArray([.. found.Select(f => (JsonNode)new JsonObject
            {
                ["name"] = f.Item.Name,
                ["category"] = f.Category.Name,
                ["price"] = OrderPricing.Money(f.Item.PriceCents),
                ["choices"] = string.Join("; ", f.Item.ChoiceGroups.Select(g => $"{g.Name}{(g.Required ? " (required)" : "")}: {OrderReplies.Options(g)}")),
                ["soldOut"] = menu.SoldOut.Contains(f.Item.Id),
            })]),
            ["more"] = all.Count - found.Count,
            ["say"] = "Name these dishes with their prices only, no descriptions or choices"
                + (all.Count > found.Count ? $", say there are {all.Count - found.Count} more and offer them" : "")
                + ". Describe a dish or its choices only when the caller asks. Never invent others.",
        }.ToJsonString());
    }
}

public sealed class AddItemTool(OrderingService ordering) : IVapiTool
{
    public string Name => AssistantTools.AddItem;

    public string Fallback => "The item could not be added. Apologise and try once more, or offer to transfer the caller.";

    public bool ChangesState => true;

    public async Task<ToolOutcome> ExecuteAsync(JsonElement arguments, ToolCallContext context, CancellationToken cancellationToken) =>
        OrderReplies.For(await ordering.AddAsync(
            context.Conversation, OrderArguments.Text(arguments, "item", 120), OrderArguments.Number(arguments, "quantity") ?? 1,
            OrderArguments.Names(arguments, "choices"), OrderArguments.Text(arguments, "note"), cancellationToken));
}

public sealed class ChangeItemTool(OrderingService ordering) : IVapiTool
{
    public string Name => AssistantTools.ChangeItem;

    public string Fallback => "The line could not be changed. Apologise and try once more.";

    public bool ChangesState => true;

    public async Task<ToolOutcome> ExecuteAsync(JsonElement arguments, ToolCallContext context, CancellationToken cancellationToken)
    {
        var choices = OrderArguments.Names(arguments, "choices");
        return OrderReplies.For(await ordering.ChangeAsync(
            context.Conversation, OrderArguments.Text(arguments, "line", 10) ?? "", OrderArguments.Number(arguments, "quantity"),
            choices.Count > 0 ? choices : null, OrderArguments.Text(arguments, "note"), cancellationToken));
    }
}

public sealed class RemoveItemTool(OrderingService ordering) : IVapiTool
{
    public string Name => AssistantTools.RemoveItem;

    public string Fallback => "The line could not be removed. Apologise and try once more.";

    public bool ChangesState => true;

    public async Task<ToolOutcome> ExecuteAsync(JsonElement arguments, ToolCallContext context, CancellationToken cancellationToken) =>
        OrderReplies.For(await ordering.RemoveAsync(context.Conversation, OrderArguments.Text(arguments, "line", 10) ?? "", cancellationToken));
}

public sealed class ReviewOrderTool(OrderingService ordering) : IVapiTool
{
    /// <summary>The read-back, then the questions place_order needs, one per turn (order-call-steps S4, S6).</summary>
    public const string ReviewSay =
        "Read readBack to the caller word for word, then ask if it is all correct. If they change anything, update it and call review_order again. "
        + "When they agree, ask these one at a time, waiting for each answer before the next, and each only once: "
        + "1. the name for the order; 2. whether the number they are calling from is the best callback number; "
        + "3. when they would like to pick it up, as soon as possible or a time today; 4. whether they would like a text confirmation. "
        + "Only after all four answers, call place_order with callerAgreed true and their answers.";

    public string Name => AssistantTools.ReviewOrder;

    public string Fallback => "The order could not be read back. Apologise and try once more.";

    public async Task<ToolOutcome> ExecuteAsync(JsonElement arguments, ToolCallContext context, CancellationToken cancellationToken)
    {
        var step = await ordering.ReviewAsync(context.Conversation, cancellationToken);
        if (step is not OrderStep.Updated { } reviewed)
        {
            return OrderReplies.For(step);
        }

        return ToolOutcome.Ok(reviewed.Session.Lines.Count == 0
            ? new JsonObject { ["action"] = "empty", ["say"] = "The order is empty. Ask what they would like." }.ToJsonString()
            : new JsonObject
            {
                ["action"] = "review",
                ["readBack"] = OrderingService.ReadBack(reviewed.Session, reviewed.Totals),
                ["say"] = ReviewSay,
            }.ToJsonString());
    }
}

public sealed class PlaceOrderTool(OrderingService ordering, CallAlertTrigger alerts) : IVapiTool
{
    public string Name => AssistantTools.PlaceOrder;

    public string Fallback => "The order could not be placed. Apologise, say it was not placed, and offer to transfer the caller.";

    public bool ChangesState => true;

    public async Task<ToolOutcome> ExecuteAsync(JsonElement arguments, ToolCallContext context, CancellationToken cancellationToken)
    {
        static bool True(JsonElement arguments, string name) =>
            arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

        var result = await ordering.PlaceAsync(
            context.Conversation,
            new PlaceRequest(
                ToolArguments.CallerName(arguments),
                ToolArguments.GivenPhone(arguments),
                context.CallerNumber,
                True(arguments, "callbackConfirmed"),
                OrderArguments.Text(arguments, "pickup", 20),
                True(arguments, "callerAgreed"),
                ToolArguments.TextAnswer(arguments)),
            cancellationToken);
        if (result is PlaceResult.Placed)
        {
            // The kitchen's email and the caller's text (design P6); claimed once, so a repeat sends nothing new.
            await alerts.NotifyAsync(context.Conversation.Id, context.CallerNumber, cancellationToken);
        }

        return ToolOutcome.Ok((result switch
        {
            PlaceResult.Placed placed => new JsonObject
            {
                ["action"] = "placed",
                ["number"] = placed.Order.Number,
                ["total"] = OrderPricing.Money(placed.Order.Totals.TotalCents),
                ["pickup"] = placed.Order.PickupLocal.ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture),
                ["say"] = $"Tell the caller the order number, said as \"{OrderNumbers.Spoken(placed.Order.Number)}\", the total {OrderPricing.Money(placed.Order.Totals.TotalCents)}, "
                    + $"and that it will be ready at {placed.Order.PickupLocal.ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture)} (say this time exactly). Payment is at pickup. Never place it again.",
            },
            PlaceResult.Refused refused => new JsonObject
            {
                ["action"] = "not_placed",
                ["reason"] = refused.Reason,
                ["missing"] = refused.Missing is { } missing ? new JsonArray([.. missing.Select(m => (JsonNode)m)]) : null,
                ["say"] = refused.Say,
            },
            _ => throw new InvalidOperationException("Unknown place result."),
        }).ToJsonString());
    }
}

/// <summary>kitchen-callbacks: the kitchen calls back for a change, a cancellation, or anything only staff can do.</summary>
public sealed class RequestCallbackTool(Application.Callbacks.CallbackService callbacks) : IVapiTool
{
    public string Name => AssistantTools.RequestCallback;

    public string Fallback => "The request could not be saved. Apologise, and ask the caller to call back during opening hours.";

    public bool ChangesState => true;

    public async Task<ToolOutcome> ExecuteAsync(JsonElement arguments, ToolCallContext context, CancellationToken cancellationToken)
    {
        var reason = OrderArguments.Text(arguments, "reason", 20) is { } given && Application.Callbacks.CallbackReasons.FromAssistant.Contains(given)
            ? given
            : Application.Callbacks.CallbackReasons.Other;
        var task = await callbacks.CreateAsync(
            context.Conversation, reason, OrderArguments.Text(arguments, "note"), OrderArguments.Text(arguments, "orderNumber", 20), null, cancellationToken);
        return ToolOutcome.Ok((task is null
            ? new JsonObject
            {
                ["action"] = "not_saved",
                ["say"] = "The caller's number is not known, so the kitchen cannot call back. Ask them to call back during opening hours, or offer transfer_to_person.",
            }
            : new JsonObject
            {
                ["action"] = "requested",
                ["say"] = "Tell the caller the kitchen will call them back on the number they are calling from. Do not promise the change itself.",
            }).ToJsonString());
    }
}

/// <summary>kitchen-callbacks: a caller asks about their own order; only orders for the calling number are given.</summary>
public sealed class OrderStatusTool(OrderingService ordering) : IVapiTool
{
    public string Name => AssistantTools.OrderStatus;

    public string Fallback => "Orders cannot be looked up right now. Apologise and offer request_callback.";

    public async Task<ToolOutcome> ExecuteAsync(JsonElement arguments, ToolCallContext context, CancellationToken cancellationToken)
    {
        var orders = await ordering.TodayForCallerAsync(context.CallerNumber, cancellationToken);
        if (orders.Count == 0)
        {
            return ToolOutcome.Ok(new JsonObject
            {
                ["action"] = "none",
                ["say"] = "There is no order today for the number they are calling from. Ask if they ordered from another number; if so, offer request_callback so the kitchen can check.",
            }.ToJsonString());
        }

        var lines = orders.Select(o => $"{o.Number}: {OrderingService.StatusWords(o.Status)}, pickup {o.PickupLocal.ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture)}").ToList();
        return ToolOutcome.Ok(new JsonObject
        {
            ["action"] = "orders",
            ["orders"] = new JsonArray([.. lines.Select(l => (JsonNode)l)]),
            ["say"] = "Tell the caller the status of their order (say the number as letters and digits). For a change or cancellation, use request_callback.",
        }.ToJsonString());
    }
}

/// <summary>
/// pickup-change: the caller changes the pickup time of the order placed on this call. A change sends the kitchen's
/// notice and, with consent, the caller's text, each once.
/// </summary>
public sealed class ChangePickupTool(OrderingService ordering, CallAlertTrigger alerts) : IVapiTool
{
    public string Name => AssistantTools.ChangePickup;

    public string Fallback => "The pickup time could not be changed. Apologise, say it was not changed, and offer request_callback.";

    public bool ChangesState => true;

    public async Task<ToolOutcome> ExecuteAsync(JsonElement arguments, ToolCallContext context, CancellationToken cancellationToken)
    {
        var result = await ordering.ChangePickupAsync(context.Conversation, OrderArguments.Text(arguments, "pickup", 20), cancellationToken);
        if (result is PickupChangeResult.Changed { Unchanged: false })
        {
            await alerts.NotifyAsync(context.Conversation.Id, context.CallerNumber, cancellationToken);
        }

        return ToolOutcome.Ok((result switch
        {
            PickupChangeResult.Changed changed => new JsonObject
            {
                ["action"] = "changed",
                ["number"] = changed.Order.Number,
                ["pickup"] = changed.Order.PickupLocal.ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture),
                ["say"] = $"Tell the caller order {OrderNumbers.Spoken(changed.Order.Number)} will now be ready at "
                    + $"{changed.Order.PickupLocal.ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture)} (say this time exactly)"
                    + (changed.Unchanged ? ", as it already was." : ", and that the kitchen has been told.")
                    + " Then ask if there is anything else.",
            },
            PickupChangeResult.Refused refused => new JsonObject
            {
                ["action"] = "not_changed",
                ["reason"] = refused.Reason,
                ["say"] = refused.Say,
            },
            _ => throw new InvalidOperationException("Unknown pickup change result."),
        }).ToJsonString());
    }
}
