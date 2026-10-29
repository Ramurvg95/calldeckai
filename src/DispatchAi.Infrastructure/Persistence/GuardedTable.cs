using System.Text.RegularExpressions;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Microsoft.Extensions.Options;

namespace DispatchAi.Infrastructure.Persistence;

/// <summary>
/// The only gateway to the application table. Every request's partition keys are checked by
/// <see cref="EnsureAllowed"/> <b>before</b> anything is sent to DynamoDB, and the table name is always set here.
/// Scans are deliberately not offered: they read every tenant's data.
/// </summary>
public abstract partial class GuardedTable(IAmazonDynamoDB dynamoDb, IOptions<DynamoDbOptions> options)
{
    private string TableName => options.Value.TableName;

    /// <summary>Throws <see cref="DataIsolationException"/> if this table may not touch <paramref name="partitionKey"/>.</summary>
    protected abstract void EnsureAllowed(string partitionKey);

    public Task<GetItemResponse> GetItemAsync(GetItemRequest request, CancellationToken cancellationToken)
    {
        request.TableName = CheckTable(request.TableName);
        CheckKey(request.Key);
        return dynamoDb.GetItemAsync(request, cancellationToken);
    }

    public Task<PutItemResponse> PutItemAsync(PutItemRequest request, CancellationToken cancellationToken)
    {
        request.TableName = CheckTable(request.TableName);
        CheckItem(request.Item);
        return dynamoDb.PutItemAsync(request, cancellationToken);
    }

    public Task<UpdateItemResponse> UpdateItemAsync(UpdateItemRequest request, CancellationToken cancellationToken)
    {
        request.TableName = CheckTable(request.TableName);
        CheckKey(request.Key);
        CheckUpdateDoesNotMoveIndexPartition(request.UpdateExpression, request.ExpressionAttributeNames);
        return dynamoDb.UpdateItemAsync(request, cancellationToken);
    }

    public Task<DeleteItemResponse> DeleteItemAsync(DeleteItemRequest request, CancellationToken cancellationToken)
    {
        request.TableName = CheckTable(request.TableName);
        CheckKey(request.Key);
        return dynamoDb.DeleteItemAsync(request, cancellationToken);
    }

    /// <summary>
    /// Queries must name their partition with the placeholder <c>:pk</c>, as in <c>PK = :pk</c> or
    /// <c>GSI1PK = :pk</c>, so the guard can find and check it.
    /// </summary>
    public Task<QueryResponse> QueryAsync(QueryRequest request, CancellationToken cancellationToken)
    {
        request.TableName = CheckTable(request.TableName);

        var match = request.KeyConditionExpression is null ? null : PartitionCondition().Match(request.KeyConditionExpression);
        if (match is null || !match.Success)
        {
            throw new DataIsolationException(
                "Query key conditions must start with 'PK = :pk' or 'GSI1PK = :pk' so the partition can be checked.");
        }

        var usesIndex = match.Groups["attr"].Value == DispatchTable.Gsi1PartitionKey;
        if (usesIndex != (request.IndexName == DispatchTable.Gsi1Name))
        {
            throw new DataIsolationException(
                $"Query on '{match.Groups["attr"].Value}' must use index '{(usesIndex ? DispatchTable.Gsi1Name : "(none)")}'.");
        }

        if (request.ExpressionAttributeValues is null ||
            !request.ExpressionAttributeValues.TryGetValue(":pk", out var partition) ||
            partition.S is null)
        {
            throw new DataIsolationException("Query is missing a string value for ':pk'.");
        }

        EnsureAllowed(partition.S);
        return dynamoDb.QueryAsync(request, cancellationToken);
    }

    /// <summary>All items are checked first; if any one is not allowed, nothing is sent.</summary>
    public Task<TransactWriteItemsResponse> TransactWriteItemsAsync(
        TransactWriteItemsRequest request, CancellationToken cancellationToken)
    {
        foreach (var item in request.TransactItems ?? [])
        {
            if (item.Put is { } put)
            {
                put.TableName = CheckTable(put.TableName);
                CheckItem(put.Item);
            }

            if (item.Update is { } update)
            {
                update.TableName = CheckTable(update.TableName);
                CheckKey(update.Key);
                CheckUpdateDoesNotMoveIndexPartition(update.UpdateExpression, update.ExpressionAttributeNames);
            }

            if (item.Delete is { } delete)
            {
                delete.TableName = CheckTable(delete.TableName);
                CheckKey(delete.Key);
            }

            if (item.ConditionCheck is { } check)
            {
                check.TableName = CheckTable(check.TableName);
                CheckKey(check.Key);
            }
        }

        return dynamoDb.TransactWriteItemsAsync(request, cancellationToken);
    }

    private string CheckTable(string? requested)
    {
        if (requested is not null && requested != TableName)
        {
            throw new DataIsolationException($"Requests may only target the application table, not '{requested}'.");
        }

        return TableName;
    }

    private void CheckKey(Dictionary<string, AttributeValue>? key) =>
        EnsureAllowed(RequiredString(key, DispatchTable.PartitionKey));

    private void CheckItem(Dictionary<string, AttributeValue>? item)
    {
        EnsureAllowed(RequiredString(item, DispatchTable.PartitionKey));

        // An item's index partition decides who can find it through GSI1, so it is checked like the main key.
        if (item!.TryGetValue(DispatchTable.Gsi1PartitionKey, out var indexPartition))
        {
            EnsureAllowed(indexPartition.S ?? throw new DataIsolationException(
                $"'{DispatchTable.Gsi1PartitionKey}' must be a string."));
        }
    }

    // The new value of GSI1PK in an update expression can't be checked reliably here, so updates may not set it.
    // Items get their index partition when they are written with Put.
    private static void CheckUpdateDoesNotMoveIndexPartition(string? updateExpression, Dictionary<string, string>? names)
    {
        var touchesIndex =
            (updateExpression?.Contains(DispatchTable.Gsi1PartitionKey, StringComparison.Ordinal) ?? false) ||
            (names?.Values.Contains(DispatchTable.Gsi1PartitionKey) ?? false);

        if (touchesIndex)
        {
            throw new DataIsolationException(
                $"Updates may not change '{DispatchTable.Gsi1PartitionKey}'. Write the item with Put instead.");
        }
    }

    private static string RequiredString(Dictionary<string, AttributeValue>? attributes, string name) =>
        attributes is not null && attributes.TryGetValue(name, out var value) && value.S is { Length: > 0 } s
            ? s
            : throw new DataIsolationException($"Request is missing a string '{name}'.");

    [GeneratedRegex(@"^\s*(?<attr>PK|GSI1PK)\s*=\s*:pk\b")]
    private static partial Regex PartitionCondition();
}
