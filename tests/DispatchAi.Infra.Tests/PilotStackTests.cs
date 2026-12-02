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
        var api = Directory.CreateTempSubdirectory("pilot-api-").FullName;
        File.WriteAllText(Path.Combine(api, "DispatchAi.Api.dll"), "stand-in");
        var web = Directory.CreateTempSubdirectory("pilot-web-").FullName;
        File.WriteAllText(Path.Combine(web, "index.html"), "<!doctype html>");
        var app = new App();
        return Template.FromStack(new PilotStack(app, PilotStack.Name, new PilotSettings(api, web), new StackProps { Env = new Amazon.CDK.Environment { Region = PilotStack.PilotRegion } }));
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

    /// <summary>The app's function (the others are CDK's own deploy-time helpers).</summary>
    private static System.Text.Json.JsonElement AppFunction() =>
        Resources("AWS::Lambda::Function").Single(f => f.GetProperty("Properties").TryGetProperty("Handler", out var h) && h.GetString() == "DispatchAi.Api");

    // spec "Looking at the template": the environment names settings, never secret values.
    [Fact]
    public void The_function_environment_holds_only_non_secret_settings()
    {
        var variables = AppFunction().GetProperty("Properties").GetProperty("Environment").GetProperty("Variables");

        Assert.Equal(
            ["ASPNETCORE_ENVIRONMENT", "Authentication__Schemes__Bearer__Authority", "Authentication__Schemes__Bearer__ValidAudiences__0", "DynamoDb__Region", "DynamoDb__TableName",
             "Notifications__DashboardBaseUrl", "Notifications__FromAddress", "Notifications__Sender", "Ssm__Path", "Vapi__PublicBaseUrl"],
            variables.EnumerateObject().Select(v => v.Name).Order(StringComparer.Ordinal));
        Assert.Equal(("Pilot", PilotStack.ParameterPath, "ses"),
            (variables.GetProperty("ASPNETCORE_ENVIRONMENT").GetString(), variables.GetProperty("Ssm__Path").GetString(), variables.GetProperty("Notifications__Sender").GetString()));
        Assert.Equal("us-east-2", variables.GetProperty("DynamoDb__Region").GetString()); // the app would otherwise look in us-east-1
        Assert.DoesNotMatch("(?i)secret|password|apikey|authtoken", variables.GetRawText());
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

        Assert.Equal(["ANY /api/{proxy+}", "GET /api/calendar/callback", "GET /health", "POST /webhooks/vapi"], routes);
        Synth().HasResourceProperties("AWS::ApiGatewayV2::Api", new Dictionary<string, object> { ["ProtocolType"] = "HTTP" });
        Synth().HasOutput("WebhookUrl", Match.ObjectLike(new Dictionary<string, object> { ["Description"] = "Vapi: the phone number's Server URL" }));
    }

    // ---------- task 1.3: sign-in, the gateway's token check, email and the website (design H4–H6) ----------

    private static System.Text.Json.JsonElement Properties(string type) => Resources(type).Single().GetProperty("Properties");

    [Fact]
    public void The_sign_in_pool_is_lite_with_verified_email_optional_mfa_and_kept()
    {
        Synth().HasResource("AWS::Cognito::UserPool", new Dictionary<string, object>
        {
            ["DeletionPolicy"] = "Retain",
            ["Properties"] = Match.ObjectLike(new Dictionary<string, object>
            {
                ["UserPoolTier"] = "LITE",
                ["UsernameAttributes"] = new[] { "email" },
                ["AutoVerifiedAttributes"] = new[] { "email" },
                ["MfaConfiguration"] = "OPTIONAL",
                ["EnabledMfas"] = new[] { "SOFTWARE_TOKEN_MFA" },
                ["DeletionProtection"] = "ACTIVE",
                ["AdminCreateUserConfig"] = new Dictionary<string, object> { ["AllowAdminCreateUserOnly"] = false },
            }),
        });
        // Lite has only the classic hosted page; managed login (version 2) is refused for Lite at deploy time.
        Synth().HasResourceProperties("AWS::Cognito::UserPoolDomain", new Dictionary<string, object> { ["ManagedLoginVersion"] = 1 });
        Synth().ResourceCountIs("AWS::Cognito::ManagedLoginBranding", 0);
    }

    // spec "Signing in": the code grant with PKCE, a public client, no password flows of its own.
    [Fact]
    public void The_dashboard_client_has_no_secret_and_only_the_code_grant()
    {
        var client = Properties("AWS::Cognito::UserPoolClient");

        Assert.False(client.GetProperty("GenerateSecret").GetBoolean());
        Assert.Equal(["code"], client.GetProperty("AllowedOAuthFlows").EnumerateArray().Select(f => f.GetString()));
        Assert.Equal(["ALLOW_REFRESH_TOKEN_AUTH"], client.GetProperty("ExplicitAuthFlows").EnumerateArray().Select(f => f.GetString()));
        Assert.Equal(["openid", "email", "profile"], client.GetProperty("AllowedOAuthScopes").EnumerateArray().Select(f => f.GetString()));
        Assert.Contains("/auth/callback", client.GetProperty("CallbackURLs").GetRawText(), StringComparison.Ordinal);
        Assert.Equal("ENABLED", client.GetProperty("PreventUserExistenceErrors").GetString());
    }

    // spec "A token from elsewhere": the gateway checks the issuer and the dashboard client before the function runs.
    [Fact]
    public void The_gateway_checks_cognito_tokens_on_the_api_except_the_calendar_redirect()
    {
        var authorizer = Properties("AWS::ApiGatewayV2::Authorizer");
        Assert.Equal("JWT", authorizer.GetProperty("AuthorizerType").GetString());
        Assert.Contains("https://cognito-idp.", authorizer.GetProperty("JwtConfiguration").GetProperty("Issuer").GetRawText(), StringComparison.Ordinal);
        Assert.Contains("UsersDashboard", authorizer.GetProperty("JwtConfiguration").GetProperty("Audience").GetRawText(), StringComparison.Ordinal);

        var routes = Resources("AWS::ApiGatewayV2::Route").Select(r => r.GetProperty("Properties"))
            .ToDictionary(r => r.GetProperty("RouteKey").GetString()!, r => r.TryGetProperty("AuthorizationType", out var t) ? t.GetString() : "NONE");
        Assert.Equal("JWT", routes["ANY /api/{proxy+}"]);
        Assert.Equal("NONE", routes["GET /api/calendar/callback"]);
        Assert.Equal("NONE", routes["POST /webhooks/vapi"]); // checked by its own secret
        Assert.Equal("NONE", routes["GET /health"]);
    }

    [Fact]
    public void The_website_bucket_is_private_and_read_only_by_cloudfront()
    {
        Synth().HasResourceProperties("AWS::S3::Bucket", new Dictionary<string, object>
        {
            ["PublicAccessBlockConfiguration"] = new Dictionary<string, object>
            {
                ["BlockPublicAcls"] = true, ["BlockPublicPolicy"] = true, ["IgnorePublicAcls"] = true, ["RestrictPublicBuckets"] = true,
            },
        });
        Synth().ResourceCountIs("AWS::CloudFront::OriginAccessControl", 1);
        var policy = Properties("AWS::S3::BucketPolicy").GetProperty("PolicyDocument").GetProperty("Statement").EnumerateArray().ToList();
        var reads = policy.Where(st => st.GetProperty("Effect").GetString() == "Allow" && st.GetRawText().Contains("s3:GetObject", StringComparison.Ordinal)).ToList();
        Assert.Contains(reads, st => st.GetProperty("Principal").GetRawText().Contains("cloudfront.amazonaws.com", StringComparison.Ordinal));
        Assert.DoesNotContain(policy, st => st.GetProperty("Effect").GetString() == "Allow" && st.GetProperty("Principal").GetRawText() is "\"*\"" or "{\"AWS\":\"*\"}");
        Assert.DoesNotContain("WebsiteConfiguration", Properties("AWS::S3::Bucket").GetRawText(), StringComparison.Ordinal);
    }

    // design H4: the API through the dashboard's own address, never cached, with the token passed on.
    [Fact]
    public void Api_calls_through_cloudfront_are_never_cached_and_keep_the_token()
    {
        const string cachingDisabled = "4135ea2d-6df8-44a3-9df3-4b5a84be39ad"; // AWS managed policy ids
        const string allViewerExceptHost = "b689b0a8-53d0-40ab-baf2-68738e2966ac";
        var config = Properties("AWS::CloudFront::Distribution").GetProperty("DistributionConfig");

        var api = Assert.Single(config.GetProperty("CacheBehaviors").EnumerateArray());
        Assert.Equal(("/api/*", cachingDisabled, allViewerExceptHost, "https-only"),
            (api.GetProperty("PathPattern").GetString(), api.GetProperty("CachePolicyId").GetString(), api.GetProperty("OriginRequestPolicyId").GetString(), api.GetProperty("ViewerProtocolPolicy").GetString()));
        Assert.Contains("POST", api.GetProperty("AllowedMethods").EnumerateArray().Select(m => m.GetString()));

        var site = config.GetProperty("DefaultCacheBehavior");
        Assert.Equal("redirect-to-https", site.GetProperty("ViewerProtocolPolicy").GetString());
        Assert.Equal("viewer-request", Assert.Single(site.GetProperty("FunctionAssociations").EnumerateArray()).GetProperty("EventType").GetString());
        Assert.False(config.TryGetProperty("CustomErrorResponses", out _)); // they would hide the API's real 403 and 404
    }

    // design H5, spec "A bug tries another table" for email: the function sends only from the verified sender.
    [Fact]
    public void Email_goes_only_from_the_verified_sender()
    {
        Synth().HasResourceProperties("AWS::SES::EmailIdentity", new Dictionary<string, object> { ["EmailIdentity"] = new Dictionary<string, object> { ["Ref"] = "SenderEmail" } });
        var send = Assert.Single(Statements(), s => s.Actions.Contains("ses:SendEmail"));
        Assert.Equal(["ses:SendEmail"], send.Actions);
        var statement = Resources("AWS::IAM::Policy")
            .SelectMany(p => p.GetProperty("Properties").GetProperty("PolicyDocument").GetProperty("Statement").EnumerateArray())
            .Single(st => st.GetRawText().Contains("ses:SendEmail", StringComparison.Ordinal));
        Assert.Equal("{\"Ref\":\"SenderEmail\"}", statement.GetProperty("Condition").GetProperty("StringEquals").GetProperty("ses:FromAddress").GetRawText());
    }

    // domain-email spec "Sender on the domain": no address identity; still only the configured sender may be used.
    [Fact]
    public void A_sender_on_a_verified_domain_needs_no_identity_and_keeps_the_from_condition()
    {
        var api = Directory.CreateTempSubdirectory("pilot-api-").FullName;
        File.WriteAllText(Path.Combine(api, "DispatchAi.Api.dll"), "stand-in");
        var web = Directory.CreateTempSubdirectory("pilot-web-").FullName;
        File.WriteAllText(Path.Combine(web, "index.html"), "<!doctype html>");
        var template = Template.FromStack(new PilotStack(new App(), PilotStack.Name, new PilotSettings(api, web, SenderOnVerifiedDomain: true),
            new StackProps { Env = new Amazon.CDK.Environment { Region = PilotStack.PilotRegion } }));

        template.ResourceCountIs("AWS::SES::EmailIdentity", 0);
        template.HasParameter("SenderEmail", Match.ObjectLike(new Dictionary<string, object> { ["Type"] = "String" }));
        var json = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(template.ToJSON())).RootElement;
        var statement = json.GetProperty("Resources").EnumerateObject().Select(r => r.Value)
            .Where(r => r.GetProperty("Type").GetString() == "AWS::IAM::Policy")
            .SelectMany(p => p.GetProperty("Properties").GetProperty("PolicyDocument").GetProperty("Statement").EnumerateArray())
            .Single(st => st.GetRawText().Contains("ses:SendEmail", StringComparison.Ordinal));
        Assert.Equal("{\"Ref\":\"SenderEmail\"}", statement.GetProperty("Condition").GetProperty("StringEquals").GetProperty("ses:FromAddress").GetRawText());
        Synth().ResourceCountIs("AWS::SES::EmailIdentity", 1); // the default keeps the single-address identity
    }

    // spec "Looking at the template": /config.json holds public sign-in values only.
    [Fact]
    public void The_dashboard_config_has_only_public_sign_in_values()
    {
        var deployment = Properties("Custom::CDKBucketDeployment");
        var markers = deployment.GetProperty("SourceMarkers").GetRawText();

        Assert.Contains("UsersDashboard", markers, StringComparison.Ordinal); // the client id
        Assert.DoesNotMatch("(?i)secret|password|BudgetEmail|SenderEmail", markers);
        Synth().HasOutput("DashboardUrl", Match.AnyValue());
        Synth().HasOutput("UserPoolId", Match.AnyValue());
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
