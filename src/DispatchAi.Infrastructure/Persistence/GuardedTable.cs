using System.Text.RegularExpressions;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;

namespace DispatchAi.Infrastructure.Persistence;

/// <summary>Thrown when a storage request would touch keys outside the caller's allowed scope. Nothing was sent.</summary>
public sealed class TenantIsolationException(string message) : InvalidOperationException(message);

/// <summary>
/// The application table, with every partition key checked before the request leaves the process (design D6).
/// Derived classes decide which partition keys are allowed.
/// </summary>
/// <remarks>
/// Checked: <c>PK</c> in Get/Put/Update/Delete keys and items, <c>GSI1PK</c> in items, and the partition value of
/// every Query, including all items of a TransactWrite. A Query must bind its partition key as
/// <c>PK = :pk</c> (or <c>GSI1PK = :pk</c> on GSI1) so the guard can find the value. The table name is filled in
/// here; a request naming any other table is rejected.
/// </remarks>
public abstract partial class GuardedTable
{
    private readonly IAmazonDynamoDB _client;
    private readonly string _tableName;

    protected GuardedTable(IAmazonDynamoDB client, string tableName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName, $"{DynamoDbOptions.SectionName}:TableName");
        _client = client;
        _tableName = tableName;
    }

    /// <summary>Describes the allowed scope for error messages, for example "tenant abc".</summary>
    protected abstract string Scope { get; }

    protected abstract bool IsAllowedPartition(string partitionKey);

    /// <summary>Whether Query may use GSI1. Platform items are never indexed there.</summary>
    protected abstract bool AllowsGsi1 { get; }

    public Task<GetItemResponse> GetItemAsync(GetItemRequest request, CancellationToken cancellationToken = default)
    {
        request.TableName = CheckTable(request.TableName, "GetItem");
        CheckKey(request.Key, "GetItem");
        return _client.GetItemAsync(request, cancellationToken);
    }

    public Task<PutItemResponse> PutItemAsync(PutItemRequest request, CancellationToken cancellationToken = default)
    {
        request.TableName = CheckTable(request.TableName, "PutItem");
        CheckItem(request.Item, "PutItem");
        return _client.PutItemAsync(request, cancellationToken);
    }

    public Task<UpdateItemResponse> UpdateItemAsync(UpdateItemRequest request, CancellationToken cancellationToken = default)
    {
        request.TableName = CheckTable(request.TableName, "UpdateItem");
        CheckKey(request.Key, "UpdateItem");
        CheckUpdateExpression(request.UpdateExpression, request.ExpressionAttributeNames, "UpdateItem");
        return _client.UpdateItemAsync(request, cancellationToken);
    }

    public Task<DeleteItemResponse> DeleteItemAsync(DeleteItemRequest request, CancellationToken cancellationToken = default)
    {
        request.TableName = CheckTable(request.TableName, "DeleteItem");
        CheckKey(request.Key, "DeleteItem");
        return _client.DeleteItemAsync(request, cancellationToken);
    }

    public Task<QueryResponse> QueryAsync(QueryRequest request, CancellationToken cancellationToken = default)
    {
        request.TableName = CheckTable(request.TableName, "Query");

        var partitionAttribute = request.IndexName switch
        {
            null or "" => DispatchTable.PartitionKey,
            DispatchTable.Gsi1Name when AllowsGsi1 => DispatchTable.Gsi1PartitionKey,
            _ => throw Reject($"Query: index '{request.IndexName}' is not allowed for {Scope}."),
        };

        var expression = request.KeyConditionExpression ?? "";
        var match = PartitionCondition().Match(expression);
        if (!match.Success || match.Groups["attr"].Value != partitionAttribute)
        {
            throw Reject($"Query: the key condition must start with '{partitionAttribute} = :pk'.");
        }

        CheckPartition(StringValue(request.ExpressionAttributeValues, ":pk"), "Query");
        return _client.QueryAsync(request, cancellationToken);
    }

    public Task<TransactWriteItemsResponse> TransactWriteItemsAsync(
        TransactWriteItemsRequest request, CancellationToken cancellationToken = default)
    {
        foreach (var item in request.TransactItems ?? [])
        {
            if (item.Put is { } put)
            {
                put.TableName = CheckTable(put.TableName, "TransactWrite Put");
                CheckItem(put.Item, "TransactWrite Put");
            }

            if (item.Update is { } update)
            {
                update.TableName = CheckTable(update.TableName, "TransactWrite Update");
                CheckKey(update.Key, "TransactWrite Update");
                CheckUpdateExpression(update.UpdateExpression, update.ExpressionAttributeNames, "TransactWrite Update");
            }

            if (item.Delete is { } delete)
            {
                delete.TableName = CheckTable(delete.TableName, "TransactWrite Delete");
                CheckKey(delete.Key, "TransactWrite Delete");
            }

            if (item.ConditionCheck is { } check)
            {
                check.TableName = CheckTable(check.TableName, "TransactWrite ConditionCheck");
                CheckKey(check.Key, "TransactWrite ConditionCheck");
            }
        }

        return _client.TransactWriteItemsAsync(request, cancellationToken);
    }

    private string CheckTable(string? requested, string operation)
    {
        if (!string.IsNullOrEmpty(requested) && requested != _tableName)
        {
            throw Reject($"{operation}: table '{requested}' is not the application table.");
        }

        return _tableName;
    }

    private void CheckKey(Dictionary<string, AttributeValue>? key, string operation) =>
        CheckPartition(StringValue(key, DispatchTable.PartitionKey), operation);

    private void CheckItem(Dictionary<string, AttributeValue>? item, string operation)
    {
        CheckPartition(StringValue(item, DispatchTable.PartitionKey), operation);

        if (item is not null && item.ContainsKey(DispatchTable.Gsi1PartitionKey))
        {
            CheckPartition(StringValue(item, DispatchTable.Gsi1PartitionKey), operation);
        }
    }

    // GSI1PK can only be written by Put, where its value is checked; an update expression could set it unchecked.
    private void CheckUpdateExpression(string? updateExpression, Dictionary<string, string>? names, string operation)
    {
        var touchesGsi1 = (updateExpression ?? "").Contains(DispatchTable.Gsi1PartitionKey, StringComparison.Ordinal)
            || (names ?? []).Values.Contains(DispatchTable.Gsi1PartitionKey);
        if (touchesGsi1)
        {
            throw Reject($"{operation}: {DispatchTable.Gsi1PartitionKey} cannot be changed by an update; write the item with Put.");
        }
    }

    // Reading Scope or the partition predicate is what throws when there is no tenant context, so this runs first.
    private void CheckPartition(string? partitionKey, string operation)
    {
        if (partitionKey is null)
        {
            throw Reject($"{operation}: the request has no string partition key.");
        }

        if (!IsAllowedPartition(partitionKey))
        {
            throw Reject($"{operation}: partition key '{partitionKey}' is outside {Scope}.");
        }
    }

    private static string? StringValue(Dictionary<string, AttributeValue>? attributes, string name) =>
        attributes is not null && attributes.TryGetValue(name, out var value) ? value.S : null;

    private static TenantIsolationException Reject(string message) => new(message + " The request was not sent.");

    [GeneratedRegex(@"^\s*(?<attr>[A-Za-z0-9_]+)\s*=\s*:pk(?![A-Za-z0-9_])")]
    private static partial Regex PartitionCondition();
}
