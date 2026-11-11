using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Menus;
using DispatchAi.Domain.Menus;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.Infrastructure.Menus;

/// <summary>
/// A restaurant's menu as tenant items (restaurant-menu design M2):
/// <list type="bullet">
/// <item><c>T#{t}</c> / <c>MENU#DRAFT</c>: the draft, gzip JSON, with <c>Version</c>.</item>
/// <item><c>T#{t}</c> / <c>MENU#V#{0000000042}</c>: a published version, gzip JSON.</item>
/// <item><c>T#{t}</c> / <c>MENU#LIVE</c>: the live version's number.</item>
/// <item><c>T#{t}</c> / <c>MENU#SOLDOUT</c>: the local date and the item ids sold out on it.</item>
/// </list>
/// A menu is one item of at most 400 KB, so it is compressed and limited to <see cref="MaxCompressedBytes"/>.
/// </summary>
public sealed class DynamoMenuStore(TenantScopedTable table, TenantKeys keys, TimeProvider time) : IMenuStore
{
    /// <summary>Leaves room under DynamoDB's 400 KB item limit for the other attributes and keys.</summary>
    public const int MaxCompressedBytes = 300 * 1024;

    private const string DraftKey = "MENU#DRAFT";
    private const string LiveKey = "MENU#LIVE";
    private const string SoldOutKey = "MENU#SOLDOUT";
    private const string VersionPrefix = "MENU#V#";
    private const string DataAttribute = "MenuData";
    private const string VersionAttribute = "Version";
    private const string AtAttribute = "SavedAtUtc";
    private const string ByAttribute = "SavedBy";
    private const string LocalDateAttribute = "LocalDate";
    private const string ItemIdsAttribute = "ItemIds";

    /// <summary>On the draft: the version it was published as. A draft is published once; saving it again clears this.</summary>
    private const string PublishedAsAttribute = "PublishedAs";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public async Task<MenuDraft> GetDraftAsync(CancellationToken cancellationToken = default)
    {
        var item = await GetAsync(DraftKey, cancellationToken);
        return item is null
            ? new MenuDraft(Menu.Empty, 0, null, null)
            : new MenuDraft(Decode(item), Number(item[VersionAttribute]), At(item), item[ByAttribute].S,
                item.TryGetValue(PublishedAsAttribute, out var published) ? Number(published) : null);
    }

    public async Task<MenuDraft> SaveDraftAsync(Menu menu, long expectedVersion, string updatedBy, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(menu);
        var data = Encode(menu);
        var now = time.GetUtcNow();
        var item = Key(DraftKey);
        item[DataAttribute] = data;
        item[VersionAttribute] = N(expectedVersion + 1);
        item[AtAttribute] = new() { S = Iso(now) };
        item[ByAttribute] = new() { S = updatedBy };
        var request = new PutItemRequest
        {
            Item = item,
            ConditionExpression = expectedVersion == 0 ? "attribute_not_exists(#v)" : "#v = :expected",
            ExpressionAttributeNames = new() { ["#v"] = VersionAttribute },
        };
        if (expectedVersion != 0)
        {
            request.ExpressionAttributeValues = new() { [":expected"] = N(expectedVersion) };
        }

        try
        {
            await table.PutItemAsync(request, cancellationToken);
        }
        catch (ConditionalCheckFailedException)
        {
            throw new MenuConflictException("The draft was saved by someone else since it was opened.");
        }

        return new MenuDraft(menu, expectedVersion + 1, now, updatedBy);
    }

    public async Task<PublishedMenu?> GetLiveAsync(CancellationToken cancellationToken = default) =>
        await GetAsync(LiveKey, cancellationToken) is { } live ? await GetVersionAsync(Number(live[VersionAttribute]), cancellationToken) : null;

    public async Task<PublishedMenu?> GetVersionAsync(long version, CancellationToken cancellationToken = default) =>
        version > 0 && await GetAsync(VersionKey(version), cancellationToken) is { } item
            ? new PublishedMenu(Decode(item), version, At(item)!.Value, item[ByAttribute].S)
            : null;

    public async Task<IReadOnlyList<MenuVersionInfo>> ListVersionsAsync(CancellationToken cancellationToken = default) =>
        [.. (await VersionItemsAsync(cancellationToken)).Select(i => new MenuVersionInfo(Number(i[VersionAttribute]), At(i)!.Value, i[ByAttribute].S)).OrderByDescending(v => v.Version)];

    public async Task<PublishedMenu> PublishAsync(long draftVersion, string publishedBy, int keep, CancellationToken cancellationToken = default)
    {
        var draft = await GetAsync(DraftKey, cancellationToken);
        if (draft is null || Number(draft[VersionAttribute]) != draftVersion)
        {
            throw new MenuConflictException("The draft changed since it was opened.");
        }

        if (draft.ContainsKey(PublishedAsAttribute))
        {
            throw new MenuConflictException("This draft is already published.");
        }

        var live = await GetAsync(LiveKey, cancellationToken);
        var current = live is null ? 0 : Number(live[VersionAttribute]);
        var next = current + 1;
        var now = time.GetUtcNow();

        var published = Key(VersionKey(next));
        published[DataAttribute] = draft[DataAttribute];
        published[VersionAttribute] = N(next);
        published[AtAttribute] = new() { S = Iso(now) };
        published[ByAttribute] = new() { S = publishedBy };

        var pointer = Key(LiveKey);
        pointer[VersionAttribute] = N(next);

        try
        {
            await table.TransactWriteItemsAsync(new TransactWriteItemsRequest
            {
                TransactItems =
                [
                    new() { Put = new Put { Item = published, ConditionExpression = "attribute_not_exists(PK)" } },
                    new()
                    {
                        Put = new Put
                        {
                            Item = pointer,
                            ConditionExpression = current == 0 ? "attribute_not_exists(#v)" : "#v = :current",
                            ExpressionAttributeNames = new() { ["#v"] = VersionAttribute },
                            ExpressionAttributeValues = current == 0 ? null : new() { [":current"] = N(current) },
                        },
                    },
                    // The draft is still the one read, and not yet published: two publishes of it cannot both win.
                    new()
                    {
                        Update = new Update
                        {
                            Key = Key(DraftKey),
                            UpdateExpression = "SET #pub = :next",
                            ConditionExpression = "#v = :draft AND attribute_not_exists(#pub)",
                            ExpressionAttributeNames = new() { ["#v"] = VersionAttribute, ["#pub"] = PublishedAsAttribute },
                            ExpressionAttributeValues = new() { [":draft"] = N(draftVersion), [":next"] = N(next) },
                        },
                    },
                ],
            }, cancellationToken);
        }
        catch (TransactionCanceledException)
        {
            throw new MenuConflictException("The menu was changed or published by someone else at the same time.");
        }

        await PruneAsync(keep, cancellationToken);
        return new PublishedMenu(Decode(draft), next, now, publishedBy);
    }

    public async Task<IReadOnlySet<string>> GetSoldOutAsync(DateOnly today, CancellationToken cancellationToken = default)
    {
        var item = await GetAsync(SoldOutKey, cancellationToken);
        return item is not null && item[LocalDateAttribute].S == Date(today) && item.TryGetValue(ItemIdsAttribute, out var ids)
            ? new HashSet<string>(ids.SS ?? [], StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
    }

    public async Task SetSoldOutAsync(string itemId, bool soldOut, DateOnly today, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(itemId);
        var names = new Dictionary<string, string> { ["#date"] = LocalDateAttribute, ["#ids"] = ItemIdsAttribute };
        var values = new Dictionary<string, AttributeValue> { [":today"] = new() { S = Date(today) }, [":id"] = new() { SS = [itemId] } };
        try
        {
            // Same day: add to or remove from today's set.
            await table.UpdateItemAsync(new UpdateItemRequest
            {
                Key = Key(SoldOutKey),
                UpdateExpression = soldOut ? "ADD #ids :id" : "DELETE #ids :id",
                ConditionExpression = "#date = :today",
                ExpressionAttributeNames = names,
                ExpressionAttributeValues = values,
            }, cancellationToken);
        }
        catch (ConditionalCheckFailedException)
        {
            // A new day (or none yet): yesterday's marks no longer count.
            if (!soldOut)
            {
                return;
            }

            var item = Key(SoldOutKey);
            item[LocalDateAttribute] = new() { S = Date(today) };
            item[ItemIdsAttribute] = new() { SS = [itemId] };
            try
            {
                await table.PutItemAsync(new PutItemRequest
                {
                    Item = item,
                    ConditionExpression = "attribute_not_exists(PK) OR #date <> :today",
                    ExpressionAttributeNames = new() { ["#date"] = LocalDateAttribute },
                    ExpressionAttributeValues = new() { [":today"] = new() { S = Date(today) } },
                }, cancellationToken);
            }
            catch (ConditionalCheckFailedException)
            {
                // Someone started today's set at the same moment: add to it.
                await SetSoldOutAsync(itemId, soldOut, today, cancellationToken);
            }
        }
    }

    private async Task PruneAsync(int keep, CancellationToken cancellationToken)
    {
        var old = (await VersionItemsAsync(cancellationToken)).OrderByDescending(i => Number(i[VersionAttribute])).Skip(Math.Max(keep, 1));
        foreach (var item in old)
        {
            try
            {
                await table.DeleteItemAsync(new DeleteItemRequest { Key = Key(item[DispatchTable.SortKey].S) }, cancellationToken);
            }
            catch (AmazonDynamoDBException)
            {
                // Best effort: an old version left behind is harmless, and the next publish tries again.
            }
        }
    }

    private async Task<List<Dictionary<string, AttributeValue>>> VersionItemsAsync(CancellationToken cancellationToken)
    {
        var items = new List<Dictionary<string, AttributeValue>>();
        Dictionary<string, AttributeValue>? startKey = null;
        do
        {
            var response = await table.QueryAsync(new QueryRequest
            {
                KeyConditionExpression = "PK = :pk AND begins_with(SK, :prefix)",
                ExpressionAttributeValues = new() { [":pk"] = new() { S = keys.Tenant }, [":prefix"] = new() { S = VersionPrefix } },
                ProjectionExpression = "SK, #v, #at, #by",
                ExpressionAttributeNames = new() { ["#v"] = VersionAttribute, ["#at"] = AtAttribute, ["#by"] = ByAttribute },
                ExclusiveStartKey = startKey,
                ConsistentRead = true,
            }, cancellationToken);
            items.AddRange(response.Items ?? []);
            startKey = response.LastEvaluatedKey is { Count: > 0 } last ? last : null;
        }
        while (startKey is not null);

        return items;
    }

    private async Task<Dictionary<string, AttributeValue>?> GetAsync(string sortKey, CancellationToken cancellationToken)
    {
        var response = await table.GetItemAsync(new GetItemRequest { Key = Key(sortKey), ConsistentRead = true }, cancellationToken);
        return response.IsItemSet ? response.Item : null;
    }

    /// <summary>The menu as gzip-compressed JSON.</summary>
    /// <exception cref="MenuTooLargeException">Over <see cref="MaxCompressedBytes"/>.</exception>
    public static AttributeValue Encode(Menu menu)
    {
        var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            JsonSerializer.Serialize(gzip, menu, Json);
        }

        if (output.Length > MaxCompressedBytes)
        {
            throw new MenuTooLargeException((int)output.Length, MaxCompressedBytes);
        }

        output.Position = 0;
        return new AttributeValue { B = output };
    }

    private static Menu Decode(Dictionary<string, AttributeValue> item)
    {
        var data = item[DataAttribute].B;
        data.Position = 0;
        using var gzip = new GZipStream(data, CompressionMode.Decompress, leaveOpen: true);
        return JsonSerializer.Deserialize<Menu>(gzip, Json) ?? Menu.Empty;
    }

    private Dictionary<string, AttributeValue> Key(string sortKey) => new()
    {
        [DispatchTable.PartitionKey] = new() { S = keys.Tenant },
        [DispatchTable.SortKey] = new() { S = sortKey },
    };

    private static string VersionKey(long version) => VersionPrefix + version.ToString("D10", CultureInfo.InvariantCulture);

    private static AttributeValue N(long value) => new() { N = value.ToString(CultureInfo.InvariantCulture) };

    private static long Number(AttributeValue value) => long.Parse(value.N, CultureInfo.InvariantCulture);

    private static DateTimeOffset? At(Dictionary<string, AttributeValue> item) =>
        item.TryGetValue(AtAttribute, out var at) ? DateTimeOffset.Parse(at.S, CultureInfo.InvariantCulture) : null;

    private static string Iso(DateTimeOffset at) => at.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static string Date(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
