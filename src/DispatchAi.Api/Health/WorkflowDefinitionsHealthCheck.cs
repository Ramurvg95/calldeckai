using DispatchAi.Application.Workflows;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace DispatchAi.Api;

/// <summary>Reports the loaded trade definitions (design D14). Invalid definitions already stop startup.</summary>
public sealed class WorkflowDefinitionsHealthCheck(TradeDefinitionRegistry definitions) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(definitions.Latest.Count > 0
            ? HealthCheckResult.Healthy($"{definitions.Latest.Count} trade definition(s) loaded.")
            : HealthCheckResult.Unhealthy("No trade definitions are loaded."));
}
