using DispatchAi.Infrastructure;
using DispatchAi.Infrastructure.Telephony.Vapi;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DispatchAi.UnitTests.Assistant;

/// <summary>Smoother-call-turns task 1.2: invalid voice settings stop startup, as invalid safety rules do.</summary>
public sealed class VoiceSettingsStartupTests
{
    private static IServiceCollection Register(Dictionary<string, string?> settings) =>
        new ServiceCollection().AddDispatchAiInfrastructure(
            new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), requireReviewedSafetyRules: false);

    [Fact]
    public void Default_settings_register_the_platform_key_terms()
    {
        using var services = Register([]).BuildServiceProvider();

        var terms = services.GetRequiredService<VapiKeyTerms>().Terms;

        Assert.Contains("sparks", terms);
        Assert.Contains("water heater", terms);
    }

    [Fact]
    public void Configured_extra_key_terms_replace_the_defaults()
    {
        using var services = Register(new() { ["Vapi:Assistant:Transcriber:ExtraKeyTerms:0"] = "backflow preventer" }).BuildServiceProvider();

        var terms = services.GetRequiredService<VapiKeyTerms>().Terms;

        Assert.Contains("backflow preventer", terms);
        Assert.DoesNotContain("water heater", terms);
    }

    [Theory]
    [InlineData("Vapi:Assistant:Transcriber:EndpointingMs", "5", "EndpointingMs must be 10-500")]
    [InlineData("Vapi:Assistant:Transcriber:ExtraKeyTerms:0", "pipes:5", "is not a key term")]
    public void Invalid_voice_settings_stop_startup(string key, string value, string expected) =>
        Assert.Contains(expected, Assert.Throws<InvalidOperationException>(() => Register(new() { [key] = value })).Message, StringComparison.Ordinal);

    // assistant-voice: spec "Speed out of range", "Another provider", and the other limits.
    [Theory]
    [InlineData("Vapi:Assistant:Voice:Speed", "3", "Vapi:Assistant:Voice:Speed must be 0.25-2 (was 3)")]
    [InlineData("Vapi:Assistant:Voice:Speed", "0.1", "Vapi:Assistant:Voice:Speed must be 0.25-2")]
    [InlineData("Vapi:Assistant:Voice:Provider", "azure", "Vapi:Assistant:Voice:Provider must be 'vapi'")]
    [InlineData("Vapi:Assistant:Voice:VoiceId", " ", "Vapi:Assistant:Voice:VoiceId must name a Vapi voice")]
    [InlineData("Vapi:Assistant:Voice:Version", "3", "Vapi:Assistant:Voice:Version must be 1, 2 or latest (was '3')")]
    public void An_invalid_voice_stops_startup(string key, string value, string expected)
    {
        var settings = new Dictionary<string, string?> { ["Vapi:Assistant:Voice:VoiceId"] = "Naina", [key] = value };

        Assert.Contains(expected, Assert.Throws<InvalidOperationException>(() => Register(settings)).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("1")]
    [InlineData("2")]
    [InlineData("latest")]
    public void A_valid_voice_starts(string version) =>
        Register(new() { ["Vapi:Assistant:Voice:VoiceId"] = "Naina", ["Vapi:Assistant:Voice:Version"] = version, ["Vapi:Assistant:Voice:Speed"] = "0.25" }); // no throw

    [Fact]
    public void Too_many_key_terms_stop_startup()
    {
        var settings = Enumerable.Range(0, 40).ToDictionary(
            i => $"Vapi:Assistant:Transcriber:ExtraKeyTerms:{i}", i => (string?)("trade word " + (char)('a' + (i % 26)) + new string('x', i / 26)));

        Assert.Contains("at most 50 are allowed", Assert.Throws<InvalidOperationException>(() => Register(settings)).Message, StringComparison.Ordinal);
    }

    // --- task 2.1: tool messages ---

    [Theory]
    [InlineData("4000")] // the default budget
    [InlineData("50")]
    public void A_delayed_message_at_or_beyond_the_budget_stops_startup(string delay) =>
        Assert.Contains("DelayedAfterMs must be at least 100 and below the tool budget of 4000 ms",
            Assert.Throws<InvalidOperationException>(() => Register(new() { ["Vapi:Assistant:ToolMessages:capture_lead:DelayedAfterMs"] = delay })).Message,
            StringComparison.Ordinal);

    [Fact]
    public void The_budget_is_the_webhooks()
    {
        Register(new() { ["Vapi:ToolBudgetMilliseconds"] = "6000", ["Vapi:Assistant:ToolMessages:capture_lead:DelayedAfterMs"] = "5000" }); // no throw

        Assert.Throws<InvalidOperationException>(() => Register(new() { ["Vapi:ToolBudgetMilliseconds"] = "1000", ["Vapi:Assistant:ToolMessages:capture_lead:DelayedAfterMs"] = "1000" }));
    }

    [Theory]
    [InlineData(4000, 2500)]
    [InlineData(1000, 625)]
    public void Unset_delays_follow_the_tool_budget(int budget, int delay)
    {
        using var services = Register(new() { ["Vapi:ToolBudgetMilliseconds"] = budget.ToString(System.Globalization.CultureInfo.InvariantCulture) }).BuildServiceProvider();

        var options = services.GetRequiredService<Microsoft.Extensions.Options.IOptions<VapiAssistantOptions>>().Value;

        Assert.All(options.ToolMessages.Values, m => Assert.Equal(delay, m.DelayedAfterMs));
    }

    [Fact]
    public void Overriding_one_message_keeps_the_others()
    {
        var options = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Vapi:Assistant:ToolMessages:intake_update:Start"] = "Okay." })
            .Build().GetSection(VapiAssistantOptions.SectionName).Get<VapiAssistantOptions>()!;

        Assert.Equal(("Okay.", "Thanks, just a moment.", (int?)null),
            (options.ToolMessages["intake_update"].Start, options.ToolMessages["intake_update"].Delayed, options.ToolMessages["intake_update"].DelayedAfterMs));
        Assert.Equal("Let me check the schedule.", options.ToolMessages["check_availability"].Start);
    }

    [Fact]
    public void A_missing_tool_message_stops_startup()
    {
        var options = new VapiAssistantOptions();
        options.ToolMessages.Remove("transfer_to_person");

        Assert.Contains("ToolMessages:transfer_to_person is missing",
            Assert.Throws<InvalidOperationException>(() => VapiVoiceSettings.Validate(options, 4000)).Message, StringComparison.Ordinal);
    }

    // --- tasks 2.2 and 2.3 ---

    [Theory]
    [InlineData("Vapi:Assistant:SilencePrompt:TimeoutSeconds", "1", "SilencePrompt needs")]
    [InlineData("Vapi:Assistant:SilencePrompt:MaxCount", "11", "SilencePrompt needs")]
    [InlineData("Vapi:Assistant:StartSpeaking:WaitSeconds", "6", "StartSpeaking needs")]
    [InlineData("Vapi:Assistant:StartSpeaking:OnNoPunctuationSeconds", "3.5", "StartSpeaking needs")]
    [InlineData("Vapi:Assistant:SmartEndpointing", "magic", "must be 'livekit' or unset")]
    public void Invalid_turn_settings_stop_startup(string key, string value, string expected) =>
        Assert.Contains(expected, Assert.Throws<InvalidOperationException>(() => Register(new() { [key] = value })).Message, StringComparison.Ordinal);
}
