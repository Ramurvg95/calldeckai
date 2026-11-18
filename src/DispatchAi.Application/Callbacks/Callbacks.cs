using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using DispatchAi.Application.Conversations;
using DispatchAi.Application.Notifications;
using DispatchAi.Application.Ordering;
using DispatchAi.Application.Profiles;
using DispatchAi.Domain.Profiles;
using Microsoft.Extensions.Logging;

namespace DispatchAi.Application.Callbacks;

/// <summary>Why the restaurant should call a caller back (kitchen-callbacks).</summary>
public static class CallbackReasons
{
    public const string OrderNotFinished = "order_not_finished";
    public const string PersonNotReached = "person_not_reached";
    public const string ChangeOrder = "change_order";
    public const string CancelOrder = "cancel_order";
    public const string Other = "other";

    /// <summary>The reasons the assistant may give with <c>request_callback</c>.</summary>
    public static readonly IReadOnlySet<string> FromAssistant = new HashSet<string>(StringComparer.Ordinal) { ChangeOrder, CancelOrder, Other };

    public static string Label(string reason) => reason switch
    {
        OrderNotFinished => "Order not finished",
        PersonNotReached => "Asked for a person",
        ChangeOrder => "Change to an order",
        CancelOrder => "Cancel an order",
        _ => "Call back",
    };
}

/// <summary>A caller the restaurant should call back (kitchen-callbacks): one per call and reason.</summary>
public sealed record CallbackTask(
    string Id, string ConversationId, string Reason, string? Note, string? OrderNumber, string? CustomerName, string Phone, DateTimeOffset CreatedAtUtc)
{
    public const string Open = "open";
    public const string Done = "done";

    public string Status { get; init; } = Open;

    public long Version { get; init; } = 1;

    public DateTimeOffset? DoneAtUtc { get; init; }

    public string? DoneBy { get; init; }

    /// <summary>One id per call and reason, so a repeated end-of-call report or tool call creates it once.</summary>
    public static string IdFor(string conversationId, string reason) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(conversationId + "|" + reason)))[..20];
}

public interface ICallbackStore
{
    /// <summary>False when a task with this id exists already.</summary>
    Task<bool> CreateAsync(CallbackTask task, CancellationToken cancellationToken = default);

    Task<CallbackTask?> GetAsync(string id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CallbackTask>> ListAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default);

    /// <summary>Null when it changed since <paramref name="expectedVersion"/> or does not exist.</summary>
    Task<CallbackTask?> UpdateAsync(CallbackTask task, long expectedVersion, CancellationToken cancellationToken = default);
}

public abstract record CallbackChange
{
    public sealed record Changed(CallbackTask Task) : CallbackChange;

    public sealed record AlreadyDone(CallbackTask Task) : CallbackChange;

    public sealed record NotFound : CallbackChange;
}

/// <summary>The restaurant's callback tasks: created at the end of a call or by the assistant, listed by day, marked done.</summary>
public sealed class CallbackService(
    ICallbackStore store, IBusinessProfileStore profiles, IOrderSessionStore sessions, NotificationSettings settings, TimeProvider time,
    ILogger<CallbackService> logger, IEmailSender? email = null)
{
    public const int NoteMax = 200;

    /// <summary>Creates the task once; a new task is emailed to the restaurant's alert inbox. Null for no number or no restaurant.</summary>
    public async Task<CallbackTask?> CreateAsync(
        Conversation conversation, string reason, string? note, string? orderNumber, string? name, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        if (await profiles.GetAsync(cancellationToken) is not { BusinessType: BusinessType.Restaurant } profile
            || Common.PhoneNumberNormalizer.ToE164(conversation.CallerNumber) is not { } phone)
        {
            return null;
        }

        var task = new CallbackTask(
            CallbackTask.IdFor(conversation.Id, reason), conversation.Id, reason, Clip(note), Clip(orderNumber, 20),
            RestaurantCustomerName.Clean(name ?? conversation.CallerName), phone, time.GetUtcNow());
        if (!await store.CreateAsync(task, cancellationToken))
        {
            return await store.GetAsync(task.Id, cancellationToken);
        }

        // Ids only: no name, number or note in logs.
        logger.LogInformation("Callback {CallbackId} ({Reason}) created for call {CallId}.", task.Id, reason, conversation.Id);
        await EmailAsync(profile, task, cancellationToken);
        return task;
    }

    /// <summary>
    /// At the end of a restaurant call (kitchen-callbacks): items taken but no order placed, or a person asked for and not
    /// reached without an order, become tasks.
    /// </summary>
    public async Task AfterCallAsync(Conversation conversation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        if (conversation.OrderId is not null || conversation.BusinessType != BusinessType.Restaurant)
        {
            return;
        }

        var lines = (await sessions.GetAsync(conversation.Id, cancellationToken))?.Session.Lines ?? [];
        if (lines.Count > 0)
        {
            var items = string.Join(", ", lines.Select(l => $"{l.Quantity} × {l.ItemName}" + (l.Choices.Count > 0 ? $" ({string.Join(", ", l.Choices.Select(c => c.OptionName))})" : "")));
            await CreateAsync(conversation, CallbackReasons.OrderNotFinished, "Not placed: " + items, null, null, cancellationToken);
        }

        if (conversation.Transfer is { } transfer && transfer.Status is TransferStatus.Refused or TransferStatus.Failed or TransferStatus.NotAnswered)
        {
            await CreateAsync(conversation, CallbackReasons.PersonNotReached, "Asked to speak to a person; nobody could take the call.", null, null, cancellationToken);
        }
    }

    /// <param name="date">A local date; today in the restaurant's time zone when null.</param>
    /// <returns>Open tasks first, newest first; null for a business that is not a restaurant.</returns>
    public async Task<IReadOnlyList<CallbackTask>?> DayAsync(DateOnly? date, CancellationToken cancellationToken = default)
    {
        if (await profiles.GetAsync(cancellationToken) is not { BusinessType: BusinessType.Restaurant } profile)
        {
            return null;
        }

        var zone = TimeZoneInfo.FindSystemTimeZoneById(profile.TimeZone);
        var day = date ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), zone).DateTime);
        var list = await store.ListAsync(Start(day, zone), Start(day.AddDays(1), zone), cancellationToken);
        return [.. list.OrderBy(t => t.Status == CallbackTask.Open ? 0 : 1).ThenByDescending(t => t.CreatedAtUtc)];
    }

    public async Task<CallbackChange> DoneAsync(string id, long version, string userId, CancellationToken cancellationToken = default)
    {
        if (await profiles.GetAsync(cancellationToken) is not { BusinessType: BusinessType.Restaurant } || await store.GetAsync(id, cancellationToken) is not { } task)
        {
            return new CallbackChange.NotFound();
        }

        if (task.Status == CallbackTask.Done || task.Version != version)
        {
            return new CallbackChange.AlreadyDone(task);
        }

        if (await store.UpdateAsync(task with { Status = CallbackTask.Done, DoneAtUtc = time.GetUtcNow(), DoneBy = userId }, version, cancellationToken) is not { } saved)
        {
            return await store.GetAsync(id, cancellationToken) is { } current ? new CallbackChange.AlreadyDone(current) : new CallbackChange.NotFound();
        }

        logger.LogInformation("Callback {CallbackId} done by {UserId}.", id, userId);
        return new CallbackChange.Changed(saved);
    }

    private async Task EmailAsync(BusinessProfile profile, CallbackTask task, CancellationToken cancellationToken)
    {
        if (email is null || profile.NotificationEmails is not { Count: > 0 } to)
        {
            return;
        }

        var body = new StringBuilder()
            .AppendLine(CultureInfo.InvariantCulture, $"{CallbackReasons.Label(task.Reason)}: please call back.")
            .AppendLine()
            .AppendLine(CultureInfo.InvariantCulture, $"Name: {task.CustomerName ?? "not given"}")
            .AppendLine(CultureInfo.InvariantCulture, $"Phone: {task.Phone}");
        if (task.OrderNumber is { } number)
        {
            body.AppendLine(CultureInfo.InvariantCulture, $"Order: {number}");
        }

        if (task.Note is { } note)
        {
            body.AppendLine(CultureInfo.InvariantCulture, $"Note: {note}");
        }

        if (settings.DashboardBaseUrl is { Length: > 0 } dashboard)
        {
            body.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"Open the call: {dashboard.TrimEnd('/')}/conversations/{Uri.EscapeDataString(task.ConversationId)}");
        }

        // Its own short timeout, so a slow send never holds up the caller's tool call.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(settings.SendTimeout);
        try
        {
            await email.SendAsync(new EmailMessage(to, $"Call back: {CallbackReasons.Label(task.Reason)} ({profile.BusinessName})", body.ToString()), limit.Token);
        }
        catch (EmailSendException ex)
        {
            // The task is on the Orders page either way; the email is a second channel.
            logger.LogWarning("Callback {CallbackId} email not sent: {Failure}.", task.Id, ex.Failure);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Callback {CallbackId} email not sent: timeout.", task.Id);
        }
    }

    private static string? Clip(string? text, int max = NoteMax)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var oneLine = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return oneLine.Length > max ? oneLine[..max] : oneLine;
    }

    private static DateTimeOffset Start(DateOnly day, TimeZoneInfo zone) =>
        new(TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), zone), TimeSpan.Zero);
}
