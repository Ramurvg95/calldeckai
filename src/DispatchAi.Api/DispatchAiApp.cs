using DispatchAi.Application.BusinessProfiles;
using DispatchAi.Application.Seeding;
using DispatchAi.Application.Tenancy;
using DispatchAi.Infrastructure;

namespace DispatchAi.Api;

/// <summary>
/// Builds the web application. Program.cs (Kestrel locally, Lambda in AWS) and the test projects all use
/// this, so every host runs the same services and endpoints.
/// </summary>
public static class DispatchAiApp
{
    /// <param name="args">Command-line arguments.</param>
    /// <param name="configureBuilder">
    /// Optional hook that runs after the app's own registrations and before Build(); tests use it to replace services.
    /// </param>
    public static WebApplication Build(string[] args, Action<WebApplicationBuilder>? configureBuilder = null)
    {
        var builder = WebApplication.CreateBuilder(args);

        // Runs the app inside AWS Lambda behind API Gateway HTTP API (payload format 2.0).
        // This is a no-op unless AWS_LAMBDA_FUNCTION_NAME is set, so local runs keep using Kestrel.
        builder.Services.AddAWSLambdaHosting(LambdaEventSource.HttpApi);

        // One tenant context per request, bound later by authentication or the Vapi phone-number mapping.
        builder.Services.AddScoped<ITenantContext, TenantContext>();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddDispatchPersistence(builder.Configuration);
        builder.Services.AddScoped<BusinessProfileService>();
        builder.Services.AddScoped<TenantSeeder>();

        // Later milestones register real checks here (for example, "workflow and safety definitions loaded").
        builder.Services.AddHealthChecks();

        configureBuilder?.Invoke(builder);

        var app = builder.Build();

        app.MapHealthChecks("/health");

        return app;
    }
}
