using Amazon.CDK;
using Amazon.CDK.AWS.Apigatewayv2;
using Amazon.CDK.AWS.Budgets;
using Amazon.CDK.AWS.CloudFront;
using Amazon.CDK.AWS.CloudFront.Origins;
using Amazon.CDK.AWS.Cognito;
using Amazon.CDK.AWS.DynamoDB;
using Amazon.CDK.AWS.IAM;
using Amazon.CDK.AWS.Lambda;
using Amazon.CDK.AWS.Logs;
using Amazon.CDK.AWS.S3;
using Amazon.CDK.AWS.S3.Deployment;
using Amazon.CDK.AWS.SES;
using Amazon.CDK.AwsApigatewayv2Authorizers;
using Amazon.CDK.AwsApigatewayv2Integrations;
using Constructs;
using Attribute = Amazon.CDK.AWS.DynamoDB.Attribute;
using Distribution = Amazon.CDK.AWS.CloudFront.Distribution;
using Function = Amazon.CDK.AWS.Lambda.Function;
using FunctionProps = Amazon.CDK.AWS.Lambda.FunctionProps;
using HttpMethod = Amazon.CDK.AWS.Apigatewayv2.HttpMethod;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.Infra;

/// <summary>What the stack needs from outside: the published API (design H2) and the web build (H4).</summary>
/// <param name="ApiAssetPath">The folder of <c>dotnet publish</c> for linux-arm64 (cdk.json's build step writes it).</param>
/// <param name="WebAssetPath">The folder of <c>npm run build</c> (web/dist).</param>
/// <param name="SenderOnVerifiedDomain">The sender is on a domain verified in SES elsewhere (domain-email: the website stack
/// verifies calldeckai.com), so no address identity is made here.</param>
public sealed record PilotSettings(string ApiAssetPath, string WebAssetPath, bool SenderOnVerifiedDomain = false);

/// <summary>
/// The pilot (deploy-aws-pilot): the data table, kept when the stack is removed (H1), the API on one function behind an
/// HTTP API (H2), the dashboard on CloudFront (H4), email through SES (H5), sign-in with Cognito (H6), and the budget
/// alarm (H9).
/// </summary>
public sealed class PilotStack : Stack
{
    public const string Name = "DispatchAiPilot";
    public const string PilotRegion = "us-east-2"; // the organization allows only us-east-2 (design H11)

    /// <summary>The SSM path the function may read, and nothing else (design H3).</summary>
    public const string ParameterPath = "/dispatch-ai/pilot/";

    /// <summary>The DynamoDB calls the stores make (Get, Put, Update, Delete, Query and transactions).</summary>
    public static readonly string[] DataActions =
        ["dynamodb:GetItem", "dynamodb:PutItem", "dynamodb:UpdateItem", "dynamodb:DeleteItem", "dynamodb:Query", "dynamodb:ConditionCheckItem"];

    public PilotStack(Construct scope, string id, PilotSettings settings, IStackProps? props = null)
        : base(scope, id, props)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Table = DataTable();
        Function = ApiFunction(settings);
        Api = HttpApi();
        Website = Dashboard(out var webBucket);
        UserPool = SignIn(out var client, out var signInPage);
        Client = client;
        WebFiles(settings, webBucket, signInPage);
        ProtectApi();
        Email(settings.SenderOnVerifiedDomain);
        CostAlarm();
    }

    public Distribution Website { get; }

    public UserPool UserPool { get; }

    public UserPoolClient Client { get; }

    /// <summary>The dashboard's own address: https://xxxx.cloudfront.net (owner decision: no custom domain yet).</summary>
    private string DashboardUrl => "https://" + Website.DistributionDomainName;

    /// <summary>The single table, with the same keys, index and TTL as <c>init-table</c> (ADR 0007).</summary>
    public Table Table { get; }

    public Function Function { get; }

    public HttpApi Api { get; }

    private HttpLambdaIntegration? AppIntegration { get; set; }

    /// <summary>
    /// The whole ASP.NET Core app on one function (design H2): the same build as local, configured by environment and
    /// SSM. Its permissions are exactly the table, the pilot's parameters and its own logs.
    /// </summary>
    private Function ApiFunction(PilotSettings settings)
    {
        var logs = new LogGroup(this, "ApiLogs", new LogGroupProps
        {
            Retention = RetentionDays.TWO_WEEKS,
            RemovalPolicy = RemovalPolicy.DESTROY,
        });

        var function = new Function(this, "Api", new FunctionProps
        {
            Runtime = Runtime.DOTNET_10,
            Architecture = Architecture.ARM_64,
            Handler = "DispatchAi.Api", // AddAWSLambdaHosting: the assembly name is the handler
            Code = Code.FromAsset(settings.ApiAssetPath),
            MemorySize = 1024,
            Timeout = Duration.Seconds(10),
            ReservedConcurrentExecutions = 20, // a cost and abuse cap (ADR 0011)
            LogGroup = logs,
            Environment = new Dictionary<string, string>
            {
                ["ASPNETCORE_ENVIRONMENT"] = "Pilot",
                ["DynamoDb__TableName"] = Table.TableName,
                ["DynamoDb__Region"] = Region, // the table's region: the app's default is us-east-1
                ["Ssm__Path"] = ParameterPath,
            },
        });

        // Exactly the calls the app makes (no Scan, batch or stream reads): TransactWriteItems is authorized through
        // the item actions it contains, ConditionCheckItem included.
        function.AddToRolePolicy(new PolicyStatement(new PolicyStatementProps
        {
            Actions = DataActions,
            Resources = [Table.TableArn, Table.TableArn + "/index/*"],
        }));
        function.AddToRolePolicy(new PolicyStatement(new PolicyStatementProps
        {
            Actions = ["ssm:GetParametersByPath", "ssm:GetParameters", "ssm:GetParameter"],
            Resources =
            [
                Arn.Format(new ArnComponents { Service = "ssm", Resource = "parameter", ResourceName = ParameterPath.Trim('/') }, this),
                Arn.Format(new ArnComponents { Service = "ssm", Resource = "parameter", ResourceName = ParameterPath.TrimStart('/') + "*" }, this),
            ],
        }));
        return function;
    }

    /// <summary>
    /// The HTTP API (design H2). Only the app's own routes exist; anything else is a 404 at the gateway. The JWT
    /// authorizer on <c>/api/*</c> is added with the sign-in pool (task 1.3).
    /// </summary>
    private HttpApi HttpApi()
    {
        var integration = AppIntegration = new HttpLambdaIntegration("App", Function);
        var api = new HttpApi(this, "Http", new HttpApiProps { Description = "Dispatch AI pilot: webhooks and the dashboard API." });
        api.AddRoutes(new AddRoutesOptions { Path = "/webhooks/vapi", Methods = [HttpMethod.POST], Integration = integration });
        api.AddRoutes(new AddRoutesOptions { Path = "/health", Methods = [HttpMethod.GET], Integration = integration });

        // The tools of the assistant built per call call back here (ADR 0004); Vapi's Server URL is this plus /webhooks/vapi.
        Function.AddEnvironment("Vapi__PublicBaseUrl", api.ApiEndpoint);
        _ = new CfnOutput(this, "WebhookUrl", new CfnOutputProps { Value = api.ApiEndpoint + "/webhooks/vapi", Description = "Vapi: the phone number's Server URL" });
        return api;
    }

    private Table DataTable()
    {
        var table = new Table(this, "Data", new TableProps
        {
            PartitionKey = new Attribute { Name = DispatchTable.PartitionKey, Type = AttributeType.STRING },
            SortKey = new Attribute { Name = DispatchTable.SortKey, Type = AttributeType.STRING },
            BillingMode = BillingMode.PAY_PER_REQUEST,
            TimeToLiveAttribute = DispatchTable.TimeToLiveAttribute,

            // The data outlives the stack: `cdk destroy` keeps the table; deleting it is a separate owner step.
            RemovalPolicy = RemovalPolicy.RETAIN,
            DeletionProtection = true,
            PointInTimeRecoverySpecification = new PointInTimeRecoverySpecification { PointInTimeRecoveryEnabled = true },
        });
        table.AddGlobalSecondaryIndex(new GlobalSecondaryIndexProps
        {
            IndexName = DispatchTable.Gsi1Name,
            PartitionKey = new Attribute { Name = DispatchTable.Gsi1PartitionKey, Type = AttributeType.STRING },
            SortKey = new Attribute { Name = DispatchTable.Gsi1SortKey, Type = AttributeType.STRING },
            ProjectionType = ProjectionType.ALL,
        });
        _ = new CfnOutput(this, "TableName", new CfnOutputProps { Value = table.TableName, Description = "For grant-admin: DynamoDb:TableName" });
        return table;
    }

    /// <summary>
    /// The dashboard (design H4): the web build in a private bucket, read by CloudFront only (Origin Access Control),
    /// and <c>/api/*</c> passed to the HTTP API uncached, so the dashboard calls its own origin as it does locally.
    /// </summary>
    private Distribution Dashboard(out Bucket bucket)
    {
        bucket = new Bucket(this, "Web", new BucketProps
        {
            BlockPublicAccess = BlockPublicAccess.BLOCK_ALL,
            Encryption = BucketEncryption.S3_MANAGED,
            EnforceSSL = true,
            RemovalPolicy = RemovalPolicy.DESTROY, // only the web build: deploy puts it back
            AutoDeleteObjects = true,
        });

        // Paths without a file extension are the app's own pages (/menu, /join): they get index.html. This is a
        // function on the website only: distribution-wide error pages would also hide the API's real 403 and 404.
        var spaRoutes = new Amazon.CDK.AWS.CloudFront.Function(this, "SpaRoutes", new Amazon.CDK.AWS.CloudFront.FunctionProps
        {
            Runtime = FunctionRuntime.JS_2_0,
            Code = FunctionCode.FromInline(
                "function handler(event) { var r = event.request; if (r.uri.indexOf('.') === -1) { r.uri = '/index.html'; } return r; }"),
        });

        var apiDomain = Fn.Select(2, Fn.Split("/", Api.ApiEndpoint)); // https://<id>.execute-api.<region>.amazonaws.com
        var distribution = new Distribution(this, "Site", new DistributionProps
        {
            Comment = "Dispatch AI pilot dashboard",
            DefaultRootObject = "index.html",
            DefaultBehavior = new BehaviorOptions
            {
                Origin = S3BucketOrigin.WithOriginAccessControl(bucket),
                ViewerProtocolPolicy = ViewerProtocolPolicy.REDIRECT_TO_HTTPS,
                ResponseHeadersPolicy = ResponseHeadersPolicy.SECURITY_HEADERS,
                FunctionAssociations = [new FunctionAssociation { Function = spaRoutes, EventType = FunctionEventType.VIEWER_REQUEST }],
            },
            AdditionalBehaviors = new Dictionary<string, IBehaviorOptions>
            {
                ["/api/*"] = new BehaviorOptions
                {
                    Origin = new HttpOrigin(apiDomain, new HttpOriginProps { ProtocolPolicy = OriginProtocolPolicy.HTTPS_ONLY }),
                    ViewerProtocolPolicy = ViewerProtocolPolicy.HTTPS_ONLY,
                    AllowedMethods = AllowedMethods.ALLOW_ALL,
                    CachePolicy = CachePolicy.CACHING_DISABLED,
                    // Every viewer header but Host, so Authorization reaches the API's token check.
                    OriginRequestPolicy = OriginRequestPolicy.ALL_VIEWER_EXCEPT_HOST_HEADER,
                },
            },
        });

        _ = new CfnOutput(this, "DashboardUrl", new CfnOutputProps { Value = "https://" + distribution.DistributionDomainName, Description = "The dashboard" });
        return distribution;
    }

    /// <summary>
    /// Sign-in (design H6): a Cognito Lite pool with the classic hosted sign-in page, and a public client for the dashboard
    /// with the code grant and PKCE only. Kept when the stack is removed: members are linked by its user ids (sub).
    /// </summary>
    private UserPool SignIn(out UserPoolClient client, out string signInPage)
    {
        var domainPrefix = new CfnParameter(this, "AuthDomainPrefix", new CfnParameterProps
        {
            Type = "String",
            Description = "The sign-in page's prefix: https://<prefix>.auth.us-east-2.amazoncognito.com (globally unique).",
            AllowedPattern = "^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$",
        });

        var pool = new UserPool(this, "Users", new UserPoolProps
        {
            FeaturePlan = FeaturePlan.LITE,
            SelfSignUpEnabled = true, // an invited person creates an account from the join link; no membership, no data
            SignInAliases = new SignInAliases { Email = true },
            AutoVerify = new AutoVerifiedAttrs { Email = true },
            StandardAttributes = new StandardAttributes { Email = new StandardAttribute { Required = true, Mutable = true } },
            Mfa = Mfa.OPTIONAL,
            MfaSecondFactor = new MfaSecondFactor { Otp = true, Sms = false },
            AccountRecovery = AccountRecovery.EMAIL_ONLY,
            DeletionProtection = true,
            RemovalPolicy = RemovalPolicy.RETAIN,
        });

        var callback = DashboardUrl + "/auth/callback";
        client = pool.AddClient("Dashboard", new UserPoolClientOptions
        {
            GenerateSecret = false, // a browser app keeps no secret: PKCE instead
            PreventUserExistenceErrors = true,
            OAuth = new OAuthSettings
            {
                Flows = new OAuthFlows { AuthorizationCodeGrant = true },
                Scopes = [OAuthScope.OPENID, OAuthScope.EMAIL, OAuthScope.PROFILE],
                CallbackUrls = [callback],
                LogoutUrls = [DashboardUrl + "/"],
            },
            SupportedIdentityProviders = [UserPoolClientIdentityProvider.COGNITO],
            IdTokenValidity = Duration.Hours(1),
            AccessTokenValidity = Duration.Hours(1),
        });

        // Left unset, Cognito still allows password (SRP) and custom sign-in through its API with this public client id.
        // Only the hosted page signs people in; the client may only refresh.
        ((CfnUserPoolClient)client.Node.DefaultChild!).ExplicitAuthFlows = ["ALLOW_REFRESH_TOKEN_AUTH"];

        var domain = pool.AddDomain("SignInPage", new UserPoolDomainOptions
        {
            CognitoDomain = new CognitoDomainOptions { DomainPrefix = domainPrefix.ValueAsString },
            // Lite offers only the classic hosted page: Cognito refused managed login version 2 on the first deploy
            // ("not available for the LITE pricing tier"), design H6.
            ManagedLoginVersion = ManagedLoginVersion.CLASSIC_HOSTED_UI,
        });

        signInPage = "https://" + domain.DomainName + ".auth." + Aws.REGION + ".amazoncognito.com";
        _ = new CfnOutput(this, "UserPoolId", new CfnOutputProps { Value = pool.UserPoolId, Description = "Cognito: find your user's sub here for grant-admin" });
        return pool;
    }

    /// <summary>
    /// The web build and <c>/config.json</c> in one upload (design H4), so a new build never removes the config: what the
    /// dashboard needs to start sign-in, public values only.
    /// </summary>
    private void WebFiles(PilotSettings settings, Bucket bucket, string signInPage)
    {
        _ = new BucketDeployment(this, "WebFiles", new BucketDeploymentProps
        {
            DestinationBucket = bucket,
            Sources =
            [
                Source.Asset(settings.WebAssetPath),
                Source.JsonData(WebConfigFile, new Dictionary<string, object>
                {
                    ["auth"] = new Dictionary<string, object>
                    {
                        ["domain"] = signInPage,
                        ["clientId"] = Client.UserPoolClientId,
                        ["redirectUri"] = DashboardUrl + "/auth/callback",
                        ["logoutUri"] = DashboardUrl + "/",
                    },
                }),
            ],
            Distribution = Website,
            DistributionPaths = ["/*"],
        });
    }

    public const string WebConfigFile = "config.json";

    /// <summary>
    /// The gateway's token check (design H6): <c>/api/*</c> needs a Cognito ID token for the dashboard client. Google's
    /// calendar redirect is anonymous by design and is checked by the app (CalendarApi).
    /// </summary>
    private void ProtectApi()
    {
        var integration = AppIntegration!;
        var issuer = "https://cognito-idp." + Aws.REGION + ".amazonaws.com/" + UserPool.UserPoolId;
        var authorizer = new HttpJwtAuthorizer("Cognito", issuer, new HttpJwtAuthorizerProps { JwtAudience = [Client.UserPoolClientId] });
        Api.AddRoutes(new AddRoutesOptions { Path = "/api/{proxy+}", Methods = [HttpMethod.ANY], Integration = integration, Authorizer = authorizer });
        Api.AddRoutes(new AddRoutesOptions { Path = "/api/calendar/callback", Methods = [HttpMethod.GET], Integration = integration });

        // The app checks the same token again (ADR 0012): the same issuer and audience, no development keys.
        Function.AddEnvironment("Authentication__Schemes__Bearer__Authority", issuer);
        Function.AddEnvironment("Authentication__Schemes__Bearer__ValidAudiences__0", Client.UserPoolClientId);
        Function.AddEnvironment("Notifications__DashboardBaseUrl", DashboardUrl);
    }

    /// <summary>
    /// Email (design H5): one sender identity, verified by the link SES sends it. The function may send only from that
    /// address; in the SES sandbox recipients are identities too, hence identity/* with the From condition.
    /// </summary>
    private void Email(bool senderOnVerifiedDomain)
    {
        var sender = new CfnParameter(this, "SenderEmail", new CfnParameterProps
        {
            Type = "String",
            Description = "The address kitchen emails and invitations are sent from (SES verifies it).",
            AllowedPattern = @"^[^@\s]+@[^@\s]+\.[^@\s]+$",
        });
        if (!senderOnVerifiedDomain)
        {
            // A single address, verified by the link SES sends it; with a verified domain (domain-email) none is needed.
            _ = new EmailIdentity(this, "Sender", new EmailIdentityProps { Identity = Identity.Email(sender.ValueAsString) });
        }

        Function.AddToRolePolicy(new PolicyStatement(new PolicyStatementProps
        {
            Actions = ["ses:SendEmail"],
            Resources = [Arn.Format(new ArnComponents { Service = "ses", Resource = "identity", ResourceName = "*" }, this)],
            Conditions = new Dictionary<string, object> { ["StringEquals"] = new Dictionary<string, object> { ["ses:FromAddress"] = sender.ValueAsString } },
        }));
        Function.AddEnvironment("Notifications__Sender", "ses");
        Function.AddEnvironment("Notifications__FromAddress", sender.ValueAsString);
    }

    /// <summary>
    /// A monthly cost budget (design H9) that emails the owner at 80% of actual and 100% of forecast spend. The address is
    /// given at deploy time, so it is never in the repository.
    /// </summary>
    private void CostAlarm()
    {
        var email = new CfnParameter(this, "BudgetEmail", new CfnParameterProps
        {
            Type = "String",
            Description = "Where the budget alarm is emailed.",
            AllowedPattern = @"^[^@\s]+@[^@\s]+\.[^@\s]+$",
        });
        var limit = new CfnParameter(this, "MonthlyBudgetUsd", new CfnParameterProps
        {
            Type = "Number",
            Default = 10,
            MinValue = 1,
            Description = "The monthly AWS budget in US dollars.",
        });

        CfnBudget.NotificationWithSubscribersProperty Notify(string type, double percent) => new()
        {
            Notification = new CfnBudget.NotificationProperty
            {
                NotificationType = type,
                ComparisonOperator = "GREATER_THAN",
                Threshold = percent,
                ThresholdType = "PERCENTAGE",
            },
            Subscribers = new[] { new CfnBudget.SubscriberProperty { SubscriptionType = "EMAIL", Address = email.ValueAsString } },
        };

        _ = new CfnBudget(this, "MonthlyBudget", new CfnBudgetProps
        {
            Budget = new CfnBudget.BudgetDataProperty
            {
                BudgetName = "dispatch-ai-pilot",
                BudgetType = "COST",
                TimeUnit = "MONTHLY",
                BudgetLimit = new CfnBudget.SpendProperty { Amount = limit.ValueAsNumber, Unit = "USD" },
            },
            NotificationsWithSubscribers = new[] { Notify("ACTUAL", 80), Notify("FORECASTED", 100) },
        });
    }
}
