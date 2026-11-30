using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using DispatchAi.Api.Admin;
using DispatchAi.Api.Dashboard;
using DispatchAi.Api.Webhooks;
using DispatchAi.Api.Webhooks.Tools;
using DispatchAi.Application.BusinessTypes;
using DispatchAi.Application.Tenancy;
using DispatchAi.Infrastructure;
using DispatchAi.Infrastructure.Configuration;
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

        // The pilot's secrets from SSM Parameter Store, only when Ssm:Path is set (deploy-aws-pilot H3).
        builder.Configuration.AddParameterStore();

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
        builder.Services.AddScoped<IVapiTool, SearchMenuTool>();
        builder.Services.AddScoped<IVapiTool, AddItemTool>();
        builder.Services.AddScoped<IVapiTool, ChangeItemTool>();
        builder.Services.AddScoped<IVapiTool, RemoveItemTool>();
        builder.Services.AddScoped<IVapiTool, ReviewOrderTool>();
        builder.Services.AddScoped<IVapiTool, PlaceOrderTool>();
        builder.Services.AddScoped<IVapiTool, RequestCallbackTool>();
        builder.Services.AddScoped<IVapiTool, OrderStatusTool>();
        builder.Services.AddScoped<IVapiTool, ChangePickupTool>();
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
            limiter.AddPolicy(InvitationsApi.RateLimitPolicy, InvitationsApi.Partition);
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

        CheckInvitationOptions(app.Environment, app.Services.GetRequiredService<InvitationOptions>());

        // business-types design B3: every business type has a pack, or the app does not start. Checked from the
        // registrations, so startup still reaches no storage.
        app.Services.GetRequiredService<RegisteredBusinessTypes>().CheckComplete();

        app.UseHttpLogging();

        // safe-error-responses: one generic answer for any unhandled error, in every environment. In Development, ASP.NET
        // adds its developer exception page outside this pipeline; this handler runs inside it, so that page, which
        // echoes request headers (X-Vapi-Secret, Authorization), never sees an exception.
        app.UseExceptionHandler(errors => errors.Run(async http =>
        {
            var feature = http.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerPathFeature>();
            http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("DispatchAi.Api.UnhandledErrors").LogError(
                "Unhandled {ExceptionType} on {Method} {Path}.", feature?.Error.GetType().Name, http.Request.Method, feature?.Path);
            await Results.Problem(statusCode: StatusCodes.Status500InternalServerError, title: "An unexpected error occurred.").ExecuteAsync(http);
        }));

        // Authentication first, so a rate limit can be per signed-in user (the invitations policy).
        app.UseAuthentication();
        app.UseRateLimiter();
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
        app.MapSessionApi();
        app.MapAdminApi();
        app.MapTeamApi();
        app.MapMenuApi();
        app.MapOrdersApi();
        app.MapCallbacksApi();
        app.MapInvitationsApi();

        return app;
    }

    /// <summary>
    /// tenant-onboarding design O4: accepting invitations without a verified email is for Development only, where
    /// development tokens carry no email. Elsewhere the invitation link alone would be the credential.
    /// </summary>
    /// <exception cref="InvalidOperationException">It is allowed outside Development.</exception>
    public static void CheckInvitationOptions(IHostEnvironment environment, InvitationOptions options)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(options);
        if (!environment.IsDevelopment() && options.AllowUnverifiedEmail)
        {
            throw new InvalidOperationException(
                $"{InvitationOptions.SectionName}:AllowUnverifiedEmail is for Development only (current: {environment.EnvironmentName}).");
        }
    }
}
