using System.Globalization;
using LifeTracker.DTOs.Cronometer;
using LifeTracker.Filters;
using LifeTracker.Services;

namespace LifeTracker.Endpoints;

public static class CronometerEndpoints
{
    public static IEndpointRouteBuilder MapCronometerEndpoints(this IEndpointRouteBuilder routes)
    {
        // Error filter turns the bridge's HttpRequestException into a 502/503 ProblemDetails response
        var group = routes.MapGroup("/cronometer").WithTags("Cronometer").AddEndpointFilter(CronometerBridgeErrorFilter.Handle);

        // One call runs the whole pipeline on the bridge: photo -> receipt scan -> per-item candidate foods -> per-100 g nutrient profiles.
        group.MapPost("/receipts/scan/nutrition", async (IFormFile photo, CronometerBridgeService service, ReceiptScanRateLimiter limiter, HttpContext context) =>
        {
            if (photo is null || photo.Length == 0)
                return Results.Problem(title: "Photo Required",
                    detail: "Upload a receipt photo as the 'photo' multipart form field.",
                    statusCode: StatusCodes.Status400BadRequest);

            var retryAfter = limiter.TryAcquire();
            if (retryAfter > TimeSpan.Zero)
            {
                context.Response.Headers.RetryAfter = Math.Ceiling(retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);
                return Results.Problem(title: "Receipt scan limit reached", statusCode: StatusCodes.Status429TooManyRequests);
            }

            using var stream = photo.OpenReadStream();
            var response = await service.ScanReceiptNutrition(stream, photo.FileName, photo.ContentType,
                context.RequestAborted);
            return Results.Ok(response);
        })
            .WithName("ScanReceiptNutrition")
            .WithSummary("Scan a receipt photo into foods with per-100 g nutrient profiles")
            .WithDescription("Forwards the photo to the Cronometer bridge; returns the scanned receipt, per-item candidate foods and their 100 g nutrient profiles in one payload.")
            .DisableAntiforgery() // JWT-protected API: form-bound POSTs auto-carry anti-forgery metadata, which this app does not run (no UseAntiforgery), so opt this route out.
            .Produces<EnrichedReceiptResponseDTO>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return routes;
    }
}
