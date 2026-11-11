using DispatchAi.Api;

if (args is [AdminCommands.InitTable, .. var commandArgs])
{
    await using var commandApp = DispatchAiApp.Build(commandArgs);
    return await AdminCommands.InitTableAsync(commandApp);
}

if (args is [AdminCommands.Seed, .. var seedArgs])
{
    var seedFile = seedArgs.FirstOrDefault(a => !a.StartsWith('-')) ?? AdminCommands.DefaultSeedFile;
    await using var commandApp = DispatchAiApp.Build([.. seedArgs.Where(a => a != seedFile)]);
    return await AdminCommands.SeedAsync(commandApp, seedFile);
}

if (args is [AdminCommands.GrantAdmin or AdminCommands.RevokeAdmin, .. var adminArgs])
{
    var user = adminArgs.FirstOrDefault(a => !a.StartsWith('-'));
    await using var commandApp = DispatchAiApp.Build([.. adminArgs.Where(a => a != user)]);
    return await AdminCommands.PlatformAdminAsync(commandApp, grant: args[0] == AdminCommands.GrantAdmin, user);
}

var app = DispatchAiApp.Build(args);

await app.RunAsync();

return 0;

// Makes the compiler-generated Program class visible to WebApplicationFactory<Program> in the test projects.
public partial class Program;
