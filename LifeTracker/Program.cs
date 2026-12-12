using System.Globalization;
using System.Text;
using System.Threading.RateLimiting;
using LifeTracker;
using LifeTracker.Configuration;
using LifeTracker.Endpoints;
using LifeTracker.Infrastructure;
using LifeTracker.Middleware;
using LifeTracker.Services;
using LifeTracker.Services.Background;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using Npgsql;
using Scalar.AspNetCore;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((context, config) =>
    config.ReadFrom.Configuration(context.Configuration).Enrich.FromLogContext());

// add JWT config
builder.Services.AddOptions<JwtOptions>().Bind(builder.Configuration.GetSection(JwtOptions.Section))
    .Validate(jwt => !string.IsNullOrWhiteSpace(jwt.Key), "JWT:Key missing").ValidateOnStart();

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(o =>
    {
        // another seperate JWT in here to avoid conflicting with tests
        var JWT = builder.Configuration.GetSection(JwtOptions.Section).Get<JwtOptions>()
                  ?? throw new InvalidOperationException("JWT section missing");

        o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateIssuerSigningKey = true,
            ValidateLifetime = true,
            ValidIssuer = JWT.Issuer,
            ValidAudience = JWT.Audience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JWT.Key))
        };
    });


// Set every route to auth JWT protected by default, .AllowAnonymous() on the unprotected exception routes
builder.Services.AddAuthorization(o =>
{
    o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
});

// Register bearer scheme and only show auth required on protected routes
builder.Services.AddOpenApi(options =>
{
    options.AddDocumentTransformer<BearerSecuritySchemeTransformer>();
    options.AddOperationTransformer<BearerOperationTransformer>();

    options.AddDocumentTransformer((document, context, cancellationToken) =>
    {
        // Set order of tag groups in Scalar/OpenAPI
        document.Tags = new List<OpenApiTag>
        {
            new() { Name = "Garmin" },
            new() { Name = "RoomClimate" },
            new() { Name = "Cronometer" },
            new() { Name = "Buienradar" },
            new() { Name = "ActivityWatch" },
            new() { Name = "Auth" }
        }.ToHashSet();

        return Task.CompletedTask;
    });
});

builder.Services.AddProblemDetails();
builder.Services.AddHealthChecks();

// Throttle password guesses on /api/auth/token per client IP
const string authTokenPolicy = "auth-token";
var authTokenPermitLimit = builder.Configuration.GetValue("RateLimiting:AuthToken:PermitLimit", 5);
var authTokenWindowSeconds = builder.Configuration.GetValue("RateLimiting:AuthToken:WindowSeconds", 60);
if (authTokenPermitLimit <= 0)
    throw new InvalidOperationException("RateLimiting:AuthToken:PermitLimit must be positive.");
if (authTokenWindowSeconds <= 0)
    throw new InvalidOperationException("RateLimiting:AuthToken:WindowSeconds must be positive.");
var authTokenWindow = TimeSpan.FromSeconds(authTokenWindowSeconds);


builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    // Without OnRejected, the middleware writes the 429 for you
    options.OnRejected = (context, _) =>
    {
        // Setting OnRejected takes over the rejected response, so set the status and mirror the retry hint
        context.HttpContext.Response.StatusCode = options.RejectionStatusCode;
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        // tells the client how many seconds to wait before retrying
            context.HttpContext.Response.Headers.RetryAfter = Math.Ceiling(retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);
        return ValueTask.CompletedTask;
    };

    // One fixed window bucket per IP, "unkown" when there's no address such as the test server 
    options.AddPolicy(authTokenPolicy, httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(httpContext.Connection.RemoteIpAddress?.ToString() 
        ?? "unknown", _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = authTokenPermitLimit,
            Window = authTokenWindow,
            QueueLimit = 0
        }));
});

builder.Services.AddHttpClient<BuienradarService>(client =>
    client.BaseAddress = builder.Configuration.GetRequiredUri("APIs:Buienradar"));
builder.Services.AddHostedService<BuienradarBackgroundService>();

builder.Services.Configure<ESP32Options>(builder.Configuration.GetSection(ESP32Options.Section));
builder.Services.AddHttpClient<ESP32Service>(client =>
    client.BaseAddress = builder.Configuration.GetRequiredUri("APIs:ESP32RoomClimate"));


builder.Services.Configure<ActivityWatchOptions>(
    builder.Configuration.GetSection(ActivityWatchOptions.SectionName));

builder.Services.AddHttpClient<ActivityWatchService>(client =>
    client.BaseAddress = builder.Configuration.GetRequiredUri("APIs:ActivityWatch:BaseUrl"));

builder.Services.Configure<GarminBridgeOptions>(builder.Configuration.GetSection(GarminBridgeOptions.Section));
builder.Services.AddHttpClient<GarminBridgeService>(client =>
{
    client.BaseAddress = builder.Configuration.GetRequiredUri("APIs:GarminConnect");

    // Per .NET -> Python bridge GET, not per sync: a range sync issues one call per endpoint per day and each gets its own window, so a stuck call fails at 45s instead of hanging for the 100s default
    client.Timeout = TimeSpan.FromSeconds(45);
    
    // set API key in header for python bridge auth
    var apiKey = builder.Configuration[$"{GarminBridgeOptions.Section}:ApiKey"];
    if (!string.IsNullOrWhiteSpace(apiKey))
        client.DefaultRequestHeaders.TryAddWithoutValidation("X-API-Key", apiKey);
});

builder.Services.AddOptions<ReceiptScanOptions>().Bind(builder.Configuration.GetSection(ReceiptScanOptions.Section))
    .Validate(l => l.HourlyLimit > 0 && l.DailyLimit > 0, "RateLimiting:ReceiptScan limits must be positive")
    .Validate(l => l.HourlyLimit <= l.DailyLimit, "RateLimiting:ReceiptScan:HourlyLimit must not exceed DailyLimit")
    .ValidateOnStart();
builder.Services.AddSingleton<ReceiptScanRateLimiter>();

builder.Services.AddOptions<GarminSyncOptions>().Bind(builder.Configuration.GetSection(GarminSyncOptions.Section))
    .Validate(g => g.DayDelayMilliseconds >= 0, "RateLimiting:GarminSync:DayDelayMilliseconds must not be negative")
    .Validate(g => g.MaxRangeDays >= 1, "RateLimiting:GarminSync:MaxRangeDays must be at least 1")
    .ValidateOnStart();

builder.Services.Configure<CronometerBridgeOptions>(builder.Configuration.GetSection(CronometerBridgeOptions.Section));
builder.Services.AddHttpClient<CronometerBridgeService>(client =>
{
    client.BaseAddress = builder.Configuration.GetRequiredUri("APIs:Cronometer");

    // same X-API-Key auth as the Garmin python bridge
    var cronometerKey = builder.Configuration[$"{CronometerBridgeOptions.Section}:ApiKey"];
    if (!string.IsNullOrWhiteSpace(cronometerKey))
        client.DefaultRequestHeaders.TryAddWithoutValidation("X-API-Key", cronometerKey);
});

// skip DB setup if in test environment due to conflicts 
if (!builder.Environment.IsEnvironment("Testing"))
{
    var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
                           ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");

    builder.Services.AddDbContext<AppDbContext>(options =>
        options.UseNpgsql(connectionString, sqlOptions =>
        {
            sqlOptions.CommandTimeout(30);
        }));
}

// Set global clock handler for consistent date and times across the board
builder.Services.Configure<TimeOptions>(builder.Configuration.GetSection(TimeOptions.Section));
builder.Services.AddSingleton(TimeProvider.System); // use OS clock, tests can swap this for their own fake one
builder.Services.AddSingleton<AppClock>();

//AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", false);

// Azure reverse proxy terminates TLS. Forwarded headers keep OpenAPI/Scalar on HTTPS, preventing mixed content block
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
});

var app = builder.Build();

app.UseForwardedHeaders();

// retrieve JWT options again post build so it respects test overrides
var JWT = app.Services.GetRequiredService<IOptions<JwtOptions>>().Value;

if (app.Environment.IsDevelopment())
{
    app.UseDeveloperExceptionPage();

    // The optional LAN listener is for ESP32 ingest, not the local development UI.
    // Prevents anything other than the ESP32's route from doing anything on 0.0.0.0 (really any LAN caller, not just the ESP. DeviceKeyFilter handles the auth)
    app.Use(async (ctx, next) =>
    {
        if (ctx.Connection.LocalIpAddress is { } localAddress && !System.Net.IPAddress.IsLoopback(localAddress) &&
            (!HttpMethods.IsPost(ctx.Request.Method) || !ctx.Request.Path.StartsWithSegments("/api/room-climate")))
        {
            ctx.Response.StatusCode = 404;
            return;
        }
        await next();
    });
}
else
{
    app.UseExceptionHandler();
    
    if (app.Environment.IsProduction()) 
        app.UseHttpsRedirection(); 
}

app.UseMiddleware<DateQueryMiddleware>();
app.UseMiddleware<RequestLoggingMiddleware>();

var webRoot = app.Environment.WebRootPath ?? Path.Combine(app.Environment.ContentRootPath, "wwwroot");
var spaIndex = Path.Combine(webRoot, "index.html");
var hasSPA = File.Exists(spaIndex);
app.Logger.LogInformation("SPA index.html {Status} at {Path}", hasSPA ? "found" : "MISSING", spaIndex);

app.UseDefaultFiles();
app.UseStaticFiles();

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();



var api = app.MapGroup("/api");
api.MapBuienradarEndpoints();
api.MapGarminEndpoints();
api.MapActivityWatchEndpoints();
api.MapRoomClimateEndpoints();
api.MapCronometerEndpoints();
api.MapEnvEndpoints();

app.MapHealthChecks("/health").AllowAnonymous();


if (app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Demo"))
{
    // Falls back to the Kestrel HTTP URL so the port is defined once in config
    var scalarBaseUrl = builder.Configuration["Scalar:BaseUrl"] ?? builder.Configuration["Kestrel:Endpoints:Http:Url"];

    app.MapOpenApi().AllowAnonymous();
    app.MapScalarApiReference(options =>
    {
        options.WithOpenApiRoutePattern("/openapi/v1.json");

        // Set Bearer options for OpenAPI to use JWT in Scalar UI
        options.AddPreferredSecuritySchemes("Bearer");
        options.AddHttpAuthentication("Bearer", auth =>
        {
            auth.Token = JwtTokenGenerator.Generate(JWT);
        });
    }).AllowAnonymous();

    app.Lifetime.ApplicationStarted.Register(() =>
    {
        var url = $"{(scalarBaseUrl ?? app.Urls.FirstOrDefault() ?? "(unknown)").TrimEnd('/')}/scalar";
        Console.WriteLine($"\nView and test all endpoints in Scalar UI: {url}\n");
    });
}


api.MapPost("/auth/token", (TokenRequest request) =>
{
    var password = JWT.Password;
    if (string.IsNullOrWhiteSpace(password) || string.IsNullOrEmpty(request.Password) ||
        !PasswordVerifier.Matches(request.Password, password))
        return Results.Unauthorized();

    var token = JwtTokenGenerator.Generate(JWT);
    return Results.Ok(new { token });
}).AllowAnonymous().RequireRateLimiting(authTokenPolicy)
.WithName("GenerateToken").WithSummary("Get JWT with demo/master password").WithTags("Auth");

app.Logger.LogInformation("--------------------------------------------------");
app.Logger.LogInformation("Starting LifeTracker API");
app.Logger.LogInformation("--------------------------------------------------\n");


// apply any pending migrations on startup and check if the database is ready
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

    if (db.Database.IsRelational()) // a check for more extensive integration tests later
    {
        var maxAttempts = builder.Configuration.GetValue("Migrations:MaxAttempts", 10);
        var retryInterval = builder.Configuration.GetValue("Migrations:RetryIntervalSeconds", 2);
        var retryDelay = TimeSpan.FromSeconds(retryInterval);

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                await db.Database.MigrateAsync();
                app.Logger.LogInformation("Database migrations are up to date");
                break;
            }
            catch (NpgsqlException ex) when (ex.IsTransient && attempt < maxAttempts)
            {
                app.Logger.LogWarning(ex, "Database migration failed (attempt {Attempt}/{MaxAttempts}). Retrying in {retryInterval}s.", attempt, maxAttempts, retryInterval);
                await Task.Delay(retryDelay);
            }
            catch (NpgsqlException ex)
            {
                app.Logger.LogError(ex, "Database migration failed (attempt {Attempt}/{MaxAttempts}). Startup will stop.", attempt, maxAttempts);
                throw;
            }
        }
    }

    if (app.Environment.IsEnvironment("Demo"))
        await DemoGarminSeeder.SeedIfEmptyAsync(db, app.Logger);
}

if (hasSPA)
    app.MapFallbackToFile("index.html").AllowAnonymous();
else
{
    app.Logger.LogWarning("SPA Frontend not setup/installed");
    app.MapGet("/", () => Results.Redirect("/scalar")).AllowAnonymous().ExcludeFromDescription();
}
// else if (app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Demo"))

app.Logger.LogInformation("--------------------------------------------------");
app.Logger.LogInformation("API Started");
app.Logger.LogInformation("--------------------------------------------------\n");

app.Run();

