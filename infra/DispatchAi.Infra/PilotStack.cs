using Amazon.CDK;
using Amazon.CDK.AWS.Apigatewayv2;
using Amazon.CDK.AWS.Budgets;
using Amazon.CDK.AWS.DynamoDB;
using Amazon.CDK.AWS.IAM;
using Amazon.CDK.AWS.Lambda;
using Amazon.CDK.AWS.Logs;
using Amazon.CDK.AwsApigatewayv2Integrations;
using Constructs;
using Attribute = Amazon.CDK.AWS.DynamoDB.Attribute;
using HttpMethod = Amazon.CDK.AWS.Apigatewayv2.HttpMethod;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.Infra;

/// <summary>What the stack needs from outside: the published API (design H2).</summary>
/// <param name="ApiAssetPath">The folder of <c>dotnet publish</c> for linux-arm64 (cdk.json's build step writes it).</param>
public sealed record PilotSettings(string ApiAssetPath);

/// <summary>
/// The pilot (deploy-aws-pilot): the data table, kept when the stack is removed (H1), the API on one function behind an
/// HTTP API (H2), and the budget alarm (H9). Sign-in, email and the website are added by task 1.3.
/// </summary>
public sealed class PilotStack : Stack
{
    public const string Name = "DispatchAiPilot";
    public const string PilotRegion = "us-east-1";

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
        CostAlarm();
    }

    /// <summary>The single table, with the same keys, index and TTL as <c>init-table</c> (ADR 0007).</summary>
    public Table Table { get; }

    public Function Function { get; }

    public HttpApi Api { get; }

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
        var integration = new HttpLambdaIntegration("App", Function);
        var api = new HttpApi(this, "Http", new HttpApiProps { Description = "Dispatch AI pilot: webhooks and the dashboard API." });
        api.AddRoutes(new AddRoutesOptions { Path = "/webhooks/vapi", Methods = [HttpMethod.POST], Integration = integration });
        api.AddRoutes(new AddRoutesOptions { Path = "/health", Methods = [HttpMethod.GET], Integration = integration });
        api.AddRoutes(new AddRoutesOptions { Path = "/api/{proxy+}", Methods = [HttpMethod.ANY], Integration = integration });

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
