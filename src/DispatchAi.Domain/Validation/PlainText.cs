using System.Globalization;
using System.Text;

namespace DispatchAi.Domain.Validation;

/// <summary>
/// Caller-provided free text, made safe to store and show (lead-capture spec): trimmed, control characters removed
/// (line breaks and tabs become spaces) and cut to a maximum length without splitting a character such as an emoji.
/// It stays plain text: nothing here is ever interpreted as instructions or markup.
/// </summary>
public static class PlainText
{
    public const int DescriptionMaxLength = 2000;
    public const int NameMaxLength = 100;
    public const int AddressMaxLength = 300;

    /// <returns>The cleaned text, or null if nothing is left.</returns>
    public static string? Clean(string? text, int maxLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxLength);
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var cleaned = new StringBuilder(Math.Min(text.Length, maxLength * 2));
        foreach (var c in text)
        {
            cleaned.Append(char.IsControl(c) ? ' ' : c);
        }

        var result = cleaned.ToString().Trim();
        if (result.Length > maxLength)
        {
            // Cut at a text-element boundary so a surrogate pair or combined character is never split.
            var info = new StringInfo(result);
            var length = 0;
            var elements = 0;
            var enumerator = StringInfo.GetTextElementEnumerator(result);
            while (enumerator.MoveNext() && length + ((string)enumerator.Current).Length <= maxLength)
            {
                length += ((string)enumerator.Current).Length;
                elements++;
            }

            result = info.SubstringByTextElements(0, elements).TrimEnd();
        }

        return result.Length == 0 ? null : result;
    }
}
