using DispatchAi.Application.Assistant;
using DispatchAi.Application.BusinessTypes;
using DispatchAi.Domain.Profiles;
using DispatchAi.Infrastructure.Telephony.Vapi;

namespace DispatchAi.UnitTests.BusinessTypes;

/// <summary>business-types task 2.1 (design B3): packs by type.</summary>
public sealed class BusinessTypePacksTests
{
    private sealed class Pack(BusinessType type) : IBusinessTypePack
    {
        public BusinessType Type => type;

        public IReadOnlySet<string> Tools { get; } = new HashSet<string>();

        public Task<PlannedAssistant?> BuildAsync(BusinessProfile profile, string? callerNumber, CancellationToken cancellationToken = default) => Task.FromResult<PlannedAssistant?>(null);
    }

    [Fact]
    public void Every_type_needs_a_pack()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => new BusinessTypePacks([new Pack(BusinessType.HomeServices)]));

        Assert.Equal("No pack for business type(s): Restaurant.", ex.Message);
    }

    [Fact]
    public void A_type_has_one_pack_only() =>
        Assert.Throws<InvalidOperationException>(() => new BusinessTypePacks([new Pack(BusinessType.HomeServices), new Pack(BusinessType.HomeServices), new Pack(BusinessType.Restaurant)]));

    [Fact]
    public void Packs_are_found_by_type()
    {
        var restaurant = new Pack(BusinessType.Restaurant);

        Assert.Same(restaurant, new BusinessTypePacks([new Pack(BusinessType.HomeServices), restaurant]).For(BusinessType.Restaurant));
    }

    [Fact]
    public void Startup_checks_the_registrations_without_building_packs()
    {
        var registered = new RegisteredBusinessTypes();
        registered.Add(BusinessType.HomeServices);

        Assert.Throws<InvalidOperationException>(registered.CheckComplete);
        registered.Add(BusinessType.Restaurant);
        registered.CheckComplete();
        Assert.Throws<InvalidOperationException>(() => registered.Add(BusinessType.Restaurant));
    }

    private static HomeServicesPack Home() => new(null!, null!, new ProfileLimits(), TimeProvider.System);

    private static RestaurantPack Restaurant() => new(null!, null!, new ProfileLimits(), TimeProvider.System);

    [Fact]
    public void Home_services_has_its_five_tools() =>
        Assert.Equal(["book_appointment", "capture_lead", "check_availability", "intake_update", "transfer_to_person"], Home().Tools.Order());

    [Fact]
    public void Restaurants_have_the_ordering_tools_and_a_transfer() =>
        Assert.Equal(["add_item", "change_item", "change_pickup", "order_status", "place_order", "remove_item", "request_callback", "review_order", "search_menu", "transfer_to_person"], Restaurant().Tools.Order());

    // phone-ordering task 4.1: the assistant defines exactly the tools the packs offer, no more and no fewer.
    [Fact]
    public void The_assistant_defines_every_pack_tool_and_nothing_else() =>
        Assert.Equal(Home().Tools.Union(Restaurant().Tools).Order(), VapiAssistantBuilder.FunctionTools.Order());
}
