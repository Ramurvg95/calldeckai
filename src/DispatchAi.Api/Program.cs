using DispatchAi.Api;
using DispatchAi.Api.Commands;

// Development and maintenance commands (init-table, seed) run instead of the web server.
if (await MaintenanceCommands.TryRunAsync(args) is { } exitCode)
{
    return exitCode;
}

var app = DispatchAiApp.Build(args);

app.Run();

return 0;

// Makes the compiler-generated Program class visible to WebApplicationFactory<Program> in the test projects.
public partial class Program;
