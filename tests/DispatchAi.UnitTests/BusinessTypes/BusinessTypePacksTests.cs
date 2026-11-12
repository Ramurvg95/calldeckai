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

        public Task<AssistantPrompt?> BuildPromptAsync(BusinessProfile profile, CancellationToken cancellationToken = default) => Task.FromResult<AssistantPrompt?>(null);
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

    [Fact]
    public void Home_services_offers_every_tool_the_assistant_defines() =>
        Assert.Equal(VapiAssistantBuilder.FunctionTools.Order(), new HomeServicesPack(null!, null!, new ProfileLimits(), TimeProvider.System).Tools.Order());

    // phone-ordering task 2.2: restaurants have their ordering tools; their assistant arrives with task 4.1.
    [Fact]
    public async Task Restaurants_have_ordering_tools_but_no_assistant_yet()
    {
        var pack = new RestaurantPack();

        Assert.Equal(["add_item", "change_item", "place_order", "remove_item", "review_order", "search_menu", "transfer_to_person"], pack.Tools.Order());
        Assert.Null(await pack.BuildPromptAsync(null!, TestContext.Current.CancellationToken));
    }
}
