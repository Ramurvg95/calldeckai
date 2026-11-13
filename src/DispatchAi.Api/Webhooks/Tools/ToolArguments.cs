using System.Globalization;
using System.Text.Json;
using DispatchAi.Application.Common;
using DispatchAi.Domain.Intake;
using DispatchAi.Domain.Workflows;

namespace DispatchAi.Api.Webhooks.Tools;

/// <summary>A parsed argument set, or the error to send back to the model; exactly one is set.</summary>
public sealed record Parsed<T>(T? Value, string? Error)
    where T : class
{
    public static Parsed<T> Ok(T value) => new(value, null);

    public static Parsed<T> Invalid(string error) => new(null, error);
}

/// <param name="Day">The caller's preferred local date, if any.</param>
public sealed record AvailabilityArguments(DateOnly? Day);

/// <param name="Phone">E.164; the caller ID when the model gave no number (<paramref name="PhoneFromCallerId"/>).</param>
/// <param name="TextConfirmation">The caller agreed to a confirmation text (caller-confirmations design T3).</param>
public sealed record BookingArguments(
    string SlotId, string Name, string Phone, bool PhoneFromCallerId, string Address, IReadOnlyList<SubmittedAnswer> Answers, bool TextConfirmation = false);

/// <summary>Whatever the model gave; which fields a lead needs is the lead service's decision (lead-capture spec).</summary>
/// <param name="TextConfirmation">The caller agreed to a confirmation text (caller-confirmations design T3).</param>
public sealed record LeadArguments(string? Name, string? Phone, string? Address, bool TextConfirmation = false);

/// <summary>
/// Reads the D9 tool arguments, which the model generates and so are untrusted: unknown fields are ignored, text is
/// trimmed and length-capped, phone numbers are normalised to E.164, and a missing or invalid field becomes an
/// error that names it, so the assistant can ask the caller (voice-agent-integration spec, "Invalid tool arguments").
/// No argument ever selects the tenant.
/// </summary>
public static class ToolArguments
{
    public const int StatementMaxLength = 1000;
    public const int TextMaxLength = 300;
    public const int NameMaxLength = 100;
    public const int IdMaxLength = 64;
    public const int SlotIdMaxLength = 200;
    public const int MaxAnswers = 20;

    public static Parsed<IntakeUpdate> IntakeUpdate(JsonElement arguments)
    {
        var answers = Answers(arguments, out var error);
        if (error is not null)
        {
            return Parsed<IntakeUpdate>.Invalid(error);
        }

        var statement = Text(arguments, "statement", StatementMaxLength);
        if (statement is null && answers.Count == 0)
        {
            return Parsed<IntakeUpdate>.Invalid("Invalid arguments: 'statement' is required: pass the caller's latest words.");
        }

        return Parsed<IntakeUpdate>.Ok(new IntakeUpdate(statement, answers, Text(arguments, "tradeHint", IdMaxLength), Text(arguments, "categoryHint", IdMaxLength)));
    }

    public static Parsed<AvailabilityArguments> CheckAvailability(JsonElement arguments)
    {
        if (Text(arguments, "date", 10) is not { } date)
        {
            return Parsed<AvailabilityArguments>.Ok(new AvailabilityArguments(null));
        }

        return DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            ? Parsed<AvailabilityArguments>.Ok(new AvailabilityArguments(day))
            : Parsed<AvailabilityArguments>.Invalid("Invalid arguments: 'date' must be a date in the form YYYY-MM-DD, or left out.");
    }

    public static Parsed<BookingArguments> BookAppointment(JsonElement arguments, string? callerNumber)
    {
        var missing = new List<string>();
        var slotId = Text(arguments, "slotId", SlotIdMaxLength);
        var name = Name(arguments);
        var address = Text(arguments, "address", TextMaxLength);
        if (slotId is null)
        {
            missing.Add("'slotId' (use one returned by check_availability)");
        }

        if (name is null)
        {
            missing.Add("'name' (ask the caller for their name)");
        }

        if (address is null)
        {
            missing.Add("'address' (ask for the service address with its postal code)");
        }

        var given = PhoneOrNull(Text(arguments, "phone", 40));
        var phone = PhoneNumberNormalizer.ToE164(given) ?? (given is null ? PhoneNumberNormalizer.ToE164(callerNumber) : null);
        if (phone is null)
        {
            missing.Add(given is null
                ? "'phone' (there is no caller ID: ask for a callback number)"
                : "'phone' (that is not a valid phone number: ask for the callback number again)");
        }

        var answers = Answers(arguments, out var answersError);
        if (answersError is not null)
        {
            missing.Add(answersError);
        }

        return missing.Count > 0
            ? Parsed<BookingArguments>.Invalid("Invalid arguments: " + string.Join("; ", missing) + ".")
            : Parsed<BookingArguments>.Ok(new BookingArguments(slotId!, name!, phone!, given is null, address!, answers, TextConsent(arguments)));
    }

    /// <summary>
    /// A phone argument without a single digit ("this number", "the number which I call now", found on real calls) is
    /// the caller pointing at the caller ID, so it counts as not given (call-flow-fixes design F2). Digits that do not
    /// form a number are still an error worth asking about.
    /// </summary>
    public static string? PhoneOrNull(string? phone) => phone is not null && phone.Any(char.IsAsciiDigit) ? phone : null;

    public static Parsed<LeadArguments> CaptureLead(JsonElement arguments) =>
        Parsed<LeadArguments>.Ok(new LeadArguments(Name(arguments), PhoneOrNull(Text(arguments, "phone", 40)), Text(arguments, "address", TextMaxLength), TextConsent(arguments)));

    /// <summary>
    /// Consent must be explicit: only a JSON <c>true</c> counts. Missing, <c>false</c> or anything else ("yes", 1) means
    /// no text, without failing the booking or callback request.
    /// </summary>
    public static bool TextConsent(JsonElement arguments) =>
        arguments.ValueKind == JsonValueKind.Object
        && arguments.TryGetProperty("textConfirmation", out var consent)
        && consent.ValueKind == JsonValueKind.True;

    /// <summary>
    /// The caller's answer about a text for <c>place_order</c> (order-call-steps S1): <c>true</c>, <c>false</c>, or null
    /// when missing or not a boolean, so that a question never asked is not taken for a no.
    /// </summary>
    public static bool? TextAnswer(JsonElement arguments) =>
        arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty("textConfirmation", out var answer)
            ? answer.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => null,
            }
            : null;

    /// <summary>
    /// Words the model uses when it has no name (found on a real test call: a booking for "Caller"). Treated as no name,
    /// so the tool asks for it.
    /// </summary>
    public static readonly IReadOnlySet<string> PlaceholderNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "caller", "the caller", "customer", "the customer", "client", "unknown", "n/a", "na", "none", "no name", "name", "sir", "madam", "ma'am", "user",
    };

    /// <summary>The caller's name, or null when missing or a placeholder such as "the caller" (place_order uses it too).</summary>
    public static string? CallerName(JsonElement arguments) => Name(arguments);

    /// <summary>A phone number the caller gave, or null (then the caller id is used).</summary>
    public static string? GivenPhone(JsonElement arguments) => PhoneOrNull(Text(arguments, "phone", 40));

    private static string? Name(JsonElement arguments) =>
        Text(arguments, "name", NameMaxLength) is { } name && !PlaceholderNames.Contains(name.Trim().TrimEnd('.', '!', ','))
            ? name
            : null;

    /// <summary>A trimmed, capped string, or null if the field is missing, empty or not text.</summary>
    private static string? Text(JsonElement arguments, string field, int maxLength)
    {
        if (!arguments.TryGetProperty(field, out var value))
        {
            return null;
        }

        var text = value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        };
        text = text?.Trim();
        return string.IsNullOrEmpty(text) ? null : text.Length <= maxLength ? text : text[..maxLength];
    }

    /// <summary>
    /// The <c>answers</c> array. JSON booleans and the strings "true"/"false" become booleans (safety rules compare
    /// booleans); everything else is text. Fitting values to each question's type is the intake engine's job.
    /// </summary>
    private static List<SubmittedAnswer> Answers(JsonElement arguments, out string? error)
    {
        error = null;
        var answers = new List<SubmittedAnswer>();
        if (!arguments.TryGetProperty("answers", out var list) || list.ValueKind == JsonValueKind.Null)
        {
            return answers;
        }

        if (list.ValueKind != JsonValueKind.Array)
        {
            error = "'answers' must be a list of {questionId, value, uncertain}";
            return answers;
        }

        foreach (var item in list.EnumerateArray().Take(MaxAnswers))
        {
            if (item.ValueKind != JsonValueKind.Object || Text(item, "questionId", IdMaxLength) is not { } questionId)
            {
                error = "each answer needs a 'questionId' from a previous intake_update result";
                return [];
            }

            AnswerValue? value = item.TryGetProperty("value", out var v) ? v.ValueKind switch
            {
                JsonValueKind.True => AnswerValue.Of(true),
                JsonValueKind.False => AnswerValue.Of(false),
                _ => Text(item, "value", TextMaxLength) switch
                {
                    // The tool schema asks for 'true'/'false' as text; safety rules compare booleans.
                    { } text when text.Equals("true", StringComparison.OrdinalIgnoreCase) => AnswerValue.Of(true),
                    { } text when text.Equals("false", StringComparison.OrdinalIgnoreCase) => AnswerValue.Of(false),
                    { } text => AnswerValue.Of(text),
                    null => null,
                },
            } : null;
            var uncertain = item.TryGetProperty("uncertain", out var u) && u.ValueKind == JsonValueKind.True;
            answers.Add(new SubmittedAnswer(questionId, value, uncertain));
        }

        return answers;
    }
}
