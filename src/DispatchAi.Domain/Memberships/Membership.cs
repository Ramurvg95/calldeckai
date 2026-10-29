using DispatchAi.Domain.Tenancy;

namespace DispatchAi.Domain.Memberships;

public enum MembershipRole
{
    Owner,
    Staff,
}

/// <summary>
/// Grants a dashboard user access to one business. The user is identified by the <c>sub</c> claim of their sign-in
/// token (design D12); a user may belong to more than one business.
/// </summary>
public sealed record Membership(string IdentitySubject, TenantId TenantId, MembershipRole Role)
{
    public const int IdentitySubjectMaxLength = 256;

    /// <summary>Returns a problem with the subject, or null if it can be stored safely as part of a key.</summary>
    public static ValidationError? ValidateIdentitySubject(string? identitySubject) =>
        string.IsNullOrWhiteSpace(identitySubject) || identitySubject.Length > IdentitySubjectMaxLength || identitySubject.Contains('#')
            ? new ValidationError(nameof(IdentitySubject),
                $"Identity subject is required, at most {IdentitySubjectMaxLength} characters, and must not contain '#'.")
            : null;
}
