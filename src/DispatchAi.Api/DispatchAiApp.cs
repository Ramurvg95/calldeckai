using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using DispatchAi.Api.Dashboard;
using DispatchAi.Api.Webhooks;
using DispatchAi.Api.Webhooks.Tools;
using DispatchAi.Infrastructure;
using DispatchAi.Infrastructure.Telephony.Vapi;
using Microsoft.AspNetCore.HttpLogging;
using Microsoft.Extensions.Options;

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

        builder.Services.AddHealthChecks().AddCheck<WorkflowDefinitionsHealthCheck>("workflow-definitions");

        builder.Services.AddDispatchAiInfrastructure(builder.Configuration, requireReviewedSafetyRules: !builder.Environment.IsDevelopment());

        // Dashboard sign-in (design D12). Issuer, audiences and signing keys are bound from
        // Authentication:Schemes:Bearer: written by `dotnet user-jwts` locally, set to Cognito's in Stage 2.
        builder.Services.AddAuthentication().AddJwtBearer(jwt => jwt.MapInboundClaims = false);
        builder.Services.AddAuthorization();
        builder.Services.AddScoped<TenantMembershipFilter>();

        // JSON for the dashboard: enums as lowercase snake_case strings ("urgent", "safety_escalated").
        builder.Services.ConfigureHttpJsonOptions(json =>
            json.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower)));

        builder.Services.AddOptions<VapiWebhookOptions>().Bind(builder.Configuration.GetSection(VapiWebhookOptions.SectionName));
        builder.Services.AddScoped<VapiMessageRouter>();
        builder.Services.AddScoped<VapiTenantResolver>();
        builder.Services.AddScoped<VapiConversations>();
        builder.Services.AddScoped<VapiToolDispatcher>();
        builder.Services.AddScoped<CallFactsReader>();
        builder.Services.AddScoped<LifeSafetyLeads>();
        builder.Services.AddScoped<CallAlertTrigger>();
        builder.Services.AddScoped<LiveCallControl>();
        builder.Services.AddScoped<IVapiTool, IntakeUpdateTool>();
        builder.Services.AddScoped<IVapiTool, CheckAvailabilityTool>();
        builder.Services.AddScoped<IVapiTool, BookAppointmentTool>();
        builder.Services.AddScoped<IVapiTool, CaptureLeadTool>();
        builder.Services.AddScoped<IVapiTool, TransferToPersonTool>();
        builder.Services.AddScoped<IVapiMessageHandler<VapiAssistantRequest>, VapiAssistantRequestHandler>();
        builder.Services.AddScoped<IVapiMessageHandler<VapiToolCalls>, VapiToolCallsHandler>();
        builder.Services.AddScoped<IVapiMessageHandler<VapiEndOfCallReport>, VapiEndOfCallReportHandler>();

        builder.Services.AddRateLimiter(limiter =>
        {
            limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            limiter.AddPolicy(VapiWebhookEndpoint.RateLimitPolicy, http => RateLimitPartition.GetFixedWindowLimiter(
                "vapi",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = http.RequestServices.GetRequiredService<IOptions<VapiWebhookOptions>>().Value.RateLimitPerMinute,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }));
        });

        // Request lines, allow-listed headers and status only. Any header not on the allow-list, including
        // X-Vapi-Secret and Authorization, is written as [Redacted]; bodies (caller data) are never logged.
        builder.Services.AddHttpLogging(logging =>
        {
            logging.LoggingFields = HttpLoggingFields.RequestPropertiesAndHeaders | HttpLoggingFields.ResponseStatusCode | HttpLoggingFields.Duration;
            logging.RequestHeaders.Remove(VapiWebhookOptions.SecretHeaderName);
        });

        // The API description, served in Development only (task 8.5); the bearer scheme documents dashboard sign-in.
        builder.Services.AddOpenApi(openApi => openApi.AddDocumentTransformer<BearerSecuritySchemeTransformer>());

        configureBuilder?.Invoke(builder);

        var app = builder.Build();

        app.UseHttpLogging();
        app.UseRateLimiter();
        app.UseAuthentication();
        app.UseAuthorization();

        if (app.Environment.IsDevelopment())
        {
            app.MapOpenApi(); // GET /openapi/v1.json
        }

        app.MapHealthChecks("/health");
        app.MapVapiWebhook();
        app.MapDashboardApi();
        app.MapCalendarApi();
        app.MapSettingsApi();

        return app;
    }
}
