using LifeTracker.Configuration;
using LifeTracker.Endpoints;
using LifeTracker.Infrastructure;
using LifeTracker.Middleware;
using LifeTracker.Services;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using Scalar.AspNetCore;

namespace LifeTracker.Extensions;

public static class WebApplicationExtensions
{
    public static WebApplication UseLifeTrackerPipeline(this WebApplication app)
    {
        app.UseForwardedHeaders();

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

        app.UseDefaultFiles();
        app.UseStaticFiles();

        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();

        return app;
    }

    public static WebApplication MapLifeTrackerEndpoints(this WebApplication app, IConfiguration configuration)
    {
        // retrieve JWT options again post build so it respects test overrides
        var jwt = app.Services.GetRequiredService<IOptions<JwtOptions>>().Value;

        var api = app.MapGroup("/api");
        api.MapBuienradarEndpoints();
        api.MapGarminEndpoints();
        api.MapActivityWatchEndpoints();
        api.MapRoomClimateEndpoints();
        api.MapCronometerEndpoints();
        api.MapEnvEndpoints();
        api.MapAssistantEndpoints();

        app.MapHealthChecks("/health").AllowAnonymous();
        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();

        if (app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Demo"))
        {
            // Falls back to the Kestrel HTTP URL so the port is defined once in config
            var scalarBaseUrl = configuration["Scalar:BaseUrl"] ?? configuration["Kestrel:Endpoints:Http:Url"];

            app.MapOpenApi().AllowAnonymous();
            app.MapScalarApiReference(options =>
            {
                options.WithOpenApiRoutePattern("/openapi/v1.json");
                
                // Set Bearer options for OpenAPI to use JWT in Scalar UI
                options.AddPreferredSecuritySchemes("Bearer");
                options.AddHttpAuthentication("Bearer", auth =>
                {
                    auth.Token = JwtTokenGenerator.Generate(jwt);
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
            var password = jwt.Password;
            if (string.IsNullOrWhiteSpace(password) || string.IsNullOrEmpty(request.Password) ||
                !PasswordVerifier.Matches(request.Password, password))
                return Results.Unauthorized();

            var token = JwtTokenGenerator.Generate(jwt);
            return Results.Ok(new { token });
        }).AllowAnonymous().RequireRateLimiting(ServiceCollectionExtensions.AuthTokenPolicy)
        .WithName("GenerateToken").WithSummary("Get JWT with demo/master password").WithTags("Auth");

        var webRoot = app.Environment.WebRootPath ?? Path.Combine(app.Environment.ContentRootPath, "wwwroot");
        var spaIndex = Path.Combine(webRoot, "index.html");
        var hasSPA = File.Exists(spaIndex);
        app.Logger.LogInformation("SPA index.html {Status} at {Path}", hasSPA ? "found" : "MISSING", spaIndex);

        if (hasSPA)
            app.MapFallbackToFile("index.html").AllowAnonymous();
        else
        {
            app.Logger.LogWarning("SPA Frontend not setup/installed");
            app.MapGet("/", () => Results.Redirect("/scalar")).AllowAnonymous().ExcludeFromDescription();
        }

        return app;
    }

    // Apply any pending migrations on startup and check if the database is ready
    public static async Task MigrateAndSeedAsync(this WebApplication app, IConfiguration configuration)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        if (db.Database.IsRelational())
        {
            var maxAttempts = configuration.GetValue("Migrations:MaxAttempts", 10);
            var retryInterval = configuration.GetValue("Migrations:RetryIntervalSeconds", 2);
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
                    app.Logger.LogWarning(ex, "Database migration failed (attempt {Attempt}/{MaxAttempts}). Retrying in {RetryInterval}s.", attempt, maxAttempts, retryInterval);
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
            await DemoGarminSeeder.SeedIfEmptyAsync(db, app.Logger, scope.ServiceProvider.GetRequiredService<AppClock>());
    }
}
