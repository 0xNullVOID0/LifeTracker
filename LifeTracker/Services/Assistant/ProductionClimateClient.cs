using System.Globalization;
using System.Text.Json;

namespace LifeTracker.Services.Assistant;

public sealed class ProductionClimateClient(HttpClient http, IConfiguration configuration, ILogger<ProductionClimateClient> logger)
{
    internal const string Path = "/api/assistant/climate-summaries";
    internal const string KeyHeader = "X-Assistant-Climate-Key";
    internal const string BaseUrlSetting = "AssistantClimate:ProductionBaseUrl";
    internal const string KeySetting = "AssistantClimate:ProductionApiKey";

    internal bool Enabled => !string.IsNullOrWhiteSpace(configuration[BaseUrlSetting]);

    internal async Task<ClimateSummaries?> ReadAsync(DateOnly start, DateOnly end, CancellationToken cancellationToken)
    {
        var key = configuration[KeySetting];
        if (string.IsNullOrWhiteSpace(key) || !Uri.TryCreate(configuration[BaseUrlSetting], UriKind.Absolute, out var origin) ||
            origin.Scheme != Uri.UriSchemeHttps || origin.UserInfo.Length != 0)
        {
            logger.LogWarning("Production assistant climate reads require an HTTPS origin and an API key.");
            return null;
        }

        var path = string.Create(CultureInfo.InvariantCulture, $"{Path}?startDay={start:yyyy-MM-dd}&endDay={end:yyyy-MM-dd}");
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(origin, path));
        request.Headers.Add(KeyHeader, key);

        try
        {
            using var response = await http.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();

            var summaries = await response.Content.ReadFromJsonAsync<ClimateSummaries>(cancellationToken);
            
            if (summaries?.Climates is null || summaries.Weathers is null ||
                summaries.Climates.Any(row => row.Key < start || row.Key > end || row.Value is null) ||
                summaries.Weathers.Any(row => row.Key < start || row.Key > end || row.Value is null))
                throw new JsonException("Invalid climate summary response.");
            return summaries;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException ||
                                   ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Production assistant climate summaries are unavailable ({Failure}).", ex.GetType().Name);
            return null;
        }
    }
}

internal sealed record ClimateSummaries(Dictionary<DateOnly, DailySummaryService.ClimateDayStats> Climates,
    Dictionary<DateOnly, DailySummaryService.WeatherDayStats> Weathers);
