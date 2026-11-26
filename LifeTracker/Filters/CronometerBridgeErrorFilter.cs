using System.Net;

namespace LifeTracker.Filters;

public static class CronometerBridgeErrorFilter
{
    public static async ValueTask<object?> Handle(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        try
        {
            return await next(ctx);
        }
        catch (HttpRequestException ex)
        {
            // The CronometerBridgeService throws HttpRequestException with the upstream bridge status in ex.StatusCode; surface 502/503 as-is.
            // A null status means the sidecar was unreachable (connection refused/timeout), which is 503 from the API's perspective.
            int statusCode = ex.StatusCode switch
            {
                (HttpStatusCode)502 => StatusCodes.Status502BadGateway,
                _ => StatusCodes.Status503ServiceUnavailable
            };
            return Results.Problem(
                title: "Cronometer Bridge Error",
                instance: $"{ctx.HttpContext.Request.Path}{ctx.HttpContext.Request.QueryString}",
                detail: ex.Message,
                statusCode: statusCode);
        }
    }
}
