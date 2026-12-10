using System.Globalization;
using System.Text;
using System.Text.Json;

namespace ProductionAgent.Server;

public record AiUsageSummary(
    string Date,
    string? Model,
    int Requests,
    long InputTokens,
    long CachedTokens,
    long OutputTokens,
    long TotalTokens,
    decimal EstimatedCostUsd,
    bool PricingKnown);

/// <summary>
/// Tracks OpenAI token consumption and estimated USD cost per Athens calendar day,
/// persisted atomically under the local knowledge data directory.
/// </summary>
public sealed class AiUsageTracker
{
    public sealed record ModelUsage(string Model, int Requests, long InputTokens, long CachedTokens,
        long OutputTokens, long TotalTokens, decimal RecordedCostUsd);
    private sealed record ModelRate(string Prefix, decimal InputPerM, decimal CachedPerM, decimal OutputPerM);

    private sealed class DailyBucket
    {
        public string Date { get; set; } = "";
        public int Requests { get; set; }
        public long InputTokens { get; set; }
        public long CachedTokens { get; set; }
        public long OutputTokens { get; set; }
        public long TotalTokens { get; set; }
        public decimal EstimatedCostUsd { get; set; }
        public bool PricingKnown { get; set; } = true;
        public List<ModelUsage> ModelUsage { get; set; } = [];
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly TimeZoneInfo AthensTz = TimeZoneInfo.FindSystemTimeZoneById("Europe/Athens");
    private static readonly ModelRate[] Rates =
    [
        new("gpt-5.2", 1.75m, 0.175m, 14.00m),
        new("gpt-5-mini", 0.25m, 0.025m, 2.00m),
        new("gpt-5-nano", 0.05m, 0.005m, 0.40m),
        new("gpt-5", 1.25m, 0.125m, 10.00m),
        new("gpt-4.1-mini", 0.40m, 0.10m, 1.60m),
        new("gpt-4.1-nano", 0.10m, 0.025m, 0.40m),
        new("gpt-4.1", 2.00m, 0.50m, 8.00m),
        new("gpt-4o-mini", 0.15m, 0.075m, 0.60m),
        new("gpt-4o", 2.50m, 1.25m, 10.00m),
        new("o4-mini", 1.10m, 0.275m, 4.40m),
        new("o3-mini", 1.10m, 0.55m, 4.40m),
        new("o3", 2.00m, 0.50m, 8.00m)
    ];

    private readonly IConfiguration configuration;
    private readonly string filePath;
    private readonly object sync = new();
    private Dictionary<string, DailyBucket> buckets;

    public AiUsageTracker(IWebHostEnvironment environment, IConfiguration configuration)
    {
        this.configuration = configuration;
        var baseDir = Path.GetFullPath(configuration["Usage:Directory"] ??
            Path.Combine(configuration["Knowledge:Directory"] ?? Path.Combine(environment.ContentRootPath, "App_Data", "knowledge"), "usage"));
        filePath = Path.Combine(baseDir, "daily-usage.json");
        buckets = LoadUnsafe();
    }

    public void RecordFromResponse(string? model, JsonElement responseRoot)
    {
        if (!responseRoot.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object)
            return;

        var input = ReadLong(usage, "input_tokens");
        var output = ReadLong(usage, "output_tokens");
        var total = ReadLong(usage, "total_tokens");
        if (total <= 0) total = input + output;

        long cached = 0;
        if (usage.TryGetProperty("input_tokens_details", out var details) && details.ValueKind == JsonValueKind.Object)
            cached = Math.Min(input, ReadLong(details, "cached_tokens"));

        var responseModel = responseRoot.TryGetProperty("model", out var modelElement) && modelElement.ValueKind == JsonValueKind.String
            ? modelElement.GetString() : model;
        RecordTokens(responseModel, input, cached, output, total);
    }

    public void RecordTokens(string? model, long inputTokens, long cachedTokens, long outputTokens, long totalTokens)
    {
        var today = TodayAthens();
        var (costUsd, pricingKnown) = ComputeCost(model, inputTokens, cachedTokens, outputTokens);

        lock (sync)
        {
            if (!buckets.TryGetValue(today, out var bucket))
            {
                bucket = new DailyBucket { Date = today, PricingKnown = true };
                buckets[today] = bucket;
            }
            bucket.Requests++;
            bucket.InputTokens += Math.Max(0, inputTokens);
            bucket.CachedTokens += Math.Max(0, cachedTokens);
            bucket.OutputTokens += Math.Max(0, outputTokens);
            bucket.TotalTokens += Math.Max(0, totalTokens);
            bucket.EstimatedCostUsd += costUsd;
            bucket.PricingKnown = bucket.PricingKnown && pricingKnown;
            var modelName = model ?? "unknown";
            var previous = bucket.ModelUsage.FirstOrDefault(x => x.Model == modelName);
            if (previous is not null) bucket.ModelUsage.Remove(previous);
            bucket.ModelUsage.Add(new(modelName, (previous?.Requests ?? 0) + 1,
                (previous?.InputTokens ?? 0) + Math.Max(0, inputTokens),
                (previous?.CachedTokens ?? 0) + Math.Clamp(cachedTokens, 0, Math.Max(0, inputTokens)),
                (previous?.OutputTokens ?? 0) + Math.Max(0, outputTokens),
                (previous?.TotalTokens ?? 0) + Math.Max(0, totalTokens),
                (previous?.RecordedCostUsd ?? 0) + costUsd));
            PruneOldBucketsLocked(today);
            SaveLocked();
        }
    }

    public AiUsageSummary GetTodaySummary(string? activeModel)
    {
        var today = TodayAthens();
        var (_, currentPricingKnown) = ResolveRate(activeModel);
        lock (sync)
        {
            if (!buckets.TryGetValue(today, out var b))
                return new(today, activeModel, 0, 0, 0, 0, 0, 0m, string.IsNullOrWhiteSpace(activeModel) || currentPricingKnown);

            return new(today, activeModel, b.Requests, b.InputTokens, b.CachedTokens, b.OutputTokens, b.TotalTokens,
                Math.Round(b.EstimatedCostUsd, 6, MidpointRounding.AwayFromZero), b.PricingKnown);
        }
    }

    internal (decimal CostUsd, bool PricingKnown) ComputeCost(string? model, long inputTokens, long cachedTokens, long outputTokens)
    {
        var (rate, known) = ResolveRate(model);
        if (!known || rate is null) return (0m, false);
        var uncachedInput = Math.Max(0, inputTokens - cachedTokens);
        var cost =
            (uncachedInput / 1_000_000m) * rate.InputPerM +
            (cachedTokens / 1_000_000m) * rate.CachedPerM +
            (outputTokens / 1_000_000m) * rate.OutputPerM;
        return (cost, true);
    }

    private (ModelRate? Rate, bool Known) ResolveRate(string? model)
    {
        if (TryDecimal(configuration["AI:InputCostPerMillion"], out var cfgIn) &&
            TryDecimal(configuration["AI:OutputCostPerMillion"], out var cfgOut))
        {
            var cfgCached = TryDecimal(configuration["AI:CachedInputCostPerMillion"], out var c) ? c : cfgIn;
            return (new ModelRate("custom", cfgIn, cfgCached, cfgOut), true);
        }
        if (string.IsNullOrWhiteSpace(model)) return (null, false);
        var match = Rates.FirstOrDefault(r => model.StartsWith(r.Prefix, StringComparison.OrdinalIgnoreCase));
        return match is null ? (null, false) : (match, true);
    }

    private static bool TryDecimal(string? raw, out decimal value) =>
        decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out value) && value >= 0;

    private static long ReadLong(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var el) && el.TryGetInt64(out var val) ? Math.Max(0, val) : 0;

    private static string TodayAthens() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, AthensTz).DateTime).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private void PruneOldBucketsLocked(string today)
    {
        if (buckets.Count <= 30) return;
        foreach (var key in buckets.Keys.OrderBy(k => k, StringComparer.Ordinal).Take(buckets.Count - 30).ToArray())
            if (key != today) buckets.Remove(key);
    }

    private Dictionary<string, DailyBucket> LoadUnsafe()
    {
        try
        {
            if (!File.Exists(filePath)) return new(StringComparer.Ordinal);
            var list = JsonSerializer.Deserialize<DailyBucket[]>(File.ReadAllText(filePath, Encoding.UTF8), Json) ?? [];
            return list.Where(b => !string.IsNullOrWhiteSpace(b.Date)).ToDictionary(b => b.Date, StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            return new(StringComparer.Ordinal);
        }
    }

    private void SaveLocked()
    {
        try
        {
            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            var tmp = filePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(buckets.Values.OrderBy(b => b.Date).ToArray(), Json), new UTF8Encoding(false));
            File.Move(tmp, filePath, true);
        }
        catch (IOException)
        {
            // Keep tracking in memory even if disk write transiently fails.
        }
    }
}
