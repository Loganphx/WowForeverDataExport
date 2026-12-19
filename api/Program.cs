using System.Security.Cryptography;
using System.Diagnostics;
using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 2 * 1024 * 1024);
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.UnmappedMemberHandling = Contract.Json.UnmappedMemberHandling);

var selfReporting = builder.Configuration.GetValue<bool>("SelfReporting");
var publicGuild = builder.Configuration["PublicDashboardGuild"];
var enrollmentGuild = builder.Configuration["TokenRequestsGuild"];
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("upload-token-requests", context =>
        RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ =>
            new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1) }));
});
builder.Services.AddHttpClient("item-catalog", client =>
{
    client.BaseAddress = new Uri("https://forever.warcraftdb.com/");
    client.Timeout = TimeSpan.FromSeconds(4);
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
builder.Services.AddSingleton<MarketItemCatalog>();
builder.Services.AddHttpClient("armory", client =>
{
    client.BaseAddress = new Uri("https://worldofwarcraft.blizzard.com/");
    client.Timeout = TimeSpan.FromSeconds(5);
    client.MaxResponseContentBufferSize = 2 * 1024 * 1024;
    client.DefaultRequestHeaders.UserAgent.ParseAdd("ForeverPool/1.0 (+https://github.com/Loganphx/WowForeverDataExport)");
    client.DefaultRequestHeaders.Accept.ParseAdd("text/html");
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
builder.Services.AddSingleton<ArmoryMedia>();

var localAuto = builder.Configuration.GetValue<bool>("LocalAuto");
var publicMcpOrigin = builder.Configuration["PublicMcpApiOrigin"];
var publicMcpEnabled = !localAuto && !string.IsNullOrWhiteSpace(publicGuild) && !string.IsNullOrWhiteSpace(publicMcpOrigin);
if (publicMcpEnabled) PublicPoolMcp.Add(builder.Services, publicMcpOrigin!, publicGuild!);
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
IUploadTokens uploadTokens = new MemoryUploadTokens();
async Task<IEnumerable<Character>> AllCharacters(string guild)
{
    if (localAuto) return localCharacters.Values;
    var active = roster.Members.Where(m => m.Guild == guild && !m.ReadOnly).Select(m => m.Id).ToHashSet();
    active.UnionWith(await uploadTokens.Owners(guild));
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
    var databaseTokens = new PostgresUploadTokens(source);
    await databaseTokens.Initialize();
    uploadTokens = databaseTokens;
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
app.Use(async (context, next) =>
{
    if (HttpMethods.IsPut(context.Request.Method) && context.Request.Path.StartsWithSegments("/api/guilds") &&
        context.Request.Path.Value?.EndsWith("/snapshot", StringComparison.Ordinal) == true &&
        context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
        size.MaxRequestBodySize = 40 * 1024 * 1024;
    await next(context);
});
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
app.UseRateLimiter();
if (publicMcpEnabled) PublicPoolMcp.Map(app);
app.MapGet("/healthz", () => Results.Ok());
app.MapGet("/api/dashboard", () => Results.Ok(new
{
    publicGuild = localAuto ? null : publicGuild,
    tokenRequestsGuild = localAuto || !selfReporting ? null : enrollmentGuild,
        auctionScanVersion = 3
}));
if (!localAuto && selfReporting && !string.IsNullOrWhiteSpace(enrollmentGuild))
{
    app.MapPost("/api/guilds/{guild}/upload-tokens", async (HttpContext http, string guild, TokenRequest request) =>
    {
        http.Response.Headers.CacheControl = "no-store";
        if (guild != enrollmentGuild) return Results.NotFound();
        if (!ValidIdentityLabel(request.CharacterName, 80) || !ValidIdentityLabel(request.Realm, 100))
            return Results.BadRequest("Enter a valid character name and realm.");
        var token = "fp_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var owner = new UploadToken(guild, "upload-" + Guid.NewGuid().ToString("N"), request.CharacterName.Trim(), request.Realm.Trim());
        await uploadTokens.Add(owner, UploadTokenHash.Compute(token));
        return Results.Ok(new { token, owner.CharacterName, owner.Realm });
    }).RequireRateLimiting("upload-token-requests");
}

static bool ValidIdentityLabel(string? value, int maximum) => value is { Length: > 0 } && value.Length <= maximum &&
    !string.IsNullOrWhiteSpace(value) && !value.Any(char.IsControl);

var publicRoutes = new HashSet<string>(new[] { "/presence", "/inventory/characters", "/inventory/{id}", "/inventory/{id}/appearance",
    "/market/history", "/market/scans", "/market/prices", "/market/items", "/market/opportunities", "/gear/candidates", "/crafting/estimate", "/crafters", "/loot", "/loot/options" }
    .Select(path => "/api/guilds/{guild}" + path), StringComparer.Ordinal);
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
    var guild = http.Request.RouteValues["guild"]?.ToString();
    if (authorization.Length == 0 && guild == publicGuild && HttpMethods.IsGet(http.Request.Method) &&
        http.GetEndpoint() is RouteEndpoint { RoutePattern.RawText: { } path } && publicRoutes.Contains(path))
        return await next(context);
    if (!authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        return Results.Unauthorized();
    var supplied = Encoding.UTF8.GetBytes(authorization[7..]);
    var member = roster.Members.FirstOrDefault(m =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(m.Token), supplied));
    if (member is null && authorization.Length == 74 && authorization.AsSpan(7).StartsWith("fp_", StringComparison.Ordinal) &&
        await uploadTokens.Find(UploadTokenHash.Compute(authorization[7..])) is { } owner)
    {
        member = new Member(owner.Guild, owner.Id, "");
        http.Items[typeof(UploadToken)] = owner;
    }
    if (member is null) return Results.Unauthorized();
    if (member.Guild != guild)
        return Forbidden("guild_mismatch");
    if (http.Items.ContainsKey(typeof(UploadToken)) && HttpMethods.IsGet(http.Request.Method) &&
        http.GetEndpoint() is RouteEndpoint { RoutePattern.RawText: { } tokenPath } &&
        !publicRoutes.Contains(tokenPath) && tokenPath is not ("/api/guilds/{guild}/characters" or
            "/api/guilds/{guild}/characters/{id}/sharing" or "/api/guilds/{guild}/reporting/status"))
        return Forbidden("upload_token_read_scope");
    if (member.ReadOnly && !HttpMethods.IsGet(http.Request.Method))
        return Forbidden("read_only_token");
    http.Items[typeof(Member)] = member;
    return await next(context);
});

static IResult Forbidden(string code) => Results.Json(new { code }, statusCode: 403);

static string ReportingId(string owner, string guid) =>
    "report-" + Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new[] { owner, guid }))).ToLowerInvariant();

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
    {
        if (((Member)http.Items[typeof(Member)]!).ReadOnly) return Forbidden("read_only_token");
        http.Items.TryGetValue(typeof(UploadToken), out var owner);
        return Results.Ok(new { mode = "forever-pool-guild", owner });
    });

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
        var id = ReportingId(member.Id, discovery.Guid);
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
        if (!change.Enabled)
        {
            state.Sections.Remove(category);
            if (category == "market") state.MarketHistory.Clear();
            if (category == "auction")
            {
                state.AuctionHistory.Clear();
                state.AuctionRevokedAt = DateTimeOffset.UtcNow;
            }
        }
        return Results.Ok(new { state.Generation, shared = state.Shared.ToArray() });
    });
});

characters.MapPut("/snapshot", async (HttpContext http, string id, Snapshot snapshot) =>
{
    var validationClock = Stopwatch.StartNew();
    var character = await Owned(http, id);
    if (character is null) return Forbidden("character_owner_required");
    var now = DateTimeOffset.UtcNow;
    if (snapshot.Version != 1 || snapshot.Sections is null || snapshot.Sections.Count == 0 ||
        snapshot.Sections.Any(p => !Contract.Valid(p.Key, p.Value, now)))
        return Results.BadRequest();
    if (id.StartsWith("report-", StringComparison.Ordinal) && snapshot.Sections.TryGetValue("loot", out var loot) &&
        ReportingId(character.Owner, LootContract.Read(loot.Data).Guid) != id)
        return Results.BadRequest("Loot data must belong to the reporting character.");
    var validationMs = validationClock.Elapsed.TotalMilliseconds;
    var storageClock = Stopwatch.StartNew();
    var result = await store.Access<IResult>(character, true, state =>
    {
        if (snapshot.Generation != state.Generation || snapshot.Sections.Keys.Any(k => !state.Shared.Contains(k)))
            return Results.Conflict();
        var accepted = new List<string>();
        foreach (var (category, section) in snapshot.Sections)
        {
            if (category == "presence" && !string.Equals(PresenceContract.Read(section.Data).Guild, character.Guild,
                    StringComparison.OrdinalIgnoreCase)) continue;
            if (state.Sections.TryGetValue(category, out var previous) && previous.ObservedAt >= section.ObservedAt)
                continue;
            if (category == "auction" && section.ObservedAt <= state.AuctionRevokedAt) continue;
            var observation = new Observation(section.ObservedAt, now, section.Data.Clone());
            if (category == "market") MarketContract.RecordHistory(state, observation);
            if (category == "auction") observation = AuctionContract.Record(state, observation, previous);
            if (category == "travel" && previous is not null)
                observation = observation with { Data = ReportContract.MergeTravel(previous.Data, observation.Data, now) };
            state.Sections[category] = observation;
            accepted.Add(category);
        }
        return Results.Ok(new { accepted });
    });
    http.Response.Headers["Server-Timing"] = FormattableString.Invariant(
        $"validate;dur={validationMs:F1}, store;dur={storageClock.Elapsed.TotalMilliseconds:F1}");
    return result;
});

api.MapGet("/presence", async (string guild) =>
{
    var reports = new List<(Observation Observation, GuildPresence Data)>();
    foreach (var character in await AllCharacters(guild))
    {
        var observation = await store.Access(character, false, state => state.Shared.Contains("presence")
            ? state.Sections.GetValueOrDefault("presence") : null);
        if (observation is not null) reports.Add((observation, PresenceContract.Read(observation.Data)));
    }
    var cutoff = DateTimeOffset.UtcNow.AddHours(-24).ToUnixTimeSeconds();
    return Results.Ok(reports.GroupBy(report => report.Data.Realm, StringComparer.OrdinalIgnoreCase).Select(group =>
    {
        var ordered = group.OrderByDescending(report => report.Observation.ObservedAt)
            .ThenByDescending(report => report.Observation.SyncedAt).ToArray();
        var current = ordered[0];
        var roster = ordered.FirstOrDefault(report => report.Data.Members is not null);
        return new
        {
            current.Data.Realm,
            current.Observation.ObservedAt,
            current.Observation.SyncedAt,
            current.Data.Online,
            members = roster.Data?.Members,
            rosterObservedAt = roster.Observation?.ObservedAt,
            changes = PresenceContract.Merge(group.SelectMany(report => report.Data.Changes).Where(change => change.At >= cutoff))
                .OrderByDescending(change => change.At).Take(200)
        };
    }).OrderBy(report => report.Realm));
});

async Task<List<Observation>> SharedLoot(string guild)
{
    var reports = new List<Observation>();
    foreach (var character in await AllCharacters(guild))
    {
        var observation = await store.Access(character, false, state => state.Shared.Contains("loot")
            ? state.Sections.GetValueOrDefault("loot") : null);
        if (observation is not null) reports.Add(observation);
    }
    return reports;
}

api.MapGet("/loot/options", async (string guild) => Results.Ok(LootContract.Options(await SharedLoot(guild))));
api.MapGet("/loot", async (string guild, string? query, int? offset, string? type, string? name) =>
{
    if (query?.Length > 128 || offset is < 0 or > int.MaxValue - 20 ||
        (type is null ? name is not null : type is not ("mob" or "item") || query is not null || !ValidIdentityLabel(name, 256)))
        return Results.BadRequest();
    query = string.IsNullOrWhiteSpace(query) ? null : query.Trim();
    return Results.Ok(LootContract.Pool(await SharedLoot(guild), query, offset ?? 0, type, name?.Trim()));
});

api.MapGet("/inventory/characters", async (string guild) =>
    Results.Ok((await AllCharacters(guild)).Select(c => new { c.Id, c.Name, c.Realm, reportedBy = c.Owner })));

api.MapGet("/inventory/{id}/appearance", async (string guild, string id, ArmoryMedia media, CancellationToken cancellationToken) =>
{
    var character = (await AllCharacters(guild)).SingleOrDefault(c => c.Id == id);
    if (character is null) return Results.NotFound();
    return Results.Ok(await media.Find(character.Name, cancellationToken) ?? new ArmoryAppearance("", null));
});

api.MapGet("/inventory/{id}", async (HttpContext http, string guild, string id, bool? progression) =>
{
    var character = (await AllCharacters(guild)).SingleOrDefault(c => c.Id == id);
    if (character is null) return Results.NotFound();
    var member = http.Items[typeof(Member)] as Member;
    var ownCharacter = member?.Id == character.Owner;
    var categories = progression == true || member is null || (!ownCharacter && http.Items.ContainsKey(typeof(UploadToken)))
        ? ownCharacter ? new[] { "equipment", "xp", "professions", "recipes", "quests", "travel" }
            : new[] { "xp", "professions", "recipes", "quests" }
        : ReportCategories.Character;
    return await store.Access(character, false, state => Results.Ok(new
    {
        character.Name,
        character.Realm,
        reportedBy = character.Owner,
        sections = categories.Select(category =>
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

api.MapGet("/market/history", async (string guild, long? itemId, string? query,
    MarketItemCatalog catalog, CancellationToken cancellationToken) =>
{
    var search = query?.Trim();
    if (itemId is <= 0 || (search?.Length ?? 0) > 128 || itemId.HasValue == !string.IsNullOrEmpty(search))
        return Results.BadRequest();
    var names = new Dictionary<long, string>();
    var history = new List<MarketQuote>();
    foreach (var character in await AllCharacters(guild))
        history.AddRange(await store.Access(character, false, state =>
        {
            if (search is not null) AddStockNames(state, names, search, null);
            if (!state.Shared.Contains("market")) return Array.Empty<MarketQuote>();
            var current = state.Sections.TryGetValue("market", out var observation) ? MarketContract.Quotes(observation) : [];
            return state.MarketHistory.Concat(current).Where(quote => itemId is null || quote.ItemId == itemId).ToArray();
        }));
    if (itemId is null && history.Any(quote => !names.ContainsKey(quote.ItemId)))
        foreach (var (id, name) in await catalog.Find(search!, cancellationToken)) names.TryAdd(id, name);
    return Results.Ok(history.OrderBy(quote => quote.ExportedAt)
        .Where(quote => itemId is not null || names.ContainsKey(quote.ItemId))
        .DistinctBy(MarketContract.HistoryKey)
        .OrderByDescending(quote => quote.PriceObservedAt ?? quote.ExportedAt)
        .Take(2000).Reverse().Select(quote => quote with { Name = names.GetValueOrDefault(quote.ItemId) }));
});

api.MapGet("/gear/candidates", async (string guild) =>
{
    var recipes = await Search(guild, ["recipes"], data => data.EnumerateArray()
        .Where(row => row.TryGetProperty("outputItemId", out var id) && id.ValueKind == JsonValueKind.Number)
        .Select(row => row.GetProperty("outputItemId").GetInt64()).ToArray());
    var outputs = recipes.SelectMany(row => row.Result as long[] ?? []).Distinct().Take(24).ToArray();
    var listings = new List<MarketQuote>();
    foreach (var character in await AllCharacters(guild))
        listings.AddRange(await store.Access(character, false, state => state.Shared.Contains("market") &&
            state.Sections.TryGetValue("market", out var observation)
            ? MarketContract.Quotes(observation).Where(quote => quote.Kind == "lowest-listing").ToArray()
            : Array.Empty<MarketQuote>()));
    var scanned = (await SharedAuctionScans(guild)).Take(12)
        .SelectMany(snapshot => snapshot.Scan.Tiers.Select(tier => tier.ItemId)).Select(id => (long)id).Distinct().Take(18);
    var priced = listings.OrderByDescending(quote => quote.PriceObservedAt ?? quote.ExportedAt)
        .DistinctBy(quote => quote.ItemId).Take(36).Select(quote => quote.ItemId);
    return Results.Ok(new { recipeOutputs = outputs, pricedItems = scanned.Concat(priced).Distinct().Take(36) });
});

async Task<List<AuctionObservation>> SharedAuctionScans(string guild)
{
    var scans = new List<AuctionObservation>();
    foreach (var character in await AllCharacters(guild))
        scans.AddRange(await store.Access(character, false, state =>
        {
            if (!state.Shared.Contains("auction") || !state.Sections.TryGetValue("auction", out var current))
                return Array.Empty<AuctionObservation>();
            return state.AuctionHistory.Prepend(current).Select(observation => new AuctionObservation(
                observation.ObservedAt, observation.SyncedAt, AuctionContract.Read(observation.Data))).ToArray();
        }));
    return scans.OrderByDescending(snapshot => snapshot.ObservedAt).ThenByDescending(snapshot => snapshot.SyncedAt).ToList();
}

api.MapGet("/market/scans", async (string guild, int itemId, string? market, int? quantity, long? observedAtUnix) =>
{
    if (itemId <= 0 || quantity is < 1 or > 100_000 || observedAtUnix is <= 0 || market?.Length > 150)
        return Results.BadRequest();
    var scoped = (await SharedAuctionScans(guild)).Where(snapshot => snapshot.Scan.RequestedItems.Contains(itemId)).ToArray();
    var markets = scoped.Select(snapshot => snapshot.Scan.Market).Distinct().ToArray();
    var history = scoped.Where(snapshot => snapshot.Scan.Market == (market ?? markets.FirstOrDefault()))
        .DistinctBy(snapshot => snapshot.ObservedAt.ToUnixTimeSeconds()).Take(100).ToArray();
    var selected = history.FirstOrDefault(snapshot => observedAtUnix is null ||
        snapshot.ObservedAt.ToUnixTimeSeconds() == observedAtUnix);

    return Results.Ok(new
    {
        markets,
        history = history.Select(snapshot => new
        {
            snapshot.ObservedAt,
            snapshot.Scan.Partial,
            variants = snapshot.Scan.Tiers.Where(tier => tier.ItemId == itemId).GroupBy(tier => tier.Variant)
                .Select(group => new { variant = group.Key, lowUnitCopper = group.Min(tier => tier.UnitCopper),
                    highUnitCopper = group.Max(tier => tier.UnitCopper), units = group.Sum(tier => (long)tier.StackSize * tier.ListingCount) })
        }),
        selected = selected is null ? null : new
        {
            selected.ObservedAt,
            selected.SyncedAt,
            selected.Scan.Market,
            selected.Scan.Partial,
            selected.Scan.RowsRead,
            selected.Scan.RowsReported,
            variants = selected.Scan.Tiers.Where(tier => tier.ItemId == itemId).GroupBy(tier => tier.Variant).Select(group =>
            {
                var tiers = group.OrderBy(tier => tier.UnitCopper).ThenBy(tier => tier.StackSize).ToArray();
                return new { variant = group.Key, tiers, estimate = AuctionContract.Estimate(tiers, quantity ?? 1) };
            })
        }
    });
});

api.MapGet("/market/opportunities", async (string guild, string? market, string? characterId) =>
{
    if (market?.Length > 150 || characterId?.Length > 128) return Results.BadRequest();
    var now = DateTimeOffset.UtcNow;
    var scans = (await SharedAuctionScans(guild)).Where(scan => scan.ObservedAt <= now).ToArray();
    var markets = scans.Select(scan => scan.Scan.Market).Distinct().ToArray();
    market ??= markets.FirstOrDefault();
    var analysis = new OpportunityAnalysis(scans.Where(scan => scan.Scan.Market == market), now);
    var rows = await Search(guild, ["recipes"], data => data.EnumerateArray()
        .Where(recipe => recipe.TryGetProperty("outputItemId", out var id) && id.ValueKind == JsonValueKind.Number).ToArray());
    var crafters = rows.Where(row => row.Result is JsonElement[] { Length: > 0 }).ToArray();
    characterId ??= crafters.FirstOrDefault()?.CharacterId;
    var recipes = crafters.SingleOrDefault(row => row.CharacterId == characterId)?.Result as JsonElement[] ?? [];
    return Results.Ok(new
    {
        markets, market, characterId,
        crafters = crafters.Select(row => new { row.CharacterId, row.Character, row.Realm }),
        alertPercent = OpportunityAnalysis.AlertPercent, freshHours = OpportunityAnalysis.FreshHours,
        historyDays = OpportunityAnalysis.HistoryDays, minimumSamples = OpportunityAnalysis.MinimumSamples,
        alerts = analysis.Alerts(),
        crafts = recipes.Select(analysis.Craft)
    });
});

api.MapGet("/crafting/estimate", async (string guild, long outputItemId, string? market) =>
{
    if (outputItemId <= 0 || market?.Length > 150) return Results.BadRequest();
    var rows = await Search(guild, ["recipes"], data => data.EnumerateArray().Where(recipe =>
        recipe.TryGetProperty("outputItemId", out var id) && id.ValueKind == JsonValueKind.Number &&
        id.GetInt64() == outputItemId).ToArray());
    var recipes = rows.SelectMany(row => (row.Result as JsonElement[] ?? []).Select(recipe => (row.Character, Recipe: recipe))).ToArray();
    var scans = await SharedAuctionScans(guild);
    var markets = scans.Select(snapshot => snapshot.Scan.Market).Distinct().ToArray();
    market ??= markets.FirstOrDefault();
    var selected = scans.Where(snapshot => snapshot.Scan.Market == market).ToArray();
    return Results.Ok(new { markets, market, recipes = recipes.Select(match =>
    {
        var reagents = OpportunityAnalysis.Reagents(match.Recipe);
        return new
        {
            match.Character,
            name = match.Recipe.GetProperty("name").GetString(),
            reagents = reagents?.Select(reagent =>
            {
                var latest = selected.FirstOrDefault(snapshot => snapshot.Scan.RequestedItems.Any(id => id == reagent.ItemId));
                var tiers = latest?.Scan.Tiers.Where(tier => tier.ItemId == reagent.ItemId).ToArray() ?? [];
                var ambiguous = tiers.Select(tier => tier.Variant).Distinct().Skip(1).Any();
                var estimate = tiers.Length == 0 || ambiguous || reagent.Quantity > 100_000 ? null :
                    AuctionContract.Estimate(tiers, (int)reagent.Quantity);
                return new { reagent.ItemId, reagent.Quantity, latest?.ObservedAt, partial = latest?.Scan.Partial,
                    ambiguous, estimate };
            })
        };
    }) });
});

api.MapGet("/market/items", async (string guild) =>
{
    var names = new Dictionary<long, string>();
    var quoteIds = new HashSet<long>();
    foreach (var character in await AllCharacters(guild))
        quoteIds.UnionWith(await store.Access(character, false, state =>
        {
            AddStockNames(state, names, "", null);
            if (state.Shared.Contains("loot") && state.Sections.TryGetValue("loot", out var loot))
                foreach (var drop in LootContract.Read(loot.Data).Mobs.SelectMany(mob => mob.Drops))
                    if (!string.IsNullOrWhiteSpace(drop.Name)) names.TryAdd(drop.ItemId, drop.Name);
            return state.Shared.Contains("market") && state.Sections.TryGetValue("market", out var observation)
                ? MarketContract.Quotes(observation).Select(quote => quote.ItemId).ToArray() : [];
        }));
    var scanIds = (await SharedAuctionScans(guild)).SelectMany(observation => observation.Scan.RequestedItems)
        .Select(id => (long)id).Distinct();
    object Options(IEnumerable<long> ids) => ids.Select(id => new { itemId = id, name = names.GetValueOrDefault(id) })
        .OrderBy(row => row.name is null).ThenBy(row => row.name, StringComparer.OrdinalIgnoreCase).ThenBy(row => row.itemId).ToArray();
    return Results.Ok(new { quotes = Options(quoteIds), scans = Options(scanIds) });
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
            AddStockNames(state, names, search, numericId);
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

static void AddStockNames(CharacterState state, Dictionary<long, string> names, string query, long? itemId)
{
    foreach (var category in new[] { "bags", "bank" })
    {
        if (!state.Shared.Contains(category) || !state.Sections.TryGetValue(category, out var inventory)) continue;
        foreach (var item in inventory.Data.EnumerateArray())
        {
            var id = item.GetProperty("itemId").GetInt64();
            if (item.TryGetProperty("name", out var label) && label.ValueKind == JsonValueKind.String &&
                label.GetString() is { } name &&
                (itemId is null ? name.Contains(query, StringComparison.OrdinalIgnoreCase) : id == itemId))
                names.TryAdd(id, name);
        }
    }
}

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

api.MapGet("/crafters", async (string guild, string? query, long? outputItemId) =>
{
    if (outputItemId is <= 0 || outputItemId.HasValue == !string.IsNullOrWhiteSpace(query)) return Results.BadRequest();
    var search = query?.Trim() ?? "";
    return Results.Ok(await Search(guild, ["recipes"], recipes =>
        recipes.EnumerateArray().Where(r =>
            outputItemId.HasValue ? r.TryGetProperty("outputItemId", out var output) &&
                output.ValueKind == JsonValueKind.Number && output.GetInt64() == outputItemId.Value :
            r.GetProperty("name").GetString()!.Contains(search, StringComparison.OrdinalIgnoreCase) ||
            (r.TryGetProperty("recipeId", out var id) && id.ValueKind == JsonValueKind.Number &&
             long.TryParse(search, out var wanted) && id.GetInt64() == wanted)).ToArray()));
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
record TokenRequest(string CharacterName, string Realm);
record AuctionObservation(DateTimeOffset ObservedAt, DateTimeOffset SyncedAt, AuctionScan Scan);
record Sharing(bool Enabled, long Generation);
record SearchRow(string CharacterId, string Character, string Realm, string Category, string Status,
    DateTimeOffset? ObservedAt, DateTimeOffset? SyncedAt, object? Result);


record LocalDiscovery(string Guid, string Name, string Realm, string[] Categories);
