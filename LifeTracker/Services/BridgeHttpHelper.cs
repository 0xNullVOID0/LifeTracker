using System.Net;
using System.Text.Json;

namespace LifeTracker.Services;

internal static class BridgeHttpHelper
{
    public static async Task EnsureSuccessOrNoContentAsync(HttpResponseMessage response, string bridgeName, CancellationToken cancellationToken = default)
    {
        if (response.StatusCode is HttpStatusCode.NoContent || response.IsSuccessStatusCode)
            return;

        string body = response.Content is not null ? await response.Content.ReadAsStringAsync(cancellationToken) : "";
        string? detail = TryReadFastApiDetail(body);
        string message = !string.IsNullOrWhiteSpace(detail) ? detail : response.ReasonPhrase ?? "";

        throw new HttpRequestException($"{bridgeName} bridge returned {(int)response.StatusCode}: {message}", null, response.StatusCode);
    }

    private static string? TryReadFastApiDetail(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.TryGetProperty("detail", out var detail) 
                && detail.ValueKind == JsonValueKind.String ? detail.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
