using System.Text.RegularExpressions;
using DispatchAi.Domain.Validation;

namespace DispatchAi.Domain.Telephony;

/// <summary>
/// A voice number to assign to the current tenant (business-profile spec, design D3).
/// </summary>
/// <param name="E164">The number in E.164 form, for example <c>+15555550100</c>.</param>
/// <param name="Provider">The voice platform, for example <c>vapi</c>; stored so imported numbers need no schema change.</param>
/// <param name="ProviderNumberId">The provider's own id for the number (Vapi's phone-number id).</param>
public sealed partial record PhoneNumberAssignment(string E164, string Provider, string ProviderNumberId)
{
    public IReadOnlyList<ValidationError> Validate()
    {
        var errors = new List<ValidationError>();

        if (E164 is null || !E164Pattern().IsMatch(E164))
        {
            errors.Add(new("e164", $"'{E164}' is not an E.164 number (for example +15555550100)."));
        }

        if (Provider is null || !ProviderPattern().IsMatch(Provider))
        {
            errors.Add(new("provider", $"'{Provider}' must be 1-32 lowercase letters, digits or '-'."));
        }

        // '#' separates key segments, so it cannot appear inside one.
        if (string.IsNullOrWhiteSpace(ProviderNumberId) || ProviderNumberId.Length > 128 || ProviderNumberId.Contains('#'))
        {
            errors.Add(new("providerNumberId", "Required, at most 128 characters, and must not contain '#'."));
        }

        return errors;
    }

    [GeneratedRegex(@"^\+[1-9][0-9]{7,14}$")]
    private static partial Regex E164Pattern();

    [GeneratedRegex("^[a-z0-9-]{1,32}$")]
    private static partial Regex ProviderPattern();
}

/// <summary>A stored phone mapping (AP1). Only active mappings route calls.</summary>
public sealed record PhoneMapping(string TenantId, string E164, string Provider, string ProviderNumberId, bool Active);
