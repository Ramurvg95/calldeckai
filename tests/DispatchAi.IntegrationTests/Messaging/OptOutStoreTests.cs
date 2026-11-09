using DispatchAi.Infrastructure.Messaging;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.IntegrationTests.Persistence;
using Microsoft.Extensions.Options;

namespace DispatchAi.IntegrationTests.Messaging;

/// <summary>Caller-confirmations task 1.2: the platform opt-out list on DynamoDB Local (design T5).</summary>
public sealed class OptOutStoreTests(DynamoDbTableFixture fixture) : IClassFixture<DynamoDbTableFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private DynamoOptOutStore Store() =>
        new(new PlatformTable(fixture.Client, Options.Create(new DynamoDbOptions { TableName = fixture.TableName })));

    private static string NewNumber() => "+1555" + Random.Shared.Next(1_000_000, 9_999_999).ToString(System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public async Task An_opted_out_number_is_reported_as_such_and_others_are_not()
    {
        var number = NewNumber();

        await Store().AddAsync(number, DateTimeOffset.UtcNow, Ct);

        Assert.True(await Store().IsOptedOutAsync(number, Ct));
        Assert.False(await Store().IsOptedOutAsync(NewNumber(), Ct));
    }

    [Fact]
    public async Task Opting_out_twice_is_harmless_and_opting_back_in_removes_it()
    {
        var number = NewNumber();
        await Store().AddAsync(number, DateTimeOffset.UtcNow, Ct);
        await Store().AddAsync(number, DateTimeOffset.UtcNow, Ct);

        await Store().RemoveAsync(number, Ct);

        Assert.False(await Store().IsOptedOutAsync(number, Ct));
    }

    [Theory]
    [InlineData("555-0123")]
    [InlineData("+1 555 555 0123")]
    [InlineData("")]
    public async Task Only_e164_numbers_are_keys(string number) =>
        await Assert.ThrowsAsync<ArgumentException>(() => Store().IsOptedOutAsync(number, Ct));
}
