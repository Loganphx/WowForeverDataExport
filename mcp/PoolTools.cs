using System.ComponentModel;
using System.Globalization;
using ModelContextProtocol;
using ModelContextProtocol.Server;

[McpServerToolType]
sealed class PoolTools(PoolReader pool)
{
    [McpServerTool(Name = "list_characters", ReadOnly = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("List characters in the configured Forever Pool guild, including the stable IDs used by get_inventory.")]
    public Task<PoolResult> ListCharacters(CancellationToken cancellationToken) =>
        pool.Read("/inventory/characters", cancellationToken);

    [McpServerTool(Name = "find_material", ReadOnly = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Look up a WoW item ID in shared bag and bank snapshots. Results distinguish zero, unknown and not shared, and include observation and sync times.")]
    public Task<PoolResult> FindMaterial(
        [Description("Positive WoW item ID. For example, 12359 is Thorium Bar.")] long itemId,
        CancellationToken cancellationToken)
    {
        if (itemId <= 0) throw new McpException("itemId must be positive.");
        return pool.Read("/materials?itemId=" + itemId.ToString(CultureInfo.InvariantCulture), cancellationToken);
    }

    [McpServerTool(Name = "find_crafter", ReadOnly = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Find guild characters with a shared learned recipe matching the supplied recipe name or ID.")]
    public Task<PoolResult> FindCrafter(
        [Description("Recipe name, partial name, or numeric recipe ID.")] string query,
        CancellationToken cancellationToken) =>
        pool.Read("/crafters?query=" + Uri.EscapeDataString(Required(query, "query")), cancellationToken);

    [McpServerTool(Name = "get_inventory", ReadOnly = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Read a character's shared bags, bank, gold, XP, professions, equipment, reputations and active quests for the configured guild. Use list_characters to look up the character ID.")]
    public Task<PoolResult> GetInventory(
        [Description("Stable character ID from list_characters.")] string characterId,
        CancellationToken cancellationToken) =>
        pool.Read("/inventory/" + Uri.EscapeDataString(Required(characterId, "characterId")), cancellationToken);

    [McpServerTool(Name = "get_auction_price", ReadOnly = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Read shared Mastercraft and TSM prices for an item. Market, source, price type and age are returned separately. An empty result means no shared observation.")]
    public Task<PoolResult> GetAuctionPrice(
        [Description("Positive WoW item ID.")] long itemId,
        CancellationToken cancellationToken,
        [Description("Optional exact market label; omit to list every market with an observation.")] string? market = null)
    {
        if (itemId <= 0) throw new McpException("itemId must be positive.");
        var filter = string.IsNullOrWhiteSpace(market) ? "" : "&market=" + Uri.EscapeDataString(Required(market, "market"));
        return pool.Read("/market/prices?itemId=" + itemId.ToString(CultureInfo.InvariantCulture) + filter, cancellationToken);
    }

    static string Required(string value, string name)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 256)
            throw new McpException($"{name} must contain 1 to 256 characters.");
        return value.Trim();
    }
}
