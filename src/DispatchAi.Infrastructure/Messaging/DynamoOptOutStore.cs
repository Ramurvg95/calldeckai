using System.Globalization;
using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Messaging;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.Infrastructure.Messaging;

/// <summary><c>OPTOUT#{e164}</c> / <c>OPTOUT</c> (platform, design T5): one item per opted-out number.</summary>
public sealed class DynamoOptOutStore(PlatformTable table) : IOptOutStore
{
    public const string SortKey = "OPTOUT";

    public async Task<bool> IsOptedOutAsync(string e164, CancellationToken cancellationToken = default) =>
        (await table.GetItemAsync(new GetItemRequest { Key = Key(e164), ConsistentRead = true }, cancellationToken)).IsItemSet;

    public Task AddAsync(string e164, DateTimeOffset atUtc, CancellationToken cancellationToken = default)
    {
        var item = Key(e164);
        item["OptedOutAtUtc"] = new() { S = atUtc.ToString("O", CultureInfo.InvariantCulture) };
        return table.PutItemAsync(new PutItemRequest { Item = item }, cancellationToken);
    }

    public Task RemoveAsync(string e164, CancellationToken cancellationToken = default) =>
        table.DeleteItemAsync(new DeleteItemRequest { Key = Key(e164) }, cancellationToken);

    private static Dictionary<string, AttributeValue> Key(string e164) => new()
    {
        [DispatchTable.PartitionKey] = new() { S = PlatformTable.OptOutPrefix + Number(e164) },
        [DispatchTable.SortKey] = new() { S = SortKey },
    };

    private static string Number(string e164) =>
        e164 is { Length: >= 8 and <= 16 } && e164[0] == '+' && e164.Skip(1).All(char.IsAsciiDigit)
            ? e164
            : throw new ArgumentException("An opt-out is keyed by an E.164 number.", nameof(e164));
}
