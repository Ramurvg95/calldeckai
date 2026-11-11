using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using DispatchAi.Application.Conversations;
using DispatchAi.Application.Intake;
using DispatchAi.Application.Leads;
using DispatchAi.Application.Profiles;
using DispatchAi.Application.Scheduling;
using DispatchAi.Application.Telephony;
using DispatchAi.Application.Workflows;
using DispatchAi.Domain.Intake;
using DispatchAi.Domain.Profiles;
using DispatchAi.Domain.Safety;
using DispatchAi.Domain.Scheduling;
using DispatchAi.Domain.Workflows;
using DispatchAi.Infrastructure.Telephony.Vapi;

namespace DispatchAi.Api.Webhooks.Tools;

/// <summary>What the booking and lead tools need to know about the current call, read fresh for every tool call.</summary>
/// <param name="Definition">The tenant's effective definition for the session's trade, at the session's version.</param>
public sealed record CallFacts(BusinessProfile? Profile, IntakeState Intake, TradeDefinition? Definition)
{
    public CategoryDefinition? Category => Definition?.Categories.FirstOrDefault(c => c.Id == Intake.CategoryId);
}

/// <summary>Reads <see cref="CallFacts"/>, and links appointments and leads to the call's conversation.</summary>
public sealed class CallFactsReader(
    BusinessProfileService profiles, IntakeSessionService sessions, TradeConfigurationService tradeConfigurations, IConversationStore conversations)
{
    public async Task<CallFacts> ReadAsync(string conversationId, CancellationToken cancellationToken)
    {
        var intake = await sessions.GetAsync(conversationId, cancellationToken);
        var profile = await profiles.GetAsync(cancellationToken);
        var definition = intake.Trade is { } trade
            ? await tradeConfigurations.GetEffectiveDefinitionAsync(trade, intake.DefinitionVersion, cancellationToken)
            : null;
        return new CallFacts(profile, intake, definition);
    }

    /// <summary>Re-reads the conversation and saves the link, keeping its transcript and every other field.</summary>
    public async Task LinkAsync(string conversationId, Func<Conversation, Conversation> link, CancellationToken cancellationToken)
    {
        if (await conversations.GetAsync(conversationId, cancellationToken) is { } conversation)
        {
            await conversations.SaveAsync(link(conversation), transcript: null, cancellationToken);
        }
    }

    public Task<Conversation?> GetConversationAsync(string conversationId, CancellationToken cancellationToken) =>
        conversations.GetAsync(conversationId, cancellationToken);
}

/// <summary>The compact JSON results the booking and lead tools share (design D9).</summary>
public static class CallReplies
{
    public const string NotSetUp = "This business is not set up for bookings. Apologise and offer a callback with capture_lead.";

    /// <summary>The next steps after times are offered (call-flow-fixes F5), including the text question.</summary>
    public const string BookingSteps =
        "When the caller picks a time: get their name, the service address with its postal code and the callback number; "
        + "ask whether they would like a text confirmation; then call book_appointment once with the slotId.";

    public const string NoTimesSteps = "There are no free times for this request. Say so, and offer to check another day, or a callback with capture_lead.";

    /// <summary>An opaque slot id: the slot's start, so no server state is needed between the two tools.</summary>
    public static string SlotId(Slot slot) => "slot_" + slot.StartUtc.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

    public static DateTimeOffset? SlotStart(string slotId) =>
        slotId.StartsWith("slot_", StringComparison.Ordinal) && long.TryParse(slotId.AsSpan(5), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            && seconds is > 0 and < 32_503_680_000 // before year 3000
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : null;

    public static JsonArray Slots(IEnumerable<Slot> slots) =>
        new([.. slots.Select(s => (JsonNode)new JsonObject { ["slotId"] = SlotId(s), ["time"] = s.Spoken })]);

    /// <summary>
    /// A refusal as the next step to take. A safety refusal is the escalation script itself (call-safety spec,
    /// "Booking is blocked for escalated calls").
    /// </summary>
    public static string Refusal(BookingRefusal refusal) => (refusal switch
    {
        RefusedForSafety safety => new JsonObject { ["action"] = "safety", ["script"] = safety.Script, ["endCall"] = true },
        RefusedProblemNotIdentified => new JsonObject { ["action"] = "refused", ["reason"] = "Call intake_update with the caller's problem first." },
        RefusedIntakeIncomplete incomplete => new JsonObject
        {
            ["action"] = "ask",
            ["questionId"] = incomplete.NextQuestion.Id,
            ["text"] = incomplete.NextQuestion.Text,
            ["reason"] = "Intake is not complete: ask this, then submit the answer with intake_update.",
        },
        RefusedNotBookable notBookable => new JsonObject
        {
            ["action"] = JsonNamingPolicy.SnakeCaseLower.ConvertName(notBookable.NextAction.ToString()),
            ["reason"] = "This problem is not booked directly: take a callback request with capture_lead.",
        },
        RefusedOutsideServiceArea outside => new JsonObject
        {
            ["action"] = "refused",
            ["reason"] = $"Postal code {outside.PostalCode} is outside the service area. Say so politely; offer to take a message.",
        },
        RefusedPostalCodeMissing => new JsonObject { ["action"] = "refused", ["reason"] = "Ask for the service address with its postal code." },
        _ => throw new InvalidOperationException($"Unknown refusal {refusal.GetType().Name}."),
    }).ToJsonString();
}

/// <summary><c>check_availability</c> (design D9, task 7.4): up to three free times, or why none can be offered.</summary>
public sealed class CheckAvailabilityTool(CallFactsReader facts, AppointmentBookingService bookings, SafetyRuleSet safetyRules) : IVapiTool
{
    public string Name => VapiAssistantBuilder.CheckAvailability;

    public string Fallback => "The calendar is not responding. Apologise and offer to take a callback request with capture_lead.";

    public async Task<ToolOutcome> ExecuteAsync(JsonElement arguments, ToolCallContext context, CancellationToken cancellationToken)
    {
        var parsed = ToolArguments.CheckAvailability(arguments);
        if (parsed.Value is not { } request)
        {
            return ToolOutcome.Fail(parsed.Error!);
        }

        var call = await facts.ReadAsync(context.Conversation.Id, cancellationToken);
        if (call.Profile is null)
        {
            return ToolOutcome.Fail(CallReplies.NotSetUp);
        }

        var check = await bookings.CheckAvailabilityAsync(
            call.Profile, SchedulingSettings.Default, call.Intake, call.Category, safetyRules, request.Day, cancellationToken);
        return ToolOutcome.Ok(check switch
        {
            AvailabilityRefused refused => CallReplies.Refusal(refused.Reason),
            AvailabilityOffered offered => new JsonObject
            {
                ["action"] = "slots",
                ["status"] = JsonNamingPolicy.SnakeCaseLower.ConvertName(offered.Availability.Status.ToString()),
                ["slots"] = CallReplies.Slots(offered.Availability.Slots),
                ["say"] = offered.Availability.Slots.Count > 0 ? CallReplies.BookingSteps : CallReplies.NoTimesSteps,
            }.ToJsonString(),
            _ => throw new InvalidOperationException("Unknown availability result."),
        });
    }
}

/// <summary><c>book_appointment</c> (design D9, task 7.4). The booking exists only if this returns <c>booked</c>.</summary>
public sealed class BookAppointmentTool(
    CallFactsReader facts,
    AppointmentBookingService bookings,
    IScheduleStore schedule,
    BusinessProfileService profiles,
    IntakeSessionService sessions,
    TradeConfigurationService tradeConfigurations,
    TradeDefinitionRegistry definitions,
    SafetyRuleSet safetyRules,
    CallAlertTrigger alerts)
    : IVapiTool
{
    public string Name => VapiAssistantBuilder.BookAppointment;

    public string Fallback => "The booking could not be confirmed. Do not say it is booked. Apologise and offer a callback with capture_lead.";

    public bool ChangesState => true;

    public async Task<ToolOutcome> ExecuteAsync(JsonElement arguments, ToolCallContext context, CancellationToken cancellationToken)
    {
        var parsed = ToolArguments.BookAppointment(arguments, context.CallerNumber);
        if (parsed.Value is not { } booking)
        {
            return ToolOutcome.Fail(parsed.Error!);
        }

        if (CallReplies.SlotStart(booking.SlotId) is not { } start)
        {
            return ToolOutcome.Fail("Invalid arguments: 'slotId' is not one check_availability returned. Call check_availability again.");
        }

        var conversationId = context.Conversation.Id;

        // One booking per call (found on a real test call: the model booked again to "confirm" the phone number).
        // A repeat of the same tool call is already answered by the dispatcher; this catches a new call id.
        if ((await facts.GetConversationAsync(conversationId, cancellationToken))?.AppointmentId is { } existingId)
        {
            return ToolOutcome.Ok(await AlreadyBookedAsync(existingId, cancellationToken));
        }

        if (booking.Answers.Count > 0)
        {
            // Booking answers go through the intake engine first: recorded with the session, and screened for safety.
            var current = await sessions.GetAsync(conversationId, cancellationToken);
            var offered = current.Trade is { } trade && await tradeConfigurations.GetEffectiveDefinitionAsync(trade, current.DefinitionVersion, cancellationToken) is { } definition
                ? new List<TradeDefinition> { definition }
                : [];
            var update = new IntakeUpdate(null, booking.Answers);
            await sessions.UpdateAsync(conversationId, state => IntakeEngine.Apply(new IntakeOfferings(offered, [.. definitions.Latest]), safetyRules, state, update), cancellationToken);
        }

        var call = await facts.ReadAsync(conversationId, cancellationToken);
        if (call.Profile is null)
        {
            return ToolOutcome.Fail(CallReplies.NotSetUp);
        }

        var result = await bookings.BookForIntakeAsync(
            call.Profile, SchedulingSettings.Default, call.Intake, call.Category, safetyRules,
            new BookingDetails(start, booking.Name, booking.Phone, booking.Address, conversationId,
                call.Category?.Label, SummaryBuilder.Build(call.Intake, call.Definition).TechnicianSummary), cancellationToken);

        switch (result)
        {
            case BookingConfirmed confirmed:
                await facts.LinkAsync(conversationId, c => c with
                {
                    AppointmentId = confirmed.Appointment.Id,
                    BookingTextConsent = booking.TextConfirmation,
                    CallerName = confirmed.Appointment.CustomerName,
                }, cancellationToken);
                await alerts.NotifyAsync(conversationId, context.CallerNumber, cancellationToken); // an urgent booking, the caller's text
                return ToolOutcome.Ok(new JsonObject
                {
                    ["action"] = "booked",
                    ["time"] = confirmed.SpokenTime,
                    ["confirmPhone"] = booking.PhoneFromCallerId,
                    ["say"] = "Confirm the day and time. Promise nothing about price or the exact arrival time.",
                }.ToJsonString());

            case BookingSlotTaken taken:
                return ToolOutcome.Ok(new JsonObject { ["action"] = "slot_taken", ["alternatives"] = CallReplies.Slots(taken.Alternatives) }.ToJsonString());

            case BookingTimeUnavailable unavailable:
                return ToolOutcome.Ok(new JsonObject { ["action"] = "time_unavailable", ["alternatives"] = CallReplies.Slots(unavailable.Alternatives) }.ToJsonString());

            case BookingRefused refused:
                return ToolOutcome.Ok(CallReplies.Refusal(refused.Reason));

            default:
                throw new InvalidOperationException("Unknown booking result.");
        }
    }

    private async Task<string> AlreadyBookedAsync(string appointmentId, CancellationToken cancellationToken)
    {
        var appointment = await schedule.GetAppointmentAsync(appointmentId, cancellationToken);
        var zone = (await profiles.GetAsync(cancellationToken))?.TimeZone is { } id ? TimeZoneInfo.FindSystemTimeZoneById(id) : TimeZoneInfo.Utc;
        return new JsonObject
        {
            ["action"] = "already_booked",
            ["time"] = appointment is null ? null : SlotCalculator.Spoken(TimeZoneInfo.ConvertTime(appointment.StartUtc, zone)),
            ["say"] = BookAppointmentReplies.AlreadyBookedSay,
        }.ToJsonString();
    }
}

public static class BookAppointmentReplies
{
    public const string AlreadyBookedSay = "This call already has a booking. Do not book again: confirm this time, and tell the caller the team will contact them about any change.";
}

/// <summary><c>capture_lead</c> (design D9, task 7.4): a callback request. No time is ever promised.</summary>
public sealed class CaptureLeadTool(CallFactsReader facts, LeadCaptureService leads, SafetyRuleSet safetyRules, CallAlertTrigger alerts) : IVapiTool
{
    public string Name => VapiAssistantBuilder.CaptureLead;

    public string Fallback => "The callback request could not be saved. Apologise and ask the caller to call back later.";

    public bool ChangesState => true;

    public async Task<ToolOutcome> ExecuteAsync(JsonElement arguments, ToolCallContext context, CancellationToken cancellationToken)
    {
        var request = ToolArguments.CaptureLead(arguments).Value!;
        var conversationId = context.Conversation.Id;
        var call = await facts.ReadAsync(conversationId, cancellationToken);

        var existingLeadId = (await facts.GetConversationAsync(conversationId, cancellationToken))?.LeadId;

        // An escalated call already has its life-safety lead: repeat the script rather than add a second lead.
        if (call.Intake.EscalatedRuleId is { } ruleId && existingLeadId is not null)
        {
            var rule = safetyRules.Rules.Single(r => r.Id == ruleId);
            return ToolOutcome.Ok(CallReplies.Refusal(new RefusedForSafety(rule.Id, safetyRules.Scripts[rule.ScriptId])));
        }

        // One callback request per call: a second call (the caller spoke in pieces, found on real calls) updates it.
        var result = await leads.CaptureAsync(
            new LeadRequest(request.Name, request.Phone, request.Address, null, context.CallerNumber, conversationId), call.Intake, call.Definition, cancellationToken,
            existingLeadId: existingLeadId);
        switch (result)
        {
            case LeadCaptured captured:
                // A yes given earlier in the call stands when a later piece of the request does not repeat it.
                await facts.LinkAsync(conversationId, c => c with
                {
                    LeadId = captured.Lead.Id,
                    CallbackTextConsent = c.CallbackTextConsent || request.TextConfirmation,
                    CallerName = captured.Lead.Name ?? c.CallerName,
                }, cancellationToken);
                await alerts.NotifyAsync(conversationId, context.CallerNumber, cancellationToken); // an urgent callback request, the caller's text
                return ToolOutcome.Ok(new JsonObject
                {
                    ["action"] = "lead_captured",
                    ["confirmPhone"] = captured.ConfirmPhone,
                    ["say"] = "Say the team will call back. Never promise when.",
                }.ToJsonString());

            case LeadPhoneNeeded:
                return ToolOutcome.Ok(new JsonObject { ["action"] = "missing", ["fields"] = new JsonArray("phone"), ["say"] = "Ask for a callback number." }.ToJsonString());

            case LeadMissingFields missing:
                return ToolOutcome.Ok(new JsonObject { ["action"] = "missing", ["fields"] = new JsonArray([.. missing.Missing.Select(f => (JsonNode)f)]) }.ToJsonString());

            default:
                throw new InvalidOperationException("Unknown lead result.");
        }
    }
}

/// <summary>
/// The lead flagged <c>life_safety</c> on escalation (call-safety spec, "Lead from caller ID"): from the caller ID and
/// what is already known, asking nothing more. Created once per call, also when escalating deliveries arrive
/// concurrently: the call is claimed in the tool-result store (AP13) under <see cref="Key"/>. It becomes the call's
/// linked lead even if a callback request was taken earlier.
/// </summary>
public sealed class LifeSafetyLeads(CallFactsReader facts, LeadCaptureService leads, IToolResultStore claims)
{
    public static string Key(string conversationId) => "life-safety:" + conversationId;

    public async Task EnsureAsync(ToolCallContext context, CancellationToken cancellationToken)
    {
        var conversationId = context.Conversation.Id;
        var call = await facts.ReadAsync(conversationId, cancellationToken);
        if (!call.Intake.IsEscalated || !await claims.TryClaimAsync(Key(conversationId), "life_safety_lead", cancellationToken))
        {
            return; // not escalated, or this call's lead exists or is being created
        }

        try
        {
            if (await leads.CaptureAsync(new LeadRequest(null, null, null, null, context.CallerNumber, conversationId), call.Intake, call.Definition, cancellationToken)
                is LeadCaptured captured)
            {
                await facts.LinkAsync(conversationId, c => c with { LeadId = captured.Lead.Id }, cancellationToken);
                await claims.CompleteAsync(Key(conversationId), new StoredToolOutcome(false, captured.Lead.Id), cancellationToken);
                return;
            }
        }
        catch
        {
            // Let a later turn try again; a failed release must not hide the original error.
            using var release = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            await claims.ReleaseAsync(Key(conversationId), release.Token).ContinueWith(_ => { }, TaskScheduler.Default);
            throw;
        }
    }
}
