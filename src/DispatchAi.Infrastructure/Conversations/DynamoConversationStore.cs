using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Conversations;
using DispatchAi.Application.Tenancy;
using DispatchAi.Domain.Conversations;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.Infrastructure.Conversations;

/// <summary>
/// Conversations (design D7):
/// <list type="bullet">
/// <item><c>CALL#{providerCallId}</c> / <c>CALL</c> (platform): which tenant and conversation a call belongs to, claimed
/// once with <c>attribute_not_exists</c> (AP9).</item>
/// <item><c>T#{tenant}</c> / <c>CONV#{id}</c>: the conversation as JSON plus the gzip-compressed transcript, indexed on
/// GSI1 as <c>T#{tenant}#CONV</c> / <c>{startedAt}#{id}</c> for the newest-first list (AP10, AP11).</item>
/// </list>
/// </summary>
public sealed class DynamoConversationStore(TenantScopedTable table, PlatformTable platform, TenantKeys keys, ITenantContext tenant)
    : IConversationStore
{
    public const string ConversationPrefix = "CONV#";

    private const string DataAttribute = "Data";
    private const string TranscriptAttribute = "Transcript";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    public async Task<Conversation> GetOrCreateAsync(
        string providerCallId, DateTimeOffset startedAtUtc, string? callerNumber, CancellationToken cancellationToken = default)
    {
        var conversationId = await ClaimCallAsync(providerCallId, cancellationToken);

        if (await GetAsync(conversationId, cancellationToken) is { } existing)
        {
            return existing;
        }

        var created = new Conversation(conversationId, providerCallId, startedAtUtc, null, null, callerNumber, null, null, null, [], null, false);
        try
        {
            await table.PutItemAsync(new PutItemRequest { Item = Item(created, transcript: null), ConditionExpression = "attribute_not_exists(PK)" }, cancellationToken);
            return created;
        }
        catch (ConditionalCheckFailedException)
        {
            // Created concurrently by another delivery for the same call.
            return (await GetAsync(conversationId, cancellationToken))!;
        }
    }

    public async Task<Conversation?> GetAsync(string conversationId, CancellationToken cancellationToken = default)
    {
        var item = await GetItemAsync(conversationId, cancellationToken);
        return item is null ? null : JsonSerializer.Deserialize<Conversation>(item[DataAttribute].S, Json);
    }

    public async Task<IReadOnlyList<TranscriptTurn>> GetTranscriptAsync(string conversationId, CancellationToken cancellationToken = default) =>
        await GetItemAsync(conversationId, cancellationToken) is { } item && item.TryGetValue(TranscriptAttribute, out var transcript)
            ? TranscriptCodec.Decode(transcript.B)
            : [];

    public async Task<Conversation> SaveAsync(Conversation conversation, IReadOnlyList<TranscriptTurn>? transcript, CancellationToken cancellationToken = default)
    {
        byte[]? encoded = null;
        var stored = conversation;
        if (transcript is not null)
        {
            (encoded, var dropped) = TranscriptCodec.Encode(transcript, TranscriptCodec.MaxCompressedBytes);
            stored = conversation with { TranscriptTruncated = dropped > 0 };
        }
        else if (await GetItemAsync(conversation.Id, cancellationToken) is { } existing && existing.TryGetValue(TranscriptAttribute, out var kept))
        {
            encoded = kept.B.ToArray(); // saving without a transcript keeps the stored one
        }

        await table.PutItemAsync(new PutItemRequest { Item = Item(stored, encoded) }, cancellationToken);
        return stored;
    }

    public Task<ConversationPage> ListAsync(int limit, string? cursor, CancellationToken cancellationToken = default) =>
        ListAsync(limit, cursor, null, null, cancellationToken);

    public async Task<ConversationPage> ListAsync(
        int limit, string? cursor, DateTimeOffset? fromUtc, DateTimeOffset? toUtc, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        var startKey = DecodeCursor(cursor);
        var items = new List<Conversation>();
        var values = new Dictionary<string, AttributeValue> { [":pk"] = new() { S = keys.ConversationList } };
        var condition = "GSI1PK = :pk";
        if (fromUtc is { } from && toUtc is { } to)
        {
            // The sort key is "{start}#{id}": "{to}" sorts before every key of a call starting at "to" (end excluded).
            condition += " AND GSI1SK BETWEEN :from AND :to";
            values[":from"] = new() { S = SortTime(from) };
            values[":to"] = new() { S = SortTime(to) };
        }
        else if (fromUtc is { } onlyFrom)
        {
            condition += " AND GSI1SK >= :from";
            values[":from"] = new() { S = SortTime(onlyFrom) };
        }
        else if (toUtc is { } onlyTo)
        {
            condition += " AND GSI1SK < :to";
            values[":to"] = new() { S = SortTime(onlyTo) };
        }

        // A query returns at most 1 MB, so keep reading until the page is full or the list ends.
        do
        {
            var page = await table.QueryAsync(new QueryRequest
            {
                IndexName = DispatchTable.Gsi1Name,
                KeyConditionExpression = condition,
                ExpressionAttributeValues = values,
                ScanIndexForward = false, // newest first
                Limit = limit - items.Count,
                // Never the transcript: it can be hundreds of kilobytes per item.
                ProjectionExpression = "PK, SK, GSI1PK, GSI1SK, #data",
                ExpressionAttributeNames = new() { ["#data"] = DataAttribute },
                ExclusiveStartKey = startKey,
            }, cancellationToken);

            items.AddRange((page.Items ?? []).Select(i => JsonSerializer.Deserialize<Conversation>(i[DataAttribute].S, Json)!));
            startKey = page.LastEvaluatedKey is { Count: > 0 } last ? last : null;
        }
        while (startKey is not null && items.Count < limit);

        return new ConversationPage(items, startKey is null ? null : EncodeCursor(startKey));
    }

    public string CursorAfter(Conversation conversation)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        return EncodeCursor(new()
        {
            [DispatchTable.PartitionKey] = new() { S = keys.Tenant },
            [DispatchTable.SortKey] = new() { S = ConversationPrefix + conversation.Id },
            [DispatchTable.Gsi1PartitionKey] = new() { S = keys.ConversationList },
            [DispatchTable.Gsi1SortKey] = new() { S = ListSortKey(conversation) },
        });
    }

    private static string SortTime(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private static string ListSortKey(Conversation conversation) => SortTime(conversation.StartedAtUtc) + "#" + conversation.Id;

    private static string EncodeCursor(Dictionary<string, AttributeValue> key) =>
        Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(key.ToDictionary(k => k.Key, k => k.Value.S)));

    /// <summary>
    /// Cursors are opaque to clients but are only DynamoDB keys underneath, so a cursor is accepted only if every key
    /// in it belongs to the current tenant's conversation list.
    /// </summary>
    private Dictionary<string, AttributeValue>? DecodeCursor(string? cursor)
    {
        if (string.IsNullOrEmpty(cursor))
        {
            return null;
        }

        Dictionary<string, string>? values;
        try
        {
            values = JsonSerializer.Deserialize<Dictionary<string, string>>(Base64UrlDecode(cursor));
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            throw new ArgumentException("The cursor is not valid.", nameof(cursor), ex);
        }

        var valid = values is not null
            && values.Keys.Order().SequenceEqual(["GSI1PK", "GSI1SK", "PK", "SK"])
            && values["GSI1PK"] == keys.ConversationList
            && values["PK"] == keys.Tenant
            && values["SK"].StartsWith(ConversationPrefix, StringComparison.Ordinal);

        return valid
            ? values!.ToDictionary(v => v.Key, v => new AttributeValue { S = v.Value })
            : throw new ArgumentException("The cursor is not valid.", nameof(cursor));
    }

    private static string Base64UrlEncode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] Base64UrlDecode(string text)
    {
        var base64 = text.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(base64.PadRight(base64.Length + ((4 - (base64.Length % 4)) % 4), '='));
    }

    private async Task<string> ClaimCallAsync(string providerCallId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(providerCallId) || providerCallId.Contains('#') || providerCallId.Length > 128)
        {
            throw new ArgumentException("A provider call id must be non-empty, at most 128 characters and must not contain '#'.", nameof(providerCallId));
        }

        var key = new Dictionary<string, AttributeValue>
        {
            [DispatchTable.PartitionKey] = new() { S = PlatformTable.CallPrefix + providerCallId },
            [DispatchTable.SortKey] = new() { S = "CALL" },
        };

        var newId = Guid.NewGuid().ToString("N");
        try
        {
            await platform.PutItemAsync(new PutItemRequest
            {
                Item = new Dictionary<string, AttributeValue>(key)
                {
                    ["TenantId"] = new() { S = tenant.TenantId },
                    ["ConversationId"] = new() { S = newId },
                },
                ConditionExpression = "attribute_not_exists(PK)",
            }, cancellationToken);
            return newId;
        }
        catch (ConditionalCheckFailedException)
        {
            var claimed = (await platform.GetItemAsync(new GetItemRequest { Key = key, ConsistentRead = true }, cancellationToken)).Item;
            if (claimed["TenantId"].S != tenant.TenantId)
            {
                throw new InvalidOperationException($"Call '{providerCallId}' belongs to another tenant.");
            }

            return claimed["ConversationId"].S;
        }
    }

    private async Task<Dictionary<string, AttributeValue>?> GetItemAsync(string conversationId, CancellationToken cancellationToken)
    {
        var response = await table.GetItemAsync(new GetItemRequest { Key = Key(conversationId), ConsistentRead = true }, cancellationToken);
        return response.IsItemSet ? response.Item : null;
    }

    private Dictionary<string, AttributeValue> Key(string conversationId) => new()
    {
        [DispatchTable.PartitionKey] = new() { S = keys.Tenant },
        [DispatchTable.SortKey] = new() { S = ConversationPrefix + conversationId },
    };

    private Dictionary<string, AttributeValue> Item(Conversation conversation, byte[]? transcript)
    {
        var item = Key(conversation.Id);
        item[DataAttribute] = new() { S = JsonSerializer.Serialize(conversation, Json) };
        item[DispatchTable.Gsi1PartitionKey] = new() { S = keys.ConversationList };
        item[DispatchTable.Gsi1SortKey] = new()
        {
            S = ListSortKey(conversation),
        };

        if (transcript is not null)
        {
            item[TranscriptAttribute] = new() { B = new MemoryStream(transcript) };
        }

        return item;
    }
}

/// <summary>
/// Transcripts are stored gzip-compressed (design D7). DynamoDB items are limited to 400 KB, so a transcript whose
/// compressed form is over <see cref="MaxCompressedBytes"/> keeps only its most recent turns.
/// </summary>
public static class TranscriptCodec
{
    public const int MaxCompressedBytes = 350 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    /// <returns>The compressed transcript and how many of the oldest turns were dropped to fit.</returns>
    public static (byte[] Compressed, int DroppedTurns) Encode(IReadOnlyList<TranscriptTurn> turns, int maxBytes)
    {
        var all = Compress(turns, 0);
        if (all.Length <= maxBytes)
        {
            return (all, 0);
        }

        // Binary search for the fewest dropped turns that fit; more dropped turns never makes the result larger.
        int low = 1, high = turns.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (Compress(turns, middle).Length <= maxBytes)
            {
                high = middle;
            }
            else
            {
                low = middle + 1;
            }
        }

        return (Compress(turns, low), low);
    }

    public static IReadOnlyList<TranscriptTurn> Decode(MemoryStream compressed)
    {
        compressed.Position = 0;
        using var gzip = new GZipStream(compressed, CompressionMode.Decompress, leaveOpen: true);
        return JsonSerializer.Deserialize<List<TranscriptTurn>>(gzip, Json) ?? [];
    }

    private static byte[] Compress(IReadOnlyList<TranscriptTurn> turns, int skip)
    {
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            JsonSerializer.Serialize(gzip, turns.Skip(skip).ToList(), Json);
        }

        return buffer.ToArray();
    }
}
