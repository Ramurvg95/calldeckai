using System.Reflection;
using Amazon.DynamoDBv2;
using DispatchAi.Application.Tenancy;
using DispatchAi.Domain.Tenancy;

namespace DispatchAi.IntegrationTests.Architecture;

/// <summary>
/// Reflection-based checks of the rules in design D1 and D6. Each returns human-readable violations, so a failing
/// test says exactly which type broke which rule.
/// </summary>
public static class ArchitectureRules
{
    private const BindingFlags AllMembers =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    /// <summary>
    /// Rule 1 (D6): storage ports and implementations (types named <c>*Store</c>) never take a tenant id. The tenant
    /// comes from <c>ITenantContext</c>, so a caller cannot ask a store for another tenant's data by passing an id.
    /// Flags any parameter of type <see cref="TenantId"/>, or any parameter whose name mentions "tenant", except an
    /// injected <see cref="ITenantContext"/>, which is the sanctioned way for a store to learn the tenant.
    /// </summary>
    public static IReadOnlyList<string> StoreMethodsWithTenantParameters(IEnumerable<Type> types) =>
        types
            .Where(t => t.Name.EndsWith("Store", StringComparison.Ordinal) && !IsCompilerGenerated(t))
            .SelectMany(t => t.GetMethods(AllMembers).Cast<MethodBase>().Concat(t.GetConstructors(AllMembers))
                .SelectMany(m => m.GetParameters()
                    .Where(p => !typeof(ITenantContext).IsAssignableFrom(p.ParameterType))
                    .Where(p => UnwrapNullable(p.ParameterType) == typeof(TenantId) ||
                                (p.Name?.Contains("tenant", StringComparison.OrdinalIgnoreCase) ?? false))
                    .Select(p => $"{t.FullName}.{m.Name}({p.ParameterType.Name} {p.Name})")))
            .ToList();

    /// <summary>
    /// Rule 2 (D6): only the allow-listed types may hold the DynamoDB client, through a constructor parameter, field or
    /// property. Everything else must go through <c>TenantScopedTable</c> or <c>PlatformTable</c>, which check every key.
    /// </summary>
    public static IReadOnlyList<string> DynamoDbClientHoldersOutside(IEnumerable<Type> types, IReadOnlySet<Type> allowed) =>
        types
            .Where(t => !allowed.Contains(OutermostType(t)))
            .SelectMany(t =>
                t.GetConstructors(AllMembers).SelectMany(c => c.GetParameters())
                    .Where(p => IsDynamoDbClient(p.ParameterType))
                    .Select(p => $"{t.FullName}: constructor parameter '{p.Name}'")
                .Concat(t.GetFields(AllMembers)
                    .Where(f => IsDynamoDbClient(f.FieldType))
                    .Select(f => $"{t.FullName}: field '{f.Name}'"))
                .Concat(t.GetProperties(AllMembers)
                    .Where(p => IsDynamoDbClient(p.PropertyType))
                    .Select(p => $"{t.FullName}: property '{p.Name}'")))
            .ToList();

    /// <summary>Rule 3 (D1): an assembly must not reference any assembly whose name starts with a forbidden prefix.</summary>
    public static IReadOnlyList<string> ForbiddenReferences(Assembly assembly, params string[] forbiddenPrefixes) =>
        assembly.GetReferencedAssemblies()
            .Where(r => forbiddenPrefixes.Any(prefix => r.Name!.StartsWith(prefix, StringComparison.Ordinal)))
            .Select(r => $"{assembly.GetName().Name} references {r.Name}")
            .ToList();

    private static bool IsDynamoDbClient(Type type) =>
        typeof(IAmazonDynamoDB).IsAssignableFrom(type) || typeof(AmazonDynamoDBClient).IsAssignableFrom(type);

    private static Type UnwrapNullable(Type type) => Nullable.GetUnderlyingType(type) ?? type;

    private static bool IsCompilerGenerated(Type type) => type.Name.Contains('<');

    // Lambdas and closures compile into nested types; judge them by the type that declared them.
    private static Type OutermostType(Type type)
    {
        while (type.DeclaringType is { } outer)
        {
            type = outer;
        }

        return type;
    }
}
