using System.Text.Json;
using DispatchAi.Api.Webhooks.Tools;
using DispatchAi.Domain.Workflows;

namespace DispatchAi.UnitTests.Telephony;

/// <summary>Task 7.2: the D9 tool arguments, which the model generates and so are untrusted.</summary>
public sealed class ToolArgumentsTests
{
    private static JsonElement Args(string json) => JsonDocument.Parse(json).RootElement;

    // --- intake_update ---

    [Fact]
    public void Intake_update_reads_the_statement_hints_and_typed_answers()
    {
        var update = ToolArguments.IntakeUpdate(Args("""
            { "statement": "  my ceiling is leaking ", "tradeHint": "plumbing", "categoryHint": "active_leak",
              "answers": [ { "questionId": "water_flowing_now", "value": true },
                           { "questionId": "leak_location", "value": "ceiling", "uncertain": true },
                           { "questionId": "started_when" } ],
              "tenantId": "someone-else" }
            """)).Value!;

        Assert.Equal("my ceiling is leaking", update.Statement);
        Assert.Equal(("plumbing", "active_leak"), (update.TradeHint, update.CategoryHint));
        Assert.Equal(AnswerValue.Of(true), update.Answers[0].Value);
        Assert.Equal((AnswerValue.Of("ceiling"), true), (update.Answers[1].Value, update.Answers[1].Uncertain));
        Assert.Null(update.Answers[2].Value);
    }

    [Theory]
    [InlineData("\"true\"", true)]
    [InlineData("\"FALSE\"", false)]
    [InlineData("true", true)]
    public void Yes_no_answers_as_text_or_json_become_booleans(string value, bool expected)
    {
        var update = ToolArguments.IntakeUpdate(Args($$"""{ "statement": "x", "answers": [ { "questionId": "sparks_or_burning", "value": {{value}} } ] }""")).Value!;

        Assert.Equal(AnswerValue.Of(expected), update.Answers[0].Value);
    }

    [Fact]
    public void Intake_update_needs_a_statement_or_answers()
    {
        Assert.Contains("'statement' is required", ToolArguments.IntakeUpdate(Args("{}")).Error, StringComparison.Ordinal);
        Assert.Contains("'statement' is required", ToolArguments.IntakeUpdate(Args("""{ "statement": "   " }""")).Error, StringComparison.Ordinal);
        Assert.NotNull(ToolArguments.IntakeUpdate(Args("""{ "answers": [ { "questionId": "fuel", "value": "electric" } ] }""")).Value);
    }

    [Theory]
    [InlineData("""{ "statement": "x", "answers": "fuel=electric" }""", "'answers' must be a list")]
    [InlineData("""{ "statement": "x", "answers": [ { "value": "electric" } ] }""", "needs a 'questionId'")]
    [InlineData("""{ "statement": "x", "answers": [ 5 ] }""", "needs a 'questionId'")]
    public void Malformed_answers_are_an_error(string json, string expected)
    {
        Assert.Contains(expected, ToolArguments.IntakeUpdate(Args(json)).Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Text_is_capped_and_answers_are_limited()
    {
        var answers = string.Join(",", Enumerable.Range(0, 30).Select(i => $$"""{ "questionId": "q{{i}}", "value": "{{new string('v', 400)}}" }"""));
        var update = ToolArguments.IntakeUpdate(Args($$"""{ "statement": "{{new string('s', 2000)}}", "answers": [ {{answers}} ] }""")).Value!;

        Assert.Equal(ToolArguments.StatementMaxLength, update.Statement!.Length);
        Assert.Equal(ToolArguments.MaxAnswers, update.Answers.Count);
        Assert.Equal(ToolArguments.TextMaxLength, ((TextValue)update.Answers[0].Value!).Value.Length);
    }

    // --- check_availability ---

    [Theory]
    [InlineData("{}", null)]
    [InlineData("""{ "date": "2026-11-02" }""", "2026-11-02")]
    [InlineData("""{ "date": "" }""", null)]
    public void Check_availability_reads_an_optional_date(string json, string? expected)
    {
        Assert.Equal(expected is null ? null : DateOnly.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), ToolArguments.CheckAvailability(Args(json)).Value!.Day);
    }

    [Theory]
    [InlineData("""{ "date": "tomorrow" }""")]
    [InlineData("""{ "date": "11/02/2026" }""")]
    [InlineData("""{ "date": "2026-02-30" }""")]
    public void Check_availability_rejects_a_date_it_cannot_read(string json)
    {
        Assert.Contains("'date' must be a date in the form YYYY-MM-DD", ToolArguments.CheckAvailability(Args(json)).Error, StringComparison.Ordinal);
    }

    // --- book_appointment (spec: "Invalid tool arguments") ---

    private const string Complete = """{ "slotId": "s1", "name": "Pat Tester", "address": "1 Main Street, Springfield 62701", "phone": "(217) 555-0142" }""";

    [Fact]
    public void Book_appointment_normalises_the_phone_number()
    {
        var booking = ToolArguments.BookAppointment(Args(Complete), callerNumber: "+15555550123").Value!;

        Assert.Equal(("s1", "Pat Tester", "1 Main Street, Springfield 62701", "+12175550142", false), (booking.SlotId, booking.Name, booking.Address, booking.Phone, booking.PhoneFromCallerId));
    }

    [Fact]
    public void Book_appointment_without_a_phone_uses_the_caller_id()
    {
        var booking = ToolArguments.BookAppointment(Args("""{ "slotId": "s1", "name": "Pat", "address": "1 Main St 62701" }"""), "+15555550123").Value!;

        Assert.Equal(("+15555550123", true), (booking.Phone, booking.PhoneFromCallerId));
    }

    [Fact]
    public void Book_appointment_without_a_phone_or_caller_id_names_the_missing_field()
    {
        var error = ToolArguments.BookAppointment(Args("""{ "slotId": "s1", "name": "Pat", "address": "1 Main St 62701" }"""), callerNumber: null).Error;

        Assert.Equal("Invalid arguments: 'phone' (there is no caller ID: ask for a callback number).", error);
    }

    [Fact]
    public void An_invalid_phone_is_not_replaced_by_the_caller_id()
    {
        var error = ToolArguments.BookAppointment(Args("""{ "slotId": "s1", "name": "Pat", "address": "1 Main St 62701", "phone": "12" }"""), "+15555550123").Error;

        Assert.Contains("'phone' (that is not a valid phone number", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Book_appointment_lists_every_missing_field()
    {
        var error = ToolArguments.BookAppointment(Args("{}"), callerNumber: null).Error!;

        Assert.All(["'slotId'", "'name'", "'address'", "'phone'"], field => Assert.Contains(field, error, StringComparison.Ordinal));
    }

    // --- capture_lead ---

    [Fact]
    public void Capture_lead_passes_on_what_it_was_given_capped()
    {
        var lead = ToolArguments.CaptureLead(Args($$"""{ "name": "{{new string('n', 150)}}", "phone": " 217 555 0142 " }""")).Value!;

        Assert.Equal((ToolArguments.NameMaxLength, "217 555 0142", null), (lead.Name!.Length, lead.Phone, lead.Address));
    }

    // --- caller-confirmations task 2.1: textConfirmation ---

    [Theory]
    [InlineData("", false)] // missing
    [InlineData(""", "textConfirmation": false""", false)]
    [InlineData(""", "textConfirmation": true""", true)]
    [InlineData(""", "textConfirmation": "yes" """, false)] // not a boolean: no consent
    [InlineData(""", "textConfirmation": 1""", false)]
    [InlineData(""", "textConfirmation": null""", false)]
    public void Text_consent_counts_only_when_it_is_true(string field, bool consent)
    {
        var booking = ToolArguments.BookAppointment(Args($$"""{ "slotId": "slot_1", "name": "Pat", "address": "1 Main St 62701"{{field}} }"""), "+15555550123");
        var lead = ToolArguments.CaptureLead(Args($$"""{ "name": "Pat"{{field}} }"""));

        Assert.Null(booking.Error);
        Assert.Equal((consent, consent), (booking.Value!.TextConfirmation, lead.Value!.TextConfirmation));
    }

    // --- call-flow-fixes task 1.1: words instead of a phone number (design F2) ---

    [Theory]
    [InlineData("the number which I call now")] // run 2, call 1 again
    [InlineData("this number")] // run 2, call 3
    [InlineData("same one as I'm calling from")]
    public void Words_instead_of_a_phone_number_use_the_caller_id(string words)
    {
        var booking = ToolArguments.BookAppointment(Args($$"""{ "slotId": "slot_1", "name": "Pat", "address": "1 Main St 62701", "phone": "{{words}}" }"""), "+14023586295");

        Assert.Null(booking.Error);
        Assert.Equal(("+14023586295", true), (booking.Value!.Phone, booking.Value.PhoneFromCallerId));
        Assert.Null(ToolArguments.CaptureLead(Args($$"""{ "name": "Pat", "phone": "{{words}}" }""")).Value!.Phone);
    }

    [Fact]
    public void Words_without_a_caller_id_ask_for_a_callback_number()
    {
        var error = ToolArguments.BookAppointment(Args("""{ "slotId": "slot_1", "name": "Pat", "address": "1 Main St 62701", "phone": "this number" }"""), callerNumber: null).Error!;

        Assert.Contains("there is no caller ID: ask for a callback number", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Wrong_digits_are_still_refused()
    {
        var error = ToolArguments.BookAppointment(Args("""{ "slotId": "slot_1", "name": "Pat", "address": "1 Main St 62701", "phone": "402 358" }"""), "+14023586295").Error!;

        Assert.Contains("that is not a valid phone number: ask for the callback number again", error, StringComparison.Ordinal);
        Assert.Equal("402 358", ToolArguments.CaptureLead(Args("""{ "name": "Pat", "phone": "402 358" }""")).Value!.Phone);
    }

    // --- call-flow-fixes task 2.3, spec "Callback next" ---

    [Theory]
    [InlineData(DispatchAi.Domain.Workflows.BookingPolicy.CaptureLead)]
    [InlineData(DispatchAi.Domain.Workflows.BookingPolicy.Handoff)]
    public void A_callback_next_step_asks_about_a_text_before_capture_lead(DispatchAi.Domain.Workflows.BookingPolicy next)
    {
        var say = DispatchAi.Api.Webhooks.Tools.IntakeUpdateTool.NextSteps(next);

        Assert.Contains("Take their name and callback number, ask whether they would like a text confirmation, then call capture_lead once", say, StringComparison.Ordinal);
    }
}
