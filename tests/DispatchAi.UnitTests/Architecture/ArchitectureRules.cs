using System.Reflection;
using Amazon.DynamoDBv2;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.UnitTests.Architecture;

/// <summary>
/// Reflection checks for the tenant-isolation rules the compiler cannot enforce (design D6). Each returns the
/// violations it finds, so tests can assert both "none in the real code" and "a planted violation is caught".
/// </summary>
public static class ArchitectureRules
{
    private const BindingFlags AllDeclared =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    private static readonly Type[] AllowedDynamoDbConsumers = [typeof(TenantScopedTable), typeof(PlatformTable)];

    /// <summary>
    /// Store types (name ends in <c>Store</c>, class or interface) must not take a tenant id: the tenant comes only
    /// from <c>ITenantContext</c>. Any method parameter whose name contains "tenant" is a violation.
    /// </summary>
    public static IReadOnlyList<string> StoreMethodsWithTenantParameter(IEnumerable<Type> types) =>
    [
        .. from type in types
           where type.Name.EndsWith("Store", StringComparison.Ordinal)
           from method in type.GetMethods(AllDeclared)
           where !method.IsSpecialName // property accessors
           from parameter in method.GetParameters()
           where parameter.Name?.Contains("tenant", StringComparison.OrdinalIgnoreCase) == true
           select $"{type.FullName}.{method.Name}({parameter.Name})",
    ];

    /// <summary>
    /// Only <see cref="TenantScopedTable"/> and <see cref="PlatformTable"/> may receive <see cref="IAmazonDynamoDB"/>
    /// through a constructor. Their abstract base <see cref="GuardedTable"/> receives it from them and is allowed too.
    /// </summary>
    public static IReadOnlyList<string> TypesInjectingDynamoDbClient(IEnumerable<Type> types) =>
    [
        .. from type in types
           where !AllowedDynamoDbConsumers.Contains(type) && type != typeof(GuardedTable)
           where type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
               .Any(c => c.GetParameters().Any(p => typeof(IAmazonDynamoDB).IsAssignableFrom(p.ParameterType)))
           select type.FullName!,
    ];

    /// <summary>
    /// A new <see cref="GuardedTable"/> subclass could allow any partition key, so only the two known tables may
    /// derive from it.
    /// </summary>
    public static IReadOnlyList<string> UnexpectedGuardedTables(IEnumerable<Type> types) =>
    [
        .. from type in types
           where type.IsSubclassOf(typeof(GuardedTable)) && !AllowedDynamoDbConsumers.Contains(type)
           select type.FullName!,
    ];

    /// <summary>
    /// The Application layer stays provider-neutral (calendar design C1): no field, property, parameter or return type
    /// of an Application type comes from <c>System.Net.Http</c> or from a Google namespace. Adapters live in
    /// Infrastructure.
    /// </summary>
    public static IReadOnlyList<string> ApplicationMembersUsingProviderTypes(IEnumerable<Type> types) =>
    [
        .. ApplicationMemberUses(types).Distinct(StringComparer.Ordinal),
    ];

    private static IEnumerable<string> ApplicationMemberUses(IEnumerable<Type> types) =>
    [
        .. from type in types
           where type.Namespace?.StartsWith("DispatchAi.Application", StringComparison.Ordinal) == true
           from used in MemberTypes(type)
           where IsProviderType(used)
           select $"{type.FullName} uses {used.FullName}",
    ];

    private static IEnumerable<Type> MemberTypes(Type type) =>
        type.GetFields(AllDeclared).Select(f => f.FieldType)
            .Concat(type.GetProperties(AllDeclared).Select(p => p.PropertyType))
            .Concat(type.GetConstructors(AllDeclared).SelectMany(c => c.GetParameters()).Select(p => p.ParameterType))
            .Concat(type.GetMethods(AllDeclared).SelectMany(m => m.GetParameters().Select(p => p.ParameterType).Append(m.ReturnType)))
            .SelectMany(Unwrap);

    private static IEnumerable<Type> Unwrap(Type type) =>
        type.IsGenericType ? type.GetGenericArguments().SelectMany(Unwrap).Prepend(type) : type.HasElementType ? Unwrap(type.GetElementType()!) : [type];

    private static bool IsProviderType(Type type) =>
        type.Namespace is { } ns && (ns.StartsWith("System.Net.Http", StringComparison.Ordinal) || ns.Contains("Google", StringComparison.Ordinal));

    /// <summary>All types of the production assemblies (Api, Application, Domain, Infrastructure).</summary>
    public static IEnumerable<Type> ProductionTypes() =>
        new[]
        {
            typeof(DispatchAi.Api.DispatchAiApp).Assembly,
            typeof(DispatchAi.Application.Tenancy.ITenantContext).Assembly,
            typeof(DispatchAi.Domain.Workflows.ConditionEvaluator).Assembly,
            typeof(TenantScopedTable).Assembly,
        }.SelectMany(a => a.GetTypes());
}
