using DispatchAi.Domain.Telephony;
using DispatchAi.Domain.Validation;

namespace DispatchAi.Application.Telephony;

/// <summary>Phone-number mappings (AP1, AP2). Assign and deactivate act for the current tenant.</summary>
public interface IPhoneNumberStore
{
    /// <summary>
    /// Assigns the number to the current tenant. Re-assigning the same pairing to the same tenant is a no-op.
    /// </summary>
    /// <exception cref="PhoneNumberConflictException">The provider id or E.164 number is active for another mapping.</exception>
    Task AssignAsync(PhoneNumberAssignment assignment, CancellationToken cancellationToken = default);

    /// <summary>The active mapping for a provider number, or null (unknown or deactivated). Needs no tenant context.</summary>
    Task<PhoneMapping?> FindActiveAsync(string provider, string providerNumberId, CancellationToken cancellationToken = default);

    /// <summary>Deactivates one of the current tenant's numbers. Returns false if the tenant has no such number.</summary>
    Task<bool> DeactivateAsync(string provider, string providerNumberId, CancellationToken cancellationToken = default);
}

public sealed class PhoneNumberConflictException(string message) : InvalidOperationException(message);

public sealed class PhoneNumberService(IPhoneNumberStore store)
{
    /// <exception cref="ValidationFailedException">The assignment is invalid; nothing was stored.</exception>
    /// <exception cref="PhoneNumberConflictException">The number is active for another mapping.</exception>
    public async Task AssignAsync(PhoneNumberAssignment assignment, CancellationToken cancellationToken = default)
    {
        var errors = assignment.Validate();
        if (errors.Count > 0)
        {
            throw new ValidationFailedException(errors);
        }

        await store.AssignAsync(assignment, cancellationToken);
    }
}
