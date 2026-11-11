using System.Globalization;
using System.Security.Cryptography;
using DispatchAi.Application.Notifications;
using DispatchAi.Domain.Profiles;
using DispatchAi.Domain.Validation;
using Microsoft.Extensions.Logging;

namespace DispatchAi.Application.Tenancy;

public enum InvitationStatus
{
    Pending,
    Accepted,
    Revoked,
}

/// <summary>An invitation as its business keeps it (tenant-onboarding design O1). Never holds the code, only its hash.</summary>
public sealed record Invitation(
    string InviteId,
    string Email,
    MemberRole Role,
    InvitationStatus Status,
    DateTimeOffset SentAtUtc,
    DateTimeOffset ExpiresAtUtc,
    string CreatedBy,
    bool EmailSent,
    string CodeHash,
    DateTimeOffset? AcceptedAtUtc = null);

/// <summary>What the code's lookup item says: enough to show and accept the invitation, before any tenant context exists.</summary>
public sealed record InvitationLookup(string TenantId, string InviteId, string Email, MemberRole Role, InvitationStatus Status, DateTimeOffset ExpiresAtUtc);

/// <summary>The code was unknown, used, revoked or expired; or it was accepted by someone else at the same moment.</summary>
public sealed class InvitationNotUsableException() : InvalidOperationException("The invitation cannot be used.");

/// <summary>
/// Invitations (tenant-onboarding design O1, O4). Create, list, re-code, revoke and mark act for the current tenant,
/// whose keys are built from the tenant context; find needs no tenant; accept acts for the invitation's tenant, which
/// the caller has set.
/// </summary>
public interface IInvitationStore
{
    Task CreateAsync(Invitation invitation, DateTimeOffset now, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Invitation>> ListAsync(CancellationToken cancellationToken = default);

    Task<Invitation?> GetAsync(string inviteId, CancellationToken cancellationToken = default);

    /// <summary>Gives a pending invitation a new code and expiry; the old code stops working. False if it is no longer pending.</summary>
    Task<bool> ReplaceCodeAsync(Invitation invitation, string newCodeHash, DateTimeOffset sentAtUtc, DateTimeOffset expiresAtUtc, CancellationToken cancellationToken = default);

    /// <summary>False if it was not pending.</summary>
    Task<bool> RevokeAsync(Invitation invitation, CancellationToken cancellationToken = default);

    Task SetEmailSentAsync(string inviteId, bool sent, CancellationToken cancellationToken = default);

    Task<InvitationLookup?> FindAsync(string codeHash, CancellationToken cancellationToken = default);

    /// <summary>
    /// In one transaction: marks the invitation accepted (only if still pending and not expired at <paramref name="now"/>),
    /// and makes the user an active member with <paramref name="role"/>.
    /// </summary>
    /// <exception cref="InvitationNotUsableException">It was no longer pending, or expired; nothing changed.</exception>
    Task AcceptAsync(string codeHash, InvitationLookup lookup, string userSub, MemberRole role, DateTimeOffset now, CancellationToken cancellationToken = default);
}

public sealed record InvitationOptions
{
    public const string SectionName = "Invitations";

    public TimeSpan Lifetime { get; init; } = TimeSpan.FromDays(7);

    /// <summary>
    /// Accept invitations from tokens without a verified email (design O4). Only for Development, where
    /// <c>dotnet user-jwts</c> tokens carry no email; startup refuses it elsewhere.
    /// </summary>
    public bool AllowUnverifiedEmail { get; init; }
}

/// <summary>An invitation as the Team page and the admin area show it.</summary>
/// <param name="Status"><c>pending</c>, <c>accepted</c>, <c>revoked</c> or <c>expired</c>.</param>
public sealed record InvitationView(string InviteId, string Email, MemberRole Role, string Status, DateTimeOffset SentAtUtc, DateTimeOffset ExpiresAtUtc, bool EmailSent, DateTimeOffset? AcceptedAtUtc);

/// <param name="Link">The join link, shown once to whoever created or re-sent it, so it can be passed on another way.</param>
public sealed record SentInvitation(InvitationView Invitation, string Link);

public sealed record InvitationPreview(string BusinessName, MemberRole Role, DateTimeOffset ExpiresAtUtc);

public abstract record InvitationResult
{
    public sealed record Sent(SentInvitation Invitation) : InvitationResult;

    public sealed record Invalid(IReadOnlyList<ValidationError> Errors) : InvitationResult;

    /// <summary>A pending invitation for that address exists: re-send it instead.</summary>
    public sealed record AlreadyInvited(string InviteId) : InvitationResult;

    public sealed record NotFound : InvitationResult;

    /// <summary>Accepted or revoked: it cannot be re-sent or revoked.</summary>
    public sealed record NotPending : InvitationResult;
}

public abstract record AcceptResult
{
    public sealed record Accepted(string TenantId) : AcceptResult;

    /// <summary>Unknown, used, revoked or expired: one answer for all, so codes cannot be probed.</summary>
    public sealed record NotUsable : AcceptResult;

    /// <summary>Signed in with a verified address other than the invited one; the invitation stays pending.</summary>
    public sealed record WrongAccount(string MaskedEmail) : AcceptResult;
}

/// <summary>
/// Invitations to join a business (tenant-onboarding spec, design O4): one-time, expiring links for one address,
/// business and role. The code is random (256 bits), only its SHA-256 is stored, and neither code nor address is ever
/// logged.
/// </summary>
public sealed partial class InvitationService(
    IInvitationStore store,
    IMembershipStore memberships,
    ITenantRegistry registry,
    ITenantContext tenant,
    IEnumerable<IEmailSender> senders,
    NotificationSettings notificationSettings,
    InvitationOptions options,
    TimeProvider time,
    ILogger<InvitationService> logger)
{
    public const string JoinPath = "/join";

    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(10);

    public async Task<IReadOnlyList<InvitationView>> ListAsync(CancellationToken cancellationToken = default)
    {
        var now = time.GetUtcNow();
        return [.. (await store.ListAsync(cancellationToken)).OrderByDescending(i => i.SentAtUtc).Select(i => View(i, now))];
    }

    /// <summary>Invites an address to the current tenant and emails the link.</summary>
    public async Task<InvitationResult> CreateAsync(string? email, MemberRole role, string createdBy, CancellationToken cancellationToken = default)
    {
        var address = email?.Trim() ?? "";
        if (!BusinessProfileValidator.IsEmail(address))
        {
            return new InvitationResult.Invalid([new("email", $"'{address}' is not a valid email address.")]);
        }

        var now = time.GetUtcNow();
        var pending = (await store.ListAsync(cancellationToken))
            .FirstOrDefault(i => i.Status == InvitationStatus.Pending && i.ExpiresAtUtc > now && string.Equals(i.Email, address, StringComparison.OrdinalIgnoreCase));
        if (pending is not null)
        {
            return new InvitationResult.AlreadyInvited(pending.InviteId);
        }

        var code = NewCode();
        var invitation = new Invitation(Guid.NewGuid().ToString("N"), address, role, InvitationStatus.Pending, now, now + options.Lifetime, createdBy, false, Hash(code));
        await store.CreateAsync(invitation, now, cancellationToken);
        LogInvitation(logger, "created", tenant.TenantId, invitation.InviteId, Role(role), createdBy);
        return new InvitationResult.Sent(await SendAsync(invitation, code, cancellationToken));
    }

    /// <summary>A new link for a pending invitation; the old one stops working.</summary>
    public async Task<InvitationResult> ResendAsync(string inviteId, string by, CancellationToken cancellationToken = default)
    {
        if (await store.GetAsync(inviteId, cancellationToken) is not { } invitation)
        {
            return new InvitationResult.NotFound();
        }

        var now = time.GetUtcNow();
        var code = NewCode();
        if (invitation.Status != InvitationStatus.Pending
            || !await store.ReplaceCodeAsync(invitation, Hash(code), now, now + options.Lifetime, cancellationToken))
        {
            return new InvitationResult.NotPending();
        }

        LogInvitation(logger, "resent", tenant.TenantId, inviteId, Role(invitation.Role), by);
        var renewed = invitation with { SentAtUtc = now, ExpiresAtUtc = now + options.Lifetime, CodeHash = Hash(code) };
        return new InvitationResult.Sent(await SendAsync(renewed, code, cancellationToken));
    }

    public async Task<InvitationResult> RevokeAsync(string inviteId, string by, CancellationToken cancellationToken = default)
    {
        if (await store.GetAsync(inviteId, cancellationToken) is not { } invitation)
        {
            return new InvitationResult.NotFound();
        }

        if (!await store.RevokeAsync(invitation, cancellationToken))
        {
            return new InvitationResult.NotPending();
        }

        LogInvitation(logger, "revoked", tenant.TenantId, inviteId, Role(invitation.Role), by);
        var revoked = invitation with { Status = InvitationStatus.Revoked };
        return new InvitationResult.Sent(new SentInvitation(View(revoked, time.GetUtcNow()), ""));
    }

    /// <summary>What the join page shows. Null for any code that cannot be used.</summary>
    public async Task<InvitationPreview?> PreviewAsync(string? code, CancellationToken cancellationToken = default)
    {
        if (await UsableAsync(code, cancellationToken) is not { } lookup)
        {
            return null;
        }

        var record = await registry.GetAsync(lookup.TenantId, cancellationToken);
        return new InvitationPreview(record?.Name ?? lookup.TenantId, lookup.Role, lookup.ExpiresAtUtc);
    }

    /// <summary>
    /// Makes the signed-in user a member of the invitation's business only. A user already a member keeps the higher
    /// of the two roles. With a verified email in the token, it must be the invited address.
    /// </summary>
    public async Task<AcceptResult> AcceptAsync(string? code, string userSub, string? tokenEmail, bool emailVerified, CancellationToken cancellationToken = default)
    {
        if (await UsableAsync(code, cancellationToken) is not { } lookup)
        {
            LogRefused(logger, "unusable");
            return new AcceptResult.NotUsable();
        }

        if (emailVerified && !string.IsNullOrWhiteSpace(tokenEmail))
        {
            if (!string.Equals(tokenEmail.Trim(), lookup.Email, StringComparison.OrdinalIgnoreCase))
            {
                LogRefused(logger, "a different verified email");
                return new AcceptResult.WrongAccount(Mask(lookup.Email));
            }
        }
        else if (!options.AllowUnverifiedEmail)
        {
            LogRefused(logger, "no verified email");
            return new AcceptResult.WrongAccount(Mask(lookup.Email));
        }

        var existing = (await memberships.ListActiveMembershipsAsync(userSub, cancellationToken)).FirstOrDefault(m => m.TenantId == lookup.TenantId);
        var role = existing?.EffectiveRole == MemberRole.Owner ? MemberRole.Owner : lookup.Role;

        tenant.Set(lookup.TenantId);
        try
        {
            await store.AcceptAsync(Hash(code!), lookup, userSub, role, time.GetUtcNow(), cancellationToken);
        }
        catch (InvitationNotUsableException)
        {
            LogRefused(logger, "used at the same moment");
            return new AcceptResult.NotUsable();
        }

        LogInvitation(logger, "accepted", lookup.TenantId, lookup.InviteId, Role(role), userSub);
        return new AcceptResult.Accepted(lookup.TenantId);
    }

    private async Task<InvitationLookup?> UsableAsync(string? code, CancellationToken cancellationToken)
    {
        // A code is 43 base64url characters; anything else cannot be one, and is not looked up.
        if (code is not { Length: 43 } || code.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_')))
        {
            return null;
        }

        var lookup = await store.FindAsync(Hash(code), cancellationToken);
        return lookup is { Status: InvitationStatus.Pending } && lookup.ExpiresAtUtc > time.GetUtcNow() ? lookup : null;
    }

    private async Task<SentInvitation> SendAsync(Invitation invitation, string code, CancellationToken cancellationToken)
    {
        var link = $"{notificationSettings.DashboardBaseUrl?.TrimEnd('/')}{JoinPath}?code={code}";
        var business = (await registry.GetAsync(tenant.TenantId, cancellationToken))?.Name ?? tenant.TenantId;
        var sent = false;
        if (senders.FirstOrDefault() is { } sender)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(SendTimeout);
            try
            {
                await sender.SendAsync(Email(invitation, business, link), timeout.Token);
                sent = true;
            }
            catch (Exception ex) when (ex is EmailSendException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                LogSendFailed(logger, tenant.TenantId, invitation.InviteId, ex is EmailSendException failed ? failed.Failure.ToString() : "timeout");
            }
        }
        else
        {
            LogSendFailed(logger, tenant.TenantId, invitation.InviteId, "no email sender configured");
        }

        await store.SetEmailSentAsync(invitation.InviteId, sent, cancellationToken);
        return new SentInvitation(View(invitation with { EmailSent = sent }, time.GetUtcNow()), link);
    }

    private static EmailMessage Email(Invitation invitation, string business, string link) => new(
        [invitation.Email],
        $"You're invited to join {business} on Dispatch AI",
        $"""
        Hello,

        You have been invited to join {business} on Dispatch AI as {(invitation.Role == MemberRole.Owner ? "an owner" : "a member of staff")}.

        Open this link to accept:
        {link}

        The link works once and expires on {invitation.ExpiresAtUtc.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture)}.
        If you did not expect this email, you can ignore it.
        """);

    private static InvitationView View(Invitation i, DateTimeOffset now) => new(
        i.InviteId,
        i.Email,
        i.Role,
        i.Status switch
        {
            InvitationStatus.Pending when i.ExpiresAtUtc <= now => "expired",
            InvitationStatus.Pending => "pending",
            InvitationStatus.Accepted => "accepted",
            _ => "revoked",
        },
        i.SentAtUtc,
        i.ExpiresAtUtc,
        i.EmailSent,
        i.AcceptedAtUtc);

    /// <summary>For example "o***@rapid.example": enough to recognise, not enough to collect.</summary>
    internal static string Mask(string email)
    {
        var at = email.IndexOf('@', StringComparison.Ordinal);
        return at <= 0 ? "the invited address" : $"{email[0]}***{email[at..]}";
    }

    private static string NewCode() => Base64Url(RandomNumberGenerator.GetBytes(32));

    public static string Hash(string code) => Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(code)));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string Role(MemberRole role) => role == MemberRole.Owner ? "owner" : "staff";

    [LoggerMessage(Level = LogLevel.Information, Message = "Invitation {Action} for business {TenantId}: invitation {InviteId}, role {Role}, by {UserId}")]
    private static partial void LogInvitation(ILogger logger, string action, string tenantId, string inviteId, string role, string userId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Invitation email not sent for business {TenantId}: invitation {InviteId}, {Reason}")]
    private static partial void LogSendFailed(ILogger logger, string tenantId, string inviteId, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Invitation not accepted: {Reason}")]
    private static partial void LogRefused(ILogger logger, string reason);
}
