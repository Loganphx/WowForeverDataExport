using System.Net;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

if (args.Length >= 4 && args[0] is "local-auto" or "local-revoke")
    return await AutoSync(args[1], args[2], args.Skip(3).ToHashSet(StringComparer.Ordinal), args[0]);
if (args.Length >= 5 && args[0] is "guild-preview" or "guild-review" or "guild-enroll" or "guild-auto" or "guild-revoke")
{
    if (!TryServer(args[3], out var api) || api.UserInfo.Length != 0 ||
        api.AbsolutePath != "/" || api.Query.Length != 0 || api.Fragment.Length != 0)
    {
        Console.Error.WriteLine("Use the guild dashboard origin, such as https://your-dashboard.onrender.com.");
        return 2;
    }
    return await AutoSync(args[1], args[2], args.Skip(4).ToHashSet(StringComparer.Ordinal), args[0], api);
}

if (args is ["identify", var exportPath])
{
    try
    {
        var export = ReadExport(exportPath);
        if (export?.GetValueOrDefault("version") is not 1L ||
            export.GetValueOrDefault("guid") is not string playerGuid || string.IsNullOrWhiteSpace(playerGuid))
            throw new FormatException("No character identity found. Enable capture in WoW and log out normally.");
        Console.WriteLine(JsonSerializer.Serialize(new {
            Guid = playerGuid,
            Name = export.GetValueOrDefault("name") as string,
            Realm = export.GetValueOrDefault("realm") as string
        }));
        return 0;
    }
    catch (Exception e)
    {
        Console.Error.WriteLine(e.Message);
        return 1;
    }
}

if (args is ["characters", var address, var guildName])
{
    if (!TryServer(address, out var endpoint))
    {
        Console.Error.WriteLine("Enter a loopback HTTP or HTTPS API address.");
        return 2;
    }
    try
    {
        using var client = CreateClient(endpoint);
        using var response = await client.GetAsync("/api/guilds/" + Uri.EscapeDataString(guildName) + "/characters");
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException((int)response.StatusCode switch
            {
                401 => "The API did not recognize this access token.",
                403 => "The access token is registered to a different guild.",
                404 => "The API needs to be restarted with the updated character-list endpoint.",
                _ => $"Could not load characters (HTTP {(int)response.StatusCode})."
            });
        Console.WriteLine(await response.Content.ReadAsStringAsync());
        return 0;
    }
    catch (Exception e)
    {
        Console.Error.WriteLine(e.Message);
        return 1;
    }
}

if (args.Length < 6 || args[0] is not ("preview" or "enable" or "sync" or "revoke") ||
    !TryServer(args[1], out var server))
{
    Console.Error.WriteLine("Usage: Companion preview|enable|sync|revoke API_URL GUILD CHARACTER_ID PLAYER_GUID SAVEDVARIABLES [bags bank gold xp professions equipment reputations quests market]");
    return 2;
}

var (mode, guild, characterId, guid, file) = (args[0], args[2], args[3], args[4], args[5]);
var selected = args.Skip(6).ToHashSet(StringComparer.Ordinal);
if (selected.Count == 0 || selected.Except(ReportCategories.Shareable).Any())
{
    Console.Error.WriteLine("Select one or more recognized reporting categories.");
    return 2;
}
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
try
{
    if (mode is "preview" or "enable")
    {
        var preview = ReadSections();
        Console.WriteLine(JsonSerializer.Serialize(new { version = 1, sections = preview }, json));
        if (mode == "preview") return 0;
        Console.WriteLine("Type SHARE to grant these categories: " + string.Join(", ", selected));
        if (Console.ReadLine() != "SHARE") return 0;
    }

    using var http = CreateClient(server);
    var route = "/api/guilds/" + Uri.EscapeDataString(guild) + "/characters/" + Uri.EscapeDataString(characterId);
    using var status = await http.GetAsync(route + "/sharing");
    await RequireSuccess(status, "Read sharing settings");
    var sharing = await status.Content.ReadFromJsonAsync<Sharing>() ??
        throw new InvalidOperationException("Missing sharing state.");
    if (mode is "enable" or "revoke")
    {
        foreach (var category in selected.Order())
        {
            using var response = await http.PutAsJsonAsync(route + "/sharing/" + category,
                new { enabled = mode == "enable", sharing.Generation });
            await RequireSuccess(response, $"Change {category} sharing");
            sharing = (await response.Content.ReadFromJsonAsync<Sharing>())!;
            Console.WriteLine(category + (mode == "enable" ? " enabled." : " revoked."));
        }
        return 0;
    }
    if (selected.Except(sharing.Shared).Any())
        throw new InvalidOperationException("Run enable and review the preview before starting sync.");

    var sent = new Dictionary<string, DateTimeOffset>();
    using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
    using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
    Console.WriteLine("Polling SavedVariables every minute. Press Ctrl+C to stop.");
    do
    {
        try
        {
            var changed = ReadSections().Where(p => !sent.TryGetValue(p.Key, out var time) ||
                p.Value.ObservedAt > time).ToDictionary();
            if (changed.Count == 0) continue;

            using var response = await http.PutAsJsonAsync(route + "/snapshot",
                new { version = 1, sharing.Generation, sections = changed }, stop.Token);
            if (response.StatusCode == HttpStatusCode.Conflict)
                throw new InvalidOperationException("Sharing changed. Sync stopped. Review the grants before restarting.");
            if ((int)response.StatusCode is 408 or 429 or >= 500)
            {
                Console.Error.WriteLine($"HTTP {(int)response.StatusCode}. Retrying on the next poll.");
                continue;
            }
            await RequireSuccess(response, "Upload snapshot");
            foreach (var (category, observation) in changed)
                sent[category] = observation.ObservedAt;
            var result = await response.Content.ReadFromJsonAsync<Receipt>(stop.Token);
            Console.WriteLine(result?.Accepted.Length > 0
                ? $"Synced {string.Join(", ", result.Accepted)} at {DateTimeOffset.Now:g}."
                : "Server already has these observations or newer ones.");
        }
        catch (Exception e) when (e is IOException or FormatException or HttpRequestException ||
            e is OperationCanceledException && !stop.IsCancellationRequested)
        {
            Console.Error.WriteLine($"Poll deferred: {e.Message}");
        }
    } while (await timer.WaitForNextTickAsync(stop.Token));
}
catch (OperationCanceledException)
{
    return 0;
}
catch (Exception e)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}
return 0;

async Task RequireSuccess(HttpResponseMessage response, string action)
{
    if (response.IsSuccessStatusCode) return;
    if (response.StatusCode == HttpStatusCode.Forbidden)
    {
        ErrorResponse? error = null;
        try { error = await response.Content.ReadFromJsonAsync<ErrorResponse>(); }
        catch (Exception e) when (e is JsonException or NotSupportedException) { }
        var detail = error?.Code switch
        {
            "guild_mismatch" => $"The token is registered to a different guild than \"{guild}\" in the API roster.",
            "character_owner_required" => $"The token does not own character ID \"{characterId}\" in \"{guild}\".",
            _ => $"Check that the running API roster assigns the token to \"{guild}\" and character ID \"{characterId}\" to that member."
        };
        throw new InvalidOperationException($"{action} failed (HTTP 403). {detail}");
    }
    throw new InvalidOperationException($"{action} failed (HTTP {(int)response.StatusCode}).");
}

Dictionary<string, Section> ReadSections()
{
    var export = ReadExport(file);
    if (export is null) return new();
    if (!Equals(export.GetValueOrDefault("version"), 1L) || !Equals(export.GetValueOrDefault("guid"), guid))
        throw new InvalidOperationException("Export version or character GUID does not match.");
    return BuildSections(export, selected, file, new MastercraftMarket());
}

static Dictionary<string, Section> BuildSections(Dictionary<object, object?> export, HashSet<string> selected,
    string? path, MastercraftMarket mastercraft, string? liveRealm = null)
{
    var sections = new Dictionary<string, Section>();
    foreach (var category in selected.Order())
    {
        if (category == "loot")
        {
            if (path is not null && export.GetValueOrDefault("loot") is SavedLoot loot &&
                export.GetValueOrDefault("guid") is string guid)
                sections.Add(category, new Section(loot.LastWritten, ReportData.Loot(guid, loot.Data)));
            continue;
        }
        if (!export.TryGetValue(category, out var raw)) continue;
        var section = Table(raw);
        var seconds = Integer(section, "observedAtUnix");
        var data = section.GetValueOrDefault("data");
        object payload = category == "gold"
            ? Integer(section, "data")
            : category == "auction" ? ReportData.Auction(data, export.GetValueOrDefault("auctionBacklog"))
            : category == "presence" ? ReportData.Presence(data, path is null ? liveRealm : ExportRealm(export, path))
            : category is "market" or "recipes" || ReportCategories.Progress.Contains(category) ? ReportData.Map(category, data)
            : Table(data).Values.Select(value =>
            {
                var slot = Table(value);
                return new
                {
                    itemId = Integer(slot, "itemId"),
                    quantity = Integer(slot, "quantity"),
                    iconId = slot.GetValueOrDefault("iconId") as long?,
                    bag = slot.GetValueOrDefault("bag") as long?,
                    slot = slot.GetValueOrDefault("slot") as long?,
                    capacity = slot.GetValueOrDefault("capacity") as long?,
                    name = slot.GetValueOrDefault("name") as string
                };
            }).ToArray();
        sections.Add(category, new Section(DateTimeOffset.FromUnixTimeSeconds(seconds), payload));
    }
    if (path is not null && selected.Contains("market")) mastercraft.Merge(path, export, sections);
    return sections;
}

static async Task<int> AutoSync(string folder, string guild, HashSet<string> selected, string mode, Uri? remote = null)
{
    if (selected.Count == 0 || selected.Except(ReportCategories.Shareable).Any())
    {
        Console.Error.WriteLine("Select one or more categories to share.");
        return 2;
    }

    var accounts = new[] { Path.Combine(folder, "_forever_", "WTF", "Account"),
        Path.Combine(folder, "WTF", "Account") }.FirstOrDefault(Directory.Exists);
    var revoke = mode.EndsWith("-revoke", StringComparison.Ordinal);
    if (accounts is null && !revoke)
    {
        Console.Error.WriteLine("No Forever WTF/Account folder was found.");
        return 2;
    }

    var mastercraft = new MastercraftMarket(mode is "guild-auto" or "local-auto" or "guild-review");
    var wantedCharacter = remote is null ? null : Environment.GetEnvironmentVariable("FOREVER_POOL_GUILD_CHARACTER")?.Trim();
    bool Matches(string name) => string.IsNullOrEmpty(wantedCharacter) ||
        string.Equals(name, wantedCharacter, StringComparison.OrdinalIgnoreCase);
    if (mode is "guild-preview" or "guild-review" or "guild-enroll")
    {
        var enrolling = mode == "guild-enroll";
        var reviewing = mode == "guild-review";
        var reviewPath = reviewing ? Environment.GetEnvironmentVariable("FOREVER_POOL_PREVIEW_PATH") : null;
        if (reviewing && string.IsNullOrWhiteSpace(reviewPath))
        {
            Console.Error.WriteLine("A local review file is required.");
            return 2;
        }
        using var reviewFile = reviewing ? new FileStream(reviewPath!, FileMode.CreateNew, FileAccess.Write, FileShare.Read) : null;
        using var reviewWriter = reviewFile is null ? null : new Utf8JsonWriter(reviewFile, new JsonWriterOptions { Indented = true });
        reviewWriter?.WriteStartArray();
        var paths = ExportPaths(accounts!);
        IEnumerable<string> candidates = enrolling ? paths.OrderByDescending(File.GetLastWriteTimeUtc) : paths;
        var included = 0;
        foreach (var path in candidates)
        {
            try
            {
                var clock = Stopwatch.StartNew();
                var export = ReadNamedExport(path);
                if (reviewing) TraceSync($"preview parse: {new FileInfo(path).Length} bytes, {clock.ElapsedMilliseconds} ms");
                if (export is null || !Matches(export.Value.Name)) continue;
                clock.Restart();
                var sections = BuildSections(export.Value.Data, selected, path, mastercraft);
                if (reviewing) TraceSync($"preview transform: {sections.Count} sections, {clock.ElapsedMilliseconds} ms");
                if (sections.Count == 0) continue;
                if (enrolling)
                    return await RequestUploadToken(remote!, guild, export.Value.Name, export.Value.Realm);
                if (reviewWriter is not null)
                {
                    clock.Restart();
                    var preview = JsonSerializer.SerializeToElement(new { export.Value.Name, export.Value.Realm, sections },
                        new JsonSerializerOptions(JsonSerializerDefaults.Web));
                    preview.WriteTo(reviewWriter);
                    reviewWriter.Flush();
                    Console.WriteLine($"{export.Value.Name} ({export.Value.Realm})");
                    foreach (var category in selected.Order())
                    {
                        if (!preview.GetProperty("sections").TryGetProperty(category, out var section))
                        {
                            Console.WriteLine($"  {category}: no saved observation");
                            continue;
                        }
                        var detail = ReviewDetail(category, section.GetProperty("data"));
                        Console.WriteLine($"  {category}: {detail} · observed {section.GetProperty("observedAt").GetDateTimeOffset():u}");
                    }
                    TraceSync($"preview file serialization: {clock.ElapsedMilliseconds} ms, {reviewFile!.Position} bytes cumulative");
                }
                else Console.WriteLine(JsonSerializer.Serialize(new { export.Value.Name, export.Value.Realm, sections },
                    new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
                included++;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException)
            {
                if (!enrolling) Console.Error.WriteLine("Preview skipped a file: " + error.Message);
            }
        }
        reviewWriter?.WriteEndArray();
        reviewWriter?.Flush();
        if (included > 0) return 0;
        Console.Error.WriteLine("No saved observations for the chosen categories. Log out of WoW normally, then retry.");
        return 1;
    }

    var sent = new Dictionary<(string Character, string Category), DateTimeOffset>();
    HttpClient connection;
    try
    {
        connection = remote is null
            ? CreateLocalClient()
            : CreateClient(remote);
    }
    catch (InvalidOperationException error)
    {
        Console.Error.WriteLine(error.Message);
        return 2;
    }
    using var client = connection;
    var statusPath = remote is null ? "/local/status" : "/reporting/status";
    var discoverPath = remote is null ? "/local/discover" : "/reporting/characters";
    var expectedMode = remote is null ? "forever-pool-local" : "forever-pool-guild";
    var route = "/api/guilds/" + Uri.EscapeDataString(guild);
    if (revoke)
    {
        try
        {
            var status = await client.GetFromJsonAsync<LocalStatus>(route + statusPath);
            if (status?.Mode != expectedMode) throw new HttpRequestException("The API did not identify the selected sync mode.");
            var characters = (await client.GetFromJsonAsync<LocalCharacter[]>(route + "/characters") ?? [])
                .Where(character => Matches(character.Name)).ToArray();
            foreach (var character in characters)
            {
                var sharingRoute = route + "/characters/" + Uri.EscapeDataString(character.Id) + "/sharing";
                var state = await client.GetFromJsonAsync<Sharing>(sharingRoute);
                foreach (var category in selected)
                {
                    using var response = await client.PutAsJsonAsync(sharingRoute + "/" + category,
                        new { enabled = false, state!.Generation });
                    response.EnsureSuccessStatusCode();
                    state = await response.Content.ReadFromJsonAsync<Sharing>();
                }
            }
            Console.WriteLine($"Revoked {string.Join(", ", selected)} for {characters.Length} of your characters.");
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("Revocation failed: " + e.Message);
            return 1;
        }
    }

    using var screenStop = new CancellationTokenSource();
    var screen = new LiveScreen();
    var liveCategories = selected.Where(category => category is "presence" or "travel" or "auction").ToHashSet();
    var savedCategories = selected.Where(category => category is not ("loot" or "auction")).ToHashSet();
    var watch = liveCategories.Count > 0 ? screen.Watch(screenStop.Token) : Task.CompletedTask;
    var live = new Dictionary<(string Guid, string Category), Dictionary<object, object?>>();
    var identities = new Dictionary<string, (string Name, string Realm)>(StringComparer.Ordinal);
    var nextDiskScan = DateTimeOffset.MinValue;
    using var timer = new PeriodicTimer(TimeSpan.FromSeconds(4));
    Console.WriteLine("Scanning all Forever character exports every minute.");
    if (remote is null) Console.WriteLine("For in-session local updates, use /fpool live on in WoW.");
    else if (liveCategories.Count > 0)
        Console.WriteLine($"With WoW in the foreground and live relay on, these guild categories sync in-session: {string.Join(", ", liveCategories.Order())}.");
    try
    {
        do
        {
            var now = DateTimeOffset.UtcNow;
            var scanDisk = now >= nextDiskScan;
            string[] paths = [];
            if (scanDisk)
            {
                nextDiskScan = now.AddMinutes(1);
                var discoveryClock = Stopwatch.StartNew();
                try
                {
                    paths = ExportPaths(accounts!);
                    TraceSync($"disk discovery: {paths.Length} files, {discoveryClock.ElapsedMilliseconds} ms");
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Console.Error.WriteLine($"Scan deferred: {e.Message}");
                }
            }
            while (screen.TryTake(out var frame))
            {
                if (frame?.GetValueOrDefault("version") is not 1L ||
                    frame.GetValueOrDefault("guid") is not string guid || !guid.StartsWith("Player-", StringComparison.Ordinal))
                    continue;
                foreach (var category in liveCategories)
                    if (frame.ContainsKey(category)) live[(guid, category)] = frame;
            }
            if (!scanDisk && live.Count == 0) continue;

            var statusClock = Stopwatch.StartNew();
            try
            {
                using var response = await client.GetAsync(route + statusPath);
                if (remote is not null && response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    Console.Error.WriteLine("Guild sync stopped. Check your individual invite token and guild name.");
                    return 1;
                }
                if (remote is not null && response.StatusCode == HttpStatusCode.NotFound)
                {
                    Console.Error.WriteLine("Guild sync stopped. Check the dashboard address and ask the host to enable self-reporting.");
                    return 1;
                }
                response.EnsureSuccessStatusCode();
                var status = await response.Content.ReadFromJsonAsync<LocalStatus>();
                if (status?.Mode != expectedMode) throw new HttpRequestException("The API did not identify the selected sync mode.");
                if (scanDisk) TraceSync($"dashboard status: {statusClock.ElapsedMilliseconds} ms");
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException or NotSupportedException)
            {
                TraceSync($"dashboard status failed: {statusClock.ElapsedMilliseconds} ms");
                Console.Error.WriteLine("Waiting for the dashboard: " + e.Message);
                continue;
            }

            if (scanDisk && paths.Length == 0 && live.Count == 0)
                Console.WriteLine("No saved character exports yet. WoW writes them on logout or reload.");
            foreach (var path in paths)
            {
                try
                {
                    var parseClock = Stopwatch.StartNew();
                    var bytes = new FileInfo(path).Length;
                    var export = ReadNamedExport(path);
                    TraceSync($"disk parse: {bytes} bytes, {parseClock.ElapsedMilliseconds} ms");
                    if (export is null || !Matches(export.Value.Name)) continue;
                    var (guid, name, realm, data) = export.Value;
                    identities[guid] = (name, realm);
                    var buildClock = Stopwatch.StartNew();
                    var sections = BuildSections(data, savedCategories, path, mastercraft);
                    TraceSync($"disk transform: {sections.Count} sections, {buildClock.ElapsedMilliseconds} ms");
                    await Upload(guid, name, realm, sections);
                    if (selected.Contains("auction") && data.TryGetValue("auction", out var auction))
                    {
                        var queued = data.GetValueOrDefault("auctionBacklog") is Dictionary<object, object?> backlog ?
                            backlog.Values.Reverse().Append(auction) : [auction];
                        foreach (var observation in queued)
                        {
                            var auctionExport = new Dictionary<object, object?>(data);
                            auctionExport.Remove("auctionBacklog");
                            auctionExport["auction"] = observation;
                            await Upload(guid, name, realm, BuildSections(auctionExport, ["auction"], path, mastercraft));
                        }
                    }
                    if (selected.Contains("loot"))
                        await Upload(guid, name, realm, BuildSections(data, ["loot"], path, mastercraft));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or
                    HttpRequestException or OperationCanceledException or JsonException or ArgumentOutOfRangeException)
                {
                    Console.Error.WriteLine($"Export deferred: {e.Message}");
                }
            }
            foreach (var ((guid, category), frame) in live.ToArray())
            {
                try
                {
                    var name = frame.GetValueOrDefault("name") as string;
                    var realm = frame.GetValueOrDefault("realm") as string;
                    if (identities.TryGetValue(guid, out var identity)) (name, realm) = identity;
                    else if (remote is not null)
                    {
                        live.Remove((guid, category));
                        continue;
                    }
                    if (string.IsNullOrWhiteSpace(realm) && guid.Split('-') is [_, var server, _] &&
                        server.All(char.IsAsciiDigit) && server.Length > 0) realm = $"Forever ({server})";
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(realm) || !Matches(name))
                    {
                        live.Remove((guid, category));
                        continue;
                    }
                    var liveClock = Stopwatch.StartNew();
                    var sections = BuildSections(frame, [category], null, mastercraft, realm);
                    TraceSync($"live {category} transform: {liveClock.ElapsedMilliseconds} ms");
                    await Upload(guid, name, realm, sections, true);
                    live.Remove((guid, category));
                }
                catch (Exception e) when (e is FormatException or ArgumentOutOfRangeException)
                {
                    live.Remove((guid, category));
                    Console.Error.WriteLine($"Live {category} rejected: {e.Message}");
                }
                catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException)
                {
                    if (e is HttpRequestException { StatusCode: HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge })
                        live.Remove((guid, category));
                    Console.Error.WriteLine($"Live {category} deferred: {e.Message}");
                }
            }
        } while (await timer.WaitForNextTickAsync());
    }
    finally
    {
        screenStop.Cancel();
        await watch;
    }
    return 0;

    async Task Upload(string guid, string name, string realm, Dictionary<string, Section> sections, bool inSession = false)
    {
        var key = realm + ":" + guid;
        var changed = sections.Where(pair => !sent.TryGetValue((key, pair.Key), out var previous) ||
            pair.Value.ObservedAt > previous).ToDictionary();
        if (changed.Count == 0) return;
        var discoveryClock = Stopwatch.StartNew();
        using var discovery = await client.PutAsJsonAsync(route + discoverPath, new { guid, name, realm, categories = selected });
        TraceSync($"character discovery HTTP {(int)discovery.StatusCode}: {discoveryClock.ElapsedMilliseconds} ms");
        if (!discovery.IsSuccessStatusCode)
        {
            var error = await discovery.Content.ReadAsStringAsync();
            throw new HttpRequestException($"Could not register {name} (HTTP {(int)discovery.StatusCode}). {error}".TrimEnd(),
                null, discovery.StatusCode);
        }
        var state = await discovery.Content.ReadFromJsonAsync<LocalSharing>();
        if (state is null) return;
        var permitted = changed.Where(pair => state.Shared.Contains(pair.Key)).ToDictionary();
        if (permitted.Count > 0)
        {
            var serialization = Stopwatch.StartNew();
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, state.Generation, sections = permitted },
                new JsonSerializerOptions(JsonSerializerDefaults.Web));
            TraceSync($"snapshot encode ({string.Join(",", permitted.Keys)}): {bytes.Length} bytes, {serialization.ElapsedMilliseconds} ms");
            using var content = new ByteArrayContent(bytes);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            var uploadClock = Stopwatch.StartNew();
            using var upload = await client.PutAsync(route + "/characters/" + Uri.EscapeDataString(state.Id) + "/snapshot", content);
            TraceSync($"snapshot upload HTTP {(int)upload.StatusCode}: {bytes.Length} bytes, {uploadClock.ElapsedMilliseconds} ms");
            if (upload.Headers.TryGetValues("Server-Timing", out var timings))
                TraceSync("snapshot server timing: " + string.Join(", ", timings));
            upload.EnsureSuccessStatusCode();
            Console.WriteLine($"Processed {name}{(inSession ? " live" : "")}: {string.Join(", ", permitted.Keys)}.");
        }
        foreach (var (category, observation) in changed)
            sent[(key, category)] = observation.ObservedAt;
    }
}

static void TraceSync(string message) => Console.WriteLine("Trace sync: " + message);

static string ReviewDetail(string category, JsonElement data)
{
    if (data.ValueKind == JsonValueKind.Array) return $"{data.GetArrayLength():N0} entries";
    if (category == "gold") return $"{data.GetInt64():N0} copper";
    if (category == "xp") return $"level {data.GetProperty("level").GetInt64()}";
    if (category == "auction" && data.TryGetProperty("tierCount", out var tierCount) && tierCount.ValueKind == JsonValueKind.Number)
        return $"{tierCount.GetInt64():N0} price tiers";
    var property = category switch { "auction" => "packedTiers", "presence" => "members", "loot" => "mobs", "quests" => "entries", _ => "" };
    if (property.Length > 0 && data.TryGetProperty(property, out var rows) && rows.ValueKind == JsonValueKind.Array)
        return $"{rows.GetArrayLength():N0} {property}";
    if (category == "auction" && data.TryGetProperty("tiers", out var tiers)) return $"{tiers.GetArrayLength():N0} price tiers";
    if (category == "presence" && data.TryGetProperty("online", out var online)) return $"{online.GetArrayLength():N0} online";
    return "report captured";
}

static HttpClient CreateLocalClient()
{
    var port = int.TryParse(Environment.GetEnvironmentVariable("LocalPort"), out var value) ? value : 5089;
    var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
    {
        BaseAddress = new UriBuilder("http", "127.0.0.1", port).Uri,
        Timeout = TimeSpan.FromSeconds(15)
    };
    client.DefaultRequestHeaders.Add("X-Forever-Pool-Local", "1");
    return client;
}

static string[] ExportPaths(string accounts) =>
    (from account in Directory.EnumerateDirectories(accounts)
     from realm in Directory.EnumerateDirectories(account)
     from player in Directory.EnumerateDirectories(realm)
     let path = Path.Combine(player, "SavedVariables", "ForeverPool.lua")
     where File.Exists(path)
     select path).ToArray();

static (string Guid, string Name, string Realm, Dictionary<object, object?> Data)? ReadNamedExport(string path)
{
    var data = ReadExport(path);
    if (data?.GetValueOrDefault("version") is not 1L ||
        data.GetValueOrDefault("guid") is not string guid) return null;

    var characterFolder = Directory.GetParent(path)!.Parent!;
    var name = data.GetValueOrDefault("name") as string;
    var realm = data.GetValueOrDefault("realm") as string;
    return (guid, string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(realm)
        ? characterFolder.Name.Replace('-', ' ') : name, ExportRealm(data, path), data);
}

static string ExportRealm(Dictionary<object, object?> data, string path) =>
    data.GetValueOrDefault("realm") is string realm && !string.IsNullOrWhiteSpace(realm) ? realm :
        "Forever (" + Directory.GetParent(path)!.Parent!.Parent!.Name + ")";

static bool TryServer(string address, out Uri server)
{
    if (Uri.TryCreate(address, UriKind.Absolute, out var parsed) &&
        ((parsed.Scheme == "http" && parsed.IsLoopback) || parsed.Scheme == "https"))
    {
        server = parsed;
        return true;
    }
    server = null!;
    return false;
}

static HttpClient CreateClient(Uri server)
{
    var token = Environment.GetEnvironmentVariable("FOREVER_POOL_TOKEN");
    if (string.IsNullOrWhiteSpace(token)) throw new InvalidOperationException("An access token is required.");
    var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(15), BaseAddress = server
    };
    client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    return client;
}

static async Task<int> RequestUploadToken(Uri server, string guild, string name, string realm)
{
    using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(15), BaseAddress = server
    };
    try
    {
        using var response = await client.PostAsJsonAsync($"/api/guilds/{Uri.EscapeDataString(guild)}/upload-tokens",
            new { characterName = name, realm });
        if (!response.IsSuccessStatusCode)
        {
            Console.Error.WriteLine($"The dashboard could not issue an upload token (HTTP {(int)response.StatusCode}). Try starting guild sync again.");
            return 1;
        }

        var issued = await response.Content.ReadFromJsonAsync<JsonElement>();
        if (issued.ValueKind == JsonValueKind.Object && issued.TryGetProperty("token", out var value) &&
            value.ValueKind == JsonValueKind.String && value.GetString() is { Length: 67 } token &&
            token.StartsWith("fp_", StringComparison.Ordinal) && token.Skip(3).All(Uri.IsHexDigit))
        {
            // This command's stdout is read privately by the desktop app.
            Console.WriteLine(token);
            return 0;
        }
    }
    catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException)
    {
        Console.Error.WriteLine("Could not reach the dashboard to set up uploads. Try starting guild sync again.");
        return 1;
    }
    catch (JsonException) { }
    Console.Error.WriteLine("The dashboard returned an invalid upload token response.");
    return 1;
}

static Dictionary<object, object?>? ReadExport(string path)
{
    var written = File.GetLastWriteTimeUtc(path);
    using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    if (source.Length > 128 * 1024 * 1024) throw new FormatException("SavedVariables exceeds 128 MB.");
    using var reader = new StreamReader(source);
    var saved = new SavedVariables(reader.ReadToEnd());
    var export = saved.Read(allowLootTable: true);
    if (export is not null && saved.Loot is { } loot && File.GetLastWriteTimeUtc(path) == written)
        export["loot"] = new SavedLoot(written, loot);
    return export;
}

static Dictionary<object, object?> Table(object? value) =>
    value as Dictionary<object, object?> ?? throw new FormatException("Expected a SavedVariables table.");
static long Integer(Dictionary<object, object?> table, string key) =>
    table.GetValueOrDefault(key) is long value ? value : throw new FormatException($"Invalid {key}.");

record Sharing(long Generation, string[] Shared);
record SavedLoot(DateTimeOffset LastWritten, Dictionary<object, object?> Data);
record Section(DateTimeOffset ObservedAt, object Data);
record Receipt(string[] Accepted);
record ErrorResponse(string Code);



record LocalSharing(string Id, long Generation, string[] Shared);

record LocalStatus(string Mode);

record LocalCharacter(string Id, string Name);
