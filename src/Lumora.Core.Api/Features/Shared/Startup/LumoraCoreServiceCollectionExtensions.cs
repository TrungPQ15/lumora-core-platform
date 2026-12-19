using Microsoft.AspNetCore.HttpOverrides;
using Lumora.Core.Application.Common.BackgroundWork;
using Lumora.Core.Application.Features.Jobs;
using Lumora.Core.Application.Features.DataLifecycle;
using Lumora.Core.Infrastructure.Features.Ontology.Services;
using Lumora.Core.Application.Features.Ontology.Actions;
using Lumora.Core.Application.Features.Ontology.Engine;
using Lumora.Core.Application.Features.Ontology.Packs;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using FluentValidation;
using FluentValidation.AspNetCore;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using Lumora.Core.Api.Contracts;
using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Health;
using Lumora.Core.Api.Middlewares;
using Lumora.Core.Api.Services;
using Lumora.Core.Api.Features.Auth.Services;
using Lumora.Core.Api.Features.Auth.ExternalSignIn;
using Lumora.Core.Api.Features.Agents.Services;
using Lumora.Core.Api.Features.HelpCenter.Services;
using Lumora.Core.Application.Configurations;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Agents.Access;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Services;
using Lumora.Core.Application.Features.Agents.Mappings;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Application.Features.Billing.Interfaces;
using Lumora.Core.Application.Features.Billing.Services;
using Lumora.Core.Infrastructure.Features.Billing.Options;
using Lumora.Core.Infrastructure.Features.Billing.Services;
using Lumora.Core.Application.Features.Audit.Services;
using Lumora.Core.Application.Features.HelpCenter.Interfaces;
using Lumora.Core.Application.Features.HelpCenter.Services;
using Lumora.Core.Application.Features.Auth.Interfaces;
using Lumora.Core.Application.Features.Auth.Services;
using Lumora.Core.Application.Features.Notifications.Interfaces;
using Lumora.Core.Application.Features.Notifications.Services;
using Lumora.Core.Application.Features.System.Configurations;
using Lumora.Core.Application.Features.System.Interfaces;
using Lumora.Core.Application.Features.System.Services;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Application.Features.Tenants.Services;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Application.Services;
using Lumora.Core.Application.Validators;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Infrastructure.Features.Audit.Services;
using Lumora.Core.Infrastructure.Features.Agents.Options;
using Lumora.Core.Infrastructure.Features.Agents.Services;
using Lumora.Core.Infrastructure.Repositories;
using Lumora.Core.Infrastructure.Services;
using Lumora.Identity.Platform.Abstractions.Interfaces;
using Lumora.Identity.Platform.AspNetCore;
using Lumora.Core.Application.Features.Agents.Runtime;
using Lumora.Core.Application.Features.Ontology.Functions;

namespace Lumora.Core.Api.Startup;

public static class LumoraCoreServiceCollectionExtensions
{
    private const string CorsPolicyName = "LumoraCors";

    /// <summary>
    /// Registers Lumora Core: database, authentication, permission policies, the Core features
    /// (identity, tenants, access control, billing, agents, ontology, files, notifications, help
    /// center, audit) and their controllers. A product calls this first with its own database
    /// context, then adds its own features (for example <c>AddLumoraAds()</c>).
    /// </summary>
    public static IServiceCollection AddLumoraCore<TDbContext>(
      this IServiceCollection services,
      IConfiguration configuration,
      IWebHostEnvironment environment,
      Action<LumoraCoreOptions>? configure = null)
      where TDbContext : CoreDbContext
    {
        var options = new LumoraCoreOptions();
        configure?.Invoke(options);
        services.AddSingleton(options);

        services.AddApiDocumentation(options);
        services.AddDatabase<TDbContext>(configuration, environment);
        services.AddHealthChecksConfiguration();
        services.AddCorsPolicy(configuration);
        services.AddJwtAuthentication(configuration, environment);
        services.AddLumoraExternalSignIn(configuration);
        services.AddAuthorizationPolicies();
        services.AddRepositories();
        services.AddApplicationServices();
        services.AddInfrastructureServices(configuration, environment, options);
        services.AddControllersAndValidation();

        if (!environment.IsDevelopment())
        {
            services.AddLumoraApplicationInsights();
        }

        return services;
    }

    /// <summary>Adds the Core middleware pipeline and maps every controller (Core and product) and the health checks.</summary>
    public static WebApplication UseLumoraCore(this WebApplication app)
    {
        // Azure App Service ends TLS at its front end and adds the caller's address as the last X-Forwarded-For value.
        // Without this every request seems to come from the front end: rate limits per IP would be shared by all users
        // and HTTPS redirection would loop (2026-12-07).
        if (!app.Environment.IsDevelopment())
        {
            var forwarded = new ForwardedHeadersOptions
            {
                ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
                // Only the value the front end appended is trusted; anything the client sent is to its left.
                ForwardLimit = 1
            };
            // The front end's addresses are not fixed, and the app is only reachable through it.
            forwarded.KnownIPNetworks.Clear();
            forwarded.KnownProxies.Clear();
            app.UseForwardedHeaders(forwarded);
            app.UseHsts();
            app.UseMiddleware<TrustedProxyClientAddressMiddleware>();
        }

        // Every API answer: no MIME sniffing, no framing of API pages, no referrer to other sites.
        app.Use((context, next) =>
        {
            var headers = context.Response.Headers;
            headers.XContentTypeOptions = "nosniff";
            headers.XFrameOptions = "DENY";
            headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
            return next(context);
        });

        if (app.Environment.IsDevelopment())
        {
            // The API description is a map of every endpoint: only on a developer machine (2026-12-07).
            app.UseSwagger();
            app.MapOpenApi();
            app.UseSwaggerUI(options =>
            {
                options.SwaggerEndpoint("/swagger/v1/swagger.json", $"{app.Services.GetRequiredService<LumoraCoreOptions>().ApiTitle} V1");
            });
        }

        if (!app.Environment.IsDevelopment())
        {
            app.UseHttpsRedirection();
        }

        app.UseRouting();
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });
        app.UseCors(CorsPolicyName);
        // After CORS, so the browser can read the maintenance answer; after routing, to see which endpoints stay open.
        app.UseMiddleware<MaintenanceMiddleware>();
        app.UseMiddleware<ExceptionMiddleware>();
        app.UseRateLimiter();
        // Before authentication: the provider handlers build their callback address from the request host.
        app.UseMiddleware<Lumora.Core.Api.Features.Auth.ExternalSignIn.ExternalSignInPublicHostMiddleware>();
        app.UseAuthentication();
        app.UseMiddleware<TenantScopeMiddleware>();
        app.UseAuthorization();

        app.MapControllers();
        app.MapHealthChecks("/health/live", CreateHealthCheckOptions("live")).WithMetadata(new AllowDuringMaintenanceAttribute());
        app.MapHealthChecks("/health/ready", CreateHealthCheckOptions("ready")).WithMetadata(new AllowDuringMaintenanceAttribute());

        return app;
    }

    private static IServiceCollection AddCorsPolicy(
      this IServiceCollection services,
      IConfiguration configuration)
    {
        var allowedOrigins = configuration
          .GetSection(ApiConfigurationKeys.CorsAllowedOrigins)
          .GetChildren()
          .Select(section => section.Value)
          .Where(origin => !string.IsNullOrWhiteSpace(origin))
          .Select(origin => origin!.Trim())
          .ToArray();

        services.AddCors(options => options.AddPolicy(
          CorsPolicyName,
          policy => policy
            .WithOrigins(allowedOrigins)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials()));

        return services;
    }

    private static IServiceCollection AddApiDocumentation(this IServiceCollection services, LumoraCoreOptions coreOptions)
    {
        services.AddOpenApi();
        services.AddSwaggerGen(options =>
        {
            options.SwaggerDoc("v1", new OpenApiInfo
            {
                Title = coreOptions.ApiTitle,
                Version = "v1"
            });

            options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
            {
                Description = "JWT Authorization header. Example: \"Bearer {token}\"",
                Name = "Authorization",
                In = ParameterLocation.Header,
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                BearerFormat = "JWT"
            });

            options.AddSecurityRequirement(document => new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference("Bearer", document)] = []
            });
        });

        return services;
    }

    private static IServiceCollection AddDatabase<TDbContext>(
      this IServiceCollection services,
      IConfiguration configuration,
      IWebHostEnvironment environment)
      where TDbContext : CoreDbContext
    {
        services.AddLumoraDbContext<TDbContext>(options =>
        {
            options.UseNpgsql(configuration.GetConnectionString(ConfigurationKeys.PostgresConnectionName));
            options.UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking);

            if (environment.IsDevelopment())
            {
                options.EnableDetailedErrors();

                if (configuration.GetValue<bool>("EfCore:EnableSensitiveDataLogging"))
                {
                    options.EnableSensitiveDataLogging();
                }
            }
        });

        return services;
    }

    private static IServiceCollection AddHealthChecksConfiguration(
      this IServiceCollection services)
    {
        services
          .AddHealthChecks()
          .AddCheck("self", () => HealthCheckResult.Healthy(), tags: ["live"])
          .AddCheck<DatabaseHealthCheck>("database", tags: ["ready"]);

        return services;
    }

    private static IServiceCollection AddJwtAuthentication(
      this IServiceCollection services,
      IConfiguration configuration,
      IWebHostEnvironment environment)
    {
        var jwtSection = configuration.GetSection(ConfigurationKeys.JwtSection);
        var jwtOptions = jwtSection.Get<JwtOptions>()
          ?? throw new InvalidOperationException("Jwt configuration is missing.");

        ValidateJwtKey(jwtOptions, environment);
        services.Configure<JwtOptions>(jwtSection);

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
          .AddJwtBearer(options =>
          {
              options.TokenValidationParameters = new TokenValidationParameters
              {
                  ValidateIssuer = true,
                  ValidateAudience = true,
                  ValidateLifetime = true,
                  ValidateIssuerSigningKey = true,
                  ValidIssuer = jwtOptions.Issuer,
                  ValidAudience = jwtOptions.Audience,
                  IssuerSigningKey = new SymmetricSecurityKey(
              Encoding.UTF8.GetBytes(jwtOptions.Key))
              };

              options.Events = new JwtBearerEvents
              {
                  OnMessageReceived = context =>
                  {
                      if (string.IsNullOrWhiteSpace(context.Token))
                      {
                          context.Token = context.Request.Cookies[
                            AuthCookieNames.AccessToken];
                      }

                      return Task.CompletedTask;
                  },
                  OnChallenge = async context =>
              {
                  context.HandleResponse();
                  context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                  await context.Response.WriteAsJsonAsync(new ErrorResponse(
                ErrorCode.UNAUTHORIZED,
                "Authentication is required or the token is invalid."));
              },
                  OnTokenValidated = async context =>
                  {
                      var id = context.Principal?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                          ?? context.Principal?.FindFirst("sub")?.Value;
                      var users = context.HttpContext.RequestServices.GetRequiredService<IUserRepository>();
                      var user = Guid.TryParse(id, out var userId)
                          ? await users.GetByIdAsync(userId, context.HttpContext.RequestAborted)
                          : null;
                      if (user is null || !user.IsActive || !user.IsVerified)
                      {
                          context.Fail("The account is inactive or unavailable.");
                          return;
                      }
                      var sessionId = context.Principal?.FindFirst(ClaimNames.DeviceSessionId)?.Value;
                      if (sessionId is not null || context.Request.Cookies.ContainsKey(AuthCookieNames.AccessToken))
                      {
                          var sessions = context.HttpContext.RequestServices.GetRequiredService<IDeviceSessionService>();
                          if (!Guid.TryParse(sessionId, out var parsedSessionId) ||
                              !await sessions.IsActiveAsync(parsedSessionId, user.Id, context.HttpContext.RequestAborted))
                          {
                              context.Fail("The device session is expired or revoked.");
                              return;
                          }
                      }
                      // Permissions in the current tenant (roles per tenant, 2026-11-26): the tenant header wins over the
                      // token's tenant, as in CurrentUser; tenant roles count only while the membership is active.
                      var tenantValue = context.Request.Headers[ApiHeaderNames.TenantId].FirstOrDefault()
                          ?? context.Principal?.FindFirst(ClaimNames.TenantId)?.Value;
                      var access = await context.HttpContext.RequestServices.GetRequiredService<IUserAccessService>()
                          .GetAsync(user.Id, Guid.TryParse(tenantValue, out var tenantId) ? tenantId : null,
                              context.HttpContext.RequestAborted);
                      // The current roles decide: revoked permissions stop and granted ones work without signing in again.
                      Lumora.Core.Api.Features.Auth.Services.PermissionClaims.Reconcile(context.Principal!,
                          access.Permissions.ToHashSet(StringComparer.Ordinal));
                  },
                  OnForbidden = async context =>
              {
                  context.Response.StatusCode = StatusCodes.Status403Forbidden;
                  await context.Response.WriteAsJsonAsync(new ErrorResponse(
                ErrorCode.FORBIDDEN,
                "You do not have permission to perform this action."));
              }
              };
          });

        return services;
    }

    private static IServiceCollection AddAuthorizationPolicies(
      this IServiceCollection services)
    {
        services.AddAuthorization(options =>
        {
            AddPermissionPolicy(options, Permissions.Overview.View);
            AddPermissionPolicy(options, Permissions.Notifications.View);
            AddPermissionPolicy(options, Permissions.Settings.View);
            AddPermissionPolicy(options, Permissions.Settings.Update);
            AddPermissionPolicy(options, Permissions.Settings.ManageRetention);
            AddPermissionPolicy(options, Permissions.Agent.ManageChannels);
            AddPermissionPolicy(options, Permissions.Inbox.Use);

            AddPermissionPolicy(options, Permissions.User.View);
            AddPermissionPolicy(options, Permissions.User.Manage);
            AddPermissionPolicy(options, Permissions.User.Activate);
            AddPermissionPolicy(options, Permissions.User.Deactivate);
            AddPermissionPolicy(options, Permissions.User.Delete);

            AddPermissionPolicy(options, Permissions.Role.View);
            AddPermissionPolicy(options, Permissions.Role.Create);
            AddPermissionPolicy(options, Permissions.Role.Update);
            AddPermissionPolicy(options, Permissions.Role.Delete);
            AddPermissionPolicy(options, Permissions.Role.Assign);
            AddPermissionPolicy(options, Permissions.Role.Activate);
            AddPermissionPolicy(options, Permissions.Role.Deactivate);
            AddPermissionPolicy(options, Permissions.Role.ManagePlatformRoles);

            // Agent roles (Use/Manage/Owner) are checked per agent by IAgentAccessService, so members with the
            // baseline Chat permission may reach these endpoints.
            AddTenantPermissionPolicy(options, Permissions.Agent.View, Permissions.Agent.Chat);
            AddPermissionPolicy(options, Permissions.Agent.Create);
            AddTenantPermissionPolicy(options, Permissions.Agent.Update, Permissions.Agent.Chat);
            AddTenantPermissionPolicy(options, Permissions.Agent.Delete, Permissions.Agent.Chat);
            AddTenantPermissionPolicy(options, Permissions.Agent.Provision, Permissions.Agent.Chat);
            AddTenantPermissionPolicy(options, Permissions.Agent.Publish, Permissions.Agent.Chat);
            AddTenantPermissionPolicy(options, Permissions.Agent.Archive, Permissions.Agent.Chat);
            AddTenantPermissionPolicy(options, Permissions.Agent.Restore, Permissions.Agent.Chat);
            AddPermissionPolicy(options, Permissions.Agent.ManageTools);
            AddPermissionPolicy(options, Permissions.Agent.ManageModels);
            AddTenantPermissionPolicy(options, Permissions.Agent.ManageKnowledge, Permissions.Agent.Chat);
            AddPermissionPolicy(options, Permissions.Agent.ManageMapping);
            AddPermissionPolicy(options, Permissions.Agent.Chat);

            // Access to each ontology (owner, share, CAN_MANAGE_ONTOLOGY) is checked by the Application access service.
            AddPermissionPolicy(options, Permissions.Ontology.Create);
            AddPermissionPolicy(options, Permissions.Ontology.Manage);
            AddTenantPermissionPolicy(options, Permissions.Ontology.View, Permissions.Ontology.Manage);

            AddPermissionPolicy(options, Permissions.AiModel.View);
            AddPermissionPolicy(options, Permissions.AiModel.Create);
            AddPermissionPolicy(options, Permissions.AiModel.Update);
            AddPermissionPolicy(options, Permissions.AiModel.Enable);
            AddPermissionPolicy(options, Permissions.AiModel.Disable);
            AddPermissionPolicy(options, Permissions.AiModel.Manage);
            AddPermissionPolicy(options, Permissions.AiModel.Delete);

            AddPermissionPolicy(options, Permissions.Tenant.View);
            AddPermissionPolicy(options, Permissions.Tenant.Create);
            AddPermissionPolicy(options, Permissions.Tenant.Update);
            AddPermissionPolicy(options, Permissions.Tenant.Delete);
            AddPermissionPolicy(options, Permissions.Tenant.Manage);
            AddPermissionPolicy(options, Permissions.Tenant.Activate);
            AddPermissionPolicy(options, Permissions.Tenant.Deactivate);
            AddPermissionPolicy(options, Permissions.Tenant.Resolve);
            AddPermissionPolicy(options, Permissions.Tenant.ManageDomains);
            AddPermissionPolicy(options, Permissions.Tenant.ManageMembers);
            AddTenantPermissionPolicy(
                options,
                Permissions.Tenant.View,
                Permissions.Tenant.Manage,
                Permissions.Tenant.Create,
                Permissions.Tenant.Update,
                Permissions.Tenant.Delete,
                Permissions.Tenant.Activate,
                Permissions.Tenant.Deactivate,
                Permissions.Tenant.ManageDomains,
                Permissions.Tenant.ManageMembers);
            AddTenantPermissionPolicy(options, Permissions.Tenant.Create);
            AddTenantPermissionPolicy(options, Permissions.Tenant.Update);
            AddTenantPermissionPolicy(options, Permissions.Tenant.Delete);
            AddTenantPermissionPolicy(options, Permissions.Tenant.ManageDomains);
            AddTenantPermissionPolicy(options, Permissions.Tenant.ManageMembers);

            AddPermissionPolicy(options, Permissions.Audit.View);
            AddPermissionPolicy(options, Permissions.Audit.Export);
            AddPermissionPolicy(options, Permissions.Audit.Manage);


            AddPermissionPolicy(options, Permissions.Billing.View);
            AddPermissionPolicy(options, Permissions.Billing.Manage);
            AddPermissionPolicy(options, Permissions.HelpCenter.View);
            AddPermissionPolicy(options, Permissions.HelpCenter.Manage);
            AddPermissionPolicy(options, Permissions.Department.View);
            AddPermissionPolicy(options, Permissions.Department.Manage);
            AddPermissionPolicy(options, Permissions.EmailTemplate.View);
            AddPermissionPolicy(options, Permissions.EmailCampaign.View);
            AddPermissionPolicy(options, Permissions.EmailCampaign.Send);
            AddPermissionPolicy(options, Permissions.Translation.Use);
            AddPermissionPolicy(options, Permissions.EmailTemplate.Manage);
            AddPermissionPolicy(options, Permissions.EmailTemplate.ManageDefaults);
            AddPermissionPolicy(options, Permissions.Legal.Manage);
            AddPermissionPolicy(options, Permissions.Navigation.Manage);
            AddPermissionPolicy(options, Permissions.Jobs.Manage);
            AddPermissionPolicy(options, Permissions.AgentPlugins.ManageCatalog);
            AddPermissionPolicy(options, Permissions.Billing.CreateSubscription);
            AddPermissionPolicy(options, Permissions.Billing.UpdateSubscription);
            AddPermissionPolicy(options, Permissions.Billing.CancelSubscription);
            AddPermissionPolicy(options, Permissions.Billing.ViewPayments);
            AddPermissionPolicy(options, Permissions.Billing.ManagePayments);
            AddPermissionPolicy(options, Permissions.Billing.GrantSubscription);

        });

        return services;
    }

    private static IServiceCollection AddRepositories(this IServiceCollection services)
    {
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<IBillingCatalogRepository, BillingCatalogRepository>();
        services.AddScoped<IBankTransferRepository, BankTransferRepository>();
        services.AddScoped<IHelpArticleRepository, HelpArticleRepository>();
        services.AddScoped<ISupportTicketRepository, SupportTicketRepository>();
        services.AddScoped<IAgentRepository, AgentRepository>();
        services.AddScoped<IAiModelDeploymentRepository, AiModelDeploymentRepository>();
        services.AddScoped<ITenantAgentSettingsRepository, TenantAgentSettingsRepository>();
        services.AddScoped<IDepartmentRepository, DepartmentRepository>();
        services.AddScoped<IEmailTemplateRepository, EmailTemplateRepository>();
        services.AddScoped<Lumora.Core.Application.Features.EmailTemplates.IEmailDeliveryService,
            Lumora.Core.Infrastructure.Features.EmailTemplates.Services.SmtpEmailDeliveryService>();
        services.AddScoped<Lumora.Core.Application.Features.EmailTemplates.IEmailTemplateRenderer,
            Lumora.Core.Application.Features.EmailTemplates.EmailTemplateRenderer>();
        services.AddScoped<Lumora.Core.Application.Features.EmailTemplates.IEmailTemplateService,
            Lumora.Core.Application.Features.EmailTemplates.EmailTemplateService>();
        services.AddScoped<IEmailSettingsRepository, EmailSettingsRepository>();
        services.AddScoped<ILegalDocumentRepository, LegalDocumentRepository>();
        services.AddScoped<ITenantNavigationLayoutRepository, TenantNavigationLayoutRepository>();
        services.AddScoped<Lumora.Core.Application.Features.Navigation.INavigationLayoutService,
            Lumora.Core.Application.Features.Navigation.NavigationLayoutService>();
        services.AddScoped<Lumora.Core.Application.Features.Legal.ILegalDocumentService,
            Lumora.Core.Application.Features.Legal.LegalDocumentService>();
        services.AddScoped<Lumora.Core.Application.Features.EmailSettings.IEmailLookResolver,
            Lumora.Core.Application.Features.EmailSettings.EmailLookResolver>();
        services.AddScoped<Lumora.Core.Application.Features.EmailSettings.IEmailDispatcher,
            Lumora.Core.Application.Features.EmailSettings.EmailDispatcher>();
        // Email campaigns (2026-11-28): the service, unsubscribe links, the sending queue and the trash.
        services.AddScoped<Lumora.Core.Application.Features.EmailCampaigns.IEmailCampaignService,
            Lumora.Core.Infrastructure.Features.EmailCampaigns.EmailCampaignService>();
        services.AddSingleton<Lumora.Core.Application.Features.EmailCampaigns.IEmailUnsubscribeTokens,
            Lumora.Core.Api.Features.EmailCampaigns.Services.EmailUnsubscribeTokens>();
        services.AddLumoraBackgroundWork(new BackgroundWorkRegistration(ServiceBusQueueNames.EmailCampaigns,
                (provider, token) => provider.GetRequiredService<Lumora.Core.Application.Features.EmailCampaigns.IEmailCampaignService>()
                    .RunNextAsync(BackgroundWorkOwner.Id, token), MaxPerMessage: 40),
            BackgroundWorkServiceCollectionExtensions.When<Lumora.Core.Domain.Entities.EmailCampaignEntity>(ServiceBusQueueNames.EmailCampaigns,
                campaign => campaign.DeletedAt == null &&
                    campaign.Status is Lumora.Core.Domain.Entities.EmailCampaignStatus.Scheduled or Lumora.Core.Domain.Entities.EmailCampaignStatus.Sending,
                campaign => campaign.Status == Lumora.Core.Domain.Entities.EmailCampaignStatus.Scheduled ? campaign.ScheduledAt : campaign.NextAttemptAt));
        services.AddScoped<Lumora.Core.Application.Features.EmailSettings.IEmailSettingsService,
            Lumora.Core.Application.Features.EmailSettings.EmailSettingsService>();
        services.AddSingleton<Lumora.Core.Application.Features.EmailSettings.IDnsTxtLookup,
            Lumora.Core.Infrastructure.Features.EmailSettings.Services.DnsTxtLookup>();
        services.AddScoped<IAgentProviderBindingRepository, AgentProviderBindingRepository>();
        services.AddScoped<IAgentFunctionMappingRepository, AgentFunctionMappingRepository>();
        services.AddScoped<IAgentMemberRepository, AgentMemberRepository>();
        services.AddScoped<IOntologyPackRepository, OntologyPackRepository>();
        services.AddScoped<IAgentChatSessionRepository, AgentChatSessionRepository>();
        services.AddScoped<IAgentSessionEventRepository, Lumora.Core.Infrastructure.Features.Agents.Repositories.AgentSessionEventRepository>();
        services.AddScoped<IAgentVersionRepository, Lumora.Core.Infrastructure.Features.Agents.Repositories.AgentVersionRepository>();
        services.AddScoped<IAgentChatAttachmentRepository, AgentChatAttachmentRepository>();
        services.AddScoped<IAgentRunRepository, AgentRunRepository>();
        services.AddScoped<IAgentChatAttachmentService, AgentChatAttachmentService>();
        services.AddScoped<IAgentChatSessionService, AgentChatSessionService>();
        services.AddScoped<IAgentGroupRepository, AgentGroupRepository>();
        services.AddScoped<IAgentGroupAttachmentRepository, AgentGroupAttachmentRepository>();
        services.AddScoped<IAgentGroupRunLeaseStore, AgentGroupRunLeaseStore>();
        services.AddSingleton<IChatAttachmentStorage, ChatAttachmentStorage>();
        services.AddScoped<IAgentKnowledgeFileRepository, AgentKnowledgeFileRepository>();
        services.AddScoped<IIngestionJobRepository, IngestionJobRepository>();
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IUserInvitationRepository, UserInvitationRepository>();
        services.AddScoped<IUserManagementService, UserManagementService>();
        services.AddScoped<IUserProviderRepository, UserProviderRepository>();
        services.AddScoped<IRefreshTokenRepository, RefreshTokenRepository>();
        services.AddScoped<IEmailVerificationRepository, EmailVerificationRepository>();
        services.AddScoped<IPermissionRepository, PermissionRepository>();
        services.AddScoped<IRolePermissionRepository, RolePermissionRepository>();
        services.AddScoped<IRoleRepository, RoleRepository>();
        services.AddScoped<IUserRoleRepository, UserRoleRepository>();
        services.AddScoped<ISubscriptionRepository, SubscriptionRepository>();
        services.AddScoped<IUsageWindowRepository, UsageWindowRepository>();
        services.AddScoped<IPaymentRepository, PaymentRepository>();
        services.AddScoped<IPaymentAuditLogRepository, PaymentAuditLogRepository>();
        services.AddScoped<ITenantRepository, TenantRepository>();
        services.AddScoped<ITenantUserRepository, TenantUserRepository>();
        services.AddScoped<IAuditLogRepository, AuditLogRepository>();
        services.AddScoped<IAuditLogReader, AuditLogReader>();
        services.AddScoped<IAuditLogQueryService, AuditLogQueryService>();
        services.AddScoped<Lumora.Core.Application.Features.Statistics.IWorkspaceStatisticsReader,
            Lumora.Core.Infrastructure.Features.Statistics.WorkspaceStatisticsReader>();
        services.AddScoped<Lumora.Core.Application.Features.Statistics.IWorkspaceStatisticsService,
            Lumora.Core.Application.Features.Statistics.WorkspaceStatisticsService>();
        services.AddScoped<INotificationRepository, NotificationRepository>();
        services.AddScoped<INotificationPreferenceRepository, NotificationPreferenceRepository>();

        return services;
    }

    private static IServiceCollection AddApplicationServices(this IServiceCollection services)
    {
        services.AddScoped<IAgentCommandService, AgentCommandService>();
        services.AddScoped<IAgentDeletionService, AgentDeletionService>();
        services.AddScoped<IAgentChatCommandService, AgentChatCommandService>();
        services.AddScoped<IAgentChatTitleService, AgentChatTitleService>();
        services.AddScoped<IAgentVoiceChatService, AgentVoiceChatService>();
        services.AddSingleton<AgentProductFunctionCatalog>();
        services.AddScoped<AgentFunctionMappingService>();
        services.AddScoped<IAgentFunctionMappingService>(provider => provider.GetRequiredService<AgentFunctionMappingService>());
        services.AddScoped<IAgentFunctionResolver>(provider => provider.GetRequiredService<AgentFunctionMappingService>());
        // AI translation (2026-11-28): Core's own "Content translator" function and the service the editors use.
        services.AddAgentProductFunction(Lumora.Core.Application.Features.Translation.CoreAgentFunctionKeys.ContentTranslator,
            Lumora.Core.Domain.Enums.AgentInteractionMode.Text);
        services.AddScoped<Lumora.Core.Application.Features.Translation.IContentTranslationService,
            Lumora.Core.Application.Features.Translation.ContentTranslationService>();
        services.AddSingleton<IAgentVoiceTicketStore, AgentVoiceTicketStore>();
        services.AddScoped<IAgentChatQueryService, AgentChatQueryService>();
        services.AddScoped<IAgentGroupService, AgentGroupService>();
        services.AddScoped<IAgentGroupConversationService, AgentGroupConversationService>();
        services.AddScoped<IAgentGroupAttachmentService, AgentGroupAttachmentService>();
        services.AddScoped<IAgentGroupRunProcessor, AgentGroupRunProcessor>();
        services.AddSingleton<AgentGroupRunSignal>();
        services.AddSingleton<IAgentGroupRunSignal>(provider => provider.GetRequiredService<AgentGroupRunSignal>());
        services.AddSingleton<ChatCleanupSignal>();
        services.AddSingleton<IChatCleanupSignal>(provider => provider.GetRequiredService<ChatCleanupSignal>());
        services.AddScoped<IChatCleanupService, ChatCleanupService>();
        // Background work is announced by messages and consumed by this API (owner, 2026-11-25: no polling loops).
        services.AddSingleton<AgentGroupRunExecutor>();
        AddCoreBackgroundWork(services);
        // Phase 8: automations, connectors, integrations and evaluation suites.
        services.AddScoped<IOntologyAutomationRepository, OntologyAutomationRepository>();
        services.AddScoped<IOntologyIntegrationRepository, OntologyIntegrationRepository>();
        services.AddScoped<IAgentEvaluationRepository, AgentEvaluationRepository>();
        services.AddScoped<IAgentFeedbackRepository, AgentFeedbackRepository>();
        services.AddScoped<IAgentConnectorRepository, AgentConnectorRepository>();
        services.AddScoped<Lumora.Core.Application.Features.Agents.Plugins.IAgentPersonalPluginService,
            Lumora.Core.Application.Features.Agents.Plugins.AgentPersonalPluginService>();
        services.AddScoped<IAgentMemoryRepository, AgentMemoryRepository>();
        services.AddScoped<AgentConnectorService>();
        services.AddScoped<IAgentConnectorService>(provider => provider.GetRequiredService<AgentConnectorService>());
        services.AddScoped<IAgentConnectorResolver>(provider => provider.GetRequiredService<AgentConnectorService>());
        services.AddScoped<IAgentMemoryService, AgentMemoryService>();
        // Addresses people type: refused at connect time unless public (SSRF; private networks only in Development).
        services.AddHttpClient(Lumora.Core.Infrastructure.Features.Agents.Plugins.McpOAuthHttpClient.HttpClientName,
                client => client.Timeout = TimeSpan.FromSeconds(20))
            .ConfigurePrimaryHttpMessageHandler(provider => Lumora.Core.Infrastructure.Features.Shared.Network.PublicNetworkHandler
                .Create(provider.GetRequiredService<IHostEnvironment>().IsDevelopment()));
        // Phase 20: plugins people sign in to (MCP authorization).
        services.AddScoped<Lumora.Core.Application.Features.Agents.Plugins.IMcpOAuthClient,
            Lumora.Core.Infrastructure.Features.Agents.Plugins.McpOAuthHttpClient>();
        services.AddScoped<Lumora.Core.Application.Features.Agents.Plugins.IAgentPluginSignIn,
            Lumora.Core.Application.Features.Agents.Plugins.AgentPluginSignInService>();
        // Phase 22: the platform's plugin catalog.
        services.AddScoped<IAgentPluginCatalogRepository, AgentPluginCatalogRepository>();
        services.AddScoped<Lumora.Core.Application.Features.Agents.Plugins.IAgentPluginCatalogService,
            Lumora.Core.Application.Features.Agents.Plugins.AgentPluginCatalogService>();
        // Phase 21: skill packages from GitHub or an archive.
        services.AddScoped<Lumora.Core.Application.Features.Agents.Plugins.ISkillPackageFetcher,
            Lumora.Core.Infrastructure.Features.Agents.Plugins.GitHubSkillPackageFetcher>();
        services.AddScoped<Lumora.Core.Application.Features.Agents.Plugins.ISkillImportService,
            Lumora.Core.Application.Features.Agents.Plugins.SkillImportService>();
        services.AddScoped<Lumora.Core.Application.Features.Agents.Feedback.IAgentFeedbackService,
            Lumora.Core.Application.Features.Agents.Feedback.AgentFeedbackService>();
        services.AddScoped<Lumora.Core.Application.Features.Ontology.Integrations.IOntologySecretProtector,
            Lumora.Core.Api.Features.Ontology.Services.OntologySecretProtector>();
        services.AddScoped<Lumora.Core.Application.Features.Ontology.Integrations.IOntologyOutboundSender,
            Lumora.Core.Api.Features.Ontology.Services.OntologyOutboundSender>();
        services.AddHttpClient(Lumora.Core.Api.Features.Ontology.Services.OntologyOutboundSender.ClientName, client => client.Timeout = TimeSpan.FromSeconds(15))
            .ConfigurePrimaryHttpMessageHandler(provider => Lumora.Core.Infrastructure.Features.Shared.Network.PublicNetworkHandler
                .Create(provider.GetRequiredService<IHostEnvironment>().IsDevelopment()));
        services.AddScoped<Lumora.Core.Application.Features.Ontology.Integrations.IOntologyIntegrationService,
            Lumora.Core.Application.Features.Ontology.Integrations.OntologyIntegrationService>();
        services.AddScoped<Lumora.Core.Application.Features.Ontology.Integrations.IOntologyConnectorSyncService,
            Lumora.Core.Application.Features.Ontology.Integrations.OntologyConnectorSyncService>();
        services.AddScoped<Lumora.Core.Application.Features.Ontology.Automations.IOntologyAutomationService,
            Lumora.Core.Application.Features.Ontology.Automations.OntologyAutomationService>();
        services.AddScoped<Lumora.Core.Application.Features.Agents.Evaluations.IAgentEvaluationService,
            Lumora.Core.Application.Features.Agents.Evaluations.AgentEvaluationService>();
        services.AddScoped<IAgentRetentionRepository, AgentRetentionRepository>();
        services.AddScoped<Lumora.Core.Application.Features.Agents.Runtime.IGroupFileStagingService,
            Lumora.Core.Application.Features.Agents.Runtime.GroupFileStagingService>();
        services.AddScoped<Lumora.Core.Application.Features.Agents.Services.IAgentFileRetentionService,
            Lumora.Core.Application.Features.Agents.Services.AgentFileRetentionService>();
        // Job schedule: Core's jobs (proposal expiry, archived agent files, history clean-up) and the scheduler.
        services.AddScoped<Lumora.Core.Domain.Interfaces.IJobScheduleRepository, Lumora.Core.Infrastructure.Repositories.JobScheduleRepository>();
        services.AddSingleton<Lumora.Core.Application.Features.Jobs.JobCatalog>();
        services.AddScoped<Lumora.Core.Application.Features.Jobs.IJobScheduleService, Lumora.Core.Application.Features.Jobs.JobScheduleService>();
        services.AddScoped<Lumora.Core.Application.Features.Jobs.IJobHistoryService, Lumora.Core.Application.Features.Jobs.JobHistoryService>();
        services.AddScoped<Lumora.Core.Application.Features.Jobs.IJobRunner, Lumora.Core.Application.Features.Jobs.JobRunner>();
        services.AddSingleton<Lumora.Core.Api.Features.Jobs.Services.JobSchedulerSignal>();
        services.AddSingleton<Lumora.Core.Application.Features.Jobs.IJobSchedulerSignal>(provider =>
            provider.GetRequiredService<Lumora.Core.Api.Features.Jobs.Services.JobSchedulerSignal>());
        Lumora.Core.Application.Features.Jobs.CoreJobs.AddCoreJobs(services);
        Lumora.Core.Application.Features.Jobs.BackgroundWorkJobs.AddBackgroundWorkJobs(services);
        AddCoreDataLifecycle(services);
        services.AddHostedService<Lumora.Core.Api.Features.Jobs.Services.JobSchedulerWorker>();
        services.AddScoped<IAiUsageReader, AiUsageReader>();
        services.AddScoped<IAiUsageQueryService, AiUsageQueryService>();
        services.AddScoped<IAgentProviderBindingCommandService, AgentProviderBindingCommandService>();
        services.AddScoped<IAiModelDeploymentCommandService, AiModelDeploymentCommandService>();
        services.AddScoped<IAiModelDeploymentQueryService, AiModelDeploymentQueryService>();
        services.AddScoped<IAgentQueryService, AgentQueryService>();
        services.AddScoped<IAgentAccessService, AgentAccessService>();
        services.AddScoped<IOntologyAccessService, OntologyAccessService>();
        services.AddScoped<Lumora.Core.Api.Features.Ontology.Controllers.TenantRequestScope>();
        services.AddScoped<IOntologyPackQueryService, OntologyPackQueryService>();
        services.AddScoped<IOntologyPackCommandService, OntologyPackCommandService>();
        services.AddScoped<IOntologyPackPurgeService, OntologyPackPurgeService>();
        services.AddScoped<IOntologyDatabasePackService, OntologyDatabasePackService>();
        services.AddScoped<IOntologyLumoraDefaultService, OntologyLumoraDefaultService>();
        services.AddScoped<IAgentOntologyScopeService, AgentOntologyScopeService>();
        services.AddSingleton<OntologyModelCache>();
        services.AddScoped<IAgentOntologyContextProvider, AgentOntologyContextProvider>();
        services.AddScoped<Lumora.Core.Application.Features.Agents.Sessions.IAgentSessionPreparer, Lumora.Core.Application.Features.Agents.Sessions.AgentSessionPreparer>();
        services.AddScoped<Lumora.Core.Application.Features.Agents.Sessions.IAgentSessionPreviewService, Lumora.Core.Application.Features.Agents.Sessions.AgentSessionPreviewService>();
        services.AddScoped<Lumora.Core.Application.Features.Agents.Sessions.IAgentSessionViewService, Lumora.Core.Application.Features.Agents.Sessions.AgentSessionViewService>();
        services.AddScoped<Lumora.Core.Application.Features.Agents.Sessions.IAgentSessionVersionService, Lumora.Core.Application.Features.Agents.Sessions.AgentSessionVersionService>();
        services.AddScoped<Lumora.Core.Application.Features.Ontology.Automations.IOntologyAgentRunner, Lumora.Core.Application.Features.Agents.Sessions.AgentAutomationRunner>();
        services.AddScoped<IOntologyObjectRepository, OntologyObjectRepository>();
        services.AddScoped<IOntologySourceFileRepository, OntologySourceFileRepository>();
        services.AddScoped<IOntologyActionRepository, OntologyActionRepository>();
        services.AddScoped<IFileRepository, FileRepository>();
        services.AddScoped<Lumora.Core.Application.Features.Files.IFileService, Lumora.Core.Application.Features.Files.FileService>();
        services.AddScoped<IOntologyObjectService, OntologyObjectService>();
        services.AddScoped<IOntologyCallerResolver, OntologyCallerResolver>();
        services.AddScoped<IDelegatedPrincipalService, DelegatedPrincipalService>();
        services.AddScoped<OntologySourceService>();
        services.AddScoped<IOntologySourceService>(provider => provider.GetRequiredService<OntologySourceService>());
        services.AddScoped<IOntologyModelFileService, OntologyModelFileService>();
        services.AddScoped<IOntologyPackShareService, OntologyPackShareService>();
        services.AddScoped<IOntologySourceIndexer>(provider => provider.GetRequiredService<OntologySourceService>());
        services.AddScoped<IOntologySystemSource, AgentsSystemSource>();
        services.AddScoped<IOntologySystemSource, ThreadsSystemSource>();
        services.AddScoped<IOntologySystemSource, MessagesSystemSource>();
        services.AddScoped<IOntologySystemSource, FilesSystemSource>();
        services.AddScoped<IOntologySystemSource, KnowledgeFilesSystemSource>();
        services.AddScoped<IOntologySystemSource, RunsSystemSource>();
        services.AddScoped<IOntologySystemWriter, ThreadsSystemWriter>();
        services.AddScoped<IOntologyActionService, OntologyActionService>();
        services.AddScoped<IOntologyActionNotifier, OntologyActionNotifier>();
        services.AddScoped<IAgentMemberService, AgentMemberService>();
        services.AddScoped<IAgentKnowledgeFileCommandService, AgentKnowledgeFileCommandService>();
        services.AddScoped<IAgentKnowledgeFileDeletionService, AgentKnowledgeFileDeletionService>();
        services.AddScoped<IAgentKnowledgeFileQueryService, AgentKnowledgeFileQueryService>();
        services.AddScoped<ISystemStatusService, SystemStatusService>();
        services.AddScoped<IUserService, UserService>();
        services.AddSingleton<ISignInThrottle, SignInThrottle>();
        services.AddScoped<IPasswordResetService, PasswordResetService>();
        services.AddScoped<IExternalLoginService, ExternalLoginService>();
        services.AddScoped<IUserInvitationService, UserInvitationService>();
        services.AddScoped<IUserInvitationEmailService, UserInvitationEmailService>();
        services.AddScoped<IUserInvitationManagementService, UserInvitationManagementService>();
        services.AddScoped<IUserInvitationDeliveryDispatcher, UserInvitationDeliveryDispatcher>();
        services.AddScoped<ITwoFactorService, TwoFactorService>();
        services.AddScoped<IDeviceSessionService, DeviceSessionService>();
        services.AddScoped<IDeviceSessionRepository, DeviceSessionRepository>();
        services.AddScoped<IUserAccessService, UserAccessService>();
        services.AddScoped<IUserQueryService, UserQueryService>();
        services.AddScoped<IPasswordService, PasswordService>();
        services.AddScoped<IRefreshTokenService, RefreshTokenService>();
        services.AddScoped<IEmailVerificationMessagePublisher, ServiceBusEmailVerificationMessagePublisher>();
        services.AddScoped<IPermissionService, PermissionService>();
        services.AddScoped<IRoleService, RoleService>();
        // 2026-12-06: nobody manages a role or a person holding permissions they do not have.
        services.AddScoped<IAuthorityGuard, AuthorityGuard>();
        services.AddScoped<IUserRoleManagementService, UserRoleManagementService>();
        services.AddScoped<ISubscriptionService, SubscriptionService>();
        services.AddScoped<IRecurringBillingService, RecurringBillingService>();
        services.AddScoped<IBillingPriceResolver, BillingPriceResolver>();
        services.AddScoped<IBillingPricingService, BillingPricingService>();
        services.AddScoped<IBillingAdminService, BillingAdminService>();
        services.AddScoped<IUsageLimitService, UsageLimitService>();
        services.AddScoped<ISubscriptionChangeService, SubscriptionChangeService>();
        services.AddScoped<ISubscriptionGrantService, SubscriptionGrantService>();
        services.AddScoped<IBankTransferService, BankTransferService>();
        // Billing emails (2026-12-06): the notifier queues them after a plan change; the worker sends them.
        services.AddScoped<Lumora.Core.Application.Features.Billing.Notifications.IBillingNotifier,
            Lumora.Core.Application.Features.Billing.Notifications.BillingNotifier>();
        services.AddSingleton<Lumora.Core.Api.Features.Billing.Services.BillingEmailWorker>();
        services.AddSingleton<Lumora.Core.Application.Features.Billing.Notifications.IBillingEmailOutbox>(provider =>
            provider.GetRequiredService<Lumora.Core.Api.Features.Billing.Services.BillingEmailWorker>());
        services.AddHostedService(provider =>
            provider.GetRequiredService<Lumora.Core.Api.Features.Billing.Services.BillingEmailWorker>());
        services.AddScoped<IBankTransferReceiptService, BankTransferReceiptService>();
        services.AddScoped<ITenantAgentSettingsService, TenantAgentSettingsService>();
        services.AddScoped<Lumora.Core.Application.Features.Departments.IDepartmentService,
            Lumora.Core.Application.Features.Departments.DepartmentService>();
        services.AddScoped<Lumora.Core.Application.Features.Branding.IBrandingImageService,
            Lumora.Core.Application.Features.Branding.BrandingImageService>();
        services.AddScoped<IAdminActionAuditor, AdminActionAuditor>();
        services.AddScoped<HelpCenterAccess>();
        services.AddScoped<IHelpArticleService, HelpArticleService>();
        services.AddScoped<IHelpArticleAdminService, HelpArticleAdminService>();
        services.AddScoped<ISupportTicketService, SupportTicketService>();
        services.AddScoped<ISupportTicketAdminService, SupportTicketAdminService>();
        services.AddScoped<ISupportDirectory, SupportDirectory>();
        services.AddScoped<ISupportNotifier, SupportNotifier>();
        services.AddSingleton<SupportEmailWorker>();
        services.AddSingleton<ISupportEmailOutbox>(provider => provider.GetRequiredService<SupportEmailWorker>());
        services.AddHostedService(provider => provider.GetRequiredService<SupportEmailWorker>());
        services.AddScoped<ITenantQueryService, TenantQueryService>();
        services.AddScoped<ITenantMembershipService, TenantMembershipService>();
        services.AddScoped<ITenantManagementService, TenantManagementService>();
        services.AddScoped<ITenantMembershipManagementService, TenantMembershipManagementService>();
        services.AddScoped<ITenantAuthenticationService, TenantAuthenticationService>();
        services.AddScoped<IPublicTenantSignupService, PublicTenantSignupService>();
        services.AddScoped<INotificationService, NotificationService>();

        return services;
    }

    // Core's queues of background work: how one piece is done and which saved rows announce it.
    // Deletion and retention (2026-11-26): the kinds Core can delete, the service, permanent deletions as background work.
    private static void AddCoreDataLifecycle(IServiceCollection services)
    {
        services.AddSingleton<Lumora.Core.Application.Features.DataLifecycle.DeletableCatalog>();
        services.AddScoped<Lumora.Core.Application.Features.DataLifecycle.IDataLifecycleService,
            Lumora.Core.Infrastructure.Features.DataLifecycle.DataLifecycleService>();
        services.AddLumoraJob<Lumora.Core.Application.Features.DataLifecycle.DeleteExpiredItemsJob>(
            Lumora.Core.Application.Features.DataLifecycle.DeleteExpiredItemsJob.Definition);
        services.AddLumoraBackgroundWork(new BackgroundWorkRegistration(ServiceBusQueueNames.DataPurge,
                (provider, token) => provider.GetRequiredService<Lumora.Core.Application.Features.DataLifecycle.IDataLifecycleService>()
                    .RunNextPurgeAsync(BackgroundWorkOwner.Id, token), MaxPerMessage: 20),
            BackgroundWorkServiceCollectionExtensions.When<Lumora.Core.Domain.Entities.DataPurgeRequestEntity>(ServiceBusQueueNames.DataPurge,
                purge => purge.Status == Lumora.Core.Domain.Entities.DataPurgeStatus.Queued, purge => purge.LeaseExpiresAt));
        static Lumora.Core.Application.Features.DataLifecycle.DeletableKind Kind(string key, string name,
            Lumora.Core.Application.Features.DataLifecycle.DeletableScope scope, string permission, bool inTrash = true, int order = 100) =>
            new(key, name, scope, permission, InTrash: inTrash, ConfirmByName: inTrash, Order: order);
        var tenant = Lumora.Core.Application.Features.DataLifecycle.DeletableScope.Tenant;
        var platform = Lumora.Core.Application.Features.DataLifecycle.DeletableScope.Platform;
        services.AddLumoraDeletable<Lumora.Core.Infrastructure.Features.DataLifecycle.AgentDeletableHandler>(
            Kind(CoreDeletableKinds.Agents, "Agents", tenant, Permissions.Agent.Delete, order: 10));
        services.AddLumoraDeletable<Lumora.Core.Infrastructure.Features.DataLifecycle.OntologyPackDeletableHandler>(
            Kind(CoreDeletableKinds.OntologyPacks, "Ontology packs", tenant, Permissions.Ontology.Manage, order: 20));
        services.AddLumoraDeletable<Lumora.Core.Infrastructure.Features.DataLifecycle.EvaluationSuiteDeletableHandler>(
            Kind(CoreDeletableKinds.EvaluationSuites, "Evaluation suites", tenant, Permissions.Agent.Delete, order: 30));
        services.AddLumoraDeletable<Lumora.Core.Infrastructure.Features.EmailCampaigns.EmailCampaignDeletableHandler>(
            Kind(CoreDeletableKinds.EmailCampaigns, "Email campaigns", tenant, Permissions.EmailCampaign.Send, order: 35));
        services.AddLumoraDeletable<Lumora.Core.Infrastructure.Features.EmailCampaigns.EmailCustomTemplateDeletableHandler>(
            Kind(CoreDeletableKinds.EmailTemplates, "Email templates", tenant, Permissions.EmailTemplate.Manage, order: 36));
        services.AddLumoraDeletable<Lumora.Core.Infrastructure.Features.DataLifecycle.ConversationDeletableHandler>(
            Kind(CoreDeletableKinds.Conversations, "Deleted conversations", tenant, Permissions.Settings.ManageRetention, inTrash: false, order: 40));
        services.AddLumoraDeletable<Lumora.Core.Infrastructure.Features.DataLifecycle.AgentGroupDeletableHandler>(
            Kind(CoreDeletableKinds.AgentGroups, "Deleted agent groups", tenant, Permissions.Settings.ManageRetention, inTrash: false, order: 50));
        services.AddLumoraDeletable<Lumora.Core.Infrastructure.Features.DataLifecycle.UserDeletableHandler>(
            Kind(CoreDeletableKinds.Users, "Accounts", platform, Permissions.User.Delete, order: 200));
        services.AddLumoraDeletable<Lumora.Core.Infrastructure.Features.DataLifecycle.TenantDeletableHandler>(
            Kind(CoreDeletableKinds.Tenants, "Tenants", platform, Permissions.Tenant.Delete, order: 210));
        services.AddLumoraDeletable<Lumora.Core.Infrastructure.Features.DataLifecycle.AiModelDeletableHandler>(
            Kind(CoreDeletableKinds.AiModels, "AI models", platform, Permissions.AiModel.Delete, order: 220));
    }

    private static void AddCoreBackgroundWork(IServiceCollection services)
    {
        services.AddLumoraBackgroundWork(new BackgroundWorkRegistration(ServiceBusQueueNames.AgentGroupRuns,
                (provider, token) => provider.GetRequiredService<AgentGroupRunExecutor>().RunNextAsync(token), MaxPerMessage: 10),
            BackgroundWorkServiceCollectionExtensions.When<Lumora.Core.Domain.Entities.AgentGroupRunEntity>(ServiceBusQueueNames.AgentGroupRuns,
                run => run.Status == Lumora.Core.Domain.Enums.AgentGroupRunStatus.Queued));
        services.AddLumoraBackgroundWork(new BackgroundWorkRegistration(ServiceBusQueueNames.AgentEvaluationRuns,
                (provider, token) => provider.GetRequiredService<Lumora.Core.Application.Features.Agents.Evaluations.IAgentEvaluationService>().RunNextAsync(BackgroundWorkOwner.Id, token), MaxPerMessage: 10),
            BackgroundWorkServiceCollectionExtensions.When<Lumora.Core.Domain.Entities.AgentEvaluationRunEntity>(ServiceBusQueueNames.AgentEvaluationRuns,
                run => run.Status == Lumora.Core.Domain.Enums.AgentEvaluationRunStatus.Queued));
        services.AddLumoraBackgroundWork(new BackgroundWorkRegistration(ServiceBusQueueNames.OntologySourceIndex,
                (provider, token) => provider.GetRequiredService<OntologySourceService>().IndexNextQueuedAsync(token)),
            BackgroundWorkServiceCollectionExtensions.When<Lumora.Core.Domain.Entities.OntologySourceFileEntity>(ServiceBusQueueNames.OntologySourceIndex,
                file => file.Status == Lumora.Core.Domain.Enums.OntologySourceFileStatus.Queued));
        services.AddLumoraBackgroundWork(new BackgroundWorkRegistration(ServiceBusQueueNames.OntologyAutomationRuns,
                (provider, token) => provider.GetRequiredService<Lumora.Core.Application.Features.Ontology.Automations.IOntologyAutomationService>()
                    .RunNextAsync(BackgroundWorkOwner.Id, token)),
            BackgroundWorkServiceCollectionExtensions.When<Lumora.Core.Domain.Entities.OntologyAutomationRunEntity>(ServiceBusQueueNames.OntologyAutomationRuns,
                run => run.Status == Lumora.Core.Domain.Enums.OntologyAutomationRunStatus.Queued, run => run.NextAttemptAt));
        services.AddLumoraBackgroundWork(new BackgroundWorkRegistration(ServiceBusQueueNames.OntologyConnectorSyncs,
                (provider, token) => provider.GetRequiredService<Lumora.Core.Application.Features.Ontology.Integrations.IOntologyConnectorSyncService>()
                    .SyncNextAsync(token)),
            BackgroundWorkServiceCollectionExtensions.When<Lumora.Core.Domain.Entities.OntologyConnectorSyncEntity>(ServiceBusQueueNames.OntologyConnectorSyncs,
                sync => sync.Status == Lumora.Core.Domain.Enums.OntologySourceFileStatus.Queued));
        // Invitations are saved first and handed to the email queue by the dispatcher (an outbox); the save announces it.
        services.AddLumoraBackgroundWork(new BackgroundWorkRegistration(ServiceBusQueueNames.UserInvitationOutbox,
                async (provider, token) => await provider.GetRequiredService<IUserInvitationDeliveryDispatcher>().DispatchPendingAsync(token) > 0),
            BackgroundWorkServiceCollectionExtensions.When<Lumora.Core.Domain.Entities.UserInvitationEntity>(ServiceBusQueueNames.UserInvitationOutbox,
                invitation => invitation.QueuedAt == null && invitation.AcceptedAt == null && invitation.ProtectedToken != null));
        // What chat deletions leave behind (provider conversations, uploads): after a large deletion, and on every sweep.
        services.AddLumoraBackgroundWork(new BackgroundWorkRegistration(ServiceBusQueueNames.ChatCleanup,
            async (provider, token) => await provider.GetRequiredService<IChatCleanupService>().RunPendingAsync(token) >= ChatCleanupService.BatchSize,
            MaxPerMessage: 20));
    }

    private static void AddCorePack(IServiceCollection services, string apiName, string file, string displayName, string description,
        IReadOnlyDictionary<string, string>? personalRows = null)
    {
        var assembly = typeof(Lumora.Core.Infrastructure.Features.Ontology.Services.OntologySqlReader).Assembly;
        services.AddLumoraOntologyPack(new OntologySystemPackRegistration(apiName, displayName, description,
            () => OntologySystemPackServiceCollectionExtensions.ReadResource(assembly, $"{file}.ttl"),
            () => OntologySystemPackServiceCollectionExtensions.ReadResource(assembly, $"{file}.r2rml.ttl"),
            OntologySystemPacks.AppDatabase, personalRows));
    }

    private static IServiceCollection AddInfrastructureServices(
      this IServiceCollection services,
      IConfiguration configuration,
      IHostEnvironment environment,
      LumoraCoreOptions coreOptions)
    {
        // Messaging channels (2026-12-07): Telegram and Messenger, the reply worker and the customer inbox. The client's
        // request logging is removed: a Telegram token is part of the request path.
        services.AddOptions<Lumora.Core.Application.Features.Channels.ChannelOptions>()
            .Bind(configuration.GetSection(Lumora.Core.Application.Features.Channels.ChannelOptions.SectionName))
            .PostConfigure(channelOptions =>
            {
                channelOptions.PublicApiBaseUrl ??= configuration["Email:PublicApiBaseUrl"];
                channelOptions.PublicWebBaseUrl ??= configuration["Email:PublicWebBaseUrl"];
            });
        services.AddHttpClient<Lumora.Core.Application.Features.Channels.IChannelPlatformClient,
                Lumora.Core.Infrastructure.Features.Channels.ChannelPlatformClient>(client => client.Timeout = TimeSpan.FromSeconds(15))
            .RemoveAllLoggers();
        services.AddScoped<Lumora.Core.Application.Features.Channels.IChannelAgentResponder,
            Lumora.Core.Application.Features.Channels.ChannelAgentResponder>();
        services.AddScoped<Lumora.Core.Application.Features.Channels.IChannelFileStore,
            Lumora.Core.Application.Features.Channels.ChannelFileStore>();
        services.AddScoped<Lumora.Core.Infrastructure.Features.Channels.ChannelService>();
        services.AddScoped<Lumora.Core.Application.Features.Channels.IAgentChannelService>(provider =>
            provider.GetRequiredService<Lumora.Core.Infrastructure.Features.Channels.ChannelService>());
        services.AddScoped<Lumora.Core.Application.Features.Channels.IChannelWebhookService>(provider =>
            provider.GetRequiredService<Lumora.Core.Infrastructure.Features.Channels.ChannelService>());
        services.AddScoped<Lumora.Core.Application.Features.Channels.IChannelInboxService>(provider =>
            provider.GetRequiredService<Lumora.Core.Infrastructure.Features.Channels.ChannelService>());
        services.AddScoped<Lumora.Core.Application.Features.Channels.IChannelReplyWorker>(provider =>
            provider.GetRequiredService<Lumora.Core.Infrastructure.Features.Channels.ChannelService>());
        services.AddScoped<Lumora.Core.Application.Features.Channels.IChannelConnectLinkService>(provider =>
            provider.GetRequiredService<Lumora.Core.Infrastructure.Features.Channels.ChannelService>());
        services.AddLumoraBackgroundWork(new BackgroundWorkRegistration(ServiceBusQueueNames.ChannelReplies,
                (provider, token) => provider.GetRequiredService<Lumora.Core.Application.Features.Channels.IChannelReplyWorker>()
                    .RunNextAsync(BackgroundWorkOwner.Id, token), MaxPerMessage: 20),
            BackgroundWorkServiceCollectionExtensions.When<Lumora.Core.Domain.Entities.ChannelConversationEntity>(
                ServiceBusQueueNames.ChannelReplies,
                conversation => conversation.ReplyRequestedAt != null &&
                    conversation.Status == Lumora.Core.Domain.Enums.ChannelConversationStatus.Agent,
                conversation => conversation.LeaseExpiresAt));
        services.AddScoped<IJwtTokenService, JwtTokenService>();
        services.AddSingleton(TimeProvider.System);
        services.AddDataProtection().SetApplicationName(coreOptions.DataProtectionApplicationName);
        services.AddScoped<IIdentitySecretProtector, DataProtectionIdentitySecretProtector>();
        services.Configure<SignInLockOptions>(configuration.GetSection(SignInLockOptions.SectionName));
        services.Configure<Lumora.Core.Application.Features.Auth.Services.DeviceTrustOptions>(
            configuration.GetSection(Lumora.Core.Application.Features.Auth.Services.DeviceTrustOptions.SectionName));
        services.Configure<Lumora.Core.Application.Features.Jobs.JobOptions>(
            configuration.GetSection(Lumora.Core.Application.Features.Jobs.JobOptions.SectionName));
        services.Configure<Lumora.Core.Application.Features.Billing.Notifications.BillingReminderOptions>(
            configuration.GetSection(Lumora.Core.Application.Features.Billing.Notifications.BillingReminderOptions.SectionName));
        // Per-IP limits (requests per window); configuration section RateLimits:{policy}:PermitLimit and
        // RateLimits:WindowSeconds can change them per deployment without a code change (2026-12-07).
        int Limit(string policy, int fallback) =>
            Math.Max(1, configuration.GetValue<int?>($"RateLimits:{policy}:PermitLimit") ?? fallback);
        var window = TimeSpan.FromSeconds(Math.Max(1, configuration.GetValue<int?>("RateLimits:WindowSeconds") ?? 60));
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(RateLimitPolicies.PublicPricing, context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = Limit(RateLimitPolicies.PublicPricing, 60),
                        Window = window,
                        QueueLimit = 0,
                        AutoReplenishment = true
                    }));
            // Coupon codes are guessable secrets; limit how fast one caller can try them.
            options.AddPolicy(RateLimitPolicies.CouponQuote, context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ??
                    context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = Limit(RateLimitPolicies.CouponQuote, 20),
                        Window = window,
                        QueueLimit = 0,
                        AutoReplenishment = true
                    }));
            options.AddPolicy(RateLimitPolicies.Authentication, context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = Limit(RateLimitPolicies.Authentication, 30),
                        Window = window,
                        QueueLimit = 0,
                        AutoReplenishment = true
                    }));
            options.AddPolicy(RateLimitPolicies.ChannelConnect, context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = Limit(RateLimitPolicies.ChannelConnect, 30),
                        Window = window,
                        QueueLimit = 0,
                        AutoReplenishment = true
                    }));
            options.AddPolicy("twoFactor", context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = Limit("twoFactor", 10),
                        Window = window,
                        QueueLimit = 0,
                        AutoReplenishment = true
                    }));
        });
        services
          .AddOptions<EmailVerificationOptions>()
          .Bind(configuration.GetSection(ConfigurationKeys.EmailVerificationSection))
          .ValidateDataAnnotations()
          .ValidateOnStart();
        // Plugin sign-in (Phase 20): the public addresses, falling back to the e-mail base URLs.
        services.AddOptions<Lumora.Core.Application.Features.Agents.Plugins.AgentPluginOptions>()
            .Bind(configuration.GetSection(Lumora.Core.Application.Features.Agents.Plugins.AgentPluginOptions.SectionName))
            .PostConfigure(options =>
            {
                options.PublicApiBaseUrl ??= configuration["Email:PublicApiBaseUrl"];
                options.PublicWebBaseUrl ??= configuration["Email:PublicWebBaseUrl"];
            });
        // Phase 23: databases ontology Sql bindings read ("OntologyDatabases:{name}:ConnectionString", Shared, TenantIds).
        services.Configure<OntologyDatabaseOptions>(options =>
        {
            configuration.GetSection(OntologyDatabaseOptions.SectionName).Bind(options.Databases);
            options.UseProductDatabase(OntologySystemPacks.AppDatabase,
                configuration.GetConnectionString(ConfigurationKeys.PostgresConnectionName));
        });
        services.AddSingleton<IOntologyDatabaseCatalog, OntologyDatabaseCatalog>();
        services.AddSingleton<IOntologySqlReader, Lumora.Core.Infrastructure.Features.Ontology.Services.OntologySqlReader>();
        services.AddSingleton<OntologySystemPackCatalog>();
        services.AddScoped<IOntologySystemPackSync, OntologySystemPackSync>();
        services.AddScoped<IOntologyModelComposer, OntologyModelComposer>();
        // Core's own records as read-only packs every tenant gets (P23-D4), one per area so each can be shared with the
        // people who need it (finance, support, administrators). lumora_core comes first: the others import it.
        AddCorePack(services, "lumora_core", "lumora-core", "Lumora people", "Members, departments, invitations and roles of this organization, read live from Lumora.");
        AddCorePack(services, "lumora_billing", "lumora-billing", "Lumora billing", "Subscriptions (Free, Pro, Max, Ultra), payments and promotions.");
        AddCorePack(services, "lumora_ai", "lumora-ai", "Lumora AI", "Agents, chat sessions (counts only), agent replies, AI usage and cost, knowledge files and evaluations.");
        AddCorePack(services, "lumora_support", "lumora-support", "Lumora support", "Support requests and Help Center articles.");
        AddCorePack(services, "lumora_operations", "lumora-operations", "Lumora operations", "Emails sent and in-app notifications.",
            new Dictionary<string, string> { ["Notification"] = "UserId" });
        services.Configure<MicrosoftFoundryOptions>(
          configuration.GetSection(ConfigurationKeys.MicrosoftFoundrySection));
        services.Configure<Lumora.Core.Infrastructure.Features.EmailTemplates.Services.EmailDeliveryOptions>(
            configuration.GetSection(Lumora.Core.Infrastructure.Features.EmailTemplates.Services.EmailDeliveryOptions.SectionName));
        services.AddOptions<AiUsagePricingOptions>()
            .Bind(configuration.GetSection(ConfigurationKeys.AiUsagePricingSection))
            .Validate(options => options.Models.All(entry =>
                entry.Key != Guid.Empty && entry.Value is not null &&
                !string.IsNullOrWhiteSpace(entry.Value.Version) && entry.Value.Version.Length <= 100 &&
                entry.Value.InputUsdPerMillionTokens.HasValue && entry.Value.OutputUsdPerMillionTokens.HasValue &&
                entry.Value.InputUsdPerMillionTokens >= 0 && entry.Value.InputUsdPerMillionTokens <= 1_000_000m &&
                entry.Value.OutputUsdPerMillionTokens >= 0 && entry.Value.OutputUsdPerMillionTokens <= 1_000_000m),
                "AI usage pricing requires valid deployment IDs, versioned nonnegative USD rates, and rates no greater than 1000000.")
            .ValidateOnStart();
        services.AddScoped<IAiUsagePricing, AiUsagePricing>();
        services.AddScoped<Lumora.Core.Application.Features.Agents.Usage.IAiFeatureUsageRecorder, Lumora.Core.Application.Features.Agents.Usage.AiFeatureUsageRecorder>();
        services.AddOptions<AgentRuntimeOptions>()
            .Bind(configuration.GetSection(ConfigurationKeys.AgentRuntimeSection))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddScoped<IKnowledgeSearchService, MicrosoftFoundryKnowledgeSearchService>();
        services.AddScoped<IOntologyFunction, KnowledgeSearchFunction>();
        services.AddScoped<IOntologyFunction, FilesAnalyzeFunction>();
        services.AddScoped<IOntologyFunction, WebSearchFunction>();
        services.AddScoped<IOntologyFunction, ConnectorsCallFunction>();
        services.AddScoped<IOntologyFunction, MemoryUpdateFunction>();
        services.AddScoped<IOntologyFunction, ClarificationRequestFunction>();
        services.AddScoped<IOntologyFunction, SessionOutputFunction>();
        services.AddScoped<IOntologyFunction, SkillsLoadFunction>();
        services.AddScoped<IOntologyFunction, SkillsReadFileFunction>();
        services.AddScoped<IOntologyFunction, ObjectsQueryFunction>();
        services.AddScoped<IOntologyFunction, ActionsProposeFunction>();
        services.AddScoped<IProviderFileStagingClient, MicrosoftFoundryProviderFileStagingClient>();
        services.AddScoped<IChatFileStagingService, ChatFileStagingService>();
        services.AddScoped<IChatGeneratedFileSource, MicrosoftFoundryChatGeneratedFileSource>();
        services.AddScoped<IChatGeneratedFileService, ChatGeneratedFileService>();
        services.AddScoped<IOntologyFunctionRegistry, OntologyFunctionRegistry>();
        services.AddScoped<AgentRunLoop>();
        Lumora.Core.Infrastructure.Features.Agents.Platform.PlatformServiceCollectionExtensions
            .AddLumoraAiPlatform(services);
        services.Configure<MaintenanceOptions>(
          configuration.GetSection(ConfigurationKeys.MaintenanceSection));
        services.Configure<StripeBillingOptions>(
          configuration.GetSection(ConfigurationKeys.StripeBillingSection));
        services.Configure<Lumora.Core.Application.Features.Billing.Options.BankTransferOptions>(
          configuration.GetSection(Lumora.Core.Application.Features.Billing.Options.BankTransferOptions.SectionName));
        services.AddScoped<IStripeBillingProvider, StripeBillingProvider>();
        services.AddScoped<IAgentKnowledgeStoreProvisioningService, MicrosoftFoundryKnowledgeStoreProvisioningService>();
        services.AddScoped<IAgentChatProviderService, MicrosoftFoundryAgentChatProviderService>();
        services.AddScoped<IAgentProviderResourceCleanupService, MicrosoftFoundryProviderResourceCleanupService>();
        services.AddScoped<IAuditLogWriter, AuditLogWriter>();
        services.AddSingleton<IPrivateBlobStorageService>(
          _ => new PrivateBlobStorageService(configuration));
        Lumora.Core.Infrastructure.Features.Branding.PublicBlobStorageService.AddPublicBranding(services, configuration);
        services.AddHostedService<Lumora.Core.Api.Features.Branding.Services.DefaultLogoUploader>();
        services.AddQueueMessaging(configuration, environment);
        return services;
    }

    private static IServiceCollection AddControllersAndValidation(this IServiceCollection services)
    {
        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUser, CurrentUser>();
        services.AddScoped<ICurrentUserContext>(serviceProvider =>
            serviceProvider.GetRequiredService<ICurrentUser>());
        services.AddScoped<ICurrentTenantService, CurrentTenantService>();
        services.AddValidatorsFromAssemblyContaining<PageQueryValidator>();
        services.AddFluentValidationAutoValidation();
        services.AddTransient<FluentValidation.AspNetCore.IValidatorInterceptor, Lumora.Core.Api.Validation.ValidationResultCapture>();

        services.AddControllers()
          .AddApplicationPart(typeof(LumoraCoreServiceCollectionExtensions).Assembly)
          .ConfigureApiBehaviorOptions(options =>
          {
              options.InvalidModelStateResponseFactory = context =>
            {
                // The first rule with its own code names the error and its values; otherwise the generic code.
                var coded = Lumora.Core.Api.Validation.ValidationResultCapture.Failures(context.HttpContext)
                  .FirstOrDefault(failure => Lumora.Core.Application.Common.ValidationErrors.CodeOf(failure) is not null);
                var error = coded is null ? null : Lumora.Core.Application.Common.ValidationErrors.From([coded]);
                return new BadRequestObjectResult(new ErrorResponse(
                error?.Code ?? ErrorCode.VALIDATION_ERROR,
                error?.Message ?? "One or more validation errors occurred.",
                context.ModelState
                  .Where(entry => entry.Value?.Errors.Count > 0)
                  .ToDictionary(
                    entry => entry.Key,
                    entry => entry.Value!.Errors
                      .Select(failure => failure.ErrorMessage)
                      .ToArray()),
                error?.Values));
            };
          })
          .AddMvcOptions(options =>
          {
              options.SuppressImplicitRequiredAttributeForNonNullableReferenceTypes = true;
          })
          .AddJsonOptions(options =>
          {
              options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
          });

        return services;
    }

    private static void ValidateJwtKey(JwtOptions jwtOptions, IWebHostEnvironment environment)
    {
        if (string.IsNullOrWhiteSpace(jwtOptions.Issuer) ||
          string.IsNullOrWhiteSpace(jwtOptions.Audience) ||
          jwtOptions.ExpireMinutes <= 0 ||
          jwtOptions.RefreshTokenExpireDays <= 0)
        {
            throw new InvalidOperationException(
              "Jwt issuer, audience, and positive token lifetimes are required.");
        }

        if (!string.IsNullOrWhiteSpace(jwtOptions.Key) &&
            Encoding.UTF8.GetByteCount(jwtOptions.Key) >= 32)
        {
            return;
        }

        if (environment.IsDevelopment())
        {
            // The product's API project, named like its assembly (for example src/Lumora.Ads.Api).
            var project = $"src/{System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name ?? "<Product>.Api"}";
            var message = $"""
        Jwt:Key is missing or shorter than 32 bytes.

        Configure it for local development with:
        dotnet user-secrets init --project {project}
        dotnet user-secrets set "Jwt:Key" "$(openssl rand -base64 32)" --project {project}

        View user-secrets:
        dotnet user-secrets list --project {project}

        Remove user-secrets:
        dotnet user-secrets remove "Jwt:Key" --project {project}

        Clear user-secrets:
        dotnet user-secrets clear --project {project}

        Run the application with:
        dotnet run --project {project}
        """;

            var previousColor = Console.ForegroundColor;
            Console.ForegroundColor = ConsoleColor.Red;
            Console.Error.WriteLine(message);
            Console.ForegroundColor = previousColor;

            throw new InvalidOperationException(
              "Jwt:Key configuration is invalid. See the instructions above.");
        }

        throw new InvalidOperationException(
          "Jwt:Key must be configured as a secret with at least 32 bytes.");
    }

    /// <summary>
    /// Registers one authorization policy per permission code (the policy name is the code). Products
    /// call this for their own permissions, for example
    /// <c>services.AddLumoraPermissionPolicies(LanguagePermissions.All)</c>.
    /// </summary>
    public static IServiceCollection AddLumoraPermissionPolicies(
      this IServiceCollection services,
      IEnumerable<string> permissions)
    {
        var codes = permissions.ToArray();
        services.Configure<AuthorizationOptions>(options =>
        {
            foreach (var permission in codes)
            {
                AddPermissionPolicy(options, permission);
            }
        });

        return services;
    }

    private static void AddPermissionPolicy(
      AuthorizationOptions options,
      string permission)
    {
        options.AddPolicy(
          permission,
          policy => policy.RequireClaim(ClaimNames.Permission, permission));
    }

    private static void AddTenantPermissionPolicy(
      AuthorizationOptions options,
      string permission,
      params string[] additionalPermissions)
    {
        options.AddPolicy(
          permission,
          policy => policy.RequireAssertion(context =>
            context.User.HasClaim(ClaimNames.Permission, permission) ||
            additionalPermissions.Any(additionalPermission =>
                context.User.HasClaim(ClaimNames.Permission, additionalPermission))));
    }

    private static HealthCheckOptions CreateHealthCheckOptions(string tag)
    {
        return new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains(tag),
            ResponseWriter = WriteHealthResponseAsync
        };
    }

    private static Task WriteHealthResponseAsync(
      HttpContext context,
      HealthReport report)
    {
        context.Response.ContentType = "application/json";
        context.Response.StatusCode = report.Status == HealthStatus.Healthy
          ? StatusCodes.Status200OK
          : StatusCodes.Status503ServiceUnavailable;

        return context.Response.WriteAsJsonAsync(new
        {
            status = report.Status.ToString()
        });
    }
}
