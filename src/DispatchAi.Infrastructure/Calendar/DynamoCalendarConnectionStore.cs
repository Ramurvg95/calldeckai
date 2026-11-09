using System.Globalization;
using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Calendar;
using DispatchAi.Application.Tenancy;
using DispatchAi.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;

namespace DispatchAi.Infrastructure.Calendar;

/// <summary>
/// <c>T#{tenant}</c> / <c>CALCONN</c>: the business's one calendar connection (calendar design C6). The refresh token is
/// stored encrypted with ASP.NET Core Data Protection under a purpose that includes the tenant id, so one tenant's
/// ciphertext cannot be decrypted as another's.
/// </summary>
public sealed class DynamoCalendarConnectionStore(TenantScopedTable table, TenantKeys keys, ITenantContext tenant, IDataProtectionProvider protection)
    : ICalendarConnectionStore
{
    public const string SortKey = "CALCONN";

    private const string ProtectionPurpose = "DispatchAi.Calendar.RefreshToken.v1";

    public async Task<CalendarConnection?> GetAsync(CancellationToken cancellationToken = default)
    {
        var response = await table.GetItemAsync(new GetItemRequest { Key = Key(), ConsistentRead = true }, cancellationToken);
        if (!response.IsItemSet)
        {
            return null;
        }

        var item = response.Item;
        return new CalendarConnection(
            item["Provider"].S,
            item["CalendarId"].S,
            item.TryGetValue("CalendarName", out var name) ? name.S : null,
            Enum.Parse<CalendarStatus>(item["Status"].S),
            Protector().Unprotect(item["RefreshToken"].S),
            DateTimeOffset.Parse(item["ConnectedAtUtc"].S, CultureInfo.InvariantCulture));
    }

    public Task SaveAsync(CalendarConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var item = Key();
        item["Provider"] = new() { S = connection.Provider };
        item["CalendarId"] = new() { S = connection.CalendarId };
        if (connection.CalendarName is { Length: > 0 } name)
        {
            item["CalendarName"] = new() { S = name };
        }

        item["Status"] = new() { S = connection.Status.ToString() };
        item["RefreshToken"] = new() { S = Protector().Protect(connection.RefreshToken) };
        item["ConnectedAtUtc"] = new() { S = connection.ConnectedAtUtc.ToString("O", CultureInfo.InvariantCulture) };
        return table.PutItemAsync(new PutItemRequest { Item = item }, cancellationToken);
    }

    public Task DeleteAsync(CancellationToken cancellationToken = default) =>
        table.DeleteItemAsync(new DeleteItemRequest { Key = Key() }, cancellationToken);

    private IDataProtector Protector() => protection.CreateProtector(ProtectionPurpose, tenant.TenantId);

    private Dictionary<string, AttributeValue> Key() => new()
    {
        [DispatchTable.PartitionKey] = new() { S = keys.Tenant },
        [DispatchTable.SortKey] = new() { S = SortKey },
    };
}
