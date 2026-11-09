using System.Globalization;
using DispatchAi.Domain.Profiles;

namespace DispatchAi.Domain.Scheduling;

/// <summary>How a tenant's appointments are laid out (design D8).</summary>
/// <param name="SlotLength">Appointment length; a whole number of <paramref name="Granularity"/> steps.</param>
/// <param name="Granularity">Booking unit. Slot starts and slot claims (<c>UNIT#…</c>) are aligned to it in UTC.</param>
/// <param name="LeadTime">The earliest bookable start is this long after now.</param>
/// <param name="Horizon">The latest bookable start is this long after now.</param>
/// <param name="MaxResults">Slots returned per availability request, for speech (spec default 3).</param>
public sealed record SchedulingSettings(TimeSpan SlotLength, TimeSpan Granularity, TimeSpan LeadTime, TimeSpan Horizon, int MaxResults)
{
    public static SchedulingSettings Default { get; } =
        new(TimeSpan.FromHours(2), TimeSpan.FromMinutes(30), TimeSpan.FromHours(2), TimeSpan.FromDays(14), MaxResults: 3);

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (Granularity <= TimeSpan.Zero || TimeSpan.FromDays(1).Ticks % Granularity.Ticks != 0)
        {
            errors.Add("The granularity must divide a day evenly (for example 15, 30 or 60 minutes).");
        }
        else if (SlotLength <= TimeSpan.Zero || SlotLength.Ticks % Granularity.Ticks != 0)
        {
            errors.Add("The slot length must be a positive whole number of granularity steps.");
        }

        if (LeadTime < TimeSpan.Zero || Horizon <= LeadTime)
        {
            errors.Add("The lead time must be zero or more and shorter than the horizon.");
        }

        if (MaxResults < 1)
        {
            errors.Add("At least one result must be returned.");
        }

        return errors;
    }
}

/// <param name="StartLocal">The start in the business's time zone, with its UTC offset for that instant.</param>
/// <param name="Spoken">For example "Monday, March 9 at 2 PM", in the business's local time.</param>
public sealed record Slot(DateTimeOffset StartUtc, DateTimeOffset EndUtc, DateTimeOffset StartLocal, string Spoken);

public enum AvailabilityStatus
{
    /// <summary>At least one slot is returned.</summary>
    Available,

    /// <summary>The business has no hours that day.</summary>
    Closed,

    /// <summary>Open that day, but every slot is booked or starts too soon.</summary>
    FullyBooked,

    /// <summary>The day is in the past or beyond the booking horizon.</summary>
    OutsideHorizon,
}

public sealed record Availability(AvailabilityStatus Status, IReadOnlyList<Slot> Slots);

/// <summary>
/// Real availability from a business's hours, time zone and existing bookings (scheduling spec, design D8). Pure: the
/// current time and the busy units are inputs. All arithmetic is in UTC with real durations, and each day's opening
/// and closing times are converted for that date, so daylight-saving changes are handled.
/// </summary>
public static class SlotCalculator
{
    private static readonly CultureInfo Speech = CultureInfo.GetCultureInfo("en-US");

    /// <param name="busyUnits">Start instants of claimed booking units (granularity-aligned, any offset).</param>
    /// <returns>At most <see cref="SchedulingSettings.MaxResults"/> free slots on that local day, earliest first.</returns>
    public static Availability ForDay(
        string timeZone,
        IReadOnlyList<BusinessHours> hours,
        SchedulingSettings settings,
        DateOnly day,
        IReadOnlySet<DateTimeOffset> busyUnits,
        DateTimeOffset now)
    {
        var zone = Zone(timeZone, settings);
        if (!hours.Any(h => h.Day == day.DayOfWeek))
        {
            return new(AvailabilityStatus.Closed, []);
        }

        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var lastDay = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now + settings.Horizon, zone).DateTime);
        if (day < today || day > lastDay)
        {
            return new(AvailabilityStatus.OutsideHorizon, []);
        }

        var slots = FreeSlots(zone, hours, settings, day, busyUnits, now).Take(settings.MaxResults).ToList();
        return new(slots.Count > 0 ? AvailabilityStatus.Available : AvailabilityStatus.FullyBooked, slots);
    }

    /// <summary>The earliest free slots from today onwards, across days, up to the horizon.</summary>
    public static Availability Next(
        string timeZone,
        IReadOnlyList<BusinessHours> hours,
        SchedulingSettings settings,
        IReadOnlySet<DateTimeOffset> busyUnits,
        DateTimeOffset now)
    {
        var zone = Zone(timeZone, settings);
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var lastDay = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now + settings.Horizon, zone).DateTime);

        var slots = new List<Slot>();
        for (; day <= lastDay && slots.Count < settings.MaxResults; day = day.AddDays(1))
        {
            slots.AddRange(FreeSlots(zone, hours, settings, day, busyUnits, now).Take(settings.MaxResults - slots.Count));
        }

        return new(slots.Count > 0 ? AvailabilityStatus.Available : AvailabilityStatus.FullyBooked, slots);
    }

    /// <summary>
    /// Every free slot on a local day, earliest first, packed back to back: a free slot is taken and the next
    /// candidate starts where it ends; a blocked candidate moves on by one granularity step.
    /// </summary>
    public static IEnumerable<Slot> FreeSlots(
        TimeZoneInfo zone,
        IReadOnlyList<BusinessHours> hours,
        SchedulingSettings settings,
        DateOnly day,
        IReadOnlySet<DateTimeOffset> busyUnits,
        DateTimeOffset now)
    {
        var earliest = now + settings.LeadTime;
        var latest = now + settings.Horizon;

        foreach (var interval in hours.Where(h => h.Day == day.DayOfWeek).OrderBy(h => h.Opens))
        {
            var opens = ToUtc(day, interval.Opens, zone);
            var closes = ToUtc(day, interval.Closes, zone);

            var start = AlignUp(opens > earliest ? opens : earliest, settings.Granularity);
            while (start + settings.SlotLength <= closes && start <= latest)
            {
                if (Units(start, settings).Any(busyUnits.Contains))
                {
                    start += settings.Granularity;
                    continue;
                }

                yield return ToSlot(start, settings, zone);
                start += settings.SlotLength;
            }
        }
    }

    /// <summary>
    /// True if a slot starting at <paramref name="startUtc"/> may be booked: aligned, inside one opening interval,
    /// within lead time and horizon, and not overlapping a busy unit. It need not be one of the offered slots.
    /// </summary>
    public static bool IsBookable(
        string timeZone,
        IReadOnlyList<BusinessHours> hours,
        SchedulingSettings settings,
        DateTimeOffset startUtc,
        IReadOnlySet<DateTimeOffset> busyUnits,
        DateTimeOffset now)
    {
        var zone = Zone(timeZone, settings);
        var end = startUtc + settings.SlotLength;
        if (startUtc.UtcTicks % settings.Granularity.Ticks != 0 || startUtc < now + settings.LeadTime || startUtc > now + settings.Horizon)
        {
            return false;
        }

        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(startUtc, zone).DateTime);
        var withinHours = hours
            .Where(h => h.Day == day.DayOfWeek)
            .Any(h => startUtc >= ToUtc(day, h.Opens, zone) && end <= ToUtc(day, h.Closes, zone));

        return withinHours && !Units(startUtc, settings).Any(busyUnits.Contains);
    }

    /// <summary>
    /// Every unit a busy period overlaps (calendar design C2): from the unit containing <paramref name="startUtc"/> up
    /// to the last unit that starts before <paramref name="endUtc"/> (exclusive). Units are UTC-aligned, so daylight
    /// saving changes cannot shift them.
    /// </summary>
    public static IEnumerable<DateTimeOffset> UnitsCovering(DateTimeOffset startUtc, DateTimeOffset endUtc, TimeSpan granularity)
    {
        var start = startUtc.ToUniversalTime();
        var first = new DateTimeOffset(start.UtcTicks - (start.UtcTicks % granularity.Ticks), TimeSpan.Zero);
        for (var unit = first; unit < endUtc; unit += granularity)
        {
            yield return unit;
        }
    }

    /// <summary>The booking units a slot claims: one per granularity step, in UTC (the <c>UNIT#</c> keys of AP7).</summary>
    public static IEnumerable<DateTimeOffset> Units(DateTimeOffset startUtc, SchedulingSettings settings)
    {
        for (var unit = startUtc.ToUniversalTime(); unit < startUtc + settings.SlotLength; unit += settings.Granularity)
        {
            yield return unit;
        }
    }

    public static Slot ToSlot(DateTimeOffset startUtc, SchedulingSettings settings, TimeZoneInfo zone)
    {
        var utc = startUtc.ToUniversalTime();
        var local = TimeZoneInfo.ConvertTime(utc, zone);
        return new Slot(utc, utc + settings.SlotLength, local, Spoken(local));
    }

    /// <summary>"Monday, March 9 at 2 PM" or "… at 2:30 PM".</summary>
    public static string Spoken(DateTimeOffset local) =>
        local.ToString(local.Minute == 0 ? "dddd, MMMM d 'at' h tt" : "dddd, MMMM d 'at' h:mm tt", Speech);

    /// <summary>
    /// A local wall-clock time on a date, as UTC. A time skipped by a spring-forward change moves forward to the
    /// first valid time; a time repeated by a fall-back change uses its first (daylight) occurrence.
    /// </summary>
    public static DateTimeOffset ToUtc(DateOnly day, TimeOnly time, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(time, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local))
        {
            local = local.AddMinutes(1);
        }

        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }

    private static DateTimeOffset AlignUp(DateTimeOffset instant, TimeSpan granularity)
    {
        var remainder = instant.UtcTicks % granularity.Ticks;
        var utc = instant.ToUniversalTime();
        return remainder == 0 ? utc : utc.AddTicks(granularity.Ticks - remainder);
    }

    private static TimeZoneInfo Zone(string timeZone, SchedulingSettings settings)
    {
        if (settings.Validate() is { Count: > 0 } errors)
        {
            throw new ArgumentException(string.Join(" ", errors), nameof(settings));
        }

        return TimeZoneInfo.FindSystemTimeZoneById(timeZone);
    }
}
