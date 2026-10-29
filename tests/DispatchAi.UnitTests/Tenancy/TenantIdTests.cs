using DispatchAi.Domain.Tenancy;

namespace DispatchAi.UnitTests.Tenancy;

public sealed class TenantIdTests
{
    [Fact]
    public void Cannot_be_created_from_an_empty_guid()
    {
        Assert.Throws<ArgumentException>(() => new TenantId(Guid.Empty));
    }

    [Fact]
    public void Default_value_is_recognisable_as_empty()
    {
        Assert.True(default(TenantId).IsEmpty);
    }

    [Fact]
    public void Formats_as_32_hex_digits_for_storage_keys()
    {
        var id = new TenantId(Guid.Parse("0a6c1d2e-0000-4000-8000-00000000000a"));

        Assert.Equal("0a6c1d2e00004000800000000000000a", id.ToString());
    }

    [Fact]
    public void Two_ids_with_the_same_value_are_equal()
    {
        var value = Guid.NewGuid();

        Assert.Equal(new TenantId(value), new TenantId(value));
    }
}
