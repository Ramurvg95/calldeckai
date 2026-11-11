using System.Globalization;
using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Tenancy;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.Infrastructure.Tenancy;

/// <summary><c>USER#{sub}</c> / <c>ADMIN</c> platform items (tenant-onboarding design O1).</summary>
public sealed class DynamoPlatformAdminStore(PlatformTable table, TimeProvider time) : IPlatformAdminStore
{
    private const string SortKey = "ADMIN";

    public Task GrantAsync(string userSub, CancellationToken cancellationToken = default)
    {
        var item = Key(userSub);
        item["GrantedAtUtc"] = new() { S = time.GetUtcNow().ToString("O", CultureInfo.InvariantCulture) };
        return table.PutItemAsync(new PutItemRequest { Item = item }, cancellationToken);
    }

    public async Task<bool> RevokeAsync(string userSub, CancellationToken cancellationToken = default)
    {
        var response = await table.DeleteItemAsync(new DeleteItemRequest { Key = Key(userSub), ReturnValues = "ALL_OLD" }, cancellationToken);
        return response.Attributes is { Count: > 0 };
    }

    public async Task<bool> IsAdminAsync(string userSub, CancellationToken cancellationToken = default) =>
        (await table.GetItemAsync(new GetItemRequest { Key = Key(userSub), ConsistentRead = true }, cancellationToken)).IsItemSet;

    // '#' separates key segments; a sub containing it could name another user's partition.
    private static Dictionary<string, AttributeValue> Key(string userSub)
    {
        if (string.IsNullOrWhiteSpace(userSub) || userSub.Length > 256 || userSub.Contains('#'))
        {
            throw new ArgumentException("A user sub must be non-empty, at most 256 characters and must not contain '#'.", nameof(userSub));
        }

        return new()
        {
            [DispatchTable.PartitionKey] = new() { S = PlatformTable.UserPrefix + userSub },
            [DispatchTable.SortKey] = new() { S = SortKey },
        };
    }
}
