namespace DispatchAi.Domain.Workflows;

/// <summary>
/// A tenant's customisation of one platform trade definition (<c>TRADECFG#{trade}</c>, design D15). Everything is
/// optional; an absent field leaves the platform definition unchanged. Serviced postal codes live on the profile.
/// </summary>
/// <param name="EnabledCategories">Categories the tenant offers; null means all of them.</param>
/// <param name="BookingPolicyOverrides">Per category: offer booking, capture a lead only, or hand off for a callback.</param>
/// <param name="DisabledQuestions">Optional, non-safety questions the tenant does not want asked.</param>
/// <param name="ExtraBookingQuestions">Up to three questions asked before booking, for example a gate code.</param>
public sealed record TenantTradeConfiguration(
    string Trade,
    IReadOnlyList<string>? EnabledCategories = null,
    IReadOnlyDictionary<string, BookingPolicy>? BookingPolicyOverrides = null,
    IReadOnlyList<string>? DisabledQuestions = null,
    IReadOnlyList<ExtraBookingQuestion>? ExtraBookingQuestions = null);

/// <param name="Id">Must start with <c>extra_</c>, so it can never clash with a question the platform adds later.</param>
/// <param name="Type">Text or boolean only.</param>
public sealed record ExtraBookingQuestion(string Id, string Text, AnswerType Type, bool Required);
