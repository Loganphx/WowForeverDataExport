using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http.Features;
using ModelContextProtocol;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Server;

public static class PublicPoolMcp
{
    public static void Add(IServiceCollection services, string origin, string guild)
    {
        services.AddSingleton(_ => new PoolReader(origin, guild, null, publicOnly: true));
        services.AddMcpServer().WithHttpTransport(options => options.SessionMode = HttpServerSessionMode.Stateless)
            .WithTools<PublicPoolTools>();
        services.AddRateLimiter(options => options.AddPolicy("public-mcp", context =>
            RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ =>
                new FixedWindowRateLimiterOptions { PermitLimit = 180, Window = TimeSpan.FromMinutes(1) })));
    }

    public static void Map(WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            if (context.Request.Path == "/mcp" || context.Request.Path == "/mcp/")
            {
                if (context.Request.Headers.TryGetValue("Origin", out var origin) &&
                    (origin.Count != 1 || origin[0] != "https://chatgpt.com"))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }
                if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } feature)
                    feature.MaxRequestBodySize = 64 * 1024;
                context.Response.Headers.CacheControl = "no-store";
            }
            await next(context);
        });
        app.MapMcp("/mcp").RequireRateLimiting("public-mcp");
    }
}

[McpServerToolType]
sealed class PublicPoolTools(PoolReader pool)
{
    [McpServerTool(Name = "get_guild_members_online", ReadOnly = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Get the member names and online count at the latest guild presence observation. The timestamp and stale flag describe freshness. An unknown count means no presence report is available. Optionally filter by exact realm name.")]
    public async Task<PoolResult> GetGuildMembersOnline(CancellationToken cancellationToken, string? realm = null)
    {
        var result = await pool.Read("/presence", cancellationToken);
        var latest = LatestPresence(result.Data, realm, "observedAt");
        var observedAt = latest?.GetProperty("observedAt").GetDateTimeOffset();
        var members = latest?.GetProperty("online");
        return result with { Data = JsonSerializer.SerializeToElement(new
        {
            realm = latest?.GetProperty("realm").GetString() ?? realm,
            onlineCount = members?.GetArrayLength(), onlineMembers = members, observedAt,
            syncedAt = latest?.GetProperty("syncedAt").GetDateTimeOffset(),
            stale = observedAt.HasValue ? observedAt.Value < DateTimeOffset.UtcNow.AddMinutes(-3) : (bool?)null
        }) };
    }

    [McpServerTool(Name = "get_total_guild_members", ReadOnly = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Count characters in the latest shared full guild roster, including offline members. An unknown count means no full roster has been shared. Optionally filter by exact realm name.")]
    public async Task<PoolResult> GetTotalGuildMembers(CancellationToken cancellationToken, string? realm = null)
    {
        var result = await pool.Read("/presence", cancellationToken);
        var latest = LatestPresence(result.Data, realm, "rosterObservedAt");
        return result with { Data = JsonSerializer.SerializeToElement(new
        {
            realm = latest?.GetProperty("realm").GetString() ?? realm,
            totalMembers = latest?.GetProperty("members").GetArrayLength(),
            rosterObservedAt = latest?.GetProperty("rosterObservedAt").GetDateTimeOffset()
        }) };
    }

    static JsonElement? LatestPresence(JsonElement reports, string? realm, string timestamp) => reports.EnumerateArray()
        .Where(report => (string.IsNullOrWhiteSpace(realm) ||
            string.Equals(report.GetProperty("realm").GetString(), realm.Trim(), StringComparison.OrdinalIgnoreCase)) &&
            report.GetProperty(timestamp).ValueKind == JsonValueKind.String)
        .OrderByDescending(report => report.GetProperty(timestamp).GetDateTimeOffset())
        .Select(report => (JsonElement?)report).FirstOrDefault();

    [McpServerTool(Name = "get_auction_price", ReadOnly = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Read shared Mastercraft and TSM prices for an item name or item ID. Quote kinds and known observation ages are labeled.")]
    public Task<PoolResult> GetAuctionPrice(string item, CancellationToken cancellationToken, string? market = null) =>
        pool.Read("/market/prices?itemId=" + Text(item, 128) + Market(market), cancellationToken);

    [McpServerTool(Name = "get_auction_history", ReadOnly = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Read up to 50 recent cached auction price observations for one positive item ID, with source, market and timestamps.")]
    public async Task<PoolResult> GetAuctionHistory(int itemId, CancellationToken cancellationToken)
    {
        var result = await pool.Read("/market/history?itemId=" + Item(itemId), cancellationToken);
        return result with { Data = JsonSerializer.SerializeToElement(result.Data.EnumerateArray().TakeLast(50).ToArray()) };
    }

    [McpServerTool(Name = "get_auction_listings", ReadOnly = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Read observed price tiers and the whole-stack purchase estimate for an item ID from the latest Forever Pool scan in a market.")]
    public Task<PoolResult> GetAuctionListings(int itemId, CancellationToken cancellationToken, int quantity = 1, string? market = null)
    {
        if (quantity is < 1 or > 100_000) throw new McpException("Quantity must be between 1 and 100000.");
        return pool.Read("/market/scans?itemId=" + Item(itemId) + "&quantity=" + quantity + Market(market), cancellationToken);
    }

    [McpServerTool(Name = "get_market_alerts", ReadOnly = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Read current listing swings and observed quantity at alert prices against the recent market baseline.")]
    public async Task<PoolResult> GetMarketAlerts(CancellationToken cancellationToken, string? market = null)
    {
        var result = await pool.Read("/market/opportunities?" + Market(market), cancellationToken);
        var data = result.Data;
        return result with { Data = JsonSerializer.SerializeToElement(new
        {
            market = data.GetProperty("market"), markets = data.GetProperty("markets"),
            alerts = data.GetProperty("alerts"), alertPercent = data.GetProperty("alertPercent"),
            freshHours = data.GetProperty("freshHours"), minimumSamples = data.GetProperty("minimumSamples")
        }) };
    }

    [McpServerTool(Name = "get_crafting_opportunities", ReadOnly = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Read observed output prices and whole-stack reagent costs for learned recipes. Supply a character ID or omit it for the first crafter. Optional output item ID filters recipes. Yield and fees must be modeled separately. Missing prices stay unpriced.")]
    public async Task<PoolResult> GetCraftingOpportunities(CancellationToken cancellationToken,
        string? characterId = null, int? outputItemId = null, string? market = null)
    {
        if (outputItemId is <= 0) throw new McpException("The output item ID must be positive.");
        var character = characterId is null ? "" : "&characterId=" + Text(characterId, 128);
        var result = await pool.Read("/market/opportunities?" + character + Market(market), cancellationToken);
        var data = result.Data;
        var crafts = data.GetProperty("crafts").EnumerateArray().Where(craft =>
            outputItemId is null || craft.GetProperty("outputItemId").GetInt64() == outputItemId);
        return result with { Data = JsonSerializer.SerializeToElement(new
        {
            market = data.GetProperty("market"), crafters = data.GetProperty("crafters"), characterId = data.GetProperty("characterId"),
            crafts = crafts.OrderBy(craft => craft.GetProperty("materialCost").ValueKind == JsonValueKind.Null).Take(20).ToArray()
        }) };
    }

    [McpServerTool(Name = "find_crafter", ReadOnly = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Find shared learned recipes by name or recipe ID in the configured public guild.")]
    public Task<PoolResult> FindCrafter(string recipe, CancellationToken cancellationToken) =>
        pool.Read("/crafters?query=" + Text(recipe, 128), cancellationToken);

    [McpServerTool(Name = "find_loot", ReadOnly = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Find pooled drop observations by exact mob or item name, including counts behind each observed drop rate.")]
    public Task<PoolResult> FindLoot(string type, string name, CancellationToken cancellationToken)
    {
        if (type is not ("mob" or "item")) throw new McpException("Type must be mob or item.");
        return pool.Read("/loot?type=" + type + "&name=" + Text(name, 256), cancellationToken);
    }

    static string Item(int itemId) => itemId > 0 ? itemId.ToString(CultureInfo.InvariantCulture) :
        throw new McpException("The item ID must be positive.");

    static string Market(string? market) => string.IsNullOrWhiteSpace(market) ? "" : "&market=" + Text(market, 150);

    static string Text(string value, int maximum) => !string.IsNullOrWhiteSpace(value) && value.Length <= maximum
        ? Uri.EscapeDataString(value.Trim()) : throw new McpException($"Supply a value between 1 and {maximum} characters.");
}
