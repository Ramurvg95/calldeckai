using System.Globalization;
using System.Text;
using DispatchAi.Domain.Orders;
using DispatchAi.Domain.Scheduling;

namespace DispatchAi.Application.Messaging;

/// <summary>
/// The caller's confirmation texts (caller-confirmations design T4): fixed sentences filled from stored facts, never
/// model-written, with no arrival promises or intake details, and no prices except an order's agreed total
/// (phone-ordering design P6). Plain GSM-7 and at most two segments, so a
/// stray character can neither switch the text to UCS-2 nor make it long.
/// </summary>
public static class ConfirmationTexts
{
    public const int MaxSegments = 2;

    /// <summary>
    /// The brand registered for texting (10DLC, texting-compliance): every text names it after the business, so carriers
    /// see the registered sender. Change it only together with the carrier registration.
    /// </summary>
    public const string PlatformBrand = "Calldeck AI";

    private const string Gsm7Basic =
        "@£$¥èéùìòÇ\nØø\rÅåΔ_ΦΓΛΩΠΨΣΘΞÆæßÉ !\"#¤%&'()*+,-./0123456789:;<=>?¡ABCDEFGHIJKLMNOPQRSTUVWXYZÄÖÑÜ§¿abcdefghijklmnopqrstuvwxyzäöñüà";

    private const string Gsm7Extension = "^{}\\[~]|€";

    /// <param name="localStart">The appointment's start in the business's time zone.</param>
    /// <param name="businessNumber">The number the caller dialled (E.164), if known.</param>
    public static string Booking(string businessName, DateTimeOffset localStart, string address, string? businessNumber)
    {
        string Compose(string where) =>
            $"{From(Clean(businessName))}: your appointment is confirmed for {SlotCalculator.Spoken(localStart)} at {where}.{Questions(businessNumber)} Reply STOP to opt out.";

        var cleanAddress = Clean(address);
        var text = Compose(cleanAddress);
        while (Segments(text) > MaxSegments && cleanAddress.Length > 10)
        {
            cleanAddress = cleanAddress[..^4].TrimEnd() + "..."; // shorten the address, never the time
            text = Compose(cleanAddress);
        }

        return text;
    }

    public static string Callback(string businessName, string? businessNumber)
    {
        string Compose(string name) => $"{From(name)}: we received your request and will call you back.{Questions(businessNumber)} Reply STOP to opt out.";

        var name = Clean(businessName);
        var text = Compose(name);
        while (Segments(text) > MaxSegments && name.Length > 10)
        {
            name = name[..^4].TrimEnd() + "...";
            text = Compose(name);
        }

        return text;
    }

    /// <summary>A placed pickup order: its number, the agreed total and the pickup time; paid at pickup.</summary>
    /// <param name="localPickup">The pickup time in the restaurant's time zone.</param>
    public static string Order(string businessName, string number, long totalCents, DateTimeOffset localPickup, string? businessNumber)
    {
        string Compose(string name) =>
            $"{From(name)}: order {Clean(number)} confirmed, {OrderPricing.Money(totalCents)}, ready about {localPickup.ToString("h:mm tt", CultureInfo.InvariantCulture)}. Pay at pickup.{Questions(businessNumber)} Reply STOP to opt out.";

        var name = Clean(businessName);
        var text = Compose(name);
        while (Segments(text) > MaxSegments && name.Length > 10)
        {
            name = name[..^4].TrimEnd() + "..."; // shorten the name, never the number, total or time
            text = Compose(name);
        }

        return text;
    }

    /// <summary>The kitchen marked the order ready (kitchen-orders K4): its number only, no prices or times.</summary>
    public static string OrderReady(string businessName, string number, string? businessNumber)
    {
        string Compose(string name) => $"{From(name)}: your order {Clean(number)} is ready for pickup.{Questions(businessNumber)} Reply STOP to opt out.";

        var name = Clean(businessName);
        var text = Compose(name);
        while (Segments(text) > MaxSegments && name.Length > 10)
        {
            name = name[..^4].TrimEnd() + "...";
            text = Compose(name);
        }

        return text;
    }

    /// <summary>pickup-change: the new pickup time of an order changed on the call; its number and time only.</summary>
    public static string PickupChanged(string businessName, string number, DateTimeOffset localPickup, string? businessNumber)
    {
        string Compose(string name) =>
            $"{From(name)}: order {Clean(number)} pickup is now {localPickup.ToString("h:mm tt", CultureInfo.InvariantCulture)}.{Questions(businessNumber)} Reply STOP to opt out.";

        var name = Clean(businessName);
        var text = Compose(name);
        while (Segments(text) > MaxSegments && name.Length > 10)
        {
            name = name[..^4].TrimEnd() + "...";
            text = Compose(name);
        }

        return text;
    }

    /// <summary>For example <c>+14016846065</c> → "+1 401 684 6065"; other countries as given.</summary>
    public static string Readable(string e164) =>
        e164.Length == 12 && e164.StartsWith("+1", StringComparison.Ordinal)
            ? $"+1 {e164[2..5]} {e164[5..8]} {e164[8..]}"
            : e164;

    public static bool IsGsm7(string text) => text.All(c => Gsm7Basic.Contains(c) || Gsm7Extension.Contains(c));

    /// <summary>SMS segments for a GSM-7 text: 160 characters alone, 153 each when split; extension characters count twice.</summary>
    public static int Segments(string text)
    {
        var units = text.Sum(c => Gsm7Extension.Contains(c) ? 2 : 1);
        return units <= 160 ? 1 : (units + 152) / 153;
    }

    /// <summary>Common typographic characters become their plain forms; anything else outside GSM-7 is dropped.</summary>
    public static string Clean(string text)
    {
        var plain = new StringBuilder(text.Length);
        foreach (var c in text.Replace("…", "...", StringComparison.Ordinal))
        {
            var mapped = c switch
            {
                '‘' or '’' or '`' or '´' => '\'',
                '“' or '”' => '"',
                '–' or '—' or '‐' => '-',
                '\t' or '\r' or '\n' or ' ' => ' ',
                _ => c,
            };
            if (Gsm7Basic.Contains(mapped) || Gsm7Extension.Contains(mapped))
            {
                plain.Append(mapped);
            }
        }

        return string.Join(' ', plain.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>The sender as carriers expect it: the business, then the registered brand.</summary>
    private static string From(string businessName) => $"{businessName} via {PlatformBrand}";

    private static string Questions(string? businessNumber) =>
        businessNumber is { Length: > 0 } number ? $" Questions? Call {Readable(number)}." : "";
}
