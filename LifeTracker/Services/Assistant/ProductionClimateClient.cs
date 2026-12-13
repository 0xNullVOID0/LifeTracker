using System.Globalization;
using System.Text.Json;

namespace LifeTracker.Services.Assistant;

public sealed class ProductionClimateClient(HttpClient http, IConfiguration configuration, ILogger<ProductionClimateClient> logger)
{
    internal const string Path = "/api/assistant/climate-summaries";
    internal const string DatesPath = Path + "/oldest-date";
    internal const string KeyHeader = "X-Assistant-Climate-Key";
    internal const string BaseUrlSetting = "AssistantClimate:ProductionBaseUrl";
    internal const string KeySetting = "AssistantClimate:ProductionApiKey";

    internal bool Enabled => !string.IsNullOrWhiteSpace(configuration[BaseUrlSetting]);

    internal async Task<ClimateSummaries?> ReadAsync(DateOnly start, DateOnly end, CancellationToken cancellationToken)
    {
        var path = string.Create(CultureInfo.InvariantCulture, $"{Path}?startDay={start:yyyy-MM-dd}&endDay={end:yyyy-MM-dd}");
        return await ReadAsync<ClimateSummaries>(path, cancellationToken, summaries => summaries.Climates is not null &&
            summaries.Weathers is not null && summaries.Climates.All(row => row.Key >= start && row.Key <= end && row.Value is not null) &&
            summaries.Weathers.All(row => row.Key >= start && row.Key <= end && row.Value is not null));
    }

    internal Task<ClimateHistoryDate?> ReadOldestDateAsync(CancellationToken cancellationToken) =>
        ReadAsync<ClimateHistoryDate>(DatesPath, cancellationToken);

    private async Task<T?> ReadAsync<T>(string path, CancellationToken cancellationToken, Func<T, bool>? validate = null) where T : class
    {
        var key = configuration[KeySetting];
        if (string.IsNullOrWhiteSpace(key) || !Uri.TryCreate(configuration[BaseUrlSetting], UriKind.Absolute, out var origin) ||
            origin.Scheme != Uri.UriSchemeHttps || origin.UserInfo.Length != 0)
        {
            logger.LogWarning("Production assistant climate reads require an HTTPS origin and an API key.");
            return null;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(origin, path));
        request.Headers.Add(KeyHeader, key);

        try
        {
            using var response = await http.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();

            var data = await response.Content.ReadFromJsonAsync<T>(cancellationToken);
            if (data is null || validate?.Invoke(data) == false)
                throw new JsonException("Invalid climate response.");
            return data;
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
internal sealed record ClimateHistoryDate(DateOnly? OldestDate);
