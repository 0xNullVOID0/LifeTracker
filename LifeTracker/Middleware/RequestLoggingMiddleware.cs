using System.Diagnostics;
using System.Text;

namespace LifeTracker.Middleware;

public class RequestLoggingMiddleware
{
    // Serilog routes this category to the console only, so the full body block in the "[API] ..." record stays out of the debug console and lands only in requests-*.txt.
    public const string ConsoleLoggerCategory = "LifeTracker.Middleware.RequestLoggingMiddleware.Console";

    private readonly RequestDelegate _next;
    private readonly ILogger<RequestLoggingMiddleware> _logger;
    private readonly ILogger _consoleLogger;
    private readonly int _maxBodyChars;
    private readonly int _maxConsoleChars;
    private readonly bool _logAssistantContent;

    public RequestLoggingMiddleware(RequestDelegate next, ILogger<RequestLoggingMiddleware> logger,
        ILoggerFactory loggerFactory, IConfiguration? configuration = null)
    {
        _next = next;
        _logger = logger;
        _consoleLogger = loggerFactory.CreateLogger(ConsoleLoggerCategory);

        // logs the whole request body
        _maxBodyChars = configuration is not null && int.TryParse(configuration["RequestLogging:MaxBodyChars"], out var max) && max > 0 ? max : int.MaxValue;
        _maxConsoleChars = configuration is not null && int.TryParse(configuration["RequestLogging:MaxConsoleChars"], out var consoleMax) && consoleMax > 0 ? consoleMax : 200;
        
        // Assistant traffic is redacted unless content logging is enabled (default on, see AssistantLoggingOptions)
        _logAssistantContent = configuration is null || !bool.TryParse(configuration["AssistantLogging:LogContent"], out var logContent) || logContent;
    }

    private bool RedactsAssistant => !_logAssistantContent;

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

        // Assistant answers and exports contain private telemetry 
        // When content logging is disabled, log metadata only without buffering
        // Static files and the SPA index also must not be held in memory or logged
        if (RedactsAssistant && IsAssistant(context) || !context.Request.Path.StartsWithSegments("/api"))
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
        var query = RedactsAssistant && IsAssistant(context) ? "" : request.QueryString.HasValue ? request.QueryString.Value : "";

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

        // Console gets only the summary line, capped at RequestLogging:MaxConsoleChars
        _consoleLogger.Log(level, "{RequestSummary}",
            BuildConsoleLine(request.Method, request.Path.Value ?? "", query, status, elapsedMs));
    }

    private string BuildConsoleLine(string method, string path, string query, int status, long elapsedMs)
    {
        var head = $"[API] {method} ";
        var tail = $" - {status} in {elapsedMs}ms";
        var middle = path + query;

        // Trim the path/query first so status and timing always survive the cap
        var budget = Math.Max(0, _maxConsoleChars - head.Length - tail.Length - 1);
        if (middle.Length > budget)
            middle = string.Concat(middle.AsSpan(0, budget), "…");

        return head + middle + tail;
    }

    private string ReadResponseBody(HttpContext context, MemoryStream? buffer)
    {
        // Never write auth tokens to the logs; Assistant payloads are redacted only when content logging is disabled.
        if (RedactsAssistant && IsAssistant(context) || context.Request.Path.StartsWithSegments("/api/auth"))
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

    private static bool IsAssistant(HttpContext context) => context.Request.Path.StartsWithSegments("/api/assistant");
}
