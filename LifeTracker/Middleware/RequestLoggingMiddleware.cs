using System.Diagnostics;
using System.Text;

namespace LifeTracker.Middleware;

public class RequestLoggingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<RequestLoggingMiddleware> _logger;
    private readonly int _maxBodyChars;

    public RequestLoggingMiddleware(RequestDelegate next, ILogger<RequestLoggingMiddleware> logger,
        IConfiguration? configuration = null)
    {
        _next = next;
        _logger = logger;

        // logs the whole request body
        _maxBodyChars = configuration is not null && int.TryParse(configuration["RequestLogging:MaxBodyChars"], out var max) && max > 0 ? max : int.MaxValue;
    }

    // Add logging to every request and the response data sent back
    public async Task InvokeAsync(HttpContext context)
    {
        var sw = Stopwatch.StartNew();

        // Health probes poll frequently and carry no useful payload; keep them out of the request log
        if (context.Request.Path == "/health")
        {
            await _next(context);
            return;
        }

        // Only buffer API responses; static files and the SPA index must not be held in memory or logged
        if (!context.Request.Path.StartsWithSegments("/api"))
        {
            await _next(context);
            sw.Stop();
            LogRequest(context, null, sw.ElapsedMilliseconds);
            return;
        }

        var originalBody = context.Response.Body;
        await using var buffer = new MemoryStream();
        context.Response.Body = buffer;

        try
        {
            await _next(context);
        }
        finally
        {
            sw.Stop();

            // Nothing has reached the client yet because writes went to the buffer; flush it through
            buffer.Position = 0;
            await buffer.CopyToAsync(originalBody);
            context.Response.Body = originalBody;

            LogRequest(context, buffer, sw.ElapsedMilliseconds);
        }
    }

    private void LogRequest(HttpContext context, MemoryStream? buffer, long elapsedMs)
    {
        var request = context.Request;
        var query = request.QueryString.HasValue ? request.QueryString.Value : "";

        // Set log level based on status code
        var status = context.Response.StatusCode;
        var level = status >= 500 ? LogLevel.Error
                  : status >= 400 ? LogLevel.Warning
                  : LogLevel.Information;

        _logger.Log(level,
            "[API] {Method} {Path}{Query} - {StatusCode} in {ElapsedMs}ms body={ResponseBody}",
            request.Method,
            request.Path.Value,
            query,
            status,
            elapsedMs,
            ReadResponseBody(context, buffer));
    }

    private string ReadResponseBody(HttpContext context, MemoryStream? buffer)
    {
        // Never write auth tokens to the logs
        if (context.Request.Path.StartsWithSegments("/api/auth"))
            return "<redacted>";

        if (buffer is null)
            return "<not captured>";

        if (buffer.Length == 0)
            return "<empty>";

        var contentType = context.Response.ContentType ?? "";
        if (!contentType.Contains("json", StringComparison.OrdinalIgnoreCase) &&
            !contentType.StartsWith("text/", StringComparison.OrdinalIgnoreCase))
            return $"<{buffer.Length} bytes of {contentType}>";

        string text = Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        return text.Length <= _maxBodyChars ? text : string.Concat(text.AsSpan(0, _maxBodyChars), "…");
    }
}
