using LifeTracker.Configuration;
using LifeTracker.Infrastructure;
using Microsoft.Extensions.Options;

namespace LifeTracker.Filters;

public static class DeviceKeyFilter
{
    public static async ValueTask<object?> Require(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        var opts = ctx.HttpContext.RequestServices.GetRequiredService<IOptions<ESP32Options>>().Value;

        if (string.IsNullOrWhiteSpace(opts.APIkey) || string.IsNullOrWhiteSpace(opts.DeviceID))
            return Results.Json(new { error = "ESP32 ingest is not configured" },
                statusCode: StatusCodes.Status503ServiceUnavailable);

        var deviceID = ctx.HttpContext.Request.Headers["X-Device-ID"].ToString();
        var apiKey = ctx.HttpContext.Request.Headers["X-API-Key"].ToString();

        var idOk = PasswordVerifier.Matches(deviceID, opts.DeviceID);
        var keyOk = PasswordVerifier.Matches(apiKey, opts.APIkey);

        if (!idOk || !keyOk)
            return Results.Json(new { error = "Invalid device credentials" },
                statusCode: StatusCodes.Status401Unauthorized);

        return await next(ctx);
    }
}
