using DispatchAi.Application.Tenancy;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.UnitTests.Tenancy;

public sealed class TenantContextAndKeysTests
{
    [Fact]
    public void Context_is_unset_until_set()
    {
        var context = new TenantContext();

        Assert.False(context.IsSet);
        Assert.Throws<InvalidOperationException>(() => context.TenantId);
    }

    [Fact]
    public void Context_returns_the_tenant_it_was_set_to()
    {
        var context = new TenantContext();

        context.Set("tenant-a");

        Assert.True(context.IsSet);
        Assert.Equal("tenant-a", context.TenantId);
    }

    [Fact]
    public void Setting_the_context_twice_throws_and_keeps_the_first_tenant()
    {
        var context = new TenantContext();
        context.Set("tenant-a");

        Assert.Throws<InvalidOperationException>(() => context.Set("tenant-b"));
        Assert.Throws<InvalidOperationException>(() => context.Set("tenant-a"));
        Assert.Equal("tenant-a", context.TenantId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a#b")]   // would let a tenant id name another tenant's key prefix
    [InlineData("a b")]
    [InlineData("tenant/a")]
    public void Invalid_tenant_ids_are_rejected(string tenantId)
    {
        var context = new TenantContext();

        Assert.Throws<ArgumentException>(() => context.Set(tenantId));
        Assert.False(context.IsSet);
    }

    [Fact]
    public void Keys_are_built_from_the_context()
    {
        var context = new TenantContext();
        context.Set("tenant-a");
        var keys = new TenantKeys(context);

        Assert.Equal("T#tenant-a", keys.Tenant);
        Assert.Equal("T#tenant-a#RES#r1", keys.Resource("r1"));
        Assert.Equal("T#tenant-a#CONV", keys.ConversationList);
    }

    [Fact]
    public void Keys_without_context_throw()
    {
        var keys = new TenantKeys(new TenantContext());

        Assert.Throws<InvalidOperationException>(() => keys.Tenant);
    }

    [Theory]
    [InlineData("")]
    [InlineData("r#1")]
    public void Key_segments_with_separator_or_empty_are_rejected(string segment)
    {
        var context = new TenantContext();
        context.Set("tenant-a");

        Assert.Throws<ArgumentException>(() => new TenantKeys(context).Resource(segment));
    }

    [Theory]
    [InlineData("T#abc", true)]
    [InlineData("T#abc#RES#r1", true)]
    [InlineData("T#abcd", false)]
    [InlineData("T#ab", false)]
    [InlineData("PHONE#abc", false)]
    public void Belongs_to_requires_exact_tenant_or_separator(string partitionKey, bool expected) =>
        Assert.Equal(expected, TenantKeys.BelongsTo(partitionKey, "abc"));
}
