using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using LifeTracker.DTOs.Cronometer;

namespace LifeTracker.Services;

/// <summary>
/// Talks to the Python Cronometer bridge sidecar. Only the receipt nutrition
/// pipeline; diary writes and exports are not exposed by this bridge yet.
/// </summary>
public class CronometerBridgeService(HttpClient httpclient)
{
    // Full pipeline: photo (from the frontend) -> scanned receipt -> per-item candidate foods with per-100 g nutrient profiles (macros, micros, full nutrient list) 
    // One call, one payload the frontend can use for both the simple and the detailed nutrition view.
    public async Task<EnrichedReceiptResponseDTO?> ScanReceiptNutrition(Stream photoStream, string fileName, string? mediaType,
                                                                        CancellationToken cancellationToken = default)
    {
        using var content = new MultipartFormDataContent();
        var photo = new StreamContent(photoStream);
        // forward the upload's MIME type; fall back to none (bridge defaults to image/jpeg)
        if (MediaTypeHeaderValue.TryParse(mediaType, out var contentType))
            photo.Headers.ContentType = contentType;
            
        content.Add(photo, "photo", fileName);
        using var response = await httpclient.PostAsync("receipts/scan/nutrition", content, cancellationToken);
        await EnsureBridgeSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<EnrichedReceiptResponseDTO>(cancellationToken);
    }

    // ------------------------------------------------------------------
    // helpers
    // ------------------------------------------------------------------

    private static async Task EnsureBridgeSuccessAsync(HttpResponseMessage response)
    {
        if (response.StatusCode is HttpStatusCode.NoContent || response.IsSuccessStatusCode)
            return;

        string body = response.Content is not null ? await response.Content.ReadAsStringAsync() : "";
        string? detail = TryReadFastApiDetail(body);
        string message = detail ?? response.ReasonPhrase ?? "";
        throw new HttpRequestException(
            $"Cronometer bridge returned {(int)response.StatusCode}: {message}",
            null,
            response.StatusCode);
    }

    private static string? TryReadFastApiDetail(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String
                ? detail.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
