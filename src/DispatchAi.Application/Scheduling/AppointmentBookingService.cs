using DispatchAi.Domain.Intake;
using DispatchAi.Domain.Profiles;
using DispatchAi.Domain.Safety;
using DispatchAi.Domain.Scheduling;
using DispatchAi.Domain.Workflows;

namespace DispatchAi.Application.Scheduling;

/// <summary>Who is booking, for which slot. Tool arguments, already validated and normalised by the caller.</summary>
public sealed record BookingDetails(
    DateTimeOffset SlotStartUtc,
    string CustomerName,
    string CustomerPhone,
    string ServiceAddress,
    string? ConversationId);

public abstract record BookingResult;

/// <param name="SpokenTime">The confirmed local date and time, for example "Monday, November 2 at 2 PM".</param>
public sealed record BookingConfirmed(Appointment Appointment, string SpokenTime) : BookingResult;

/// <summary>Another booking got the slot first, by any route. Nothing was written; offer the alternatives.</summary>
public sealed record BookingSlotTaken(IReadOnlyList<Slot> Alternatives) : BookingResult;

/// <summary>The requested time is not bookable at all (closed, too soon, not aligned). Offer the alternatives.</summary>
public sealed record BookingTimeUnavailable(IReadOnlyList<Slot> Alternatives) : BookingResult;

/// <summary>A pre-condition failed (escalated, intake incomplete, not bookable, outside the service area). Nothing was written.</summary>
public sealed record BookingRefused(BookingRefusal Reason) : BookingResult;

public abstract record AvailabilityCheck;

public sealed record AvailabilityOffered(Availability Availability) : AvailabilityCheck;

/// <summary>Availability is not offered for this call, for example because it was escalated for safety.</summary>
public sealed record AvailabilityRefused(BookingRefusal Reason) : AvailabilityCheck;

/// <summary>
/// Books an appointment for the current tenant (scheduling spec). Losing a conflict, for whatever storage-level reason,
/// is never an error: the caller gets "slot taken" with the next free slots.
/// </summary>
public sealed class AppointmentBookingService(IScheduleStore store, TimeProvider time)
{
    /// <summary>The MVP has one resource (calendar) per tenant; technicians later add more (design D8).</summary>
    public const string DefaultResourceId = "default";

    /// <summary>
    /// Availability for a call (the <c>check_availability</c> tool): refused unless intake allows booking.
    /// </summary>
    /// <param name="day">The local day asked for, or null for the next free slots.</param>
    public async Task<AvailabilityCheck> CheckAvailabilityAsync(
        BusinessProfile profile,
        SchedulingSettings settings,
        IntakeState intake,
        CategoryDefinition? category,
        SafetyRuleSet safetyRules,
        DateOnly? day,
        CancellationToken cancellationToken = default)
    {
        if (BookingGuard.CheckIntake(intake, category, safetyRules) is { } refusal)
        {
            return new AvailabilityRefused(refusal);
        }

        var now = time.GetUtcNow();
        var busy = await BusyUnitsAsync(settings, now, cancellationToken);
        return new AvailabilityOffered(day is { } requested
            ? SlotCalculator.ForDay(profile.TimeZone, profile.Hours, settings, requested, busy, now)
            : SlotCalculator.Next(profile.TimeZone, profile.Hours, settings, busy, now));
    }

    /// <summary>
    /// A booking for a call (the <c>book_appointment</c> tool). Every pre-condition is checked before the schedule is
    /// touched (scheduling and call-safety specs): not escalated, intake complete with <c>offer_booking</c>, the
    /// tenant's booking questions answered, and the address in the service area.
    /// </summary>
    public async Task<BookingResult> BookForIntakeAsync(
        BusinessProfile profile,
        SchedulingSettings settings,
        IntakeState intake,
        CategoryDefinition? category,
        SafetyRuleSet safetyRules,
        BookingDetails details,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(details);

        if ((BookingGuard.CheckIntake(intake, category, safetyRules) ?? BookingGuard.CheckServiceArea(profile, details.ServiceAddress))
            is { } refusal)
        {
            return new BookingRefused(refusal);
        }

        return await BookAsync(profile, settings, details, cancellationToken);
    }

    /// <summary>Books a slot with no intake pre-conditions; calls go through <see cref="BookForIntakeAsync"/>.</summary>
    public async Task<BookingResult> BookAsync(
        BusinessProfile profile, SchedulingSettings settings, BookingDetails details, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(details);

        var now = time.GetUtcNow();
        var busy = await BusyUnitsAsync(settings, now, cancellationToken);
        var start = details.SlotStartUtc.ToUniversalTime();

        if (!SlotCalculator.IsBookable(profile.TimeZone, profile.Hours, settings, start, busy, now))
        {
            var alternatives = SlotCalculator.Next(profile.TimeZone, profile.Hours, settings, busy, now).Slots;
            return busy.Overlaps(SlotCalculator.Units(start, settings))
                ? new BookingSlotTaken(alternatives)
                : new BookingTimeUnavailable(alternatives);
        }

        var appointment = new Appointment(
            Guid.NewGuid().ToString("N"),
            DefaultResourceId,
            start,
            start + settings.SlotLength,
            details.CustomerName,
            details.CustomerPhone,
            details.ServiceAddress,
            details.ConversationId,
            AppointmentStatus.Confirmed,
            now);

        var outcome = await store.TryBookAsync(new BookingRequest(appointment, [.. SlotCalculator.Units(start, settings)]), cancellationToken);
        switch (outcome)
        {
            case Booked booked:
                var zone = TimeZoneInfo.FindSystemTimeZoneById(profile.TimeZone);
                return new BookingConfirmed(booked.Appointment, SlotCalculator.Spoken(TimeZoneInfo.ConvertTime(start, zone)));

            case SlotTaken:
                // Re-read: the units that beat us are now visible, so the alternatives exclude them.
                var refreshed = await BusyUnitsAsync(settings, now, cancellationToken);
                return new BookingSlotTaken(SlotCalculator.Next(profile.TimeZone, profile.Hours, settings, refreshed, now).Slots);

            default:
                throw new InvalidOperationException($"Unknown booking outcome {outcome.GetType().Name}.");
        }
    }

    private Task<IReadOnlySet<DateTimeOffset>> BusyUnitsAsync(SchedulingSettings settings, DateTimeOffset now, CancellationToken cancellationToken) =>
        store.GetBusyUnitsAsync(DefaultResourceId, now, now + settings.Horizon + settings.SlotLength, cancellationToken);
}
