using System.Text.Json.Nodes;
using DispatchAi.Domain.Workflows;
using DispatchAi.Infrastructure.Workflows;

namespace DispatchAi.UnitTests.Workflows;

public sealed class TradeDefinitionLoaderTests
{
    // The design D15 example, completed into a valid file.
    private const string PlumbingJson = """
        {
          "trade": "plumbing", "version": 1,
          "categories": [{
            "id": "active_leak", "label": "Active water leak",
            "classifierHints": ["leak", "leaking", "dripping", "water coming", "flood"],
            "questions": [
              { "id": "leak_location", "text": "Where is the water coming from?", "type": "choice",
                "options": ["ceiling", "under_sink", "water_heater", "toilet", "wall_or_floor", "outside", "other"], "required": true },
              { "id": "water_flowing_now", "text": "Is water actively flowing or spreading right now?", "type": "boolean",
                "required": true, "safetyRelevant": true },
              { "id": "near_electrical", "text": "Is the water near any outlets, appliances, or the electrical panel?",
                "type": "boolean", "required": true, "safetyRelevant": true,
                "when": { "all": [ { "q": "water_flowing_now", "eq": true } ] } },
              { "id": "started_when", "text": "When did you first notice it?", "type": "text", "required": true }
            ],
            "urgency": [ { "when": { "all": [ { "q": "water_flowing_now", "eq": true } ] }, "level": "urgent" },
                         { "default": "soon" } ],
            "bookingPolicy": "offer_booking",
            "leadRequires": ["name", "phone", "leak_location"],
            "summaryFields": ["leak_location", "water_flowing_now", "near_electrical", "started_when"]
          }]
        }
        """;

    private const string HvacJson = """
        {
          "trade": "hvac", "version": 1,
          "categories": [{
            "id": "not_heating", "label": "Not heating",
            "classifierHints": ["no heat", "cold house"],
            "questions": [
              { "id": "fuel", "text": "Is your heating gas, electric, or something else?", "type": "choice",
                "options": ["gas", "electric", "oil", "other"], "required": true },
              { "id": "pilot_light", "text": "Can you see a small flame through the furnace window?", "type": "boolean",
                "required": false, "when": { "q": "fuel", "eq": "gas" } }
            ],
            "urgency": [ { "default": "soon" } ],
            "bookingPolicy": "offer_booking"
          }]
        }
        """;

    private static (TradeDefinition? Definition, IReadOnlyList<DefinitionError> Errors) Parse(string json, string source = "test.v1.json") =>
        TradeDefinitionLoader.Parse(json, source);

    private static string Mutate(string json, Action<JsonObject> change)
    {
        var root = JsonNode.Parse(json)!.AsObject();
        change(root);
        return root.ToJsonString();
    }

    private static JsonObject Category(JsonObject root) => root["categories"]![0]!.AsObject();

    private static JsonObject Question(JsonObject root, int index) => Category(root)["questions"]![index]!.AsObject();

    private static DefinitionError SingleError(string json)
    {
        var (definition, errors) = Parse(json);
        Assert.Null(definition);
        return Assert.Single(errors);
    }

    // --- valid definitions ---

    [Fact]
    public void Design_example_loads_and_maps_to_the_domain_model()
    {
        var (definition, errors) = Parse(PlumbingJson);

        Assert.Empty(errors);
        Assert.NotNull(definition);
        var category = Assert.Single(definition.Categories);
        Assert.Equal(["leak_location", "water_flowing_now", "near_electrical", "started_when"], category.Questions.Select(q => q.Id));
        Assert.Equal(AnswerType.Choice, category.Questions[0].Type);
        Assert.True(category.Questions[1].SafetyRelevant);
        var eq = Assert.IsType<EqCondition>(Assert.Single(Assert.IsType<AllCondition>(category.Questions[2].When).Conditions));
        Assert.Equal(("water_flowing_now", AnswerValue.Of(true)), (eq.QuestionId, eq.Value));
        Assert.Equal(UrgencyLevel.Urgent, Assert.Single(category.UrgencyRules).Level);
        Assert.Equal(UrgencyLevel.Soon, category.DefaultUrgency);
        Assert.Equal(BookingPolicy.OfferBooking, category.BookingPolicy);
    }

    [Fact]
    public void Leaf_condition_without_wrapper_and_optional_fields_load()
    {
        var (definition, errors) = Parse(HvacJson);

        Assert.Empty(errors);
        Assert.IsType<EqCondition>(definition!.Categories[0].Questions[1].When);
        Assert.Empty(definition.Categories[0].LeadRequires);
    }

    [Fact]
    public void Schema_reference_property_is_allowed() =>
        Assert.Empty(Parse(Mutate(PlumbingJson, r => r["$schema"] = "../schema/trade-definition.schema.json")).Errors);

    // --- structure (schema-level) ---

    [Fact]
    public void Unknown_property_is_rejected() =>
        Assert.Contains("colour", SingleError(Mutate(PlumbingJson, r => Question(r, 0)["colour"] = "red")).Message);

    [Fact]
    public void Missing_required_property_is_rejected() =>
        Assert.Contains("required", SingleError(Mutate(PlumbingJson, r => Question(r, 3).Remove("required"))).Message);

    [Fact]
    public void Unknown_enum_value_is_rejected() =>
        Assert.Contains("schema", SingleError(Mutate(PlumbingJson, r => Question(r, 3)["type"] = "number")).Message);

    [Fact]
    public void Version_as_string_is_rejected() =>
        Assert.Contains("schema", SingleError(Mutate(PlumbingJson, r => r["version"] = "1")).Message);

    [Fact]
    public void Malformed_json_is_rejected() =>
        Assert.Contains("schema", SingleError(PlumbingJson[..^10]).Message);

    // --- trade-intake spec: "Definition with a dangling condition is rejected" ---

    [Fact]
    public void Dangling_condition_names_trade_category_and_question()
    {
        var json = Mutate(HvacJson, r => Question(r, 1)["when"] = new JsonObject { ["q"] = "system_type_x", ["eq"] = "gas" });

        var error = SingleError(json);

        Assert.Equal(("hvac", "not_heating", "pilot_light"), (error.Trade, error.Category, error.Question));
        Assert.Contains("system_type_x", error.Message);
        Assert.Contains("trade 'hvac', category 'not_heating', question 'pilot_light'", error.ToString());
    }

    [Fact]
    public void Dangling_reference_in_urgency_rule_is_rejected() =>
        Assert.Contains("system_type_x", SingleError(Mutate(PlumbingJson, r =>
            Category(r)["urgency"]![0]!["when"] = new JsonObject { ["q"] = "system_type_x", ["answered"] = true })).Message);

    // --- condition language shape ---

    [Theory]
    [InlineData("""{ "q": "water_flowing_now", "eq": true, "answered": true }""", "exactly one")]
    [InlineData("""{ "q": "water_flowing_now", "equals": true }""", "unknown condition key")]
    [InlineData("""{ "q": "water_flowing_now", "answered": false }""", "must be true")]
    [InlineData("""{ "q": "leak_location", "in": [] }""", "non-empty array")]
    [InlineData("""{ "all": [] }""", "non-empty array")]
    [InlineData("""{ "q": "water_flowing_now", "eq": 1 }""", "true, false or a string")]
    [InlineData("""{ "eq": true }""", "needs 'q'")]
    [InlineData("""{ "not": { "q": "water_flowing_now" } }""", "exactly one")]
    public void Malformed_condition_is_rejected(string condition, string expected) =>
        Assert.Contains(expected, SingleError(Mutate(PlumbingJson, r => Question(r, 2)["when"] = JsonNode.Parse(condition))).Message);

    [Fact]
    public void Choice_value_that_is_not_an_option_is_rejected() =>
        Assert.Contains("not one of its options", SingleError(Mutate(HvacJson, r =>
            Question(r, 1)["when"] = new JsonObject { ["q"] = "fuel", ["eq"] = "propane" })).Message);

    [Fact]
    public void Boolean_question_compared_with_text_is_rejected() =>
        Assert.Contains("boolean question", SingleError(Mutate(PlumbingJson, r =>
            Question(r, 2)["when"] = new JsonObject { ["q"] = "water_flowing_now", ["eq"] = "yes" })).Message);

    // --- references between questions ---

    [Fact]
    public void Self_reference_is_rejected() =>
        Assert.Contains("its own answer", SingleError(Mutate(PlumbingJson, r =>
            Question(r, 2)["when"] = new JsonObject { ["q"] = "near_electrical", ["answered"] = true })).Message);

    [Fact]
    public void Condition_cycle_is_rejected()
    {
        var json = Mutate(PlumbingJson, r =>
        {
            Question(r, 1)["when"] = new JsonObject { ["q"] = "started_when", ["answered"] = true };
            Question(r, 3)["when"] = new JsonObject { ["q"] = "water_flowing_now", ["answered"] = true };
        });

        Assert.Contains("cycle", SingleError(json).Message);
    }

    [Fact]
    public void Unreachable_required_question_is_rejected()
    {
        var json = Mutate(PlumbingJson, r => Question(r, 2)["when"] = JsonNode.Parse(
            """{ "all": [ { "q": "water_flowing_now", "eq": true }, { "q": "water_flowing_now", "eq": false } ] }"""));

        var error = SingleError(json);

        Assert.Equal("near_electrical", error.Question);
        Assert.Contains("can never be asked", error.Message);
    }

    [Fact]
    public void Unreachable_check_considers_uncertain_and_unanswered_states()
    {
        // Satisfiable only when water_flowing_now is unanswered-or-uncertain and leak_location is unanswered.
        var json = Mutate(PlumbingJson, r => Question(r, 2)["when"] = JsonNode.Parse(
            """{ "all": [ { "not": { "q": "water_flowing_now", "eq": true } }, { "not": { "q": "leak_location", "answered": true } } ] }"""));

        Assert.Empty(Parse(json).Errors);
    }

    [Fact]
    public void Unreachable_optional_question_is_not_reported()
    {
        var json = Mutate(PlumbingJson, r =>
        {
            Question(r, 2)["required"] = false;
            Question(r, 2)["when"] = JsonNode.Parse(
                """{ "all": [ { "q": "water_flowing_now", "eq": true }, { "q": "water_flowing_now", "eq": false } ] }""");
        });

        Assert.Empty(Parse(json).Errors);
    }

    // --- ids ---

    [Fact]
    public void Duplicate_question_id_is_rejected() =>
        Assert.Contains("more than once", SingleError(Mutate(PlumbingJson, r =>
        {
            Question(r, 3)["id"] = "leak_location";
            Category(r)["summaryFields"] = new JsonArray("leak_location");
        })).Message);

    [Fact]
    public void Duplicate_category_id_is_rejected()
    {
        var json = Mutate(PlumbingJson, r => r["categories"]!.AsArray().Add(Category(r).DeepClone()));

        var error = SingleError(json);

        Assert.Equal("active_leak", error.Category);
        Assert.Contains("more than once", error.Message);
    }

    [Theory]
    [InlineData("Leak-Location")]
    [InlineData("1st")]
    [InlineData("")]
    public void Invalid_question_id_is_rejected(string id)
    {
        var json = Mutate(PlumbingJson, r =>
        {
            Question(r, 3)["id"] = id;
            Category(r)["summaryFields"] = new JsonArray("leak_location");
        });

        Assert.Contains("lowercase", SingleError(json).Message);
    }

    // --- trade-intake spec: "Unsafe instruction in a definition is rejected" ---

    [Fact]
    public void Unsafe_instruction_in_question_text_is_a_content_rule_violation()
    {
        var json = Mutate(PlumbingJson, r =>
        {
            r["trade"] = "electrical";
            Question(r, 3)["text"] = "Please open your panel and reset the breaker.";
        });

        var error = SingleError(json);

        Assert.Equal("started_when", error.Question);
        Assert.Contains("Content rule violation", error.Message);
        Assert.Contains("open", error.Message);
        Assert.Contains("reset", error.Message);
    }

    [Fact]
    public void Unsafe_instruction_in_category_label_is_rejected() =>
        Assert.Contains("Content rule violation", SingleError(Mutate(PlumbingJson, r => Category(r)["label"] = "Fix a leak")).Message);

    // --- other category rules ---

    [Fact]
    public void Missing_urgency_default_is_rejected() =>
        Assert.Contains("must end with", SingleError(Mutate(PlumbingJson, r => Category(r)["urgency"]!.AsArray().RemoveAt(1))).Message);

    [Fact]
    public void Urgency_default_that_is_not_last_is_rejected() =>
        Assert.Contains("must be the last", SingleError(Mutate(PlumbingJson, r =>
        {
            var urgency = Category(r)["urgency"]!.AsArray();
            var rule = urgency[0]!.DeepClone();
            urgency.Add(rule);
        })).Message);

    [Fact]
    public void Urgency_rule_without_level_is_rejected() =>
        Assert.Contains("both 'when' and 'level'", SingleError(Mutate(PlumbingJson, r =>
            Category(r)["urgency"]![0]!.AsObject().Remove("level"))).Message);

    [Fact]
    public void Unknown_lead_requirement_is_rejected() =>
        Assert.Contains("'email'", SingleError(Mutate(PlumbingJson, r => Category(r)["leadRequires"]!.AsArray().Add("email"))).Message);

    [Fact]
    public void Unknown_summary_field_is_rejected() =>
        Assert.Contains("'diagnosis'", SingleError(Mutate(PlumbingJson, r => Category(r)["summaryFields"]!.AsArray().Add("diagnosis"))).Message);

    [Fact]
    public void Choice_question_without_options_is_rejected() =>
        Assert.Contains("at least two options", SingleError(Mutate(PlumbingJson, r => Question(r, 0)["options"] = new JsonArray("ceiling"))).Message);

    [Fact]
    public void Options_on_a_boolean_question_are_rejected() =>
        Assert.Contains("Only choice questions", SingleError(Mutate(PlumbingJson, r => Question(r, 1)["options"] = new JsonArray("yes", "no"))).Message);

    [Fact]
    public void Category_without_classifier_hints_is_rejected() =>
        Assert.Contains("classifier hint", SingleError(Mutate(PlumbingJson, r => Category(r)["classifierHints"] = new JsonArray())).Message);

    [Fact]
    public void Every_problem_is_reported_not_just_the_first()
    {
        var json = Mutate(PlumbingJson, r =>
        {
            Question(r, 2)["when"] = new JsonObject { ["q"] = "system_type_x", ["answered"] = true };
            Question(r, 3)["text"] = "Can you reset it?";
            Category(r)["summaryFields"]!.AsArray().Add("nope");
        });

        Assert.Equal(3, Parse(json).Errors.Count);
    }

    // --- folders ---

    [Fact]
    public void Folder_of_valid_files_loads_all_definitions()
    {
        using var folder = new TempFolder(("plumbing.v1.json", PlumbingJson), ("hvac.v1.json", HvacJson));

        var definitions = TradeDefinitionLoader.LoadDirectory(folder.Path);

        Assert.Equal(["hvac", "plumbing"], definitions.Select(d => d.Trade));
    }

    [Fact]
    public void Misnamed_file_is_rejected()
    {
        using var folder = new TempFolder(("plumbing.json", PlumbingJson));

        var ex = Assert.Throws<DefinitionLoadException>(() => TradeDefinitionLoader.LoadDirectory(folder.Path));

        Assert.Contains("plumbing.v1.json", Assert.Single(ex.Errors).Message);
    }

    [Fact]
    public void Duplicate_trade_version_across_files_is_rejected()
    {
        using var folder = new TempFolder(("plumbing.v1.json", PlumbingJson), ("plumbing.v1.copy.json", PlumbingJson));

        var ex = Assert.Throws<DefinitionLoadException>(() => TradeDefinitionLoader.LoadDirectory(folder.Path));

        Assert.Contains(ex.Errors, e => e.Message.Contains("more than once"));
    }

    [Fact]
    public void Errors_from_every_file_are_reported_together()
    {
        using var folder = new TempFolder(
            ("plumbing.v1.json", Mutate(PlumbingJson, r => Question(r, 3)["text"] = "Can you test it?")),
            ("hvac.v1.json", Mutate(HvacJson, r => Question(r, 1)["when"] = new JsonObject { ["q"] = "system_type_x", ["answered"] = true })));

        var ex = Assert.Throws<DefinitionLoadException>(() => TradeDefinitionLoader.LoadDirectory(folder.Path));

        Assert.Equal(["hvac.v1.json", "plumbing.v1.json"], ex.Errors.Select(e => e.Source).Order());
        Assert.Contains("system_type_x", ex.Message);
    }

    [Fact]
    public void Empty_or_missing_folder_is_rejected()
    {
        using var folder = new TempFolder();

        Assert.Throws<DefinitionLoadException>(() => TradeDefinitionLoader.LoadDirectory(folder.Path));
        Assert.Throws<DefinitionLoadException>(() => TradeDefinitionLoader.LoadDirectory(System.IO.Path.Combine(folder.Path, "missing")));
    }

    private sealed class TempFolder : IDisposable
    {
        public TempFolder(params (string Name, string Content)[] files)
        {
            Path = Directory.CreateTempSubdirectory("dispatch-defs-").FullName;
            foreach (var (name, content) in files)
            {
                File.WriteAllText(System.IO.Path.Combine(Path, name), content);
            }
        }

        public string Path { get; }

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
