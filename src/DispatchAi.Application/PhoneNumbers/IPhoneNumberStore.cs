using DispatchAi.Domain.PhoneNumbers;

namespace DispatchAi.Application.PhoneNumbers;

/// <summary>Maps voice phone numbers to businesses (access patterns AP1 and AP2).</summary>
public interface IPhoneNumberStore
{
    /// <summary>
    /// Assigns the number to the <b>current</b> tenant. Fails without changing anything if the E.164 number or the
    /// provider's number id is active for another tenant. Repeating an identical assignment is a no-op.
    /// </summary>
    Task<PhoneAssignmentOutcome> AssignAsync(PhoneNumberAssignment assignment, CancellationToken cancellationToken);

    /// <summary>Deactivates one of the current tenant's numbers. Returns false if it isn't an active number of this tenant.</summary>
    Task<bool> DeactivateAsync(string provider, string providerNumberId, CancellationToken cancellationToken);

    /// <summary>
    /// Finds which business an incoming call is for. Runs before any tenant is known; inactive numbers return null.
    /// </summary>
    Task<ActivePhoneNumber?> FindActiveAsync(string provider, string providerNumberId, CancellationToken cancellationToken);
}
