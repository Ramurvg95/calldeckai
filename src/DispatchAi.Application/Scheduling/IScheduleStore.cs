namespace DispatchAi.Application.Scheduling;

/// <param name="ResourceId">The calendar booked; one per tenant in the MVP (design D8).</param>
/// <param name="ConversationId">The call that made the booking, if any.</param>
public sealed record Appointment(
    string Id,
    string ResourceId,
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc,
    string CustomerName,
    string CustomerPhone,
    string ServiceAddress,
    string? ConversationId,
    AppointmentStatus Status,
    DateTimeOffset CreatedAtUtc);

public enum AppointmentStatus
{
    Confirmed,
}

/// <param name="Units">
/// The booking units the appointment occupies (from <c>SlotCalculator.Units</c>), each claimed atomically with it.
/// </param>
public sealed record BookingRequest(Appointment Appointment, IReadOnlyList<DateTimeOffset> Units);

public abstract record BookingOutcome;

public sealed record Booked(Appointment Appointment) : BookingOutcome;

/// <summary>Another booking holds at least one of the units. Nothing was written.</summary>
public sealed record SlotTaken : BookingOutcome;

/// <summary>The current tenant's appointments and slot claims (AP6, AP7, design D7).</summary>
public interface IScheduleStore
{
    /// <summary>Start instants of claimed units for a resource in [<paramref name="fromUtc"/>, <paramref name="toUtc"/>).</summary>
    Task<IReadOnlySet<DateTimeOffset>> GetBusyUnitsAsync(
        string resourceId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes the appointment and claims all its units in one all-or-nothing transaction. Two overlapping bookings
    /// share at least one unit, so at most one of them can ever succeed, even when they run concurrently.
    /// </summary>
    Task<BookingOutcome> TryBookAsync(BookingRequest request, CancellationToken cancellationToken = default);

    Task<Appointment?> GetAppointmentAsync(string appointmentId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Undoes a booking that could not be completed (calendar design C3): deletes the appointment and those of its unit
    /// claims that still belong to it, in one transaction. Does nothing if the appointment no longer exists.
    /// </summary>
    Task ReleaseAsync(BookingRequest booking, CancellationToken cancellationToken = default);
}
