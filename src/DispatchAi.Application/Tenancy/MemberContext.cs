namespace DispatchAi.Application.Tenancy;

/// <summary>The signed-in member's role in the request's business, set by the membership filter (tenant-onboarding O2).</summary>
public interface IMemberContext
{
    /// <exception cref="InvalidOperationException">No member was set: the request did not pass the membership filter.</exception>
    MemberRole Role { get; }
}

public sealed class MemberContext : IMemberContext
{
    private MemberRole? _role;

    public MemberRole Role => _role ?? throw new InvalidOperationException("No member is set for this request.");

    /// <summary>Set once per request.</summary>
    public void Set(MemberRole role)
    {
        if (_role is not null)
        {
            throw new InvalidOperationException("The member is already set for this request.");
        }

        _role = role;
    }
}
