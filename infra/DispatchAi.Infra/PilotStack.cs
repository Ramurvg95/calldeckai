using Amazon.CDK;
using Amazon.CDK.AWS.Budgets;
using Amazon.CDK.AWS.DynamoDB;
using Constructs;
using Attribute = Amazon.CDK.AWS.DynamoDB.Attribute;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.Infra;

/// <summary>
/// The pilot (deploy-aws-pilot design H1): the data table, kept when the stack is removed, and the budget alarm. The
/// function, API, sign-in and website are added by tasks 1.2 and 1.3.
/// </summary>
public sealed class PilotStack : Stack
{
    public const string Name = "DispatchAiPilot";
    public const string PilotRegion = "us-east-1";

    public PilotStack(Construct scope, string id, IStackProps? props = null)
        : base(scope, id, props)
    {
        Table = DataTable();
        CostAlarm();
    }

    /// <summary>The single table, with the same keys, index and TTL as <c>init-table</c> (ADR 0007).</summary>
    public Table Table { get; }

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
