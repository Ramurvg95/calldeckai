using DispatchAi.Domain.PhoneNumbers;

namespace DispatchAi.UnitTests.PhoneNumbers;

public sealed class PhoneNumberAssignmentTests
{
    [Fact]
    public void A_vapi_number_with_an_E164_value_is_valid()
    {
        Assert.Empty(new PhoneNumberAssignment("vapi", "pn_123", "+15555550100").Validate());
    }

    [Theory]
    [InlineData("5555550100")]
    [InlineData("+1 555 555 0100")]
    [InlineData("+05555550100")]
    [InlineData("")]
    public void Numbers_must_be_E164(string e164)
    {
        Assert.Contains(new PhoneNumberAssignment("vapi", "pn_123", e164).Validate(), e => e.Field == nameof(PhoneNumberAssignment.E164));
    }

    [Theory]
    [InlineData("Vapi")]
    [InlineData("va#pi")]
    [InlineData("")]
    public void Provider_must_be_a_simple_lowercase_name(string provider)
    {
        Assert.Contains(new PhoneNumberAssignment(provider, "pn_123", "+15555550100").Validate(),
            e => e.Field == nameof(PhoneNumberAssignment.Provider));
    }

    [Fact]
    public void Provider_number_id_cannot_contain_the_key_separator()
    {
        Assert.Contains(new PhoneNumberAssignment("vapi", "pn#123", "+15555550100").Validate(),
            e => e.Field == nameof(PhoneNumberAssignment.ProviderNumberId));
    }
}
