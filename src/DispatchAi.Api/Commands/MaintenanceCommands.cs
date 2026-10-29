using System.Text.Json;
using System.Text.Json.Serialization;
using DispatchAi.Application.Seeding;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.Api.Commands;

/// <summary>
/// One-off development and maintenance commands, run instead of the web server:
/// <code>
/// dotnet run --project src/DispatchAi.Api -- init-table
/// dotnet run --project src/DispatchAi.Api -- seed seed/demo-tenant.json
/// </code>
/// </summary>
public static class MaintenanceCommands
{
    public static readonly JsonSerializerOptions SeedJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>Returns an exit code if <paramref name="args"/> named a command, or null to start the web server.</summary>
    public static async Task<int?> TryRunAsync(string[] args)
    {
        switch (args)
        {
            case ["init-table", .. var rest]:
                return await InitTableAsync(rest);
            case ["seed", var path, .. var rest]:
                return await SeedAsync(path, rest);
            case ["seed"]:
                await Console.Error.WriteLineAsync("Usage: seed <path-to-seed.json>   for example: seed seed/demo-tenant.json");
                return 2;
            default:
                return null;
        }
    }

    public static TenantSeed LoadSeed(string path) =>
        JsonSerializer.Deserialize<TenantSeed>(File.ReadAllText(path), SeedJson)
        ?? throw new InvalidDataException($"Seed file '{path}' is empty.");

    private static async Task<int> InitTableAsync(string[] hostArgs)
    {
        await using var app = DispatchAiApp.Build(hostArgs);
        var result = await app.Services.GetRequiredService<TableInitializer>().EnsureCreatedAsync(CancellationToken.None);
        Console.WriteLine(result.Created
            ? $"Table '{result.TableName}' created and ready."
            : $"Table '{result.TableName}' already exists and is ready.");
        return 0;
    }

    private static async Task<int> SeedAsync(string path, string[] hostArgs)
    {
        var candidates = SeedPathCandidates(path);
        var found = candidates.FirstOrDefault(File.Exists);
        if (found is null)
        {
            await Console.Error.WriteLineAsync($"Seed file not found. Looked in:{Environment.NewLine}  {string.Join($"{Environment.NewLine}  ", candidates)}");
            return 2;
        }

        var seed = LoadSeed(found);
        await using var app = DispatchAiApp.Build(hostArgs);

        // A fresh scope gives the seeder its own tenant context, bound to the seed's tenant.
        await using var scope = app.Services.CreateAsyncScope();
        var errors = await scope.ServiceProvider.GetRequiredService<TenantSeeder>().ApplyAsync(seed, CancellationToken.None);

        if (errors.Count > 0)
        {
            await Console.Error.WriteLineAsync($"Seed '{path}' was not applied:");
            foreach (var error in errors)
            {
                await Console.Error.WriteLineAsync($"  - {error.Field}: {error.Message}");
            }

            return 1;
        }

        Console.WriteLine(
            $"Seeded '{seed.Name}' (tenant {seed.TenantId:N}): profile with {string.Join(", ", seed.Profile.EnabledTrades)}; " +
            $"phone {seed.PhoneNumber.E164}; {seed.Members.Count} dashboard member(s).");
        return 0;
    }

    // `dotnet run --project src/DispatchAi.Api` starts the app with the project folder as its working directory,
    // so a relative path such as seed/demo-tenant.json is also tried from the repository root.
    private static List<string> SeedPathCandidates(string path)
    {
        var candidates = new List<string> { Path.GetFullPath(path) };
        if (Path.IsPathRooted(path))
        {
            return candidates;
        }

        for (var directory = new DirectoryInfo(Directory.GetCurrentDirectory()); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "DispatchAi.slnx")))
            {
                candidates.Add(Path.GetFullPath(Path.Combine(directory.FullName, path)));
                break;
            }
        }

        return candidates.Distinct().ToList();
    }
}
