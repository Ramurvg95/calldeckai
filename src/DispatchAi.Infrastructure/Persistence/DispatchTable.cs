using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;

namespace DispatchAi.Infrastructure.Persistence;

/// <summary>
/// Schema of the single application table (design D7) and the idempotent <c>init-table</c> step that creates it.
/// </summary>
/// <remarks>
/// The client is a method parameter, not an injected dependency: only <c>TenantScopedTable</c> and
/// <c>PlatformTable</c> may inject <see cref="IAmazonDynamoDB"/> (design D6).
/// </remarks>
public static class DispatchTable
{
    public const string PartitionKey = "PK";
    public const string SortKey = "SK";
    public const string Gsi1Name = "GSI1";
    public const string Gsi1PartitionKey = "GSI1PK";
    public const string Gsi1SortKey = "GSI1SK";

    /// <summary>Epoch seconds; DynamoDB deletes the item some time after this (idempotency items, after 30 days).</summary>
    public const string TimeToLiveAttribute = "ExpiresAt";

    private static readonly TimeSpan ActivePollInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan ActiveTimeout = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Creates the table, GSI1 and TTL if they are missing. Safe to run repeatedly and concurrently. Throws if a table
    /// with this name exists with a different key schema, rather than silently using it.
    /// </summary>
    public static async Task EnsureCreatedAsync(IAmazonDynamoDB client, string tableName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);

        if (await DescribeOrNullAsync(client, tableName, cancellationToken) is null)
        {
            try
            {
                await client.CreateTableAsync(BuildCreateTableRequest(tableName), cancellationToken);
            }
            catch (ResourceInUseException)
            {
                // Another process created it between our describe and create; continue with that table.
            }
        }

        var table = await WaitUntilActiveAsync(client, tableName, cancellationToken);
        EnsureSchemaMatches(table);
        await EnsureTimeToLiveAsync(client, tableName, cancellationToken);
    }

    private static CreateTableRequest BuildCreateTableRequest(string tableName) => new()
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

    private static async Task<TableDescription?> DescribeOrNullAsync(
        IAmazonDynamoDB client, string tableName, CancellationToken cancellationToken)
    {
        try
        {
            return (await client.DescribeTableAsync(tableName, cancellationToken)).Table;
        }
        catch (ResourceNotFoundException)
        {
            return null;
        }
    }

    private static async Task<TableDescription> WaitUntilActiveAsync(
        IAmazonDynamoDB client, string tableName, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + ActiveTimeout;
        while (true)
        {
            var table = await DescribeOrNullAsync(client, tableName, cancellationToken);
            if (table?.TableStatus == TableStatus.ACTIVE)
            {
                return table;
            }

            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException(
                    $"Table '{tableName}' did not become ACTIVE within {ActiveTimeout.TotalSeconds:0} s (status: {table?.TableStatus?.Value ?? "missing"}).");
            }

            await Task.Delay(ActivePollInterval, cancellationToken);
        }
    }

    private static void EnsureSchemaMatches(TableDescription table)
    {
        // SDK v4 leaves unset collections null rather than empty.
        var gsi1 = (table.GlobalSecondaryIndexes ?? []).FirstOrDefault(i => i.IndexName == Gsi1Name);

        if (!HasKeys(table.KeySchema, PartitionKey, SortKey) || gsi1 is null || !HasKeys(gsi1.KeySchema, Gsi1PartitionKey, Gsi1SortKey))
        {
            throw new InvalidOperationException(
                $"Table '{table.TableName}' exists but does not have the expected schema " +
                $"({PartitionKey}/{SortKey} plus index {Gsi1Name} on {Gsi1PartitionKey}/{Gsi1SortKey}). " +
                "Delete it, or set DynamoDb:TableName to a different name.");
        }
    }

    private static bool HasKeys(List<KeySchemaElement>? keySchema, string hashKey, string rangeKey) =>
        keySchema is { Count: 2 }
        && keySchema.Any(k => k.AttributeName == hashKey && k.KeyType == KeyType.HASH)
        && keySchema.Any(k => k.AttributeName == rangeKey && k.KeyType == KeyType.RANGE);

    private static async Task EnsureTimeToLiveAsync(IAmazonDynamoDB client, string tableName, CancellationToken cancellationToken)
    {
        if (await IsTimeToLiveEnabledAsync(client, tableName, cancellationToken))
        {
            return;
        }

        try
        {
            await client.UpdateTimeToLiveAsync(new UpdateTimeToLiveRequest
            {
                TableName = tableName,
                TimeToLiveSpecification = new TimeToLiveSpecification { AttributeName = TimeToLiveAttribute, Enabled = true },
            }, cancellationToken);
        }
        catch (AmazonDynamoDBException)
        {
            // A concurrent run may have enabled it first ("TimeToLive is already enabled"); anything else is real.
            if (!await IsTimeToLiveEnabledAsync(client, tableName, cancellationToken))
            {
                throw;
            }
        }
    }

    private static async Task<bool> IsTimeToLiveEnabledAsync(IAmazonDynamoDB client, string tableName, CancellationToken cancellationToken)
    {
        var ttl = (await client.DescribeTimeToLiveAsync(new DescribeTimeToLiveRequest { TableName = tableName }, cancellationToken))
            .TimeToLiveDescription;

        var enabled = ttl?.TimeToLiveStatus == TimeToLiveStatus.ENABLED || ttl?.TimeToLiveStatus == TimeToLiveStatus.ENABLING;
        if (enabled && ttl!.AttributeName != TimeToLiveAttribute)
        {
            throw new InvalidOperationException(
                $"Table '{tableName}' has TTL enabled on '{ttl.AttributeName}', not '{TimeToLiveAttribute}'.");
        }

        return enabled;
    }
}
