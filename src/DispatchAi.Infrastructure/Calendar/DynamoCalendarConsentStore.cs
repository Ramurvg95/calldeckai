using System.Globalization;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Calendar;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.Infrastructure.Calendar;

/// <summary>
/// <c>OAUTH#{state}</c> / <c>OAUTH</c> (platform, calendar design C5): a consent in progress. Taking it is a conditional
/// delete, so a state works once even if the redirect arrives twice. DynamoDB's TTL removes abandoned consents; the
/// caller still checks <see cref="CalendarConsent.ExpiresAtUtc"/>, because TTL deletion is not immediate.
/// </summary>
public sealed class DynamoCalendarConsentStore(PlatformTable table) : ICalendarConsentStore
{
    public const string SortKey = "OAUTH";

    public Task SaveAsync(CalendarConsent consent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(consent);
        var item = Key(consent.State);
        item["TenantId"] = new() { S = consent.TenantId };
        item["UserId"] = new() { S = consent.UserId };
        item["Provider"] = new() { S = consent.Provider };
        item["CodeVerifier"] = new() { S = consent.CodeVerifier };
        item["ExpiresAtUtc"] = new() { S = consent.ExpiresAtUtc.ToString("O", CultureInfo.InvariantCulture) };
        item[DispatchTable.TimeToLiveAttribute] = new() { N = consent.ExpiresAtUtc.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture) };
        return table.PutItemAsync(new PutItemRequest { Item = item, ConditionExpression = "attribute_not_exists(PK)" }, cancellationToken);
    }

    public async Task<CalendarConsent?> TakeAsync(string state, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(state) || state.Length > 128 || state.Contains('#'))
        {
            return null;
        }

        try
        {
            var deleted = await table.DeleteItemAsync(new DeleteItemRequest
            {
                Key = Key(state),
                ConditionExpression = "attribute_exists(PK)",
                ReturnValues = ReturnValue.ALL_OLD,
            }, cancellationToken);
            var item = deleted.Attributes;
            return new CalendarConsent(
                state,
                item["TenantId"].S,
                item["UserId"].S,
                item["Provider"].S,
                item["CodeVerifier"].S,
                DateTimeOffset.Parse(item["ExpiresAtUtc"].S, CultureInfo.InvariantCulture));
        }
        catch (ConditionalCheckFailedException)
        {
            return null; // never issued, or already used
        }
    }

    private static Dictionary<string, AttributeValue> Key(string state) => new()
    {
        [DispatchTable.PartitionKey] = new() { S = PlatformTable.OAuthPrefix + state },
        [DispatchTable.SortKey] = new() { S = SortKey },
    };
}
