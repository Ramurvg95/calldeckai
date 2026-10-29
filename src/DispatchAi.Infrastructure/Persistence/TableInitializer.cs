using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DispatchAi.Infrastructure.Persistence;

/// <summary>Outcome of <see cref="TableInitializer.EnsureCreatedAsync(string, CancellationToken)"/>.</summary>
public sealed record TableInitResult(string TableName, bool Created);

/// <summary>
/// Creates the application table if it doesn't exist and enables TTL. Safe to run any number of times
/// (the <c>init-table</c> command, test fixtures, and later the Stage 2 deployment).
/// </summary>
public sealed class TableInitializer(
    IAmazonDynamoDB dynamoDb,
    IOptions<DynamoDbOptions> options,
    ILogger<TableInitializer> logger)
{
    private static readonly TimeSpan s_activeTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan s_pollInterval = TimeSpan.FromSeconds(1);

    public Task<TableInitResult> EnsureCreatedAsync(CancellationToken cancellationToken) =>
        EnsureCreatedAsync(options.Value.TableName, cancellationToken);

    public async Task<TableInitResult> EnsureCreatedAsync(string tableName, CancellationToken cancellationToken)
    {
        var created = false;
        var existing = await DescribeOrNullAsync(tableName, cancellationToken);

        if (existing is null)
        {
            try
            {
                await dynamoDb.CreateTableAsync(DispatchTable.CreateTableRequest(tableName), cancellationToken);
                created = true;
                logger.LogInformation("Created DynamoDB table {TableName}", tableName);
            }
            catch (ResourceInUseException)
            {
                // Another process created it between our describe and create calls; continue with the checks.
            }
        }
        else
        {
            EnsureExpectedSchema(existing);
        }

        await WaitUntilActiveAsync(tableName, cancellationToken);
        await EnsureTimeToLiveAsync(tableName, cancellationToken);

        return new TableInitResult(tableName, created);
    }

    private async Task<TableDescription?> DescribeOrNullAsync(string tableName, CancellationToken cancellationToken)
    {
        try
        {
            var response = await dynamoDb.DescribeTableAsync(tableName, cancellationToken);
            return response.Table;
        }
        catch (ResourceNotFoundException)
        {
            return null;
        }
    }

    // An existing table with different keys would make every later read and write fail in confusing ways,
    // so refuse to continue instead of silently accepting it.
    private static void EnsureExpectedSchema(TableDescription table)
    {
        var keys = table.KeySchema ?? [];
        var hasKeys =
            keys.Any(k => k.AttributeName == DispatchTable.PartitionKey && k.KeyType == KeyType.HASH) &&
            keys.Any(k => k.AttributeName == DispatchTable.SortKey && k.KeyType == KeyType.RANGE);
        var hasGsi1 = (table.GlobalSecondaryIndexes ?? []).Any(i => i.IndexName == DispatchTable.Gsi1Name);

        if (!hasKeys || !hasGsi1)
        {
            throw new InvalidOperationException(
                $"DynamoDB table '{table.TableName}' exists but does not have the expected schema " +
                $"({DispatchTable.PartitionKey}/{DispatchTable.SortKey} keys and index {DispatchTable.Gsi1Name}). " +
                "Use a different table name or delete the table.");
        }
    }

    private async Task WaitUntilActiveAsync(string tableName, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(s_activeTimeout);

        while (true)
        {
            var table = (await dynamoDb.DescribeTableAsync(tableName, timeout.Token)).Table;
            var indexesActive = (table.GlobalSecondaryIndexes ?? [])
                .All(i => i.IndexStatus == IndexStatus.ACTIVE);

            if (table.TableStatus == TableStatus.ACTIVE && indexesActive)
            {
                return;
            }

            await Task.Delay(s_pollInterval, timeout.Token);
        }
    }

    private async Task EnsureTimeToLiveAsync(string tableName, CancellationToken cancellationToken)
    {
        var current = (await dynamoDb.DescribeTimeToLiveAsync(
            new DescribeTimeToLiveRequest { TableName = tableName }, cancellationToken)).TimeToLiveDescription;

        var status = current?.TimeToLiveStatus;
        if (status == TimeToLiveStatus.ENABLED || status == TimeToLiveStatus.ENABLING)
        {
            if (current!.AttributeName != DispatchTable.TimeToLiveAttribute)
            {
                throw new InvalidOperationException(
                    $"TTL on table '{tableName}' uses attribute '{current.AttributeName}', " +
                    $"expected '{DispatchTable.TimeToLiveAttribute}'.");
            }

            return;
        }

        await dynamoDb.UpdateTimeToLiveAsync(
            new UpdateTimeToLiveRequest
            {
                TableName = tableName,
                TimeToLiveSpecification = new TimeToLiveSpecification
                {
                    AttributeName = DispatchTable.TimeToLiveAttribute,
                    Enabled = true,
                },
            },
            cancellationToken);
        logger.LogInformation("Enabled TTL on {TableName} using {Attribute}", tableName, DispatchTable.TimeToLiveAttribute);
    }
}
