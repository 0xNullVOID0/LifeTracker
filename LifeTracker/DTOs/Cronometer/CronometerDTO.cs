using System.Text.Json;
using System.Text.Json.Serialization;

namespace LifeTracker.DTOs.Cronometer;

// The Python bridge emits snake_case JSON (FastAPI + the client's dict keys).
// Attribute every property so the .NET deserializer matches it exactly.

// one nutrient, scaled to the requested weight (mobile API)
public sealed record NutrientDTO
{
    [JsonPropertyName("id")] public int Id { get; init; }
    [JsonPropertyName("name")] public string Name { get; init; } = "";
    [JsonPropertyName("amount")] public double Amount { get; init; }
    [JsonPropertyName("unit")] public string Unit { get; init; } = "";
    [JsonPropertyName("category")] public string? Category { get; init; }
}

public sealed record FoodNutrientsResponseDTO
{
    [JsonPropertyName("status")] public string Status { get; init; } = "";
    [JsonPropertyName("food")] public NutrientFoodDTO? Food { get; init; }
    [JsonPropertyName("basis")] public NutrientBasisDTO? Basis { get; init; }
    [JsonPropertyName("nutrient_count")] public int NutrientCount { get; init; }
    [JsonPropertyName("nutrients")] public List<NutrientDTO> Nutrients { get; init; } = [];

    public sealed record NutrientFoodDTO
    {
        [JsonPropertyName("food_source_id")] public int FoodSourceId { get; init; }
        [JsonPropertyName("name")] public string Name { get; init; } = "";
        [JsonPropertyName("source")] public string Source { get; init; } = "";
    }

    public sealed record NutrientBasisDTO
    {
        [JsonPropertyName("weight_grams")] public double WeightGrams { get; init; }
        [JsonPropertyName("note")] public string Note { get; init; } = "";
    }
}

// ---------------------------------------------------------------------------
// enriched receipt scan: one payload carrying receipt items, per-item food
// candidates and per-100 g nutrient profiles. The frontend derives both the
// simple (macros) and detailed (full nutrient list) views from this shape.
// ---------------------------------------------------------------------------

public sealed record EnrichedReceiptResponseDTO
{
    [JsonPropertyName("receipt")] public ReceiptInfoDTO? Receipt { get; init; }
    [JsonPropertyName("items")] public List<EnrichedReceiptItemDTO> Items { get; init; } = [];
    [JsonPropertyName("skipped")] public List<SkippedReceiptItemDTO> Skipped { get; init; } = [];
    [JsonPropertyName("scan_meta")] public Dictionary<string, JsonElement>? ScanMeta { get; init; }
}

// the receipt-level fields from the scan schema
public sealed record ReceiptInfoDTO
{
    [JsonPropertyName("store")] public string Store { get; init; } = "";
    [JsonPropertyName("location")] public string? Location { get; init; }
    [JsonPropertyName("purchased_at")] public string? PurchasedAt { get; init; }
    [JsonPropertyName("currency")] public string? Currency { get; init; }
    [JsonPropertyName("receipt_no")] public string? ReceiptNo { get; init; }
    [JsonPropertyName("subtotal")] public double? Subtotal { get; init; }
    [JsonPropertyName("discounts")] public double? Discounts { get; init; }
    [JsonPropertyName("tax")] public double? Tax { get; init; }
    [JsonPropertyName("total")] public double? Total { get; init; }
    [JsonPropertyName("loyalty_id_present")] public bool? LoyaltyIdPresent { get; init; }
    [JsonPropertyName("receipt_count")] public int? ReceiptCount { get; init; }
    [JsonPropertyName("timestamp_is_guess")] public bool? TimestampIsGuess { get; init; }
}

public sealed record EnrichedReceiptItemDTO
{
    [JsonPropertyName("raw_text")] public string RawText { get; init; } = "";
    [JsonPropertyName("name")] public string Name { get; init; } = "";
    [JsonPropertyName("brand")] public string? Brand { get; init; }
    [JsonPropertyName("quantity")] public double? Quantity { get; init; }
    [JsonPropertyName("category")] public string? Category { get; init; }
    [JsonPropertyName("confidence")] public double? Confidence { get; init; }
    [JsonPropertyName("package_size")] public ReceiptPackageSizeDTO? PackageSize { get; init; }
    [JsonPropertyName("weight_grams")] public double? WeightGrams { get; init; }
    [JsonPropertyName("price")] public double? Price { get; init; }
    [JsonPropertyName("candidates")] public List<ReceiptFoodCandidateDTO> Candidates { get; init; } = [];
}

// one Cronometer food a receipt line might be, with its 100 g nutrient profile.
// `query` records which search spelling found it so the UI can explain the match.
public sealed record ReceiptFoodCandidateDTO
{
    [JsonPropertyName("food_id")] public int? FoodId { get; init; }
    [JsonPropertyName("food_source_id")] public int? FoodSourceId { get; init; }
    [JsonPropertyName("name")] public string Name { get; init; } = "";
    [JsonPropertyName("measure_desc")] public string MeasureDesc { get; init; } = "";
    [JsonPropertyName("score")] public int Score { get; init; }
    [JsonPropertyName("source")] public string Source { get; init; } = "";
    [JsonPropertyName("type")] public string Type { get; init; } = "";
    [JsonPropertyName("query")] public string? Query { get; init; }
    // the mobile get_food_nutrients() response, per 100 g basis
    [JsonPropertyName("nutrients")] public FoodNutrientsResponseDTO? Nutrients { get; init; }
}

public sealed record ReceiptPackageSizeDTO
{
    [JsonPropertyName("value")] public double? Value { get; init; }
    [JsonPropertyName("unit")] public string? Unit { get; init; }
}

// a receipt line that is not a food (deposit/service lines, non-groceries)
public sealed record SkippedReceiptItemDTO
{
    [JsonPropertyName("raw_text")] public string RawText { get; init; } = "";
    [JsonPropertyName("name")] public string Name { get; init; } = "";
    [JsonPropertyName("reason")] public string Reason { get; init; } = "";
}
