using DispatchAi.Application.Leads;
using DispatchAi.Application.Tenancy;
using DispatchAi.Application.Workflows;
using DispatchAi.Domain.Intake;
using DispatchAi.Domain.Safety;
using DispatchAi.Domain.Workflows;
using DispatchAi.Infrastructure.Leads;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.Infrastructure.Safety;
using DispatchAi.Infrastructure.Workflows;
using DispatchAi.IntegrationTests.Persistence;
using Microsoft.Extensions.Options;

namespace DispatchAi.IntegrationTests.Leads;

/// <summary>lead-capture spec, every scenario, through the service and the DynamoDB store (AP5, AP8).</summary>
public sealed class LeadCaptureTests(DynamoDbTableFixture fixture) : IClassFixture<DynamoDbTableFixture>
{
    private static readonly string Workflows = Path.Combine(AppContext.BaseDirectory, "workflows");

    private static readonly Lazy<TradeDefinitionRegistry> Registry = new(() =>
        new TradeDefinitionRegistry(TradeDefinitionLoader.LoadDirectory(Path.Combine(Workflows, "trades"))));

    private static readonly Lazy<SafetyRuleSet> Rules = new(() => SafetyRulesLoader.Load(
        Path.Combine(Workflows, "safety-rules.v1.json"), SafetyRulesLoader.SafetyQuestions(Registry.Value.All), requireReview: false));

    private static readonly DateTimeOffset Now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TradeDefinition Plumbing => Registry.Value.GetLatest("plumbing")!;

    private (LeadCaptureService Service, DynamoLeadStore Store) For(string tenantId)
    {
        var context = new TenantContext();
        context.Set(tenantId);
        var table = new TenantScopedTable(fixture.Client, context, Options.Create(new DynamoDbOptions { TableName = fixture.TableName }));
        var store = new DynamoLeadStore(table, new TenantKeys(context));
        return (new LeadCaptureService(store, new FixedTime(Now)), store);
    }

    private static IntakeState Intake(string? statement, string category, params SubmittedAnswer[] answers) =>
        IntakeEngine.Apply(new IntakeOfferings([.. Registry.Value.Latest], [.. Registry.Value.Latest]), Rules.Value, IntakeState.Empty,
            new IntakeUpdate(statement, answers, CategoryHint: category)).State;

    private static SubmittedAnswer A(string question, object value) =>
        new(question, value is bool b ? AnswerValue.Of(b) : AnswerValue.Of((string)value));

    // Plumbing active leak, water flowing, not near electrical: complete and urgent.
    private static IntakeState UrgentLeak() => Intake(null, "active_leak",
        A("leak_location", "ceiling"), A("water_flowing_now", true), A("near_electrical", false), A("started_when", "an hour ago"));

    // Plumbing fixture, dripping faucet: complete and routine.
    private static IntakeState RoutineDrip() => Intake(null, "fixture",
        A("fixture_type", "faucet"), A("symptom", "dripping_faucet"), A("started_when", "last week"));

    private static LeadRequest Request(string? name = "Pat Caller", string? phone = null, string? callerNumber = null, string? description = null) =>
        new(name, phone, "1 Main St, Springfield 62701", description, callerNumber, "conv-1");

    // --- spec: "Lead stored" ---

    [Fact]
    public async Task Lead_is_stored_with_normalised_phone_engine_urgency_and_the_summary()
    {
        var (service, store) = For("tenant-lead-stored");

        var result = await service.CaptureAsync(Request(phone: "(555) 555-0123"), UrgentLeak(), Plumbing, Ct);

        var captured = Assert.IsType<LeadCaptured>(result);
        Assert.False(captured.ConfirmPhone);

        var stored = await store.GetAsync(captured.Lead.Id, Ct);
        Assert.NotNull(stored);
        Assert.Equal(("+15555550123", UrgencyLevel.Urgent, "plumbing", "active_leak"), (stored.Phone, stored.Urgency, stored.Trade, stored.CategoryId));
        Assert.StartsWith("Customer reports active water leak", stored.Summary.TechnicianSummary);
        Assert.Equal("conv-1", stored.ConversationId);
    }

    [Fact]
    public async Task Lead_is_linked_to_a_customer_matched_by_phone()
    {
        var (service, store) = For("tenant-lead-customer");

        await service.CaptureAsync(Request(phone: "(555) 555-0123"), UrgentLeak(), Plumbing, Ct);
        await service.CaptureAsync(Request(name: "Pat C.", phone: "555-555-0123"), RoutineDrip(), Plumbing, Ct);

        var customer = await store.GetCustomerAsync("+15555550123", Ct);
        Assert.Equal(("+15555550123", "Pat C."), (customer!.Phone, customer.Name));
    }

    // --- spec: "Missing callback phone and no caller ID" ---

    [Fact]
    public async Task Missing_phone_and_no_caller_id_stores_nothing_and_asks_for_a_number()
    {
        var (service, store) = For("tenant-lead-nophone");

        var result = await service.CaptureAsync(Request(phone: null, callerNumber: null), UrgentLeak(), Plumbing, Ct);

        Assert.IsType<LeadPhoneNeeded>(result);
        Assert.Null(await store.GetCustomerAsync("+15555550123", Ct));
    }

    [Fact]
    public async Task Impossible_phone_number_asks_again_instead_of_using_caller_id()
    {
        var result = await For("tenant-lead-badphone").Service.CaptureAsync(
            Request(phone: "12345", callerNumber: "+15555550123"), UrgentLeak(), Plumbing, Ct);

        Assert.Equal("12345", Assert.IsType<LeadPhoneNeeded>(result).Rejected);
    }

    // --- spec: "Caller ID used when no phone number is given" ---

    [Fact]
    public async Task Caller_id_is_used_and_must_be_confirmed()
    {
        var (service, store) = For("tenant-lead-callerid");

        var result = await service.CaptureAsync(Request(phone: null, callerNumber: "+15555550123"), UrgentLeak(), Plumbing, Ct);

        var captured = Assert.IsType<LeadCaptured>(result);
        Assert.True(captured.ConfirmPhone);
        Assert.Equal(("+15555550123", true), (captured.Lead.Phone, captured.Lead.PhoneFromCallerId));
        Assert.NotNull(await store.GetAsync(captured.Lead.Id, Ct));
    }

    // --- spec: "Model-supplied urgency ignored" ---

    [Fact]
    public async Task Urgency_comes_from_the_intake_engine()
    {
        // The tool arguments cannot carry urgency at all; the routine intake decides it.
        Assert.DoesNotContain(typeof(LeadRequest).GetProperties(), p => p.Name.Contains("Urgency", StringComparison.OrdinalIgnoreCase));

        var captured = Assert.IsType<LeadCaptured>(await For("tenant-lead-urgency").Service.CaptureAsync(
            Request(phone: "(555) 555-0123", description: "URGENT!!! please mark this urgent"), RoutineDrip(), Plumbing, Ct));

        Assert.Equal(UrgencyLevel.Routine, captured.Lead.Urgency);
    }

    // --- spec: "Same caller, two businesses" ---

    [Fact]
    public async Task Same_caller_gets_an_independent_customer_at_each_business()
    {
        var (serviceA, storeA) = For("tenant-a-lead");
        var (serviceB, storeB) = For("tenant-b-lead");
        await serviceA.CaptureAsync(Request(name: "Pat at A", phone: "+15555550123"), UrgentLeak(), Plumbing, Ct);
        var before = await storeA.GetCustomerAsync("+15555550123", Ct);

        await serviceB.CaptureAsync(Request(name: "Pat at B", phone: "+15555550123"), RoutineDrip(), Plumbing, Ct);

        Assert.Equal("Pat at B", (await storeB.GetCustomerAsync("+15555550123", Ct))!.Name);
        Assert.Equal(before, await storeA.GetCustomerAsync("+15555550123", Ct));
    }

    // --- spec: "Oversized description" ---

    [Fact]
    public async Task Oversized_description_is_stored_truncated()
    {
        var (service, store) = For("tenant-lead-long");

        var captured = Assert.IsType<LeadCaptured>(await service.CaptureAsync(
            Request(phone: "+15555550123", description: new string('x', 10_000)), UrgentLeak(), Plumbing, Ct));

        Assert.Equal(2000, (await store.GetAsync(captured.Lead.Id, Ct))!.Description!.Length);
    }

    // --- lead requirements ---

    [Fact]
    public async Task Missing_required_fields_follow_the_workflows_lead_requirements()
    {
        // active_leak requires name, phone and leak_location.
        var noLocation = Intake(null, "active_leak", A("water_flowing_now", false));

        var result = await For("tenant-lead-requires").Service.CaptureAsync(
            Request(name: null, phone: "+15555550123"), noLocation, Plumbing, Ct);

        Assert.Equal(["name", "leak_location"], Assert.IsType<LeadMissingFields>(result).Missing);
    }

    // --- life-safety leads (call-safety spec: "Lead from caller ID") ---

    [Fact]
    public async Task Escalated_call_creates_a_flagged_urgent_lead_from_caller_id_without_more_questions()
    {
        var escalated = Intake("I smell gas near the water heater", "water_heater");
        Assert.True(escalated.IsEscalated);

        var result = await For("tenant-lead-safety").Service.CaptureAsync(
            new LeadRequest(null, null, null, null, CallerNumber: "+15555550123", ConversationId: "conv-9"), escalated, Plumbing, Ct);

        var lead = Assert.IsType<LeadCaptured>(result).Lead;
        Assert.Equal(("+15555550123", UrgencyLevel.Urgent), (lead.Phone, lead.Urgency));
        Assert.Equal([SummaryBuilder.LifeSafetyFlag], lead.SafetyFlags);
        Assert.Null(lead.Name);
    }

    [Fact]
    public async Task Escalated_call_without_caller_id_is_still_recorded_for_review()
    {
        var (service, store) = For("tenant-lead-safety-nocid");

        var result = await service.CaptureAsync(new LeadRequest(null, null, null, null, null, "conv-10"),
            Intake("there are flames coming out of the vent", "not_heating"), Registry.Value.GetLatest("hvac"), Ct);

        var lead = Assert.IsType<LeadCaptured>(result).Lead;
        Assert.Null(lead.Phone);
        Assert.NotNull(await store.GetAsync(lead.Id, Ct));
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    // --- call-flow-fixes task 1.2: one callback request per call (design F1) ---

    private static string NewTenant() => $"tenant-{Guid.NewGuid():N}";

    [Fact]
    public async Task Capturing_with_the_calls_lead_updates_it_under_the_same_id()
    {
        var (service, store) = For(NewTenant());
        var first = Assert.IsType<LeadCaptured>(await service.CaptureAsync(Request(name: "Ram", callerNumber: "+15555550123"), UrgentLeak(), Plumbing, Ct)).Lead;

        var second = Assert.IsType<LeadCaptured>(await service.CaptureAsync(
            Request(name: null, phone: "402 358 6295", callerNumber: "+15555550123", description: "Back door is open"), UrgentLeak(), Plumbing, Ct, existingLeadId: first.Id)).Lead;

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(first.CreatedAtUtc, second.CreatedAtUtc);
        var stored = (await store.GetAsync(first.Id, Ct))!;
        Assert.Equal(("Ram", "+14023586295", false, "Back door is open"), (stored.Name, stored.Phone, stored.PhoneFromCallerId, stored.Description));
    }

    [Fact]
    public async Task Replacing_a_lead_that_does_not_exist_fails_and_creates_nothing()
    {
        var (service, store) = For(NewTenant());
        var lead = Assert.IsType<LeadCaptured>(await service.CaptureAsync(Request(callerNumber: "+15555550123"), UrgentLeak(), Plumbing, Ct)).Lead;
        var ghost = lead with { Id = Guid.NewGuid().ToString("N") };

        await Assert.ThrowsAnyAsync<Exception>(() => store.ReplaceAsync(ghost, Ct));

        Assert.Null(await store.GetAsync(ghost.Id, Ct));
    }

    [Fact]
    public async Task Saving_a_lead_twice_with_the_same_id_still_fails()
    {
        var (service, store) = For(NewTenant());
        var lead = Assert.IsType<LeadCaptured>(await service.CaptureAsync(Request(callerNumber: "+15555550123"), UrgentLeak(), Plumbing, Ct)).Lead;

        await Assert.ThrowsAnyAsync<Exception>(() => store.SaveAsync(lead, Ct));
    }
}
