using System.Reflection;
using DispatchAi.Api;
using DispatchAi.Application.Tenancy;
using DispatchAi.Domain.Tenancy;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.IntegrationTests.Architecture;

/// <summary>
/// Enforces design D1 (layering) and D6 (tenant isolation) on the compiled application code. Each rule is also run
/// against the deliberately broken examples in <see cref="ViolationExamples"/>, which proves the rule can fail.
/// </summary>
public sealed class ArchitectureTests
{
    private static readonly Assembly s_domain = typeof(TenantId).Assembly;
    private static readonly Assembly s_application = typeof(ITenantContext).Assembly;
    private static readonly Assembly s_infrastructure = typeof(TenantScopedTable).Assembly;
    private static readonly Assembly s_api = typeof(DispatchAiApp).Assembly;

    private static IEnumerable<Type> ApplicationTypes =>
        new[] { s_domain, s_application, s_infrastructure, s_api }.SelectMany(a => a.GetTypes());

    /// <summary>
    /// The only types allowed to hold the DynamoDB client:
    /// - GuardedTable, TenantScopedTable and PlatformTable check every key before sending a request;
    /// - TableInitializer creates the table and enables TTL; it never reads or writes data items.
    /// </summary>
    private static readonly IReadOnlySet<Type> s_allowedDynamoDbClientHolders = new HashSet<Type>
    {
        typeof(GuardedTable),
        typeof(TenantScopedTable),
        typeof(PlatformTable),
        typeof(TableInitializer),
    };

    [Fact]
    public void Store_methods_never_take_a_tenant_id()
    {
        AssertNoViolations(
            "Store methods must get the tenant from ITenantContext, never from a parameter (design D6)",
            ArchitectureRules.StoreMethodsWithTenantParameters(ApplicationTypes));
    }

    [Fact]
    public void Only_the_guarded_tables_hold_the_DynamoDB_client()
    {
        AssertNoViolations(
            "Only GuardedTable, TenantScopedTable, PlatformTable and TableInitializer may hold the DynamoDB client (design D6)",
            ArchitectureRules.DynamoDbClientHoldersOutside(ApplicationTypes, s_allowedDynamoDbClientHolders));
    }

    [Fact]
    public void Domain_and_Application_do_not_depend_on_AWS_or_ASP_NET_or_outer_layers()
    {
        AssertNoViolations(
            "Domain and Application must not depend on AWS, ASP.NET Core or outer layers (design D1)",
            [
                .. ArchitectureRules.ForbiddenReferences(s_domain,
                    "AWSSDK", "Amazon.", "Microsoft.AspNetCore", "DispatchAi.Application", "DispatchAi.Infrastructure", "DispatchAi.Api"),
                .. ArchitectureRules.ForbiddenReferences(s_application,
                    "AWSSDK", "Amazon.", "Microsoft.AspNetCore", "DispatchAi.Infrastructure", "DispatchAi.Api"),
            ]);
    }

    // Prints every violation in full; xUnit's Assert.Empty truncates long collection items.
    private static void AssertNoViolations(string rule, IReadOnlyList<string> violations)
    {
        if (violations.Count > 0)
        {
            Assert.Fail($"{rule}. Violations:{Environment.NewLine}  - {string.Join($"{Environment.NewLine}  - ", violations)}");
        }
    }

    // ---- The rules must be able to fail: run them against the deliberately broken examples. ----

    [Fact]
    public void Rule_1_flags_a_store_that_takes_a_tenant_id()
    {
        var violations = ArchitectureRules.StoreMethodsWithTenantParameters([typeof(ViolationExamples.LeakyCustomerStore)]);

        Assert.Equal(2, violations.Count);
        Assert.Contains(violations, v => v.Contains("GetAsync(TenantId tenantId)"));
        Assert.Contains(violations, v => v.Contains("FindAsync(Guid tenantGuid)"));
    }

    [Fact]
    public void Rule_1_allows_a_store_that_gets_the_tenant_from_ITenantContext()
    {
        Assert.Empty(ArchitectureRules.StoreMethodsWithTenantParameters([typeof(ViolationExamples.CompliantCustomerStore)]));
    }

    [Fact]
    public void Rule_2_flags_a_class_that_holds_the_DynamoDB_client()
    {
        var violations = ArchitectureRules.DynamoDbClientHoldersOutside(
            [typeof(ViolationExamples.BypassingRepository)], s_allowedDynamoDbClientHolders);

        Assert.Contains(violations, v => v.Contains("constructor parameter 'client'"));
        Assert.Contains(violations, v => v.Contains("field '_client'"));
    }

    [Fact]
    public void Rule_3_flags_a_forbidden_reference()
    {
        // The Infrastructure assembly really does reference the AWS SDK, so the rule must report it.
        Assert.NotEmpty(ArchitectureRules.ForbiddenReferences(s_infrastructure, "AWSSDK"));
    }
}
