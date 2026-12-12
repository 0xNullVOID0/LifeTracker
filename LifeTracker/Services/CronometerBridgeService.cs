using System.Net.Http.Headers;
using System.Net.Http.Json;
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
        await BridgeHttpHelper.EnsureSuccessOrNoContentAsync(response, "Cronometer", cancellationToken);
        return await response.Content.ReadFromJsonAsync<EnrichedReceiptResponseDTO>(cancellationToken);
    }
}
