using System.Text.Json.Nodes;
using DispatchAi.Domain.Safety;
using DispatchAi.Domain.Workflows;
using DispatchAi.Infrastructure.Safety;
using DispatchAi.Infrastructure.Workflows;

namespace DispatchAi.UnitTests.Safety;

public sealed class SafetyRulesTests
{
    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "DispatchAi.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Repository root (DispatchAi.slnx) not found.");
    }

    private static readonly string ShippedRulesFile = Path.Combine(RepositoryRoot(), "workflows", "safety-rules.v1.json");

    private static readonly IReadOnlyDictionary<string, bool> Questions = SafetyRulesLoader.SafetyQuestions(
        TradeDefinitionLoader.LoadDirectory(Path.Combine(RepositoryRoot(), "workflows", "trades")));

    private static SafetyRuleSet Shipped() => SafetyRulesLoader.Load(ShippedRulesFile, Questions, requireReview: false);

    private static string ShippedJson(Action<JsonObject>? change = null)
    {
        var root = JsonNode.Parse(File.ReadAllText(ShippedRulesFile))!.AsObject();
        change?.Invoke(root);
        return root.ToJsonString();
    }

    private static JsonObject Rule(JsonObject root, string id) =>
        root["rules"]!.AsArray().Single(r => (string?)r!["id"] == id)!.AsObject();

    private static IReadOnlyList<string> Errors(string json) => SafetyRulesLoader.Parse(json, Questions).Errors;

    private static void MarkAllReviewed(JsonObject root)
    {
        foreach (var rule in root["rules"]!.AsArray())
        {
            rule!["review"] = new JsonObject { ["reviewedBy"] = "Owner and licensed electrician", ["reviewedOn"] = "2026-11-15" };
        }
    }

    // --- the shipped file ---

    [Fact]
    public void Shipped_rules_load_and_cover_every_required_indicator() =>
        Assert.Equal(
            ["gas_odor", "carbon_monoxide", "fire_smoke", "electric_shock", "exposed_live_wiring", "electrical_arcing", "water_electrical_contact"],
            Shipped().Rules.Select(r => r.Id));

    [Fact]
    public void Shipped_rules_are_life_safety_and_have_valid_scripts()
    {
        var rules = Shipped();

        Assert.All(rules.Rules, r => Assert.Equal(SafetyLevel.LifeSafety, r.Level));
        Assert.All(rules.Scripts.Values, script => Assert.Empty(SafetyRuleSetValidator.ScriptProblems(script)));
    }

    [Fact]
    public void Gas_script_says_to_leave_and_call_911_or_the_gas_utility()
    {
        var rules = Shipped();
        var script = rules.Scripts[rules.Rules.Single(r => r.Id == "gas_odor").ScriptId];

        Assert.Contains("leave the building", script);
        Assert.Contains("911", script);
        Assert.Contains("gas utility", script);
    }

    // deploy-aws-pilot task 0.1: reviewed by the owner with a licensed professional on 2026-11-13 (docs/safety-policy.md).
    [Fact]
    public void Shipped_rules_are_all_reviewed()
    {
        Assert.Empty(SafetyRuleSetValidator.UnreviewedRules(Shipped()));
        Assert.All(JsonNode.Parse(File.ReadAllText(ShippedRulesFile))!["rules"]!.AsArray(), rule =>
        {
            Assert.False(string.IsNullOrWhiteSpace((string?)rule!["review"]!["reviewedBy"]));
            Assert.True(DateOnly.TryParseExact((string?)rule["review"]!["reviewedOn"], "yyyy-MM-dd", out _));
        });
    }

    // --- call-safety spec: "Unreviewed rules block non-development startup" ---

    [Fact]
    public void Unreviewed_rules_fail_when_review_is_required_and_name_the_rules()
    {
        var unreviewed = WriteTemp(ShippedJson(root =>
        {
            foreach (var rule in root["rules"]!.AsArray())
            {
                rule!["review"] = new JsonObject { ["reviewedBy"] = null, ["reviewedOn"] = null };
            }
        }));

        var ex = Assert.Throws<SafetyRulesLoadException>(() => SafetyRulesLoader.Load(unreviewed, Questions, requireReview: true));

        Assert.Contains("have not been reviewed", ex.Message);
        Assert.Contains("gas_odor", ex.Message);
        Assert.Contains("water_electrical_contact", ex.Message);
    }

    [Fact]
    public void Partly_reviewed_rules_name_only_the_unreviewed_ones()
    {
        var path = WriteTemp(ShippedJson(root =>
        {
            MarkAllReviewed(root);
            Rule(root, "fire_smoke")["review"] = new JsonObject { ["reviewedBy"] = "Owner", ["reviewedOn"] = null };
        }));

        var ex = Assert.Throws<SafetyRulesLoadException>(() => SafetyRulesLoader.Load(path, Questions, requireReview: true));

        Assert.Contains("fire_smoke", ex.Message);
        Assert.DoesNotContain("gas_odor", ex.Message);
    }

    [Fact]
    public void Reviewed_rules_load_when_review_is_required()
    {
        var path = WriteTemp(ShippedJson(MarkAllReviewed));

        Assert.Equal(7, SafetyRulesLoader.Load(path, Questions, requireReview: true).Rules.Count);
    }

    // --- call-safety spec: "Reassuring script is rejected" ---

    [Fact]
    public void Reassuring_script_is_a_content_rule_violation()
    {
        var errors = Errors(ShippedJson(root =>
            root["scripts"]!["fire_get_out"] = "It's probably nothing serious, but call 911 if you are worried."));

        var error = Assert.Single(errors);
        Assert.Contains("Script 'fire_get_out'", error);
        Assert.Contains("Content rule violation", error);
        Assert.Contains("must not reassure", error);
    }

    [Theory]
    [InlineData("Don't worry, just call 911.", "reassure")]
    [InlineData("You are safe now. Call 911 anyway.", "reassure")]
    [InlineData("It sounds like a failed igniter. Call 911.", "diagnose")]
    [InlineData("I can tell this is serious. Call 911.", "diagnose")]
    [InlineData("Open the panel and call 911.", "open, touch")]
    [InlineData("Leave the building now.", "call 911")]
    public void Unsafe_scripts_are_rejected(string script, string expected) =>
        Assert.Contains(expected, Assert.Single(Errors(ShippedJson(root => root["scripts"]!["fire_get_out"] = script))));

    // --- rule structure ---

    [Fact]
    public void Missing_script_is_rejected() =>
        Assert.Contains(Errors(ShippedJson(root => Rule(root, "fire_smoke")["scriptId"] = "no_such_script")),
            e => e.Contains("does not exist"));

    [Fact]
    public void Duplicate_rule_id_is_rejected() =>
        Assert.Contains(Errors(ShippedJson(root => Rule(root, "fire_smoke")["id"] = "gas_odor")),
            e => e.Contains("more than once"));

    [Fact]
    public void Rule_without_triggers_is_rejected() =>
        Assert.Contains(Errors(ShippedJson(root => Rule(root, "fire_smoke")["triggers"] = new JsonObject())),
            e => e.Contains("no triggers"));

    [Theory]
    [InlineData("smell.*gas")]
    [InlineData("Smell Gas")]
    [InlineData("smell  gas")]
    public void Phrases_must_be_plain_words(string phrase) =>
        Assert.Contains(Errors(ShippedJson(root => Rule(root, "gas_odor")["triggers"]!["phrases"]!.AsArray().Add(phrase))),
            e => e.Contains("plain lowercase words"));

    [Fact]
    public void Answer_trigger_on_unknown_question_is_rejected() =>
        Assert.Contains(Errors(ShippedJson(root =>
            Rule(root, "fire_smoke")["triggers"]!["answers"] = new JsonObject { ["q"] = "smoke_seen_x", ["eq"] = true })),
            e => e.Contains("'smoke_seen_x', which no trade defines"));

    [Fact]
    public void Answer_trigger_on_a_question_that_is_not_safety_relevant_is_rejected() =>
        Assert.Contains(Errors(ShippedJson(root =>
            Rule(root, "fire_smoke")["triggers"]!["answers"] = new JsonObject { ["q"] = "leak_location", ["eq"] = "ceiling" })),
            e => e.Contains("not marked safetyRelevant"));

    [Fact]
    public void Unused_script_is_rejected() =>
        Assert.Contains(Errors(ShippedJson(root => root["scripts"]!["spare"] = "Call 911 now.")),
            e => e.Contains("not used by any rule"));

    [Fact]
    public void Unknown_property_is_rejected() =>
        Assert.Contains(Errors(ShippedJson(root => Rule(root, "fire_smoke")["priority"] = 1)),
            e => e.Contains("schema"));

    // --- smoother-call-turns task 1.1: key terms (design S2) ---

    [Fact]
    public void Shipped_key_terms_include_the_danger_words() =>
        Assert.Superset(
            new HashSet<string>(["sparks", "arcing", "gas", "gas leak", "carbon monoxide", "smoke", "fire", "electric shock", "exposed wires", "outlet"]),
            new HashSet<string>(Shipped().KeyTerms));

    [Fact]
    public void Shipped_key_terms_leave_room_for_trade_words() =>
        Assert.InRange(Shipped().KeyTerms.Count, 1, SafetyRuleSetValidator.MaxKeyTerms - 10);

    [Fact]
    public void Missing_key_terms_are_rejected() =>
        Assert.Contains(Errors(ShippedJson(root => root.Remove("keyTerms"))), e => e.Contains("at least one key term"));

    [Theory]
    [InlineData("")]
    [InlineData("gas:2")] // Deepgram has no weights: this would be boosted literally
    [InlineData("1 alarm")]
    [InlineData("smoke, fire")]
    [InlineData("a very long key term that goes on and on and on")]
    public void Key_terms_must_be_short_plain_words(string term) =>
        Assert.Contains(Errors(ShippedJson(root => root["keyTerms"]!.AsArray().Add(term))), e => e.Contains("is not a key term"));

    [Fact]
    public void Duplicate_key_terms_are_rejected_whatever_their_case() =>
        Assert.Contains(Errors(ShippedJson(root => root["keyTerms"]!.AsArray().Add("SPARKS"))), e => e.Contains("listed more than once"));

    [Fact]
    public void More_than_fifty_key_terms_are_rejected() =>
        Assert.Contains(
            Errors(ShippedJson(root =>
            {
                foreach (var i in Enumerable.Range(0, 40))
                {
                    root["keyTerms"]!.AsArray().Add("term " + new string((char)('a' + (i % 26)), 1 + (i / 26)));
                }
            })),
            e => e.Contains("at most 50 key terms"));

    [Fact]
    public void Committed_safety_schema_matches_the_loader()
    {
        var path = Path.Combine(RepositoryRoot(), "workflows", "schema", "safety-rules.schema.json");
        var expected = TradeDefinitionJson.GenerateSafetyRulesSchema();

        if (Environment.GetEnvironmentVariable("DISPATCH_UPDATE_SCHEMA") == "1")
        {
            File.WriteAllText(path, expected);
        }

        Assert.True(File.Exists(path), $"{path} is missing. Run the tests once with DISPATCH_UPDATE_SCHEMA=1.");
        Assert.Equal(expected, File.ReadAllText(path).ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Content_rules_detect_reassurance_and_diagnosis()
    {
        Assert.NotEmpty(ContentRules.FindReassurance("it's probably nothing serious"));
        Assert.Equal(["nothing serious"], ContentRules.FindReassurance("This is nothing serious."));
        Assert.Empty(ContentRules.FindReassurance("Get everyone out now and call 911."));
        Assert.Equal(["it sounds like"], ContentRules.FindDiagnosis("It sounds like the thermocouple."));
    }

    private static string WriteTemp(string json)
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("dispatch-safety-").FullName, "safety-rules.v1.json");
        File.WriteAllText(path, json);
        return path;
    }
}
