namespace LifeTracker.Filters;

public static class GarminBridgeErrorFilter
{
    public static async ValueTask<object?> Handle(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        try
        {
            return await next(ctx);
        }
        catch (HttpRequestException ex)
        {
            return Results.Problem(
                title: "Garmin Connect Bridge Error",
                instance: $"{ctx.HttpContext.Request.Path}{ctx.HttpContext.Request.QueryString}",
                detail: ex.Message,
                statusCode: StatusCodes.Status500InternalServerError);
        }
        catch (TaskCanceledException)
        {
            // HttpClient timeout, not a client disconnect (that path is handled per endpoint as 499)
            return Results.Problem(
                title: "Garmin Connect Bridge Timeout",
                instance: $"{ctx.HttpContext.Request.Path}{ctx.HttpContext.Request.QueryString}",
                detail: "The Garmin Connect Bridge did not respond in time.",
                statusCode: StatusCodes.Status504GatewayTimeout);
        }
    }
}
