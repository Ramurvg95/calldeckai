using System.Runtime.CompilerServices;

namespace DispatchAi.IntegrationTests;

internal static class TestHostSettings
{
    /// <summary>
    /// Test hosts never reload configuration files. Every host would otherwise watch appsettings and User Secrets, and
    /// with one host per test in several classes the suite ran out of inotify instances (limit 128 in WSL).
    /// </summary>
    [ModuleInitializer]
    internal static void DisableConfigurationReload() =>
        Environment.SetEnvironmentVariable("DOTNET_hostBuilder__reloadConfigOnChange", "false");
}
