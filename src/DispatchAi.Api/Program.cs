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

var app = DispatchAiApp.Build(args);

await app.RunAsync();

return 0;

// Makes the compiler-generated Program class visible to WebApplicationFactory<Program> in the test projects.
public partial class Program;
