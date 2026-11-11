using DispatchAi.Domain.Menus;

namespace DispatchAi.Application.Menus;

/// <param name="Version">0 when there is no draft yet.</param>
/// <param name="PublishedAs">The version this draft was published as; null while it has unpublished changes.</param>
public sealed record MenuDraft(Menu Menu, long Version, DateTimeOffset? UpdatedAtUtc, string? UpdatedBy, long? PublishedAs = null);

public sealed record PublishedMenu(Menu Menu, long Version, DateTimeOffset PublishedAtUtc, string PublishedBy);

public sealed record MenuVersionInfo(long Version, DateTimeOffset PublishedAtUtc, string PublishedBy);

/// <summary>The draft or the live menu changed since it was read; nothing was stored.</summary>
public sealed class MenuConflictException(string message) : InvalidOperationException(message);

/// <summary>The menu, compressed, is over the stored size limit; nothing was stored.</summary>
public sealed class MenuTooLargeException(int compressedBytes, int limitBytes)
    : InvalidOperationException($"The menu is too large to store ({compressedBytes / 1024} KB compressed; the limit is {limitBytes / 1024} KB).")
{
    public int CompressedBytes { get; } = compressedBytes;
}

/// <summary>
/// The current tenant's menu (restaurant-menu design M2): a versioned draft, published versions with a live pointer,
/// and today's sold-out items. Keys come from the tenant context.
/// </summary>
public interface IMenuStore
{
    Task<MenuDraft> GetDraftAsync(CancellationToken cancellationToken = default);

    /// <summary>Replaces the draft if it is still at <paramref name="expectedVersion"/> (0: no draft yet).</summary>
    /// <exception cref="MenuConflictException">The draft was saved since.</exception>
    /// <exception cref="MenuTooLargeException">Too large; nothing stored.</exception>
    Task<MenuDraft> SaveDraftAsync(Menu menu, long expectedVersion, string updatedBy, CancellationToken cancellationToken = default);

    Task<PublishedMenu?> GetLiveAsync(CancellationToken cancellationToken = default);

    Task<PublishedMenu?> GetVersionAsync(long version, CancellationToken cancellationToken = default);

    /// <summary>The kept versions, newest first.</summary>
    Task<IReadOnlyList<MenuVersionInfo>> ListVersionsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores the draft, as it is at <paramref name="draftVersion"/>, as the next version and makes it live: one
    /// transaction. Versions beyond <paramref name="keep"/> are then deleted (best effort).
    /// </summary>
    /// <exception cref="MenuConflictException">The draft or the live menu changed since, or this draft is already published; nothing changed.</exception>
    Task<PublishedMenu> PublishAsync(long draftVersion, string publishedBy, int keep, CancellationToken cancellationToken = default);

    /// <summary>The items sold out on <paramref name="today"/> (the restaurant's local date); empty on any other day.</summary>
    Task<IReadOnlySet<string>> GetSoldOutAsync(DateOnly today, CancellationToken cancellationToken = default);

    Task SetSoldOutAsync(string itemId, bool soldOut, DateOnly today, CancellationToken cancellationToken = default);
}
