using System.Globalization;
using System.Text;
using DispatchAi.Application.Profiles;
using DispatchAi.Domain.Menus;
using DispatchAi.Domain.Orders;
using DispatchAi.Domain.Profiles;

namespace DispatchAi.Application.Assistant;

/// <summary>The two restaurant templates, loaded and checked at startup like the home-services one.</summary>
public sealed record RestaurantPromptTemplates(PromptTemplate Ordering, PromptTemplate NoOrders)
{
    public static RestaurantPromptTemplates Parse(string ordering, string noOrders) =>
        new(PromptTemplate.Parse(ordering, PromptShape.Restaurant), PromptTemplate.Parse(noOrders, PromptShape.RestaurantNoOrders));
}

/// <summary>
/// Fills the restaurant templates (phone-ordering design P2). Pure. Tenant text (names, descriptions, facts,
/// preferences) is capped and kept to one line, or quoted, as for home services, so it can never start a section.
/// </summary>
public static class RestaurantPromptBuilder
{
    /// <summary>The menu listing's limit; above it, shorter listings are used and the tools give the details.</summary>
    public const int MenuCap = 12_000;

    private const int NameMax = 120;
    private const int DescriptionMax = 160;

    /// <summary>The ordering assistant: facts, the live menu with today's sold-out items, the ordering rules.</summary>
    public static AssistantPrompt BuildOrdering(
        PromptTemplate template, BusinessProfile profile, Menu menu, IReadOnlySet<string> soldOut, ProfileLimits limits, DateTimeOffset now,
        string? returningName = null)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(menu);
        ArgumentNullException.ThrowIfNull(soldOut);
        return Fill(template, profile, limits, now, takingOrders: true, MenuListing(menu, soldOut), Ordering.RestaurantCustomerName.Clean(returningName));
    }

    /// <summary>No published menu, or phone orders switched off: no ordering, the hours, and a transfer.</summary>
    public static AssistantPrompt BuildNoOrders(PromptTemplate template, BusinessProfile profile, ProfileLimits limits, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(template);
        return Fill(template, profile, limits, now, takingOrders: false, menu: null, returningName: null);
    }

    private static AssistantPrompt Fill(PromptTemplate template, BusinessProfile profile, ProfileLimits limits, DateTimeOffset now, bool takingOrders, string? menu, string? returningName)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(limits);
        var system = template.Text
            .Replace(PromptTemplate.BusinessFacts, Facts(profile, limits, now, takingOrders, returningName), StringComparison.Ordinal)
            .Replace(PromptTemplate.Menu, menu ?? "", StringComparison.Ordinal)
            .Replace(PromptTemplate.AdditionalInstructions, AssistantPromptBuilder.Quoted(profile.AdditionalInstructions, limits.AdditionalInstructionsMaxLength, "(none)"), StringComparison.Ordinal)
            .Replace(PromptTemplate.BusinessName, AssistantPromptBuilder.OneLine(profile.BusinessName, limits.BusinessNameMaxLength), StringComparison.Ordinal);
        return new AssistantPrompt(AssistantPromptBuilder.SpokenGreeting(profile, limits), system);
    }

    private static string Facts(BusinessProfile profile, ProfileLimits limits, DateTimeOffset now, bool takingOrders, string? returningName)
    {
        var facts = new StringBuilder();
        if (TimeZoneInfo.TryFindSystemTimeZoneById(profile.TimeZone, out var zone))
        {
            var local = TimeZoneInfo.ConvertTime(now, zone);
            facts.Append("- Today is ").Append(local.ToString("dddd, MMMM d, yyyy", CultureInfo.InvariantCulture))
                .Append("; the local time is ").Append(local.ToString("h:mm tt", CultureInfo.InvariantCulture))
                .AppendLine(". Pickup times are for today only.");
        }

        facts
            .Append("- Restaurant name: ").AppendLine(AssistantPromptBuilder.OneLine(profile.BusinessName, limits.BusinessNameMaxLength))
            .Append("- Opening hours (").Append(profile.TimeZone).Append(" time): ").AppendLine(AssistantPromptBuilder.Hours(profile.Hours));
        if (takingOrders)
        {
            var ordering = profile.Ordering ?? OrderingSettings.Defaults;
            if (TimeZoneInfo.TryFindSystemTimeZoneById(profile.TimeZone, out var orderingZone))
            {
                // ordering-hours: the status in words, so the assistant never has to work it out from the hours.
                var window = Ordering.OrderingWindow.At(profile.Hours, ordering, TimeZoneInfo.ConvertTime(now, orderingZone).DateTime);
                facts.Append("- ").AppendLine(Ordering.OrderingWindow.Status(window, ordering));
            }

            facts
                .AppendLine("- Phone orders are for pickup only, and the customer pays when they pick up. There is no delivery, and no payment over the phone.")
                .Append("- Orders are usually ready about ").Append(ordering.PrepMinutes.ToString(CultureInfo.InvariantCulture))
                .Append(" minutes after they are placed. The last phone orders are taken ")
                .Append(ordering.LastOrderMinutesBeforeClose.ToString(CultureInfo.InvariantCulture)).AppendLine(" minutes before closing.");
            if (returningName is not null)
            {
                // call-quality: offered at the name question only; someone else may be using the phone.
                facts.Append("- This caller's number has ordered here before, under the name \"").Append(returningName)
                    .AppendLine("\". When you ask for the name, ask \"Is this order for " + returningName + " again?\" If they say yes, use that name; if they give another, use theirs. Never say this name before that question.");
            }
        }
        else
        {
            facts.AppendLine("- Phone orders are not being taken right now.");
        }

        facts.AppendLine("- Facts the restaurant has approved you to share (nothing else):")
            .Append(AssistantPromptBuilder.Quoted(profile.ApprovedGuidance, limits.ApprovedGuidanceMaxLength, "(none)"));
        return facts.ToString().TrimEnd();
    }

    /// <summary>
    /// The compact menu (design P2), at most <paramref name="cap"/> characters: every item with its price, tags, short
    /// description and choices; if too long, without descriptions; then names only; then cut after a whole name.
    /// Sold-out and unavailable items are marked, never left out, so the assistant can say so.
    /// </summary>
    public static string MenuListing(Menu menu, IReadOnlySet<string> soldOut, int cap = MenuCap)
    {
        ArgumentNullException.ThrowIfNull(menu);
        ArgumentNullException.ThrowIfNull(soldOut);
        if (menu.Categories.Sum(c => c.Items.Count) == 0)
        {
            return "(the menu is empty)";
        }

        foreach (var listing in new Func<string>[] { () => Detailed(menu, soldOut, descriptions: true), () => Detailed(menu, soldOut, descriptions: false), () => NamesOnly(menu, soldOut) })
        {
            if (listing() is var text && text.Length <= cap)
            {
                return text;
            }
        }

        // A very large menu: whole item names up to the cap, and the tools for the rest.
        const string More = "\n- (more items: use search_menu)";
        var names = NamesOnly(menu, soldOut);
        var room = Math.Max(0, cap - More.Length);
        var cut = Math.Max(names.LastIndexOf('\n', room), names.LastIndexOf(", ", room, StringComparison.Ordinal));
        return names[..(cut > 0 ? cut : room)] + More;
    }

    private static string Detailed(Menu menu, IReadOnlySet<string> soldOut, bool descriptions)
    {
        var text = new StringBuilder();
        if (!descriptions)
        {
            text.AppendLine("(Descriptions are left out because the menu is long: use search_menu to describe a dish.)");
        }

        foreach (var category in menu.Categories.Where(c => c.Items.Count > 0))
        {
            text.Append("## ").AppendLine(Clean(category.Name, NameMax));
            foreach (var item in category.Items)
            {
                text.Append("- ").Append(Clean(item.Name, NameMax)).Append(' ').Append(OrderPricing.Money(item.PriceCents));
                if (item.Tags.Count > 0)
                {
                    text.Append(" [").Append(string.Join(", ", item.Tags.Select(t => t.Replace('_', ' ')))).Append(']');
                }

                if (descriptions && Clean(item.Description, DescriptionMax) is { Length: > 0 } description)
                {
                    text.Append(" - ").Append(description);
                }

                if (item.ChoiceGroups.Count > 0)
                {
                    text.Append(" (").Append(string.Join("; ", item.ChoiceGroups.Select(Choices))).Append(')');
                }

                text.AppendLine(Status(item, soldOut));
            }
        }

        return text.ToString().TrimEnd();
    }

    private static string NamesOnly(Menu menu, IReadOnlySet<string> soldOut)
    {
        var text = new StringBuilder("(Only names are listed because the menu is long: use search_menu for prices and choices.)\n");
        foreach (var category in menu.Categories.Where(c => c.Items.Count > 0))
        {
            text.Append("## ").Append(Clean(category.Name, NameMax)).Append(": ")
                .AppendLine(string.Join(", ", category.Items.Select(i => Clean(i.Name, NameMax) + Status(i, soldOut))));
        }

        return text.ToString().TrimEnd();
    }

    /// <summary>"Size: Small | Medium +$3.00 | Large +$6.00, required" or "Extras: Olives +$1.50 | Ham +$2.00, up to 2".</summary>
    private static string Choices(ChoiceGroup group)
    {
        var options = string.Join(" | ", group.Options.Select(o => Clean(o.Name, NameMax) + o.PriceDeltaCents switch
        {
            > 0 => " +" + OrderPricing.Money(o.PriceDeltaCents),
            < 0 => " -" + OrderPricing.Money(-o.PriceDeltaCents),
            _ => "",
        }));
        var rule = (group.Min, group.Max) switch
        {
            (>= 1, 1) => ", required",
            (>= 1, var max) => $", required, {group.Min} to {max}",
            (_, 1) => "",
            (_, var max) => $", up to {max}",
        };
        return $"{Clean(group.Name, NameMax)}: {options}{rule}";
    }

    private static string Status(MenuItem item, IReadOnlySet<string> soldOut) =>
        soldOut.Contains(item.Id) ? " (sold out today)" : !item.Available ? " (not available)" : "";

    private static string Clean(string? text, int max) => AssistantPromptBuilder.OneLine(text, max);
}
