using System.Security.Cryptography;
using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 2 * 1024 * 1024);
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.UnmappedMemberHandling = Contract.Json.UnmappedMemberHandling);

var selfReporting = builder.Configuration.GetValue<bool>("SelfReporting");
builder.Services.AddHttpClient("item-catalog", client =>
{
    client.BaseAddress = new Uri("https://forever.warcraftdb.com/");
    client.Timeout = TimeSpan.FromSeconds(4);
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
builder.Services.AddSingleton<MarketItemCatalog>();

var localAuto = builder.Configuration.GetValue<bool>("LocalAuto");
var localGuild = builder.Configuration["LocalGuild"] ?? "Stood In Fire";
var localMember = new Member(localGuild, "local", "");
var localCharacters = new ConcurrentDictionary<string, Character>();
Roster roster = new([], []);
if (localAuto)
{
    builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, builder.Configuration.GetValue("LocalPort", 5089)));
}
else
{
    var rosterJson = builder.Configuration["RosterJson"];
    if (string.IsNullOrWhiteSpace(rosterJson))
    {
        var configPath = builder.Configuration["Roster"] ?? throw new InvalidOperationException("Set a private roster.");
        rosterJson = File.ReadAllText(configPath);
    }
    roster = JsonSerializer.Deserialize<Roster>(rosterJson, Contract.Json) ??
        throw new InvalidOperationException("The roster is empty.");
    if (roster.Members.Any(m => string.IsNullOrWhiteSpace(m.Token) || m.Token.Length < 24) ||
        roster.Members.Select(m => m.Token).Distinct().Count() != roster.Members.Length ||
        roster.Members.Select(m => (m.Guild, m.Id)).Distinct().Count() != roster.Members.Length ||
        roster.Characters.Select(c => (c.Guild, c.Id)).Distinct().Count() != roster.Characters.Length ||
        roster.Characters.Any(c => c.Id.StartsWith("report-", StringComparison.Ordinal)) ||
        roster.Characters.Any(c => !roster.Members.Any(m => m.Guild == c.Guild && m.Id == c.Owner && !m.ReadOnly)))
        throw new InvalidOperationException("Invalid roster.");
}

ICharacterDirectory directory = new MemoryCharacterDirectory();
async Task<IEnumerable<Character>> AllCharacters(string guild)
{
    if (localAuto) return localCharacters.Values;
    var active = roster.Members.Where(m => m.Guild == guild && !m.ReadOnly).Select(m => m.Id).ToHashSet();
    return roster.Characters.Where(c => c.Guild == guild)
        .Concat((await directory.List(guild)).Where(c => active.Contains(c.Owner)));
}

var connectionString = builder.Configuration.GetConnectionString("Pool") ??
    (localAuto ? null : ManagedDatabase.ConnectionString(builder.Configuration["DATABASE_URL"]));
IStore store;
if (!localAuto && !string.IsNullOrWhiteSpace(connectionString))
{
    var source = NpgsqlDataSource.Create(connectionString);
    builder.Services.AddSingleton(source);
    var postgres = new PostgresStore(source);
    await postgres.Initialize();
    var databaseDirectory = new PostgresCharacterDirectory(source);
    await databaseDirectory.Initialize();
    directory = databaseDirectory;
    store = postgres;
}
else if (localAuto)
    store = new LocalFileStore(builder.Configuration["LocalStore"] ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ForeverPool", "local-store"));
else if (builder.Configuration.GetValue<bool>("FixtureMemory"))
    store = new MemoryStore();
else
    throw new InvalidOperationException("Set ConnectionStrings:Pool or explicitly enable FixtureMemory.");

var app = builder.Build();
if (!localAuto)
{
    app.Use(async (context, next) =>
    {
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        context.Response.Headers["X-Frame-Options"] = "DENY";
        context.Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
        await next(context);
    });
}
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapGet("/healthz", () => Results.Ok());
var api = app.MapGroup("/api/guilds/{guild}");
api.AddEndpointFilter(async (context, next) =>
{
    var http = context.HttpContext;
    http.Response.Headers.CacheControl = "no-store";
    if (localAuto)
    {
        if (!Equals(http.Connection.RemoteIpAddress, IPAddress.Loopback) ||
            http.Request.Headers.ContainsKey("Origin") ||
            !http.Request.Host.Host.Equals("127.0.0.1", StringComparison.Ordinal) ||
            (!HttpMethods.IsGet(http.Request.Method) && http.Request.Headers["X-Forever-Pool-Local"] != "1"))
            return Results.StatusCode(403);
        if (localGuild != http.Request.RouteValues["guild"]?.ToString())
            return Forbidden("guild_mismatch");
        http.Items[typeof(Member)] = localMember;
        return await next(context);
    }
    var authorization = http.Request.Headers.Authorization.ToString();
    if (!authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        return Results.Unauthorized();
    var supplied = Encoding.UTF8.GetBytes(authorization[7..]);
    var member = roster.Members.FirstOrDefault(m =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(m.Token), supplied));
    if (member is null) return Results.Unauthorized();
    if (member.Guild != http.Request.RouteValues["guild"]?.ToString())
        return Forbidden("guild_mismatch");
    if (member.ReadOnly && !HttpMethods.IsGet(http.Request.Method))
        return Forbidden("read_only_token");
    http.Items[typeof(Member)] = member;
    return await next(context);
});

static IResult Forbidden(string code) => Results.Json(new { code }, statusCode: 403);

async Task<Character?> Owned(HttpContext http, string id)
{
    var member = (Member)http.Items[typeof(Member)]!;
    return (await AllCharacters(member.Guild)).SingleOrDefault(c => c.Id == id && c.Owner == member.Id);
}

api.MapGet("/mcp/access", (HttpContext http) =>
{
    var member = (Member)http.Items[typeof(Member)]!;
    return member.ReadOnly ? Results.Ok(new { mode = "forever-pool-reader" }) : Forbidden("read_only_token_required");
});

api.MapGet("/characters", async (HttpContext http) =>
{
    var member = (Member)http.Items[typeof(Member)]!;
    return Results.Ok((await AllCharacters(member.Guild))
        .Where(c => c.Owner == member.Id)
        .Select(c => new { c.Id, c.Name, c.Realm }));
});

if (localAuto)
{
    api.MapGet("/local/status", () => Results.Ok(new { mode = "forever-pool-local" }));
    api.MapPut("/local/discover", async (LocalDiscovery discovery) =>
    {
        if (string.IsNullOrWhiteSpace(discovery.Guid) ||
            !discovery.Guid.StartsWith("Player-", StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(discovery.Name) ||
            string.IsNullOrWhiteSpace(discovery.Realm) || discovery.Categories is null ||
            discovery.Categories.Except(ReportCategories.Shareable).Any())
            return Results.BadRequest("The export needs a player GUID, character name, realm, and supported sharing categories.");
        var id = discovery.Realm + ":" + discovery.Guid;
        var character = localCharacters.GetOrAdd(id,
            _ => new Character(localGuild, localMember.Id, id, discovery.Name, discovery.Realm));
        return await store.Access(character, true, state =>
        {
            foreach (var category in discovery.Categories)
                if (state.Decided.Add(category) && state.Shared.Add(category)) state.Generation++;
            return Results.Ok(new { id, state.Generation, shared = state.Shared.ToArray() });
        });
    });
}

if (selfReporting && !localAuto)
{
    api.MapGet("/reporting/status", (HttpContext http) =>
        ((Member)http.Items[typeof(Member)]!).ReadOnly
            ? Forbidden("read_only_token")
            : Results.Ok(new { mode = "forever-pool-guild" }));

    api.MapPut("/reporting/characters", async (HttpContext http, LocalDiscovery discovery) =>
    {
        var member = (Member)http.Items[typeof(Member)]!;
        if (string.IsNullOrWhiteSpace(discovery.Guid) || discovery.Guid.Length > 80 ||
            !discovery.Guid.StartsWith("Player-", StringComparison.Ordinal) ||
            !discovery.Guid.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '-') ||
            string.IsNullOrWhiteSpace(discovery.Name) || discovery.Name.Length > 80 || discovery.Name.Any(char.IsControl) ||
            string.IsNullOrWhiteSpace(discovery.Realm) || discovery.Realm.Length > 100 || discovery.Realm.Any(char.IsControl) ||
            discovery.Categories is null || discovery.Categories.Length == 0 ||
            discovery.Categories.Except(ReportCategories.Shareable).Any())
            return Results.BadRequest("Invalid character identity or reporting categories.");

        // The uploader owns only its own reports. A client-reported GUID cannot claim another member's character.
        var key = JsonSerializer.Serialize(new[] { member.Id, discovery.Guid });
        var id = "report-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant();
        var character = new Character(member.Guild, member.Id, id, discovery.Name.Trim(), discovery.Realm.Trim());
        await directory.Add(character);
        return await store.Access(character, true, state =>
        {
            foreach (var category in discovery.Categories)
                if (state.Decided.Add(category) && state.Shared.Add(category)) state.Generation++;
            return Results.Ok(new { id, state.Generation, shared = state.Shared.ToArray() });
        });
    });
}

var characters = api.MapGroup("/characters/{id}");
characters.MapGet("/sharing", async (HttpContext http, string id) =>
{
    var character = await Owned(http, id);
    return character is null ? Forbidden("character_owner_required") :
        await store.Access(character, false, state => Results.Ok(new { state.Generation, shared = state.Shared.ToArray() }));
});

characters.MapPut("/sharing/{category}", async (HttpContext http, string id, string category, Sharing change) =>
{
    var character = await Owned(http, id);
    if (character is null) return Forbidden("character_owner_required");
    if (!Contract.Categories.Contains(category)) return Results.BadRequest();
    return await store.Access<IResult>(character, true, state =>
    {
        if (change.Generation != state.Generation) return Results.Conflict();
        state.Decided.Add(category);
        var changed = change.Enabled ? state.Shared.Add(category) : state.Shared.Remove(category);
        if (changed) state.Generation++;
        if (!change.Enabled) state.Sections.Remove(category);
        return Results.Ok(new { state.Generation, shared = state.Shared.ToArray() });
    });
});

characters.MapPut("/snapshot", async (HttpContext http, string id, Snapshot snapshot) =>
{
    var character = await Owned(http, id);
    if (character is null) return Forbidden("character_owner_required");
    var now = DateTimeOffset.UtcNow;
    if (snapshot.Version != 1 || snapshot.Sections is null || snapshot.Sections.Count == 0 ||
        snapshot.Sections.Any(p => !Contract.Valid(p.Key, p.Value, now)))
        return Results.BadRequest();
    return await store.Access<IResult>(character, true, state =>
    {
        if (snapshot.Generation != state.Generation || snapshot.Sections.Keys.Any(k => !state.Shared.Contains(k)))
            return Results.Conflict();
        var accepted = new List<string>();
        foreach (var (category, section) in snapshot.Sections)
        {
            if (state.Sections.TryGetValue(category, out var previous) && previous.ObservedAt >= section.ObservedAt)
                continue;
            state.Sections[category] = new(section.ObservedAt, now, section.Data.Clone());
            accepted.Add(category);
        }
        return Results.Ok(new { accepted });
    });
});

api.MapGet("/inventory/characters", async (string guild) =>
    Results.Ok((await AllCharacters(guild)).Select(c => new { c.Id, c.Name, c.Realm, reportedBy = c.Owner })));

api.MapGet("/inventory/{id}", async (string guild, string id) =>
{
    var character = (await AllCharacters(guild)).SingleOrDefault(c => c.Id == id);
    if (character is null) return Results.NotFound();
    return await store.Access(character, false, state => Results.Ok(new
    {
        character.Name,
        character.Realm,
        reportedBy = character.Owner,
        sections = ReportCategories.Character.Select(category =>
        {
            var shared = state.Shared.Contains(category);
            var observed = shared ? state.Sections.GetValueOrDefault(category) : null;
            return new {
                category,
                status = observed is not null ? "known" : shared ? "unknown" : "notShared",
                observedAt = observed?.ObservedAt,
                syncedAt = observed?.SyncedAt,
                data = category == "travel" && observed is not null
                    ? JsonSerializer.SerializeToElement(observed.Data.EnumerateArray()
                        .Where(point => point.GetProperty("at").GetInt64() >= DateTimeOffset.UtcNow.AddDays(-7).ToUnixTimeSeconds()))
                    : observed?.Data
            };
        }).ToArray()
    }));
});

api.MapGet("/market/prices", async (string guild, string? itemId, string? query, string? market,
    MarketItemCatalog catalog, CancellationToken cancellationToken) =>
{
    var search = (query ?? itemId)?.Trim();
    if (itemId is not null && query is not null || string.IsNullOrEmpty(search) ||
        search.Length > 128 || market?.Length > 150)
        return Results.BadRequest();

    long? numericId = null;
    if (long.TryParse(search, out var parsed))
    {
        if (parsed <= 0) return Results.BadRequest();
        numericId = parsed;
    }

    var names = new Dictionary<long, string>();
    var quotes = new List<MarketQuote>();
    foreach (var character in await AllCharacters(guild))
    {
        quotes.AddRange(await store.Access(character, false, state =>
        {
            foreach (var category in new[] { "bags", "bank" })
            {
                if (!state.Shared.Contains(category) || !state.Sections.TryGetValue(category, out var inventory))
                    continue;
                foreach (var item in inventory.Data.EnumerateArray())
                {
                    var id = item.GetProperty("itemId").GetInt64();
                    if (item.TryGetProperty("name", out var label) && label.ValueKind == JsonValueKind.String &&
                        label.GetString() is { } name &&
                        (numericId is null ? name.Contains(search, StringComparison.OrdinalIgnoreCase) : id == numericId))
                        names.TryAdd(id, name);
                }
            }
            if (!state.Shared.Contains("market") || !state.Sections.TryGetValue("market", out var observation))
                return Array.Empty<MarketQuote>();
            return observation.Data.EnumerateArray()
                .Where(row => (numericId is null || row.GetProperty("itemId").GetInt64() == numericId) &&
                    (market is null || string.Equals(row.GetProperty("market").GetString(), market, StringComparison.OrdinalIgnoreCase)))
                .Select(row => MarketContract.Quote(row, observation)).ToArray();
        }));
    }

    if (numericId is null && quotes.Any(quote => !names.ContainsKey(quote.ItemId)))
        foreach (var (id, name) in await catalog.Find(search, cancellationToken)) names.TryAdd(id, name);

    return Results.Ok(quotes
        .Where(q => numericId is not null || names.ContainsKey(q.ItemId))
        .GroupBy(q => (q.ItemId, q.Market, q.Source, q.Kind))
        .Select(group => group.OrderByDescending(q => q.PriceObservedAt).ThenByDescending(q => q.ExportedAt).First())
        .Select(q => q with { Name = names.GetValueOrDefault(q.ItemId) })
        .OrderBy(q => q.Name, StringComparer.OrdinalIgnoreCase).ThenBy(q => q.ItemId)
        .ThenBy(q => q.Market).ThenBy(q => q.Source).ThenBy(q => q.Kind));
});

api.MapGet("/materials", async (string guild, string? itemId, string? query) =>
{
    if (itemId is not null && query is not null) return Results.BadRequest();
    if (query is null && long.TryParse(itemId, out var numericId))
    {
        if (numericId <= 0) return Results.BadRequest();
        return Results.Ok(await Search(guild, ["bags", "bank"], items =>
            items.EnumerateArray().Where(i => i.GetProperty("itemId").GetInt64() == numericId)
                .Aggregate(0m, (count, i) => count + i.GetProperty("quantity").GetInt64())));
    }

    var name = (query ?? itemId)?.Trim();
    if (string.IsNullOrEmpty(name) || name.Length > 256) return Results.BadRequest();

    var rows = await Search(guild, ["bags", "bank"], items => items);
    var matchingNames = new Dictionary<long, string>();
    foreach (var row in rows)
    {
        if (row.Result is not JsonElement items) continue;
        foreach (var item in items.EnumerateArray())
        {
            if (item.TryGetProperty("name", out var label) && label.ValueKind == JsonValueKind.String &&
                label.GetString() is { } itemName && itemName.Contains(name, StringComparison.OrdinalIgnoreCase))
                matchingNames.TryAdd(item.GetProperty("itemId").GetInt64(), itemName);
        }
    }

    return Results.Ok(rows.Select(row => row.Result is JsonElement items ? row with
    {
        Result = items.EnumerateArray()
            .GroupBy(item => item.GetProperty("itemId").GetInt64())
            .Where(group => matchingNames.ContainsKey(group.Key))
            .OrderBy(group => matchingNames[group.Key], StringComparer.OrdinalIgnoreCase)
            .Select(group => new
            {
                itemId = group.Key, name = matchingNames[group.Key],
                quantity = group.Sum(item => (decimal)item.GetProperty("quantity").GetInt64())
            }).ToArray()
    } : row).ToArray());
});

api.MapGet("/materials/unnamed", async (string guild) =>
{
    var rows = await Search(guild, ["bags", "bank"], items => items);
    var named = rows.Where(row => row.Result is JsonElement)
        .SelectMany(row => ((JsonElement)row.Result!).EnumerateArray())
        .Where(item => item.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(name.GetString()))
        .Select(item => item.GetProperty("itemId").GetInt64()).ToHashSet();
    return Results.Ok(rows.Where(row => row.Result is JsonElement).Select(row => new
    {
        row.CharacterId,
        row.Category,
        items = ((JsonElement)row.Result!).EnumerateArray()
            .GroupBy(item => item.GetProperty("itemId").GetInt64())
            .Where(group => !named.Contains(group.Key))
            .Select(group => new { itemId = group.Key, quantity = group.Sum(item => (decimal)item.GetProperty("quantity").GetInt64()) })
            .ToArray()
    }).Where(row => row.items.Length > 0));
});

api.MapGet("/crafters", async (string guild, string query) =>
{
    if (string.IsNullOrWhiteSpace(query)) return Results.BadRequest();
    return Results.Ok(await Search(guild, ["recipes"], recipes =>
        recipes.EnumerateArray().Where(r =>
            r.GetProperty("name").GetString()!.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase) ||
            (r.TryGetProperty("recipeId", out var id) && id.ValueKind == JsonValueKind.Number &&
             long.TryParse(query, out var wanted) && id.GetInt64() == wanted)).ToArray()));
});

async Task<List<SearchRow>> Search(string guild, string[] categories, Func<JsonElement, object> match)
{
    var rows = new List<SearchRow>();
    foreach (var character in await AllCharacters(guild))
    {
        var part = await store.Access(character, false, state => categories.Select(category =>
        {
            var shared = state.Shared.Contains(category);
            var observation = shared ? state.Sections.GetValueOrDefault(category) : null;
            var status = observation is not null ? "known" : shared ? "unknown" : "notShared";
            return new SearchRow(character.Id, character.Name, character.Realm, category, status,
                observation?.ObservedAt, observation?.SyncedAt, observation is null ? null : match(observation.Data));
        }).ToArray());
        rows.AddRange(part);
    }
    return rows;
}

app.Run();

record Roster(Member[] Members, Character[] Characters);
record Sharing(bool Enabled, long Generation);
record SearchRow(string CharacterId, string Character, string Realm, string Category, string Status,
    DateTimeOffset? ObservedAt, DateTimeOffset? SyncedAt, object? Result);


record LocalDiscovery(string Guid, string Name, string Realm, string[] Categories);
