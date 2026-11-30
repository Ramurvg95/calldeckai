using System.Text.Json;
using DispatchAi.Application.Profiles;
using DispatchAi.Application.Tenancy;
using DispatchAi.Domain.Menus;
using DispatchAi.Domain.Profiles;
using DispatchAi.Domain.Validation;
using Microsoft.Extensions.Logging;

namespace DispatchAi.Application.Menus;

/// <summary>An item as the live menu shows it: with today's sold-out mark.</summary>
public sealed record LiveMenuView(long? Version, DateTimeOffset? PublishedAtUtc, string? PublishedBy, Menu Menu, IReadOnlyList<string> SoldOutToday);

/// <param name="Changes">Item ids added, changed and removed against the live menu.</param>
/// <param name="Published">The draft is exactly what was last published: nothing to publish.</param>
public sealed record DraftMenuView(long Version, DateTimeOffset? UpdatedAtUtc, string? UpdatedBy, Menu Menu, MenuChanges Changes, bool Published, long? LiveVersion);

public sealed record MenuChanges(IReadOnlyList<string> Added, IReadOnlyList<string> Changed, IReadOnlyList<string> Removed)
{
    public int Count => Added.Count + Changed.Count + Removed.Count;
}

public abstract record MenuResult
{
    public sealed record Draft(DraftMenuView View) : MenuResult;

    public sealed record Live(LiveMenuView View) : MenuResult;

    public sealed record Invalid(IReadOnlyList<ValidationError> Errors) : MenuResult;

    public sealed record Conflict(string Message, DraftMenuView Current) : MenuResult;

    /// <summary>The business is not a restaurant, or the item or version does not exist.</summary>
    public sealed record NotFound(string Message) : MenuResult;

    public sealed record TooLarge(string Message) : MenuResult;

    /// <summary>What an import would create, and its problems by row; nothing was saved.</summary>
    public sealed record ImportPreview(MenuImportPreview Preview) : MenuResult;
}

/// <summary>
/// The current restaurant's menu (restaurant-menu design M3): the draft, publishing, versions and sold-out marks. Only
/// restaurants have a menu. Saves and publishing are validated; "updated by" is never another member's id.
/// </summary>
public sealed partial class MenuService(
    IMenuStore store, IBusinessProfileStore profiles, ITenantContext tenant, MenuLimits limits, TimeProvider time, ILogger<MenuService> logger)
{
    /// <summary>Published versions kept (design M2).</summary>
    public const int KeptVersions = 20;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<MenuResult> GetLiveAsync(string userId, CancellationToken cancellationToken = default)
    {
        if (await RestaurantAsync(cancellationToken) is not { } profile)
        {
            return NotRestaurant();
        }

        var live = await store.GetLiveAsync(cancellationToken);
        var soldOut = await store.GetSoldOutAsync(Today(profile), cancellationToken);
        var menu = live?.Menu ?? Menu.Empty;
        var ids = menu.Items.Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
        return new MenuResult.Live(new LiveMenuView(
            live?.Version, live?.PublishedAtUtc, live is null ? null : By(live.PublishedBy, userId), menu, [.. soldOut.Where(ids.Contains).Order(StringComparer.Ordinal)]));
    }

    public async Task<MenuResult> GetDraftAsync(string userId, CancellationToken cancellationToken = default)
    {
        if (await RestaurantAsync(cancellationToken) is null)
        {
            return NotRestaurant();
        }

        return new MenuResult.Draft(await DraftViewAsync(userId, cancellationToken));
    }

    public async Task<MenuResult> SaveDraftAsync(long version, Menu menu, string userId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(menu);
        if (await RestaurantAsync(cancellationToken) is null)
        {
            return NotRestaurant();
        }

        var cleaned = Clean(menu);
        if (MenuValidator.Validate(cleaned, limits) is { Count: > 0 } errors)
        {
            return new MenuResult.Invalid(errors);
        }

        try
        {
            await store.SaveDraftAsync(cleaned, version, userId, cancellationToken);
        }
        catch (MenuConflictException ex)
        {
            return new MenuResult.Conflict(ex.Message, await DraftViewAsync(userId, cancellationToken));
        }
        catch (MenuTooLargeException ex)
        {
            return new MenuResult.TooLarge(ex.Message);
        }

        LogMenu(logger, "draft saved", tenant.TenantId, userId, version + 1);
        return new MenuResult.Draft(await DraftViewAsync(userId, cancellationToken));
    }

    public async Task<MenuResult> PublishAsync(long draftVersion, string userId, CancellationToken cancellationToken = default)
    {
        if (await RestaurantAsync(cancellationToken) is null)
        {
            return NotRestaurant();
        }

        var draft = await store.GetDraftAsync(cancellationToken);
        if (draft.Version != draftVersion)
        {
            return new MenuResult.Conflict("The draft was saved by someone else since it was opened.", await DraftViewAsync(userId, cancellationToken));
        }

        if (MenuValidator.Validate(draft.Menu, limits) is { Count: > 0 } errors)
        {
            return new MenuResult.Invalid(errors);
        }

        try
        {
            var published = await store.PublishAsync(draftVersion, userId, KeptVersions, cancellationToken);
            LogMenu(logger, "published", tenant.TenantId, userId, published.Version);
        }
        catch (MenuConflictException ex)
        {
            return new MenuResult.Conflict(ex.Message, await DraftViewAsync(userId, cancellationToken));
        }

        return await GetLiveAsync(userId, cancellationToken);
    }

    public async Task<IReadOnlyList<MenuVersionInfo>?> ListVersionsAsync(string userId, CancellationToken cancellationToken = default) =>
        await RestaurantAsync(cancellationToken) is null
            ? null
            : [.. (await store.ListVersionsAsync(cancellationToken)).Select(v => v with { PublishedBy = By(v.PublishedBy, userId) ?? "" })];

    /// <summary>Copies a kept version into the draft, which is then published as usual.</summary>
    public async Task<MenuResult> RestoreAsync(long version, long draftVersion, string userId, CancellationToken cancellationToken = default)
    {
        if (await RestaurantAsync(cancellationToken) is null)
        {
            return NotRestaurant();
        }

        if (await store.GetVersionAsync(version, cancellationToken) is not { } old)
        {
            return new MenuResult.NotFound($"Version {version} is not kept.");
        }

        return await SaveDraftAsync(draftVersion, old.Menu, userId, cancellationToken);
    }

    /// <summary>
    /// Reads CSV into a preview (design M4). With <paramref name="accept"/> and no problems, the result is saved as the
    /// draft, based on <paramref name="draftVersion"/>; otherwise nothing is stored.
    /// </summary>
    public async Task<MenuResult> ImportAsync(string? csv, MenuImportMode mode, bool accept, long draftVersion, string userId, CancellationToken cancellationToken = default)
    {
        if (await RestaurantAsync(cancellationToken) is null)
        {
            return NotRestaurant();
        }

        var draft = await store.GetDraftAsync(cancellationToken);
        var preview = MenuCsvImporter.Import(csv, draft.Menu, mode, limits);
        if (!accept || preview.Errors.Count > 0)
        {
            return new MenuResult.ImportPreview(preview);
        }

        var saved = await SaveDraftAsync(draftVersion, preview.Menu, userId, cancellationToken);
        if (saved is MenuResult.Draft)
        {
            LogImport(logger, tenant.TenantId, userId, preview.Items, mode == MenuImportMode.Replace ? "replace" : "add");
        }

        return saved;
    }

    /// <summary>Any member may mark a live item sold out for today, or available again (spec "Kitchen marks an item sold out").</summary>
    public async Task<MenuResult> SetSoldOutAsync(string itemId, bool soldOut, string userId, CancellationToken cancellationToken = default)
    {
        if (await RestaurantAsync(cancellationToken) is not { } profile)
        {
            return NotRestaurant();
        }

        var live = await store.GetLiveAsync(cancellationToken);
        if (live is null || !live.Menu.Items.Any(i => i.Id == itemId))
        {
            return new MenuResult.NotFound("That item is not on the live menu.");
        }

        await store.SetSoldOutAsync(itemId, soldOut, Today(profile), cancellationToken);
        LogSoldOut(logger, itemId, soldOut ? "sold out" : "available", tenant.TenantId, userId);
        return await GetLiveAsync(userId, cancellationToken);
    }

    private async Task<DraftMenuView> DraftViewAsync(string userId, CancellationToken cancellationToken)
    {
        var draft = await store.GetDraftAsync(cancellationToken);
        var live = await store.GetLiveAsync(cancellationToken);
        return new DraftMenuView(
            draft.Version,
            draft.UpdatedAtUtc,
            By(draft.UpdatedBy, userId),
            draft.Menu,
            Compare(live?.Menu ?? Menu.Empty, draft.Menu),
            draft.PublishedAs is not null && draft.PublishedAs == live?.Version,
            live?.Version);
    }

    /// <summary>Items added, changed and removed, by id. Two items are the same when their JSON is.</summary>
    public static MenuChanges Compare(Menu live, Menu draft)
    {
        // category-choices: compared as calls see them, so a category's new choices list its dishes as changed.
        var before = live.WithCategoryChoices().Items.ToDictionary(i => i.Id, i => JsonSerializer.Serialize(i, Json), StringComparer.Ordinal);
        var after = draft.WithCategoryChoices().Items.ToDictionary(i => i.Id, i => JsonSerializer.Serialize(i, Json), StringComparer.Ordinal);
        return new MenuChanges(
            [.. after.Keys.Where(id => !before.ContainsKey(id))],
            [.. after.Where(a => before.TryGetValue(a.Key, out var b) && b != a.Value).Select(a => a.Key)],
            [.. before.Keys.Where(id => !after.ContainsKey(id))]);
    }

    /// <summary>Trims names and descriptions; an empty description becomes none.</summary>
    private static Menu Clean(Menu menu) => new(
    [
        .. (menu.Categories ?? []).Select(c => c with
        {
            Name = c.Name?.Trim() ?? "",
            ChoiceGroups = [.. (c.ChoiceGroups ?? []).Select(CleanGroup)],
            Items =
            [
                .. (c.Items ?? []).Select(i => i with
                {
                    Name = i.Name?.Trim() ?? "",
                    Description = string.IsNullOrWhiteSpace(i.Description) ? null : i.Description.Trim(),
                    Tags = i.Tags ?? [],
                    ChoiceGroups = [.. (i.ChoiceGroups ?? []).Select(CleanGroup)],
                }),
            ],
        }),
    ]);

    private static ChoiceGroup CleanGroup(ChoiceGroup g) => g with
    {
        Name = g.Name?.Trim() ?? "",
        Options = [.. (g.Options ?? []).Select(o => o with { Name = o.Name?.Trim() ?? "" })],
    };

    private async Task<BusinessProfile?> RestaurantAsync(CancellationToken cancellationToken) =>
        await profiles.GetAsync(cancellationToken) is { BusinessType: BusinessType.Restaurant } profile ? profile : null;

    private DateOnly Today(BusinessProfile profile) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById(profile.TimeZone)).DateTime);

    /// <summary><c>self</c>, <c>platform</c> or <c>other</c>: never another member's id (as the settings do).</summary>
    private static string? By(string? savedBy, string userId) => savedBy switch
    {
        null => null,
        _ when savedBy == userId => "self",
        _ when savedBy.StartsWith(BusinessSettingsService.PlatformUserPrefix, StringComparison.Ordinal) => "platform",
        _ => "other",
    };

    private static MenuResult.NotFound NotRestaurant() => new("Only restaurants have a menu.");

    [LoggerMessage(Level = LogLevel.Information, Message = "Menu {Action} for business {TenantId} by {UserId}: version {Version}")]
    private static partial void LogMenu(ILogger logger, string action, string tenantId, string userId, long version);

    [LoggerMessage(Level = LogLevel.Information, Message = "Menu imported for business {TenantId} by {UserId}: {Items} items ({Mode})")]
    private static partial void LogImport(ILogger logger, string tenantId, string userId, int items, string mode);

    [LoggerMessage(Level = LogLevel.Information, Message = "Menu item {ItemId} marked {State} for business {TenantId} by {UserId}")]
    private static partial void LogSoldOut(ILogger logger, string itemId, string state, string tenantId, string userId);
}
