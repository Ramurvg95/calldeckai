using DispatchAi.Application.Leads;
using DispatchAi.Domain.Intake;
using DispatchAi.Domain.Workflows;

namespace DispatchAi.IntegrationTests.Contracts;

/// <summary>What every <see cref="ILeadStore"/> must do, whatever the database (design D7, "exit path").</summary>
public abstract class LeadStoreContract
{
    protected abstract ILeadStore CreateStore(string tenantId);

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string NewTenant() => $"t-{Guid.NewGuid():N}";

    private static readonly DateTimeOffset Monday = new(2027, 1, 4, 15, 0, 0, TimeSpan.Zero);

    private static Lead NewLead(string? phone = "+15555550123", string? name = "Pat Caller", DateTimeOffset? at = null)
    {
        var summary = new ServiceSummary("plumbing", "active_leak", "Active water leak", UrgencyLevel.Urgent, ["life_safety"],
            "water_electrical_contact",
            [new ReportedAnswer("leak_location", "leak location", "ceiling", false), new ReportedAnswer("started_when", "started when", null, true)],
            ["heater_age"], "Customer reports active water leak (plumbing); leak location: ceiling.");
        return new Lead(Guid.NewGuid().ToString("N"), name, phone, PhoneFromCallerId: false, "1 Main St 62701", "Water from the ceiling",
            "plumbing", "active_leak", UrgencyLevel.Urgent, ["life_safety"], summary, "conv-1", at ?? Monday);
    }

    [Fact]
    public async Task Saved_lead_can_be_read_back_with_its_summary()
    {
        var store = CreateStore(NewTenant());
        var lead = NewLead();

        await store.SaveAsync(lead, Ct);
        var stored = await store.GetAsync(lead.Id, Ct);

        Assert.NotNull(stored);
        Assert.Equal(
            (lead.Name, lead.Phone, lead.PhoneFromCallerId, lead.ServiceAddress, lead.Description, lead.Trade, lead.CategoryId, lead.Urgency, lead.ConversationId, lead.CreatedAtUtc),
            (stored.Name, stored.Phone, stored.PhoneFromCallerId, stored.ServiceAddress, stored.Description, stored.Trade, stored.CategoryId, stored.Urgency, stored.ConversationId, stored.CreatedAtUtc));
        Assert.Equal(lead.SafetyFlags, stored.SafetyFlags);
        Assert.Equal(lead.Summary.TechnicianSummary, stored.Summary.TechnicianSummary);
        Assert.Equal(lead.Summary.Answers, stored.Summary.Answers);
        Assert.Equal(lead.Summary.UnansweredOptional, stored.Summary.UnansweredOptional);
        Assert.Equal(lead.Summary.EscalatedRuleId, stored.Summary.EscalatedRuleId);
    }

    [Fact]
    public async Task Unknown_lead_and_customer_are_null()
    {
        var store = CreateStore(NewTenant());

        Assert.Null(await store.GetAsync("no-such-lead", Ct));
        Assert.Null(await store.GetCustomerAsync("+15555550199", Ct));
    }

    [Fact]
    public async Task Lead_creates_a_customer_for_its_phone_number()
    {
        var store = CreateStore(NewTenant());

        await store.SaveAsync(NewLead(), Ct);

        Assert.Equal(new Customer("+15555550123", "Pat Caller", Monday, Monday), await store.GetCustomerAsync("+15555550123", Ct));
    }

    [Fact]
    public async Task Later_lead_updates_the_customer_and_keeps_first_seen()
    {
        var store = CreateStore(NewTenant());
        await store.SaveAsync(NewLead(), Ct);

        await store.SaveAsync(NewLead(name: "Pat C.", at: Monday.AddDays(2)), Ct);

        Assert.Equal(new Customer("+15555550123", "Pat C.", Monday, Monday.AddDays(2)), await store.GetCustomerAsync("+15555550123", Ct));
    }

    [Fact]
    public async Task Later_lead_without_a_name_keeps_the_known_name()
    {
        var store = CreateStore(NewTenant());
        await store.SaveAsync(NewLead(), Ct);

        await store.SaveAsync(NewLead(name: null, at: Monday.AddDays(1)), Ct);

        Assert.Equal("Pat Caller", (await store.GetCustomerAsync("+15555550123", Ct))!.Name);
    }

    [Fact]
    public async Task Lead_without_a_phone_is_stored_without_a_customer()
    {
        var store = CreateStore(NewTenant());
        var lead = NewLead(phone: null);

        await store.SaveAsync(lead, Ct);

        Assert.NotNull(await store.GetAsync(lead.Id, Ct));
        Assert.Null(await store.GetCustomerAsync("+15555550123", Ct));
    }

    [Fact]
    public async Task Tenants_have_independent_leads_and_customers()
    {
        var storeA = CreateStore(NewTenant());
        var storeB = CreateStore(NewTenant());
        var leadA = NewLead(name: "Pat at A");
        await storeA.SaveAsync(leadA, Ct);

        await storeB.SaveAsync(NewLead(name: "Pat at B", at: Monday.AddDays(1)), Ct);

        Assert.Null(await storeB.GetAsync(leadA.Id, Ct));
        Assert.Equal("Pat at A", (await storeA.GetCustomerAsync("+15555550123", Ct))!.Name);
        Assert.Equal("Pat at B", (await storeB.GetCustomerAsync("+15555550123", Ct))!.Name);
    }
}
