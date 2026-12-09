using Microsoft.Extensions.Hosting;

namespace LifeTracker.Endpoints;

public static class EnvEndpoints
{
    public static IEndpointRouteBuilder MapEnvEndpoints(this IEndpointRouteBuilder routes)
    {
        // Lets the SPA which environment its running on and enable/disable actions or other changes depending on local/staging/production
        // Such as no live Garmin syncing allowed in demo production environment
        routes.MapGet("/env", (IHostEnvironment env) =>
                Results.Ok(new { environment = env.EnvironmentName, demo = env.IsEnvironment("Demo") }))
            .WithName("GetEnvironment").WithTags("Env")
            .WithSummary("Get runtime environment flags")
            .WithDescription("Returns the ASP.NET environment name and whether the API runs in Demo mode.")
            .AllowAnonymous();

        return routes;
    }
}
