using Amazon.CDK;
using Amazon.CDK.Assertions;
using DispatchAi.Infra;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.Infra.Tests;

/// <summary>deploy-aws-pilot task 1.1 (design H1, H9): the synthesized template, checked offline.</summary>
public sealed class PilotStackTests
{
    private static readonly Lazy<Template> Pilot = new(() =>
    {
        // A stand-in for the published API: the template only needs a folder to hash.
        var asset = Directory.CreateTempSubdirectory("pilot-api-").FullName;
        File.WriteAllText(Path.Combine(asset, "DispatchAi.Api.dll"), "stand-in");
        var app = new App();
        return Template.FromStack(new PilotStack(app, PilotStack.Name, new PilotSettings(asset), new StackProps { Env = new Amazon.CDK.Environment { Region = PilotStack.PilotRegion } }));
    });

    private static System.Text.Json.JsonElement Json() =>
        System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(Synth().ToJSON())).RootElement;

    private static IEnumerable<System.Text.Json.JsonElement> Resources(string type) =>
        Json().GetProperty("Resources").EnumerateObject().Select(r => r.Value).Where(r => r.GetProperty("Type").GetString() == type);

    /// <summary>Every IAM policy statement in the template, as (actions, resources as raw JSON).</summary>
    private static List<(string[] Actions, string Resources)> Statements() =>
        [.. Resources("AWS::IAM::Policy")
            .SelectMany(p => p.GetProperty("Properties").GetProperty("PolicyDocument").GetProperty("Statement").EnumerateArray())
            .Select(st => (
                st.GetProperty("Action").ValueKind == System.Text.Json.JsonValueKind.Array
                    ? st.GetProperty("Action").EnumerateArray().Select(a => a.GetString()!).ToArray()
                    : [st.GetProperty("Action").GetString()!],
                st.GetProperty("Resource").GetRawText()))];

    private static Template Synth() => Pilot.Value;

    [Fact]
    public void The_table_has_the_same_keys_index_and_ttl_as_init_table()
    {
        Synth().HasResourceProperties("AWS::DynamoDB::Table", new Dictionary<string, object>
        {
            ["KeySchema"] = new object[]
            {
                new Dictionary<string, object> { ["AttributeName"] = DispatchTable.PartitionKey, ["KeyType"] = "HASH" },
                new Dictionary<string, object> { ["AttributeName"] = DispatchTable.SortKey, ["KeyType"] = "RANGE" },
            },
            ["BillingMode"] = "PAY_PER_REQUEST",
            ["TimeToLiveSpecification"] = new Dictionary<string, object> { ["AttributeName"] = DispatchTable.TimeToLiveAttribute, ["Enabled"] = true },
            ["GlobalSecondaryIndexes"] = new object[]
            {
                new Dictionary<string, object>
                {
                    ["IndexName"] = DispatchTable.Gsi1Name,
                    ["KeySchema"] = new object[]
                    {
                        new Dictionary<string, object> { ["AttributeName"] = DispatchTable.Gsi1PartitionKey, ["KeyType"] = "HASH" },
                        new Dictionary<string, object> { ["AttributeName"] = DispatchTable.Gsi1SortKey, ["KeyType"] = "RANGE" },
                    },
                    ["Projection"] = new Dictionary<string, object> { ["ProjectionType"] = "ALL" },
                },
            },
        });
    }

    // spec "Teardown": the data table remains.
    [Fact]
    public void The_table_is_kept_when_the_stack_is_removed_and_cannot_be_deleted_by_mistake()
    {
        Synth().HasResource("AWS::DynamoDB::Table", new Dictionary<string, object>
        {
            ["DeletionPolicy"] = "Retain",
            ["UpdateReplacePolicy"] = "Retain",
            ["Properties"] = Match.ObjectLike(new Dictionary<string, object>
            {
                ["DeletionProtectionEnabled"] = true,
                ["PointInTimeRecoverySpecification"] = new Dictionary<string, object> { ["PointInTimeRecoveryEnabled"] = true },
            }),
        });
    }

    // spec "Spending goes over the budget"
    [Fact]
    public void A_monthly_budget_emails_the_owner_at_80_percent_actual_and_100_percent_forecast()
    {
        var template = Synth();

        template.HasResourceProperties("AWS::Budgets::Budget", new Dictionary<string, object>
        {
            ["Budget"] = Match.ObjectLike(new Dictionary<string, object> { ["BudgetType"] = "COST", ["TimeUnit"] = "MONTHLY" }),
            ["NotificationsWithSubscribers"] = new object[]
            {
                Match.ObjectLike(new Dictionary<string, object> { ["Notification"] = Match.ObjectLike(new Dictionary<string, object> { ["NotificationType"] = "ACTUAL", ["Threshold"] = 80 }) }),
                Match.ObjectLike(new Dictionary<string, object> { ["Notification"] = Match.ObjectLike(new Dictionary<string, object> { ["NotificationType"] = "FORECASTED", ["Threshold"] = 100 }) }),
            },
        });

        // The address is a deploy-time parameter, so it is never a value in the template or the repository.
        template.HasParameter("BudgetEmail", Match.ObjectLike(new Dictionary<string, object> { ["Type"] = "String" }));
        var subscriber = new Dictionary<string, object> { ["SubscriptionType"] = "EMAIL", ["Address"] = new Dictionary<string, object> { ["Ref"] = "BudgetEmail" } };
        template.HasResourceProperties("AWS::Budgets::Budget", new Dictionary<string, object>
        {
            ["NotificationsWithSubscribers"] = Match.ArrayWith(new object[]
            {
                Match.ObjectLike(new Dictionary<string, object> { ["Subscribers"] = new object[] { subscriber } }),
            }),
        });
    }

    // ---------- task 1.2: the function and the HTTP API (design H2) ----------

    [Fact]
    public void The_function_is_dotnet_10_on_arm64_with_the_pilot_limits()
    {
        Synth().HasResourceProperties("AWS::Lambda::Function", new Dictionary<string, object>
        {
            ["Runtime"] = "dotnet10",
            ["Architectures"] = new[] { "arm64" },
            ["Handler"] = "DispatchAi.Api",
            ["MemorySize"] = 1024,
            ["Timeout"] = 10,
            ["ReservedConcurrentExecutions"] = 20,
        });
        Synth().HasResourceProperties("AWS::Logs::LogGroup", new Dictionary<string, object> { ["RetentionInDays"] = 14 });
    }

    // spec "Looking at the template": the environment names settings, never secret values.
    [Fact]
    public void The_function_environment_holds_only_non_secret_settings()
    {
        var variables = Resources("AWS::Lambda::Function").Single().GetProperty("Properties").GetProperty("Environment").GetProperty("Variables");

        Assert.Equal(["ASPNETCORE_ENVIRONMENT", "DynamoDb__TableName", "Ssm__Path", "Vapi__PublicBaseUrl"], variables.EnumerateObject().Select(v => v.Name).Order());
        Assert.Equal(("Pilot", PilotStack.ParameterPath), (variables.GetProperty("ASPNETCORE_ENVIRONMENT").GetString(), variables.GetProperty("Ssm__Path").GetString()));
        Assert.DoesNotMatch("(?i)secret|token|password|apikey", Json().GetProperty("Resources").GetRawText().Replace("checkSecretUsage", "", StringComparison.Ordinal));
    }

    // spec "A bug tries another table": the table and its index only, and the pilot's own parameters only.
    [Fact]
    public void The_function_may_use_only_its_table_and_its_parameters()
    {
        var statements = Statements();

        var data = Assert.Single(statements, s => s.Actions.Any(a => a.StartsWith("dynamodb:", StringComparison.Ordinal)));
        Assert.DoesNotContain("\"*\"", data.Resources, StringComparison.Ordinal);
        Assert.Contains("/index/*", data.Resources, StringComparison.Ordinal);
        Assert.Equal(["dynamodb:ConditionCheckItem", "dynamodb:DeleteItem", "dynamodb:GetItem", "dynamodb:PutItem", "dynamodb:Query", "dynamodb:UpdateItem"], data.Actions.Order());

        var parameters = Assert.Single(statements, s => s.Actions.Any(a => a.StartsWith("ssm:", StringComparison.Ordinal)));
        Assert.Equal(["ssm:GetParameter", "ssm:GetParameters", "ssm:GetParametersByPath"], parameters.Actions.Order());
        Assert.Contains(":parameter/dispatch-ai/pilot", parameters.Resources, StringComparison.Ordinal);
        Assert.Contains(":parameter/dispatch-ai/pilot/*", parameters.Resources, StringComparison.Ordinal);
        Assert.DoesNotContain("\"*\"", parameters.Resources, StringComparison.Ordinal);

        Assert.DoesNotContain(statements, s => s.Actions.Any(a => a == "*" || a.EndsWith(":*", StringComparison.Ordinal)));
    }

    [Fact]
    public void The_api_has_only_the_apps_own_routes_and_names_the_webhook_address()
    {
        var routes = Resources("AWS::ApiGatewayV2::Route").Select(r => r.GetProperty("Properties").GetProperty("RouteKey").GetString()).Order();

        Assert.Equal(["ANY /api/{proxy+}", "GET /health", "POST /webhooks/vapi"], routes);
        Synth().HasResourceProperties("AWS::ApiGatewayV2::Api", new Dictionary<string, object> { ["ProtocolType"] = "HTTP" });
        Synth().HasOutput("WebhookUrl", Match.ObjectLike(new Dictionary<string, object> { ["Description"] = "Vapi: the phone number's Server URL" }));
    }

    // design H9: nothing that costs money while idle.
    [Theory]
    [InlineData("AWS::EC2::VPC")]
    [InlineData("AWS::EC2::NatGateway")]
    [InlineData("AWS::EC2::Instance")]
    [InlineData("AWS::ElasticLoadBalancingV2::LoadBalancer")]
    [InlineData("AWS::ECS::Service")]
    [InlineData("AWS::Lambda::Alias")] // provisioned concurrency is set on an alias or a version
    [InlineData("AWS::Lambda::EventInvokeConfig")]
    public void There_is_no_always_on_resource(string type) => Synth().ResourceCountIs(type, 0);
}
