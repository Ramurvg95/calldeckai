using Amazon.SimpleSystemsManagement;
using Amazon.SimpleSystemsManagement.Model;
using Microsoft.Extensions.Configuration;

namespace DispatchAi.Infrastructure.Configuration;

/// <summary>
/// Secrets from SSM Parameter Store in the AWS pilot (deploy-aws-pilot design H3): every parameter under one path, read
/// once at start with decryption, as configuration keys. <c>/dispatch-ai/pilot/Vapi/WebhookSecret</c> becomes
/// <c>Vapi:WebhookSecret</c>. Only when <c>Ssm:Path</c> is set: local runs and tests never call AWS.
/// </summary>
public static class ParameterStoreConfiguration
{
    public const string PathKey = "Ssm:Path";

    /// <summary>The path to read, or null when parameters are not used (everywhere but the pilot).</summary>
    public static string? PathFrom(IConfiguration configuration) =>
        configuration[PathKey] is { Length: > 0 } path ? "/" + path.Trim('/') + "/" : null;

    /// <summary>The configuration key for a parameter name under the path, or null for a name outside it.</summary>
    public static string? KeyFor(string path, string name)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(name);
        return name.StartsWith(path, StringComparison.Ordinal) && name.Length > path.Length
            ? name[path.Length..].Replace('/', ':')
            : null;
    }

    /// <summary>Every parameter under the path, page by page. Fails when SSM cannot be read: the app must not start without its secrets.</summary>
    /// <param name="page">One <c>GetParametersByPath</c> call (the SSM client's, or a test's).</param>
    public static async Task<IReadOnlyDictionary<string, string?>> LoadAsync(
        Func<GetParametersByPathRequest, CancellationToken, Task<GetParametersByPathResponse>> page, string path, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        string? next = null;
        do
        {
            var response = await page(new GetParametersByPathRequest { Path = path, Recursive = true, WithDecryption = true, NextToken = next }, cancellationToken);
            foreach (var parameter in response.Parameters ?? [])
            {
                if (KeyFor(path, parameter.Name) is { } key)
                {
                    values[key] = parameter.Value;
                }
            }

            next = response.NextToken;
        }
        while (!string.IsNullOrEmpty(next));

        return values;
    }

    /// <summary>
    /// Adds the path's parameters to configuration when <c>Ssm:Path</c> is set. Logs only how many were read, never names
    /// with values.
    /// </summary>
    public static void AddParameterStore(this IConfigurationManager configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (PathFrom(configuration) is not { } path)
        {
            return;
        }

        using var ssm = new AmazonSimpleSystemsManagementClient();
        var values = LoadAsync((request, token) => ssm.GetParametersByPathAsync(request, token), path).GetAwaiter().GetResult();
        configuration.AddInMemoryCollection(values);
        Console.WriteLine($"Configuration: {values.Count} parameter(s) read from {path}.");
    }
}
