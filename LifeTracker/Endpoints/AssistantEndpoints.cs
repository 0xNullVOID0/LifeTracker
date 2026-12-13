using LifeTracker.Extensions;
using LifeTracker.Infrastructure;
using LifeTracker.Services.Assistant;

namespace LifeTracker.Endpoints;

public static class AssistantEndpoints
{
    // TODO add to config 
    private const int MaxQuestionLength = 500;
    private const int DefaultWindowDays = 30;
    private const int MaxWindowDays = 180;

    public static IEndpointRouteBuilder MapAssistantEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/assistant").WithTags("Assistant").AddEndpointFilter(DisableInDemo);

        group.MapPost("/ask", async (AssistantAskRequest request, DailySummaryService summaryService, 
            OpenRouterChatService chatService, AppClock clock, CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(request.Question))
                return Results.Problem(title: "Question Required", detail: "Provide a non-empty question.", statusCode: StatusCodes.Status400BadRequest);

            if (request.Question.Trim().Length > MaxQuestionLength)
                return Results.Problem(title: "Question Too Long", detail: $"Question must be at most {MaxQuestionLength} characters.", statusCode: StatusCodes.Status400BadRequest);

            var today = clock.Today();
            var rangeEnd = request.End ?? today;
            var rangeStart = request.Start ?? rangeEnd.AddDays(-(DefaultWindowDays - 1));

            if (rangeEnd < rangeStart)
                return Results.Problem(title: "Invalid Date Range", detail: $"End date ({rangeEnd:yyyy-MM-dd}) must not be before start date ({rangeStart:yyyy-MM-dd}).", statusCode: StatusCodes.Status400BadRequest);

            if (rangeEnd > today)
                return Results.Problem(title: "Invalid Date Range", detail: $"Cannot query future dates beyond today ({today:yyyy-MM-dd}).", statusCode: StatusCodes.Status400BadRequest);

            if (rangeEnd.DayNumber - rangeStart.DayNumber + 1 > MaxWindowDays)
                return Results.Problem(title: "Date Range Too Large", detail: $"Queries are limited to {MaxWindowDays} days at a time.", statusCode: StatusCodes.Status400BadRequest);

            var context = await summaryService.GetContextAsync(rangeStart, rangeEnd, cancellationToken);

            try
            {
                var result = await chatService.AskAsync(request.Question, context, cancellationToken);
                return Results.Ok(new AssistantAskResponse(
                    result.Answer,
                    result.Citations,
                    new AssistantDateRange(rangeStart, rangeEnd),
                    context.Days.Count));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return Results.StatusCode(499);
            }
            catch (TaskCanceledException)
            {
                return Results.Problem(title: "OpenRouter Timeout", detail: "The AI assistant timed out.", statusCode: StatusCodes.Status504GatewayTimeout);
            }
            catch (InvalidOperationException ex)
            {
                return Results.Problem(title: "Assistant Not Configured", detail: ex.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
            }
            catch (HttpRequestException ex)
            {
                return Results.Problem(title: "OpenRouter Error", detail: ex.Message, statusCode: StatusCodes.Status502BadGateway);
            }
        }).RequireRateLimiting(ServiceCollectionExtensions.AssistantPolicy)
        .WithName("AskAssistant").WithSummary("Ask a question about your Garmin, RoomClimate, and Buienradar history")
        .WithDescription("Computes exact range rollups and daily summaries for the requested date window (default last 30 days) and queries OpenRouter with grounded context.")
        .Produces<AssistantAskResponse>(StatusCodes.Status200OK).ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status429TooManyRequests)
        .ProducesProblem(StatusCodes.Status502BadGateway).ProducesProblem(StatusCodes.Status503ServiceUnavailable)
        .ProducesProblem(StatusCodes.Status504GatewayTimeout);

        return routes;
    }

    private static async ValueTask<object?> DisableInDemo(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        var env = ctx.HttpContext.RequestServices.GetRequiredService<IHostEnvironment>();
        if (env.IsEnvironment("Demo"))
            return Results.Json(new { error = "Assistant is disabled in Demo" }, statusCode: StatusCodes.Status503ServiceUnavailable);

        return await next(ctx);
    }

    public sealed record AssistantAskRequest(string Question, DateOnly? Start = null, DateOnly? End = null);
    public sealed record AssistantDateRange(DateOnly Start, DateOnly End);
    public sealed record AssistantAskResponse(string Answer, IReadOnlyList<string> Citations, 
        AssistantDateRange RangeUsed, int DaysIncluded);
}
