using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;

namespace DispatchAi.Infrastructure.Persistence;

/// <summary>Shape of the single DynamoDB table (design D7): generic keys, one secondary index, and TTL.</summary>
public static class DispatchTable
{
    public const string PartitionKey = "PK";
    public const string SortKey = "SK";

    /// <summary>Secondary index for "newest first" listings, such as a tenant's conversations (access pattern AP10).</summary>
    public const string Gsi1Name = "GSI1";
    public const string Gsi1PartitionKey = "GSI1PK";
    public const string Gsi1SortKey = "GSI1SK";

    /// <summary>Epoch-seconds attribute DynamoDB uses to delete expired items, such as idempotency records.</summary>
    public const string TimeToLiveAttribute = "ExpiresAt";

    public static CreateTableRequest CreateTableRequest(string tableName) => new()
    {
        TableName = tableName,
        BillingMode = BillingMode.PAY_PER_REQUEST,
        AttributeDefinitions =
        [
            new AttributeDefinition(PartitionKey, ScalarAttributeType.S),
            new AttributeDefinition(SortKey, ScalarAttributeType.S),
            new AttributeDefinition(Gsi1PartitionKey, ScalarAttributeType.S),
            new AttributeDefinition(Gsi1SortKey, ScalarAttributeType.S),
        ],
        KeySchema =
        [
            new KeySchemaElement(PartitionKey, KeyType.HASH),
            new KeySchemaElement(SortKey, KeyType.RANGE),
        ],
        GlobalSecondaryIndexes =
        [
            new GlobalSecondaryIndex
            {
                IndexName = Gsi1Name,
                KeySchema =
                [
                    new KeySchemaElement(Gsi1PartitionKey, KeyType.HASH),
                    new KeySchemaElement(Gsi1SortKey, KeyType.RANGE),
                ],
                Projection = new Projection { ProjectionType = ProjectionType.ALL },
            },
        ],
    };
}
