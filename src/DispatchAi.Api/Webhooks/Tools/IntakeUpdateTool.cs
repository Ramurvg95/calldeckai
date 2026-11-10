using System.Text.Json;
using System.Text.Json.Nodes;
using DispatchAi.Application.Intake;
using DispatchAi.Application.Profiles;
using DispatchAi.Application.Workflows;
using DispatchAi.Domain.Intake;
using DispatchAi.Domain.Safety;
using DispatchAi.Domain.Workflows;
using DispatchAi.Infrastructure.Telephony.Vapi;
using Microsoft.Extensions.Options;

namespace DispatchAi.Api.Webhooks.Tools;

/// <summary>
/// <c>intake_update</c> (design D9, task 7.3): one intake turn through the engine and the call's session, answered
/// with exactly one next step as compact JSON.
/// </summary>
/// <remarks>
/// Safety escalation does not depend on storage (call-safety spec): the caller's words are screened first by the
/// pure engine, and if that escalates, the stored update and the life-safety lead get only a short best-effort slice
/// of the time budget. The script is returned whatever happens to storage.
/// </remarks>
public sealed class IntakeUpdateTool(
    IntakeSessionService sessions,
    BusinessProfileService profiles,
    TradeConfigurationService tradeConfigurations,
    TradeDefinitionRegistry definitions,
    SafetyRuleSet safetyRules,
    LifeSafetyLeads lifeSafetyLeads,
    CallAlertTrigger alerts,
    IOptions<VapiWebhookOptions> options,
    ILogger<IntakeUpdateTool> logger)
    : IVapiTool
{
    public string Name => VapiAssistantBuilder.IntakeUpdate;

    public string Fallback =>
        "The intake system is not responding. Apologise. If the caller has described any danger, say: \"If anyone is in "
        + "danger, leave the building and call 911 from outside.\" Otherwise offer to take a callback request with capture_lead.";

    /// <summary>Storage is down before the turn could be loaded: still escalate if the caller's words call for it.</summary>
    public ToolOutcome? WithoutStorage(JsonElement arguments) =>
        ToolArguments.IntakeUpdate(arguments).Value is { } update
        && IntakeEngine.Apply(new IntakeOfferings([], [.. definitions.Latest]), safetyRules, IntakeState.Empty, update).Result is SafetyEscalationResult escalation
            ? ToolOutcome.Ok(Format(escalation))
            : null;

    public async Task<ToolOutcome> ExecuteAsync(JsonElement arguments, ToolCallContext context, CancellationToken cancellationToken)
    {
        var parsed = ToolArguments.IntakeUpdate(arguments);
        if (parsed.Value is not { } update)
        {
            return ToolOutcome.Fail(parsed.Error!);
        }

        // Pure: no storage, no tenant configuration. Only safety screening matters in this first pass.
        var (_, screened) = IntakeEngine.Apply(new IntakeOfferings([], [.. definitions.Latest]), safetyRules, IntakeState.Empty, update);
        if (screened is SafetyEscalationResult escalation)
        {
            using var slice = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            slice.CancelAfter(TimeSpan.FromMilliseconds(Math.Max(1, options.Value.ToolBudgetMilliseconds / 2)));
            try
            {
                var (state, stored) = await ApplyAsync(context, update, slice.Token);
                await lifeSafetyLeads.EnsureAsync(context, slice.Token);
                await alerts.NotifyAsync(context.Conversation.Id, context.CallerNumber, slice.Token);
                return ToolOutcome.Ok(stored is SafetyEscalationResult ? Format(stored, state) : Format(escalation));
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(
                    "Safety escalation {RuleId} on call {CallId} returned without saving the session or its life-safety lead ({ExceptionType}).",
                    escalation.RuleId, context.Conversation.ProviderCallId, exception.GetType().Name);
                return ToolOutcome.Ok(Format(escalation));
            }
        }

        var (next, result) = await ApplyAsync(context, update, cancellationToken);
        if (result is SafetyEscalationResult answered)
        {
            // Escalated by an answer: the session is saved; the lead must not delay the script either.
            using var slice = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            slice.CancelAfter(TimeSpan.FromMilliseconds(Math.Max(1, options.Value.ToolBudgetMilliseconds / 2)));
            try
            {
                await lifeSafetyLeads.EnsureAsync(context, slice.Token);
                await alerts.NotifyAsync(context.Conversation.Id, context.CallerNumber, slice.Token);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(
                    "Safety escalation {RuleId} on call {CallId} returned without its life-safety lead ({ExceptionType}).",
                    answered.RuleId, context.Conversation.ProviderCallId, exception.GetType().Name);
            }
        }

        return ToolOutcome.Ok(Format(result, next));
    }

    private async Task<(IntakeState State, IntakeResult Result)> ApplyAsync(ToolCallContext context, IntakeUpdate update, CancellationToken cancellationToken)
    {
        var conversationId = context.Conversation.Id;
        var current = await sessions.GetAsync(conversationId, cancellationToken);
        var offerings = await OfferingsAsync(current, cancellationToken);
        // Safety screening below still sees every submitted answer; only recording is limited to grounded ones.
        var (grounded, ungrounded) = AnswerGrounding.Check(update, offerings);
        if (ungrounded.Count > 0)
        {
            logger.LogInformation(
                "intake_update on call {CallId}: answers for {QuestionIds} rejected as not in the caller's words.",
                context.Conversation.ProviderCallId, string.Join(",", ungrounded.Select(r => r.QuestionId)));
        }

        return await sessions.UpdateAsync(conversationId, state =>
        {
            var (next, result) = IntakeEngine.Apply(offerings, safetyRules, state, grounded);
            return (next, ungrounded.Count == 0 || result is SafetyEscalationResult ? result : result with { Rejected = [.. result.Rejected, .. ungrounded] });
        }, cancellationToken);
    }

    /// <summary>The tenant's enabled trades; the session's own trade at the definition version it started with.</summary>
    private async Task<IntakeOfferings> OfferingsAsync(IntakeState current, CancellationToken cancellationToken)
    {
        var offered = new List<TradeDefinition>();
        foreach (var trade in (await profiles.GetAsync(cancellationToken))?.EnabledTrades ?? [])
        {
            var version = trade == current.Trade ? current.DefinitionVersion : null;
            if (await tradeConfigurations.GetEffectiveDefinitionAsync(trade, version, cancellationToken) is { } definition)
            {
                offered.Add(definition);
            }
        }

        return new IntakeOfferings(offered, [.. definitions.Latest]);
    }

    /// <summary>
    /// The D9 result: a flat string of compact JSON with exactly one <c>action</c>. <c>ask</c> and <c>complete</c> also
    /// name the session's category.
    /// </summary>
    public static string Format(IntakeResult result, IntakeState? state = null)
    {
        var json = result switch
        {
            AskResult ask => new JsonObject
            {
                ["action"] = "ask",
                ["category"] = state?.CategoryId,
                ["questionId"] = ask.Question.Id,
                ["text"] = ask.Question.Text,
                ["answerType"] = Snake(ask.Question.Type.ToString()),
                ["options"] = ask.Question.Type == AnswerType.Choice ? new JsonArray([.. ask.Question.Options.Select(o => (JsonNode)o)]) : null,
                ["pending"] = new JsonArray([.. ask.Pending.Take(IntakeEngine.MaxPending).Select(q => (JsonNode)new JsonObject { ["id"] = q.Id, ["text"] = q.Text })]),
                ["say"] = AskGuidance(ask.Question),
            },
            ClarifyResult clarify => new JsonObject
            {
                ["action"] = "clarify",
                ["questionId"] = clarify.Question.Id,
                ["text"] = $"The caller gave two different answers to: \"{clarify.Question.Text}\". Ask which is right.",
            },
            IdentifyProblemResult identify => new JsonObject
            {
                ["action"] = "clarify",
                ["text"] = identify.QuestionText,
                ["candidates"] = new JsonArray([.. identify.Candidates.Select(c => (JsonNode)c.Label)]),
            },
            NotOfferedResult notOffered => new JsonObject { ["action"] = "not_offered", ["service"] = notOffered.CategoryLabel },
            SafetyEscalationResult safety => new JsonObject { ["action"] = "safety", ["script"] = safety.Script, ["endCall"] = true },
            CompleteResult complete => new JsonObject
            {
                ["action"] = "complete",
                ["category"] = state?.CategoryId,
                ["next"] = Snake(complete.Next.ToString()),
                ["urgency"] = Snake(complete.Urgency.ToString()),
                ["say"] = NextSteps(complete.Next),
            },
            _ => throw new InvalidOperationException($"Unknown intake result {result.GetType().Name}."),
        };

        if (result is not SafetyEscalationResult && result.Rejected.Count > 0)
        {
            json["rejected"] = new JsonArray([.. result.Rejected.Select(r => (JsonNode)new JsonObject { ["questionId"] = r.QuestionId, ["reason"] = r.Reason })]);
        }

        // Null fields (options of non-choice questions, an unknown category) are left out.
        foreach (var key in json.Where(p => p.Value is null).Select(p => p.Key).ToList())
        {
            json.Remove(key);
        }

        return json.ToJsonString();
    }

    /// <summary>How to ask and answer this question: the model must not reshape it or fill in an answer itself.</summary>
    /// <summary>
    /// The next steps in the result the assistant acts on (call-flow-fixes F5): run 2 booked once without asking about a
    /// text, although the system prompt says to.
    /// </summary>
    public static string NextSteps(BookingPolicy next) => next switch
    {
        BookingPolicy.OfferBooking => "Call check_availability and offer up to three of the times it returns.",
        _ => "Take their name and callback number, ask whether they would like a text confirmation, then call capture_lead once. Never promise when the team will call.",
    };

    private static string AskGuidance(QuestionDefinition question) => question.Type switch
    {
        AnswerType.Choice => $"Ask this question as written. Submit exactly one of these option ids that matches what the caller said: {string.Join(", ", question.Options)}. If none clearly matches, offer the options.",
        AnswerType.Boolean => "Ask this question as written. Submit true or false, only from the caller's answer.",
        // call-flow-fixes F3: run 2 looped four times confirming a "No gate code".
        _ => "Ask this question as written. Submit the caller's own words; never invent an answer. If they say no, none or nothing, "
            + "that is a complete answer: submit it as they said it, and do not ask them to confirm it.",
    };

    private static string Snake(string pascal) => JsonNamingPolicy.SnakeCaseLower.ConvertName(pascal);
}

/// <summary>
/// Keeps the model from recording answers the caller never gave (found on a real test call: an invented gate code).
/// A free-text answer is recorded only if it shares at least one word (three or more letters, or any number) with the
/// caller's words in the same turn; otherwise it is rejected with a reason that tells the assistant to ask. Choice and
/// yes/no answers are option ids and booleans, so they are not checked this way.
/// Spoken digits are joined first ("1 2 3 4" is 1234), and every negative ("no", "none", "nothing", "nope") counts as
/// the same word, so "No gate code" grounds in a caller's "No." (both found on the second real test call).
/// </summary>
public static partial class AnswerGrounding
{
    public const string Reason = "This is not in what the caller just said. Do not invent answers: ask the caller, and submit their own words.";

    private static readonly HashSet<string> Ignored = new(StringComparer.Ordinal)
    {
        "the", "and", "for", "are", "was", "yes", "yeah", "not", "you", "your", "our", "there", "that", "this", "with", "have", "has", "any", "anything",
    };

    public static (IntakeUpdate Grounded, IReadOnlyList<RejectedAnswer> Rejected) Check(IntakeUpdate update, IntakeOfferings offerings)
    {
        var textQuestions = offerings.Offered.SelectMany(t => t.Categories).SelectMany(c => c.Questions)
            .Where(q => q.Type == AnswerType.Text).Select(q => q.Id).ToHashSet(StringComparer.Ordinal);
        var said = Words(update.Statement);

        var rejected = new List<RejectedAnswer>();
        var kept = new List<SubmittedAnswer>();
        foreach (var answer in update.Answers)
        {
            if (answer.Value is TextValue text && textQuestions.Contains(answer.QuestionId) && !Words(text.Value).Overlaps(said))
            {
                rejected.Add(new RejectedAnswer(answer.QuestionId, Reason));
            }
            else
            {
                kept.Add(answer);
            }
        }

        return (rejected.Count == 0 ? update : update with { Answers = kept }, rejected);
    }

    private static readonly HashSet<string> Negatives = new(StringComparer.Ordinal) { "no", "none", "nothing", "nope", "nah", "na" };

    private static HashSet<string> Words(string? text)
    {
        var joined = DigitGap().Replace(text?.ToLowerInvariant() ?? "", "");
        return
        [
            .. Word().Matches(joined).Select(m => m.Value)
                .Select(w => Negatives.Contains(w) ? "no" : w)
                .Where(w => (w.Length >= 3 || w == "no" || w.All(char.IsAsciiDigit)) && !Ignored.Contains(w)),
        ];
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"[a-z0-9]+")]
    private static partial System.Text.RegularExpressions.Regex Word();

    [System.Text.RegularExpressions.GeneratedRegex(@"(?<=\d)[\s,.-]+(?=\d)")]
    private static partial System.Text.RegularExpressions.Regex DigitGap();
}
