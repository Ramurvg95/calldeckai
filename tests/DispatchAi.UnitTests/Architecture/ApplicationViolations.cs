namespace DispatchAi.Application.ArchitectureViolations;

/// <summary>A deliberate violation in an Application namespace, used only to prove the provider-types rule reports it.</summary>
internal sealed class LeakyCalendarProvider(System.Net.Http.HttpClient http)
{
    public System.Net.Http.HttpClient Http => http;
}
