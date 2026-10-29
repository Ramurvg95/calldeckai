using System.Text.RegularExpressions;
using DispatchAi.Domain.Tenancy;

namespace DispatchAi.Domain.PhoneNumbers;

/// <summary>
/// A voice phone number to assign to a business: its E.164 number, the provider that hosts it (<c>vapi</c> in the
/// MVP) and the provider's own id for it, which is how Vapi identifies the dialled number on every call.
/// </summary>
public sealed partial record PhoneNumberAssignment(string Provider, string ProviderNumberId, string E164)
{
    public IReadOnlyList<ValidationError> Validate()
    {
        var errors = new List<ValidationError>();

        if (!KeySegment().IsMatch(Provider ?? string.Empty))
        {
            errors.Add(new(nameof(Provider), "Provider must be lowercase letters or digits, for example 'vapi'."));
        }

        if (string.IsNullOrWhiteSpace(ProviderNumberId) || ProviderNumberId.Contains('#') || ProviderNumberId.Length > 128)
        {
            errors.Add(new(nameof(ProviderNumberId), "Provider number id is required, at most 128 characters, and must not contain '#'."));
        }

        if (!E164Format().IsMatch(E164 ?? string.Empty))
        {
            errors.Add(new(nameof(E164), $"'{E164}' is not an E.164 number such as +15555550100."));
        }

        return errors;
    }

    [GeneratedRegex("^[a-z0-9]{1,32}$")]
    private static partial Regex KeySegment();

    [GeneratedRegex(@"^\+[1-9]\d{6,14}$")]
    private static partial Regex E164Format();
}

/// <summary>An active number and the business it belongs to, as resolved for an incoming call.</summary>
public sealed record ActivePhoneNumber(TenantId TenantId, string Provider, string ProviderNumberId, string E164);

public enum PhoneAssignmentOutcome
{
    /// <summary>The number now belongs to the current tenant, or already did with the same details.</summary>
    Assigned,

    /// <summary>The number or its provider id is active for another business; nothing was changed.</summary>
    AlreadyAssignedElsewhere,
}
