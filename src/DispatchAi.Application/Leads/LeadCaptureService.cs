using DispatchAi.Application.Common;
using DispatchAi.Domain.Intake;
using DispatchAi.Domain.Validation;
using DispatchAi.Domain.Workflows;

namespace DispatchAi.Application.Leads;

/// <summary>A stored lead (lead-capture spec): who to call back, about what, and how urgently.</summary>
/// <param name="Phone">E.164; null only for a life-safety lead from a call with no caller ID.</param>
/// <param name="PhoneFromCallerId">True when the number came from the call metadata rather than the caller.</param>
/// <param name="Urgency">From the intake engine; null if the problem was never identified.</param>
public sealed record Lead(
    string Id,
    string? Name,
    string? Phone,
    bool PhoneFromCallerId,
    string? ServiceAddress,
    string? Description,
    string? Trade,
    string? CategoryId,
    UrgencyLevel? Urgency,
    IReadOnlyList<string> SafetyFlags,
    ServiceSummary Summary,
    string? ConversationId,
    DateTimeOffset CreatedAtUtc);

/// <summary>A tenant's customer, identified by normalised phone number within that tenant (AP5).</summary>
public sealed record Customer(string Phone, string? Name, DateTimeOffset FirstSeenUtc, DateTimeOffset LastSeenUtc);

/// <summary>The current tenant's leads and customers (AP5, AP8).</summary>
public interface ILeadStore
{
    /// <summary>Stores the lead and creates or updates the customer with its phone number, in one transaction.</summary>
    Task SaveAsync(Lead lead, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces a stored lead with the same id (one callback request per call, call-flow-fixes design F1), and updates
    /// the customer in the same transaction. Fails if the lead does not exist: it never creates one.
    /// </summary>
    Task ReplaceAsync(Lead lead, CancellationToken cancellationToken = default);

    Task<Lead?> GetAsync(string leadId, CancellationToken cancellationToken = default);

    Task<Customer?> GetCustomerAsync(string phone, CancellationToken cancellationToken = default);
}

/// <summary>
/// The <c>capture_lead</c> tool arguments, untrusted. There is deliberately no urgency: it always comes from the
/// intake engine (lead-capture spec).
/// </summary>
/// <param name="CallerNumber">From the call metadata (trusted), used when the caller gives no number.</param>
public sealed record LeadRequest(
    string? Name,
    string? Phone,
    string? ServiceAddress,
    string? Description,
    string? CallerNumber,
    string? ConversationId);

public abstract record LeadCaptureResult;

/// <param name="ConfirmPhone">The caller ID was used: the assistant should confirm it is the best callback number.</param>
public sealed record LeadCaptured(Lead Lead, bool ConfirmPhone) : LeadCaptureResult;

/// <summary>No usable callback number: ask the caller for one. Nothing was stored.</summary>
public sealed record LeadPhoneNeeded(string? Rejected) : LeadCaptureResult;

/// <summary>The category's lead requirements are not met. Nothing was stored.</summary>
/// <param name="Missing">Contact fields ("name", "address") or question ids still needed.</param>
public sealed record LeadMissingFields(IReadOnlyList<string> Missing) : LeadCaptureResult;

public sealed class LeadCaptureService(ILeadStore store, TimeProvider time)
{
    /// <param name="intake">The call's intake session.</param>
    /// <param name="definition">The tenant's effective definition for the session's trade and version, if identified.</param>
    /// <param name="takeWhatIsKnown">
    /// Store the lead without asking for anything more, as for a life-safety lead: used before a transfer to a person
    /// (live-transfer design X3), so a transfer nobody answers still leaves a callback.
    /// </param>
    /// <param name="existingLeadId">
    /// The call's callback request, if it has one: it is updated instead of a second one being stored (call-flow-fixes
    /// design F1). A value given now replaces the stored one; one not given is kept.
    /// </param>
    public async Task<LeadCaptureResult> CaptureAsync(
        LeadRequest request, IntakeState intake, TradeDefinition? definition, CancellationToken cancellationToken = default,
        bool takeWhatIsKnown = false, string? existingLeadId = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(intake);

        var existing = existingLeadId is null ? null : await store.GetAsync(existingLeadId, cancellationToken);
        var name = PlainText.Clean(request.Name, PlainText.NameMaxLength) ?? existing?.Name;
        var address = PlainText.Clean(request.ServiceAddress, PlainText.AddressMaxLength) ?? existing?.ServiceAddress;
        var description = PlainText.Clean(request.Description, PlainText.DescriptionMaxLength) ?? existing?.Description;

        var givenPhone = PhoneNumberNormalizer.ToE164(request.Phone);
        var callerId = PhoneNumberNormalizer.ToE164(request.CallerNumber);
        if (request.Phone is { Length: > 0 } && givenPhone is null && !intake.IsEscalated && !takeWhatIsKnown)
        {
            return new LeadPhoneNeeded(Rejected: request.Phone);
        }

        // A number the caller gave earlier in the call beats the caller ID; a number given now beats both.
        var keptPhone = existing is { PhoneFromCallerId: false } ? existing.Phone : null;
        var phone = givenPhone ?? keptPhone ?? callerId;
        var category = definition?.Categories.FirstOrDefault(c => c.Id == intake.CategoryId);

        // A life-safety lead never makes the caller answer more questions (call-safety spec): it takes whatever is
        // known, and is stored even without a number so the call reaches review.
        if (!intake.IsEscalated && !takeWhatIsKnown)
        {
            if (phone is null)
            {
                return new LeadPhoneNeeded(Rejected: null);
            }

            if (MissingRequirements(category, intake, name, address) is { Count: > 0 } missing)
            {
                return new LeadMissingFields(missing);
            }
        }

        var summary = SummaryBuilder.Build(intake, definition);
        var lead = new Lead(
            existing?.Id ?? Guid.NewGuid().ToString("N"),
            name,
            phone,
            PhoneFromCallerId: givenPhone is null && keptPhone is null && phone is not null,
            address,
            description,
            summary.Trade,
            summary.CategoryId,
            intake.IsEscalated ? UrgencyLevel.Urgent : summary.Urgency,
            summary.SafetyFlags,
            summary,
            request.ConversationId,
            existing?.CreatedAtUtc ?? time.GetUtcNow());

        if (existing is null)
        {
            await store.SaveAsync(lead, cancellationToken);
        }
        else
        {
            await store.ReplaceAsync(lead, cancellationToken);
        }

        return new LeadCaptured(lead, ConfirmPhone: lead.PhoneFromCallerId);
    }

    /// <summary>The category's <c>leadRequires</c> that are not satisfied; phone is checked separately.</summary>
    private static List<string> MissingRequirements(CategoryDefinition? category, IntakeState intake, string? name, string? address)
    {
        var required = category?.LeadRequires ?? ["name", "phone"];
        return
        [
            .. required.Where(field => field switch
            {
                "phone" => false,
                "name" => name is null,
                "address" => address is null,
                _ => !intake.Answers.ContainsKey(field),
            }),
        ];
    }
}
