using DispatchAi.Domain.Memberships;

namespace DispatchAi.UnitTests.Memberships;

public sealed class MembershipTests
{
    [Theory]
    [InlineData("3f2a9c1e-5b7d-4e8f-9a0b-1c2d3e4f5a6b")] // Cognito-style UUID
    [InlineData("manra")]                                 // dotnet user-jwts default
    public void Typical_identity_subjects_are_accepted(string subject)
    {
        Assert.Null(Membership.ValidateIdentitySubject(subject));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a#b")]
    public void Empty_or_key_breaking_subjects_are_rejected(string? subject)
    {
        Assert.NotNull(Membership.ValidateIdentitySubject(subject));
    }

    [Fact]
    public void Over_long_subjects_are_rejected()
    {
        Assert.Null(Membership.ValidateIdentitySubject(new string('a', Membership.IdentitySubjectMaxLength)));
        Assert.NotNull(Membership.ValidateIdentitySubject(new string('a', Membership.IdentitySubjectMaxLength + 1)));
    }
}
