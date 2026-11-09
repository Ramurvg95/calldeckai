using DispatchAi.Application.Calendar;
using DispatchAi.Domain.Intake;
using DispatchAi.Domain.Profiles;
using DispatchAi.Domain.Safety;
using DispatchAi.Domain.Scheduling;
using DispatchAi.Domain.Workflows;

namespace DispatchAi.Application.Scheduling;

/// <summary>Who is booking, for which slot. Tool arguments, already validated and normalised by the caller.</summary>
/// <param name="ProblemLabel">The intake category, for the calendar event's title (for example "Active water leak").</param>
/// <param name="ProblemSummary">The technician summary, for the calendar event's description.</param>
public sealed record BookingDetails(
    DateTimeOffset SlotStartUtc,
    string CustomerName,
    string CustomerPhone,
    string ServiceAddress,
    string? ConversationId,
    string? ProblemLabel = null,
    string? ProblemSummary = null);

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
/// <param name="calendar">
/// The tenant's connected calendar, if the host provides one: its busy time is added to availability, and every booking
/// is written into it (calendar-integration spec). Read only after the intake and safety checks pass.
/// </param>
public sealed class AppointmentBookingService(IScheduleStore store, TimeProvider time, IBusinessCalendar? calendar = null)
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

        var request = new BookingRequest(appointment, [.. SlotCalculator.Units(start, settings)]);
        var outcome = await store.TryBookAsync(request, cancellationToken);
        switch (outcome)
        {
            case Booked booked:
                await WriteToCalendarAsync(request, details, cancellationToken);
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

    /// <summary>Our claims, plus the connected calendar's busy time (calendar design C2).</summary>
    private async Task<IReadOnlySet<DateTimeOffset>> BusyUnitsAsync(SchedulingSettings settings, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var to = now + settings.Horizon + settings.SlotLength;
        var claimed = await store.GetBusyUnitsAsync(DefaultResourceId, now, to, cancellationToken);
        if (calendar is null || await calendar.BusyUnitsAsync(now, to, settings, cancellationToken) is not { } calendarBusy)
        {
            return claimed;
        }

        return claimed.Union(calendarBusy).ToHashSet();
    }

    /// <summary>
    /// Writes the claimed booking into the connected calendar (calendar design C3, C4). If that fails, the booking is
    /// undone: unless the failure was ambiguous and the event (its id is the appointment id) exists after all, the claim
    /// is released, so no appointment is kept that the calendar does not have. The error then reaches the tool, whose
    /// fallback offers a callback.
    /// </summary>
    private async Task WriteToCalendarAsync(BookingRequest request, BookingDetails details, CancellationToken cancellationToken)
    {
        if (calendar is null)
        {
            return;
        }

        var appointment = request.Appointment;
        try
        {
            await calendar.WriteEventAsync(appointment, CalendarEventFor(appointment, details), cancellationToken);
        }
        catch (Exception exception) when (exception is CalendarUnavailableException or CalendarAccessLostException or OperationCanceledException)
        {
            // The call's own token may be cancelled already (its time ran out): clean up with a short one of our own.
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            if (exception is CalendarUnavailableException { MayHaveApplied: true } or OperationCanceledException
                && await ExistsAfterAllAsync(appointment.Id, cleanup.Token))
            {
                return;
            }

            await store.ReleaseAsync(request, cleanup.Token);
            throw new CalendarUnavailableException("The booking could not be written to the calendar; it was not kept.", inner: exception);
        }
    }

    private async Task<bool> ExistsAfterAllAsync(string appointmentId, CancellationToken cancellationToken)
    {
        try
        {
            return await calendar!.EventExistsAsync(appointmentId, cancellationToken);
        }
        catch (Exception exception) when (exception is CalendarUnavailableException or CalendarAccessLostException or OperationCanceledException)
        {
            return false; // cannot tell: undo ours, so the caller is never told "booked" for a slot we may not hold
        }
    }

    private static CalendarEvent CalendarEventFor(Appointment appointment, BookingDetails details) => new(
        appointment.StartUtc,
        appointment.EndUtc,
        $"{details.ProblemLabel ?? "Service call"}: {appointment.CustomerName}",
        appointment.ServiceAddress,
        string.Join("\n", new[]
        {
            details.ProblemSummary,
            $"Callback: {appointment.CustomerPhone}",
            "Booked by Dispatch AI.",
        }.Where(line => !string.IsNullOrWhiteSpace(line))));
}
