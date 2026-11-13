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
        var app = new App();
        return Template.FromStack(new PilotStack(app, PilotStack.Name, new StackProps { Env = new Amazon.CDK.Environment { Region = PilotStack.PilotRegion } }));
    });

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

    // design H9: nothing that costs money while idle.
    [Theory]
    [InlineData("AWS::EC2::VPC")]
    [InlineData("AWS::EC2::NatGateway")]
    [InlineData("AWS::EC2::Instance")]
    [InlineData("AWS::ElasticLoadBalancingV2::LoadBalancer")]
    [InlineData("AWS::ECS::Service")]
    public void There_is_no_always_on_resource(string type) => Synth().ResourceCountIs(type, 0);
}
