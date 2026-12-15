using System.Globalization;
using System.Text;
using System.Threading.RateLimiting;
using LifeTracker.Configuration;
using LifeTracker.Infrastructure;
using LifeTracker.Services;
using LifeTracker.Services.Assistant;
using LifeTracker.Services.Background;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;

namespace LifeTracker.Extensions;

public static class ServiceCollectionExtensions
{
    public const string AuthTokenPolicy = "auth-token";
    public const string AssistantPolicy = "assistant-ask";
    public const string ClimateExportPolicy = "assistant-climate-export";

    public static IServiceCollection AddLifeTrackerAuth(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<JwtOptions>().Bind(configuration.GetSection(JwtOptions.Section)).Validate(jwt => !string.IsNullOrWhiteSpace(jwt.Key),
            "JWT:Key missing. Copy appsettings.Development.example.json to appsettings.Development.json or set JWT:Key via user-secrets/environment variables.")
            .ValidateOnStart();

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(o =>
            {
                // Read directly during registration to avoid conflicting with test overrides
                var jwt = configuration.GetSection(JwtOptions.Section).Get<JwtOptions>() 
                    ?? throw new InvalidOperationException("JWT section missing");

                o.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateIssuerSigningKey = true,
                    ValidateLifetime = true,
                    ValidIssuer = jwt.Issuer,
                    ValidAudience = jwt.Audience,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Key))
                };
            });

        // Set every route to auth JWT protected by default, use .AllowAnonymous() for public exceptions
        services.AddAuthorization(o =>
        {
            o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
        });

        // Throttle password guesses on /api/auth/token per client IP
        var authTokenPermitLimit = configuration.GetValue("RateLimiting:AuthToken:PermitLimit", 5);
        var authTokenWindowSeconds = configuration.GetValue("RateLimiting:AuthToken:WindowSeconds", 60);

        if (authTokenPermitLimit <= 0)
            throw new InvalidOperationException("RateLimiting:AuthToken:PermitLimit must be positive.");

        if (authTokenWindowSeconds <= 0)
            throw new InvalidOperationException("RateLimiting:AuthToken:WindowSeconds must be positive.");

        var authTokenWindow = TimeSpan.FromSeconds(authTokenWindowSeconds);

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            // without OnRejected, the middleware writes the 429 for you
            options.OnRejected = (context, _) =>
            {
                // setting OnRejected takes over the rejected response, so set the status and mirror the retry hint
                context.HttpContext.Response.StatusCode = options.RejectionStatusCode;
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                    // tells the client how many seconds to wait before retrying
                    context.HttpContext.Response.Headers.RetryAfter = Math.Ceiling(retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);
                return ValueTask.CompletedTask;
            };

            // One fixed window bucket per IP, "unknown" when there's no address such as the test server
            options.AddPolicy(AuthTokenPolicy, httpContext =>
                RateLimitPartition.GetFixedWindowLimiter(httpContext.Connection.RemoteIpAddress?.ToString()
                ?? "unknown", _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = authTokenPermitLimit,
                    Window = authTokenWindow,
                    QueueLimit = 0
                }));

            options.AddPolicy(AssistantPolicy, httpContext =>
                RateLimitPartition.GetFixedWindowLimiter(httpContext.Connection.RemoteIpAddress?.ToString()
                ?? "unknown", _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 5,
                    Window = TimeSpan.FromHours(1),
                    QueueLimit = 0
                })); // TODO add to config

            options.AddPolicy(ClimateExportPolicy, httpContext =>
                RateLimitPartition.GetFixedWindowLimiter(httpContext.Connection.RemoteIpAddress?.ToString()
                ?? "unknown", _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 10,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0
                }));
        });

        return services;
    }

    public static IServiceCollection AddLifeTrackerServices(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        services.AddOpenApi(options =>
        {
            // Register bearer scheme and only show auth required on protected routes
            options.AddDocumentTransformer<BearerSecuritySchemeTransformer>();
            options.AddOperationTransformer<BearerOperationTransformer>();

            options.AddDocumentTransformer((document, _, _) =>
            {
                // set order of tag groups in Scalar/OpenAPI
                document.Tags = new List<OpenApiTag>
                {
                    new() { Name = "Garmin" },
                    new() { Name = "RoomClimate" },
                    new() { Name = "Cronometer" },
                    new() { Name = "Buienradar" },
                    new() { Name = "ActivityWatch" },
                    new() { Name = "Assistant" },
                    new() { Name = "Auth" }
                }.ToHashSet();

                return Task.CompletedTask;
            });
        });

        services.AddProblemDetails();
        services.AddHealthChecks().AddCheck<DbHealthCheck>("database");

        services.AddOptions<BuienradarOptions>().Bind(configuration.GetSection(BuienradarOptions.Section))
            .Validate(options => options.StationId >= 0, "Buienradar:StationId can't be negative").ValidateOnStart();
        services.AddHttpClient<BuienradarService>(client =>
            client.BaseAddress = configuration.GetRequiredUri("APIs:Buienradar"));
        services.AddHostedService<BuienradarBackgroundService>();

        services.Configure<ESP32Options>(configuration.GetSection(ESP32Options.Section));
        services.AddScoped<ESP32Service>();

        services.Configure<ActivityWatchOptions>(configuration.GetSection(ActivityWatchOptions.SectionName));
        services.AddHttpClient<ActivityWatchService>(client =>
            client.BaseAddress = configuration.GetRequiredUri("APIs:ActivityWatch:BaseUrl"));

        services.Configure<GarminBridgeOptions>(configuration.GetSection(GarminBridgeOptions.Section));
        services.AddHttpClient<GarminBridgeService>(client =>
        {
            client.BaseAddress = configuration.GetRequiredUri("APIs:GarminConnect");

            // Per .NET -> Python bridge GET, not per sync: a range sync issues one call per endpoint per day with many python bridge GETs
            client.Timeout = TimeSpan.FromSeconds(45);

            // set API key in header for python bridge auth
            var apiKey = configuration[$"{GarminBridgeOptions.Section}:ApiKey"];
            if (!string.IsNullOrWhiteSpace(apiKey))
                client.DefaultRequestHeaders.TryAddWithoutValidation("X-API-Key", apiKey);
        });

        services.AddOptions<ReceiptScanOptions>().Bind(configuration.GetSection(ReceiptScanOptions.Section))
            .Validate(l => l.HourlyLimit > 0 && l.DailyLimit > 0, "RateLimiting:ReceiptScan limits must be positive")
            .Validate(l => l.HourlyLimit <= l.DailyLimit, "RateLimiting:ReceiptScan:HourlyLimit must not exceed DailyLimit")
            .ValidateOnStart();
        services.AddSingleton<ReceiptScanRateLimiter>();

        services.AddOptions<GarminSyncOptions>().Bind(configuration.GetSection(GarminSyncOptions.Section))
            .Validate(g => g.DayDelayMilliseconds >= 0, "RateLimiting:GarminSync:DayDelayMilliseconds must not be negative")
            .Validate(g => g.MaxRangeDays >= 1, "RateLimiting:GarminSync:MaxRangeDays must be at least 1")
            .Validate(g => g.BackfillCooldownSeconds > 0, "RateLimiting:GarminSync:BackfillCooldownSeconds must be positive")
            .ValidateOnStart();
        services.AddSingleton<GarminBackfillService>();
        services.AddHostedService(services => services.GetRequiredService<GarminBackfillService>());

        services.Configure<CronometerBridgeOptions>(configuration.GetSection(CronometerBridgeOptions.Section));
        services.Configure<AssistantLoggingOptions>(configuration.GetSection(AssistantLoggingOptions.Section));
        services.AddOptions<OpenRouterOptions>()
            .Bind(configuration.GetSection(OpenRouterOptions.Section))
            .PostConfigure(opts =>
            {
                // Reuse the OPENROUTER_API_KEY env var already configured for the Python Cronometer bridge in Azure/Compose
                if (string.IsNullOrWhiteSpace(opts.ApiKey))
                    opts.ApiKey = configuration["OPENROUTER_API_KEY"] ?? "";
            });

        services.AddScoped<DailySummaryService>();
        services.AddHttpClient<ProductionClimateClient>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(10);
            client.MaxResponseContentBufferSize = 512 * 1024;
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
        .RedactLoggedHeaders([ProductionClimateClient.KeyHeader]);

        services.AddHttpClient<OpenRouterChatService>(client =>
        {
            client.BaseAddress = new Uri("https://openrouter.ai/api/v1/");
            client.Timeout = TimeSpan.FromSeconds(30);
        });
        services.AddHttpClient<CronometerBridgeService>(client =>
        {
            client.BaseAddress = configuration.GetRequiredUri("APIs:Cronometer");

            // same X-API-Key auth as the Garmin python bridge
            var cronometerKey = configuration[$"{CronometerBridgeOptions.Section}:ApiKey"];
            if (!string.IsNullOrWhiteSpace(cronometerKey))
                client.DefaultRequestHeaders.TryAddWithoutValidation("X-API-Key", cronometerKey);
        });

        // Skip DB setup in test environment due to conflicts
        if (!environment.IsEnvironment("Testing"))
        {
            var connectionString = configuration.GetConnectionString("DefaultConnection")
                                   ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");

            services.AddDbContext<AppDbContext>(options =>
                options.UseNpgsql(connectionString, sqlOptions =>
                {
                    sqlOptions.CommandTimeout(30);
                }));
        }

        // Global clock handler for consistent dates/times across the app
        services.Configure<TimeOptions>(configuration.GetSection(TimeOptions.Section));
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<AppClock>();

        // Azure reverse proxy terminates TLS. Forwarded headers keep OpenAPI/Scalar on HTTPS.
        services.Configure<ForwardedHeadersOptions>(o =>
        {
            o.ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor | Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto;
            o.KnownIPNetworks.Clear();
            o.KnownProxies.Clear();
        });

        return services;
    }
}
