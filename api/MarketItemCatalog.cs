using System.Net.Http.Json;
using Microsoft.Extensions.Caching.Memory;

sealed class MarketItemCatalog(IHttpClientFactory clients, IConfiguration config, ILogger<MarketItemCatalog> logger) : IDisposable
{
    readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = 256 });

    public async Task<IReadOnlyDictionary<long, string>> Find(string query, CancellationToken cancellationToken)
    {
        if (!config.GetValue("MarketCatalogEnabled", true)) return new Dictionary<long, string>();
        if (cache.TryGetValue<IReadOnlyDictionary<long, string>>(query.ToUpperInvariant(), out var saved) && saved is not null)
            return saved;

        var matches = new Dictionary<long, string>();
        try
        {
            using var client = clients.CreateClient("item-catalog");
            for (var page = 1; page <= 3; page++)
            {
                var result = await client.GetFromJsonAsync<CatalogPage>(
                    "api/v1/search/page?types=item&per_page=100&q=" + Uri.EscapeDataString(query) + "&page=" + page,
                    cancellationToken);
                if (result?.Rows is null) break;
                foreach (var row in result.Rows)
                    if (row.Id > 0 && row.Type == "item" && row.Name is { Length: > 0 and <= 256 } &&
                        row.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                        matches.TryAdd(row.Id, row.Name);
                if (page >= result.Pages) break;
            }
            cache.Set(query.ToUpperInvariant(), matches, new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10), Size = 1
            });
        }
        catch (Exception error) when (error is HttpRequestException or System.Text.Json.JsonException ||
            (error is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            logger.LogDebug("Public item catalog was unavailable for an auction search.");
        }
        return matches;
    }

    public void Dispose() => cache.Dispose();

    sealed record CatalogPage(CatalogItem[]? Rows, int Pages);
    sealed record CatalogItem(long Id, string? Type, string? Name);
}
