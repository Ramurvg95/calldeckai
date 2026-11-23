using Amazon.DynamoDBv2;
using Amazon.SimpleEmailV2;
using DispatchAi.Application.Assistant;
using DispatchAi.Application.BusinessTypes;
using DispatchAi.Application.Calendar;
using DispatchAi.Application.Conversations;
using DispatchAi.Application.Intake;
using DispatchAi.Application.Leads;
using DispatchAi.Application.Menus;
using DispatchAi.Application.Messaging;
using DispatchAi.Application.Ordering;
using DispatchAi.Application.Notifications;
using DispatchAi.Application.Profiles;
using DispatchAi.Application.Scheduling;
using DispatchAi.Application.Telephony;
using DispatchAi.Application.Tenancy;
using DispatchAi.Application.Workflows;
using DispatchAi.Domain.Menus;
using DispatchAi.Domain.Profiles;
using DispatchAi.Infrastructure.Calendar;
using DispatchAi.Infrastructure.Conversations;
using DispatchAi.Infrastructure.Intake;
using DispatchAi.Infrastructure.Leads;
using DispatchAi.Infrastructure.Menus;
using DispatchAi.Infrastructure.Messaging;
using DispatchAi.Infrastructure.Ordering;
using DispatchAi.Infrastructure.Notifications;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.Infrastructure.Profiles;
using DispatchAi.Infrastructure.Safety;
using DispatchAi.Infrastructure.Scheduling;
using DispatchAi.Infrastructure.Seeding;
using DispatchAi.Infrastructure.Telephony;
using DispatchAi.Infrastructure.Telephony.Vapi;
using DispatchAi.Infrastructure.Tenancy;
using DispatchAi.Infrastructure.Workflows;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace DispatchAi.Infrastructure;

public static class InfrastructureServiceCollectionExtensions
{
    /// <param name="requireReviewedSafetyRules">
    /// True outside Development: startup then fails if any safety rule lacks review metadata (call-safety spec).
    /// </param>
    public static IServiceCollection AddDispatchAiInfrastructure(
        this IServiceCollection services, IConfiguration configuration, bool requireReviewedSafetyRules)
    {
        services.AddOptions<DynamoDbOptions>().Bind(configuration.GetSection(DynamoDbOptions.SectionName));

        // Created on first use, so startup makes no network calls (platform-operations spec, cold starts).
        services.AddSingleton<IAmazonDynamoDB>(sp => DynamoDbClientFactory.Create(sp.GetRequiredService<IOptions<DynamoDbOptions>>().Value));

        services.AddScoped<ITenantContext, TenantContext>();
        services.AddScoped<MemberContext>();
        services.AddScoped<IMemberContext>(sp => sp.GetRequiredService<MemberContext>());
        services.AddScoped<TenantKeys>();
        services.AddScoped<TenantScopedTable>();
        services.AddSingleton<PlatformTable>();

        services.AddSingleton(configuration.GetSection("BusinessProfile").Get<ProfileLimits>() ?? new ProfileLimits());
        // Loaded and validated here, once per process: an invalid definition throws and stops startup
        // (trade-intake spec). Files are copied next to the binaries, so the same path works locally and in Lambda.
        var tradesDirectory = configuration["Workflows:TradesDirectory"] is { Length: > 0 } configured
            ? configured
            : Path.Combine(AppContext.BaseDirectory, "workflows", "trades");
        var definitions = new TradeDefinitionRegistry(TradeDefinitionLoader.LoadDirectory(tradesDirectory));
        services.AddSingleton(definitions);
        services.AddSingleton<ITradeCatalog>(definitions);

        var safetyRulesFile = configuration["Safety:RulesFile"] is { Length: > 0 } rulesFile
            ? rulesFile
            : Path.Combine(AppContext.BaseDirectory, "workflows", "safety-rules.v1.json");
        var safetyRules = SafetyRulesLoader.Load(safetyRulesFile, SafetyRulesLoader.SafetyQuestions(definitions.All), requireReviewedSafetyRules);
        services.AddSingleton(safetyRules);

        // Validated here, like the safety rules: invalid key terms or endpointing stop startup (smoother-call-turns S1, S2).
        var assistantOptions = configuration.GetSection(VapiAssistantOptions.SectionName).Get<VapiAssistantOptions>() ?? new VapiAssistantOptions();
        services.AddSingleton(VapiKeyTerms.Create(safetyRules, assistantOptions.Transcriber));
        var toolBudget = configuration.GetValue("Vapi:ToolBudgetMilliseconds", VapiAssistantBuilder.DefaultToolBudgetMilliseconds);
        VapiVoiceSettings.Validate(assistantOptions, toolBudget);
        var promptFile = configuration["Workflows:PromptFile"] is { Length: > 0 } prompt
            ? prompt
            : Path.Combine(AppContext.BaseDirectory, "workflows", "prompts", "assistant.v1.md");
        services.AddSingleton(PromptTemplate.Parse(File.ReadAllText(promptFile))); // an invalid template stops startup
        var prompts = Path.Combine(AppContext.BaseDirectory, "workflows", "prompts"); // checked at startup too
        services.AddSingleton(RestaurantPromptTemplates.Parse(
            File.ReadAllText(Path.Combine(prompts, "restaurant-assistant.v1.md")), File.ReadAllText(Path.Combine(prompts, "restaurant-no-orders.v1.md"))));
        var businessTypes = new RegisteredBusinessTypes();
        services.AddSingleton(businessTypes);
        AddPack<HomeServicesPack>(BusinessType.HomeServices);
        AddPack<RestaurantPack>(BusinessType.Restaurant);
        services.AddScoped<BusinessTypePacks>();

        void AddPack<TPack>(BusinessType type)
            where TPack : class, IBusinessTypePack
        {
            businessTypes.Add(type);
            services.AddScoped<IBusinessTypePack, TPack>();
        }
        services.AddScoped<AssistantService>();
        services.AddOptions<VapiAssistantOptions>().Bind(configuration.GetSection(VapiAssistantOptions.SectionName))
            .PostConfigure(options => VapiVoiceSettings.ApplyBudget(
                options, configuration.GetValue("Vapi:ToolBudgetMilliseconds", VapiAssistantBuilder.DefaultToolBudgetMilliseconds)));
        services.AddOptions<VapiCallControlOptions>().Bind(configuration.GetSection(VapiCallControlOptions.SectionName));
        services.AddHttpClient<VapiCallControl>();
        services.AddScoped<IBusinessProfileStore, DynamoBusinessProfileStore>();
        services.AddScoped<BusinessProfileService>();
        services.AddScoped<BusinessSettingsService>();
        services.AddScoped<IMenuStore, DynamoMenuStore>();
        services.AddSingleton(configuration.GetSection("Menu").Get<MenuLimits>() ?? new MenuLimits());
        services.AddScoped<MenuService>();
        services.AddScoped<IOrderSessionStore, DynamoOrderSessionStore>();
        services.AddScoped<IRestaurantCustomerStore, DynamoRestaurantCustomerStore>();
        services.AddScoped<Application.Callbacks.ICallbackStore, DynamoCallbackStore>();
        services.AddScoped<IOrderStore, DynamoOrderStore>();
        services.AddScoped<OrderingService>();
        services.AddScoped<OrderBoardService>(); // the kitchen screen (kitchen-orders K3)
        services.AddScoped<Application.Callbacks.CallbackService>(); // callback tasks (kitchen-callbacks)
        services.AddScoped<OrderReadyText, NotifierOrderReadyText>(); // its ready text (K4)
        services.AddScoped<IPhoneNumberStore, DynamoPhoneNumberStore>();
        services.AddScoped<IToolResultStore, DynamoToolResultStore>();
        services.AddScoped<PhoneNumberService>();
        services.AddScoped<DynamoMembershipStore>();
        services.AddScoped<IMembershipStore>(sp => sp.GetRequiredService<DynamoMembershipStore>());
        services.AddScoped<IInvitationStore, DynamoInvitationStore>();
        services.AddSingleton(configuration.GetSection(InvitationOptions.SectionName).Get<InvitationOptions>() ?? new InvitationOptions());
        services.AddScoped<InvitationService>();
        services.AddScoped<ITenantRegistry, DynamoTenantRegistry>();
        services.AddScoped<IPlatformAdminStore, DynamoPlatformAdminStore>();
        services.AddScoped<ITradeConfigurationStore, DynamoTradeConfigurationStore>();
        services.AddScoped<TradeConfigurationService>();
        services.AddScoped<IScheduleStore, DynamoScheduleStore>();
        // The connected calendar (calendar-integration). The fake serves local development before a Google account
        // exists; tests register it explicitly.
        services.AddDataProtection().SetApplicationName("DispatchAi");
        services.AddOptions<CalendarOptions>().Bind(configuration.GetSection(CalendarOptions.SectionName));
        services.AddScoped<ICalendarConnectionStore, DynamoCalendarConnectionStore>();
        services.AddScoped<ICalendarConsentStore, DynamoCalendarConsentStore>();
        services.AddScoped<IBusinessCalendar, BusinessCalendar>();
        if (string.Equals(configuration["Calendar:Provider"], FakeCalendarProvider.ProviderName, StringComparison.Ordinal))
        {
            services.AddSingleton<FakeCalendarProvider>();
            services.AddSingleton<ICalendarProvider>(sp => sp.GetRequiredService<FakeCalendarProvider>());
            services.AddSingleton<ICalendarAuthorization, FakeCalendarAuthorization>();
        }
        else if (string.Equals(configuration["Calendar:Provider"], GoogleCalendarProvider.ProviderName, StringComparison.Ordinal))
        {
            services.AddHttpClient<GoogleAccessTokens>();
            services.AddHttpClient<GoogleCalendarProvider>();
            services.AddTransient<ICalendarProvider>(sp => sp.GetRequiredService<GoogleCalendarProvider>());
            services.AddTransient<ICalendarAuthorization>(sp => sp.GetRequiredService<GoogleAccessTokens>());
        }

        // Business alerts (business-notifications). Unset sends nothing; tests register the fake explicitly.
        services.AddOptions<NotificationOptions>().Bind(configuration.GetSection(NotificationOptions.SectionName));
        services.AddScoped<INotificationStore, DynamoNotificationStore>();
        services.AddSingleton(configuration.GetSection(NotificationOptions.SectionName).Get<NotificationSettings>() ?? new NotificationSettings());
        services.AddScoped<NotificationService>();
        services.AddScoped<CallNotifier>();
        switch (configuration["Notifications:Sender"])
        {
            case FolderEmailSender.SenderName:
                services.AddSingleton<IEmailSender, FolderEmailSender>();
                break;
            case SesEmailSender.SenderName:
                // Created on first use, so startup makes no network calls; credentials and region from the default
                // AWS chain (the Lambda role in Stage 2). No SDK retries: the send has its own short timeout.
                services.AddSingleton<IAmazonSimpleEmailServiceV2>(_ => new AmazonSimpleEmailServiceV2Client(new AmazonSimpleEmailServiceV2Config { MaxErrorRetry = 0 }));
                services.AddSingleton<IEmailSender, SesEmailSender>();
                break;
            case FakeEmailSender.SenderName:
                services.AddSingleton<FakeEmailSender>();
                services.AddSingleton<IEmailSender>(sp => sp.GetRequiredService<FakeEmailSender>());
                break;
        }

        // Caller confirmation texts (caller-confirmations). Unset sends nothing; tests register the fake explicitly.
        services.AddOptions<MessagingOptions>().Bind(configuration.GetSection(MessagingOptions.SectionName));
        services.AddSingleton<IOptOutStore, DynamoOptOutStore>();
        switch (configuration["Messaging:Sender"])
        {
            case FolderTextSender.SenderName:
                services.AddSingleton<ITextSender, FolderTextSender>();
                break;
            case TwilioTextSender.SenderName:
                services.AddOptions<TwilioOptions>().Bind(configuration.GetSection(TwilioOptions.SectionName));
                services.AddHttpClient<TwilioTextSender>();
                services.AddTransient<ITextSender>(sp => sp.GetRequiredService<TwilioTextSender>());
                break;
            case TelnyxTextSender.SenderName:
                services.AddOptions<TelnyxOptions>().Bind(configuration.GetSection(TelnyxOptions.SectionName));
                services.AddHttpClient<TelnyxTextSender>();
                services.AddTransient<ITextSender>(sp => sp.GetRequiredService<TelnyxTextSender>());
                break;
            case FakeTextSender.SenderName:
                services.AddSingleton<FakeTextSender>();
                services.AddSingleton<ITextSender>(sp => sp.GetRequiredService<FakeTextSender>());
                break;
        }

        services.AddScoped<AppointmentBookingService>();
        services.AddScoped<ILeadStore, DynamoLeadStore>();
        services.AddScoped<LeadCaptureService>();
        services.AddScoped<IIntakeSessionStore, DynamoIntakeSessionStore>();
        services.AddScoped<IntakeSessionService>();
        services.AddScoped<IConversationStore, DynamoConversationStore>();
        services.AddScoped<ConversationIngestionService>();
        services.AddSingleton(configuration.GetSection("Dashboard").Get<DashboardSettings>() ?? new DashboardSettings());
        services.AddScoped<ConversationQueries>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<TenantSeeder>();

        return services;
    }
}
