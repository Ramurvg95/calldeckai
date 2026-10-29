namespace DispatchAi.Domain.Tenancy;

/// <summary>Identifies one business customer. Every business-owned record belongs to exactly one tenant.</summary>
public readonly record struct TenantId
{
    public TenantId(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("A tenant id cannot be empty.", nameof(value));
        }

        Value = value;
    }

    public Guid Value { get; }

    /// <summary>True for <c>default(TenantId)</c>, which never identifies a real tenant.</summary>
    public bool IsEmpty => Value == Guid.Empty;

    /// <summary>32 lowercase hex digits, the form used inside storage keys.</summary>
    public override string ToString() => Value.ToString("N");
}
