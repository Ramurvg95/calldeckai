using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Telephony;
using DispatchAi.Application.Tenancy;
using DispatchAi.Domain.Validation;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.Infrastructure.Seeding;
using Microsoft.Extensions.Options;

namespace DispatchAi.Api;

/// <summary>
/// One-off commands run with the app's own configuration instead of starting the web server:
/// <c>dotnet run --project src/DispatchAi.Api -- init-table</c> or <c>-- seed [file]</c>.
/// </summary>
public static class AdminCommands
{
    public const string InitTable = "init-table";
    public const string Seed = "seed";
    public const string DefaultSeedFile = "seed/demo-tenant.json";
    public const string GrantAdmin = "grant-admin";
    public const string RevokeAdmin = "revoke-admin";

    /// <summary>
    /// Development only: makes a user (their token's <c>sub</c>) a platform admin, or stops it (tenant-onboarding). The
    /// only way to grant it: no web request can.
    /// </summary>
    public static async Task<int> PlatformAdminAsync(WebApplication app, bool grant, string? user)
    {
        var command = grant ? GrantAdmin : RevokeAdmin;
        if (!app.Environment.IsDevelopment())
        {
            await Console.Error.WriteLineAsync($"The {command} command runs only in the Development environment (current: {app.Environment.EnvironmentName}).");
            return 1;
        }

        if (string.IsNullOrWhiteSpace(user))
        {
            await Console.Error.WriteLineAsync($"Usage: dotnet run --project src/DispatchAi.Api -- {command} <user>   (the user is the token's sub)");
            return 1;
        }

        var options = app.Services.GetRequiredService<IOptions<DynamoDbOptions>>().Value;
        try
        {
            if (!string.IsNullOrWhiteSpace(options.ServiceUrl))
            {
                await DynamoDbLocal.EnsureReachableAsync(options.ServiceUrl);
            }

            await using var scope = app.Services.CreateAsyncScope();
            var admins = scope.ServiceProvider.GetRequiredService<IPlatformAdminStore>();
            if (grant)
            {
                await admins.GrantAsync(user);
                Console.WriteLine($"'{user}' is now a platform admin: they can open the admin area and every business in it.");
            }
            else
            {
                Console.WriteLine(await admins.RevokeAsync(user)
                    ? $"'{user}' is no longer a platform admin."
                    : $"'{user}' was not a platform admin; nothing changed.");
            }

            return 0;
        }
        catch (ResourceNotFoundException)
        {
            await Console.Error.WriteLineAsync($"Table '{options.TableName}' does not exist. Run the {InitTable} command first.");
        }
        catch (Exception ex) when (ex is DynamoDbLocalUnavailableException or ArgumentException)
        {
            await Console.Error.WriteLineAsync(ex.Message);
        }

        return 1;
    }

    public static async Task<int> InitTableAsync(WebApplication app)
    {
        var options = app.Services.GetRequiredService<IOptions<DynamoDbOptions>>().Value;
        if (string.IsNullOrWhiteSpace(options.TableName))
        {
            await Console.Error.WriteLineAsync($"{DynamoDbOptions.SectionName}:TableName is not configured.");
            return 1;
        }

        try
        {
            if (!string.IsNullOrWhiteSpace(options.ServiceUrl))
            {
                await DynamoDbLocal.EnsureReachableAsync(options.ServiceUrl);
            }

            await DispatchTable.EnsureCreatedAsync(app.Services.GetRequiredService<IAmazonDynamoDB>(), options.TableName);
        }
        catch (Exception ex) when (ex is DynamoDbLocalUnavailableException or InvalidOperationException)
        {
            await Console.Error.WriteLineAsync(ex.Message);
            return 1;
        }

        Console.WriteLine(
            $"Table '{options.TableName}' is ready at {options.ServiceUrl ?? $"AWS {options.Region}"} " +
            $"(index {DispatchTable.Gsi1Name}, TTL on {DispatchTable.TimeToLiveAttribute}).");
        return 0;
    }

    /// <summary>Development only: creates or updates the tenant described by a seed file. Safe to run repeatedly.</summary>
    public static async Task<int> SeedAsync(WebApplication app, string seedFile)
    {
        if (!app.Environment.IsDevelopment())
        {
            await Console.Error.WriteLineAsync(
                $"The seed command runs only in the Development environment (current: {app.Environment.EnvironmentName}).");
            return 1;
        }

        if (ResolveFromAncestors(seedFile) is not { } resolved)
        {
            await Console.Error.WriteLineAsync($"Seed file '{seedFile}' was not found in '{Environment.CurrentDirectory}' or its parent folders.");
            return 1;
        }

        seedFile = resolved;

        var options = app.Services.GetRequiredService<IOptions<DynamoDbOptions>>().Value;
        try
        {
            if (!string.IsNullOrWhiteSpace(options.ServiceUrl))
            {
                await DynamoDbLocal.EnsureReachableAsync(options.ServiceUrl);
            }

            var seed = TenantSeeder.Load(seedFile);
            var version = await app.Services.GetRequiredService<TenantSeeder>().SeedAsync(seed);
            Console.WriteLine(
                $"Seeded tenant '{seed.TenantId}' from {seedFile}: profile (version {version}; replaces any settings edited in the dashboard), " +
                $"{seed.TradeConfigurations?.Count ?? 0} trade configuration(s), " +
                $"{seed.PhoneNumbers.Count} phone number(s), {seed.MemberUserSubs.Count} member(s).");
            return 0;
        }
        catch (ResourceNotFoundException)
        {
            await Console.Error.WriteLineAsync($"Table '{options.TableName}' does not exist. Run the {InitTable} command first.");
        }
        catch (Exception ex) when (ex is DynamoDbLocalUnavailableException or ValidationFailedException
            or PhoneNumberConflictException or System.Text.Json.JsonException or ArgumentException)
        {
            await Console.Error.WriteLineAsync(ex.Message);
        }

        return 1;
    }

    // `dotnet run --project src/DispatchAi.Api` starts in the project folder, so a path relative to the repository
    // root (the documented default) is looked up in each parent folder too.
    private static string? ResolveFromAncestors(string path)
    {
        if (Path.IsPathRooted(path))
        {
            return File.Exists(path) ? path : null;
        }

        for (var dir = new DirectoryInfo(Environment.CurrentDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, path);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
