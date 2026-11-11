using DispatchAi.Application.Menus;
using DispatchAi.Domain.Menus;

namespace DispatchAi.Api.Dashboard;

public sealed record SaveDraftRequest(long Version, Menu? Menu);

public sealed record PublishMenuRequest(long DraftVersion);

public sealed record RestoreMenuRequest(long DraftVersion);

public sealed record SoldOutRequest(bool SoldOut);

/// <param name="Accept">False: only the preview. True: save it as the draft if it has no problems.</param>
public sealed record ImportMenuRequest(string? Csv, MenuImportMode Mode, bool Accept, long DraftVersion);

/// <summary>
/// The restaurant's menu under <c>/api/menu</c> (restaurant-menu design M3). Every member reads it and marks items sold
/// out; only owners change the draft, publish and restore. A business that is not a restaurant gets 404.
/// </summary>
public static class MenuApi
{
    public const string Path = DashboardApi.Prefix + "/menu";

    public static IEndpointRouteBuilder MapMenuApi(this IEndpointRouteBuilder endpoints)
    {
        var menu = endpoints.MapGroup(Path)
            .RequireAuthorization()
            .AddEndpointFilter<TenantMembershipFilter>()
            .WithTags("Menu")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        menu.MapGet("", async (HttpContext http, MenuService service, CancellationToken ct) => ToResult(await service.GetLiveAsync(UserId(http), ct)))
            .WithName("GetLiveMenu").WithSummary("The live menu, with today's sold-out items.").Produces<LiveMenuView>();

        menu.MapGet("/draft", async (HttpContext http, MenuService service, CancellationToken ct) => ToResult(await service.GetDraftAsync(UserId(http), ct)))
            .WithName("GetMenuDraft").WithSummary("The draft and what changed against the live menu.").Produces<DraftMenuView>();

        menu.MapPut("/draft", async (SaveDraftRequest request, HttpContext http, MenuService service, CancellationToken ct) =>
            request.Menu is null ? MenuRequired() : ToResult(await service.SaveDraftAsync(request.Version, request.Menu, UserId(http), ct)))
            .WithName("SaveMenuDraft").WithSummary("Saves the whole draft if valid and still at that version.").RequireOwner()
            .Produces<DraftMenuView>().ProducesValidationProblem().ProducesProblem(StatusCodes.Status409Conflict);

        menu.MapPost("/publish", async (PublishMenuRequest request, HttpContext http, MenuService service, CancellationToken ct) =>
            ToResult(await service.PublishAsync(request.DraftVersion, UserId(http), ct)))
            .WithName("PublishMenu").WithSummary("Makes the draft the live menu, as the next version.").RequireOwner()
            .Produces<LiveMenuView>().ProducesValidationProblem().ProducesProblem(StatusCodes.Status409Conflict);

        menu.MapGet("/versions", async (HttpContext http, MenuService service, CancellationToken ct) =>
            await service.ListVersionsAsync(UserId(http), ct) is { } versions ? Results.Ok(versions) : NotRestaurant())
            .WithName("ListMenuVersions").WithSummary("The kept published versions, newest first.").Produces<IEnumerable<MenuVersionInfo>>();

        menu.MapPost("/versions/{version:long}/restore", async (long version, RestoreMenuRequest request, HttpContext http, MenuService service, CancellationToken ct) =>
            ToResult(await service.RestoreAsync(version, request.DraftVersion, UserId(http), ct)))
            .WithName("RestoreMenuVersion").WithSummary("Copies a kept version into the draft.").RequireOwner()
            .Produces<DraftMenuView>().ProducesProblem(StatusCodes.Status409Conflict);

        menu.MapPut("/sold-out/{itemId}", async (string itemId, SoldOutRequest request, HttpContext http, MenuService service, CancellationToken ct) =>
            ToResult(await service.SetSoldOutAsync(itemId, request.SoldOut, UserId(http), ct)))
            .WithName("SetMenuItemSoldOut").WithSummary("Marks a live item sold out for today, or available again. Any member.").Produces<LiveMenuView>();

        menu.MapPost("/import", async (ImportMenuRequest request, HttpContext http, MenuService service, CancellationToken ct) =>
            ToResult(await service.ImportAsync(request.Csv, request.Mode, request.Accept, request.DraftVersion, UserId(http), ct)))
            .WithName("ImportMenu").WithSummary("Reads a CSV menu: a preview with problems by row, or, accepted without problems, the new draft.")
            .RequireOwner().Produces<MenuImportPreview>().Produces<DraftMenuView>().ProducesProblem(StatusCodes.Status409Conflict);

        return endpoints;
    }

    /// <summary>A menu result as HTTP, shared with the admin area.</summary>
    public static IResult ToResult(MenuResult result) => result switch
    {
        MenuResult.Draft draft => Results.Ok(draft.View),
        MenuResult.Live live => Results.Ok(live.View),
        MenuResult.Invalid invalid => Results.ValidationProblem(
            invalid.Errors.GroupBy(e => e.Field).ToDictionary(g => g.Key, g => g.Select(e => e.Message).ToArray()),
            title: "The menu has problems. Nothing was saved."),
        MenuResult.Conflict conflict => Results.Problem(statusCode: StatusCodes.Status409Conflict, title: conflict.Message,
            extensions: new Dictionary<string, object?> { ["current"] = conflict.Current }),
        MenuResult.ImportPreview preview => Results.Ok(preview.Preview),
        MenuResult.TooLarge tooLarge => Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: tooLarge.Message),
        MenuResult.NotFound notFound => Results.Problem(statusCode: StatusCodes.Status404NotFound, title: notFound.Message),
        _ => throw new InvalidOperationException("Unknown menu result."),
    };

    public static IResult MenuRequired() => Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "menu is required.");

    public static IResult NotRestaurant() => Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "Only restaurants have a menu.");

    private static string UserId(HttpContext http) => http.User.FindFirst(TenantMembershipFilter.SubjectClaim)!.Value;
}
