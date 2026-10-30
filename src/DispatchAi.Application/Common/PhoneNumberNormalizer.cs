using PhoneNumbers;

namespace DispatchAi.Application.Common;

/// <summary>
/// Normalises phone numbers to E.164 with <c>libphonenumber-csharp</c>, assuming the US when no country code is given
/// (design D9). A number only has to be <em>possible</em> (right length and shape for its country), not assigned:
/// that accepts test numbers such as (555) 555-0123 and new area codes the library's data does not know yet.
/// </summary>
public static class PhoneNumberNormalizer
{
    public const string DefaultRegion = "US";

    private static readonly PhoneNumberUtil Util = PhoneNumberUtil.GetInstance();

    /// <returns>For example <c>+15555550123</c>, or null if the input is not a possible phone number.</returns>
    public static string? ToE164(string? input)
    {
        if (string.IsNullOrWhiteSpace(input) || input.Length > 40)
        {
            return null;
        }

        try
        {
            var number = Util.Parse(input, DefaultRegion);
            return Util.IsPossibleNumber(number) ? Util.Format(number, PhoneNumberFormat.E164) : null;
        }
        catch (NumberParseException)
        {
            return null;
        }
    }
}
