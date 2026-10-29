using DispatchAi.Application.Tenancy;
using DispatchAi.Domain.Tenancy;

namespace DispatchAi.UnitTests.Tenancy;

public sealed class TenantContextTests
{
    private static readonly TenantId s_tenantA = new(Guid.Parse("0a6c1d2e-0000-4000-8000-00000000000a"));
    private static readonly TenantId s_tenantB = new(Guid.Parse("0b6c1d2e-0000-4000-8000-00000000000b"));

    [Fact]
    public void Starts_unset_and_refuses_to_return_a_tenant()
    {
        var context = new TenantContext();

        Assert.False(context.IsSet);
        var error = Assert.Throws<InvalidOperationException>(() => context.TenantId);
        Assert.Contains("No tenant is set", error.Message);
    }

    [Fact]
    public void Returns_the_tenant_once_set()
    {
        var context = new TenantContext();

        context.Set(s_tenantA);

        Assert.True(context.IsSet);
        Assert.Equal(s_tenantA, context.TenantId);
    }

    [Fact]
    public void Setting_a_different_tenant_twice_throws_and_keeps_the_first()
    {
        var context = new TenantContext();
        context.Set(s_tenantA);

        Assert.Throws<InvalidOperationException>(() => context.Set(s_tenantB));
        Assert.Equal(s_tenantA, context.TenantId);
    }

    [Fact]
    public void Setting_the_same_tenant_twice_also_throws()
    {
        var context = new TenantContext();
        context.Set(s_tenantA);

        Assert.Throws<InvalidOperationException>(() => context.Set(s_tenantA));
    }

    [Fact]
    public void Refuses_an_empty_tenant_id()
    {
        var context = new TenantContext();

        Assert.Throws<ArgumentException>(() => context.Set(default));
        Assert.False(context.IsSet);
    }
}
