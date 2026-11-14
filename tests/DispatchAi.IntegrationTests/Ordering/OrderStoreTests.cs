using DispatchAi.Application.Tenancy;
using DispatchAi.Domain.Orders;
using DispatchAi.Infrastructure.Ordering;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.IntegrationTests.Persistence;
using Microsoft.Extensions.Options;

namespace DispatchAi.IntegrationTests.Ordering;

/// <summary>kitchen-orders task 1.2 (design K2): a day's orders from GSI1, and versioned status changes.</summary>
public sealed class OrderStoreTests(DynamoDbTableFixture table) : IClassFixture<DynamoDbTableFixture>
{
    private static readonly DateTimeOffset Day = new(2026, 11, 13, 6, 0, 0, TimeSpan.Zero); // midnight in Chicago

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private DynamoOrderStore Store(string tenantId)
    {
        var context = new TenantContext();
        context.Set(tenantId);
        var options = Options.Create(new DynamoDbOptions { TableName = table.TableName });
        return new DynamoOrderStore(new TenantScopedTable(table.Client, context, options), new TenantKeys(context));
    }

    private static PlacedOrder Order(string number, DateTimeOffset placedAtUtc) =>
        new($"ord-{Guid.NewGuid():N}", number, [new OrderLine("L1", "it_x", "Chicken biryani", 1, [], 1400, null)], new OrderTotals(1400, 116, 1516, 825),
            "Ram", "+12175550142", placedAtUtc.AddMinutes(20), placedAtUtc, "conv-1", 1, true);

    private static string Tenant() => $"tenant-{Guid.NewGuid():N}";

    // spec "Another restaurant" (at the store), and the day's edges: from included, to excluded.
    [Fact]
    public async Task A_day_lists_its_own_orders_oldest_first_and_nothing_else()
    {
        var (mine, theirs) = (Store(Tenant()), Store(Tenant()));
        var first = Order("C-101", Day);
        var second = Order("C-102", Day.AddHours(5));
        var lastMinute = Order("C-103", Day.AddDays(1).AddTicks(-10));
        await mine.SaveAsync(second, Ct);
        await mine.SaveAsync(first, Ct);
        await mine.SaveAsync(lastMinute, Ct);
        await mine.SaveAsync(Order("B-120", Day.AddSeconds(-1)), Ct); // the day before
        await mine.SaveAsync(Order("D-101", Day.AddDays(1)), Ct); // the next day
        await theirs.SaveAsync(Order("C-101", Day.AddHours(1)), Ct);

        var listed = await mine.ListAsync(Day, Day.AddDays(1), Ct);

        Assert.Equal(["C-101", "C-102", "C-103"], listed.Select(o => o.Number));
        Assert.Equal(first.OrderId, listed[0].OrderId);
    }

    [Fact]
    public async Task A_change_saves_the_next_version()
    {
        var store = Store(Tenant());
        var order = Order("C-101", Day);
        await store.SaveAsync(order, Ct);

        var accepted = await store.UpdateAsync(order with { Status = OrderStatuses.Accepted, AcceptedAtUtc = Day.AddMinutes(1) }, 1, Ct);
        var ready = await store.UpdateAsync(accepted! with { Status = OrderStatuses.Ready }, accepted.Version, Ct);

        Assert.Equal((2L, 3L), (accepted.Version, ready!.Version));
        var stored = await store.GetAsync(order.OrderId, Ct);
        Assert.Equal((OrderStatuses.Ready, 3L, (DateTimeOffset?)Day.AddMinutes(1)), (stored!.Status, stored.Version, stored.AcceptedAtUtc));
        Assert.Equal([OrderStatuses.Ready], (await store.ListAsync(Day, Day.AddDays(1), Ct)).Select(o => o.Status)); // still on the index
    }

    // spec "Two tablets at once"
    [Fact]
    public async Task A_change_from_an_old_version_is_refused()
    {
        var store = Store(Tenant());
        var order = Order("C-101", Day);
        await store.SaveAsync(order, Ct);
        Assert.NotNull(await store.UpdateAsync(order with { Status = OrderStatuses.Accepted }, 1, Ct));

        var stale = await store.UpdateAsync(order with { Status = OrderStatuses.Cancelled, CancelReason = "other" }, 1, Ct);

        Assert.Null(stale);
        Assert.Equal((OrderStatuses.Accepted, 2L), ((await store.GetAsync(order.OrderId, Ct))!.Status, (await store.GetAsync(order.OrderId, Ct))!.Version));
    }

    // The same race later in the order's life: both screens saw version 2.
    [Fact]
    public async Task A_change_from_an_old_version_is_refused_at_any_version()
    {
        var store = Store(Tenant());
        var order = Order("C-101", Day);
        await store.SaveAsync(order, Ct);
        var accepted = (await store.UpdateAsync(order with { Status = OrderStatuses.Accepted }, 1, Ct))!;
        Assert.NotNull(await store.UpdateAsync(accepted with { Status = OrderStatuses.Ready }, 2, Ct));

        var stale = await store.UpdateAsync(accepted with { Status = OrderStatuses.Cancelled, CancelReason = "other" }, 2, Ct);

        Assert.Null(stale);
        Assert.Equal((OrderStatuses.Ready, 3L), ((await store.GetAsync(order.OrderId, Ct))!.Status, (await store.GetAsync(order.OrderId, Ct))!.Version));
    }

    [Fact]
    public async Task An_order_that_does_not_exist_is_not_created_by_a_change()
    {
        var store = Store(Tenant());
        var ghost = Order("C-199", Day);

        Assert.Null(await store.UpdateAsync(ghost with { Status = OrderStatuses.Accepted }, 1, Ct));
        Assert.Null(await store.GetAsync(ghost.OrderId, Ct));
    }

    [Fact]
    public async Task Another_restaurant_cannot_change_an_order()
    {
        var (mine, theirs) = (Store(Tenant()), Store(Tenant()));
        var order = Order("C-101", Day);
        await mine.SaveAsync(order, Ct);

        Assert.Null(await theirs.UpdateAsync(order with { Status = OrderStatuses.Cancelled, CancelReason = "other" }, 1, Ct));
        Assert.Equal(OrderStatuses.Placed, (await mine.GetAsync(order.OrderId, Ct))!.Status);
    }
}
